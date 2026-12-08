using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Meety.AppHost;

/// <summary>The address LiveKit advertises for media: this machine's LAN IPv4 address. Browsers
/// never send WebRTC media over loopback, so 127.0.0.1 does not work, and a container address is
/// not reachable from a browser outside Docker's network. Same rules as
/// deploy/compose/set-local-ip.sh.</summary>
internal static class MediaAddress
{
    private static readonly TimeSpan WindowsQueryTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The configured address (LiveKit:MediaAddress), else the detected one.</summary>
    public static string Resolve(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return IsUsable(configured.Trim())
                ? configured.Trim()
                : throw new InvalidOperationException($"LiveKit:MediaAddress '{configured}' is not a LAN IPv4 address of this machine (loopback does not work for media).");
        }

        string? detected = IsWsl() ? WindowsAddress() : DefaultRouteAddress();
        return detected is not null && IsUsable(detected)
            ? detected
            : throw new InvalidOperationException(
                "Could not find this machine's LAN IPv4 address for LiveKit media. Set it: "
                + "dotnet user-secrets --project src/Meety.AppHost set LiveKit:MediaAddress <address>");
    }

    private static bool IsUsable(string value) =>
        IPAddress.TryParse(value, out IPAddress? address)
        && address.AddressFamily == AddressFamily.InterNetwork
        && !IPAddress.IsLoopback(address);

    /// <summary>The IPv4 address of an active interface with a default gateway (virtual bridges such
    /// as Docker's have none).</summary>
    private static string? DefaultRouteAddress() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(network => network.GetIPProperties())
            .Where(properties => properties.GatewayAddresses.Any(gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)))
            .SelectMany(properties => properties.UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
            ?.ToString();

    /// <summary>WSL 2 with Docker Desktop publishes container ports on Windows, so the media address
    /// is Windows' LAN address, not the WSL one.</summary>
    private static bool IsWsl() =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is { Length: > 0 };

    private static string? WindowsAddress()
    {
        ProcessStartInfo start = new("powershell.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in (string[])["-NoProfile", "-Command",
            "(Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -ne $null -and $_.NetAdapter.Status -eq 'Up' } | Select-Object -First 1).IPv4Address.IPAddress"])
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("powershell.exe did not start");
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(WindowsQueryTimeout))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return output.GetAwaiter().GetResult().Trim();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null; // powershell.exe not reachable (WSL interop off): the message asks for the address
        }
    }
}
