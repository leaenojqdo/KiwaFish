using Android.Content;

namespace KiwaFish.AndroidHost;

/// <summary>
/// Remote transcoding is deliberately opt-in. Direct Play and direct stream remain
/// available by default; this preference only permits Jellyfin to invoke FFmpeg
/// when the user explicitly enables it in the KiwaFish home screen.
/// </summary>
internal static class RemotePlaybackSettings
{
    private const string PreferencesName = "kiwafish_remote_playback";
    private const string AllowTranscodingKey = "allow_transcoding";

    public static bool IsTranscodingEnabled(Context context) =>
        context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)
            ?.GetBoolean(AllowTranscodingKey, false) == true;

    public static void SetTranscodingEnabled(Context context, bool enabled)
    {
        var preferences = context.GetSharedPreferences(PreferencesName, FileCreationMode.Private);
        var editor = preferences?.Edit();
        if (editor is null)
            return;

        editor.PutBoolean(AllowTranscodingKey, enabled);
        editor.Apply();
    }
}
