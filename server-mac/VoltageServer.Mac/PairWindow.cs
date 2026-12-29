using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VoltageServer.Security;

namespace VoltageServer.Mac;

/// <summary>Shows a fresh one-time pairing code and QR code, and reports when a phone pairs.</summary>
internal sealed class PairWindow : Dialog<bool>
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DateTime _expires;
    private readonly string _code;
    private readonly string _link;
    private readonly string _address;
    private readonly TextBlock _codeText;
    private readonly Image _qr;
    private readonly TextBlock _expiry = Ui.Muted();
    private readonly TextBlock _result = new() { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Brushes.SeaGreen };
    private readonly Button _cancelCode;
    private readonly Button _close;
    private bool _done;

    public PairWindow()
    {
        Title = "Pair a phone";
        (_code, _expires) = App.Pairing.NewCode();

        var port = App.Server.Port > 0 ? App.Server.Port : App.Settings.Port;
        var lan = MainWindow.LanAddresses().FirstOrDefault();
        var publicAddr = App.Settings.PublicAddress.Length > 0 ? $"{App.Settings.PublicAddress}:{port}" : null;
        var localAddr = lan != null ? $"{lan}:{port}" : null;
        string hint;
        if (publicAddr != null)
        {
            _address = publicAddr;
            hint = "The phone gets only this address, not your home network's.";
        }
        else
        {
            _address = localAddr ?? $"(this {App.Machine}'s address):{port}";
            hint = "This is the local address, for phones on the same Wi-Fi. Set your public address on the Connection tab for phones elsewhere.";
        }
        _link = PairingQr.Payload(publicAddr, localAddr, _code);
        using (var png = new MemoryStream(PairingQr.Png(_link)))
            _qr = new Image { Source = new Bitmap(png), Width = 250, Height = 250 };
        RenderOptions.SetBitmapInterpolationMode(_qr, BitmapInterpolationMode.None);
        ToolTip.SetTip(_qr, _link);

        _codeText = new TextBlock { Text = _code, FontFamily = Ui.Mono, FontSize = 30, FontWeight = FontWeight.Bold, LetterSpacing = 2 };
        _cancelCode = Ui.Button("Cancel code", () => { App.Pairing.CancelAll(); Tick(); });
        _close = Ui.Button("Close", Close);
        var copy = Ui.Button("Copy address and code", CopyAsync);

        var left = Ui.Column(0,
            Ui.Overline("Scan with the Voltage app"),
            new Border { Background = Brushes.White, Padding = new Thickness(10), CornerRadius = new CornerRadius(12), Child = _qr, HorizontalAlignment = HorizontalAlignment.Left },
            Ui.Muted("In the app: sign-in screen → Server → Change → Scan QR code.", 12).With(t => t.MaxWidth = 270).Margin(0, 8, 0, 0));
        var right = Ui.Column(0,
            Ui.Overline("Or type them in"),
            Ui.Label("Server address"),
            new SelectableTextBlock { Text = _address, FontFamily = Ui.Mono, FontSize = 16 },
            Ui.Muted(hint, 12).With(t => { t.MaxWidth = 320; t.HorizontalAlignment = HorizontalAlignment.Left; }),
            Ui.Label("Pairing code"),
            _codeText,
            _expiry.With(t => { t.MaxWidth = 320; t.HorizontalAlignment = HorizontalAlignment.Left; }),
            _result.Margin(0, 10, 0, 0),
            Ui.Muted("Works for one phone, once. Pair only phones you trust.", 12).Margin(0, 10, 0, 0));
        // No width limit here: the code must show whole, however wide this computer's font is.
        right.Margin = new Thickness(28, 0, 0, 0);

        var buttons = Ui.Row(copy, _cancelCode, _close);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 20, 0, 0);
        Content = new Border
        {
            Padding = new Thickness(26, 22),
            Child = Ui.Column(0, Ui.Row(left, right), buttons),
        };

        App.Pairing.Paired += OnPaired;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
        Closed += (_, _) => { _timer.Stop(); App.Pairing.Paired -= OnPaired; };
    }

    private void Tick()
    {
        if (_done) return;
        var left = _expires - DateTime.UtcNow;
        if (left <= TimeSpan.Zero || !App.Pairing.WindowOpen)
        {
            _expiry.Text = "This code has expired. Close this window and create a new one.";
            _codeText.Opacity = 0.35;
            _qr.Opacity = 0.12;
            _cancelCode.IsEnabled = false;
            _timer.Stop();
            return;
        }
        _expiry.Text = $"Valid for {left:m\\:ss} · works once";
    }

    private void OnPaired(PairedDevice d) => Dispatcher.UIThread.Post(() =>
    {
        _done = true;
        _timer.Stop();
        _expiry.Text = "";
        _result.Text = $"✓  Paired: {d.Name}";
        _codeText.Opacity = 0.35;
        _qr.Opacity = 0.12;
        _cancelCode.IsEnabled = false;
        _close.Content = "Done";
    });

    private async Task CopyAsync()
    {
        if (Clipboard is { } cb)
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb,
                $"Voltage server: {_address}\nPairing code: {_code}\n" +
                $"Or paste this into the app's server address field:\n{_link}\n(The code works once, for 10 minutes.)");
    }
}
