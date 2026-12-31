using System.IO;
using System.Text.Json;

namespace MyAiAssistant.Services;

/// <summary>
/// The user's auto-update choice. Kept in its own small file instead of ConfigManager: an
/// update setting must survive a broken or future config schema, and a corrupted value here
/// must never stop the app from starting.
/// </summary>
public sealed class UpdatePreferences
{
    /// <summary>
    /// Default on: the user asked for automatic updates. Off still allows checking and a
    /// manual download from the update window; it only disables the automatic download and
    /// the install-on-exit step.
    /// </summary>
    public bool AutoUpdate { get; set; } = true;
}

public static class UpdatePreferenceStore
{
    public const string FileName = "update-settings.json";

    public static UpdatePreferences Load(string directory)
    {
        var preferences = new UpdatePreferences();
        try
        {
            var path = Path.Combine(directory, FileName);
            if (!File.Exists(path)) return preferences;
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return preferences;
            if (document.RootElement.TryGetProperty("autoUpdate", out var auto) &&
                auto.ValueKind is JsonValueKind.True or JsonValueKind.False)
                preferences.AutoUpdate = auto.GetBoolean();
            return preferences;
        }
        catch (Exception)
        {
            // A damaged preferences file falls back to the default rather than blocking updates.
            return new UpdatePreferences();
        }
    }

    public static bool Save(string directory, UpdatePreferences preferences)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, FileName);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { autoUpdate = preferences.AutoUpdate });
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes);
                    file.Flush(true);
                }
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
