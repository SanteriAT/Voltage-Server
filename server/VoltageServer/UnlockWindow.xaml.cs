using System.Windows;
using System.Windows.Input;
using VoltageServer.Data;

namespace VoltageServer;

/// <summary>
/// Shown at start when the data key isn't remembered on this PC:
/// <list type="bullet">
/// <item><b>Unlock</b>: the data folder has a vault; enter the master password.</item>
/// <item><b>Set up</b>: no vault yet. Either the data is from 1.8.0 (key only under Windows) or this is
/// a new server; choose a master password. A new server can instead restore a backup from another PC.</item>
/// </list>
/// On success <see cref="Key"/> holds the data key.
/// </summary>
public partial class UnlockWindow : Window
{
    private readonly string _dataDir;
    private readonly byte[]? _legacyKey;
    private readonly bool _unlock;

    public byte[]? Key { get; private set; }
    public bool Remember => RememberBox.IsChecked == true;
    /// <summary>Set when a backup from another PC was restored into the data folder.</summary>
    public string? RestoredFrom { get; private set; }

    public UnlockWindow(string dataDir)
    {
        InitializeComponent();
        _dataDir = dataDir;
        _unlock = Vault.Exists(dataDir);
        _legacyKey = _unlock ? null : Vault.LegacyKey();
        var hasData = File.Exists(Path.Combine(dataDir, "drinks.csv"));

        if (_unlock)
        {
            Heading.Text = "Unlock Voltage Server";
            Intro.Text = "Enter the master password to open the server's data.";
            ConfirmPanel.Visibility = Visibility.Collapsed;
            WarningBox.Visibility = Visibility.Collapsed;
            RestoreButton.Visibility = Visibility.Collapsed;
            OkButton.Content = "Unlock";
        }
        else if (_legacyKey != null || hasData)
        {
            Heading.Text = "Set a master password";
            Intro.Text = "Voltage Server now protects its data with a master password instead of only this Windows account. " +
                         "With it, you can move the server to another PC, or restore a backup there, and paired phones keep working.";
            RestoreButton.Visibility = Visibility.Collapsed;
            OkButton.Content = "Set password";
        }
        else
        {
            Heading.Text = "Welcome to Voltage Server";
            Intro.Text = "Choose a master password. It protects the accounts, ratings and paired phones, and lets you move the server " +
                         "to another PC later. Moving from another PC? Restore its backup instead.";
            OkButton.Content = "Create server";
        }
        Loaded += (_, _) => PasswordBox.Focus();
    }

    private void Password_KeyDown(object sender, KeyEventArgs e)
    {
        ErrorText.Text = "";
        if (e.Key == System.Windows.Input.Key.Enter) { Ok_Click(sender, e); e.Handled = true; }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var pw = PasswordBox.Password;
        if (_unlock)
        {
            Cursor = Cursors.Wait;
            var key = Vault.Unlock(_dataDir, pw);
            Cursor = null;
            if (key == null) { ErrorText.Text = "That isn't the master password."; PasswordBox.SelectAll(); return; }
            Key = key;
            DialogResult = true;
            return;
        }
        if (pw.Length < Vault.MinPasswordLength) { ErrorText.Text = $"Use at least {Vault.MinPasswordLength} characters."; return; }
        if (pw != ConfirmBox.Password) { ErrorText.Text = "The two passwords don't match."; return; }
        var dataKey = _legacyKey ?? Vault.NewKey();
        Cursor = Cursors.Wait;
        Vault.Create(_dataDir, dataKey, pw);
        Cursor = null;
        Key = dataKey;
        DialogResult = true;
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a Voltage Server backup (.vltbak) from the other PC",
            Filter = "Voltage Server backups (*.vltbak)|*.vltbak",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var typed = PasswordBox.Password;
            var opened = DataBackup.Open(dlg.FileName, null, prompt =>
            {
                if (typed.Length > 0) { var t = typed; typed = ""; return t; }
                return PromptWindow.Ask(this, "Restore a backup", prompt);
            });
            if (opened == null) return;
            DataBackup.Extract(_dataDir, opened.Value.Zip, opened.Value.Vault);
            Key = opened.Value.Key;
            RestoredFrom = Path.GetFileName(dlg.FileName);
            DialogResult = true;
        }
        catch (Exception ex) { ErrorText.Text = "That backup can't be restored: " + ex.Message; }
    }
}
