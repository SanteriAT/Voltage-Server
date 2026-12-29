using VoltageServer.Data;

namespace VoltageServer;

// Keep the standalone Windows build self-contained, including on a fresh machine.
// Only the public catalog from the source tree is seeded. Never import arbitrary
// files (in particular account tables) from next to an emailed executable.
internal static class BundledFiles
{
    internal static Stream Resource(string name) =>
        typeof(BundledFiles).Assembly.GetManifestResourceStream("Bundled." + name)
            ?? throw new InvalidDataException("Missing built-in resource " + name);

    internal static Store OpenStore(string dataDir, SecureData secure)
    {
        var seed = Directory.CreateTempSubdirectory("VoltageSeed-");
        var csv = Path.Combine(seed.FullName, "drinks.csv");
        try
        {
            if (!File.Exists(Path.Combine(dataDir, "drinks.csv")))
            {
                using var input = Resource("drinks.csv");
                using var file = new FileStream(csv, FileMode.CreateNew, FileAccess.Write);
                input.CopyTo(file);
            }
            return new Store(dataDir, seed.FullName, secure);
        }
        finally
        {
            try { File.Delete(csv); seed.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string PhotoGuide()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Voltage Server", "Guides");
        Directory.CreateDirectory(root);
        var target = Path.Combine(root, "DrinkPhotos.html");
        var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".new");
        using var source = Resource("DrinkPhotos.html");
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) source.CopyTo(file);
        File.Move(temp, target, true);
        return target;
    }
}
