using Meety.Server.Conferences;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Server.Diagnostics;

/// <summary>Why a request ended as it did, in one word from a fixed vocabulary: <c>ok</c>, the
/// problem type of the answer (<c>conference_full</c>, <c>capacity_reached</c>, ...), or what
/// stopped it before an endpoint ran (<c>rate_limited</c>, <c>wrong_origin</c>, <c>cancelled</c>).
/// Status codes alone do not tell a full meeting from an ended one. The outcome and, for meeting
/// requests, the meeting kind go on the request's span, its completion log and a metric; never a
/// key, name or address.</summary>
public static class RequestOutcome
{
    public const string OutcomeTag = "meety.outcome";
    public const string MeetingKindTag = "meety.meeting.kind";

    private const string ProblemTypePrefix = "urn:meety:";
    private const int MaxOutcomeLength = 40;

    /// <summary>Records the outcome unless one is recorded already (the most specific wins: the
    /// handler or filter that decided, not the layers around it).</summary>
    public static void Set(HttpContext context, string outcome)
    {
        ArgumentNullException.ThrowIfNull(context);
        Facts facts = FactsOf(context);
        facts.Outcome ??= Bounded(outcome);
    }

    public static void SetMeetingKind(HttpContext context, MeetingKind kind)
    {
        ArgumentNullException.ThrowIfNull(context);
        FactsOf(context).Kind = MeetingKindName(kind);
    }

    public static string MeetingKindName(MeetingKind kind) => kind switch
    {
        MeetingKind.Scheduled => "scheduled",
        MeetingKind.Test => "test",
        MeetingKind.Integration => "integration",
        _ => "instant",
    };

    /// <summary>The recorded outcome, else one derived from the status code.</summary>
    internal static (string Outcome, string? Kind) Read(HttpContext context, int statusCode)
    {
        Facts? facts = context.Items.TryGetValue(typeof(Facts), out object? value) ? value as Facts : null;
        return (facts?.Outcome ?? FromStatus(statusCode), facts?.Kind);
    }

    /// <summary>The outcome an endpoint's result stands for: its problem type, or <c>ok</c>.</summary>
    internal static string? FromResult(object? result)
    {
        while (result is INestedHttpResult nested)
        {
            result = nested.Result;
        }

        return result switch
        {
            ProblemHttpResult problem => FromProblem(problem.ProblemDetails.Type, problem.StatusCode),
            IStatusCodeHttpResult { StatusCode: >= 400 } failed => FromStatus(failed.StatusCode!.Value),
            IResult => "ok",
            _ => null,
        };
    }

    internal static string FromProblem(string? type, int statusCode) =>
        type is not null && type.StartsWith(ProblemTypePrefix, StringComparison.Ordinal)
            ? Bounded(type[ProblemTypePrefix.Length..].Replace('-', '_'))
            : FromStatus(statusCode);

    internal static string FromStatus(int statusCode) => statusCode switch
    {
        < 400 => "ok",
        400 => "invalid_request",
        401 => "unauthorized",
        403 => "forbidden",
        404 => "not_found",
        413 => "body_too_large",
        415 => "unsupported_media_type",
        429 => "rate_limited",
        < 500 => "refused",
        _ => "error",
    };

    /// <summary>Lower-case letters and underscores only, so nothing a client sends can widen the
    /// vocabulary; anything else becomes <c>other</c>.</summary>
    private static string Bounded(string outcome) =>
        outcome.Length is > 0 and <= MaxOutcomeLength && outcome.All(c => c is (>= 'a' and <= 'z') or '_') ? outcome : "other";

    private static Facts FactsOf(HttpContext context)
    {
        if (context.Items.TryGetValue(typeof(Facts), out object? value) && value is Facts facts)
        {
            return facts;
        }

        Facts created = new();
        context.Items[typeof(Facts)] = created;
        return created;
    }

    private sealed class Facts
    {
        public string? Outcome { get; set; }

        public string? Kind { get; set; }
    }
}

/// <summary>Records each endpoint's outcome from its result; a request the caller abandoned is
/// <c>cancelled</c>. Runs outside the other filters, so a filter's own answer (busy, out of time)
/// is recorded as the filter decided.</summary>
public sealed class RequestOutcomeFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        HttpContext http = context.HttpContext;
        try
        {
            object? result = await next(context).ConfigureAwait(false);
            if (RequestOutcome.FromResult(result) is { } outcome)
            {
                RequestOutcome.Set(http, outcome);
            }

            return result;
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            RequestOutcome.Set(http, "cancelled");
            throw;
        }
    }
}
