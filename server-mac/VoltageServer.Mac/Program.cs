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
            Console.Error.WriteLine("Voltage Server is already running.");
            return 0;
        }

        try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally { _instanceLock?.Dispose(); }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
