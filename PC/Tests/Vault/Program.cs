using System.Security.Cryptography;
using System.Text;
using MyAiAssistant.Services.Vault;

namespace Vault.Tests;

/// <summary>
/// Pins the sync vault's security boundary: what leaves the machine is ciphertext, the key that can
/// open it lives only in the user's memory or on the user's paper, and losing both really does mean
/// the data is gone — there is no reset path, no recovery column and no server-side copy of the key.
///
/// A wrong key and an edited blob must also be distinguishable, because one means "check your
/// password" and the other means "assume tampering".
/// </summary>
internal static class Program
{
    private const int Iterations = VaultCrypto.MinIterations; // the floor, to keep the suite quick
    private const string Password = "correct horse battery staple";
    private const string Secret = "仙灵-机密-private-session-body-9f2a";

    private static int _checks;

    private static int Main()
    {
        try
        {
            KeyMaterialChecks();
            EnvelopeChecks();
            TamperChecks();
            LockAndCacheChecks();
            StorageAndConflictChecks();
            RecoveryPolicyChecks();

            Console.WriteLine($"All {_checks} vault checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAILED: " + ex.Message);
            return 1;
        }
    }

    private static void KeyMaterialChecks()
    {
        var vault = VaultSession.Create(Password, out var recoveryKey, Iterations);

        Check(recoveryKey.Length == 39, $"recovery key should be 8 groups of 4 (got '{recoveryKey}')");
        Check(recoveryKey.Split('-').Length == 8, "recovery key should have eight groups");
        Check(recoveryKey.All(c => c == '-' || (c >= 'A' && c <= 'Z') || (c >= '2' && c <= '7')),
            "recovery key should only use the base32 alphabet");

        var envelope = vault.SealText("session-1", 1, Secret);
        CheckEqual(Secret, vault.OpenText(envelope), "password unlock round-trip");

        // The same secret unlocked with the recovery key, which never touches the account or password.
        using var viaRecovery = VaultSession.Unlock(vault.Header, recoveryKey.ToLowerInvariant().Replace('-', ' '));
        CheckEqual(Secret, viaRecovery.OpenText(envelope), "recovery-key unlock round-trip");

        var viaHeaderJson = VaultSession.Unlock(VaultHeader.FromJson(vault.Header.ToJson()), Password);
        CheckEqual(Secret, viaHeaderJson.OpenText(envelope), "unlock from a re-parsed header");
        CheckEqual(vault.Header.VaultId, viaHeaderJson.Header.VaultId, "header round-trip keeps the vault id");
        CheckEqual(Iterations, viaHeaderJson.Header.KdfIterations, "header records the iteration count");

        ExpectFailure(VaultFailure.WrongKeyMaterial, () => VaultSession.Unlock(vault.Header, "wrong password"), "wrong password");
        ExpectFailure(VaultFailure.WrongKeyMaterial, () => VaultSession.Unlock(vault.Header, ""), "empty secret");

        // A password that merely looks like a recovery key is still just a wrong password.
        ExpectFailure(VaultFailure.WrongKeyMaterial,
            () => VaultSession.Unlock(vault.Header, "AAAA-BBBB-CCCC-DDDD-EEEE-FFFF-GGGG-HHHH"), "plausible-looking recovery key");

        CheckThrows<ArgumentException>(() => VaultSession.Create("short", out _), "password shorter than 8 characters");
        CheckThrows<ArgumentOutOfRangeException>(() => VaultSession.Create(Password, out _, 1000), "weakened PBKDF2 iteration count");

        var weakHeader = VaultHeader.FromJson(vault.Header.ToJson());
        weakHeader.KdfIterations = 1000;
        ExpectFailure(VaultFailure.CorruptHeader, () => VaultSession.Unlock(weakHeader, Password), "header claiming 1000 iterations");

        var futureHeader = VaultHeader.FromJson(vault.Header.ToJson());
        futureHeader.Version = 99;
        ExpectFailure(VaultFailure.UnsupportedVersion, () => VaultSession.Unlock(futureHeader, Password), "vault from a newer build");
    }

