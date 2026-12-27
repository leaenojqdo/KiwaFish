using System.Net;
using System.Net.Sockets;

namespace KiwaFish.Android.Adapters.Hosting;

public sealed record KiwaFishHttpHostConfig(
    bool BindLan = false,
    int HttpPort = 8096,
    string BaseUrl = "",
    bool AllowCleartextOnLan = false)
{
    public string BindAddress => BindLan ? "0.0.0.0" : "127.0.0.1";

    public string NormalizedBaseUrl
    {
        get
        {
            var trimmed = (BaseUrl ?? string.Empty).Trim().Trim('/');
            return string.IsNullOrEmpty(trimmed) ? string.Empty : "/" + trimmed;
        }
    }

    public string WebClientPath => $"{NormalizedBaseUrl}/web/";

    public IReadOnlyList<string> AllowedWebOrigins =>
        BindLan
            ? [$"http://127.0.0.1:{HttpPort}", $"http://localhost:{HttpPort}", "*"]
            : [$"http://127.0.0.1:{HttpPort}", $"http://localhost:{HttpPort}"];

    public void Validate()
    {
        if (HttpPort is < 1024 or > 65535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(HttpPort),
                HttpPort,
                "Android non-root HTTP hosting requires an unprivileged port between 1024 and 65535.");
        }
    }
}

public sealed record PortProbeResult(
    string BindAddress,
    int Port,
    bool Available,
    string? Error = null);

public static class KiwaFishPortValidator
{
    public static PortProbeResult Probe(string bindAddress, int port)
    {
        if (port is < 1024 or > 65535)
        {
            return new PortProbeResult(bindAddress, port, false, $"Port {port} out of Android unprivileged range (1024-65535).");
        }

        if (!IPAddress.TryParse(bindAddress, out var ip))
        {
            return new PortProbeResult(bindAddress, port, false, $"Invalid bind IP address: {bindAddress}");
        }

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(ip, port);
            listener.Server.ExclusiveAddressUse = false;
            listener.Start();
            return new PortProbeResult(bindAddress, port, true);
        }
        catch (SocketException ex)
        {
            return new PortProbeResult(bindAddress, port, false, $"SocketError {ex.SocketErrorCode}: {ex.Message}");
        }
        finally
        {
            listener?.Stop();
        }
    }
}
