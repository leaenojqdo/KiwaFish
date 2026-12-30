using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace KiwaFish.AndroidHost;

[Activity(Name = "kiwafish.androidhost.MainActivity", MainLauncher = true, Exported = true, Label = "KiwaFish")]
public sealed class MainActivity : Activity
{
    private TextView _status = null!;
    private TextView _url = null!;
    private TextView _remoteSummary = null!;
    private RemoteServerCatalog _remoteCatalog = null!;
    private Handler _handler = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _remoteCatalog = new RemoteServerCatalog(this);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu &&
            CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != Android.Content.PM.Permission.Granted)
        {
            RequestPermissions(new[] { "android.permission.POST_NOTIFICATIONS" }, 2001);
        }
        _handler = new Handler(Looper.MainLooper!);

        var layout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var padding = (int)(20 * Resources!.DisplayMetrics!.Density);
        layout.SetPadding(padding, padding * 2, padding, padding);
        layout.AddView(new TextView(this) { Text = "KiwaFish", TextSize = 28, Typeface = Android.Graphics.Typeface.DefaultBold });
        layout.AddView(new TextView(this) { Text = "Servidor multimedia Jellyfin 12.4", TextSize = 15 });

        _status = new TextView(this) { Text = "Servidor detenido", TextSize = 16 };
        layout.AddView(_status);
        var start = new Button(this) { Text = "Iniciar Jellyfin" };
        start.Click += (_, _) =>
        {
            var intent = new Intent(this, typeof(KiwaFishServerService));
            intent.SetAction(KiwaFishServerService.ActionStart);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O) StartForegroundService(intent);
            else StartService(intent);
            _status.Text = "Iniciando Jellyfin… la primera ejecución puede tardar.";
            _handler.PostDelayed(new Java.Lang.Runnable(RefreshStatus), 1000);
        };
        layout.AddView(start);

        var stop = new Button(this) { Text = "Detener servidor" };
        stop.Click += (_, _) =>
        {
            var intent = new Intent(this, typeof(KiwaFishServerService));
            intent.SetAction(KiwaFishServerService.ActionStop);
            StartService(intent);
            _status.Text = "Solicitando apagado ordenado…";
            _handler.PostDelayed(new Java.Lang.Runnable(RefreshStatus), 1000);
        };
        layout.AddView(stop);

        _url = new TextView(this) { Text = "URL local: http://127.0.0.1:8096", TextSize = 16 };
        layout.AddView(_url);
        var openInApp = new Button(this) { Text = "Abrir Jellyfin (en la app)" };
        openInApp.Click += (_, _) =>
        {
            StartActivity(new Intent(this, typeof(JellyfinWebViewActivity)));
        };
        layout.AddView(openInApp);

        var open = new Button(this) { Text = "Abrir Jellyfin Web (navegador)" };
        open.Click += (_, _) =>
        {
            StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse("http://127.0.0.1:8096")));
        };
        layout.AddView(open);

        var refreshRemote = new Button(this) { Text = "Actualizar servidores KiwaSync" };
        refreshRemote.Click += (_, _) => RefreshRemoteSummary();
        layout.AddView(refreshRemote);

        _remoteSummary = new TextView(this) { Text = "Servidores HTTP/WebDAV de KiwaSync: consultando…", TextSize = 13 };
        layout.AddView(_remoteSummary);

        var remoteTranscoding = new Switch(this)
        {
            Text = "Permitir transcodificación remota",
            Checked = RemotePlaybackSettings.IsTranscodingEnabled(this)
        };
        remoteTranscoding.CheckedChange += (_, args) =>
        {
            RemotePlaybackSettings.SetTranscodingEnabled(this, args.IsChecked);
            Toast.MakeText(
                this,
                args.IsChecked
                    ? "Transcodificación remota activada. FFmpeg podrá usar CPU y memoria."
                    : "Transcodificación remota desactivada. Se prioriza Direct Play.",
                ToastLength.Short)?.Show();
        };
        layout.AddView(remoteTranscoding);
        layout.AddView(new TextView(this)
        {
            Text = "Desactivada por defecto. Actívala solo si necesitas convertir un vídeo que el reproductor no pueda reproducir directamente.",
            TextSize = 12
        });

        var shareDiagnostics = new Button(this) { Text = "Compartir diagnóstico" };
        shareDiagnostics.Click += (_, _) =>
        {
            try
            {
                shareDiagnostics.Enabled = false;
                var reportDirectory = Path.Combine(CacheDir!.AbsolutePath, "diagnostics");
                Directory.CreateDirectory(reportDirectory);
                var reportPath = Path.Combine(reportDirectory, "kiwafish-diagnostic.txt");
                File.WriteAllText(reportPath, KiwaFishDiagnostics.BuildReport(this), new System.Text.UTF8Encoding(false));

                var reportUri = Android.Net.Uri.Parse("content://" + PackageName + ".diagnostics/diagnostic");
                var send = new Intent(Intent.ActionSend);
                send.SetType("text/plain");
                send.PutExtra(Intent.ExtraSubject, "KiwaFish - diagnóstico Android");
                send.PutExtra(Intent.ExtraText, "Adjunto el informe de diagnóstico completo de KiwaFish.");
                send.PutExtra(Intent.ExtraStream, reportUri);
                send.ClipData = ClipData.NewUri(ContentResolver, "Diagnóstico KiwaFish", reportUri);
                send.AddFlags(ActivityFlags.GrantReadUriPermission);
                StartActivity(Intent.CreateChooser(send, "Compartir diagnóstico de KiwaFish"));
            }
            catch (Exception ex)
            {
                KiwaFishDiagnostics.Append(this, $"DIAGNOSTIC SHARE FAILED: {ex}");
                Toast.MakeText(this, $"No se pudo preparar el diagnóstico: {ex.Message}", ToastLength.Long)?.Show();
            }
            finally
            {
                shareDiagnostics.Enabled = true;
            }
        };
        layout.AddView(shareDiagnostics);

        layout.AddView(new TextView(this)
        {
            Text = "Acceso local únicamente en esta primera prueba. La interfaz web y el servidor son los componentes upstream de Jellyfin.",
            TextSize = 13
        });
        SetContentView(new ScrollView(this) { FillViewport = true }.Apply(v => v.AddView(layout)));
    }

    protected override void OnResume()
    {
        base.OnResume();
        RefreshStatus();
        RefreshRemoteSummary();
    }

    private async void RefreshRemoteSummary()
    {
        if (_remoteSummary is null || _remoteCatalog is null) return;
        _remoteSummary.Text = "Consultando servidores activos de KiwaSync…";
        try
        {
            var servers = (await Task.Run(() => _remoteCatalog.GetServers(forceRefresh: true)))
                .Where(server => server.IsActive).ToArray();
            if (IsFinishing || IsDestroyed) return;
            RunOnUiThread(() =>
            {
                _remoteSummary.Text = servers.Length == 0
                    ? "No hay servidores HTTP/WebDAV activos. Inicia uno en KiwaSync para añadir una biblioteca."
                    : "Servidores remotos disponibles:\n" + string.Join("\n", servers.Select(s =>
                        $"• {s.Name} [{s.Protocol.ToUpperInvariant()}]\n  {new RemoteMediaIdentity(s.Id, string.Empty).ToUri()}"));
            });
        }
        catch (Exception ex)
        {
            KiwaFishDiagnostics.Append(this, $"REMOTE CATALOG refresh failed: {ex.GetType().Name}");
            if (!IsFinishing && !IsDestroyed)
                RunOnUiThread(() => _remoteSummary.Text =
                    "KiwaSync no está disponible. Comprueba que esté instalado y que tenga servidores activos.");
        }
    }

    protected override void OnDestroy()
    {
        _handler?.RemoveCallbacksAndMessages(null);
        base.OnDestroy();
    }

    private void RefreshStatus()
    {
        var prefs = GetSharedPreferences(KiwaFishServerService.PrefsName, FileCreationMode.Private);
        var state = prefs?.GetString("state", "STOPPED") ?? "STOPPED";
        var detail = prefs?.GetString("detail", "") ?? "";
        _status.Text = state switch
        {
            "READY" => "La pantalla de arranque de Jellyfin o el servidor están disponibles.",
            "STARTING" => "Iniciando Jellyfin y sus migraciones…",
            "STOPPING" => "Deteniendo Jellyfin…",
            "FAULTED" => "Error al iniciar: " + detail,
            _ => "Servidor detenido"
        };
        _url.Text = state == "READY" ? "Jellyfin Web: http://127.0.0.1:8096" : "URL local: http://127.0.0.1:8096";
        if (!IsFinishing && state is "STARTING" or "STOPPING")
            _handler.PostDelayed(new Java.Lang.Runnable(RefreshStatus), 1000);
    }
}

internal static class ViewExtensions
{
    public static T Apply<T>(this T view, Action<T> action) { action(view); return view; }
}
