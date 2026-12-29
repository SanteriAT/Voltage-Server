namespace VoltageServer;

/// <summary>
/// Where Voltage Server keeps its files. The same layout on Windows, macOS and Linux, so a data folder
/// or a backup can move between them:
/// <list type="bullet">
/// <item>Data: <c>Documents/Voltage Server</c></item>
/// <item>Backups: <c>Documents/Voltage Server Backups</c></item>
/// <item>Per-computer files (remembered key, pending restore): <c>%LOCALAPPDATA%\Voltage Server</c> on
/// Windows, <c>~/Library/Application Support/Voltage Server</c> on macOS, <c>~/.local/share/Voltage Server</c>
/// on Linux.</item>
/// </list>
/// The VOLTAGE_* environment variables point a test server at other folders; normal use never sets them.
/// </summary>
public static class ServerPaths
{
    private static string Documents =>
        OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            // The desktop's own documents folder, whose name depends on the language. DoNotVerify: it may not exist yet.
            : OperatingSystem.IsLinux()
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify)
            // On macOS, .NET's "MyDocuments" is the home folder itself.
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");

    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    public static string DataDir { get; } = Env("VOLTAGE_DATA_DIR", Path.Combine(Documents, "Voltage Server"));

    public static string BackupDir { get; } = Env("VOLTAGE_BACKUP_DIR", Path.Combine(Documents, "Voltage Server Backups"));

    public static string LocalDir { get; } = Env("VOLTAGE_LOCAL_DIR",
        OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Voltage Server")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "Voltage Server"));

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    /// <summary>Lets a second, test server run next to the real one.</summary>
    public static string InstanceSuffix { get; } = Environment.GetEnvironmentVariable("VOLTAGE_INSTANCE") ?? "";
}
