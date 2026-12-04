using System.IO.Compression;
using VoltageServer.Data;

namespace VoltageServer;

/// <summary>
/// Backups of the data folder in Documents\Voltage Server Backups (<c>*.vltbak</c>).
/// <list type="bullet">
/// <item>Made automatically whenever a different Voltage Server version starts (before it touches the data),
/// and with "Back up now". The 15 newest are kept.</item>
/// <item>Format: "VLB2" + vault length (4 bytes) + the vault (the data key locked with the master password) +
/// the zip of the data folder encrypted with the data key. So a backup can be restored on any PC with the
/// master password that was set when it was made.</item>
/// <item>Older backups (plain zips before 1.8.0, key-only backups from 1.8.0) are converted on start.</item>
/// <item>A restore replaces the data folder at the next start, while the server isn't running.</item>
/// </list>
/// </summary>
public static class DataBackup
{
    public static string BackupDir => ServerPaths.BackupDir;

    private const int Keep = 15;
    private static readonly byte[] Magic = "VLB2"u8.ToArray();
    private static string PendingRestore => Path.Combine(Vault.LocalDir, "restore-pending.txt");

    /// <summary>Returns the backup file made, or null if none was needed.</summary>
    public static string? BeforeVersionChange(string dataDir, string version, SecureData secure)
    {
        UpgradeOldBackups(dataDir, secure);
        var marker = Path.Combine(dataDir, "version.txt");
        var previous = File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
        string? made = null;
        var hasData = File.Exists(Path.Combine(dataDir, "drinks.csv"));
        if (hasData && previous != version)
        {
            var from = string.IsNullOrEmpty(previous) ? "unversioned" : previous;
            made = Create(dataDir, secure, $"data-{from}-before-{version}-{DateTime.Now:yyyyMMdd-HHmmss}");
        }
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(marker, version);
        return made;
    }

    /// <summary>Zips and encrypts the data folder into a new backup; returns its path.</summary>
    public static string Create(string dataDir, SecureData secure, string name)
    {
        Directory.CreateDirectory(BackupDir);
        using var zip = new MemoryStream();
        ZipFile.CreateFromDirectory(dataDir, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
        var path = Path.Combine(BackupDir, name + ".vltbak");
        File.WriteAllBytes(path + ".tmp", Pack(File.ReadAllBytes(Vault.VaultPath(dataDir)), secure.Encrypt(zip.ToArray())));
        File.Move(path + ".tmp", path, overwrite: true);
        Prune();
        return path;
    }

    private static byte[] Pack(byte[] vault, byte[] encryptedZip)
    {
        var output = new byte[8 + vault.Length + encryptedZip.Length];
        Magic.CopyTo(output, 0);
        BitConverter.GetBytes(vault.Length).CopyTo(output, 4);
        vault.CopyTo(output, 8);
        encryptedZip.CopyTo(output, 8 + vault.Length);
        return output;
    }

    /// <summary>Splits a backup into its vault (null for 1.8.0 backups) and the encrypted zip.</summary>
    private static (byte[]? Vault, byte[] Body) Unpack(byte[] data)
    {
        if (data.Length > 8 && data.AsSpan(0, 4).SequenceEqual(Magic))
        {
            var len = BitConverter.ToInt32(data, 4);
            return (data[8..(8 + len)], data[(8 + len)..]);
        }
        return (null, data);
    }

    public static List<FileInfo> List() =>
        Directory.Exists(BackupDir)
            ? new DirectoryInfo(BackupDir).GetFiles("*.vltbak").OrderByDescending(f => f.LastWriteTimeUtc).ToList()
            : [];

    private static void Prune()
    {
        foreach (var old in List().Skip(Keep)) old.Delete();
    }

    /// <summary>
    /// Plain zips (before 1.8.0) are encrypted and shredded; 1.8.0 backups (data key only) get this
    /// data folder's vault added, so they can be opened on another PC with the master password.
    /// </summary>
    private static void UpgradeOldBackups(string dataDir, SecureData secure)
    {
        if (!Directory.Exists(BackupDir)) return;
        var vault = File.ReadAllBytes(Vault.VaultPath(dataDir));
        foreach (var zip in new DirectoryInfo(BackupDir).GetFiles("data-*.zip"))
        {
            var target = Path.ChangeExtension(zip.FullName, ".vltbak");
            File.WriteAllBytes(target + ".tmp", Pack(vault, secure.Encrypt(File.ReadAllBytes(zip.FullName))));
            File.Move(target + ".tmp", target, overwrite: true);
            File.SetLastWriteTimeUtc(target, zip.LastWriteTimeUtc);
            SecureData.Shred(zip.FullName);
        }
        foreach (var f in List())
        {
            var data = File.ReadAllBytes(f.FullName);
            if (Unpack(data).Vault != null || !secure.CanDecrypt(data)) continue;
            var time = f.LastWriteTimeUtc;
            var zip = MakePortable(secure.Decrypt(data), vault, secure);
            File.WriteAllBytes(f.FullName + ".tmp", Pack(vault, secure.Encrypt(zip)));
            File.Move(f.FullName + ".tmp", f.FullName, overwrite: true);
            File.SetLastWriteTimeUtc(f.FullName, time);
        }
    }

    /// <summary>
    /// Older backups hold the server's TLS key under Windows DPAPI (server-identity.bin), which only this
    /// PC can read. While still on this PC, re-encrypt it with the data key and add the vault, so the
    /// backup works on another PC and phones stay paired there.
    /// </summary>
    private static byte[] MakePortable(byte[] zip, byte[] vault, SecureData secure)
    {
        using var ms = new MemoryStream();
        ms.Write(zip);
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            var bin = archive.GetEntry("server-identity.bin");
            if (bin != null && OperatingSystem.IsWindows())
            {
                using var s = bin.Open();
                using var buf = new MemoryStream();
                s.CopyTo(buf);
                s.Dispose();
                try
                {
                    var pfx = System.Security.Cryptography.ProtectedData.Unprotect(buf.ToArray(), null,
                        System.Security.Cryptography.DataProtectionScope.CurrentUser);
                    bin.Delete();
                    using var w = archive.CreateEntry("server-identity.vlt").Open();
                    w.Write(secure.Encrypt(pfx));
                }
                catch (System.Security.Cryptography.CryptographicException) { /* made on another PC: leave it */ }
            }
            if (archive.GetEntry("vault.key") == null)
            {
                using var w = archive.CreateEntry("vault.key").Open();
                w.Write(vault);
            }
        }
        return ms.ToArray();
    }

