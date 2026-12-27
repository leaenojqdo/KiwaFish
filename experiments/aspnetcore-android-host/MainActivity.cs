using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Android.App;
using Android.OS;
using Android.Widget;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace KiwaFish.AspNetCoreAndroidHostPoc;

[Activity(
    Label = "KiwaFish ASP.NET Host PoC",
    MainLauncher = true,
    Exported = true)]
public sealed class MainActivity : Activity
{
    private TextView? _status;
    private WebApplication? _application;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _status = new TextView(this)
        {
            Text = "Starting .NET 10 Android + ASP.NET Core...",
            TextSize = 16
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

            builder.WebHost.UseKestrel(options =>
            {
                options.Listen(IPAddress.Loopback, 5080);
            });

            var app = builder.Build();
            app.MapGet("/health", () => Results.Json(new
            {
                ok = true,
                framework = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                android = OperatingSystem.IsAndroid(),
                architecture = RuntimeInformation.ProcessArchitecture.ToString()
            }));

            await app.StartAsync();
            _application = app;

            using var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(5)
            };
            var health = await client.GetStringAsync("http://127.0.0.1:5080/health");

            SetStatus("Kestrel started and loopback request succeeded:\n" + health);
        }
        catch (Exception exception)
        {
            SetStatus("Kestrel startup failed:\n" + exception);
        }
    }

    private void SetStatus(string message)
    {
        RunOnUiThread(() =>
        {
            if (_status is not null)
            {
                _status.Text = message;
            }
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
