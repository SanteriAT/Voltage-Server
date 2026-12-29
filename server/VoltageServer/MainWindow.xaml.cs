using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoltageServer.Data;

namespace VoltageServer;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<DrinkRow> _rows = [];
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _refreshTimer;

    public MainWindow() : this(false) { }

    // layoutOnly: just the window for --self-test, without the server and its data.
    internal MainWindow(bool layoutOnly)
    {
        InitializeComponent();
        if (layoutOnly) return;
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.SortDescriptions.Add(new SortDescription(nameof(DrinkRow.Name), ListSortDirection.Ascending));
        _view.Filter = o => Matches((DrinkRow)o, SearchBox.Text);
        DrinkList.ItemsSource = _view;
        DataDirText.Text = App.DataDir;
        VersionText.Text = "version " + App.Version;
        RememberPcBox.IsChecked = Vault.IsRemembered;
        AutostartBox.IsChecked = Autostart.IsEnabled;
        StartMinimizedBox.IsChecked = App.Settings.StartMinimized;
        UpdateStartingHint();
        PortBox.Text = App.Settings.Port.ToString();
        PublicAddressBox.Text = App.Settings.PublicAddress;
        FingerprintBox.Text = App.Identity.Fingerprint;
        App.Devices.Changed += () => Dispatcher.BeginInvoke(RefreshPhones);
        RefreshPhones();

        // Phones change ratings all the time; batch the UI refresh.
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RefreshAll(); };
        App.Store.Changed += () => Dispatcher.BeginInvoke(() => { _refreshTimer.Stop(); _refreshTimer.Start(); });
        App.Server.Log += line => Dispatcher.BeginInvoke(() =>
        {
            LogList.Items.Insert(0, line);
            while (LogList.Items.Count > 500) LogList.Items.RemoveAt(LogList.Items.Count - 1);
        });
        RefreshAll();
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
            MessageBox.Show(this, "The server couldn't start.\n\n" + hint, "Voltage Server", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        AddressBox.Text = string.Join(Environment.NewLine, LocalAddresses().Select(ip => $"This PC on the local network: {ip}:{port}"));
        if (AddressBox.Text.Length == 0) AddressBox.Text = "No network connection found";
        RefreshFirewall();
    }

    public static IEnumerable<string> LanAddresses() => LocalAddresses();

    private void ShowRunning() =>
        SetStatus(Brushes.LimeGreen, $"Running · port {App.Server.Port} · {App.Devices.All().Count} paired phones");

    private void RefreshFirewall()
    {
        var port = App.Server.Port > 0 ? App.Server.Port : App.Settings.Port;
        (FirewallText.Text, FirewallButton.Content) = Security.Firewall.Check(port) switch
        {
            Security.Firewall.State.Allowed => ($"✓ Allowed: inbound TCP port {port} for Voltage Server.", "Recreate firewall rule…"),
            Security.Firewall.State.WrongPort => ($"The firewall rule is for a different port. Phones can't reach port {port}.", "Fix firewall rule…"),
            Security.Firewall.State.Missing => ($"No rule yet. Phones on other devices can't reach port {port}.", "Allow through firewall…"),
            _ => ("Couldn't read the firewall settings.", "Allow through firewall…"),
        };
    }

    private void Firewall_Click(object sender, RoutedEventArgs e)
    {
        var port = App.Server.Port > 0 ? App.Server.Port : App.Settings.Port;
        if (!Security.Firewall.Allow(port))
            MessageBox.Show(this, "The firewall wasn't changed (the admin prompt was declined).", "Windows Firewall");
        RefreshFirewall();
    }

    private void SavePublicAddress_Click(object sender, RoutedEventArgs e)
    {
        var a = PublicAddressBox.Text.Trim();
        if (a.Contains("://")) a = a[(a.IndexOf("://") + 3)..];
        a = a.TrimEnd('/');
        if (a.Contains(':') && !a.Contains('[')) a = a[..a.LastIndexOf(':')]; // the port is set separately
        PublicAddressBox.Text = a;
        App.Settings.PublicAddress = a;
        App.SaveSettings();
    }

    // ---- phones ------------------------------------------------------------------------------

    private void RefreshPhones()
    {
        static string When(long ms) => ms > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture) : "";
        PhoneList.ItemsSource = App.Devices.All().Select(d => new { d.Id, d.Name, Paired = When(d.PairedAt), LastSeen = When(d.LastSeen) }).ToList();
        if (App.Server?.Running == true)
            ShowRunning();
    }

    private void PairPhone_Click(object sender, RoutedEventArgs e) => OpenPairing();

    private void RemovePhone_Click(object sender, RoutedEventArgs e)
    {
        var item = PhoneList.SelectedItem;
        var id = item?.GetType().GetProperty("Id")?.GetValue(item) as string;
        var name = item?.GetType().GetProperty("Name")?.GetValue(item) as string;
        if (id == null) { MessageBox.Show(this, "Select a phone first.", "Phones"); return; }
        if (MessageBox.Show(this, $"Remove “{name}”?\n\nIt can't connect to the server any more until it's paired again with a new code.",
                "Remove phone", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            App.Devices.Remove(id);
    }

    private void SetStatus(Brush dot, string text)
    {
        StatusDot.Fill = dot;
        StatusText.Text = text;
        App.Tray?.SetStatus(text);
    }

    /// <summary>The window's close button hides it to the tray; the server keeps running.</summary>
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (App.Exiting) return;
        e.Cancel = true;
        // Child dialogs (pairing, add drink) close with the window.
        foreach (var w in OwnedWindows.Cast<Window>().ToList()) w.Close();
        Hide();
        App.Tray?.NotifyHidden();
    }

    /// <summary>Opens the pairing dialog (from the tray menu or the Phones tab).</summary>
    public void OpenPairing()
    {
        if (OwnedWindows.OfType<PairWindow>().FirstOrDefault() is { } open) { open.Activate(); return; }
        Tabs.SelectedItem = PhonesTab;
        new PairWindow { Owner = this }.ShowDialog();
    }

    /// <summary>IPv4 addresses of this PC; adapters with a default gateway (the real LAN, not VPNs) first.</summary>
    private static IEnumerable<string> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (Props: n.GetIPProperties(), n))
            .OrderByDescending(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)))
            .SelectMany(x => x.Props.UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
            .Select(a => a.Address.ToString())
            .Distinct();

    private async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            MessageBox.Show(this, "Enter a port between 1024 and 65535.", "Voltage Server");
            return;
        }
        App.Settings.Port = port;
        App.SaveSettings();
        await StartServerAsync(port);
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{App.DataDir}\"") { UseShellExecute = true });

    // ---- drinks ------------------------------------------------------------------------------

    private void RefreshAll()
    {
        var drinks = App.Store.Drinks();
        var stats = App.Store.Ratings().GroupBy(r => r.DrinkId)
            .ToDictionary(g => g.Key, g => (Avg: g.Average(r => r.Score), Count: g.Count()));
        var byId = _rows.ToDictionary(r => r.Id);
        var keep = new HashSet<string>();
        foreach (var d in drinks)
        {
            keep.Add(d.Id);
            var s = stats.GetValueOrDefault(d.Id);
            if (byId.TryGetValue(d.Id, out var row)) row.Update(d, s.Avg, s.Count);
            else _rows.Add(new DrinkRow(d, s.Avg, s.Count));
        }
        foreach (var gone in _rows.Where(r => !keep.Contains(r.Id)).ToList()) _rows.Remove(gone);
        _view.Refresh();
        DrinkCount.Text = $"{drinks.Count} drinks · {drinks.Count(d => d.Image != null)} with photos";

        UserList.ItemsSource = App.Store.Users().Select(u => new
        {
            u.Username,
            u.RatingCount,
            u.FriendCount,
            Security = u.HasSecurityQuestions ? "Set" : "Not set yet",
            Password = u.MustChangePassword ? "Temporary" : "Own",
            Joined = u.CreatedAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(u.CreatedAt).LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : "",
        }).ToList();

        var reports = App.Store.ReportGroups();
        ReportList.ItemsSource = reports.Select(g => new ReportRow(g)).ToList();
        ReportsTab.Header = reports.Count > 0 ? $"Reports ({reports.Count})" : "Reports";
    }

    /// <summary>One reported review in the Reports tab.</summary>
    private sealed class ReportRow(ReportGroup g)
    {
        public ReportGroup Group { get; } = g;
        public string Author => Group.Author;
        public string Drink => Group.DrinkName;
        public string Comment => !Group.ReviewExists ? "(the rating was deleted)" : Group.Comment.Length == 0 ? "(no comment now)" : $"“{Group.Comment}”";
        public string Reasons => string.Join(", ", Group.Reasons);
        public string Reporters => string.Join(", ", Group.Reporters);
        public string When => DateTimeOffset.FromUnixTimeMilliseconds(Group.LastAt).LocalDateTime.ToString("d MMM HH:mm", CultureInfo.CurrentCulture);
    }

    private ReportGroup? SelectedReport()
    {
        var g = (ReportList.SelectedItem as ReportRow)?.Group;
        if (g == null) MessageBox.Show(this, "Select a reported review first.", "Reports");
        return g;
    }

    private void RemoveComment_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedReport() is not { } g) return;
        if (MessageBox.Show(this, $"Delete {g.Author}'s comment on {g.DrinkName}?\n\nTheir score stays. The comment can't be brought back.",
                "Delete the comment", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            App.Store.RemoveReviewComment(g.Author, g.DrinkId);
    }

    private void RemoveReview_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedReport() is not { } g) return;
        if (MessageBox.Show(this, $"Delete {g.Author}'s whole rating of {g.DrinkName} (score and comment)?\n\nIt can't be undone.",
                "Delete the rating", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            App.Store.RemoveReview(g.Author, g.DrinkId);
    }

    private void DismissReport_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedReport() is not { } g) return;
        App.Store.DismissReports(g.Author, g.DrinkId);
    }

    private void DeleteUser_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedUser() is not { } user) return;
        var ratings = App.Store.RatingsFor(user).Count;
        if (MessageBox.Show(this, $"Delete the account “{user}”?\n\nThis removes the account and everything about it: {ratings} rating{(ratings == 1 ? "" : "s")} and comments, " +
                "friends, security questions, blocks and reports. They're signed out on every phone. It can't be undone (except by restoring a backup).",
                "Delete user", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { App.Store.DeleteUser(user); }
        catch (StoreException ex) { MessageBox.Show(this, ex.Message, "Delete user"); }
    }

    private static bool Matches(DrinkRow r, string query)
    {
        var q = query.Trim();
        return q.Length == 0 || r.SearchText.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _view?.Refresh();
    }

    private void AddDrink_Click(object sender, RoutedEventArgs e) => new DrinkEditorWindow(null) { Owner = this }.ShowDialog();

    private void EditDrink_Click(object sender, RoutedEventArgs e) => OpenEditor((string)((Button)sender).Tag);

    private void DrinkList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DrinkList.SelectedItem is DrinkRow r) OpenEditor(r.Id);
    }

    private void OpenEditor(string id)
    {
        var d = App.Store.GetDrink(id);
        if (d != null) new DrinkEditorWindow(d) { Owner = this }.ShowDialog();
    }

    private void DeleteDrink_Click(object sender, RoutedEventArgs e)
    {
        var d = App.Store.GetDrink((string)((Button)sender).Tag);
        if (d == null) return;
        var count = App.Store.Ratings().Count(r => r.DrinkId == d.Id);
        var msg = $"Delete “{d.Name}”?\n\nThis removes the drink, its photo and {count} rating{(count == 1 ? "" : "s")} for everyone. It can't be undone.";
        if (MessageBox.Show(this, msg, "Delete drink", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            App.Store.DeleteDrink(d.Id);
    }

    // ---- users -------------------------------------------------------------------------------

    private string? SelectedUser()
    {
        var user = UserList.SelectedItem?.GetType().GetProperty("Username")?.GetValue(UserList.SelectedItem) as string;
        if (user == null) MessageBox.Show(this, "Select a user first.", "Users");
        return user;
    }

    private void SetPassword_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedUser() is not { } user) return;
        var pw = PromptWindow.Ask(this, "Set temporary password",
            $"Temporary password for {user} (at least 4 characters).\nThey'll be signed out, and must choose their own password at their next sign-in.");
        if (pw == null) return;
        try
        {
            App.Store.SetTemporaryPassword(user, pw);
            MessageBox.Show(this, $"Temporary password set for {user}.", "Set password");
        }
        catch (StoreException ex) { MessageBox.Show(this, ex.Message, "Set password"); }
    }

    private void AddUser_Click(object sender, RoutedEventArgs e)
    {
        while (PromptWindow.AskNewUser(this) is { } input)
        {
            try
            {
                var name = App.Store.AddUser(input.Username, input.Password);
                MessageBox.Show(this, $"Added {name}.\n\nThey sign in with this username and the temporary password, then choose their own password and security questions.",
                    "Add user");
                return;
            }
            catch (StoreException ex) { MessageBox.Show(this, ex.Message, "Add user"); }
        }
    }

    // Found by the last check; the next click offers it again without asking GitHub.
    private UpdateInfo? _update;

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        const string title = "Check for updates";
        UpdateButton.IsEnabled = false;
        try
        {
            if (_update == null)
            {
                UpdateText.Text = "Checking GitHub…";
                _update = await Updates.CheckAsync(App.Version);
                if (_update == null)
                {
                    UpdateText.Text = $"You have the newest version ({App.Version}). Checked {DateTime.Now:t}.";
                    return;
                }
            }
            var u = _update;
            UpdateText.Text = $"Voltage Server {u.Version} is available (you have {App.Version}).";
            UpdateButton.Content = $"Install {u.Version}…";
            var notes = string.IsNullOrWhiteSpace(u.Notes) ? "" : "\n\nWhat's new:\n" + Shorten(u.Notes, 700);
            var msg = $"Voltage Server {u.Version} is available. You have {App.Version}.{notes}\n\n" +
                      $"Download it ({u.Size / 1048576.0:0.#} MB) and install it now? Windows asks for admin permission. " +
                      "Setup stops the server for a moment and starts it again when it's done; phones can't connect in between. " +
                      "Your data and paired phones stay, and a backup is made first.";
            if (MessageBox.Show(this, msg, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
                return;

            UpdateProgress.Value = 0;
            UpdateProgress.Visibility = Visibility.Visible;
            var progress = new Progress<double>(p =>
            {
                UpdateProgress.Value = p;
                UpdateText.Text = $"Downloading {u.Version}… {p:P0}";
            });
            var folder = Path.Combine(Path.GetTempPath(), "Voltage Server update");
            var setup = await Updates.DownloadAsync(u, App.Version, folder, progress);
            UpdateText.Text = $"Installing {u.Version}… Voltage Server closes and starts again by itself.";
            // Silent Setup asks this server to quit (the quit event), installs, then starts it again.
            Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
        }
        catch (UpdateException ex)
        {
            UpdateText.Text = ex.Message;
            if (ex.PageUrl != null &&
                MessageBox.Show(this, ex.Message + "\n\nOpen the release page on GitHub?", title, MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(ex.PageUrl) { UseShellExecute = true });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // the admin permission prompt was declined
        {
            UpdateText.Text = "Not installed: Setup needs admin permission. Click Install again when you're ready.";
        }
        catch (Exception ex)
        {
            UpdateText.Text = "The update didn't work: " + ex.Message;
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
        }
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max].TrimEnd() + "…";

    private void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = DataBackup.Create(App.DataDir, App.Secure, $"data-{App.Version}-manual-{DateTime.Now:yyyyMMdd-HHmmss}");
            MessageBox.Show(this, $"Saved an encrypted backup:\n{path}", "Back up now");
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't make a backup.\n\n" + ex.Message, "Back up now"); }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a backup to restore",
            InitialDirectory = DataBackup.BackupDir,
            Filter = "Voltage Server backups (*.vltbak)|*.vltbak",
        };
        if (dlg.ShowDialog(this) != true) return;
        var msg = $"Restore “{Path.GetFileName(dlg.FileName)}”?\n\n" +
                  "Voltage Server restarts and replaces all current data (drinks, accounts, ratings, friends, paired phones) with the backup. " +
                  "The current data is saved as a new backup first, so this can be undone.";
        if (MessageBox.Show(this, msg, "Restore a backup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            // Check it opens (asks for its master password if it was made with a different one).
            if (DataBackup.Open(dlg.FileName, App.DataKey, prompt => PromptWindow.Ask(this, "Restore a backup", prompt)) == null) return;
            DataBackup.ScheduleRestore(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "That backup can't be opened.\n\n" + ex.Message, "Restore a backup");
            return;
        }
        ((App)Application.Current).Restart();
    }

    private void ChangeMasterPassword_Click(object sender, RoutedEventArgs e)
    {
        var current = PromptWindow.Ask(this, "Change master password", "Enter the current master password.");
        if (current == null) return;
        if (Vault.Unlock(App.DataDir, current) == null) { MessageBox.Show(this, "That isn't the current master password.", "Change master password"); return; }
        var next = PromptWindow.Ask(this, "Change master password", $"New master password (at least {Vault.MinPasswordLength} characters).");
        if (next == null) return;
        if (next.Length < Vault.MinPasswordLength) { MessageBox.Show(this, $"Use at least {Vault.MinPasswordLength} characters.", "Change master password"); return; }
        if (PromptWindow.Ask(this, "Change master password", "Type the new master password again.") != next)
        {
            MessageBox.Show(this, "The two passwords don't match. Nothing was changed.", "Change master password");
            return;
        }
        Vault.Create(App.DataDir, App.DataKey, next);
        MessageBox.Show(this, "Master password changed.\n\nBackups made before now still open with the old master password.", "Change master password");
    }

    private void RememberPc_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (RememberPcBox.IsChecked == true) Vault.Remember(App.DataKey); else Vault.Forget();
        UpdateStartingHint();
    }

    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        try { Autostart.Set(AutostartBox.IsChecked == true); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Couldn't change starting at sign-in:\n" + ex.Message, "Voltage Server", MessageBoxButton.OK, MessageBoxImage.Warning);
            AutostartBox.IsChecked = Autostart.IsEnabled;
        }
        UpdateStartingHint();
    }

    private void StartMinimized_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        App.Settings.StartMinimized = StartMinimizedBox.IsChecked == true;
        App.SaveSettings();
        UpdateStartingHint();
    }

    private void UpdateStartingHint()
    {
        var hints = new List<string>();
        if (StartMinimizedBox.IsChecked == true)
            hints.Add("Voltage Server starts with only the tray icon; click it to open the window. Phones can connect as usual.");
        if ((AutostartBox.IsChecked == true || StartMinimizedBox.IsChecked == true) && !Vault.IsRemembered)
            hints.Add("“Remember on this PC” is off, so the master password is still asked when it starts.");
        StartingHint.Text = string.Join(" ", hints);
        StartingHint.Visibility = hints.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenameUser_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedUser() is not { } user) return;
        var name = PromptWindow.AskText(this, "Rename user",
            $"New username for {user} (3–20 letters, numbers or _).\nTheir ratings and friends move with them. They stay signed in, but sign in with the new name from now on.",
            user);
        if (name == null || name.Trim() == user) return;
        try
        {
            var renamed = App.Store.RenameUser(user, name);
            MessageBox.Show(this, $"{user} is now {renamed}.", "Rename user");
        }
        catch (StoreException ex) { MessageBox.Show(this, ex.Message, "Rename user"); }
    }

    private void ClearQuestions_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedUser() is not { } user) return;
        if (MessageBox.Show(this, $"Clear {user}'s security questions?\n\nThey'll be asked to choose new ones at their next sign-in.",
                "Clear security questions", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            App.Store.ClearSecurityQuestions(user);
    }
}

