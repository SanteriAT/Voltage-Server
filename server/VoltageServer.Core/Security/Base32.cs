namespace VoltageServer.Security;

/// <summary>
/// Crockford Base32 (0-9, A-Z without I, L, O, U): easy to read aloud and type. The Android app
/// uses the same alphabet for pairing codes.
/// </summary>
public static class Base32
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Encodes <paramref name="data"/> (length a multiple of 5 bytes) as 8 characters per 5 bytes.</summary>
    public static string Encode(ReadOnlySpan<byte> data)
    {
        var chars = new char[data.Length * 8 / 5];
        int buffer = 0, bits = 0, n = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                chars[n++] = Alphabet[(buffer >> (bits - 5)) & 31];
                bits -= 5;
            }
        }
        return new string(chars, 0, n);
    }

    /// <summary>Upper-cases, drops separators and maps look-alikes (O→0, I/L→1) the way people type codes.</summary>
    public static string Normalize(string s) => new(s.ToUpperInvariant()
        .Where(c => c is not ('-' or ' ' or '\t'))
        .Select(c => c switch { 'O' => '0', 'I' or 'L' => '1', _ => c })
        .ToArray());
}
