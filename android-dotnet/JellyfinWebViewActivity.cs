using Android.App;
using Android.Content;
using Android.OS;
using Android.Webkit;
using Android.Widget;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Hosts upstream Jellyfin Web locally and offers a native picker for active KiwaSync
/// HTTP/WebDAV servers. The picker writes an opaque KiwaSync catalogue identity into Jellyfin's
/// library path field; it does not request or retain Android storage permissions.
/// </summary>
[Activity(Name = "kiwafish.androidhost.JellyfinWebViewActivity", Exported = false, Label = "KiwaFish Web")]
public sealed class JellyfinWebViewActivity : Activity
{
    public const string AllowedOrigin = "http://127.0.0.1:8096";
    private WebView _webView = null!;
    private TextView _banner = null!;
    private Button _pickRemote = null!;
    private RemoteServerCatalog _remoteCatalog = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _remoteCatalog = new RemoteServerCatalog(this);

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
            Finish();
        };
        bar.AddView(backToApp);

        _pickRemote = new Button(this) { Text = "+ Remoto" };
        _pickRemote.Click += async (_, _) => await OpenRemotePickerAsync();
        bar.AddView(_pickRemote);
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

        _webView.SetWebViewClient(new LocalOnlyWebViewClient());
        _webView.LoadUrl(AllowedOrigin + "/");
        root.AddView(_webView);
        SetContentView(root);
    }

    private async Task OpenRemotePickerAsync()
    {
        _pickRemote.Enabled = false;
        try
        {
            var servers = (await Task.Run(() => _remoteCatalog.GetServers(forceRefresh: true)))
                .Where(server => server.IsActive).ToArray();
            if (servers.Length == 0)
            {
                Toast.MakeText(this,
                    "No hay servidores HTTP/WebDAV activos en KiwaSync. Inicia uno y vuelve a intentarlo.",
                    ToastLength.Long)?.Show();
                return;
            }

            var names = servers.Select(server => $"{server.Name} ({server.Protocol.ToUpperInvariant()})").ToArray();
            new AlertDialog.Builder(this)
                .SetTitle("Servidores activos de KiwaSync")
                .SetItems(names, (_, args) =>
                {
                    if (args.Which < 0 || args.Which >= servers.Length) return;
                    var server = servers[args.Which];
                    var remoteRootPath = new RemoteMediaIdentity(server.Id, string.Empty).ToUri();
                    InsertRemotePath(remoteRootPath, server.Name);
                })
                .SetNegativeButton("Cancelar", (_, _) => { })
                .Show();
        }
        catch (Exception ex)
        {
            KiwaFishDiagnostics.Append(this, $"REMOTE PICKER failed: {ex.GetType().Name}");
            Toast.MakeText(this, "No se pudo consultar KiwaSync. Comprueba que esté instalado y que sus servidores estén activos.", ToastLength.Long)?.Show();
        }
        finally
        {
            _pickRemote.Enabled = true;
        }
    }

    private void InsertRemotePath(string remoteIdentity, string displayName)
    {
        _banner.Text = $"KiwaSync: {displayName}";
        var clipboard = (ClipboardManager?)GetSystemService(ClipboardService);
        clipboard?.PrimaryClip = ClipData.NewPlainText("KiwaFish remote source", remoteIdentity);

        try
        {
            _webView.EvaluateJavascript(
                BuildRemoteSelectionScript(remoteIdentity),
                new RemoteJavascriptCallback(result =>
                {
                    var inserted = string.Equals(result?.Trim('"'), "filled", StringComparison.Ordinal);
                    var message = inserted
                        ? "Ruta remota insertada en el selector de carpetas de Jellyfin."
                        : "Ruta remota copiada. Abre el selector de carpetas de Jellyfin y vuelve a pulsar + Remoto.";
                    Toast.MakeText(this, message, ToastLength.Long)?.Show();
                    KiwaFishDiagnostics.Append(this, $"REMOTE WEBVIEW selection delivered inserted={inserted} result={result ?? "null"}");
                }));
        }
        catch (Exception ex)
        {
            KiwaFishDiagnostics.Append(this, $"REMOTE WEBVIEW delivery failed: {ex.GetType().Name}");
            Toast.MakeText(this, "Ruta remota copiada. Abre el selector de carpetas de Jellyfin y vuelve a pulsar + Remoto.", ToastLength.Long)?.Show();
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
        _webView.Destroy();
        base.OnDestroy();
    }

    private static string BuildRemoteSelectionScript(string path)
    {
        var pathJson = System.Text.Json.JsonSerializer.Serialize(path);
        return $$"""
            (() => {
                const selectedPath = {{pathJson}};
                const target = document.querySelector('.directoryPicker #txtDirectoryPickerPath');
                if (!(target instanceof HTMLInputElement) ||
                    target.disabled || target.readOnly ||
                    target.type.toLowerCase() !== 'text' ||
                    target.getClientRects().length === 0) {
                    return 'directory-picker-not-open';
                }
                const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
                if (!setter) return 'value-setter-unavailable';
                setter.call(target, selectedPath);
                target.dispatchEvent(new Event('input', { bubbles: true }));
                target.dispatchEvent(new Event('change', { bubbles: true }));
                return 'filled';
            })();
            """;
    }

    private sealed class RemoteJavascriptCallback : Java.Lang.Object, IValueCallback
    {
        private readonly Action<string?> _callback;
        public RemoteJavascriptCallback(Action<string?> callback) => _callback = callback;
        public void OnReceiveValue(Java.Lang.Object? value) => _callback(value?.ToString());
    }

    private static bool IsAllowedOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
        uri.Port == 8096 &&
        string.IsNullOrEmpty(uri.UserInfo);

    private sealed class LocalOnlyWebViewClient : WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request) =>
            !IsAllowedOrigin(request?.Url?.ToString());
    }
}
