using System.Net;
using System.Runtime.InteropServices;

// Minimal loopback-only Kestrel runtime probe for KiwaFish Gate 2.
// Validates that Microsoft.AspNetCore.App (portable IL) can run on linux-bionic-arm64 CoreCLR
// and serve JSON responses on 127.0.0.1 without HTTPS/OpenSSL dependencies at boot.

var portEnv = Environment.GetEnvironmentVariable("KIWAFISH_PROBE_PORT");
var port = int.TryParse(portEnv, out var parsedPort) && parsedPort is > 0 and <= 65535
    ? parsedPort
    : 8096;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.Listen(IPAddress.Loopback, port);
});

var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok(new
{
    status = "ok",
    service = "kiwafish-kestrel-probe",
    bind = $"127.0.0.1:{port}",
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/runtime-info", () =>
{
    string[] candidateLibraries =
    [
        "libcoreclr.so",
        "libhostfxr.so",
        "libSystem.Native.so",
        "libcrypto.so",
        "libssl.so",
        "libe_sqlite3.so",
        "libSkiaSharp.so",
        "libHarfBuzzSharp.so"
    ];

    var libraryChecks = candidateLibraries.ToDictionary(
        name => name,
        name =>
        {
            if (NativeLibrary.TryLoad(name, out var handle))
            {
                NativeLibrary.Free(handle);
                return "loaded";
            }
            return "not_found_or_failed";
        });

    return Results.Ok(new
    {
        framework = RuntimeInformation.FrameworkDescription,
        runtimeIdentifier = RuntimeInformation.RuntimeIdentifier,
        osDescription = RuntimeInformation.OSDescription,
        osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
        processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
        baseDirectory = AppContext.BaseDirectory,
        env = new
        {
            dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            enableWriteXorExecute = Environment.GetEnvironmentVariable("DOTNET_EnableWriteXorExecute"),
            tieredPgo = Environment.GetEnvironmentVariable("DOTNET_TieredPGO"),
            globalizationInvariant = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"),
            gcHeapHardLimit = Environment.GetEnvironmentVariable("DOTNET_GCHeapHardLimit")
        },
        nativeLibraries = libraryChecks
    });
});

app.Run();
