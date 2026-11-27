using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SearchWin.Design;

namespace SearchWin.Shell;

/// <summary>
/// Small asks the organizing features share: a name to type, or a yes before something is removed.
/// </summary>
public sealed partial class MainWindow
{
    private async Task<string?> PromptAsync(string title, string initial, string primary = "Save")
    {
        var box = new TextBox { Text = initial, MinWidth = 280 };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = box,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = Palette.ResolveElementTheme(_browser.Appearance)
        };
        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? box.Text : null;
    }

    private async Task<bool> ConfirmAsync(string title, string body, string confirm)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirm,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = Palette.ResolveElementTheme(_browser.Appearance)
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
