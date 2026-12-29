using System.Windows;
using VoltageServer.Data;
using VoltageServer.Security;
using VoltageServer.Web;

namespace VoltageServer;

public partial class App : Application
{
    public static Store Store { get; private set; } = null!;
    public static SecureData Secure { get; private set; } = null!;
    /// <summary>The unlocked data key (see <see cref="Vault"/>).</summary>
    public static byte[] DataKey { get; private set; } = [];
    public static ApiServer Server { get; private set; } = null!;
    public static ServerIdentity Identity { get; private set; } = null!;
    public static DeviceRegistry Devices { get; private set; } = null!;
    public static Pairing Pairing { get; private set; } = null!;
    public static AppSettings Settings { get; private set; } = null!;
    public static TrayIcon? Tray { get; private set; }

    /// <summary>This build's version, e.g. "1.0.0" (from the project's &lt;Version&gt;).</summary>
    public static string Version { get; } =
        (System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute)?.InformationalVersion.Split('+')[0] ?? "?";

    /// <summary>True once the user chose Exit (or Windows is signing out): closing the window then really quits.</summary>
    public static bool Exiting { get; private set; }

    /// <summary>Documents\Voltage Server — drinks, ratings, users, paired phones and the drink_images folder.</summary>
    public static string DataDir => ServerPaths.DataDir;

    private static string SettingsPath => Path.Combine(DataDir, "settings.json");

    /// <summary>The app's Windows identity (taskbar, Start menu shortcut); the same as the Mac server's bundle ID.</summary>
    public const string AppId = "fi.alaturkia.voltageserver";

    // One server per Windows user: a second start just shows the running one (it may be hidden in the tray).
    private static readonly string InstanceSuffix = Environment.GetEnvironmentVariable("VOLTAGE_INSTANCE") ?? "";
    private static readonly string InstanceName = AppId + ".SingleInstance" + InstanceSuffix;
    // Versions up to 1.14.x used this name; a new version started while an old one runs shows the old one.
    private static readonly string OldInstanceName = "VoltageServer.SingleInstance" + InstanceSuffix;
    private Mutex? _instance;
    private EventWaitHandle? _showSignal;
    private EventWaitHandle? _quitSignal;

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--self-test"])
        {
            base.OnStartup(e);
            Shutdown(OfflineCheck());
            return;
        }
        _ = SetCurrentProcessExplicitAppUserModelID(AppId + InstanceSuffix);
        _instance = new Mutex(true, InstanceName, out var first);
        string? running = null;
        if (!first) running = InstanceName;
        else if (Mutex.TryOpenExisting(OldInstanceName, out var old)) { old.Dispose(); running = OldInstanceName; }
        if (running != null)
        {
            try { EventWaitHandle.OpenExisting(running + ".Show").Set(); } catch { /* the other one is closing */ }
            Shutdown(0);
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");

        // Setup (an update) sets this to stop the server cleanly, even while the unlock window is open.
        _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Quit");
        var quit = _quitSignal;
        new Thread(() =>
        {
            if (!quit.WaitOne()) return;
            Dispatcher.BeginInvoke(() => { if (Server != null) Quit(); else { Exiting = true; Shutdown(0); } });
        }) { IsBackground = true, Name = "quit-signal" }.Start();

        base.OnStartup(e);
        string? restored;
        try
        {
            Directory.CreateDirectory(DataDir);
            // 1) Unlock the data key: remembered on this PC, or with the master password.
            var key = Vault.TryRemembered(DataDir);
            if (key == null)
            {
                var unlock = new UnlockWindow(DataDir);
                if (unlock.ShowDialog() != true || unlock.Key == null) { Shutdown(0); return; }
                key = unlock.Key;
                if (unlock.Remember) Vault.Remember(key); else Vault.Forget();
                restored = unlock.RestoredFrom;
            }
            else restored = null;
            Secure = new SecureData(DataDir, key);

            // 2) A restore chosen in the window last time (may come with its own master password).
            var pending = DataBackup.RunPendingRestore(DataDir, Secure, key, prompt => PromptWindow.Ask(null, "Restore a backup", prompt));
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
            Store = BundledFiles.OpenStore(DataDir, Secure);
            Identity = ServerIdentity.LoadOrCreate(DataDir, Secure);
            Devices = new DeviceRegistry(Secure);
            Pairing = new Pairing(Identity, Devices);
            Settings = AppSettings.Load(SettingsPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't open the data folder:\n" + DataDir + "\n\n" + ex.Message, "Voltage Server",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        Server = new ApiServer(Store, Identity, Devices, Pairing, Version) { PublicAddress = () => Settings.PublicAddress };
        var window = new MainWindow();
        MainWindow = window;
        Tray = new TrayIcon(open: ShowMainWindow, pair: () => { ShowMainWindow(); window.OpenPairing(); }, exit: ExitFromTray);

        // A second launch signals this one to come to the front.
        var signal = _showSignal;
        new Thread(() => { while (signal.WaitOne()) Dispatcher.BeginInvoke(ShowMainWindow); }) { IsBackground = true, Name = "show-signal" }.Start();

        // Running this standalone copy must not replace the installed server's sign-in entry.
        // Start minimized: only the tray icon. Messages below still need the window, so show it for those.
        var minimized = Settings.StartMinimized && !ServerIdentity.WasReplaced && restored == null;
        if (minimized) Tray.NotifyStartedHidden();
        else window.Show();
        _ = window.StartServerAsync(Settings.Port);
        if (ServerIdentity.WasReplaced)
            MessageBox.Show(window, "This data came from another PC with an older server key that only that PC could read, so Voltage Server made a new one.\n\n" +
                "Paired phones need to pair again (Phones → Pair a phone).", "Voltage Server", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (restored != null)
            MessageBox.Show(window, $"Restored the backup “{restored}”.\n\nAny data that was here before was saved as a new backup first.",
                "Voltage Server", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Exits and starts again a moment later (after this instance has let go of its port and lock).</summary>
    public void Restart()
    {
        var exe = Environment.ProcessPath!;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c ping -n 3 127.0.0.1 >nul & start \"\" \"{exe}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        Quit();
    }

    public static void ShowMainWindow()
    {
        if (Current.MainWindow is not { } w) return;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        w.Topmost = true;  // bring it above other windows, then let it behave normally
        w.Topmost = false;
        w.Focus();
    }

    private void ExitFromTray()
    {
        var phones = Devices.All().Count;
        var msg = "Stop the server and exit?\n\n" + (phones > 0
            ? $"Your {phones} paired phone{(phones == 1 ? "" : "s")} can't connect until you start Voltage Server again."
            : "Phones can't connect until you start Voltage Server again.");
        var owner = MainWindow?.IsVisible == true ? MainWindow : null;
        var answer = owner != null
            ? MessageBox.Show(owner, msg, "Exit Voltage Server", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(msg, "Exit Voltage Server", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        Quit();
    }

    /// <summary>Stops the server and ends the app (no confirmation).</summary>
    public void Quit()
    {
        Exiting = true;
        MainWindow?.Close();
        Shutdown(0);
    }

    // Windows sign-out / shutdown (and the installer closing the app): quit for real, don't hide.
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Exiting = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        Tray?.Dispose();
        if (Server != null)
        {
            // Off the UI thread, so stopping cannot wait for it.
            var stopping = Task.Run(Server.StopAsync);
            try { stopping.Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException) { /* Continue flushing paired devices on shutdown. */ }
        }
        Devices?.Flush();
        _showSignal?.Dispose();
        _quitSignal?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    public static void SaveSettings() => Settings.Save(SettingsPath);
}
