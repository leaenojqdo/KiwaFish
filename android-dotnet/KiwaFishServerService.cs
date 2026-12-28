using Android.App;
using Android.Content;
using Android.OS;

namespace KiwaFish.AndroidHost;

[Service(Name = "kiwafish.androidhost.KiwaFishServerService", Exported = false)]
public sealed class KiwaFishServerService : Service
{
    public const string ActionStart = "io.github.leaenojqdo.kiwafish.action.START";
    public const string ActionStop = "io.github.leaenojqdo.kiwafish.action.STOP";
    public const string PrefsName = "kiwafish_server_state";
    private const string ChannelId = "kiwafish_server";
    private const int NotificationId = 8096;
    private CancellationTokenSource? _lifetime;

    public override void OnCreate()
    {
        base.OnCreate();
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var manager = (NotificationManager?)GetSystemService(NotificationService);
            manager?.CreateNotificationChannel(new NotificationChannel(ChannelId, "Servidor KiwaFish", NotificationImportance.Low));
        }
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            _ = StopEngineAsync();
            return StartCommandResult.NotSticky;
        }

        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(this, ChannelId)
            .SetSmallIcon(Android.Resource.Drawable.IcMediaPlay)
            .SetContentTitle("KiwaFish")
            .SetContentText("Servidor Jellyfin en ejecución")
            .SetContentIntent(open)
            .SetOngoing(true)
            .Build();
        StartForeground(NotificationId, notification);

        if (_lifetime is null)
        {
            var lifetime = new CancellationTokenSource();
            _lifetime = lifetime;
            KiwaFishDiagnostics.Append(this, "SERVICE START requested");
            SetState("STARTING", "Cargando runtime y servidor Jellyfin…");
            _ = Task.Run(() => StartEngineAsync(lifetime.Token));
        }
        return StartCommandResult.NotSticky;
    }

    private async Task StartEngineAsync(CancellationToken token)
    {
        try
        {
            await JellyfinEmbeddedRuntime.StartAsync(this, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            SetState("READY", "La pantalla de arranque o Jellyfin está disponible.");
            await JellyfinEmbeddedRuntime.MonitorAsync(token).ConfigureAwait(false);
        }
        catch (System.OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            KiwaFishDiagnostics.Append(this, $"SERVER FAULT: {ex}");
            SetState("FAULTED", ex.ToString());
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
        }
    }

    private async Task StopEngineAsync()
    {
        var failed = false;
        SetState("STOPPING", "Cerrando host y base de datos…");
        try
        {
            _lifetime?.Cancel();
            await JellyfinEmbeddedRuntime.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failed = true;
            KiwaFishDiagnostics.Append(this, $"SERVER STOP FAULT: {ex}");
            SetState("FAULTED", ex.ToString());
        }
        finally
        {
            _lifetime?.Dispose();
            _lifetime = null;
            if (!failed) SetState("STOPPED", "");
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
        }
    }

    public override void OnDestroy()
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _ = StopRuntimeAfterDestroyAsync();
        base.OnDestroy();
    }

    private static async Task StopRuntimeAfterDestroyAsync()
    {
        try
        {
            await JellyfinEmbeddedRuntime.StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // The service is already being destroyed; startup/shutdown failures are
            // reported through the persisted service state when an activity is alive.
        }
    }

    public override IBinder? OnBind(Intent? intent) => null;

    private void SetState(string state, string detail)
    {
        GetSharedPreferences(PrefsName, FileCreationMode.Private)?.Edit()
            ?.PutString("state", state)?.PutString("detail", detail)?.Apply();
    }
}
