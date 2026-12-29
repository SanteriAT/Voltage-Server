using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace VoltageServer.Security;

/// <summary>
/// The server's own TLS certificate (ECDSA P-256, self-signed). Phones don't trust it through a
/// certificate authority: they pin its public key, which they learn and verify while pairing.
/// The key is stored in <c>server-identity.bin</c>, encrypted with Windows DPAPI so only this
/// Windows account on this PC can read it.
/// </summary>
public sealed class ServerIdentity
{
    public X509Certificate2 Certificate { get; }

    /// <summary>SHA-256 of the certificate's public key (SubjectPublicKeyInfo), which phones pin.</summary>
    public byte[] PublicKeyHash { get; }

    /// <summary>The first half of every pairing code: identifies this server to the phone.</summary>
    public string PairingPrefix => Base32.Encode(PublicKeyHash.AsSpan(0, 5));

    /// <summary>Readable fingerprint for the Connection tab, e.g. "3F2A 91C0 …".</summary>
    public string Fingerprint => string.Join(' ', Convert.ToHexString(PublicKeyHash).Chunk(4).Select(c => new string(c)));

    /// <summary>SHA-256 of the whole certificate, which phones connecting through <see cref="Web.DirectServer"/> pin.</summary>
    public byte[] CertificateHash { get; }

    /// <summary>Secret for paired phones' connection passwords in <see cref="Web.DirectServer"/>. Follows the server key, also to a new PC.</summary>
    internal byte[] ConnectionKey { get; }

    private ServerIdentity(X509Certificate2 cert, byte[] connectionKey)
    {
        Certificate = cert;
        CertificateHash = SHA256.HashData(cert.RawData);
        ConnectionKey = connectionKey;
        PublicKeyHash = SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo());
    }

    /// <summary>
    /// Loads the identity from <c>server-identity.vlt</c> (encrypted with the data key, so it moves with
    /// the data folder and phones stay paired on a new PC). A 1.8.0 <c>server-identity.bin</c> (Windows
    /// DPAPI) is converted once.
    /// </summary>
    /// <summary>True when an unreadable old key had to be replaced (phones must pair again).</summary>
    public static bool WasReplaced { get; private set; }

    private static byte[]? TryUnprotect(byte[] data)
    {
        if (!OperatingSystem.IsWindows()) return null; // older keys exist only on Windows
        try { return ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return null; }
    }

    public static ServerIdentity LoadOrCreate(string dataDir, Data.SecureData secure)
    {
        var path = Path.Combine(dataDir, "server-identity.vlt");
        var legacy = Path.Combine(dataDir, "server-identity.bin");
        byte[] pfx;
        if (File.Exists(path))
        {
            pfx = secure.Decrypt(File.ReadAllBytes(path));
        }
        else if (File.Exists(legacy) && TryUnprotect(File.ReadAllBytes(legacy)) is { } old)
        {
            pfx = old;
            File.WriteAllBytes(path, secure.Encrypt(pfx));
            Data.SecureData.Shred(legacy);
        }
        else
        {
            // No key yet, or a 1.8.0 key that only another PC's Windows account can read: make a new
            // one. Phones paired with the old key must pair again.
            if (File.Exists(legacy)) { WasReplaced = true; Data.SecureData.Shred(legacy); }
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req = new CertificateRequest("CN=Voltage Server", key, HashAlgorithmName.SHA256);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
            using var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
            pfx = created.Export(X509ContentType.Pkcs12);
            File.WriteAllBytes(path, secure.Encrypt(pfx));
        }
        // Loaded from PKCS#12 (not an ephemeral key) so Windows' TLS stack can use it.
        return new ServerIdentity(X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet),
            HMACSHA256.HashData(pfx, "Voltage connection v1"u8));
    }
}
