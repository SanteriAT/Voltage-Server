using System.Windows;
using VoltageServer.Data;
using VoltageServer.Security;

namespace VoltageServer;

public partial class App
{
    // Test the actual published bundle, without opening the real profile, starting
    // the server, taking the instance lock, or showing any interactive UI.
    private static int OfflineCheck()
    {
        int stage = 10;
        DirectoryInfo? scratch = null;
        try
        {
            scratch = Directory.CreateTempSubdirectory("VoltageCheck-");
            string root = scratch.FullName;
            Environment.SetEnvironmentVariable("VOLTAGE_DATA_DIR", root);
            Environment.SetEnvironmentVariable("VOLTAGE_BACKUP_DIR", Path.Combine(root, "backup"));
            Environment.SetEnvironmentVariable("VOLTAGE_LOCAL_DIR", Path.Combine(root, "local"));
            if (ServerPaths.DataDir != root || ServerPaths.LocalDir != Path.Combine(root,"local")) return stage;
            stage = 11;
            foreach (var name in new[] { "DrinkPhotos.html", "LICENSE", "THIRD-PARTY-NOTICES.txt" })
                using (var stream = BundledFiles.Resource(name))
                    if (stream.ReadByte() == -1) return stage;
            stage = 12;
            var testStore = BundledFiles.OpenStore(root, new SecureData(root, Vault.NewKey()));
            if (testStore.Drinks().Count == 0) return stage;
            stage = 13;
            if (PairingQr.Png("https://example.invalid/#test").Length < 64) return stage;
            stage = 14;
            var main = new MainWindow(layoutOnly: true);
            main.Tabs.SelectedItem = main.PhonesTab;
            stage = 15;
            var size = new Size(1120, 780);
            main.Measure(size);
            main.Arrange(new Rect(size));
            return 0;
        }
        catch (Exception) { return stage; }
        finally
        {
            try { scratch?.Delete(true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
