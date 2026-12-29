using Android.App;
using Android.Content;
using Android.OS;
using Android.Webkit;
using Android.Widget;
using Java.Interop;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Hosts upstream Jellyfin Web locally inside a restricted WebView (127.0.0.1:8096 only)
/// and adds a secondary Android SAF picker button without modifying Jellyfin Web upstream
/// or affecting laptop/remote browser sessions.
/// </summary>
[Activity(Name = "kiwafish.androidhost.JellyfinWebViewActivity", Exported = false, Label = "KiwaFish Web")]
public sealed class JellyfinWebViewActivity : Activity
{
    public const string AllowedOrigin = "http://127.0.0.1:8096";
    private const int RequestOpenSafTree = 4101;

    private WebView _webView = null!;
    private TextView _banner = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SafLibraryRegistry.Initialize(this);

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var pad = (int)(8 * Resources!.DisplayMetrics!.Density);
        bar.SetPadding(pad, pad, pad, pad);

        _banner = new TextView(this)
        {
            Text = "Jellyfin local (127.0.0.1:8096)",
            TextSize = 13,
            LayoutParameters = new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WrapContent, 1f)
        };
        bar.AddView(_banner);

        var backToApp = new Button(this) { Text = "Volver a KiwaFish" };
        backToApp.Click += (_, _) =>
        {
            _webView.StopLoading();
            Finish(); // Close only the WebView activity; keep the Jellyfin foreground service running.
        };
        bar.AddView(backToApp);

        var pickSaf = new Button(this) { Text = "+ SAF (KiwaSync)" };
        pickSaf.Click += (_, _) => OpenSafPicker();
        bar.AddView(pickSaf);

        root.AddView(bar);

        _webView = new WebView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MatchParent,
                0,
                1f)
        };

        var settings = _webView.Settings;
        settings.JavaScriptEnabled = true;
        settings.DomStorageEnabled = true;
        settings.DatabaseEnabled = true;
        settings.MediaPlaybackRequiresUserGesture = false;
        settings.AllowFileAccess = false;
        settings.AllowContentAccess = false;

        _webView.AddJavascriptInterface(new SafBridgeInterface(this), "KiwaFishSaf");
        _webView.SetWebViewClient(new LocalOnlyWebViewClient());
        _webView.LoadUrl(AllowedOrigin + "/");

        root.AddView(_webView);
        SetContentView(root);
    }

    internal void OpenSafPicker()
    {
        RunOnUiThread(() =>
        {
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
            StartActivityForResult(intent, RequestOpenSafTree);
        });
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != RequestOpenSafTree || resultCode != Result.Ok || data?.Data is not { } treeUri)
            return;

        try
        {
            ContentResolver?.TakePersistableUriPermission(treeUri, ActivityFlags.GrantReadUriPermission);
            var entry = SafLibraryRegistry.Register(this, treeUri);
            _banner.Text = $"SAF registrado: {entry.DisplayName}";
            var clipboard = (ClipboardManager?)GetSystemService(ClipboardService);
            clipboard?.PrimaryClip = ClipData.NewPlainText("KiwaFish SAF Path", entry.VirtualPath);

            _webView.EvaluateJavascript(
                BuildSafSelectionScript(entry.VirtualPath, entry.DisplayName),
                new SafJavascriptCallback(result =>
                {
                    var inserted = string.Equals(result?.Trim('"'), "filled", StringComparison.Ordinal);
                    var message = inserted
                        ? "Ruta SAF insertada en el campo activo de Jellyfin y copiada al portapapeles."
                        : "Carpeta SAF registrada y ruta copiada. Abre el selector de carpetas de Jellyfin y pulsa + SAF con ese selector abierto.";
                    Toast.MakeText(this, message, ToastLength.Long)?.Show();
                    KiwaFishDiagnostics.Append(this, $"SAF WEBVIEW selection delivered inserted={inserted} result={result ?? "null"} path='{entry.VirtualPath}'");
                }));
        }
        catch (Exception ex)
        {
            KiwaFishDiagnostics.Append(this, $"SAF PICK FAILED: {ex}");
            Toast.MakeText(this, $"No se pudo registrar la carpeta SAF: {ex.Message}", ToastLength.Long)?.Show();
        }
    }

    public override void OnBackPressed()
    {
        if (_webView.CanGoBack())
            _webView.GoBack();
        else
            base.OnBackPressed();
    }

    protected override void OnDestroy()
    {
        _webView.RemoveJavascriptInterface("KiwaFishSaf");
        _webView.Destroy();
        base.OnDestroy();
    }

    private static string BuildSafSelectionScript(string path, string name)
    {
        // Serialize values as JSON literals; never concatenate untrusted SAF names or
        // paths into executable JavaScript. Target Jellyfin 12.4's actual directory picker,
        // not an arbitrary text field such as the dashboard search box.
        var pathJson = System.Text.Json.JsonSerializer.Serialize(path);
        var nameJson = System.Text.Json.JsonSerializer.Serialize(name);

        return $$"""
            (() => {
                const detail = { path: {{pathJson}}, name: {{nameJson}} };
                window.dispatchEvent(new CustomEvent('kiwafish-saf-selected', { detail }));
                const target = document.querySelector('.directoryPicker #txtDirectoryPickerPath');
                if (!(target instanceof HTMLInputElement) ||
                    target.disabled || target.readOnly ||
                    target.type.toLowerCase() !== 'text' ||
                    target.getClientRects().length === 0) {
                    return 'directory-picker-not-open';
                }

                const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
                if (!setter) return 'value-setter-unavailable';

                setter.call(target, detail.path);
                target.dispatchEvent(new Event('input', { bubbles: true }));
                target.dispatchEvent(new Event('change', { bubbles: true }));
                return 'filled';
            })();
            """;
    }

    private sealed class SafJavascriptCallback : Java.Lang.Object, IValueCallback
    {
        private readonly Action<string?> _callback;

        public SafJavascriptCallback(Action<string?> callback) => _callback = callback;

        public void OnReceiveValue(Java.Lang.Object? value) => _callback(value?.ToString());
    }

    private sealed class SafBridgeInterface : Java.Lang.Object
    {
        private readonly JellyfinWebViewActivity _activity;

        public SafBridgeInterface(JellyfinWebViewActivity activity) => _activity = activity;

        [JavascriptInterface]
        [Export("openDocumentTree")]
        public void OpenDocumentTree()
        {
            var currentUrl = _activity._webView.Url ?? string.Empty;
            if (!IsAllowedOrigin(currentUrl))
                return;
            _activity.OpenSafPicker();
        }

        [JavascriptInterface]
        [Export("listRootsJson")]
        public string ListRootsJson()
        {
            var currentUrl = _activity._webView.Url ?? string.Empty;
            if (!IsAllowedOrigin(currentUrl))
                return "[]";
            var roots = SafLibraryRegistry.GetAll().Select(r => new
            {
                id = r.Id,
                name = r.DisplayName,
                path = r.VirtualPath,
                authority = r.Authority,
                status = SafLibraryRegistry.CheckAvailability(_activity, r).ToString()
            });
            return System.Text.Json.JsonSerializer.Serialize(roots);
        }
    }

    private static bool IsAllowedOrigin(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
               uri.Port == 8096 &&
               string.IsNullOrEmpty(uri.UserInfo);
    }

    private sealed class LocalOnlyWebViewClient : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
        {
            return !IsAllowedOrigin(request?.Url?.ToString());
        }
    }
}
