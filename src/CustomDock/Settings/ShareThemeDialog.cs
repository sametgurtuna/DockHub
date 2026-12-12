using System.Windows;
using System.Windows.Controls;
using CustomDock.Controls;
using CustomDock.Core;

namespace CustomDock.Settings;

/// <summary>Asks for the name, author and a short description of a theme before it is saved to share.</summary>
public sealed class ShareThemeDialog : GlassWindow
{
    private readonly TextBox _name = Field();
    private readonly TextBox _author = Field();
    private readonly TextBox _description = Field();

    public ShareThemeDialog(Window? owner, string suggestedName)
    {
        Title = L.T("Share my theme");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        if (owner is { IsVisible: true }) Owner = owner;

        _name.Text = suggestedName;
        _name.MaxLength = 40;
        _author.MaxLength = 40;
        _description.MaxLength = 200;
        _author.Text = Environment.UserName;

        var title = new TextBlock { Text = L.T("Share my theme"), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var subtitle = new TextBlock
        {
            Text = L.T("Your colors, glass and layout are saved. Apps, widgets and your other settings are not."),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 14),
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var save = new Button { Content = L.T("Save"), MinWidth = 90, IsDefault = true };
        save.SetResourceReference(StyleProperty, "AccentButton");
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_name.Text)) { _name.Focus(); return; }
            DialogResult = true;
        };
        var cancel = new Button { Content = L.T("Cancel"), MinWidth = 90, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };

        Content = new StackPanel
        {
            Margin = new Thickness(22, 14, 22, 20),
            Children =
            {
                title, subtitle,
                Label(L.T("Name")), _name,
                Label(L.T("Author")), _author,
                Label(L.T("Description")), _description,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), Children = { cancel, save } },
            },
        };
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private static TextBox Field() => new() { MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };

    private static TextBlock Label(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return label;
    }

    /// <summary>The name, author and description, or null when cancelled.</summary>
    public static (string Name, string Author, string Description)? Ask(Window? owner, string suggestedName)
    {
        var dialog = new ShareThemeDialog(owner, suggestedName);
        return dialog.ShowDialog() == true ? (dialog._name.Text.Trim(), dialog._author.Text.Trim(), dialog._description.Text.Trim()) : null;
    }
}
