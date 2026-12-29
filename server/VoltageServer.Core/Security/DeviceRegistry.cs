using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using VoltageServer.Data;

namespace VoltageServer.Security;

public sealed record PairedDevice(string Id, string Name, string Thumbprint, long PairedAt, long LastSeen);

/// <summary>
/// Phones allowed to connect. Each phone has its own key pair, created inside the phone's secure
/// hardware; the server stores the SHA-256 thumbprint of the phone's certificate. A TLS connection
/// from that phone proves it holds the private key, so the thumbprint is all the server needs.
/// Saved encrypted in <c>devices.vlt</c>.
/// </summary>
public sealed class DeviceRegistry
{
    private readonly Lock _lock = new();
    private readonly SecureData _secure;
    private readonly Dictionary<string, PairedDevice> _byThumbprint = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastSave = DateTime.MinValue;
    private bool _dirty;

    public event Action? Changed;

    public DeviceRegistry(SecureData secure)
    {
        _secure = secure;
        var legacy = secure.HasLegacy("devices");
        foreach (var r in secure.Read("devices"))
        {
            var d = new PairedDevice(r["id"], r.GetValueOrDefault("name", "Phone"), r["thumbprint"],
                long.TryParse(r.GetValueOrDefault("paired_at"), out var p) ? p : 0,
                long.TryParse(r.GetValueOrDefault("last_seen"), out var s) ? s : 0);
            _byThumbprint[d.Thumbprint] = d;
        }
        if (legacy) lock (_lock) Save(); // encrypt a plain-text devices.csv from an older version
    }

    public static string ThumbprintOf(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData));

    public List<PairedDevice> All() { lock (_lock) return _byThumbprint.Values.OrderBy(d => d.Name).ThenBy(d => d.PairedAt).ToList(); }

    public PairedDevice? Find(X509Certificate2? cert)
    {
        if (cert == null) return null;
        lock (_lock) return _byThumbprint.GetValueOrDefault(ThumbprintOf(cert));
    }

    public bool Exists(string id) { lock (_lock) return _byThumbprint.Values.Any(d => d.Id == id); }

    public PairedDevice Add(X509Certificate2 cert, string name)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var clean = new string((name ?? "").Trim().Where(c => !char.IsControl(c)).Take(60).ToArray());
        PairedDevice d;
        lock (_lock)
        {
            var tp = ThumbprintOf(cert);
            d = _byThumbprint.TryGetValue(tp, out var existing)
                ? existing with { Name = clean.Length > 0 ? clean : existing.Name, LastSeen = now }
                : new PairedDevice(Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(),
                    clean.Length > 0 ? clean : "Phone", tp, now, now);
            _byThumbprint[tp] = d;
            Save();
        }
        Changed?.Invoke();
        return d;
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            var d = _byThumbprint.Values.FirstOrDefault(x => x.Id == id);
            if (d == null) return;
            _byThumbprint.Remove(d.Thumbprint);
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Records activity; written to disk at most once a minute.</summary>
    public void Touch(PairedDevice d)
    {
        lock (_lock)
        {
            if (!_byThumbprint.TryGetValue(d.Thumbprint, out var cur)) return;
            _byThumbprint[d.Thumbprint] = cur with { LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            _dirty = true;
            if (DateTime.UtcNow - _lastSave > TimeSpan.FromMinutes(1)) Save();
        }
    }

    public void Flush() { lock (_lock) if (_dirty) Save(); }

    private void Save()
    {
        _secure.Write("devices", ["id", "name", "thumbprint", "paired_at", "last_seen"],
            _byThumbprint.Values.Select(d => (IReadOnlyList<string>)[d.Id, d.Name, d.Thumbprint, d.PairedAt.ToString(), d.LastSeen.ToString()]));
        _lastSave = DateTime.UtcNow;
        _dirty = false;
    }
}
