using System.Net.Sockets;
using Avalonia;

namespace VoltageServer.Mac;

internal static class Program
{
    private static FileStream? _instanceLock;

    [STAThread]
    public static int Main(string[] args)
    {
        // One server per user account: a second copy would fight over the port and the data folder.
        // (On macOS, opening the .app again just brings the running one forward.)
        try
        {
            Directory.CreateDirectory(ServerPaths.LocalDir);
            _instanceLock = new FileStream(Path.Combine(ServerPaths.LocalDir, "instance" + ServerPaths.InstanceSuffix + ".lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            if (!OperatingSystem.IsMacOS() && ShowRunning()) return 0;
            Console.Error.WriteLine("Voltage Server is already running.");
            return 0;
        }

        if (!OperatingSystem.IsMacOS()) ListenForSecondStart();
        try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally { _instanceLock?.Dispose(); }
    }

    // ---- starting it again shows the running server's window -------------------------------------
    // Many Linux desktops have no tray, so with the window closed this is the way back to it.

    private static string SocketPath => Path.Combine(ServerPaths.LocalDir, "show" + ServerPaths.InstanceSuffix + ".sock");

    private static bool ShowRunning()
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            return true;
        }
        catch { return false; }
    }

    private static void ListenForSecondStart()
    {
        try
        {
            File.Delete(SocketPath); // left over from a crash; the lock says no one else uses it
            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Bind(new UnixDomainSocketEndPoint(SocketPath));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            s.Listen(4);
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using (await s.AcceptAsync()) { }
                    Avalonia.Threading.Dispatcher.UIThread.Post(App.ShowMainWindow);
                }
            });
        }
        catch { /* then only the tray icon brings the window back */ }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Matches StartupWMClass in the Linux app menu entry, so the window gets the right icon and name.
            .With(new X11PlatformOptions { WmClass = "VoltageServer" })
            .LogToTrace();
}
