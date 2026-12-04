using QRCoder;

namespace VoltageServer.Security;

/// <summary>
/// The QR code shown with a pairing code. It holds the same information the user would type:
/// <c>voltage://pair?a=&lt;public address:port&gt;&amp;l=&lt;local address:port&gt;&amp;c=&lt;code&gt;</c>.
/// <c>a</c> is left out when no public address is set; the app tries <c>a</c> first, then <c>l</c>,
/// and remembers both so it can switch between them (home Wi-Fi vs. away).
/// </summary>
public static class PairingQr
{
    public static string Payload(string? publicAddress, string? localAddress, string code)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(publicAddress)) parts.Add("a=" + Uri.EscapeDataString(publicAddress));
        if (!string.IsNullOrWhiteSpace(localAddress) && localAddress != publicAddress) parts.Add("l=" + Uri.EscapeDataString(localAddress));
        parts.Add("c=" + code.Replace("-", ""));
        return "voltage://pair?" + string.Join('&', parts);
    }

    /// <summary>The QR code as a PNG (black on white, with the standard quiet zone).</summary>
    public static byte[] Png(string payload, int pixelsPerModule = 10)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }
}
