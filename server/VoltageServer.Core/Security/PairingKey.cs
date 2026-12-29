using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto.Parameters;

namespace VoltageServer.Security;

/// <summary>
/// What a phone and the server both work out from a pairing code, so that the code and address are
/// enough to connect through <see cref="Web.DirectServer"/> too: the connection's name and password, and the key and certificate
/// the server shows while pairing. Showing that certificate proves that the server knows the code,
/// and the phone proves the same with the password. The slow derivation keeps anyone who recorded the
/// connection from finding the code by trying them all while it still works.
/// </summary>
internal sealed class PairingKey
{
    public const int Iterations = 600_000;

    public string Name { get; }
    public string Password { get; }
    public ECPrivateKeyParameters PrivateKey { get; }
    public byte[] Certificate { get; }

    /// <param name="code">The whole code, 16 characters without dashes.</param>
    public PairingKey(string code)
    {
        var slow = Rfc2898DeriveBytes.Pbkdf2(Encoding.ASCII.GetBytes(code), "Voltage pairing v1"u8, Iterations, HashAlgorithmName.SHA256, 32);
        var k = HKDF.DeriveKey(HashAlgorithmName.SHA256, slow, 68, [], "Voltage pairing connection"u8.ToArray());
        Name = "p" + Convert.ToHexString(k, 0, 4);
        Password = Convert.ToHexString(k, 4, 16);

        var curve = ECNamedCurveTable.GetByName("P-256");
        var order = new BigInteger(curve.N.ToByteArrayUnsigned(), isUnsigned: true, isBigEndian: true);
        var d = new BigInteger(k.AsSpan(20), isUnsigned: true, isBigEndian: true) % (order - 1) + 1;
        PrivateKey = new ECPrivateKeyParameters(new Org.BouncyCastle.Math.BigInteger(1, d.ToByteArray(isUnsigned: true, isBigEndian: true)), new ECDomainParameters(curve));

        // The certificate has fixed contents around the public key, so both sides get the same bytes.
        // Its own signature is a placeholder: phones compare the whole certificate instead.
        Certificate =
        [
            .. Convert.FromHexString("3081C53081ABA003020102020101300A06082A8648CE3D040302300C310A300806035504030C0156301E170D"),
            .. "200101000000Z"u8, 0x17, 0x0D, .. "490101000000Z"u8,
            .. Convert.FromHexString("300C310A300806035504030C01563059301306072A8648CE3D020106082A8648CE3D030107034200"),
            .. curve.G.Multiply(PrivateKey.D).Normalize().GetEncoded(false),
            .. Convert.FromHexString("300A06082A8648CE3D0403020309003006020101020101"),
        ];
    }
}
