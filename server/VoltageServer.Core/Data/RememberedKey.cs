using System.Diagnostics;
using System.Security.Cryptography;

namespace VoltageServer.Data;

/// <summary>
/// "Remember on this computer": keeps the data key so the server starts without the master password.
/// <list type="bullet">
/// <item>Windows: protected with DPAPI for the Windows account (remembered.key).</item>
/// <item>macOS: stored in the login keychain (service "Voltage Server", account "data-key").</item>
/// <item>Linux: stored in the desktop's keyring (GNOME Keyring, KWallet) with <c>secret-tool</c>. Without it the
/// key isn't remembered at all, rather than left in a plain file next to the data it protects.</item>
/// </list>
/// The master password itself is never stored.
/// </summary>
internal static class RememberedKey
{
    private static readonly byte[] Entropy = "VoltageServer.remembered.v1"u8.ToArray();
    private const string Service = "Voltage Server";
    private static string Account => "data-key" + ServerPaths.InstanceSuffix;
    private static string WindowsPath => Path.Combine(ServerPaths.LocalDir, "remembered.key");

    /// <summary>False only on a Linux computer without secret-tool.</summary>
    public static bool IsSupported => !OperatingSystem.IsLinux() || SecretTool != null;

    private static string? SecretTool { get; } = OperatingSystem.IsLinux()
        ? (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Append("/usr/bin").Select(d => Path.Combine(d, "secret-tool")).FirstOrDefault(File.Exists)
        : null;

    public static bool Exists
    {
        get
        {
            if (OperatingSystem.IsWindows()) return File.Exists(WindowsPath);
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) return Load() != null;
            return false;
        }
    }

    public static byte[]? Load()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return File.Exists(WindowsPath)
                    ? ProtectedData.Unprotect(File.ReadAllBytes(WindowsPath), Entropy, DataProtectionScope.CurrentUser)
                    : null;
            if (OperatingSystem.IsMacOS())
            {
                var (code, output) = Security("find-generic-password", "-s", Service, "-a", Account, "-w");
                return code == 0 && output.Trim().Length > 0 ? Convert.FromBase64String(output.Trim()) : null;
            }
            if (SecretTool != null)
            {
                var (code, output, _) = Keyring(null, "lookup", "service", Service, "account", Account);
                return code == 0 && output.Trim().Length > 0 ? Convert.FromBase64String(output.Trim()) : null;
            }
        }
        catch { /* treat as not remembered */ }
        return null;
    }

    public static void Save(byte[] key)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(ServerPaths.LocalDir);
            File.WriteAllBytes(WindowsPath, ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser));
        }
        else if (OperatingSystem.IsMacOS())
        {
            // -U updates an existing item. The key is passed to Apple's own `security` tool; it is base64
            // of random bytes, never the master password.
            var (code, output) = Security("add-generic-password", "-U", "-s", Service, "-a", Account, "-l", "Voltage Server data key",
                "-w", Convert.ToBase64String(key));
            if (code != 0) throw new IOException("Couldn't save to the keychain: " + output.Trim());
        }
        else if (OperatingSystem.IsLinux())
        {
            if (SecretTool == null) throw new IOException("Remembering the key needs secret-tool (package libsecret-tools or libsecret).");
            // The key goes through standard input, so it's never on a command line.
            var (code, _, error) = Keyring(Convert.ToBase64String(key), "store", "--label=Voltage Server data key", "service", Service, "account", Account);
            if (code != 0) throw new IOException("Couldn't save to the keyring. " + error.Trim());
        }
    }

    public static void Delete()
    {
        if (OperatingSystem.IsWindows()) { if (File.Exists(WindowsPath)) SecureData.Shred(WindowsPath); }
        else if (OperatingSystem.IsMacOS()) Security("delete-generic-password", "-s", Service, "-a", Account);
        else if (SecretTool != null) Keyring(null, "clear", "service", Service, "account", Account);
    }

    /// <summary>Runs secret-tool. The desktop may ask to unlock the keyring meanwhile, so it gets two minutes.</summary>
    private static (int Code, string Output, string Error) Keyring(string? input, params string[] args)
    {
        var psi = new ProcessStartInfo(SecretTool!) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        try { p.StandardInput.Write(input); p.StandardInput.Close(); }
        catch (IOException) { /* it ended early; the exit code tells why */ }
        var (output, error) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        if (!p.WaitForExit(120_000)) { p.Kill(); return (-1, "", "The keyring didn't answer."); }
        return (p.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }

    private static (int Code, string Output) Security(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/security") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(10_000);
        return (p.ExitCode, output);
    }
}
