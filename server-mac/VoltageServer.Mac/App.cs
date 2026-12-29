using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using VoltageServer.Data;
using VoltageServer.Security;
using VoltageServer.Web;

namespace VoltageServer.Mac;

/// <summary>
/// Voltage Server for macOS and Linux. Starts the same way as the Windows server: unlock the data with the master
/// password (or the key remembered in the keychain), run a pending restore, back up if the version changed,
/// then start the HTTPS server and show the window. Closing the window keeps the server running in the
/// menu bar; Quit (menu bar icon or ⌘Q) stops it.
/// </summary>
public sealed class App : Application
{
    public static Store Store { get; private set; } = null!;
    public static SecureData Secure { get; private set; } = null!;
    public static byte[] DataKey { get; private set; } = [];
    public static ApiServer Server { get; private set; } = null!;
    public static ServerIdentity Identity { get; private set; } = null!;
    public static DeviceRegistry Devices { get; private set; } = null!;
    public static Pairing Pairing { get; private set; } = null!;
    public static AppSettings Settings { get; private set; } = null!;
    public static bool Exiting { get; private set; }
    public static WindowIcon? WindowIcon { get; private set; }

    public static string Version { get; } =
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0] ?? "?";

    public static string DataDir => ServerPaths.DataDir;

    /// <summary>Shown when a Linux computer has no secret-tool, so the key can't be remembered.</summary>
    public const string NoKeyringHint = "Remembering needs secret-tool: install the package libsecret-tools (Debian, Ubuntu) or libsecret (Fedora, Arch) and start Voltage Server again.";

    /// <summary>"Mac" on macOS, "PC" elsewhere: used in wording.</summary>
    public static string Machine => OperatingSystem.IsMacOS() ? "Mac" : "PC";

    private static IClassicDesktopStyleApplicationLifetime Desktop =>
        (IClassicDesktopStyleApplicationLifetime)Current!.ApplicationLifetime!;

    private MainWindow? _main;
    private TrayIcon? _tray;
    private System.Runtime.InteropServices.PosixSignalRegistration? _sigTerm;

    public override void Initialize()
    {
        Name = "Voltage Server";
        RequestedThemeVariant = ThemeVariant.Default; // follow the system's light/dark setting
        Styles.Add(new FluentTheme());
        // The gold accent of the phone apps instead of Fluent's default.
        foreach (var k in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorLight1" })
            Resources[k] = Avalonia.Media.Color.Parse("#B8901F");
        Resources["SystemAccentColorDark2"] = Avalonia.Media.Color.Parse("#8A6A1F");
        Resources["SystemAccentColorLight2"] = Avalonia.Media.Color.Parse("#D4AF6A");
        Resources["SystemAccentColorDark3"] = Avalonia.Media.Color.Parse("#6B5218");
        Resources["SystemAccentColorLight3"] = Avalonia.Media.Color.Parse("#E5CC94");
        try { WindowIcon = new WindowIcon(AssetLoader.Open(new Uri("avares://VoltageServer/Assets/VoltageServer.ico"))); }
        catch { /* no icon */ }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += (_, _) => Exiting = true; // ⌘Q / Quit in the app menu
            desktop.Exit += (_, _) => OnExit();
            // Signing out, or the Linux installer: stop the server properly instead of just ending.
            if (OperatingSystem.IsLinux())
                _sigTerm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM,
                    c => { c.Cancel = true; Dispatcher.UIThread.Post(Quit); });
            Dispatcher.UIThread.Post(() => _ = StartAsync());
        }
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen) ShowMainWindow(); }; // Dock icon clicked
        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync()
    {
        string? restored, notRemembered = null;
        try
        {
            Directory.CreateDirectory(DataDir);
            // 1) Unlock the data key: remembered in the keychain, or with the master password.
            var key = Vault.TryRemembered(DataDir);
            if (key == null)
            {
                var unlock = new UnlockWindow(DataDir);
                if (!await unlock.Run(null) || unlock.Key == null) { Shutdown(0); return; }
                key = unlock.Key;
                // A keyring that's locked or missing doesn't stop the server; it asks again next time.
                try { if (unlock.Remember) Vault.Remember(key); else Vault.Forget(); }
                catch (Exception ex) when (unlock.Remember) { notRemembered = ex.Message; }
                restored = unlock.RestoredFrom;
            }
            else restored = null;
            Secure = new SecureData(DataDir, key);

            // 2) A restore chosen in the window last time (may come with its own master password).
            var secure = Secure;
            var current = key;
            var pending = await Task.Run(() => DataBackup.RunPendingRestore(DataDir, secure, current, Ui.AskFromBackground(() => null, "Restore a backup")));
            if (pending != null)
            {
                restored = pending.Value.Name;
                if (!pending.Value.Key.AsSpan().SequenceEqual(key))
                {
                    key = pending.Value.Key;
                    Secure = new SecureData(DataDir, key);
                    if (Vault.IsRemembered) Vault.Remember(key);
                }
            }

            DataKey = key;
            DataBackup.BeforeVersionChange(DataDir, Version, Secure);
            Store = new Store(DataDir, SeedDir(), Secure);
            Identity = ServerIdentity.LoadOrCreate(DataDir, Secure);
            Devices = new DeviceRegistry(Secure);
            Pairing = new Pairing(Identity, Devices);
            Settings = AppSettings.Load(ServerPaths.SettingsPath);
        }
        catch (Exception ex)
        {
            await Dialogs.Message(null, "Voltage Server", "Couldn't open the data folder:\n" + DataDir + "\n\n" + ex.Message);
            Shutdown(1);
            return;
        }

        Server = new ApiServer(Store, Identity, Devices, Pairing, Version) { PublicAddress = () => Settings.PublicAddress };
        _main = new MainWindow();
        Desktop.MainWindow = _main;
        CreateTray();
        Autostart.RefreshIfEnabledElsewhere();
        // Start minimized: only the menu bar icon. Messages below still need the window, so show it for those.
        if (!Settings.StartMinimized || ServerIdentity.WasReplaced || restored != null || notRemembered != null) _main.Show();
        await _main.StartServerAsync(Settings.Port);
        if (notRemembered != null)
            await Dialogs.Message(_main, "Voltage Server", "The master password will be asked again the next time Voltage Server starts.\n\n" + notRemembered);
        if (ServerIdentity.WasReplaced)
            await Dialogs.Message(_main, "Voltage Server", "This data came from a PC with an older server key that only that PC could read, so Voltage Server made a new one.\n\n" +
                "Paired phones need to pair again (Phones → Pair a phone).");
        if (restored != null)
            await Dialogs.Message(_main, "Voltage Server", $"Restored the backup “{restored}”.\n\nAny data that was here before was saved as a new backup first.");
    }

    /// <summary>The starting drink list: next to the program, or in the .app bundle's Resources folder.</summary>
    private static string SeedDir()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "seed");
        if (Directory.Exists(beside)) return beside;
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "seed"));
    }

    // ---- menu bar (tray) icon -----------------------------------------------------------------

    private void CreateTray()
    {
        var open = new NativeMenuItem("Open Voltage Server");
        open.Click += (_, _) => ShowMainWindow();
        var pair = new NativeMenuItem("Pair a phone…");
        pair.Click += (_, _) => { ShowMainWindow(); _ = _main?.OpenPairing(); };
        var quit = new NativeMenuItem("Quit Voltage Server");
        quit.Click += (_, _) => _ = AskToQuit();
        _tray = new TrayIcon
        {
            Icon = WindowIcon,
            ToolTipText = "Voltage Server",
            Menu = new NativeMenu { Items = { open, pair, new NativeMenuItemSeparator(), quit } },
        };
        _tray.Clicked += (_, _) => { if (!OperatingSystem.IsMacOS()) ShowMainWindow(); };
        TrayIcon.SetIcons(this, [_tray]);
    }

    public static void SetTrayStatus(string status)
    {
        if (Current is App { _tray: { } t }) t.ToolTipText = "Voltage Server · " + status;
    }

    public static void ShowMainWindow()
    {
        if (Current is not App { _main: { } w }) return;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    /// <summary>Asks first, then stops the server (tray menu, and a button on Linux).</summary>
    public static async Task AskToQuit()
    {
        var main = (Current as App)?._main;
        var phones = Devices.All().Count;
        var msg = "Stop the server and quit?\n\n" + (phones > 0
            ? $"Your {phones} paired phone{(phones == 1 ? "" : "s")} can't connect until you start Voltage Server again."
            : "Phones can't connect until you start Voltage Server again.");
        if (!await Dialogs.Confirm(main?.IsVisible == true ? main : null, "Quit Voltage Server", msg, "Quit", "Cancel")) return;
        Quit();
    }

    /// <summary>Stops the server and ends the app (no confirmation).</summary>
    public static void Quit()
    {
        Exiting = true;
        Shutdown(0);
    }

    private static void Shutdown(int code) => Desktop.Shutdown(code);

    /// <summary>Quits and starts again a moment later (after this one has let go of its port and lock).</summary>
    public static void Restart()
    {
        var exe = Environment.ProcessPath!;
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
            psi = new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & start \"\" \"{exe}\"");
        else
        {
            // Inside an .app bundle, reopen the bundle so macOS treats it as the same app.
            var bundle = exe.Contains(".app/Contents/MacOS/") ? exe[..(exe.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal) + 4)] : null;
            psi = new ProcessStartInfo("/bin/sh");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(bundle != null ? "sleep 2; open \"$0\"" : "sleep 2; \"$0\" >/dev/null 2>&1 &");
            psi.ArgumentList.Add(bundle ?? exe);
        }
        psi.CreateNoWindow = true;
        psi.UseShellExecute = false;
        Process.Start(psi);
        Quit();
    }

    /// <summary>Opens a folder in Finder (or Explorer when testing on Windows).</summary>
    public static void OpenFolder(string dir)
    {
        var tool = OperatingSystem.IsMacOS() ? "open" : OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open";
        var psi = new ProcessStartInfo(tool) { UseShellExecute = false };
        psi.ArgumentList.Add(dir);
        Process.Start(psi);
    }

    private void OnExit()
    {
        Exiting = true;
        if (_tray != null) _tray.IsVisible = false;
        Server?.StopAsync().Wait(TimeSpan.FromSeconds(3));
        Devices?.Flush();
    }

    public static void SaveSettings() => Settings.Save(ServerPaths.SettingsPath);
}
