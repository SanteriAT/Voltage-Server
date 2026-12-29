using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using VoltageServer.Data;
using VoltageServer.Security;
using Path = System.IO.Path;

namespace VoltageServer.Mac;

/// <summary>The server window: Drinks, Users, Reports, Phones and Connection, like the Windows server.</summary>
internal sealed class MainWindow : Window
{
    private readonly ObservableCollection<DrinkRow> _visible = [];
    private readonly Dictionary<string, DrinkRow> _rows = [];
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly ObservableCollection<string> _log = [];

    private readonly TextBlock _versionText = Ui.Muted();
    private readonly Ellipse _statusDot = new() { Width = 10, Height = 10, Fill = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { Text = "Starting…", VerticalAlignment = VerticalAlignment.Center };
    private readonly TabControl _tabs = new();
    private readonly TextBox _search = new() { PlaceholderText = "Search drinks, brands, flavours", Width = 340 };
    private readonly TextBlock _drinkCount = Ui.Muted();
    private readonly ListBox _drinkList = new();
    private readonly ListBox _userList = new();
    private readonly ListBox _phoneList = new();
    private readonly TextBox _publicAddress = new() { Width = 250 };
    private readonly TextBox _port = new() { Width = 110 };
    private readonly TextBox _addresses = new() { IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 13, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 44 };
    private readonly TextBox _fingerprint = new() { IsReadOnly = true, FontFamily = Ui.Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _rememberBox = new() { Content = $"Remember on this {App.Machine} (start without asking)", IsEnabled = Vault.CanRemember };
    private readonly CheckBox _autostartBox = new() { Content = $"Start Voltage Server when I log in to this {App.Machine}", IsEnabled = Autostart.IsSupported };
    private readonly CheckBox _startMinimizedBox = new() { Content = OperatingSystem.IsMacOS() ? "Start hidden in the menu bar" : OperatingSystem.IsLinux() ? "Start with the window hidden" : "Start minimized to the tray" };
    private readonly TextBlock _startingHint = Ui.Muted("", 12);
    private readonly TextBlock _updateText = Ui.Muted("Looks for a newer Voltage Server on GitHub, only when you click. It's saved to Downloads, ready to replace this one; your data and paired phones stay.");
    private readonly SelectableTextBlock _firewallText = new() { Opacity = 0.7, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private TabItem _phonesTab = null!;
    private readonly ProgressBar _updateProgress = new() { Width = 160, Height = 6, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private Button _updateButton = null!;
    private UpdateInfo? _update;
    private bool _loaded;

    public MainWindow()
    {
        Title = "Voltage Server";
        Width = 1120;
        Height = 780;
        MinWidth = 860;
        MinHeight = 560;
        Icon = App.WindowIcon;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _versionText.Text = "version " + App.Version;
        var status = new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80)),
            Child = Ui.Row(_statusDot, _statusText),
        };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(status, Dock.Right);
        header.Children.Add(status);
        header.Children.Add(Ui.Column(0, Ui.Overline("The energy drink index"),
            Ui.Row(Ui.Text("Voltage Server", 28, FontWeight.SemiBold), _versionText.With(t => t.VerticalAlignment = VerticalAlignment.Bottom).Margin(2, 0, 0, 6))));

        _tabs.ItemsSource = new[]
        {
            new TabItem { Header = "Drinks", Content = DrinksTab(), FontSize = 18 },
            new TabItem { Header = "Users", Content = UsersTab(), FontSize = 18 },
            _reportsTab = new TabItem { Header = "Reports", Content = ReportsTab(), FontSize = 18 },
            _phonesTab = new TabItem { Header = "Phones", Content = PhonesTab(), FontSize = 18 },
            new TabItem { Header = "Connection", Content = ConnectionTab(), FontSize = 18 },
        };
        var root = new DockPanel { Margin = new Thickness(24, 16, 24, 20) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_tabs);
        Content = root;

        _publicAddress.Text = App.Settings.PublicAddress;
        _port.Text = App.Settings.Port.ToString();
        _fingerprint.Text = App.Identity.Fingerprint;
        _rememberBox.IsChecked = Vault.IsRemembered;
        _rememberBox.IsCheckedChanged += (_, _) => RememberChanged();
        _autostartBox.IsChecked = Autostart.IsEnabled;
        _autostartBox.IsCheckedChanged += (_, _) => AutostartChanged();
        _startMinimizedBox.IsChecked = App.Settings.StartMinimized;
        _startMinimizedBox.IsCheckedChanged += (_, _) =>
        {
            if (!_loaded) return;
            App.Settings.StartMinimized = _startMinimizedBox.IsChecked == true;
            App.SaveSettings();
            UpdateStartingHint();
        };
        UpdateStartingHint();

        App.Devices.Changed += () => Dispatcher.UIThread.Post(RefreshPhones);
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RefreshAll(); };
        App.Store.Changed += () => Dispatcher.UIThread.Post(() => { _refreshTimer.Stop(); _refreshTimer.Start(); });
        App.Server.Log += line => Dispatcher.UIThread.Post(() =>
        {
            _log.Insert(0, line);
            while (_log.Count > 500) _log.RemoveAt(_log.Count - 1);
        });
        _search.TextChanged += (_, _) => ApplyFilter();
        RefreshPhones();
        RefreshAll();
        Opened += (_, _) => _loaded = true;

        // The close button hides the window; the server keeps running in the menu bar.
        Closing += (_, e) =>
        {
            if (App.Exiting) return;
            e.Cancel = true;
            foreach (var w in OwnedWindows.ToList()) w.Close();
            Hide();
        };
    }