    private static void EnvelopeChecks()
    {
        var vault = VaultSession.Create(Password, out _, Iterations);
        var envelope = vault.SealText("session-1", 7, Secret);

        Check(!envelope.Ciphertext.Contains("仙灵"), "ciphertext must not contain the plaintext");

        // Base64 alone would hide the text without protecting it, so compare bytes, not strings.
        var cipherBytes = Convert.FromBase64String(envelope.Ciphertext);
        var plainBytes = Encoding.UTF8.GetBytes(Secret);
        Check(!cipherBytes.SequenceEqual(plainBytes), "ciphertext bytes must differ from the plaintext bytes");
        Check(IndexOf(cipherBytes, plainBytes) < 0, "plaintext must not appear verbatim anywhere in the ciphertext");

        Check(envelope.Revision == 7, "envelope records the revision");
        Check(envelope.Nonce.Length > 0 && envelope.Tag.Length > 0, "envelope carries nonce and tag");

        var again = vault.SealText("session-1", 7, Secret);
        Check(again.Nonce != envelope.Nonce, "two seals of the same text must not reuse a nonce");
        Check(again.Ciphertext != envelope.Ciphertext, "GCM with a fresh nonce must not repeat ciphertext");

        var parsed = VaultEnvelope.FromJson(envelope.ToJson());
        CheckEqual(Secret, vault.OpenText(parsed), "envelope JSON round-trip");

        var payload = RandomNumberGenerator.GetBytes(256 * 1024);
        CheckEqual(Convert.ToBase64String(payload), Convert.ToBase64String(vault.Open(vault.Seal("blob", 1, payload))),
            "256 KiB payload round-trip");

        CheckThrows<ArgumentException>(() => vault.SealText("", 1, Secret), "empty item id");

        // The header is public: it must not carry the password, the secret, or the master key.
        var headerJson = vault.Header.ToJson();
        Check(!headerJson.Contains(Password), "header must not contain the vault password");
        Check(!headerJson.Contains(Secret), "header must not contain session content");
        Check(!headerJson.Contains("仙灵"), "header must not contain any session text");
        Check(headerJson.Contains("KdfIterations"), "header should describe how the key was derived");
    }

    private static void TamperChecks()
    {
        var vault = VaultSession.Create(Password, out _, Iterations);
        var envelope = vault.SealText("session-1", 3, Secret);

        var edited = VaultEnvelope.FromJson(envelope.ToJson());
        var bytes = Convert.FromBase64String(edited.Ciphertext);
        bytes[0] ^= 0xFF;
        edited.Ciphertext = Convert.ToBase64String(bytes);
        ExpectFailure(VaultFailure.Tampered, () => vault.Open(edited), "flipped ciphertext byte");

        var bumped = VaultEnvelope.FromJson(envelope.ToJson());
        bumped.Revision = 4;
        ExpectFailure(VaultFailure.Tampered, () => vault.Open(bumped), "revision rewritten without re-sealing");

        var otherVault = VaultSession.Create("another vault password", out _, Iterations);
        ExpectFailure(VaultFailure.Tampered, () => otherVault.Open(envelope), "envelope from a different vault");

        var brokenJson = "{ \"ItemId\": \"x\" }";
        ExpectFailure(VaultFailure.CorruptHeader, () => VaultEnvelope.FromJson(brokenJson), "envelope without ciphertext");
    }

