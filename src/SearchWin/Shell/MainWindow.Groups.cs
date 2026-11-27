using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SearchWin.Design;
using SearchWin.Store;
using SearchWin.Tabs;
using Windows.ApplicationModel.DataTransfer;

namespace SearchWin.Shell;

/// <summary>
/// Tab groups in the column and folders among the pinned rows. Both draw only while their setting is on;
/// with it off the tabs and pins are the flat rows of Phase 2.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Tabs picked with Ctrl+click, to be made into a group together.</summary>
    private readonly HashSet<Guid> _picked = [];

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // ---- groups ----

    private FrameworkElement BuildGroupHeader(TabGroup group)
    {
        var count = _browser.TabsIn(group).Count;
        var grid = new Grid { Padding = new Thickness(6, 5, 6, 5), CornerRadius = new CornerRadius(8), Background = Res("PaletteTransparentBrush"), Tag = group };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chevron = new FontIcon
        {
            Glyph = group.Collapsed ? "" : "",
            FontSize = 10,
            Foreground = Res("PaletteMutedBrush"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chevron, 0);
        grid.Children.Add(chevron);

        var dot = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = group.Colour is { } c ? Palette.SpaceBrush(c, _browser.Appearance) : Res("PaletteFaintBrush")
        };
        Grid.SetColumn(dot, 1);
        grid.Children.Add(dot);

        var name = new TextBlock
        {
            Text = group.Name,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Res("PaletteMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);

        var total = new TextBlock { Text = count.ToString(), FontSize = 11, Foreground = Res("PaletteFaintBrush"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(total, 3);
        grid.Children.Add(total);

        grid.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed)
            {
                _browser.ToggleGroupCollapsed(group);
                e.Handled = true;
            }
        };
        grid.ContextFlyout = BuildGroupMenu(group);
        return grid;
    }

    private MenuFlyout BuildGroupMenu(TabGroup group)
    {
        var menu = new MenuFlyout();

        var rename = new MenuFlyoutItem { Text = "Rename group…" };
        rename.Click += async (_, _) =>
        {
            var name = await PromptAsync("Rename group", group.Name);
            if (name is not null) _browser.RenameGroup(group, name);
        };
        menu.Items.Add(rename);

        var colours = new MenuFlyoutSubItem { Text = "Color" };
        for (var c = 0; c < SpaceColourNames.Length; c++)
        {
            var index = c;
            var item = new MenuFlyoutItem { Text = SpaceColourNames[c] };
            item.Click += (_, _) => _browser.SetGroupColour(group, index);
            colours.Items.Add(item);
        }
        menu.Items.Add(colours);

        var collapse = new MenuFlyoutItem { Text = group.Collapsed ? "Expand" : "Collapse" };
        collapse.Click += (_, _) => _browser.ToggleGroupCollapsed(group);
        menu.Items.Add(collapse);

        var ungroup = new MenuFlyoutItem { Text = "Ungroup" };
        ungroup.Click += (_, _) => _browser.Ungroup(group);
        menu.Items.Add(ungroup);
        return menu;
    }

    /// <summary>The group entries of a tab's context menu (only while groups are on).</summary>
    private void AddGroupItems(MenuFlyout menu, Tab tab)
    {
        if (!_browser.GroupsEnabled || tab.IsPinned || tab.IsPrivate) return;

        menu.Items.Add(new MenuFlyoutSeparator());
        var picked = _picked.Count > 0 ? _picked.Count : 1;
        var create = new MenuFlyoutItem { Text = picked > 1 ? $"New group from {picked} selected tabs" : "New group with this tab" };
        create.Click += async (_, _) =>
        {
            var name = await PromptAsync("New group", "Group", "Create");
            if (name is null) return;
            var members = _picked.Count > 0
                ? _browser.Tabs.Where(t => _picked.Contains(t.Id) || t == tab).ToList()
                : new List<Tab> { tab };
            _picked.Clear();
            _browser.CreateGroup(members, name);
        };
        menu.Items.Add(create);

        if (_browser.Groups.Count > 0)
        {
            var addTo = new MenuFlyoutSubItem { Text = "Add to group" };
            foreach (var g in _browser.Groups)
            {
                var group = g;
                var item = new MenuFlyoutItem { Text = group.Name };
                item.Click += (_, _) => _browser.AddToGroup(tab, group);
                addTo.Items.Add(item);
            }
            menu.Items.Add(addTo);
        }

        if (tab.GroupId is not null)
        {
            var remove = new MenuFlyoutItem { Text = "Remove from group" };
            remove.Click += (_, _) => _browser.RemoveFromGroup(tab);
            menu.Items.Add(remove);
        }
    }

    // ---- pin folders ----

    private void RefreshPinFolders(List<Tab> pinned)
    {
        PinFoldersPanel.Children.Clear();
        if (!_browser.PinFoldersEnabled) return;

        foreach (var folder in _browser.PinFolders.Where(f => f.Parent is null))
        {
            var pins = pinned.Where(p => p.PinFolderId == folder.Id).ToList();
            PinFoldersPanel.Children.Add(BuildPinFolderHeader(folder, pins.Count));
            if (folder.Collapsed) continue;

            // A live folder also lists what its feed brought.
            if (_browser.LiveFor(folder) is { } live)
            {
                foreach (var item in live.Items)
                {
                    var link = item;
                    var row = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(10, 0, 0, 0),
                        Padding = new Thickness(6, 4, 6, 4),
                        Background = Res("PaletteTransparentBrush"),
                        BorderThickness = new Thickness(0),
                        Content = new TextBlock { Text = link.Title, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Res("PaletteMutedBrush") }
                    };
                    ToolTipService.SetToolTip(row, link.Title);
                    row.Click += (_, _) => _browser.OpenFeedItem(link);
                    PinFoldersPanel.Children.Add(row);
                }
                if (live.Problem is { } problem)
                    PinFoldersPanel.Children.Add(new TextBlock { Text = problem, FontSize = 11, Margin = new Thickness(14, 0, 0, 4), Foreground = Res("PaletteUnsafeBrush") });
            }

            var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 5, Margin = new Thickness(10, 0, 0, 0) };
            foreach (var pin in pins)
                wrap.Children.Add(BuildPinSquare(pin));
            PinFoldersPanel.Children.Add(wrap);
        }
    }

    private FrameworkElement BuildPinFolderHeader(PinFolder folder, int count)
    {
        var grid = new Grid { Padding = new Thickness(4, 4, 6, 4), CornerRadius = new CornerRadius(8), Background = Res("PaletteTransparentBrush"), Tag = folder, AllowDrop = true };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chevron = new FontIcon
        {
            Glyph = folder.Collapsed ? "" : "",
            FontSize = 10,
            Foreground = Res("PaletteMutedBrush"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(chevron);

        var name = new TextBlock { Text = folder.Name, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Res("PaletteMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var total = new TextBlock { Text = count.ToString(), FontSize = 11, Foreground = Res("PaletteFaintBrush"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(total, 2);
        grid.Children.Add(total);

        grid.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed)
            {
                _browser.TogglePinFolderCollapsed(folder);
                e.Handled = true;
            }
        };

        // Dragging a pin onto the folder puts it in.
        grid.DragOver += (_, e) => e.AcceptedOperation = DataPackageOperation.Move;
        grid.Drop += async (_, e) =>
        {
            var pin = await DraggedTabAsync(e.DataView);
            if (pin is { IsPinned: true }) _browser.MovePinToFolder(pin, folder.Id);
            e.Handled = true;
        };

        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "Rename folder…" };
        rename.Click += async (_, _) =>
        {
            var text = await PromptAsync("Rename folder", folder.Name);
            if (text is not null) _browser.RenamePinFolder(folder, text);
        };
        menu.Items.Add(rename);
        if (_browser.LiveFoldersEnabled)
        {
            var live = _browser.LiveFor(folder);
            var follow = new MenuFlyoutItem { Text = live is null ? "Follow a feed…" : "Stop following the feed" };
            follow.Click += async (_, _) =>
            {
                if (live is not null) { _browser.UnfollowFeed(folder); return; }
                var address = await PromptAsync("Follow a feed", "", "Follow");
                if (address is not null) await _browser.FollowFeedAsync(folder, address);
            };
            menu.Items.Add(follow);
        }
        var delete = new MenuFlyoutItem { Text = "Delete folder (keeps its pins)" };
        delete.Click += (_, _) => _browser.DeletePinFolder(folder);
        menu.Items.Add(delete);
        grid.ContextFlyout = menu;
        return grid;
    }

    /// <summary>The pin entries of a pin's context menu (only while pin folders are on).</summary>
    private void AddPinFolderItems(MenuFlyout menu, Tab pin)
    {
        if (!_browser.PinFoldersEnabled || !pin.IsPinned) return;

        menu.Items.Add(new MenuFlyoutSeparator());
        var move = new MenuFlyoutSubItem { Text = "Move to folder" };
        foreach (var f in _browser.PinFolders)
        {
            var folder = f;
            var item = new MenuFlyoutItem { Text = folder.Name };
            item.Click += (_, _) => _browser.MovePinToFolder(pin, folder.Id);
            move.Items.Add(item);
        }
        var fresh = new MenuFlyoutItem { Text = "New folder…" };
        fresh.Click += async (_, _) =>
        {
            var name = await PromptAsync("New folder", "Folder", "Create");
            if (name is null) return;
            if (_browser.CreatePinFolder(name) is { } folder)
                _browser.MovePinToFolder(pin, folder.Id);
        };
        move.Items.Add(fresh);
        menu.Items.Add(move);

        if (pin.PinFolderId is not null)
        {
            var out_ = new MenuFlyoutItem { Text = "Take out of folder" };
            out_.Click += (_, _) => _browser.MovePinToFolder(pin, null);
            menu.Items.Add(out_);
        }
    }

    private void OnPinnedAreaDragOver(object sender, DragEventArgs e) =>
        e.AcceptedOperation = DataPackageOperation.Move;

    /// <summary>Dropping a pin on the loose pins takes it out of its folder.</summary>
    private async void OnPinnedAreaDrop(object sender, DragEventArgs e)
    {
        if (!_browser.PinFoldersEnabled) return;
        var pin = await DraggedTabAsync(e.DataView);
        if (pin is { IsPinned: true, PinFolderId: not null })
            _browser.MovePinToFolder(pin, null);
    }

    private async Task<Tab?> DraggedTabAsync(DataPackageView view)
    {
        if (!view.Contains(StandardDataFormats.Text)) return null;
        var text = await view.GetTextAsync();
        return Guid.TryParse(text, out var id) ? _browser.Tabs.FirstOrDefault(t => t.Id == id) : null;
    }
}
