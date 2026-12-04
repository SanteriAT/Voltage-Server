using System.Windows;
using System.Windows.Threading;
using VoltageServer.Security;

namespace VoltageServer;

/// <summary>Shows a fresh one-time pairing code with the address to enter, and reports when a phone pairs.</summary>
public partial class PairWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DateTime _expires;
    private readonly string _code;
    private bool _done;

    public PairWindow()
    {
        InitializeComponent();
        (_code, _expires) = App.Pairing.NewCode();
        CodeText.Text = _code;

        var port = App.Server.Port > 0 ? App.Server.Port : App.Settings.Port;
        var lan = MainWindow.LanAddresses().FirstOrDefault();
        var publicAddr = App.Settings.PublicAddress.Length > 0 ? $"{App.Settings.PublicAddress}:{port}" : null;
        var localAddr = lan != null ? $"{lan}:{port}" : null;
        if (publicAddr != null)
        {
            AddressText.Text = publicAddr;
            AddressHint.Text = localAddr != null ? $"At home on the same Wi-Fi you can also use {localAddr}. The QR code includes both." : "";
        }
        else
        {
            AddressText.Text = localAddr ?? $"(this PC's address):{port}";
            AddressHint.Text = "This is the local address, for phones on the same Wi-Fi. Set your public address on the Connection tab for phones elsewhere.";
        }
        _link = PairingQr.Payload(publicAddr, localAddr, _code);
        QrImage.Source = PngImage(PairingQr.Png(_link));
        QrImage.ToolTip = _link;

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
            ExpiryText.Text = "This code has expired. Close this window and create a new one.";
            CodeText.Opacity = 0.35;
            QrImage.Opacity = 0.12;
            CancelCodeButton.IsEnabled = false;
            _timer.Stop();
            return;
        }
        ExpiryText.Text = $"Valid for {left:m\\:ss} · works once";
    }

    private void OnPaired(PairedDevice d) => Dispatcher.BeginInvoke(() =>
    {
        _done = true;
        _timer.Stop();
        ExpiryText.Text = "";
        ResultText.Text = $"✓  Paired: {d.Name}";
        CodeText.Opacity = 0.35;
        QrImage.Opacity = 0.12;
        CancelCodeButton.IsEnabled = false;
        CloseButton.Content = "Done";
    });

    private string _link = "";

    private void Copy_Click(object sender, RoutedEventArgs e) =>
        Clipboard.SetText($"Voltage server: {AddressText.Text}\nPairing code: {_code}\n" +
                          $"Or paste this into the app's server address field:\n{_link}\n(The code works once, for 10 minutes.)");

    private void CancelCode_Click(object sender, RoutedEventArgs e)
    {
        App.Pairing.CancelAll();
        Tick();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static System.Windows.Media.Imaging.BitmapImage PngImage(byte[] png)
    {
        var img = new System.Windows.Media.Imaging.BitmapImage();
        img.BeginInit();
        img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }
}