/// <summary>One row in the drinks list.</summary>
public sealed class DrinkRow : INotifyPropertyChanged
{
    private Drink _d;
    private double _avg;
    private int _count;
    private BitmapImage? _thumb;
    private bool _thumbLoaded;

    public DrinkRow(Drink d, double avg, int count) { _d = d; _avg = avg; _count = count; _stamp = ImageStamp(d); }

    public string Id => _d.Id;
    public string Name => _d.Name;
    public string Subtitle => string.Join(" · ", new[] { _d.Brand, _d.Flavor, _d.SugarFree ? "Sugar free" : "", _d.CaffeineFree ? "Caffeine free" : "", _d.Id }
        .Where(s => s.Length > 0));
    public string RatingText => _count == 0 ? "No ratings" : $"★ {_avg.ToString("0.0", CultureInfo.InvariantCulture)}  ({_count})";
    public string SearchText => $"{_d.Name} {_d.Brand} {_d.Flavor} {_d.Id}";
    public Brush AccentBrush => new SolidColorBrush((Color)ColorConverter.ConvertFromString(_d.Color));
    public string Initials => string.Concat(_d.Brand.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));
    public Visibility NoImageVisibility => Thumb == null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Loaded lazily so only rows on screen read their file.</summary>
    public BitmapImage? Thumb
    {
        get
        {
            if (_thumbLoaded) return _thumb;
            _thumbLoaded = true;
            if (_d.Image == null) return null;
            var path = Path.Combine(App.DataDir, _d.Image.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return null;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.DecodePixelHeight = 128;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                _thumb = bmp;
            }
            catch { _thumb = null; }
            return _thumb;
        }
    }

    public void Update(Drink d, double avg, int count)
    {
        var stamp = ImageStamp(d);
        if (d.Image != _d.Image || stamp != _stamp) { _thumbLoaded = false; _thumb = null; }
        _d = d; _avg = avg; _count = count; _stamp = stamp;
        Raise(null);
    }

    private long _stamp;

    /// <summary>Last-write time of the photo, so a replaced photo is reloaded.</summary>
    private static long ImageStamp(Drink d)
    {
        if (d.Image == null) return 0;
        var path = Path.Combine(App.DataDir, d.Image.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
