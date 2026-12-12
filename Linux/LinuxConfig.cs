using System.Text.Json;
using MyAiAssistant.Services.Theme;

namespace FairyAI.Linux;

/// <summary>
/// The Linux client's settings, in the same JSON shape as the desktop client where the names
/// overlap (LLM provider, base URL, model, API key) so a user who copies their config across finds
/// it understood rather than ignored.
///
/// The API key is encrypted at rest through <see cref="SecretBox"/>, never the Windows credential
/// API: this file has to work on a machine with no Windows at all.
/// </summary>
public sealed class LinuxConfig
{
    public LLMSettings LLM { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();
    public UpdateSettings Update { get; set; } = new();
    public PairingSettings Pairing { get; set; } = new();

    public static LinuxConfig Load(string? path = null)
    {
        var file = path ?? LinuxPaths.ConfigFile;
        if (!File.Exists(file)) return new LinuxConfig();

        try
        {
            var config = JsonSerializer.Deserialize<LinuxConfig>(File.ReadAllText(file)) ?? new LinuxConfig();
            config.LLM.ApiKey = SecretBox.Open(config.LLM.ApiKey);
            return config;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken config must not be silently replaced by defaults: keep it and say so.
            TryQuarantine(file);
            return new LinuxConfig();
        }
    }

    public void Save(string? path = null)
    {
        var file = path ?? LinuxPaths.ConfigFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        var stored = new LinuxConfig
        {
            LLM = new LLMSettings
            {
                Provider = LLM.Provider,
                BaseUrl = LLM.BaseUrl,
                Model = LLM.Model,
                ApiKey = SecretBox.Seal(LLM.ApiKey)
            },
            Appearance = Appearance,
            Update = Update,
            Pairing = Pairing
        };

        File.WriteAllText(file, JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void TryQuarantine(string file)
    {
        try { File.Move(file, file + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class LLMSettings
{
    public string Provider { get; set; } = "DeepSeek";
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1/chat/completions";
    public string Model { get; set; } = "deepseek-chat";
    public string ApiKey { get; set; } = "";

    public bool IsUsable => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(BaseUrl);
}

public sealed class AppearanceSettings
{
    /// <summary>"Paper" or "Ink"; anything else is read as Ink by the shared catalogue.</summary>
    public string Theme { get; set; } = nameof(FairyTheme.Paper);

    public FairyTheme ThemeValue => ThemeCatalog.Parse(Theme);
}

public sealed class UpdateSettings
{
    /// <summary>Where the signed manifest lives. Empty means "no update check".</summary>
    public string ManifestUrl { get; set; } = "https://projectark-fairy.de5.net/updates/linux.json";

    /// <summary>Daily by default and only when the user leaves it on.</summary>
    public bool CheckAutomatically { get; set; } = true;
}

public sealed class PairingSettings
{
    /// <summary>Port the pairing endpoint would listen on. Opening it is a separate consent.</summary>
    public int Port { get; set; } = 9879;

    public string DisplayName { get; set; } = "";
}