using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Meety.Server.Diagnostics;
using Meety.Server.Hosting;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

namespace Meety.Server.Conferences;

/// <summary>The integration API's OpenAPI document and its reference page (Scalar). The document
/// exists while the API is on (at least one key), at <c>/integration/openapi/v1.json</c>; the page
/// at <c>/integration/reference</c> only when <c>Meety:Integration:ReferencePage</c> is true as well. They describe the contract only and need no key; trying a request
/// on the page needs one, typed by the reader and sent to this server only.
/// <para>The browser API (<c>/api</c>) is not part of the document: it is the web client's own,
/// same-origin interface, not a contract for other applications.</para>
/// <para>The reference page loads its script from this server (embedded in the package): no CDN,
/// no web fonts. Telemetry, the AI chat and MCP integration are turned off.</para></summary>
public static partial class IntegrationApiReference
{
    public const string DocumentName = "v1";
    public const string GroupName = "integration-v1";
    public const string DocumentRoutePattern = IntegrationEndpoints.Prefix + "/openapi/{documentName}.json";
    public const string DocumentPath = IntegrationEndpoints.Prefix + "/openapi/" + DocumentName + ".json";
    public const string ReferencePath = IntegrationEndpoints.Prefix + "/reference";
    public const string SecuritySchemeName = "ApiKey";
    public const string ScheduleMeetingOperation = "CreateScheduledMeeting";
    public const string CreateMeetingOperation = "CreateMeeting";
    public const string ListMeetingsOperation = "ListMeetings";
    public const string MeetingStatusOperation = "GetMeeting";
    public const string EndMeetingOperation = "EndMeeting";
    public const string AdmitOperation = "CreateAdmission";
    public const string RemoveConnectionOperation = "RemoveConnection";

    private static readonly string[] MeetingStateValues = [Integrations.IntegrationMeetingEndpoints.Running, Integrations.IntegrationMeetingEndpoints.Absent];
    private static readonly string[] AccessValues = ["open", "restricted"];
    private static readonly string[] PoliciesValues = [Integrations.IntegrationMeetingEndpoints.PoliciesKnown, Integrations.IntegrationMeetingEndpoints.PoliciesUnknown];

    private static readonly string[] ScheduleStateValues =
        [ScheduleStates.NotYetOpen, ScheduleStates.Early, ScheduleStates.Open, ScheduleStates.Overtime, ScheduleStates.Ended];

    /// <summary>What each answer means, with the problem types it can carry: a caller tells them apart by
    /// <c>type</c>, so they belong to the contract (the compatibility check compares them).</summary>
    private static string? Meaning(string? operation, string status) => (operation, status) switch
    {
        (ScheduleMeetingOperation, "201") => "The link. Store it: it cannot be produced again.",
        (ScheduleMeetingOperation, "400") => "urn:meety:invalid-schedule, with the field that is wrong; without a type: the body is not valid JSON.",
        (ScheduleMeetingOperation, "404") => "Scheduled meetings are off on this server.",
        (CreateMeetingOperation, "201") => "The meeting was created now.",
        (CreateMeetingOperation, "200") => "The same request came again: the running meeting, unchanged.",
        (CreateMeetingOperation, "400") => "urn:meety:invalid-meeting, with the field that is wrong; without a type: the body is not valid JSON. Nothing was created.",
        (CreateMeetingOperation, "409") => "urn:meety:reference-conflict: a meeting with this reference runs with other settings (or with settings Meety cannot read).",
        (CreateMeetingOperation, "410") => "urn:meety:too-late: the request arrived after createBefore; nothing was created.",
        (CreateMeetingOperation, "503") => "Repeating is safe. urn:meety:server-busy: try again after Retry-After. "
            + "urn:meety:media-unavailable: LiveKit did not answer, or not in time; the meeting may exist all the same.",
        (ListMeetingsOperation, "200") => "The running meetings of this integration whose settings can be read.",
        (MeetingStatusOperation, "200") => "running or absent.",
        (EndMeetingOperation, "204") => "Ended, or nothing ran.",
        (AdmitOperation, "200") => "The admission: its connection, with the link or the credentials asked for.",
        (AdmitOperation, "400") => "urn:meety:invalid-admission, with the field that is wrong; without a type: the body is not valid JSON.",
        (AdmitOperation, "404") => "urn:meety:conference-not-found: no such meeting runs now.",
        (AdmitOperation, "409") => "urn:meety:conference-full: no place now (best effort). urn:meety:participant-limit: this participant has "
            + "the most connections allowed. urn:meety:policies-unknown: Meety cannot read the meeting's settings; end it.",
        (RemoveConnectionOperation, "204") => "Disconnected, or the connection was not there.",
        (_, "401") => "urn:meety:api-key-invalid: no key, or not one of this server's.",
        (_, "413") => "The body is too large; nothing was created.",
        (_, "415") => "The body is not JSON; nothing was created.",
        (_, "429") => "urn:meety:rate-limited: too many wrong keys from this address.",
        (_, "503") => "Not known or not done now, which never means ended; repeating is safe. urn:meety:server-busy: ask again after Retry-After. "
            + "urn:meety:media-unavailable: LiveKit did not answer, or not in time.",
        _ => null,
    };

