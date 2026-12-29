using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VoltageServer.Data;

namespace VoltageServer.Mac;

/// <summary>
/// Shown at start when the data key isn't remembered on this Mac: unlock with the master password, set one
/// up for a new server, or restore a backup made on another computer (Windows, Mac or Linux).
/// </summary>
internal sealed class UnlockWindow : Dialog<bool>
{
    private readonly string _dataDir;
    private readonly bool _unlock;
    private readonly byte[]? _legacyKey;
    private readonly TextBox _password = new() { PasswordChar = '•', Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _confirm = new() { PasswordChar = '•', Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _remember = new() { Content = $"Remember on this {App.Machine} (start without asking)", IsChecked = Vault.CanRemember, IsEnabled = Vault.CanRemember };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    public byte[]? Key { get; private set; }
    public bool Remember => _remember.IsChecked == true;
    public string? RestoredFrom { get; private set; }

    public UnlockWindow(string dataDir)
    {
        _dataDir = dataDir;
        _unlock = Vault.Exists(dataDir);
        _legacyKey = _unlock ? null : Vault.LegacyKey();
        var hasData = File.Exists(Path.Combine(dataDir, "drinks.csv"));
        Title = "Voltage Server";
        ShowInTaskbar = true;
        Width = OperatingSystem.IsLinux() ? 560 : 480; // its fonts are wider
        SizeToContent = SizeToContent.Height;

        string heading, intro, ok;
        var setup = !_unlock;
        var canRestore = false;
        if (_unlock)
        {
            heading = "Unlock Voltage Server";
            intro = "Enter the master password to open the server's data.";
            ok = "Unlock";
        }
        else if (_legacyKey != null || hasData)
        {
            heading = "Set a master password";
            intro = "Voltage Server protects its data with a master password. With it, you can move the server to another computer, " +
                    "or restore a backup there, and paired phones keep working.";
            ok = "Set password";
        }
        else
        {
            heading = "Welcome to Voltage Server";
            intro = "Choose a master password. It protects the accounts, ratings and paired phones, and lets you move the server " +
                    "to another computer later. Moving from another computer? Restore its backup instead.";
            ok = "Create server";
            canRestore = true;
        }

        var okButton = Ui.Button(ok, Ok, accent: true);
        okButton.IsDefault = true;
        var buttons = new DockPanel { Margin = new Thickness(0, 20, 0, 0), LastChildFill = false };
        if (canRestore)
        {
            var restore = Ui.Button("Restore a backup from another computer…", RestoreAsync);
            DockPanel.SetDock(restore, Dock.Left);
            buttons.Children.Add(restore);
        }
        DockPanel.SetDock(okButton, Dock.Right);
        buttons.Children.Add(okButton);

        var body = Ui.Column(0,
            Ui.Overline("The energy drink index"),
            Ui.Text(heading, 24, FontWeight.SemiBold),
            Ui.Muted(intro).Margin(0, 6, 0, 0),
            Ui.Label(setup ? "Master password (at least " + Vault.MinPasswordLength + " characters)" : "Master password"),
            _password.OnEnter(Ok));
        if (setup)
        {
            body.Children.Add(Ui.Label("Type it again"));
            body.Children.Add(_confirm.OnEnter(Ok));
            body.Children.Add(new Border
            {
                Margin = new Thickness(0, 14, 0, 0),
                Padding = new Thickness(12, 8),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = Ui.Gold,
                Child = Ui.Muted("Write it down and keep it safe. Without the master password the data and its backups can't be opened, by anyone."),
            });
        }
        body.Children.Add(_remember.Margin(0, 12, 0, 0));
        if (!Vault.CanRemember) body.Children.Add(Ui.Muted(App.NoKeyringHint, 12).Margin(28, 2, 0, 0));
        body.Children.Add(_error);
        body.Children.Add(buttons);
        Content = new Border { Padding = new Thickness(28, 22), Child = body };
        Opened += (_, _) => _password.Focus();
        _password.TextChanged += (_, _) => _error.Text = "";
    }

    private async void Ok()
    {
        var pw = _password.Text ?? "";
        if (_unlock)
        {
            IsEnabled = false;
            var key = await Task.Run(() => Vault.Unlock(_dataDir, pw));
            IsEnabled = true;
            if (key == null) { _error.Text = "That isn't the master password."; _password.SelectAll(); _password.Focus(); return; }
            Key = key;
            Finish(true);
            return;
        }
        if (pw.Length < Vault.MinPasswordLength) { _error.Text = $"Use at least {Vault.MinPasswordLength} characters."; return; }
        if (pw != _confirm.Text) { _error.Text = "The two passwords don't match."; return; }
        var dataKey = _legacyKey ?? Vault.NewKey();
        IsEnabled = false;
        await Task.Run(() => Vault.Create(_dataDir, dataKey, pw));
        IsEnabled = true;
        Key = dataKey;
        Finish(true);
    }

    private async Task RestoreAsync()
    {
        _error.Text = "";
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Voltage Server backup (.vltbak)",
            FileTypeFilter = [new FilePickerFileType("Voltage Server backups") { Patterns = ["*.vltbak"] }],
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        try
        {
            var typed = _password.Text ?? "";
            var ask = Ui.AskFromBackground(() => this, "Restore a backup");
            IsEnabled = false;
            var opened = await Task.Run(() => DataBackup.Open(path, null, prompt =>
            {
                // Try the password already typed in this window first.
                if (typed.Length > 0) { var t = typed; typed = ""; return t; }
                return ask(prompt);
            }));
            IsEnabled = true;
            if (opened == null) return;
            DataBackup.Extract(_dataDir, opened.Value.Zip, opened.Value.Vault);
            Key = opened.Value.Key;
            RestoredFrom = Path.GetFileName(path);
            Finish(true);
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            _error.Text = "That backup can't be restored: " + ex.Message;
        }
    }
}
