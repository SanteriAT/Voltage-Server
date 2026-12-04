using System.Security.Cryptography;

namespace VoltageServer.Data;

/// <summary>Salted PBKDF2-SHA256, the same parameters the Android app uses offline.</summary>
public static class PasswordHasher
{
    private const int Iterations = 120_000;

    public static string NewSalt() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

    public static string Hash(string password, string salt) => Convert.ToBase64String(
        Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), Iterations, HashAlgorithmName.SHA256, 32));

    public static bool Verify(string password, string salt, string hash) =>
        CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(Hash(password, salt)), Convert.FromBase64String(hash));

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
}
