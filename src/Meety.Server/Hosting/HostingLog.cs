using Meety.Server.Diagnostics;

namespace Meety.Server.Hosting;

/// <summary>Hosting log catalog (event ids 1000-1099). Messages never contain secrets or names.</summary>
internal static partial class HostingLog
{
    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "{Identity} starting")]
    public static partial void Starting(this ILogger logger, ComponentIdentity identity);
}
