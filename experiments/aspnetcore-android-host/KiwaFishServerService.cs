using System.Net;
using Android.App;
using Android.Content;
using Android.OS;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace KiwaFish.AspNetCoreAndroidHostPoc;

[Service(
    Name = "org.kiwafish.aspnetcorehostpoc.KiwaFishServerService",
    Exported = false,
    ForegroundServiceType = Android.Content.PM.ForegroundService.TypeSpecialUse)]
[MetaData(
    "android.app.PROPERTY_SPECIAL_USE_FGS_SUBTYPE",
    Value = "Hosts the user's explicitly started local media server and serves media over the local network.")]
public sealed class KiwaFishServerService : Service
{
    private const int NotificationId = 18096;
    private const int TestPort = 18096;
    private const string ChannelId = "kiwafish_server";
    private WebApplication? _application;
    private bool _starting;

    public override void OnCreate()
    {
        base.OnCreate();
        CreateNotificationChannel();
        StartAsForeground();
    }

    public override StartCommandResult OnStartCommand(
        Intent? intent, StartCommandFlags flags, int startId)
    {
        if (_application is null && !_starting)
        {
            _starting = true;
            _ = StartKestrelAsync();
        }

        return StartCommandResult.Sticky;
    }

    private void StartAsForeground()
    {
        var pendingIntent = PendingIntent.GetActivity(
            this,
            0,
            new Intent(this, typeof(MainActivity)),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var notification = new Notification.Builder(this, ChannelId)
            .SetContentTitle("KiwaFish server is running")
            .SetContentText("Local media server active on port 18096")
            .SetSmallIcon(Android.Resource.Drawable.IcMediaPlay)
            .SetOngoing(true)
            .SetContentIntent(pendingIntent)
            .Build();

        if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
        {
            StartForeground(
                NotificationId,
                notification,
                Android.Content.PM.ForegroundService.TypeSpecialUse);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }
    }

    private void CreateNotificationChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O)
            return;

        var channel = new NotificationChannel(
            ChannelId, "KiwaFish local server", NotificationImportance.Low)
        {
            Description = "Persistent notification while the local server is active."
        };
        var manager = (NotificationManager?)GetSystemService(NotificationService);
        manager?.CreateNotificationChannel(channel);
    }

    private async Task StartKestrelAsync()
    {
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>(),
                ApplicationName = typeof(KiwaFishServerService).Assembly.GetName().Name,
                ContentRootPath = FilesDir?.AbsolutePath ?? CacheDir?.AbsolutePath
            });

            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Any, TestPort));
            var app = builder.Build();
            app.UseWebSockets();

            app.MapGet("/health", () => Results.Json(new
            {
                ok = true,
                host = "Android foreground service",
                framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                android = OperatingSystem.IsAndroid(),
                architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                bind = "0.0.0.0",
                port = TestPort,
                endpoints = new[] { "/health", "/range", "/ws" }
            }));

            var payload = Enumerable.Range(0, 256 * 1024)
                .Select(index => (byte)(index % 251))
                .ToArray();
            app.MapGet("/range", () => Results.File(
                payload, contentType: "application/octet-stream", enableRangeProcessing: true));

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
                                "Client closed", CancellationToken.None);
                            return;
                        }
                        message.Write(buffer, 0, received.Count);
                    }
                    while (!received.EndOfMessage);

                    await socket.SendAsync(
                        new ArraySegment<byte>(message.ToArray()),
                        received.MessageType, true, CancellationToken.None);
                }
            });

            await app.StartAsync();
            _application = app;
        }
        catch
        {
            StopSelf();
        }
        finally
        {
            _starting = false;
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override async void OnDestroy()
    {
        if (_application is not null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _application.StopAsync(timeout.Token);
                await _application.DisposeAsync();
            }
            catch
            {
                // Best-effort shutdown while Android is stopping the service.
            }
            _application = null;
        }
        base.OnDestroy();
    }
}
