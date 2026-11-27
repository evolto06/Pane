using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SearchWin.Store;

namespace SearchWin.Shell;

/// <summary>
/// The optional bookmarks bar and the small confirmation Ctrl+Shift+B shows, where the folder can be
/// picked or the bookmark removed. Both draw only while Bookmarks is on.
/// </summary>
public sealed partial class MainWindow
{
    private bool _syncingFolderBox;

    // ---- the bar ----

    private void RefreshBookmarksBar()
    {
        var show = _browser.BookmarksBarShown;
        BookmarksBarHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        BookmarksBarPanel.Children.Clear();
        if (!show) return;

        foreach (var mark in _browser.Bookmarks.Roots)
            BookmarksBarPanel.Children.Add(BuildBarItem(mark));
    }

    private FrameworkElement BuildBarItem(Bookmark mark)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (mark.IsFolder)
            label.Children.Add(new FontIcon { Glyph = "", FontSize = 11, Foreground = Res("PaletteMutedBrush") });
        // A bookmark whose name was emptied is its icon alone, as in other browsers.
        if (mark.IsFolder || !string.IsNullOrWhiteSpace(mark.Title))
            label.Children.Add(new TextBlock { Text = mark.Label, FontSize = 12, Foreground = Res("PaletteInkBrush"), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
        else
            label.Children.Add(new FontIcon { Glyph = "", FontSize = 11, Foreground = Res("PaletteMutedBrush") });

        var button = new Button
        {
            Content = label,
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(7),
            Background = Res("PaletteTransparentBrush"),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(button, mark.IsFolder ? mark.Title : mark.Url);

        if (mark.IsFolder)
        {
            var flyout = new MenuFlyout();
            FillFolderMenu(flyout.Items, mark);
            button.Flyout = flyout;
        }
        else
        {
            button.Click += (_, _) => OpenBookmark(mark, newTab: false);
            button.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed)
                {
                    OpenBookmark(mark, newTab: true);
                    e.Handled = true;
                }
            };
        }
        return button;
    }

    private void FillFolderMenu(IList<MenuFlyoutItemBase> items, Bookmark folder)
    {
        foreach (var child in folder.Children ?? [])
        {
            if (child.IsFolder)
            {
                var sub = new MenuFlyoutSubItem { Text = child.Title };
                FillFolderMenu(sub.Items, child);
                items.Add(sub);
            }
            else
            {
                var item = new MenuFlyoutItem { Text = child.Label };
                var mark = child;
                item.Click += (_, _) => OpenBookmark(mark, newTab: false);
                items.Add(item);
            }
        }
        if (items.Count == 0)
            items.Add(new MenuFlyoutItem { Text = "Empty folder", IsEnabled = false });
    }

    private void OpenBookmark(Bookmark mark, bool newTab)
    {
        if (!Uri.TryCreate(mark.Url, UriKind.Absolute, out var url)) return;
        if (newTab) _browser.NewTab(url);
        else _browser.NavigateActive(url);
    }

    /// <summary>"Bookmark This Page" in a tab's context menu (only while Bookmarks is on).</summary>
    private void AddBookmarkItem(MenuFlyout menu, SearchWin.Tabs.Tab tab)
    {
        if (!_browser.BookmarksEnabled || tab.IsPrivate) return;
        var url = tab.Url ?? tab.PendingUrl;
        if (url is null || url.Scheme is not ("http" or "https")) return;
        var item = new MenuFlyoutItem { Text = "Bookmark This Page" };
        item.Click += (_, _) => _browser.BookmarkTab(tab);
        menu.Items.Add(item);
    }

    // ---- the confirmation ----

    private void RefreshBookmarkToast()
    {
        var mark = _browser.BookmarkConfirmation;
        if (mark is null || !_browser.BookmarksEnabled)
        {
            BookmarkToast.Visibility = Visibility.Collapsed;
            return;
        }

        BookmarkToastTitle.Text = mark.Label;
        _syncingFolderBox = true;
        try
        {
            BookmarkFolderBox.Items.Clear();
            BookmarkFolderBox.Items.Add(new ComboBoxItem { Content = "Bookmarks", Tag = Guid.Empty });
            var parent = _browser.Bookmarks.ParentOf(mark.Id);
            var selected = 0;
            foreach (var folder in _browser.Bookmarks.Folders())
            {
                BookmarkFolderBox.Items.Add(new ComboBoxItem { Content = folder.Title, Tag = folder.Id });
                if (folder.Id == parent) selected = BookmarkFolderBox.Items.Count - 1;
            }
            BookmarkFolderBox.SelectedIndex = selected;
        }
        finally
        {
            _syncingFolderBox = false;
        }
        BookmarkToast.Visibility = Visibility.Visible;
    }

    private void OnBookmarkFolderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFolderBox || _browser.BookmarkConfirmation is not { } mark) return;
        if (BookmarkFolderBox.SelectedItem is ComboBoxItem { Tag: Guid id })
            _browser.MoveBookmark(mark, id == Guid.Empty ? null : id);
    }

    private void OnBookmarkDoneClick(object sender, RoutedEventArgs e) => _browser.DismissBookmarkConfirmation();

    private void OnBookmarkRemoveClick(object sender, RoutedEventArgs e)
    {
        if (_browser.BookmarkConfirmation is { } mark) _browser.RemoveBookmark(mark);
    }
}
