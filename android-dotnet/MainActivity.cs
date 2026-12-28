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
    private Handler _handler = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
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
        var open = new Button(this) { Text = "Abrir Jellyfin Web" };
        open.Click += (_, _) =>
        {
            StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse("http://127.0.0.1:8096")));
        };
        layout.AddView(open);

        var shareDiagnostics = new Button(this) { Text = "Compartir diagnóstico" };
        shareDiagnostics.Click += (_, _) =>
        {
            var send = new Intent(Intent.ActionSend);
            send.SetType("text/plain");
            send.PutExtra(Intent.ExtraSubject, "KiwaFish - diagnóstico Android");
            send.PutExtra(Intent.ExtraText, KiwaFishDiagnostics.BuildReport(this));
            StartActivity(Intent.CreateChooser(send, "Compartir diagnóstico de KiwaFish"));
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
