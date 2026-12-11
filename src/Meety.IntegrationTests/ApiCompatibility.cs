using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Meety.IntegrationTests;

/// <summary>Compares two OpenAPI descriptions of the integration API and lists what would break a
/// caller of the older one (doc/integration-api.md, "Compatibility"). The same difference can be
/// harmless in one direction and breaking in the other: a new optional field in a request, or a
/// new field in an answer, is fine; an answer field that may now be null is not.
/// <para>It knows the parts of OpenAPI that the description uses. Anything else fails as
/// "not supported by this check", so that a new kind of rule is never passed over in silence.</para></summary>
internal static partial class ApiCompatibility
{
    private enum Direction
    {
        Request,
        Answer,
    }

    private static readonly string[] KnownKeywords =
        ["type", "properties", "required", "description", "default", "enum", "format", "pattern", "items", "oneOf", "$ref"];

    public static IReadOnlyList<string> BreakingChanges(JsonNode released, JsonNode current)
    {
        List<string> found = [];
        foreach ((string path, JsonNode? operations) in released["paths"]!.AsObject())
        {
            foreach ((string method, JsonNode? before) in operations!.AsObject())
            {
                string name = $"{method.ToUpperInvariant()} {path}";
                if (current["paths"]![path]?[method] is { } now)
                {
                    CompareOperation(name, before!, now);
                }
                else
                {
                    found.Add($"{name}: removed");
                }
            }
        }

        return found;

        void CompareOperation(string name, JsonNode before, JsonNode now)
        {
            if (Text(before["operationId"]) != Text(now["operationId"]))
            {
                found.Add($"{name}: operationId changed (generated clients use it as a name)");
            }

            if (!JsonNode.DeepEquals(before["security"], now["security"]))
            {
                found.Add($"{name}: security changed");
            }

            CompareParameters(name, before, now);

            JsonNode? bodyBefore = before["requestBody"];
            JsonNode? bodyNow = now["requestBody"];
            if (bodyNow is not null && IsTrue(bodyNow["required"]) && !IsTrue(bodyBefore?["required"]))
            {
                found.Add($"{name}: a body is now required");
            }

            if (bodyBefore is not null)
            {
                CompareContent($"{name} body", bodyBefore, bodyNow, Direction.Request);
            }

            foreach ((string status, JsonNode? answerBefore) in before["responses"]!.AsObject())
            {
                if (now["responses"]![status] is not { } answerNow)
                {
                    found.Add($"{name}: answer {status} removed");
                    continue;
                }

                CompareContent($"{name} {status}", answerBefore!, answerNow, Direction.Answer);
                found.AddRange(ProblemTypes(answerBefore!).Except(ProblemTypes(answerNow)).Select(type => $"{name} {status}: {type} is no longer named"));
                foreach ((string header, JsonNode? headerBefore) in Properties(answerBefore!["headers"]))
                {
                    JsonNode? headerNow = answerNow["headers"]?[header];
                    if (headerNow is null || (IsTrue(headerBefore!["required"]) && !IsTrue(headerNow["required"])))
                    {
                        found.Add($"{name} {status}: header {header} is no longer sent always");
                    }
                }
            }
        }

        void CompareParameters(string name, JsonNode before, JsonNode now)
        {
            Dictionary<string, JsonNode> was = Parameters(before);
            Dictionary<string, JsonNode> isNow = Parameters(now);
            foreach ((string parameter, JsonNode old) in was)
            {
                if (!isNow.TryGetValue(parameter, out JsonNode? present))
                {
                    found.Add($"{name}: parameter {parameter} removed");
                    continue;
                }

                if (IsTrue(present["required"]) && !IsTrue(old["required"]))
                {
                    found.Add($"{name}: parameter {parameter} is now required");
                }

                CompareSchema($"{name} {parameter}", old["schema"]!, present["schema"]!, Direction.Request, []);
            }

            found.AddRange(isNow
                .Where(parameter => IsTrue(parameter.Value["required"]) && !was.ContainsKey(parameter.Key))
                .Select(parameter => $"{name}: new required parameter {parameter.Key}"));
        }

        void CompareContent(string name, JsonNode before, JsonNode? now, Direction direction)
        {
            foreach ((string mediaType, JsonNode? contentBefore) in Properties(before["content"]))
            {
                if (now?["content"]?[mediaType] is { } contentNow)
                {
                    CompareSchema(name, contentBefore!["schema"]!, contentNow["schema"]!, direction, []);
                }
                else
                {
                    found.Add($"{name}: {mediaType} removed");
                }
            }
        }

        void CompareSchema(string name, JsonNode before, JsonNode now, Direction direction, HashSet<string> seen)
        {
            // A schema that contains itself is compared once.
            if (before["$ref"] is { } reference && !seen.Add(Text(reference)!))
            {
                return;
            }

            Shape old = Shape.Of(before, released);
            Shape present = Shape.Of(now, current);
            foreach (string unknown in present.Unknown.Except(old.Unknown))
            {
                found.Add($"{name}: '{unknown}' is not supported by this check, extend it");
            }

            // What a caller may send must still be accepted; what it may receive must not grow.
            bool typesFit = direction == Direction.Request ? old.Types.IsSubsetOf(present.Types) : present.Types.IsSubsetOf(old.Types);
            if (!typesFit)
            {
                found.Add($"{name}: type {Describe(old.Types)} became {Describe(present.Types)}");
            }

            bool valuesFit = direction == Direction.Request
                ? present.Values is null || (old.Values is not null && old.Values.IsSubsetOf(present.Values))
                : old.Values is null || (present.Values is not null && present.Values.IsSubsetOf(old.Values));
            if (!valuesFit)
            {
                found.Add($"{name}: list of values changed");
            }

            if (old.Format != present.Format || old.Pattern != present.Pattern)
            {
                found.Add($"{name}: format or pattern changed");
            }

            foreach ((string property, JsonNode propertyBefore) in old.Properties)
            {
                if (!present.Properties.TryGetValue(property, out JsonNode? propertyNow))
                {
                    found.Add($"{name}.{property}: removed");
                    continue;
                }

                if (direction == Direction.Answer && old.Required.Contains(property) && !present.Required.Contains(property))
                {
                    found.Add($"{name}.{property}: may now be missing");
                }

                CompareSchema($"{name}.{property}", propertyBefore, propertyNow, direction, [.. seen]);
            }

            if (direction == Direction.Request)
            {
                found.AddRange(present.Required.Except(old.Required).Select(property => $"{name}.{property}: now required"));
            }

            if (old.Items is not null && present.Items is not null)
            {
                CompareSchema($"{name}[]", old.Items, present.Items, direction, [.. seen]);
            }
        }
    }

