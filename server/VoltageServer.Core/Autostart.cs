using System.Diagnostics;
using System.Security;

namespace VoltageServer;

/// <summary>
/// "Start Voltage Server when I sign in". On Windows: a value in the user's
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Run key. On macOS: a LaunchAgent in
/// ~/Library/LaunchAgents. On Linux: a .desktop file in ~/.config/autostart. All start the program with <see cref="Flag"/>, so it knows it was started
/// at sign-in. A test server (VOLTAGE_INSTANCE set) uses its own entry, so it never changes the real one.
/// </summary>
public static class Autostart
{
    /// <summary>Command-line flag added when the system starts the server at sign-in.</summary>
    public const string Flag = "--startup";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string RunValue => "Voltage Server" + ServerPaths.InstanceSuffix;
    // The Mac app's bundle ID (server-mac/Info.plist); a test server adds its instance name.
    private const string AgentBase = "fi.alaturkia.voltageserver";
    // Versions 1.11.0–1.14.x used this label; their log-in item is moved to the new one.
    private const string OldAgentBase = "app.voltage.server";
    private static string Suffix => ServerPaths.InstanceSuffix.Length > 0 ? "." + ServerPaths.InstanceSuffix : "";
    private static string AgentLabel => AgentBase + Suffix;
    private static string AgentDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
    private static string AgentPath => Path.Combine(AgentDir, AgentLabel + ".plist");
    private static string OldAgentPath => Path.Combine(AgentDir, OldAgentBase + Suffix + ".plist");

    private static string DesktopEntryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "autostart", "voltage-server" + Suffix + ".desktop");

    /// <summary>A program path as a quoted argument of a .desktop file's Exec line (Desktop Entry Specification).</summary>
    internal static string DesktopQuote(string path)
    {
        var s = new System.Text.StringBuilder("\"");
        foreach (var c in path)
        {
            if (c is '"' or '`' or '$' or '\\') s.Append("\\\\"); // one backslash for Exec, doubled for the file format
            s.Append(c == '\\' ? "\\\\" : c == '%' ? "%%" : c.ToString());
        }
        return s.Append('"').ToString();
    }

    /// <summary>True when this run was started by the system at sign-in.</summary>
    public static bool StartedAtSignIn(IEnumerable<string> args) => args.Contains(Flag, StringComparer.OrdinalIgnoreCase);

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>True when sign-in starts this copy of the program.</summary>
    public static bool IsEnabled
    {
        get
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                    return key?.GetValue(RunValue) is string cmd && cmd.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
                }
                if (OperatingSystem.IsMacOS())
                    return File.Exists(AgentPath) && File.ReadAllText(AgentPath).Contains(SecurityElement.Escape(Target()));
                if (OperatingSystem.IsLinux())
                    return File.Exists(DesktopEntryPath) && File.ReadAllText(DesktopEntryPath).Contains("Exec=" + DesktopQuote(Environment.ProcessPath!) + " ");
            }
            catch { /* treat as off */ }
            return false;
        }
    }

    /// <summary>Turns starting at sign-in on or off for the program that's running now.</summary>
    public static void Set(bool on)
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" {Flag}");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (!on)
            {
                if (File.Exists(AgentPath)) File.Delete(AgentPath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(AgentPath)!);
            // Inside an .app bundle, open the bundle so macOS treats it as the app (Dock, menu bar, keychain).
            var target = Target();
            var program = target.EndsWith(".app", StringComparison.Ordinal)
                ? new[] { "/usr/bin/open", "-a", target, "--args", Flag }
                : new[] { target, Flag };
            var argsXml = string.Concat(program.Select(a => $"\n        <string>{SecurityElement.Escape(a)}</string>"));
            File.WriteAllText(AgentPath, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0">
                <dict>
                    <key>Label</key>
                    <string>{SecurityElement.Escape(AgentLabel)}</string>
                    <key>ProgramArguments</key>
                    <array>{argsXml}
                    </array>
                    <key>RunAtLoad</key>
                    <true/>
                    <key>ProcessType</key>
                    <string>Interactive</string>
                </dict>
                </plist>
                """);
        }
        else if (OperatingSystem.IsLinux())
        {
            if (!on)
            {
                if (File.Exists(DesktopEntryPath)) File.Delete(DesktopEntryPath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopEntryPath)!);
            File.WriteAllText(DesktopEntryPath, $"""
                [Desktop Entry]
                Type=Application
                Name=Voltage Server
                Exec={DesktopQuote(Environment.ProcessPath!)} {Flag}
                Icon=voltage-server
                Terminal=false
                X-GNOME-Autostart-enabled=true

                """.ReplaceLineEndings("\n"));
        }
        else throw new PlatformNotSupportedException("Starting at sign-in isn't supported on this system.");
    }

    /// <summary>The .app bundle when running inside one, otherwise the program itself.</summary>
    private static string Target()
    {
        var exe = Environment.ProcessPath!;
        var i = exe.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal);
        return i >= 0 ? exe[..(i + 4)] : exe;
    }

    /// <summary>
    /// After an update moved or renamed the program, points an existing entry at this copy so sign-in keeps
    /// starting the current version. Does nothing when starting at sign-in is off.
    /// </summary>
    public static void RefreshIfEnabledElsewhere()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
                if (key?.GetValue(RunValue) is string && !IsEnabled) Set(true);
            }
            else if (OperatingSystem.IsMacOS())
            {
                // A log-in item from before the bundle ID changed: replace it with one under the new label.
                if (File.Exists(OldAgentPath))
                {
                    File.Delete(OldAgentPath);
                    Set(true);
                }
                else if (File.Exists(AgentPath) && !IsEnabled) Set(true);
            }
            else if (OperatingSystem.IsLinux() && File.Exists(DesktopEntryPath) && !IsEnabled) Set(true);
        }
        catch (Exception ex) { Debug.WriteLine("Autostart refresh: " + ex.Message); }
    }
}
