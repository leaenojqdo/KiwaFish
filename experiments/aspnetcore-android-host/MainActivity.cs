using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Widget;

namespace KiwaFish.AspNetCoreAndroidHostPoc;

[Activity(
    Label = "KiwaFish ASP.NET Host PoC",
    MainLauncher = true,
    Exported = true)]
public sealed class MainActivity : Activity
{
    private const int TestPort = 18096;
    private TextView? _status;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        var layout = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        layout.SetPadding(24, 32, 24, 24);

        _status = new TextView(this)
        {
            Text = "Starting KiwaFish foreground service...",
            TextSize = 15
        };
        layout.AddView(_status, new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MatchParent, 0, 1));

        var stopButton = new Button(this) { Text = "Stop server" };
        stopButton.Click += (_, _) =>
        {
            StopService(new Intent(this, typeof(KiwaFishServerService)));
            SetStatus("Stop requested. The foreground service and Kestrel host are shutting down.");
        };
        layout.AddView(stopButton, new LinearLayout.LayoutParams(
            LinearLayout.LayoutParams.MatchParent, LinearLayout.LayoutParams.WrapContent));

        SetContentView(layout);

        var serviceIntent = new Intent(this, typeof(KiwaFishServerService));
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            StartForegroundService(serviceIntent);
        else
            StartService(serviceIntent);

        _ = RunSelfTestsAsync();
    }

    private async Task RunSelfTestsAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };

            string health = "";
            Exception? lastError = null;
            while (!timeout.IsCancellationRequested)
            {
                try
                {
                    health = await client.GetStringAsync(
                        $"http://127.0.0.1:{TestPort}/health", timeout.Token);
                    lastError = null;
                    break;
                }
                catch (Exception exception) when (
                    exception is HttpRequestException or TaskCanceledException)
                {
                    lastError = exception;
                    await Task.Delay(350, timeout.Token);
                }
            }

            if (lastError is not null)
                throw new InvalidOperationException(
                    "Foreground service did not expose /health before the timeout.", lastError);

            var range = await RunRangeSelfTestAsync(client, timeout.Token);
            var websocket = await RunWebSocketSelfTestAsync(timeout.Token);

            SetStatus(
                "Foreground service is hosting Kestrel.\n\n" +
                "Service start: PASS\n" +
                $"Loopback HTTP: PASS\n{health}\n\n" +
                $"HTTP Range (206 + exact bytes): {range}\n" +
                $"WebSocket echo round-trip: {websocket}\n\n" +
                "Foreground notification should remain visible after leaving this screen.\n" +
                "Use Stop server to stop Kestrel.");
        }
        catch (Exception exception)
        {
            SetStatus("Foreground-service host test failed:\n\n" + ShortError(exception));
        }
    }

    private static async Task<string> RunRangeSelfTestAsync(
        HttpClient client,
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
            var expected = Enumerable.Range(100, 100).Select(index => (byte)(index % 251));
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
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{TestPort}/ws"), cancellationToken);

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

            var passed = result.MessageType == WebSocketMessageType.Text &&
                         received.ToArray().SequenceEqual(sent);

            await socket.CloseAsync(
                WebSocketCloseStatus.NormalClosure, "Self-test complete", cancellationToken);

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
        return message.Length > 220 ? message[..220] : message;
    }

    private void SetStatus(string message)
    {
        RunOnUiThread(() =>
        {
            if (_status is not null)
                _status.Text = message;
        });
    }
}