    // ---- tabs --------------------------------------------------------------------------------

    private Control DrinksTab()
    {
        var add = Ui.Button("+  Add drink", async () => await new DrinkEditorWindow(null).Run(this), accent: true);
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        DockPanel.SetDock(add, Dock.Right);
        bar.Children.Add(add);
        bar.Children.Add(Ui.Row(_search, _drinkCount.With(t => t.VerticalAlignment = VerticalAlignment.Center).Margin(8, 0, 0, 0)));

        _drinkList.ItemsSource = _visible;
        _drinkList.ItemTemplate = new FuncDataTemplate<DrinkRow>((row, _) => row == null ? new Panel() : DrinkRowView(row));
        _drinkList.DoubleTapped += async (_, _) => { if (_drinkList.SelectedItem is DrinkRow r) await OpenEditor(r.Id); };
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar);
        panel.Children.Add(_drinkList);
        return panel;
    }

    private Control DrinkRowView(DrinkRow r)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("56,*,130,Auto"), Margin = new Thickness(4, 4) };
        var badge = new Panel();
        if (r.LoadThumb() is { } thumb)
            badge.Children.Add(new Image { Source = thumb, Stretch = Stretch.Uniform, Margin = new Thickness(3) });
        else
        {
            badge.Children.Add(new Rectangle { RadiusX = 7, RadiusY = 7, Fill = Ui.BrushOf(r.Drink.Color) });
            badge.Children.Add(new TextBlock { Text = r.Initials, Foreground = Brushes.White, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        grid.Children.Add(new Border
        {
            Width = 48, Height = 64, CornerRadius = new CornerRadius(8), Background = Brushes.White, ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0, 0, 0)), BorderThickness = new Thickness(1), Child = badge,
        });
        var names = Ui.Column(0,
            new TextBlock { Text = r.Drink.Name, FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = r.Subtitle, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
        names.VerticalAlignment = VerticalAlignment.Center;
        names.Margin = new Thickness(10, 0);
        Grid.SetColumn(names, 1);
        grid.Children.Add(names);
        var rating = new TextBlock { Text = r.RatingText, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
        Grid.SetColumn(rating, 2);
        grid.Children.Add(rating);
        var id = r.Id;
        var buttons = Ui.Row(Ui.Button("Edit", async () => await OpenEditor(id)), Ui.Button("Delete", async () => await DeleteDrink(id)));
        buttons.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(buttons, 3);
        grid.Children.Add(buttons);
        return grid;
    }

    private static Grid TableRow(string columns, IEnumerable<string> cells, bool header = false)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        var i = 0;
        foreach (var c in cells)
        {
            var t = new TextBlock { Text = c, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
            if (header) { t.FontWeight = FontWeight.SemiBold; t.Opacity = 0.7; t.FontSize = 12; }
            Grid.SetColumn(t, i++);
            g.Children.Add(t);
        }
        return g;
    }

    private const string UserColumns = "260,110,100,170,130,*";
    private const string PhoneColumns = "300,200,200,*";

    private Control UsersTab()
    {
        var buttons = Ui.Row(
            Ui.Button("+  Add user…", AddUser, accent: true),
            Ui.Button("Rename…", RenameUser),
            Ui.Button("Set temporary password…", SetPassword),
            Ui.Button("Clear security questions…", ClearQuestions),
            Ui.Button("Delete user…", DeleteUser));
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(Ui.Muted("People sign up from the app, or add them here with a temporary password. Usernames are shown here but stored encrypted.").Margin(0, 0, 16, 0));
        _userList.ItemTemplate = new FuncDataTemplate<UserInfo>((u, _) => u == null ? new Panel() : TableRow(UserColumns,
        [
            u.Username, u.RatingCount.ToString(), u.FriendCount.ToString(),
            u.HasSecurityQuestions ? "Set" : "Not set yet",
            u.MustChangePassword ? "Temporary" : "Own",
            u.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(u.CreatedAt).LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "",
        ]));
        return Table(bar, TableRow(UserColumns, ["Username", "Ratings", "Friends", "Security questions", "Password", "Joined"], header: true), _userList);
    }

    private const string ReportColumns = "140,190,*,170,150,120";
    private readonly ListBox _reportList = new();
    private TabItem _reportsTab = null!;

    private Control ReportsTab()
    {
        var buttons = Ui.Row(
            Ui.Button("Delete the comment", RemoveComment),
            Ui.Button("Delete the rating", RemoveReview),
            Ui.Button("Keep the review", DismissReport));
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(Ui.Muted("Reviews people reported from the app. Delete the comment (the score stays), delete the whole rating, " +
                                  "or keep the review. To remove a person, use Users → Delete user.").Margin(0, 0, 16, 0));
        _reportList.ItemTemplate = new FuncDataTemplate<ReportGroup>((g, _) => g == null ? new Panel() : TableRow(ReportColumns,
        [
            g.Author, g.DrinkName,
            !g.ReviewExists ? "(the rating was deleted)" : g.Comment.Length == 0 ? "(no comment now)" : $"“{g.Comment}”",
            string.Join(", ", g.Reasons), string.Join(", ", g.Reporters),
            DateTimeOffset.FromUnixTimeMilliseconds(g.LastAt).LocalDateTime.ToString("d MMM HH:mm", CultureInfo.CurrentCulture),
        ]));
        return Table(bar, TableRow(ReportColumns, ["Review by", "Drink", "Comment", "Reason", "Reported by", "Last report"], header: true), _reportList);
    }

    private async Task<ReportGroup?> SelectedReport()
    {
        if (_reportList.SelectedItem is ReportGroup g) return g;
        await Dialogs.Message(this, "Reports", "Select a reported review first.");
        return null;
    }

    private async Task RemoveComment()
    {
        if (await SelectedReport() is not { } g) return;
        if (await Dialogs.Confirm(this, "Delete the comment", $"Delete {g.Author}'s comment on {g.DrinkName}?\n\nTheir score stays. The comment can't be brought back.", "Delete", "Cancel"))
            App.Store.RemoveReviewComment(g.Author, g.DrinkId);
    }

    private async Task RemoveReview()
    {
        if (await SelectedReport() is not { } g) return;
        if (await Dialogs.Confirm(this, "Delete the rating", $"Delete {g.Author}'s whole rating of {g.DrinkName} (score and comment)?\n\nIt can't be undone.", "Delete", "Cancel"))
            App.Store.RemoveReview(g.Author, g.DrinkId);
    }

    private async Task DismissReport()
    {
        if (await SelectedReport() is not { } g) return;
        App.Store.DismissReports(g.Author, g.DrinkId);
    }

    private async Task DeleteUser()
    {
        if (await SelectedUser() is not { } user) return;
        var ratings = App.Store.RatingsFor(user).Count;
        if (!await Dialogs.Confirm(this, "Delete user", $"Delete the account “{user}”?\n\nThis removes the account and everything about it: {ratings} rating{(ratings == 1 ? "" : "s")} and comments, " +
                "friends, security questions, blocks and reports. They're signed out on every phone. It can't be undone (except by restoring a backup).", "Delete", "Cancel")) return;
        try { App.Store.DeleteUser(user); }
        catch (StoreException ex) { await Dialogs.Message(this, "Delete user", ex.Message); }
    }

    private Control PhonesTab()
    {
        var buttons = Ui.Row(Ui.Button("+  Pair a phone", OpenPairing, accent: true), Ui.Button("Remove phone…", RemovePhone));
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(Ui.Muted("Only paired phones can connect: the server turns away everything else before it even answers. " +
                                  "Pair each phone once with a one-time code; remove a phone if it's lost or replaced.").Margin(0, 0, 16, 0));
        _phoneList.ItemTemplate = new FuncDataTemplate<PairedDevice>((d, _) => d == null ? new Panel() : TableRow(PhoneColumns, [d.Name, When(d.PairedAt), When(d.LastSeen), d.Id]));
        return Table(bar, TableRow(PhoneColumns, ["Phone", "Paired", "Last seen", "ID"], header: true), _phoneList);
    }

    private static Control Table(Control bar, Control header, ListBox list)
    {
        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(header, Dock.Top);
        header.Margin = new Thickness(12, 0, 12, 6);
        panel.Children.Add(bar);
        panel.Children.Add(header);
        panel.Children.Add(list);
        return panel;
    }

    private Control ConnectionTab()
    {
        var left = Ui.Column(0,
            Ui.Overline("Public address"),
            Ui.Muted("Your static public IP (or a host name). Phones outside your home network connect to this; it's shown with every pairing code."),
            Ui.Row(_publicAddress, Ui.Button("Save", SavePublicAddress)).Margin(0, 8, 0, 0),

            Ui.Overline("Port (TCP)", 22),
            Ui.Row(_port, Ui.Button("Restart server", RestartServer)),
            Ui.Muted($"On your router, forward this one TCP port to this {App.Machine}'s local address (below). Don't forward anything else.").Margin(0, 6, 0, 0),
            _addresses.Margin(0, 8, 0, 0),

            Ui.Overline("Firewall", 22),
            _firewallText,

            Ui.Overline("Server certificate", 22),
            Ui.Muted("Phones remember this server's public key when they pair and refuse any other server. Fingerprint:"),
            _fingerprint.Margin(0, 6, 0, 0),

            Ui.Overline("Data folder", 22),
            new SelectableTextBlock { Text = App.DataDir, TextWrapping = TextWrapping.Wrap },
            Ui.Muted("Accounts, ratings, friends and paired phones are stored encrypted (AES-256), locked with the master password. " +
                     "Backups work on Windows, Mac and Linux: to move the server, Back up now, copy the backup to the new computer, " +
                     "install Voltage Server there and choose Restore a backup from another computer.").Margin(0, 4, 0, 0),
            Ui.Row(Ui.Button("Open data folder", () => App.OpenFolder(App.DataDir)), Ui.Button("Back up now", BackupNow), Ui.Button("Restore a backup…", RestoreAsync)).Margin(0, 8, 0, 0),

            Ui.Overline("Master password", 22),
            _rememberBox,
            Ui.Muted(!Vault.CanRemember ? App.NoKeyringHint : "Off: the master password is asked every time Voltage Server starts. On: the key is kept in your login " +
                     (OperatingSystem.IsLinux() ? "keyring." : "keychain."), 12).Margin(28, 2, 0, 0),
            Ui.Button("Change master password…", ChangeMasterPassword).Margin(0, 8, 0, 0),

            Ui.Overline("Starting", 22),
            _autostartBox,
            _startMinimizedBox.Margin(0, 6, 0, 0),
            _startingHint.Margin(28, 2, 0, 0),
            Ui.Column(0,
                Ui.Muted("Closing the window keeps the server running. To see it again, use the tray icon, or open Voltage Server from the app menu again."),
                Ui.Button("Quit Voltage Server…", App.AskToQuit).Margin(0, 8, 0, 0))
                .With(c => c.IsVisible = OperatingSystem.IsLinux()).Margin(0, 10, 0, 0),

            Ui.Overline("Updates", 22),
            _updateText,
            Ui.Row(_updateButton = Ui.Button("Check for updates", CheckForUpdates), _updateProgress).Margin(0, 8, 0, 0));
        var scroll = new ScrollViewer { Content = left, Width = 460, Margin = new Thickness(0, 0, 24, 0), Padding = new Thickness(0, 0, 14, 0) };
        var log = new ListBox { ItemsSource = _log, FontFamily = Ui.Mono, FontSize = 12 };
        var logPanel = new DockPanel();
        var logTitle = Ui.Overline("Requests");
        DockPanel.SetDock(logTitle, Dock.Top);
        logPanel.Children.Add(logTitle);
        logPanel.Children.Add(log);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 16, 0, 0) };
        grid.Children.Add(scroll);
        Grid.SetColumn(logPanel, 1);
        grid.Children.Add(logPanel);
        return grid;
    }

    // ---- server ------------------------------------------------------------------------------

    public async Task StartServerAsync(int port)
    {
        SetStatus(Brushes.Gray, "Starting…");
        try
        {
            await App.Server.StartAsync(port);
            ShowRunning();
        }
        catch (Exception e)
        {
            SetStatus(Brushes.IndianRed, "Not running");
            var hint = e is IOException || e.InnerException is SocketException
                ? $"Port {port} is already in use — is Voltage Server already open? You can pick another port on the Connection tab."
                : e.Message;
            await Dialogs.Message(this, "Voltage Server", "The server couldn't start.\n\n" + hint);
        }
        _addresses.Text = string.Join(Environment.NewLine, LanAddresses().Select(ip => $"This {App.Machine} on the local network: {ip}:{port}"));
        if (_addresses.Text.Length == 0) _addresses.Text = "No network connection found";
        _firewallText.Text = OperatingSystem.IsMacOS()
            ? "If the macOS firewall is on, macOS asks the first time whether Voltage Server may accept incoming connections: choose Allow. " +
              "You can check it in System Settings → Network → Firewall → Options."
            : OperatingSystem.IsLinux()
            ? "If this PC has a firewall, open only the port above in a terminal.\n" +
              $"Ubuntu, Debian, Mint:  sudo ufw allow {port}/tcp\n" +
              $"Fedora, openSUSE:  sudo firewall-cmd --permanent --add-port={port}/tcp && sudo firewall-cmd --reload"
            : "This test build doesn't manage the firewall. Use the Windows server for that.";
    }

    private void ShowRunning() =>
        SetStatus(Brushes.LimeGreen, $"Running · port {App.Server.Port} · {App.Devices.All().Count} paired phones");

    private void SetStatus(IBrush dot, string text)
    {
        _statusDot.Fill = dot;
        _statusText.Text = text;
        App.SetTrayStatus(text);
    }

    /// <summary>IPv4 addresses of this computer; adapters with a default gateway (the real LAN, not VPNs) first.</summary>
    public static IEnumerable<string> LanAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (Props: n.GetIPProperties(), n))
            .OrderByDescending(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)))
            .SelectMany(x => x.Props.UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
            .Select(a => a.Address.ToString())
            .Distinct();

    private void SavePublicAddress()
    {
        var a = (_publicAddress.Text ?? "").Trim();
        if (a.Contains("://")) a = a[(a.IndexOf("://", StringComparison.Ordinal) + 3)..];
        a = a.TrimEnd('/');
        if (a.Contains(':') && !a.Contains('[')) a = a[..a.LastIndexOf(':')]; // the port is set separately
        _publicAddress.Text = a;
        App.Settings.PublicAddress = a;
        App.SaveSettings();
    }

    private async Task RestartServer()
    {
        if (!int.TryParse((_port.Text ?? "").Trim(), out var port) || port is < 1024 or > 65535)
        {
            await Dialogs.Message(this, "Voltage Server", "Enter a port between 1024 and 65535.");
            return;
        }
        App.Settings.Port = port;
        App.SaveSettings();
        await StartServerAsync(port);
    }

    // ---- phones ------------------------------------------------------------------------------

    private static string When(long ms) => ms > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture) : "";

    private void RefreshPhones()
    {
        var selected = (_phoneList.SelectedItem as PairedDevice)?.Id;
        var all = App.Devices.All();
        _phoneList.ItemsSource = all;
        _phoneList.SelectedItem = all.FirstOrDefault(d => d.Id == selected);
        if (App.Server?.Running == true) ShowRunning();
    }

    /// <summary>Opens the pairing window (from the menu bar or the Phones tab).</summary>
    public async Task OpenPairing()
    {
        if (OwnedWindows.OfType<PairWindow>().FirstOrDefault() is { } open) { open.Activate(); return; }
        _tabs.SelectedItem = _phonesTab;
        await new PairWindow().Run(this);
    }

    private async Task RemovePhone()
    {
        if (_phoneList.SelectedItem is not PairedDevice d) { await Dialogs.Message(this, "Phones", "Select a phone first."); return; }
        if (await Dialogs.Confirm(this, "Remove phone", $"Remove “{d.Name}”?\n\nIt can't connect to the server any more until it's paired again with a new code.", "Remove", "Cancel"))
            App.Devices.Remove(d.Id);
    }

    // ---- drinks ------------------------------------------------------------------------------

    private void RefreshAll()
    {
        var drinks = App.Store.Drinks();
        var stats = App.Store.Ratings().GroupBy(r => r.DrinkId)
            .ToDictionary(g => g.Key, g => (Avg: g.Average(r => r.Score), Count: g.Count()));
        var keep = new HashSet<string>();
        foreach (var d in drinks)
        {
            keep.Add(d.Id);
            var s = stats.GetValueOrDefault(d.Id);
            var row = new DrinkRow(d, s.Avg, s.Count);
            if (!_rows.TryGetValue(d.Id, out var old) || old.Signature != row.Signature) _rows[d.Id] = row;
        }
        foreach (var gone in _rows.Keys.Where(k => !keep.Contains(k)).ToList()) _rows.Remove(gone);
        ApplyFilter();
        _drinkCount.Text = $"{drinks.Count} drinks · {drinks.Count(d => d.Image != null)} with photos";

        var selectedUser = (_userList.SelectedItem as UserInfo)?.Username;
        var users = App.Store.Users();
        _userList.ItemsSource = users;
        _userList.SelectedItem = users.FirstOrDefault(u => u.Username == selectedUser);

        var reports = App.Store.ReportGroups();
        _reportList.ItemsSource = reports;
        _reportsTab.Header = reports.Count > 0 ? $"Reports ({reports.Count})" : "Reports";
    }

    /// <summary>Brings the visible list in line with the search, replacing only rows that changed.</summary>
    private void ApplyFilter()
    {
        var q = (_search.Text ?? "").Trim();
        var wanted = _rows.Values
            .Where(r => q.Length == 0 || r.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Drink.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < _visible.Count && ReferenceEquals(_visible[i], wanted[i])) continue;
            var at = -1;
            for (var j = i + 1; j < _visible.Count; j++) if (_visible[j].Id == wanted[i].Id) { at = j; break; }
            if (i < _visible.Count && _visible[i].Id == wanted[i].Id) _visible[i] = wanted[i];
            else if (at >= 0) { _visible.RemoveAt(at); _visible.Insert(i, wanted[i]); }
            else _visible.Insert(i, wanted[i]);
        }
        while (_visible.Count > wanted.Count) _visible.RemoveAt(_visible.Count - 1);
    }

    private async Task OpenEditor(string id)
    {
        var d = App.Store.GetDrink(id);
        if (d != null) await new DrinkEditorWindow(d).Run(this);
    }

    private async Task DeleteDrink(string id)
    {
        var d = App.Store.GetDrink(id);
        if (d == null) return;
        var count = App.Store.Ratings().Count(r => r.DrinkId == d.Id);
        var msg = $"Delete “{d.Name}”?\n\nThis removes the drink, its photo and {count} rating{(count == 1 ? "" : "s")} for everyone. It can't be undone.";
        if (await Dialogs.Confirm(this, "Delete drink", msg, "Delete", "Cancel")) App.Store.DeleteDrink(d.Id);
    }

    // ---- users -------------------------------------------------------------------------------

    private async Task<string?> SelectedUser()
    {
        if (_userList.SelectedItem is UserInfo u) return u.Username;
        await Dialogs.Message(this, "Users", "Select a user first.");
        return null;
    }

    private async Task AddUser()
    {
        while (await Dialogs.AskNewUser(this) is { } input)
        {
            try
            {
                var name = App.Store.AddUser(input.Username, input.Password);
                await Dialogs.Message(this, "Add user", $"Added {name}.\n\nThey sign in with this username and the temporary password, then choose their own password and security questions.");
                return;
            }
            catch (StoreException ex) { await Dialogs.Message(this, "Add user", ex.Message); }
        }
    }

    private async Task RenameUser()
    {
        if (await SelectedUser() is not { } user) return;
        var name = await Dialogs.AskText(this, "Rename user",
            $"New username for {user} (3–20 letters, numbers or _).\nTheir ratings and friends move with them. They stay signed in, but sign in with the new name from now on.", user);
        if (name == null || name.Trim() == user) return;
        try
        {
            var renamed = App.Store.RenameUser(user, name);
            await Dialogs.Message(this, "Rename user", $"{user} is now {renamed}.");
        }
        catch (StoreException ex) { await Dialogs.Message(this, "Rename user", ex.Message); }
    }

    private async Task SetPassword()
    {
        if (await SelectedUser() is not { } user) return;
        var pw = await Dialogs.AskPassword(this, "Set temporary password",
            $"Temporary password for {user} (at least 4 characters).\nThey'll be signed out, and must choose their own password at their next sign-in.");
        if (pw == null) return;
        try
        {
            App.Store.SetTemporaryPassword(user, pw);
            await Dialogs.Message(this, "Set password", $"Temporary password set for {user}.");
        }
        catch (StoreException ex) { await Dialogs.Message(this, "Set password", ex.Message); }
    }

    private async Task ClearQuestions()
    {
        if (await SelectedUser() is not { } user) return;
        if (await Dialogs.Confirm(this, "Clear security questions", $"Clear {user}'s security questions?\n\nThey'll be asked to choose new ones at their next sign-in."))
            App.Store.ClearSecurityQuestions(user);
    }

    // ---- backups and master password ---------------------------------------------------------

    /// <summary>Checks GitHub; a found update is kept, so the next click offers it again without asking GitHub.</summary>
    private async Task CheckForUpdates()
    {
        const string title = "Check for updates";
        try
        {
            if (_update == null)
            {
                _updateText.Text = "Checking GitHub…";
                _update = await Updates.CheckAsync(App.Version);
                if (_update == null)
                {
                    _updateText.Text = $"You have the newest version ({App.Version}). Checked {DateTime.Now:t}.";
                    return;
                }
            }
            var u = _update;
            _updateText.Text = $"Voltage Server {u.Version} is available (you have {App.Version}).";
            _updateButton.Content = $"Download {u.Version}…";
            var notes = string.IsNullOrWhiteSpace(u.Notes) ? "" : "\n\nWhat's new:\n" + (u.Notes.Length > 700 ? u.Notes[..700].TrimEnd() + "…" : u.Notes);
            if (!await Dialogs.Confirm(this, title,
                    $"Voltage Server {u.Version} is available. You have {App.Version}.{notes}\n\n" +
                    $"Download it ({u.Size / 1048576.0:0.#} MB) to your Downloads folder?", "Download", "Not now"))
                return;

            _updateProgress.Value = 0;
            _updateProgress.IsVisible = true;
            var progress = new Progress<double>(p =>
            {
                _updateProgress.Value = p;
                _updateText.Text = $"Downloading {u.Version}… {p:P0}";
            });
            var downloads = DownloadsDir();
            var zip = await Updates.DownloadAsync(u, App.Version, downloads, progress);
            _updateText.Text = $"Downloaded {u.FileName} to Downloads (checksum verified).";
            RevealFile(zip);
            await Dialogs.Message(this, title,
                $"{u.FileName} is in your Downloads folder, and its checksum matches the release.\n\n" +
                "To install it:\n" + (OperatingSystem.IsLinux()
                ? "In a terminal, run these two commands. The installer stops this server first.\n" +
                  $"   cd \"{downloads}\" && tar -xzf {u.FileName}\n" +
                  $"   ./{u.FileName.Replace(".tar.gz", "")}/install.sh\n" +
                  "Then open Voltage Server again. Your data and paired phones stay, and a backup is made first."
                :
                "1. Quit Voltage Server (menu bar bolt → Quit Voltage Server).\n" +
                "2. Double-click the zip, then drag Voltage Server to Applications and choose Replace.\n" +
                "3. In Terminal, sign it once (it isn't notarised):\n" +
                "   cd /Applications && xattr -cr \"Voltage Server.app\" && codesign --force --deep --sign - \"Voltage Server.app\"\n" +
                "4. Open Voltage Server again. Your data and paired phones stay, and a backup is made first."));
        }
        catch (UpdateException ex)
        {
            _updateText.Text = ex.Message;
            if (ex.PageUrl != null && await Dialogs.Confirm(this, title, ex.Message + "\n\nOpen the release page on GitHub?", "Open", "Close"))
                OpenUrl(ex.PageUrl);
        }
        finally
        {
            _updateProgress.IsVisible = false;
        }
    }

    /// <summary>The Downloads folder; on Linux its name depends on the language, so ask the desktop.</summary>
    private static string DownloadsDir()
    {
        if (OperatingSystem.IsLinux())
            try
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-user-dir", "DOWNLOAD") { RedirectStandardOutput = true, UseShellExecute = false })!;
                var dir = p.StandardOutput.ReadToEnd().Trim();
                if (Path.IsPathRooted(dir)) return dir;
            }
            catch { /* not installed */ }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static void RevealFile(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            try { App.OpenFolder(Path.GetDirectoryName(path)!); } catch { }
            return;
        }
        var mac = OperatingSystem.IsMacOS();
        var psi = new System.Diagnostics.ProcessStartInfo(mac ? "open" : "explorer.exe") { UseShellExecute = false };
        if (mac) { psi.ArgumentList.Add("-R"); psi.ArgumentList.Add(path); }
        else psi.ArgumentList.Add("/select," + path);
        try { System.Diagnostics.Process.Start(psi); } catch { }
    }

    private static void OpenUrl(string url)
    {
        var psi = OperatingSystem.IsMacOS()
            ? new System.Diagnostics.ProcessStartInfo("open") { UseShellExecute = false }
            : new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true };
        if (OperatingSystem.IsMacOS()) psi.ArgumentList.Add(url);
        try { System.Diagnostics.Process.Start(psi); } catch { }
    }

    private async Task BackupNow()
    {
        try
        {
            var path = await Task.Run(() => DataBackup.Create(App.DataDir, App.Secure, $"data-{App.Version}-manual-{DateTime.Now:yyyyMMdd-HHmmss}"));
            await Dialogs.Message(this, "Back up now", $"Saved an encrypted backup:\n{path}");
        }
        catch (Exception ex) { await Dialogs.Message(this, "Back up now", "Couldn't make a backup.\n\n" + ex.Message); }
    }

    private async Task RestoreAsync()
    {
        Directory.CreateDirectory(DataBackup.BackupDir);
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a backup to restore",
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(DataBackup.BackupDir),
            FileTypeFilter = [new FilePickerFileType("Voltage Server backups") { Patterns = ["*.vltbak"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        var msg = $"Restore “{Path.GetFileName(path)}”?\n\n" +
                  "Voltage Server restarts and replaces all current data (drinks, accounts, ratings, friends, paired phones) with the backup. " +
                  "The current data is saved as a new backup first, so this can be undone.";
        if (!await Dialogs.Confirm(this, "Restore a backup", msg, "Restore", "Cancel")) return;
        try
        {
            // Check it opens (asks for its master password if it was made with a different one).
            var key = App.DataKey;
            var ask = Ui.AskFromBackground(() => this, "Restore a backup");
            if (await Task.Run(() => DataBackup.Open(path, key, ask)) == null) return;
            DataBackup.ScheduleRestore(path);
        }
        catch (Exception ex)
        {
            await Dialogs.Message(this, "Restore a backup", "That backup can't be opened.\n\n" + ex.Message);
            return;
        }
        App.Restart();
    }

    private async Task ChangeMasterPassword()
    {
        const string title = "Change master password";
        var current = await Dialogs.AskPassword(this, title, "Enter the current master password.");
        if (current == null) return;
        if (await Task.Run(() => Vault.Unlock(App.DataDir, current)) == null) { await Dialogs.Message(this, title, "That isn't the current master password."); return; }
        var next = await Dialogs.AskPassword(this, title, $"New master password (at least {Vault.MinPasswordLength} characters).");
        if (next == null) return;
        if (next.Length < Vault.MinPasswordLength) { await Dialogs.Message(this, title, $"Use at least {Vault.MinPasswordLength} characters."); return; }
        if (await Dialogs.AskPassword(this, title, "Type the new master password again.") != next)
        {
            await Dialogs.Message(this, title, "The two passwords don't match. Nothing was changed.");
            return;
        }
        await Task.Run(() => Vault.Create(App.DataDir, App.DataKey, next));
        await Dialogs.Message(this, title, "Master password changed.\n\nBackups made before now still open with the old master password.");
    }

    private async void RememberChanged()
    {
        if (!_loaded) return;
        try
        {
            if (_rememberBox.IsChecked == true) Vault.Remember(App.DataKey); else Vault.Forget();
        }
        catch (Exception ex)
        {
            await Dialogs.Message(this, "Master password", ex.Message);
            _rememberBox.IsChecked = Vault.IsRemembered;
        }
        UpdateStartingHint();
    }

    private async void AutostartChanged()
    {
        if (!_loaded) return;
        try { Autostart.Set(_autostartBox.IsChecked == true); }
        catch (Exception ex)
        {
            await Dialogs.Message(this, "Voltage Server", "Couldn't change starting at log-in:\n" + ex.Message);
            _autostartBox.IsChecked = Autostart.IsEnabled;
        }
        UpdateStartingHint();
    }

    private void UpdateStartingHint()
    {
        var hints = new List<string>();
        if (_startMinimizedBox.IsChecked == true)
            hints.Add(OperatingSystem.IsMacOS()
                ? "Voltage Server starts with only the menu bar icon; choose Open Voltage Server there to see the window. Phones can connect as usual."
                : OperatingSystem.IsLinux()
                ? "Voltage Server starts without its window; click the tray icon or open Voltage Server from the app menu to see it. Phones can connect as usual."
                : "Voltage Server starts with only the tray icon; click it to open the window. Phones can connect as usual.");
        if ((_autostartBox.IsChecked == true || _startMinimizedBox.IsChecked == true) && !Vault.IsRemembered)
            hints.Add($"“Remember on this {App.Machine}” is off, so the master password is still asked when it starts.");
        _startingHint.Text = string.Join(" ", hints);
        _startingHint.IsVisible = hints.Count > 0;
    }
}

/// <summary>One row in the drinks list (immutable: a changed drink gets a new row, which redraws it).</summary>
internal sealed class DrinkRow(Drink d, double avg, int count)
{
    public Drink Drink { get; } = d;
    public string Id => Drink.Id;
    public string Subtitle => string.Join(" · ", new[] { Drink.Brand, Drink.Flavor, Drink.SugarFree ? "Sugar free" : "", Drink.CaffeineFree ? "Caffeine free" : "", Drink.Id }
        .Where(s => s.Length > 0));
    public string RatingText => count == 0 ? "No ratings" : $"★ {avg.ToString("0.0", CultureInfo.InvariantCulture)}  ({count})";
    public string SearchText => $"{Drink.Name} {Drink.Brand} {Drink.Flavor} {Drink.Id}";
    public string Initials => string.Concat(Drink.Brand.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    private string? ImagePath => Drink.Image == null ? null : Path.Combine(App.DataDir, Drink.Image.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Everything shown in the row, including the photo's write time (so a replaced photo redraws).</summary>
    public string Signature { get; } = string.Join("|", d.Name, d.Brand, d.Flavor, d.SugarFree, d.CaffeineFree, d.Color, d.Image,
        d.Image == null ? 0 : File.Exists(Path.Combine(App.DataDir, d.Image.Replace('/', Path.DirectorySeparatorChar)))
            ? File.GetLastWriteTimeUtc(Path.Combine(App.DataDir, d.Image.Replace('/', Path.DirectorySeparatorChar))).Ticks : 0,
        avg, count);

    private Bitmap? _thumb;
    private bool _thumbLoaded;

    /// <summary>Loaded when the row is first drawn, so only rows on screen read their file.</summary>
    public Bitmap? LoadThumb()
    {
        if (_thumbLoaded) return _thumb;
        _thumbLoaded = true;
        if (ImagePath is not { } path || !File.Exists(path)) return null;
        try
        {
            using var s = File.OpenRead(path);
            _thumb = Bitmap.DecodeToHeight(s, 128);
        }
        catch { _thumb = null; }
        return _thumb;
    }
}
