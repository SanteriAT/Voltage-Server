using System.Text.Json;

namespace VoltageServer;

/// <summary>settings.json in the data folder.</summary>
public sealed class AppSettings
{
    public const int DefaultPort = 5443;

    /// <summary>HTTPS port; forward this TCP port on the router to reach the server from the internet.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>The address phones use from the internet (your static public IP or a host name).</summary>
    public string PublicAddress { get; set; } = "";

    /// <summary>Start with the window hidden (in the tray / menu bar); the server runs as usual.</summary>
    public bool StartMinimized { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings();
                // Plain-HTTP versions saved port 5080; HTTPS uses its own default.
                if (s.Port is <= 0 or > 65535 or 5080) s.Port = DefaultPort;
                return s;
            }
        }
        catch { /* fall back to defaults */ }
        return new AppSettings();
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
}
