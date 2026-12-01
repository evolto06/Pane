using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SearchWin.Capture;
using SearchWin.Design;
using SearchWin.Extensions;
using SearchWin.Passwords;
using SearchWin.Permissions;
using SearchWin.Popups;
using SearchWin.Tabs;
using SearchWin.Updater;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace SearchWin.Shell;

/// <summary>
/// Phase 4's pieces of chrome: the puzzle button, the site card, the site style editor, the offer under a sign-in
/// field, the question to save a password, the capture picker, and "Update ready". Every one is a card laid in
/// <c>ExtrasLayer</c> over the page, built in code, and none exists until its feature is used.
/// </summary>
public sealed partial class MainWindow
{
    private Border? _siteCard;
    private Border? _styleEditor;
    private Border? _offerCard;
    private Border? _saveCard;
    private Border? _updateToast;
    private Border? _captureToast;
    private Grid? _regionOverlay;
    private DispatcherQueueTimer? _extrasTimer;

    private void StartExtrasUi()
    {
        _browser.ExtrasChanged += () => DispatcherQueue.TryEnqueue(RefreshExtrasUi);
        _browser.SiteCardRequested += () => DispatcherQueue.TryEnqueue(ShowSiteCard);
        _browser.SiteStyleEditorRequested += site => DispatcherQueue.TryEnqueue(() => ShowStyleEditor(site));
        _browser.CaptureRequested += mode => DispatcherQueue.TryEnqueue(() => _ = RunCaptureAsync(mode));
        _browser.PasswordUiChanged += () => DispatcherQueue.TryEnqueue(RefreshPasswordUi);
        _browser.UpdateAvailable += () => DispatcherQueue.TryEnqueue(ShowUpdateToast);
        _browser.QuitForUpdate += () => DispatcherQueue.TryEnqueue(Close);
        _browser.PermissionPrompt = AskPermissionAsync;
        _browser.FolderPicker = PickFolderAsync;
        _browser.CsvPicker = PickCsvAsync;

        // Feeds that are due, and the once-a-day update check (which asks nothing until it is due).
        _extrasTimer = DispatcherQueue.CreateTimer();
        _extrasTimer.Interval = TimeSpan.FromMinutes(5);
        _extrasTimer.IsRepeating = true;
        _extrasTimer.Tick += async (_, _) =>
        {
            try
            {
                await _browser.RefreshFeedsAsync();
                await _browser.CheckForUpdateAsync();
            }
            catch
            {
                // Tried again at the next tick.
            }
        };
        _extrasTimer.Start();
        _ = _browser.CheckForUpdateAsync();
        RefreshExtrasUi();
    }

    private void RefreshExtrasUi()
    {
        var on = _browser.Extras.Extensions;
        var vis = on ? Visibility.Visible : Visibility.Collapsed;
        ExtensionsStripSide.Visibility = vis;
        ExtensionsStripTop.Visibility = vis;
        FillPinnedExtensions(ExtensionsStripSide, ExtensionsButtonSide);
        FillPinnedExtensions(ExtensionsStripTop, ExtensionsButtonTop);
        RefreshTabs();
        RefreshPinFoldersOnly();
    }

    private void RefreshPinFoldersOnly() => RefreshOrganizing();

    private void HideExtrasCards()
    {
        foreach (var card in new[] { _siteCard, _styleEditor, _captureToast })
            if (card is not null) card.Visibility = Visibility.Collapsed;
    }

    // ---- small builders ----

    private Border NewCard(double width, HorizontalAlignment h = HorizontalAlignment.Right, VerticalAlignment v = VerticalAlignment.Top)
    {
        var card = new Border
        {
            Width = width,
            HorizontalAlignment = h,
            VerticalAlignment = v,
            Margin = new Thickness(0, 12, 12, 12),
            CornerRadius = new CornerRadius(12),
            Background = Res("PaletteGroundBrush"),
            BorderBrush = Res("PaletteHairlineBrush"),
            BorderThickness = new Thickness(1)
        };
        ExtrasLayer.Children.Add(card);
        return card;
    }

    private static TextBlock Label(string text, string brush = "PaletteMutedBrush", double size = 12.5, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Res(brush),
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
    };

