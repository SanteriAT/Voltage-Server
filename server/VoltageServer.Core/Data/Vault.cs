using System.Security.Cryptography;
using System.Text.Json;

namespace VoltageServer.Data;

/// <summary>
/// The master password. All server data is encrypted with one random 256-bit data key; the vault
/// (<c>vault.key</c> in the data folder) holds that key locked with a key derived from the master
/// password (PBKDF2-SHA256, 600,000 iterations). The vault travels with the data folder and inside
/// every backup, so the data can be opened on any PC with the master password.
/// <para>"Remember on this computer" also keeps the data key in the Windows account (DPAPI) or the
/// macOS keychain or Linux keyring, so the server starts without asking (see <see cref="RememberedKey"/>).</para>
/// </summary>
public static class Vault
{
    public const int MinPasswordLength = 8;
    private const int Iterations = 600_000;
    private static readonly byte[] Aad = "VoltageServer.vault.v1"u8.ToArray();
    private static readonly byte[] LegacyEntropy = "VoltageServer.data-key.v1"u8.ToArray();

    public static string LocalDir => ServerPaths.LocalDir;

    public static string VaultPath(string dataDir) => Path.Combine(dataDir, "vault.key");
    /// <summary>1.8.0 kept the key only under Windows DPAPI here.</summary>
    private static string LegacyKeyPath => Path.Combine(LocalDir, "data-key.bin");

    private sealed record VaultFile(int V, int Iterations, string Salt, string Nonce, string Tag, string Key, string Check);

    public static bool Exists(string dataDir) => File.Exists(VaultPath(dataDir));
    public static bool IsRemembered => RememberedKey.Exists;
    /// <summary>False on a Linux computer that has nowhere safe to keep the key.</summary>
    public static bool CanRemember => RememberedKey.IsSupported;

    /// <summary>The 1.8.0 key (DPAPI only), if this PC has one and no vault exists yet.</summary>
    public static byte[]? LegacyKey()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(LegacyKeyPath)) return null;
        try { return ProtectedData.Unprotect(File.ReadAllBytes(LegacyKeyPath), LegacyEntropy, DataProtectionScope.CurrentUser); }
        catch { return null; }
    }

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>A short value that identifies a data key without revealing it.</summary>
    private static string Check(byte[] key) => Convert.ToBase64String(HMACSHA256.HashData(key, "VoltageServer.key-check"u8));

    // ---- vault bytes (also embedded in backups) -----------------------------------------------

    public static byte[] Lock(byte[] key, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var kek = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var wrapped = new byte[key.Length];
        using (var aes = new AesGcm(kek, 16)) aes.Encrypt(nonce, key, wrapped, tag, Aad);
        CryptographicOperations.ZeroMemory(kek);
        var file = new VaultFile(1, Iterations, Convert.ToBase64String(salt), Convert.ToBase64String(nonce),
            Convert.ToBase64String(tag), Convert.ToBase64String(wrapped), Check(key));
        return JsonSerializer.SerializeToUtf8Bytes(file, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Returns the data key, or null if the password is wrong.</summary>
    public static byte[]? Open(byte[] vault, string password)
    {
        var f = JsonSerializer.Deserialize<VaultFile>(vault) ?? throw new InvalidDataException("Not a Voltage Server vault");
        var kek = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(f.Salt), f.Iterations, HashAlgorithmName.SHA256, 32);
        var wrapped = Convert.FromBase64String(f.Key);
        var key = new byte[wrapped.Length];
        try
        {
            using var aes = new AesGcm(kek, 16);
            aes.Decrypt(Convert.FromBase64String(f.Nonce), wrapped, Convert.FromBase64String(f.Tag), key, Aad);
            return key;
        }
        catch (AuthenticationTagMismatchException) { return null; }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    /// <summary>True if <paramref name="key"/> is the key this vault locks.</summary>
    public static bool Matches(byte[] vault, byte[] key)
    {
        var f = JsonSerializer.Deserialize<VaultFile>(vault);
        return f != null && CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(f.Check), Convert.FromBase64String(Check(key)));
    }

    // ---- the data folder's vault ----------------------------------------------------------------

    public static void Create(string dataDir, byte[] key, string password)
    {
        if (password.Length < MinPasswordLength) throw new ArgumentException($"The master password needs at least {MinPasswordLength} characters");
        Directory.CreateDirectory(dataDir);
        var path = VaultPath(dataDir);
        File.WriteAllBytes(path + ".tmp", Lock(key, password));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public static byte[]? Unlock(string dataDir, string password) => Open(File.ReadAllBytes(VaultPath(dataDir)), password);

    /// <summary>The remembered key, if this PC remembers one and it fits this data folder's vault.</summary>
    public static byte[]? TryRemembered(string dataDir)
    {
        if (!Exists(dataDir) || RememberedKey.Load() is not { } key) return null;
        try { return Matches(File.ReadAllBytes(VaultPath(dataDir)), key) ? key : null; }
        catch { return null; }
    }

    public static void Remember(byte[] key)
    {
        RememberedKey.Save(key);
        if (File.Exists(LegacyKeyPath)) SecureData.Shred(LegacyKeyPath);
    }

    public static void Forget()
    {
        RememberedKey.Delete();
        if (File.Exists(LegacyKeyPath)) SecureData.Shred(LegacyKeyPath);
    }
}