    public static IServiceCollection AddIntegrationOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(DocumentName, options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            options.ShouldInclude = description => description.GroupName == GroupName;
            options.AddDocumentTransformer<DocumentTransformer>();
            options.AddOperationTransformer((operation, context, _) =>
            {
                operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(SecuritySchemeName, context.Document)] = [] }];
                foreach ((string status, IOpenApiResponse response) in operation.Responses ?? [])
                {
                    response.Description = Meaning(operation.OperationId, status)
                        ?? throw new InvalidOperationException($"Say what {status} of {operation.OperationId} means.");
                }

                // Retry-After as the server sends it: with every 429, and with the 503 of a busy server.
                AddRetryAfter(operation, "429", required: true, "Seconds until wrong keys from this address are counted again.");
                AddRetryAfter(operation, "503", required: false, "Seconds to wait; sent with urn:meety:server-busy only.");
                return Task.CompletedTask;
            });
            options.AddOperationTransformer(async (operation, context, cancellationToken) =>
            {
                if (operation.OperationId != CreateMeetingOperation)
                {
                    return;
                }

                string name = nameof(Integrations.CreateMeetingRequest);
                OpenApiSchema schema = await context.GetOrCreateSchemaAsync(typeof(Integrations.CreateMeetingRequest), cancellationToken: cancellationToken).ConfigureAwait(false);
                context.Document!.AddComponent(name, schema);
                operation.RequestBody = new OpenApiRequestBody
                {
                    Required = false,
                    Description = "Optional: without a body the meeting is open, named by Meety, with the server's limits.",
                    Content = new Dictionary<string, OpenApiMediaType>
                    {
                        ["application/json"] = new() { Schema = new OpenApiSchemaReference(name, context.Document) },
                    },
                };
            });
            options.AddSchemaTransformer((schema, context, _) =>
            {
                // The schedule state is a string with five values: say which.
                if (context.JsonTypeInfo.Type == typeof(ScheduleInfo)
                    && schema.Properties?.TryGetValue("state", out IOpenApiSchema? state) == true
                    && state is OpenApiSchema stateSchema)
                {
                    stateSchema.Enum = [.. ScheduleStateValues.Select(value => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(value))];
                }

                // Meeting state and access are strings with fixed values: say which.
                if (context.JsonTypeInfo.Type == typeof(Integrations.MeetingStatusAnswer))
                {
                    SetEnum(schema, "state", MeetingStateValues);
                    SetEnum(schema, "policies", PoliciesValues);
                }

                if (context.JsonTypeInfo.Type == typeof(Integrations.MeetingStatusAnswer) || context.JsonTypeInfo.Type == typeof(Integrations.MeetingAnswer)
                    || context.JsonTypeInfo.Type == typeof(Integrations.CreateMeetingRequest))
                {
                    SetEnum(schema, "access", AccessValues);
                }

                return Task.CompletedTask;
            });
        });
        return services;
    }

    private static void SetEnum(OpenApiSchema schema, string property, string[] values)
    {
        if (schema.Properties?.TryGetValue(property, out IOpenApiSchema? field) == true && field is OpenApiSchema concrete)
        {
            concrete.Enum = [.. values.Select(value => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create(value))];
        }
    }

    private static void AddRetryAfter(OpenApiOperation operation, string status, bool required, string description)
    {
        if (operation.Responses?.TryGetValue(status, out IOpenApiResponse? response) == true && response is OpenApiResponse concrete)
        {
            concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
            concrete.Headers["Retry-After"] = new OpenApiHeader
            {
                Description = description,
                Required = required,
                Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
            };
        }
    }

    /// <summary>Maps the document while the API is on, and the reference page only when
    /// <c>Meety:Integration:ReferencePage</c> is also true.</summary>
    public static IEndpointRouteBuilder MapIntegrationReference(this IEndpointRouteBuilder app, Api.IntegrationKeys keys, bool referencePage)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!keys.Enabled)
        {
            return app;
        }

        app.MapOpenApi(DocumentRoutePattern);
        if (!referencePage)
        {
            return app;
        }

        app.MapScalarApiReference(ReferencePath, options => options
            .WithTitle("Meety integration API")
            .WithOpenApiRoutePattern(DocumentRoutePattern)
            .AddDocument(DocumentName, "Integration API v1")
            .AddPreferredSecuritySchemes(SecuritySchemeName)
            .WithDefaultHttpClient(ScalarTarget.Shell, ScalarClient.Curl)
            .DisableTelemetry()
            .DisableAgent()
            .DisableMcp()
            .HideDeveloperTools());
        return app;
    }

    /// <summary>The reference page starts from a small inline script, which the site-wide policy
    /// (<c>script-src 'self'</c>) blocks. For that one HTML answer this adds the script's SHA-256 to
    /// <c>script-src</c>; no <c>'unsafe-inline'</c>, and every other answer keeps the site-wide policy.
    /// Runs after the security headers and only when the page is on.</summary>
    public static IApplicationBuilder UseIntegrationReferencePolicy(this IApplicationBuilder app, Api.IntegrationKeys keys, bool referencePage)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!keys.Enabled || !referencePage)
        {
            return app;
        }

        return app.Use(async (context, next) =>
        {
            if (!HttpMethods.IsGet(context.Request.Method)
                || !string.Equals(context.Request.Path.Value, ReferencePath + "/", StringComparison.Ordinal))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            Stream body = context.Response.Body;
            using MemoryStream page = new();
            context.Response.Body = page;
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                context.Response.Body = body;
            }

            if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                context.Response.Headers.ContentSecurityPolicy =
                    AllowInlineScripts(context.Response.Headers.ContentSecurityPolicy.ToString(), Encoding.UTF8.GetString(page.ToArray()));
            }

            context.Response.ContentLength = page.Length;
            page.Position = 0;
            await page.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        });
    }

    /// <summary>The policy with the SHA-256 of each inline script in <paramref name="html"/> added to
    /// <c>script-src</c>.</summary>
    internal static string AllowInlineScripts(string policy, string html)
    {
        string hashes = string.Join(' ', InlineScript().Matches(html)
            .Select(match => $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(match.Groups["body"].Value)))}'")
            .Distinct(StringComparer.Ordinal));
        return hashes.Length == 0 ? policy : policy.Replace("script-src 'self'", "script-src 'self' " + hashes, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"<script(?![^>]*\bsrc\s*=)[^>]*>(?<body>.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InlineScript();

    /// <summary>Title, the running build's identity (the version badge and the first line of the
    /// description, as in the footer), the public server (never the request's Host header) and the key
    /// scheme. The contract's version is the path's <c>v1</c>.</summary>
    private sealed class DocumentTransformer(IOptions<MeetyOptions> options) : IOpenApiDocumentTransformer
    {
        public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
        {
            document.Info = new OpenApiInfo
            {
                Title = "Meety integration API",
                Version = ComponentIdentity.Current.Version,
                Description = $"Served by **{ComponentIdentity.Current}**.\n\n"
                    + "Meetings for other applications: meetings under the application's own reference (created, found again, "
                    + "asked about and ended), and scheduled meetings' links (nothing is created until someone joins within its period). "
                    + "Every request needs one of the application's keys as `Authorization: Bearer <key>`; it reaches only that "
                    + "application's meetings. Creating, asking and ending can be repeated; planning is not deduplicated. "
                    + "Guide: doc/integration-api.md in the Meety repository.",
                License = new OpenApiLicense { Name = "MIT", Identifier = "MIT" },
            };
            document.Servers = [new OpenApiServer { Url = options.Value.PublicBaseUrl.TrimEnd('/') }];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[SecuritySchemeName] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                Description = "One of an integration's keys (Meety:Integrations:N:Keys). Keep it on servers, never in browsers or apps.",
            };
            return Task.CompletedTask;
        }
    }
}
