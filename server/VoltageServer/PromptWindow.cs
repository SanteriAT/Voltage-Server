using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VoltageServer;

/// <summary>Small "enter a value" dialogs.</summary>
public static class PromptWindow
{
    /// <summary>Asks for a password (hidden input).</summary>
    public static string? Ask(Window? owner, string title, string message)
    {
        var box = new PasswordBox { Margin = new Thickness(0, 12, 0, 0), MinWidth = 320 };
        return Show(owner, title, message, box, () => box.Password);
    }

    /// <summary>Asks for text, starting with <paramref name="initial"/> selected.</summary>
    public static string? AskText(Window owner, string title, string message, string initial = "")
    {
        var box = new TextBox { Margin = new Thickness(0, 12, 0, 0), MinWidth = 320, Text = initial };
        box.Loaded += (_, _) => box.SelectAll();
        return Show(owner, title, message, box, () => box.Text);
    }

    /// <summary>Asks for a new username and a temporary password; returns null if cancelled.</summary>
    public static (string Username, string Password)? AskNewUser(Window owner)
    {
        var name = new TextBox { Margin = new Thickness(0, 4, 0, 0), MinWidth = 320 };
        var pw = new PasswordBox { Margin = new Thickness(0, 4, 0, 0), MinWidth = 320 };
        var form = new StackPanel();
        form.Children.Add(new TextBlock { Text = "Username (3–20 letters, numbers or _)", Margin = new Thickness(0, 12, 0, 0), FontWeight = FontWeights.SemiBold });
        form.Children.Add(name);
        form.Children.Add(new TextBlock { Text = "Temporary password (at least 4 characters)", Margin = new Thickness(0, 12, 0, 0), FontWeight = FontWeights.SemiBold });
        form.Children.Add(pw);
        var result = Show(owner, "Add user",
            "Give the person their username and this temporary password. At their first sign-in they choose their own password and four security questions.",
            form, () => name.Text, focus: name);
        return result == null ? null : (result.Trim(), pw.Password);
    }

    private static string? Show(Window? owner, string title, string message, FrameworkElement input, Func<string> value, IInputElement? focus = null)
    {
        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(18, 6, 18, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(20), MaxWidth = 460 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title, Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => (focus ?? input).Focus();
        return w.ShowDialog() == true ? value() : null;
    }
}
