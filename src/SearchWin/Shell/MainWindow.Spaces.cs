using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SearchWin.Design;
using SearchWin.Store;

namespace SearchWin.Shell;

/// <summary>
/// The spaces row at the bottom of the column, the faint wash a space lays over the chrome, and the
/// two-finger swipe. Nothing here shows while Spaces is off.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly string[] SpaceColourNames = ["None", "Blue", "Green", "Orange", "Red", "Violet"];
    private double _swipe;
    private DateTimeOffset _lastSwipe = DateTimeOffset.MinValue;

    private void RefreshSpaces()
    {
        var on = _browser.SpacesEnabled;
        SpacesRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SpacesRow.Children.Clear();
        if (on)
        {
            for (var i = 0; i < _browser.Spaces.Count; i++)
                SpacesRow.Children.Add(BuildSpaceButton(_browser.Spaces[i], i + 1));

            var add = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 11, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PaletteMutedBrush"] },
                Padding = new Thickness(8, 6, 8, 6),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PaletteTransparentBrush"],
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(add, "New space");
            add.Click += async (_, _) => await AddSpaceAsync();
            SpacesRow.Children.Add(add);
        }
        RefreshSpaceWash();
    }

    /// <summary>A space's color washes the column and the frame faintly, and never the page.</summary>
    private void RefreshSpaceWash()
    {
        var colour = _browser.SpacesEnabled ? _browser.CurrentSpace.Colour : 0;
        Palette.ApplySpace(Application.Current.Resources, colour, _browser.Appearance);
    }

    private FrameworkElement BuildSpaceButton(Space space, int number)
    {
        var current = space.Id == _browser.CurrentSpaceId;
        var button = new Button
        {
            Padding = new Thickness(7),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[current ? "PaletteWashBrush" : "PaletteTransparentBrush"],
            Content = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = Palette.SpaceBrush(space.Colour, _browser.Appearance)
            }
        };
        ToolTipService.SetToolTip(button, number <= 9 ? $"{space.Name} (Ctrl+Alt+{number})" : space.Name);
        button.Click += (_, _) => _browser.SwitchSpace(space.Id);
        button.ContextFlyout = BuildSpaceMenu(space);
        return button;
    }

    private MenuFlyout BuildSpaceMenu(Space space)
    {
        var menu = new MenuFlyout();

        var rename = new MenuFlyoutItem { Text = "Rename…" };
        rename.Click += async (_, _) =>
        {
            var name = await PromptAsync("Rename space", space.Name);
            if (name is not null) _browser.RenameSpace(space.Id, name);
        };
        menu.Items.Add(rename);

        var colours = new MenuFlyoutSubItem { Text = "Color" };
        for (var c = 0; c < SpaceColourNames.Length; c++)
        {
            var index = c;
            var item = new MenuFlyoutItem { Text = SpaceColourNames[c] };
            item.Click += (_, _) => _browser.SetSpaceColour(space.Id, index);
            colours.Items.Add(item);
        }
        menu.Items.Add(colours);

        if (!space.IsFirst)
        {
            var delete = new MenuFlyoutItem { Text = "Delete space…" };
            delete.Click += async (_, _) => await DeleteSpaceAsync(space);
            menu.Items.Add(delete);
        }
        return menu;
    }

    private async Task AddSpaceAsync()
    {
        var name = new TextBox { Header = "Name", Text = "Space " + (_browser.Spaces.Count + 1) };
        var colour = new ComboBox { Header = "Color", ItemsSource = SpaceColourNames, SelectedIndex = 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var shares = new CheckBox { Content = "Share sign-ins with Personal", IsChecked = true };
        var note = new TextBlock
        {
            Text = "Leave this off and the space gets its own cookies, so you can be signed in to the same site twice.",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PaletteMutedBrush"]
        };
        var panel = new StackPanel { Spacing = 12, MinWidth = 300 };
        panel.Children.Add(name);
        panel.Children.Add(colour);
        panel.Children.Add(shares);
        panel.Children.Add(note);

        var dialog = new ContentDialog
        {
            Title = "New space",
            Content = panel,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = Palette.ResolveElementTheme(_browser.Appearance)
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var space = _browser.AddSpace(name.Text, Math.Max(0, colour.SelectedIndex), shares.IsChecked == true);
        _browser.SwitchSpace(space.Id);
    }

    /// <summary>Deleting a space asks first; its tabs close and its files go.</summary>
    private async Task DeleteSpaceAsync(Space space)
    {
        var ok = await ConfirmAsync(
            $"Delete “{space.Name}”?",
            "Its tabs close and its pins, and any sign-ins it kept to itself, are removed. This cannot be undone.",
            "Delete");
        if (ok) _browser.DeleteSpace(space.Id);
    }

    /// <summary>
    /// A two-finger horizontal swipe on a precision touchpad arrives as a horizontal wheel; enough of it
    /// moves one space, stopping at the ends.
    /// </summary>
    private void OnRootPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!_browser.SpacesEnabled) return;
        var props = e.GetCurrentPoint(RootGrid).Properties;
        if (!props.IsHorizontalMouseWheel) return;

        var now = DateTimeOffset.UtcNow;
        if (now - _lastSwipe < TimeSpan.FromMilliseconds(350)) { e.Handled = true; return; }

        _swipe += props.MouseWheelDelta;
        if (Math.Abs(_swipe) < 120) return;

        // Scrolling right goes to the next space, left to the one before.
        _browser.StepSpace(_swipe > 0 ? 1 : -1);
        _swipe = 0;
        _lastSwipe = now;
        e.Handled = true;
    }
}
