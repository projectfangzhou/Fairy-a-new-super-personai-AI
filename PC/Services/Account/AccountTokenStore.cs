using System.IO;
using System.Text;
using System.Text.Json;

namespace MyAiAssistant.Services.Account;

/// <summary>
/// Encrypts the stored session before it touches the disk. In the app this is
/// <see cref="ApiKeyProtector"/> (AES-256-GCM with a key file beside the executable); tests pass
/// their own, so the store's real behaviour can be exercised without writing key files.
/// </summary>
public interface ISecretSealer
{
    string Seal(string plaintext);

    /// <summary>Empty when the secret cannot be opened right now (locked store, wrong key).</summary>
    string Open(string ciphertext);

    bool IsLocked { get; }
}

/// <summary>The app's existing protector, wrapped so the store does not depend on a static.</summary>
public sealed class ApiKeySecretSealer : ISecretSealer
{
    public static ApiKeySecretSealer Shared { get; } = new();

    public string Seal(string plaintext) => ApiKeyProtector.Protect(plaintext);

    public string Open(string ciphertext) => ApiKeyProtector.Unprotect(ciphertext);

    public bool IsLocked => ApiKeyProtector.IsLocked();
}

/// <summary>
/// Where the sign-in session lives between runs: the user's app-data directory, encrypted with the
/// app's existing secret store. It protects against a readable config file, a backup or a log
/// scrape; it does not protect against someone who can already read files next to the app. The
/// token is revocable on the server, which is what keeps that acceptable.
/// </summary>
public sealed class AccountTokenStore
{
    private const string FileName = "account-session.dat";

    private readonly ISecretSealer _sealer;

    public AccountTokenStore(string? directory = null, ISecretSealer? sealer = null)
    {
        Directory = directory ?? DefaultDirectory;
        FilePath = Path.Combine(Directory, FileName);
        _sealer = sealer ?? ApiKeySecretSealer.Shared;
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FairyAI", "account");

    public string Directory { get; }

    public string FilePath { get; }

    /// <summary>Why the last load returned nothing, when it was not simply "no file".</summary>
    public string? LastError { get; private set; }

    public bool Save(AccountSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        LastError = null;

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var payload = JsonSerializer.Serialize(new StoredSession(
                session.AccessToken, session.RefreshToken, session.ExpiresAt,
                session.UserId, session.Email, session.EmailConfirmed));
            File.WriteAllText(FilePath, _sealer.Seal(payload), new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            LastError = "登录状态没能保存：" + ex.GetType().Name;
            return false;
        }
    }

    public AccountSession? Load()
    {
        LastError = null;
        if (!File.Exists(FilePath)) return null;

        string payload;
        try
        {
            var stored = File.ReadAllText(FilePath, Encoding.UTF8);
            payload = _sealer.Open(stored);
        }
        catch (Exception ex)
        {
            LastError = "登录状态读不出来：" + ex.GetType().Name;
            return null;
        }

        if (string.IsNullOrWhiteSpace(payload))
        {
            // The protector refuses (rather than lies) when its vault is locked out after repeated
            // failures. Say that, instead of reporting "signed out" and losing the refresh token.
            LastError = _sealer.IsLocked
                ? "凭据库暂时锁定，登录状态要等解锁后才能读出。"
                : "登录状态为空或无法解密。";
            return null;
        }

        try
        {
            var record = JsonSerializer.Deserialize<StoredSession>(payload);
            if (record is null || string.IsNullOrWhiteSpace(record.AccessToken)) return null;
            return new AccountSession(record.AccessToken, record.RefreshToken, record.ExpiresAt,
                record.UserId, record.Email, record.EmailConfirmed);
        }
        catch (JsonException ex)
        {
            LastError = "登录状态不是合法 JSON：" + ex.Message;
            return null;
        }
    }

    /// <summary>Removes the stored session. Used by sign-out; the encrypted sync cache is separate.</summary>
    public bool Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = "登录状态文件删不掉：" + ex.Message;
            return false;
        }
    }

    private sealed record StoredSession(
        string AccessToken,
        string RefreshToken,
        DateTimeOffset ExpiresAt,
        string UserId,
        string Email,
        bool EmailConfirmed);
}
