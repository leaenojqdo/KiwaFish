using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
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

            // Bind all IPv4 interfaces. Kestrel's bind is the port-conflict check.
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

            // Deterministic in-memory payload for HTTP Range validation.
            var rangePayload = Enumerable.Range(0, 256 * 1024)
                .Select(index => (byte)(index % 251))
                .ToArray();
            app.MapGet("/range", () => Results.File(
                rangePayload,
                contentType: "application/octet-stream",
                enableRangeProcessing: true));

            // WebSocket echo endpoint.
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

                while (socket.State == WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult received;
                    do
                    {
                        received = await socket.ReceiveAsync(
                            new ArraySegment<byte>(buffer), CancellationToken.None);

                        if (received.MessageType == WebSocketMessageType.Close)
                        {
                            await socket.CloseAsync(
                                WebSocketCloseStatus.NormalClosure,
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

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var health = await client.GetStringAsync(
                $"http://127.0.0.1:{TestPort}/health", timeout.Token);

            var rangeResult = await RunRangeSelfTestAsync(client, rangePayload, timeout.Token);
            var websocketResult = await RunWebSocketSelfTestAsync(timeout.Token);
            var addresses = GetLanAddresses();
            var addressText = addresses.Count == 0
                ? "No LAN IPv4 address detected. Connect the phone to Wi-Fi."
                : string.Join("\n", addresses.Select(address =>
                    $"http://{address}:{TestPort}/health"));

            SetStatus(
                "Kestrel test server is running.\n\n" +
                $"Loopback HTTP: PASS\n{health}\n\n" +
                $"HTTP Range (206 + exact bytes): {rangeResult}\n" +
                $"WebSocket echo round-trip: {websocketResult}\n\n" +
                "LAN bind: PASS (0.0.0.0; external reachability is not tested here)\n" +
                "LAN address candidates:\n" + addressText +
                $"\n\nOptional external check: http://<phone-ip>:{TestPort}/health" +
                "\nKeep this screen open. The next milestone is Android foreground-service hosting.");
        }
        catch (Exception exception)
        {
            SetStatus(
                $"Kestrel could not start on test port {TestPort}. " +
                "The port may already be occupied, or Android may have rejected the bind.\n\n" +
                exception);
        }
    }

    private static async Task<string> RunRangeSelfTestAsync(
        HttpClient client,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"http://127.0.0.1:{TestPort}/range");
            request.Headers.Range = new RangeHeaderValue(100, 199);

            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            var expected = payload.Skip(100).Take(100).ToArray();
            var range = response.Content.Headers.ContentRange;

            var passed =
                response.StatusCode == HttpStatusCode.PartialContent &&
                range?.From == 100 &&
                range?.To == 199 &&
                bytes.Length == 100 &&
                bytes.SequenceEqual(expected);

            return passed
                ? "PASS (206 Partial Content, bytes 100-199 verified)"
                : $"FAIL (status={(int)response.StatusCode}, range={range}, bytes={bytes.Length})";
        }
        catch (Exception exception)
        {
            return $"FAIL ({ShortError(exception)})";
        }
    }

    private static async Task<string> RunWebSocketSelfTestAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            using var socket = new ClientWebSocket();
            var uri = new Uri($"ws://127.0.0.1:{TestPort}/ws");
            await socket.ConnectAsync(uri, cancellationToken);

            var sent = Encoding.UTF8.GetBytes("KiwaFish-WebSocket-self-test-Android");
            await socket.SendAsync(
                new ArraySegment<byte>(sent),
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken);

            using var received = new MemoryStream();
            var buffer = new byte[1024];
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                    return "FAIL (server closed before echo)";
                received.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var passed =
                result.MessageType == WebSocketMessageType.Text &&
                received.ToArray().SequenceEqual(sent);

            await socket.CloseAsync(
                WebSocketCloseStatus.NormalClosure,
                "Self-test complete",
                cancellationToken);

            return passed ? "PASS (message echoed byte-for-byte)" : "FAIL (echo mismatch)";
        }
        catch (Exception exception)
        {
            return $"FAIL ({ShortError(exception)})";
        }
    }

    private static string ShortError(Exception exception)
    {
        var message = exception.GetBaseException().Message.Replace('\n', ' ').Replace('\r', ' ');
        return message.Length > 180 ? message[..180] : message;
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