    private Button TextButton(string text, Action click, bool quiet = false)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(8),
            Background = Res(quiet ? "PaletteTransparentBrush" : "PaletteWashBrush"),
            Foreground = Res(quiet ? "PaletteMutedBrush" : "PaletteInkBrush"),
            BorderThickness = new Thickness(0)
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static Grid TitleRow(string title, Action close)
    {
        var grid = new Grid();
        grid.Children.Add(Label(title, "PaletteInkBrush", 14, bold: true));
        var x = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 11, Foreground = Res("PaletteMutedBrush") },
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(6),
            Background = Res("PaletteTransparentBrush"),
            BorderThickness = new Thickness(0)
        };
        x.Click += (_, _) => close();
        grid.Children.Add(x);
        return grid;
    }

    private void CopyToClipboard(string text)
    {
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
        try { Clipboard.Flush(); } catch { }
    }

    // ---- the puzzle button ----

    private void FillPinnedExtensions(StackPanel strip, Button puzzle)
    {
        while (strip.Children.Count > 1) strip.Children.RemoveAt(1);
        if (!_browser.Extras.Extensions) return;
        foreach (var e in _browser.ExtensionList.Items.Where(x => x.Pinned && x.Enabled))
        {
            var ext = e;
            var b = new Button
            {
                Content = new TextBlock { Text = ext.Name.Length > 0 ? char.ToUpperInvariant(ext.Name[0]).ToString() : "?", FontSize = 12, Foreground = Res("PaletteMutedBrush") },
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(8),
                Background = Res("PaletteTransparentBrush"),
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(b, ext.Name);
            b.Click += (_, _) => _browser.OpenExtensionPopup(ext);
            strip.Children.Add(b);
        }
    }

    private void OnExtensionsClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        var items = _browser.ExtensionList.Items.ToList();
        if (items.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "No extensions yet", IsEnabled = false });
        }
        foreach (var ext in items)
        {
            var sub = new MenuFlyoutSubItem { Text = ext.Name + (ext.Enabled ? "" : " (off)") };
            void Add(string text, Action act, bool enabled = true)
            {
                var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
                item.Click += (_, _) => act();
                sub.Items.Add(item);
            }
            Add("Open popup", () => _browser.OpenExtensionPopup(ext), ext.Enabled && !string.IsNullOrEmpty(ext.Popup));
            Add(ext.Pinned ? "Unpin from the toolbar" : "Pin next to the puzzle", () => _browser.SetExtensionPinned(ext.Id, !ext.Pinned));
            Add(ext.Enabled ? "Turn off" : "Turn on", () => _ = _browser.SetExtensionEnabledAsync(ext.Id, !ext.Enabled));
            if (ext.Unpacked) Add("Reload", () => _ = _browser.ReloadExtensionAsync(ext.Id));
            Add("Remove", () => _ = _browser.RemoveExtensionAsync(ext.Id));
            flyout.Items.Add(sub);
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutItem { Text = "Manage extensions…" };
        manage.Click += (_, _) => _browser.OpenSettings();
        flyout.Items.Add(manage);
        flyout.ShowAt((FrameworkElement)sender);
    }

    // ---- the site card ----

    private void ShowSiteCard()
    {
        if (_browser.DescribeActiveSite() is not { } info || _browser.ActiveTab is not { } tab) return;
        _siteCard ??= NewCard(340);
        _siteCard.Visibility = Visibility.Visible;

        var stack = new StackPanel { Spacing = 10, Padding = new Thickness(14) };
        stack.Children.Add(TitleRow(info.Site, () => _siteCard.Visibility = Visibility.Collapsed));
        var safe = info.Connection switch
        {
            ConnectionKind.Secure => "PaletteSafeBrush",
            ConnectionKind.Insecure => "PaletteUnsafeBrush",
            _ => "PaletteMutedBrush"
        };
        stack.Children.Add(Label(SiteCard.ConnectionText(info.Connection), safe, 13));

        var copy = TextButton("Copy address", () => CopyToClipboard(info.Address));
        stack.Children.Add(copy);

        var zoom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var pct = Label($"{Math.Round(info.Zoom * 100)}%", "PaletteInkBrush", 13);
        pct.VerticalAlignment = VerticalAlignment.Center;
        pct.MinWidth = 44;
        void Zoomed(double z) => pct.Text = $"{Math.Round(z * 100)}%";
        zoom.Children.Add(Label("Zoom", "PaletteMutedBrush", 12.5));
        zoom.Children.Add(TextButton("−", () => Zoomed(_browser.StepZoom(-1))));
        zoom.Children.Add(pct);
        zoom.Children.Add(TextButton("+", () => Zoomed(_browser.StepZoom(1))));
        zoom.Children.Add(TextButton("Reset", () => Zoomed(_browser.SetZoom(1.0)), quiet: true));
        stack.Children.Add(zoom);

        if (info.Permissions.Count > 0)
        {
            stack.Children.Add(Label("This site may use", "PaletteMutedBrush", 12, bold: true));
            foreach (var (kind, answer) in info.Permissions)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = Label(kind switch
                {
                    PermissionKind.Camera => "Camera",
                    PermissionKind.Microphone => "Microphone",
                    PermissionKind.Location => "Location",
                    _ => "Notifications"
                }, "PaletteInkBrush", 13);
                name.VerticalAlignment = VerticalAlignment.Center;
                var box = new ComboBox { MinWidth = 110 };
                foreach (var a in new[] { "Ask", "Allow", "Block" }) box.Items.Add(a);
                box.SelectedIndex = (int)answer;
                var k = kind;
                box.SelectionChanged += (_, _) =>
                {
                    if (box.SelectedIndex >= 0) _browser.SetSitePermission(tab, k, (PermissionAnswer)box.SelectedIndex);
                };
                Grid.SetColumn(box, 1);
                row.Children.Add(name);
                row.Children.Add(box);
                stack.Children.Add(row);
            }
        }
        _siteCard.Child = stack;
    }

    private async Task<bool?> AskPermissionAsync(string host, PermissionKind kind)
    {
        var what = kind switch
        {
            PermissionKind.Camera => "use your camera",
            PermissionKind.Microphone => "use your microphone",
            PermissionKind.Location => "know your location",
            _ => "show notifications"
        };
        var dialog = new ContentDialog
        {
            Title = $"{host} wants to {what}",
            Content = new TextBlock { Text = "Your answer is kept for this site. You can change it from the site card.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Allow",
            SecondaryButtonText = "Block",
            CloseButtonText = "Not now",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = Palette.ResolveElementTheme(_browser.Appearance)
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => true,
            ContentDialogResult.Secondary => false,
            _ => null
        };
    }

    // ---- site style editor ----

    private void ShowStyleEditor(string site)
    {
        _styleEditor ??= NewCard(440);
        _styleEditor.Visibility = Visibility.Visible;
        var current = _browser.Styles.Find(site);

        var stack = new StackPanel { Spacing = 10, Padding = new Thickness(14) };
        stack.Children.Add(TitleRow("Style for " + site, () => _styleEditor.Visibility = Visibility.Collapsed));
        var box = new TextBox
        {
            Text = current?.Css ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            Height = 260,
            PlaceholderText = "body { max-width: 70ch; }"
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        stack.Children.Add(box);
        var off = new CheckBox { Content = "Off for this site", IsChecked = current?.Off ?? false };
        stack.Children.Add(off);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(TextButton("Save", () =>
        {
            _browser.SaveSiteStyle(site, box.Text, off.IsChecked == true);
            _styleEditor.Visibility = Visibility.Collapsed;
        }));
        buttons.Children.Add(TextButton("Close", () => _styleEditor.Visibility = Visibility.Collapsed, quiet: true));
        stack.Children.Add(buttons);
        _styleEditor.Child = stack;
    }

    // ---- passwords ----

    private void RefreshPasswordUi()
    {
        if (_browser.CurrentOffer is { } offer && offer.Tab == _browser.ActiveTabId)
        {
            if (_offerCard is null)
            {
                _offerCard = NewCard(280, HorizontalAlignment.Left);
            }
            _offerCard.Margin = new Thickness(Math.Max(0, offer.X), Math.Max(0, offer.Y) + 4, 0, 0);
            var list = new StackPanel { Spacing = 2, Padding = new Thickness(6) };
            foreach (var account in offer.Accounts)
            {
                var a = account;
                var b = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Res("PaletteTransparentBrush"),
                    BorderThickness = new Thickness(0),
                    Content = Label(a.Username.Length > 0 ? a.Username : a.Site, "PaletteInkBrush", 13)
                };
                b.Click += (_, _) =>
                {
                    _ = _browser.FillAccountAsync(a);
                    if (_offerCard is not null) _offerCard.Visibility = Visibility.Collapsed;
                };
                list.Children.Add(b);
            }
            _offerCard.Child = list;
            _offerCard.Visibility = Visibility.Visible;
        }
        else if (_offerCard is not null)
        {
            _offerCard.Visibility = Visibility.Collapsed;
        }

        if (_browser.CurrentSavePrompt is { } prompt)
        {
            _saveCard ??= NewCard(320);
            var stack = new StackPanel { Spacing = 8, Padding = new Thickness(14) };
            stack.Children.Add(Label(prompt.Replaces ? "Update the saved password?" : "Save this password?", "PaletteInkBrush", 14, bold: true));
            stack.Children.Add(Label((prompt.Login.Username.Length > 0 ? prompt.Login.Username + " on " : "") + prompt.Login.Site));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(TextButton(prompt.Replaces ? "Update" : "Save", () => _browser.SavePendingLogin()));
            buttons.Children.Add(TextButton("Not now", () => _browser.DismissSavePrompt(), quiet: true));
            stack.Children.Add(buttons);
            _saveCard.Child = stack;
            _saveCard.Visibility = Visibility.Visible;
        }
        else if (_saveCard is not null)
        {
            _saveCard.Visibility = Visibility.Collapsed;
        }
    }

    // ---- capture ----

    private async Task RunCaptureAsync(CaptureMode mode)
    {
        if (mode == CaptureMode.Region)
        {
            BeginRegionPick();
            return;
        }
        await FinishCaptureAsync(await _browser.CaptureAsync(mode));
    }

    private void BeginRegionPick()
    {
        EndRegionPick();
        var rect = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Stroke = Res("PaletteInkBrush"),
            StrokeThickness = 1.5,
            Fill = Res("PaletteSelectionBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed
        };
        var overlay = new Grid { Background = Res("PaletteScrimBrush") };
        overlay.Children.Add(rect);
        overlay.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 0, 0),
            Padding = new Thickness(14, 8, 14, 8),
            CornerRadius = new CornerRadius(10),
            Background = Res("PaletteGroundBrush"),
            BorderBrush = Res("PaletteHairlineBrush"),
            BorderThickness = new Thickness(1),
            Child = Label("Drag over the part to capture. Click without dragging to cancel.", "PaletteMutedBrush")
        });

        Windows.Foundation.Point? start = null;
        overlay.PointerPressed += (_, e) =>
        {
            start = e.GetCurrentPoint(overlay).Position;
            overlay.CapturePointer(e.Pointer);
        };
        overlay.PointerMoved += (_, e) =>
        {
            if (start is not { } s) return;
            var p = e.GetCurrentPoint(overlay).Position;
            rect.Margin = new Thickness(Math.Min(s.X, p.X), Math.Min(s.Y, p.Y), 0, 0);
            rect.Width = Math.Abs(p.X - s.X);
            rect.Height = Math.Abs(p.Y - s.Y);
            rect.Visibility = Visibility.Visible;
        };
        overlay.PointerReleased += async (_, e) =>
        {
            if (start is not { } s) return;
            var p = e.GetCurrentPoint(overlay).Position;
            overlay.ReleasePointerCapture(e.Pointer);
            start = null;
            var region = new[] { Math.Min(s.X, p.X), Math.Min(s.Y, p.Y), Math.Abs(p.X - s.X), Math.Abs(p.Y - s.Y) };
            EndRegionPick();
            if (region[2] < 4 || region[3] < 4) return;
            await FinishCaptureAsync(await _browser.CaptureAsync(CaptureMode.Region, region));
        };
        _regionOverlay = overlay;
        ExtrasLayer.Children.Add(overlay);
    }

    private void EndRegionPick()
    {
        if (_regionOverlay is null) return;
        ExtrasLayer.Children.Remove(_regionOverlay);
        _regionOverlay = null;
    }

    /// <summary>Every capture is copied to the clipboard; the toast offers to keep it in Downloads.</summary>
    private async Task FinishCaptureAsync(byte[]? png)
    {
        if (png is null) return;
        try
        {
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(png));
            stream.Seek(0);
            var pkg = new DataPackage();
            pkg.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(pkg);
        }
        catch
        {
            // Not copied; saving still works.
        }

        _captureToast ??= NewCard(300, HorizontalAlignment.Right, VerticalAlignment.Bottom);
        var stack = new StackPanel { Spacing = 8, Padding = new Thickness(14) };
        stack.Children.Add(Label("Copied to the clipboard", "PaletteInkBrush", 14, bold: true));
        var status = Label("");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(TextButton("Save to Downloads", () => status.Text = _browser.SaveCapture(png) is { } path ? "Saved as " + System.IO.Path.GetFileName(path) : "Could not save."));
        buttons.Children.Add(TextButton("Done", () => _captureToast.Visibility = Visibility.Collapsed, quiet: true));
        stack.Children.Add(buttons);
        stack.Children.Add(status);
        _captureToast.Child = stack;
        _captureToast.Visibility = Visibility.Visible;
    }

    // ---- update ----

    private void ShowUpdateToast()
    {
        if (_browser.NewerRelease is not { } update || _browser.Updating) return;
        _updateToast ??= NewCard(320, HorizontalAlignment.Right, VerticalAlignment.Bottom);
        var card = _updateToast;
        var stack = new StackPanel { Spacing = 8, Padding = new Thickness(14) };
        var current = UpdateCheck.Show(UpdateCheck.Normalize(_browser.CurrentVersion));
        var blocker = _browser.UpdateBlocker;
        stack.Children.Add(Label($"Pane {update.Version} is available", "PaletteInkBrush", 14, bold: true));
        var status = Label(blocker is null
            ? $"You have {current}. Pane closes, updates and opens again with your tabs." +
              (_browser.UpdateAsksForApproval ? " Windows will ask for permission to install it." : "")
            : $"You have {current}. {blocker} Download the zip from the release page and unzip it over this one.");
        stack.Children.Add(status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Hide() => card.Visibility = Visibility.Collapsed;
        Button? updateButton = null;
        if (blocker is null)
        {
            updateButton = TextButton("Update and restart", async () =>
            {
                foreach (var b in buttons.Children.OfType<Button>()) b.IsEnabled = false;
                status.Text = "Downloading…";
                var progress = new Progress<double>(f => status.Text = $"Downloading… {f:P0}");
                var error = await _browser.UpdateNowAsync(progress);
                if (error is null)
                {
                    status.Text = "Restarting…";
                    return;
                }
                status.Text = error + " You can download it from the release page instead.";
                foreach (var b in buttons.Children.OfType<Button>()) b.IsEnabled = true;
                if (updateButton is not null) updateButton.Visibility = Visibility.Collapsed;
            });
            buttons.Children.Add(updateButton);
        }
        buttons.Children.Add(TextButton(blocker is null ? "What's new" : "Open release page", () =>
        {
            Hide();
            _browser.OpenUpdatePage();
        }, quiet: blocker is null));
        buttons.Children.Add(TextButton("Later", Hide, quiet: true));
        stack.Children.Add(buttons);
        card.Child = stack;
        card.Visibility = Visibility.Visible;
    }

    // ---- pickers ----

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async Task<string?> PickCsvAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".csv");
        var file = await picker.PickSingleFileAsync();
        return file is null ? null : await System.IO.File.ReadAllTextAsync(file.Path);
    }

    // ---- tab rows ----

    /// <summary>With Blocked pop-ups on, a note beside the title of a tab whose page had windows refused.</summary>
    private FrameworkElement AddPopupNote(FrameworkElement title, Tab tab)
    {
        if (!_browser.Extras.BlockedPopups || tab.BlockedPopups.Count == 0) return title;
        var note = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 11, Foreground = Res("PaletteUnsafeBrush") },
            Padding = new Thickness(4),
            Background = Res("PaletteTransparentBrush"),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(note, "A pop-up was blocked");
        note.Click += (_, _) =>
        {
            var flyout = new MenuFlyout();
            foreach (var popup in tab.BlockedPopups.ToList())
            {
                var p = popup;
                var item = new MenuFlyoutItem { Text = "Open " + (p.Url?.Host ?? "blocked window"), IsEnabled = PopupSites.Openable(p.Url) is not null };
                item.Click += (_, _) => _browser.OpenBlockedPopup(tab, p);
                flyout.Items.Add(item);
            }
            var always = new MenuFlyoutItem { Text = "Always Allow on this site" };
            always.Click += (_, _) => _browser.AlwaysAllowPopups(tab);
            flyout.Items.Add(always);
            flyout.ShowAt(note);
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(title);
        panel.Children.Add(note);
        return panel;
    }
}