    private static void LockAndCacheChecks()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"vault-{Guid.NewGuid():N}");

        try
        {
            var vault = VaultSession.Create(Password, out var recoveryKey, Iterations);
            VaultStorage.SaveHeader(directory, vault.Header);

            var envelope = vault.SealText("session-1", 1, Secret);
            var envelopePath = VaultStorage.SaveEnvelope(directory, envelope);
            var headerPath = Path.Combine(directory, VaultStorage.HeaderFileName);

            foreach (var file in new[] { envelopePath, headerPath })
            {
                var text = File.ReadAllText(file);
                Check(!text.Contains(Secret), $"{Path.GetFileName(file)} must not contain session content");
                Check(!text.Contains("仙灵"), $"{Path.GetFileName(file)} must not contain session text");
                Check(!text.Contains(Password), $"{Path.GetFileName(file)} must not contain the vault password");
            }

            vault.Lock();
            Check(vault.IsLocked, "Lock() should leave the vault locked");
            ExpectFailure(VaultFailure.Locked, () => vault.Open(envelope), "reading a sealed item while locked");

            // Signing out keeps the encrypted cache; the file is still there and still readable once unlocked.
            Check(File.Exists(envelopePath), "locking must not delete the encrypted cache");
            using var unlockedAgain = VaultSession.Unlock(VaultStorage.LoadHeader(directory), recoveryKey);
            CheckEqual(Secret, unlockedAgain.OpenText(VaultStorage.LoadEnvelope(envelopePath)),
                "cache readable again after re-unlock");

            CheckThrows<InvalidOperationException>(() => VaultStorage.Purge(directory, userConfirmed: false),
                "purging the cache without the second confirmation");
            Check(Directory.Exists(directory), "a refused purge must leave the cache alone");

            VaultStorage.Purge(directory, userConfirmed: true);
            Check(!Directory.Exists(directory), "a confirmed purge should remove the cache directory");

            CheckThrows<ArgumentException>(() => VaultStorage.SaveEnvelope(directory, new VaultEnvelope
            {
                ItemId = "../escape", Revision = 1, Nonce = "n", Tag = "t", Ciphertext = "c",
            }), "item id that would escape the vault directory");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static void StorageAndConflictChecks()
    {
        var vault = VaultSession.Create(Password, out _, Iterations);
        var local = vault.SealText("session-1", 2, Secret);
        var remote = vault.SealText("session-1", 2, Secret + " (edited on the other device)");
        var newer = vault.SealText("session-1", 3, Secret + " (later)");

        var onlyLocal = VaultConflictResolver.Merge(local, null);
        CheckEqual(1, onlyLocal.Envelopes.Count, "local-only merge keeps one version");
        Check(!onlyLocal.HasConflict, "local-only merge is not a conflict");

        var identical = VaultConflictResolver.Merge(local, VaultEnvelope.FromJson(local.ToJson()));
        CheckEqual(1, identical.Envelopes.Count, "identical versions collapse to one");
        Check(!identical.HasConflict, "identical versions are not a conflict");

        var divergent = VaultConflictResolver.Merge(local, remote);
        CheckEqual(2, divergent.Envelopes.Count, "divergent edits keep both versions");
        Check(divergent.HasConflict, "divergent edits are flagged as a conflict");
        Check(divergent.Envelopes.Contains(local) && divergent.Envelopes.Contains(remote),
            "neither side may be dropped silently");

        var advanced = VaultConflictResolver.Merge(local, newer);
        CheckEqual(2, advanced.Envelopes.Count, "a newer remote version still keeps the local one for review");
        Check(advanced.HasConflict, "revision gap is reported, not resolved by guessing");

        var nothing = VaultConflictResolver.Merge(null, null);
        CheckEqual(0, nothing.Envelopes.Count, "no versions means nothing to write");
    }

    private static void RecoveryPolicyChecks()
    {
        var text = string.Join("\n", VaultKeyPolicy.RecoveryLimits);
        Check(text.Contains("重置登录密码"), "policy must say a login-password reset recovers nothing");
        Check(text.Contains("恢复密钥"), "policy must talk about the recovery key");
        Check(text.Contains("不可恢复"), "policy must say the data is unrecoverable when both keys are lost");
        Check(text.Contains("本机加密缓存"), "policy must describe what signing out does to the local cache");

        // No recovery key was issued: there is no back door that guesses one.
        var noRecovery = VaultSession.Create(Password, out var unused, Iterations, issueRecoveryKey: false);
        CheckEqual("", unused, "no recovery key is handed out when the user declines one");
        Check(!noRecovery.Header.HasRecoveryKey, "header records that no recovery key exists");
        ExpectFailure(VaultFailure.WrongKeyMaterial,
            () => VaultSession.Unlock(noRecovery.Header, "AAAA-BBBB-CCCC-DDDD-EEEE-FFFF-GGGG-HHHH"),
            "a vault without a recovery key can never be opened by guessing one");
    }

    /// <summary>Boyer-Moore would be overkill for a 50-byte needle.</summary>
    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            var hit = true;
            for (var j = 0; j < needle.Length; j++)
                if (haystack[i + j] != needle[j]) { hit = false; break; }
            if (hit) return i;
        }
        return -1;
    }

    private static void ExpectFailure(VaultFailure expected, Action action, string name)
    {
        _checks++;
        try
        {
            action();
        }
        catch (VaultException ex)
        {
            if (ex.Failure == expected) return;
            throw new Exception($"{name}: expected {expected}, got {ex.Failure} ({ex.Message})");
        }
        throw new Exception($"{name}: expected {expected}, but nothing was thrown");
    }

    private static void CheckThrows<T>(Action action, string name) where T : Exception
    {
        _checks++;
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Exception($"{name}: expected {typeof(T).Name}, got {ex.GetType().Name} ({ex.Message})");
        }
        throw new Exception($"{name}: expected {typeof(T).Name}, but nothing was thrown");
    }

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (!condition) throw new Exception(name);
    }

    private static void CheckEqual<T>(T expected, T actual, string name)
    {
        _checks++;
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{name}: expected '{expected}', got '{actual}'");
    }
}
