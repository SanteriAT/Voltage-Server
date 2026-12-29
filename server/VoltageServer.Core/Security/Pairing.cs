using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using VoltageServer.Data;

namespace VoltageServer.Security;

/// <summary>
/// One-time pairing codes, e.g. <c>K7QF-2M9X-RT4H-WC8P</c> (16 Crockford Base32 characters).
/// <list type="bullet">
/// <item>The first 8 characters are 40 bits of the server's public-key hash. The phone checks them
/// against the certificate it sees before sending anything, so an impostor server is caught.</item>
/// <item>The last 8 characters are a random 40-bit secret that proves the phone was given the code.</item>
/// </list>
/// A code lasts 10 minutes and works once. While a code is active, the server lets phones without a
/// registered certificate finish the TLS handshake, but only to call <c>POST /pair</c>.
/// </summary>
public sealed class Pairing(ServerIdentity identity, DeviceRegistry devices)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private const int MaxWrongAttempts = 5;

    private sealed record ActiveCode(string Secret, DateTime ExpiresUtc, Task<PairingKey> Key);

    private readonly Lock _lock = new();
    private readonly List<ActiveCode> _codes = [];
    private int _wrongAttempts;

    /// <summary>Raised (from a web-server thread) when a phone pairs.</summary>
    public event Action<PairedDevice>? Paired;

    /// <summary>True while at least one unused code hasn't expired.</summary>
    public bool WindowOpen
    {
        get { lock (_lock) { Prune(); return _codes.Count > 0; } }
    }

    /// <summary>Creates a new code. Returns it formatted for display and its expiry time.</summary>
    public (string Code, DateTime ExpiresUtc) NewCode()
    {
        var secret = Base32.Encode(RandomNumberGenerator.GetBytes(5));
        var expires = DateTime.UtcNow + Lifetime;
        lock (_lock)
        {
            Prune();
            _codes.Add(new ActiveCode(secret, expires, Task.Run(() => new PairingKey(identity.PairingPrefix + secret))));
            _wrongAttempts = 0;
        }
        var full = identity.PairingPrefix + secret;
        return (string.Join('-', full.Chunk(4).Select(c => new string(c))), expires);
    }

    /// <summary>The connection key of an active code, by the name it gives the connection.</summary>
    internal PairingKey? FindKey(string name)
    {
        lock (_lock)
        {
            Prune();
            return _codes.FirstOrDefault(c => c.Key.IsCompletedSuccessfully && c.Key.Result.Name == name)?.Key.Result;
        }
    }

    /// <summary>Cancels every unused code (closes the pairing window).</summary>
    public void CancelAll() { lock (_lock) _codes.Clear(); }

    /// <summary>
    /// Registers <paramref name="phoneCert"/> (the certificate the phone presented in this TLS
    /// connection, which proves it holds the key) if <paramref name="code"/> matches an active code.
    /// </summary>
    public PairedDevice Pair(string code, X509Certificate2? phoneCert, string deviceName)
    {
        if (phoneCert == null) throw new StoreException("The phone didn't present its certificate", 400);
        var normalized = Base32.Normalize(code ?? "");
        // Accept the whole code or just its secret half.
        var secret = normalized.Length == 16 ? normalized[8..] : normalized;
        if (normalized.Length == 16 && normalized[..8] != identity.PairingPrefix)
            throw new StoreException("That code is for a different server", 400);
        lock (_lock)
        {
            Prune();
            if (_codes.Count == 0) throw new StoreException("No pairing code is active. Create a new one in Voltage Server.", 410);
            var given = Encoding.ASCII.GetBytes(secret);
            var match = _codes.FirstOrDefault(c => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(c.Secret), given));
            if (match == null)
            {
                if (++_wrongAttempts >= MaxWrongAttempts)
                {
                    _codes.Clear();
                    throw new StoreException("Too many wrong codes. Create a new pairing code in Voltage Server.", 429);
                }
                throw new StoreException("That pairing code isn't right. Check it and try again.", 401);
            }
            _codes.Remove(match); // single use
        }
        var device = devices.Add(phoneCert, deviceName);
        Paired?.Invoke(device);
        return device;
    }

    private void Prune() => _codes.RemoveAll(c => c.ExpiresUtc <= DateTime.UtcNow);
}
