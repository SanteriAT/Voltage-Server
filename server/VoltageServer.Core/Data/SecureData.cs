using System.Security.Cryptography;
using System.Text;

namespace VoltageServer.Data;

/// <summary>
/// Encrypts everything that names a person (accounts, ratings, friends, security questions,
/// sign-ins, paired phones) so no file on disk contains a username in plain text.
/// <list type="bullet">
/// <item>Each table is stored as <c>&lt;name&gt;.vlt</c>: "VLT1" + 12-byte nonce + 16-byte tag + AES-256-GCM ciphertext of the CSV text.</item>
/// <item>The 256-bit key lives in <c>%LOCALAPPDATA%\Voltage Server\data-key.bin</c>, encrypted with
/// Windows DPAPI for this Windows account, so only this account on this PC can read the data.</item>
/// <item>Older plain-text <c>&lt;name&gt;.csv</c> files are read once, re-saved encrypted, then overwritten and deleted.</item>
/// </list>
/// Passwords and security answers were already stored only as salted PBKDF2 hashes; now even those hashes are encrypted.
/// </summary>
public sealed class SecureData
{
    private static readonly byte[] Magic = "VLT1"u8.ToArray();
    private readonly byte[] _key;

    public string DataDir { get; }

    /// <summary>%LOCALAPPDATA%\Voltage Server: per-PC files (remembered key, pending restore).</summary>
    public static string KeyDir => Vault.LocalDir;

    /// <param name="key">The data key, unlocked with the master password (see <see cref="Vault"/>).</param>
    public SecureData(string dataDir, byte[] key)
    {
        DataDir = dataDir;
        _key = key;
    }

    /// <summary>True if this key can open the file (e.g. a backup made with a different master password can't).</summary>
    public bool CanDecrypt(byte[] data)
    {
        try { Decrypt(data); return true; } catch { return false; }
    }

    // ---- raw bytes ---------------------------------------------------------------------------

    public byte[] Encrypt(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(_key, 16)) aes.Encrypt(nonce, plain, cipher, tag, Magic);
        var output = new byte[Magic.Length + nonce.Length + tag.Length + cipher.Length];
        Magic.CopyTo(output, 0);
        nonce.CopyTo(output, 4);
        tag.CopyTo(output, 16);
        cipher.CopyTo(output, 32);
        return output;
    }

    public byte[] Decrypt(byte[] data)
    {
        if (data.Length < 32 || !data.AsSpan(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Not a Voltage Server encrypted file");
        var plain = new byte[data.Length - 32];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(data.AsSpan(4, 12), data.AsSpan(32), data.AsSpan(16, 16), plain, Magic);
        return plain;
    }

    // ---- tables ------------------------------------------------------------------------------

    private string Encrypted(string name) => Path.Combine(DataDir, name + ".vlt");
    private string Legacy(string name) => Path.Combine(DataDir, name + ".csv");

    /// <summary>True while a plain-text <c>name.csv</c> from an older version still needs encrypting.</summary>
    public bool HasLegacy(string name) => File.Exists(Legacy(name)) && !File.Exists(Encrypted(name));

    public List<Dictionary<string, string>> Read(string name)
    {
        if (File.Exists(Encrypted(name)))
            return Csv.ReadText(Encoding.UTF8.GetString(Decrypt(File.ReadAllBytes(Encrypted(name)))));
        return Csv.ReadFile(Legacy(name)); // written by a version before 1.8.0
    }

    public void Write(string name, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var path = Encrypted(name);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Encrypt(Encoding.UTF8.GetBytes(Csv.ToText(header, rows))));
        File.Move(tmp, path, overwrite: true);
        if (File.Exists(Legacy(name))) Shred(Legacy(name));
    }

    /// <summary>Overwrites a file with zeros before deleting it (best effort; SSDs may keep old copies internally).</summary>
    public static void Shred(string path)
    {
        try
        {
            var len = new FileInfo(path).Length;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                var zeros = new byte[64 * 1024];
                for (long done = 0; done < len; done += zeros.Length)
                    fs.Write(zeros, 0, (int)Math.Min(zeros.Length, len - done));
                fs.Flush(true);
            }
        }
        catch { /* still delete below */ }
        File.Delete(path);
    }
}
