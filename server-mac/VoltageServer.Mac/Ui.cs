using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltageServer.Mac;

/// <summary>Small helpers for building the windows in code, in the same style as the Windows server.</summary>
internal static class Ui
{
    public static readonly Color GoldColor = Color.Parse("#C9A227");
    public static readonly IBrush Gold = new SolidColorBrush(GoldColor);
    public static readonly FontFamily Mono = new("Menlo, Consolas, DejaVu Sans Mono, Liberation Mono, Noto Sans Mono, monospace");

    public static TextBlock Overline(string text, double top = 0) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        Foreground = Gold,
        LetterSpacing = 1,
        Margin = new Thickness(0, top, 0, 4),
    };

    public static TextBlock Muted(string text = "", double size = 13) => new()
    {
        Text = text,
        Opacity = 0.7,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Text(string text = "", double size = 14, FontWeight? weight = null) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight ?? FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap,
    };

    public static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 4) };

    public static Button Button(string text, Action onClick, bool accent = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 6) };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Button Button(string text, Func<Task> onClick, bool accent = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 6) };
        if (accent) b.Classes.Add("accent");
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await onClick(); }
            catch (Exception ex) { await Dialogs.Message(TopLevel.GetTopLevel(b) as Window, "Voltage Server", ex.Message); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    public static StackPanel Row(params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        p.Children.AddRange(children);
        return p;
    }

    public static StackPanel Column(double spacing, params Control[] children)
    {
        var p = new StackPanel { Spacing = spacing };
        p.Children.AddRange(children);
        return p;
    }

    public static T With<T>(this T c, Action<T> setup) where T : Control { setup(c); return c; }

    public static T Margin<T>(this T c, double l, double t, double r, double b) where T : Control
    {
        c.Margin = new Thickness(l, t, r, b);
        return c;
    }

    /// <summary>Runs <paramref name="onEnter"/> when Return is pressed in the box.</summary>
    public static T OnEnter<T>(this T c, Action onEnter) where T : Control
    {
        c.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; onEnter(); } };
        return c;
    }

    public static IBrush BrushOf(string hex)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return Brushes.Gray; }
    }

    /// <summary>
    /// For the core's synchronous "ask for a password" callbacks: called on a background thread, shows the
    /// prompt on the UI thread and waits for the answer.
    /// </summary>
    public static Func<string, string?> AskFromBackground(Func<Window?> owner, string title) =>
        prompt => Dispatcher.UIThread.InvokeAsync(() => Dialogs.AskPassword(owner(), title, prompt)).GetAwaiter().GetResult();
}

/// <summary>A window that returns a value when it closes, shown modally if it has a visible owner.</summary>
internal class Dialog<T> : Window
{
    public T? Result { get; private set; }

    public Dialog()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = App.WindowIcon;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public void Finish(T? result)
    {
        Result = result;
        Close();
    }

    public Task<T?> Run(Window? owner)
    {
        var tcs = new TaskCompletionSource<T?>();
        Closed += (_, _) => tcs.TrySetResult(Result);
        if (owner is { IsVisible: true }) ShowDialog(owner);
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Show();
            Activate();
        }
        return tcs.Task;
    }
}

/// <summary>Message boxes and simple prompts (Avalonia has none built in).</summary>
internal static class Dialogs
{
    private static Dialog<T> Make<T>(string title, Control body, params Control[] buttons)
    {
        var d = new Dialog<T> { Title = title, MinWidth = 380, MaxWidth = 560 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        row.Children.AddRange(buttons);
        d.Content = new StackPanel { Margin = new Thickness(24, 20), Children = { body, row } };
        return d;
    }

    public static Task Message(Window? owner, string title, string text)
    {
        Dialog<bool>? d = null;
        var ok = Ui.Button("OK", () => d!.Finish(true), accent: true);
        ok.IsDefault = true;
        d = Make<bool>(title, Ui.Text(text), ok);
        return d.Run(owner);
    }

    public static async Task<bool> Confirm(Window? owner, string title, string text, string yes = "Yes", string no = "No")
    {
        Dialog<bool>? d = null;
        var noButton = Ui.Button(no, () => d!.Finish(false));
        noButton.IsDefault = true;
        d = Make<bool>(title, Ui.Text(text), noButton, Ui.Button(yes, () => d!.Finish(true), accent: true));
        return await d.Run(owner);
    }

    public static Task<string?> AskPassword(Window? owner, string title, string prompt) => Ask(owner, title, prompt, "", password: true);

    public static Task<string?> AskText(Window? owner, string title, string prompt, string initial = "") => Ask(owner, title, prompt, initial, password: false);

    private static Task<string?> Ask(Window? owner, string title, string prompt, string initial, bool password)
    {
        Dialog<string>? d = null;
        var box = new TextBox { Text = initial, Width = 360, Margin = new Thickness(0, 12, 0, 0) };
        if (password) box.PasswordChar = '•';
        void Ok() { if (!string.IsNullOrEmpty(box.Text)) d!.Finish(box.Text); }
        box.OnEnter(Ok);
        d = Make<string>(title, Ui.Column(0, Ui.Text(prompt), box), Ui.Button("Cancel", () => d!.Finish(null)), Ui.Button("OK", Ok, accent: true));
        d.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        return d.Run(owner);
    }

    public static Task<(string Username, string Password)?> AskNewUser(Window? owner)
    {
        Dialog<(string, string)?>? d = null;
        var name = new TextBox { Width = 360 };
        var pw = new TextBox { Width = 360 };
        var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        void Ok()
        {
            if (string.IsNullOrWhiteSpace(name.Text)) { error.Text = "Enter a username."; return; }
            if ((pw.Text ?? "").Length < 4) { error.Text = "The temporary password needs at least 4 characters."; return; }
            d!.Finish((name.Text.Trim(), pw.Text!));
        }
        pw.OnEnter(Ok);
        d = Make<(string, string)?>("Add user", Ui.Column(0,
                Ui.Text("A new account with a temporary password. At the first sign-in they choose their own password and four security questions."),
                Ui.Label("Username (3–20 letters, numbers or _)"), name,
                Ui.Label("Temporary password (tell them this)"), pw, error),
            Ui.Button("Cancel", () => d!.Finish(null)), Ui.Button("Add user", Ok, accent: true));
        d.Opened += (_, _) => name.Focus();
        return d.Run(owner);
    }
}
