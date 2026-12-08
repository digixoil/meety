using System.Reflection;

namespace Meety.Server.Diagnostics;

/// <summary>Build identity of the running application: startup log, <c>/system/component-identity</c>
/// and the UI footer. Contains no secrets or environment details.</summary>
public sealed record ComponentIdentity(
    string Component,
    string Product,
    string Version,
    string? Commit,
    string? Branch,
    string? RepositoryUrl)
{
    private const int ShortCommitLength = 10;

    /// <summary>"Meety v0.1.0 (commit abc1234567) [main]".</summary>
    public override string ToString() =>
        $"{Product} v{Version}" +
        (Commit is null ? string.Empty : $" (commit {Commit})") +
        (Branch is null ? string.Empty : $" [{Branch}]");

    public static ComponentIdentity Current { get; } = FromAssembly(typeof(ComponentIdentity).Assembly);

    public static ComponentIdentity FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        AssemblyName name = assembly.GetName();
        string product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? name.Name ?? "unknown";

        // The SDK appends "+<commit>" to InformationalVersion when the revision is known.
        string informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? name.Version?.ToString()
            ?? "unknown";
        string[] parts = informational.Split('+', 2);

        string? commit = NullIfBlank(AssemblyMetadata(assembly, "SourceRevisionId")) ?? (parts.Length == 2 ? NullIfBlank(parts[1]) : null);
        if (commit is { Length: > ShortCommitLength })
        {
            commit = commit[..ShortCommitLength];
        }

        return new ComponentIdentity(
            name.Name ?? "unknown",
            product,
            parts[0],
            commit,
            NormalizeBranch(AssemblyMetadata(assembly, "SourceBranch")),
            NullIfBlank(AssemblyMetadata(assembly, "RepositoryUrl")));
    }

    /// <summary>"refs/heads/main" → "main", "refs/tags/v1.0.0" → "v1.0.0"; blank → null.</summary>
    public static string? NormalizeBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
        {
            return null;
        }

        string value = branch.Trim();
        foreach (string prefix in (string[])["refs/heads/", "refs/tags/", "refs/remotes/origin/", "origin/"])
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
            {
                return value[prefix.Length..];
            }
        }

        return value;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? AssemblyMetadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.OrdinalIgnoreCase))?
            .Value;
}