    // ---- opening and restoring ---------------------------------------------------------------

    /// <summary>
    /// Opens a backup: with <paramref name="currentKey"/> if it fits, otherwise with the master password
    /// it was made with (asked via <paramref name="askPassword"/>; null = cancelled).
    /// Returns the zip bytes and the backup's data key.
    /// </summary>
    public static (byte[] Zip, byte[] Key, byte[]? Vault)? Open(string backup, byte[]? currentKey, Func<string, string?> askPassword)
    {
        var (vault, body) = Unpack(File.ReadAllBytes(backup));
        if (currentKey != null)
        {
            var mine = new SecureData("", currentKey);
            if (mine.CanDecrypt(body)) return (Check(mine.Decrypt(body)), currentKey, vault);
        }
        if (vault == null) throw new InvalidDataException("This backup was made before master passwords (1.8.0) and can only be opened on the PC that made it.");
        var prompt = "Enter the master password this backup was made with.";
        while (askPassword(prompt) is { } pw)
        {
            var key = Vault.Open(vault, pw);
            if (key != null) return (Check(new SecureData("", key).Decrypt(body)), key, vault);
            prompt = "That password doesn't open this backup. Try again.";
        }
        return null;
    }

    private static byte[] Check(byte[] zip)
    {
        using var test = new ZipArchive(new MemoryStream(zip));
        if (test.Entries.All(e => e.FullName != "drinks.csv")) throw new InvalidDataException("That backup doesn't contain Voltage Server data");
        return zip;
    }

    /// <summary>
    /// Replaces the data folder's contents with an opened backup (the server must not be running).
    /// If the backup's data has no vault inside (made by 1.8.0), the vault from the backup's header is used.
    /// </summary>
    public static void Extract(string dataDir, byte[] zip, byte[]? vault = null)
    {
        Directory.CreateDirectory(dataDir);
        foreach (var f in Directory.GetFiles(dataDir)) SecureData.Shred(f);
        foreach (var d in Directory.GetDirectories(dataDir)) Directory.Delete(d, recursive: true);
        using var archive = new ZipArchive(new MemoryStream(zip));
        archive.ExtractToDirectory(dataDir, overwriteFiles: true);
        if (vault != null && !Vault.Exists(dataDir)) File.WriteAllBytes(Vault.VaultPath(dataDir), vault);
    }

    /// <summary>Marks a backup to be restored at the next start.</summary>
    public static void ScheduleRestore(string backup) => File.WriteAllText(PendingRestore, backup);

    /// <summary>
    /// At startup, after the current data is unlocked: restores a scheduled backup. The current data is
    /// backed up first. Returns the restored file name and the restored data's key, or null.
    /// </summary>
    public static (string Name, byte[] Key)? RunPendingRestore(string dataDir, SecureData current, byte[] currentKey, Func<string, string?> askPassword)
    {
        if (!File.Exists(PendingRestore)) return null;
        var backup = File.ReadAllText(PendingRestore).Trim();
        File.Delete(PendingRestore);
        if (!File.Exists(backup)) return null;
        var opened = Open(backup, currentKey, askPassword);
        if (opened == null) return null;
        var currentVault = File.ReadAllBytes(Vault.VaultPath(dataDir));
        if (File.Exists(Path.Combine(dataDir, "drinks.csv")))
            Create(dataDir, current, $"data-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}");
        Extract(dataDir, opened.Value.Zip, opened.Value.Vault);
        // Data from before 1.9.0 has no vault inside; it uses the current key, so keep the current vault.
        if (!Vault.Exists(dataDir)) File.WriteAllBytes(Vault.VaultPath(dataDir), currentVault);
        return (Path.GetFileName(backup), opened.Value.Key);
    }
}