    /// <summary>The problem types that the text of an answer names. Callers decide by them.</summary>
    public static IEnumerable<string> ProblemTypes(JsonNode answer) =>
        ProblemType().Matches(Text(answer["description"]) ?? string.Empty).Select(match => match.Value).Distinct(StringComparer.Ordinal);

    [GeneratedRegex("urn:meety:[a-z-]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProblemType();

    private static string Describe(IEnumerable<string> types) => string.Join(" or ", types.Order(StringComparer.Ordinal));

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    private static bool IsTrue(JsonNode? node) => node?.GetValue<bool>() == true;

    private static JsonObject Properties(JsonNode? node) => node?.AsObject() ?? [];

    private static Dictionary<string, JsonNode> Parameters(JsonNode operation) =>
        (operation["parameters"]?.AsArray() ?? []).ToDictionary(node => $"{Text(node!["in"])} {Text(node["name"])}", node => node!);

    /// <summary>A schema with references followed and "this or null" folded into its types.</summary>
    private sealed class Shape
    {
        public HashSet<string> Types { get; } = [];

        public HashSet<string>? Values { get; private set; }

        public string? Format { get; private set; }

        public string? Pattern { get; private set; }

        public Dictionary<string, JsonNode> Properties { get; } = [];

        public HashSet<string> Required { get; } = [];

        public JsonNode? Items { get; private set; }

        public HashSet<string> Unknown { get; } = [];

        public static Shape Of(JsonNode schema, JsonNode document)
        {
            Shape shape = new();
            shape.Add(schema, document);
            return shape;
        }

        private void Add(JsonNode schema, JsonNode document)
        {
            if (Text(schema["$ref"]) is { } reference)
            {
                Add(document["components"]!["schemas"]![reference.Split('/')[^1]]!, document);
                return;
            }

            Unknown.UnionWith(schema.AsObject().Select(keyword => keyword.Key).Except(KnownKeywords));
            if (schema["oneOf"] is { } variants)
            {
                if (variants.AsArray().Count(variant => variant!["type"]?.ToString() != "null") > 1)
                {
                    Unknown.Add("oneOf with several schemas");
                }

                foreach (JsonNode? variant in variants.AsArray())
                {
                    Add(variant!, document);
                }
            }

            Types.UnionWith(schema["type"] switch
            {
                null => [],
                JsonArray several => several.Select(type => Text(type)!),
                { } one => [Text(one)!],
            });
            if (schema["enum"] is { } values)
            {
                Values = [.. values.AsArray().Select(value => value?.ToJsonString() ?? "null")];
            }

            Format = Text(schema["format"]) ?? Format;
            Pattern = Text(schema["pattern"]) ?? Pattern;
            Items = schema["items"] ?? Items;
            Required.UnionWith((schema["required"]?.AsArray() ?? []).Select(name => Text(name)!));
            foreach ((string name, JsonNode? property) in ApiCompatibility.Properties(schema["properties"]))
            {
                Properties[name] = property!;
            }
        }
    }
}
