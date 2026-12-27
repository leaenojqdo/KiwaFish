using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Android.App;
using Android.OS;
using Android.Widget;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

[assembly: Android.App.UsesPermission(Android.Manifest.Permission.Internet)]

namespace KiwaFish.AspNetCoreAndroidHostPoc;

[Activity(
    Label = "KiwaFish ASP.NET Host PoC",
    MainLauncher = true,
    Exported = true)]
public sealed class MainActivity : Activity
{
    // Deliberately separate from Jellyfin's conventional HTTP/HTTPS ports (8096/8920).
    // This is a PoC port only; the production server port will be configurable.
    private const int TestPort = 18096;
    private TextView? _status;
    private WebApplication? _application;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _status = new TextView(this)
        {
            Text = "Starting .NET 10 Android + ASP.NET Core network tests...",
            TextSize = 15
        };
        _status.SetPadding(24, 32, 24, 32);
        SetContentView(_status);

        _ = StartKestrelAsync();
    }

    private async Task StartKestrelAsync()
    {
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>(),
                ApplicationName = typeof(MainActivity).Assembly.GetName().Name,
                ContentRootPath = FilesDir?.AbsolutePath ?? CacheDir?.AbsolutePath
            });

            // Bind all IPv4 interfaces so another device on the same LAN can connect.
            // Kestrel's bind is the authoritative port-conflict check.
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Any, TestPort));

            var app = builder.Build();
            app.UseWebSockets();

            app.MapGet("/health", () => Results.Json(new
            {
                ok = true,
                framework = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                android = OperatingSystem.IsAndroid(),
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                bind = "0.0.0.0",
                port = TestPort,
                endpoints = new[] { "/health", "/range", "/ws" }
            }));

            // Deterministic in-memory payload. Results.File enables HTTP byte ranges,
            // allowing clients to request partial content with the Range header.
            var rangePayload = Enumerable.Range(0, 256 * 1024)
                .Select(index => (byte)(index % 251))
                .ToArray();
            app.MapGet("/range", () => Results.File(
                rangePayload,
                contentType: "application/octet-stream",
                enableRangeProcessing: true));

            // WebSocket echo endpoint: receives a complete message and sends it back.
            app.Map("/ws", async context =>
            {
                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsync("WebSocket upgrade required.");
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                var buffer = new byte[8192];

                while (socket.State == System.Net.WebSockets.WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    System.Net.WebSockets.WebSocketReceiveResult received;
                    do
                    {
                        received = await socket.ReceiveAsync(
                            new ArraySegment<byte>(buffer), CancellationToken.None);

                        if (received.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                        {
                            await socket.CloseAsync(
                                System.Net.WebSockets.WebSocketCloseStatus.NormalClosure,
                                "PoC client closed",
                                CancellationToken.None);
                            return;
                        }

                        message.Write(buffer, 0, received.Count);
                    }
                    while (!received.EndOfMessage);

                    await socket.SendAsync(
                        new ArraySegment<byte>(message.ToArray()),
                        received.MessageType,
                        endOfMessage: true,
                        CancellationToken.None);
                }
            });

            await app.StartAsync();
            _application = app;

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var health = await client.GetStringAsync($"http://127.0.0.1:{TestPort}/health");
            var addresses = GetLanAddresses();
            var addressText = addresses.Count == 0
                ? "No LAN IPv4 address detected. Connect the phone to Wi-Fi and reopen this test."
                : string.Join("\n", addresses.Select(address =>
                    $"http://{address}:{TestPort}/health"));

            SetStatus(
                "Kestrel LAN test server is running.\n\n" +
                $"Local loopback check: OK\n{health}\n\n" +
                "From another device on the same Wi-Fi, open one of these URLs:\n" +
                addressText +
                $"\n\nRange test: http://<phone-ip>:{TestPort}/range" +
                $"\nWebSocket test: ws://<phone-ip>:{TestPort}/ws" +
                "\n\nKeep this screen open during the test. The foreground-service test comes next.");
        }
        catch (Exception exception)
        {
            SetStatus(
                $"Kestrel could not start on test port {TestPort}. " +
                "The port may already be occupied, or Android may have rejected the bind.\n\n" +
                exception);
        }
    }

    private static List<string> GetLanAddresses()
    {
        var addresses = new List<string>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up)
                continue;

            foreach (var unicast in network.GetIPProperties().UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address) &&
                    !address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                {
                    addresses.Add(address.ToString());
                }
            }
        }

        return addresses.Distinct().ToList();
    }

    private void SetStatus(string message)
    {
        RunOnUiThread(() =>
        {
            if (_status is not null)
                _status.Text = message;
        });
    }

    protected override async void OnDestroy()
    {
        if (_application is not null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _application.StopAsync(timeout.Token);
                await _application.DisposeAsync();
            }
            catch
            {
                // Best-effort shutdown for this isolated foreground-only PoC.
            }
        }

        base.OnDestroy();
    }
}
