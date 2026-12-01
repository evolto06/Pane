using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Store;
using SearchWin.Tabs;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace SearchWin.Shell;

public sealed partial class MainWindow : Window
{
    private readonly Browser _browser;
    private readonly WebView2TabHostFactory _hostFactory;
    private readonly UISettings _uiSettings = new();
    private AppWindow? _appWindow;
    private bool _isDraggingSplitter;
    private double _dragStartX;
    private double _dragStartWidth;
    private bool _syncingSelection;
    private bool _syncingOmniboxText;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _sleepTimer;
    private bool _sleepTicking;
    private int _lastFocusRequest = -1;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _boundsTimer;
    private Guid? _lastTabClickId;
    private long _lastTabClickTick;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private bool IsTabDoubleClick(Tab tab)
    {
        var now = Environment.TickCount64;
        var limit = GetDoubleClickTime();
        var threshold = limit > 0 ? limit : 500u;
        if (_lastTabClickId == tab.Id && now - _lastTabClickTick <= threshold)
        {
            _lastTabClickId = null;
            _lastTabClickTick = 0;
            return true;
        }
        _lastTabClickId = tab.Id;
        _lastTabClickTick = now;
        return false;
    }

    public MainWindow(string? initialUrl = null)
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new MicaBackdrop();
        SetTitleBar(TitleBarDragArea);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        _hostFactory = new WebView2TabHostFactory(() => _browser!, WebViewHostContainer, DispatcherQueue);
        _browser = new Browser(_hostFactory);
        _browser.MemorySource = new WebView2MemorySource(() => _hostFactory.SharedEnvironment);
        _browser.UiPost = action => DispatcherQueue.TryEnqueue(() => action());
        _boundsTimer = DispatcherQueue.CreateTimer();
        _boundsTimer.Interval = TimeSpan.FromMilliseconds(400);
        _boundsTimer.IsRepeating = false;
        _boundsTimer.Tick += (_, _) => SaveCurrentBounds();

        WireBrowserEvents();
        InitWindowBounds();
        ApplyTheme();

        _uiSettings.ColorValuesChanged += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_browser.Appearance == AppearanceMode.System)
                    ApplyTheme();
            });
        };

        _browser.RestoreSession();
        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            _browser.HandleExternalUrl(initialUrl);
        }

        RefreshLayout();
        RefreshTabs();
        RefreshOmnibox();
        RefreshHiddenPanel();
        StartDownloadsUi();
        RefreshOrganizing();
        StartExtrasUi();

        _sleepTimer = DispatcherQueue.CreateTimer();
        _sleepTimer.IsRepeating = true;
        _sleepTimer.Interval = _browser.Sleeper.TickEvery;
        _sleepTimer.Tick += OnSleepTick;
        _sleepTimer.Start();
        WatchMemory();

        Closed += OnWindowClosed;
    }

    public void HandleExternalActivation(string rawUrl)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _browser.HandleExternalUrl(rawUrl);
            Activate();
        });
    }

    private void WireBrowserEvents()
    {
        _browser.Tabs.CollectionChanged += OnTabsCollectionChanged;
        _browser.PropertyChanged += OnBrowserPropertyChanged;
        _browser.Offers.CollectionChanged += (_, _) => RefreshSuggestions();
        _browser.CopyTextRequested += CopyToClipboard;
        _browser.PasteTextRequested += () =>
        {
            var view = Clipboard.GetContent();
            if (!view.Contains(StandardDataFormats.Text)) return null;
            return view.GetTextAsync().AsTask().GetAwaiter().GetResult();
        };
        _browser.RequestCloseWindow += Close;
        _browser.AppearanceChanged += ApplyTheme;
        _browser.FindFocusRequested += () =>
        {
            FindInputBox.Focus(FocusState.Programmatic);
            FindInputBox.SelectAll();
        };

        // Phase 3: each of these draws nothing until its setting is on.
        _browser.SpacesChanged += () => DispatcherQueue.TryEnqueue(() => { RefreshSpaces(); RefreshTabs(); RefreshStage(); });
        _browser.OrganizingChanged += () => DispatcherQueue.TryEnqueue(RefreshOrganizing);
        _browser.SplitChanged += () => DispatcherQueue.TryEnqueue(RefreshStage);
        _browser.Groups.CollectionChanged += (_, _) => RefreshTabs();
        _browser.PinFolders.CollectionChanged += (_, _) => RefreshTabs();
        _browser.Bookmarks.Changed += () => DispatcherQueue.TryEnqueue(RefreshBookmarksBar);
    }

    /// <summary>Everything the Phase 3 settings switch, drawn again.</summary>
    private void RefreshOrganizing()
    {
        RefreshSpaces();
        RefreshTabs();
        RefreshBookmarksBar();
        RefreshBookmarkToast();
        RefreshDownloads();
        RefreshStage();
    }

    private void InitWindowBounds()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        var saved = _browser.Settings.Window;
        if (saved is not null && saved.Width >= 400 && saved.Height >= 300)
        {
            var rect = new RectInt32(saved.X, saved.Y, saved.Width, saved.Height);
            if (IsRectOnAnyDisplay(rect))
            {
                _appWindow.MoveAndResize(rect);
            }
            else
            {
                CenterOnPrimary(saved.Width, saved.Height);
            }

            if (saved.IsMaximized && _appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        }
        else
        {
            CenterOnPrimary(1280, 820);
        }

        _appWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange || args.DidSizeChange)
            {
                _boundsTimer.Stop();
                _boundsTimer.Start();
            }
        };
    }

    private void CenterOnPrimary(int width, int height)
    {
        if (_appWindow is null) return;
        var area = DisplayArea.Primary.WorkArea;
        var w = Math.Min(width, area.Width);
        var h = Math.Min(height, area.Height);
        var x = area.X + (area.Width - w) / 2;
        var y = area.Y + (area.Height - h) / 2;
        _appWindow.MoveAndResize(new RectInt32(x, y, w, h));
    }

    private static bool IsRectOnAnyDisplay(RectInt32 rect)
    {
        var displays = DisplayArea.FindAll();
        // By index: enumerating the WinRT list throws "No such interface supported" under this projection.
        for (var i = 0; i < displays.Count; i++)
        {
            var area = displays[i].WorkArea;
            var overlaps = rect.X < area.X + area.Width &&
                           rect.X + rect.Width > area.X &&
                           rect.Y < area.Y + area.Height &&
                           rect.Y + rect.Height > area.Y;
            if (overlaps) return true;
        }
        return false;
    }

    private void SaveCurrentBounds()
    {
        if (_appWindow is null) return;
        var isMax = _appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Maximized;
        var pos = _appWindow.Position;
        var size = _appWindow.Size;
        var existing = _browser.Settings.Window ?? new WindowBounds();

        _browser.SaveWindowBounds(new WindowBounds
        {
            X = isMax ? existing.X : pos.X,
            Y = isMax ? existing.Y : pos.Y,
            Width = isMax ? existing.Width : size.Width,
            Height = isMax ? existing.Height : size.Height,
            IsMaximized = isMax
        });
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _boundsTimer.Stop();
        _sleepTimer.Stop();
        SaveCurrentBounds();
        _browser.Dispose();
    }

    private void ApplyTheme()
    {
        Palette.ApplyResources(Application.Current.Resources, _browser.Appearance);
        RootGrid.RequestedTheme = Palette.ResolveElementTheme(_browser.Appearance);
        RefreshSpaceWash();
        RefreshTabs();
        RefreshSuggestions();
    }

    private readonly HashSet<Tab> _watchedTabs = [];

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Follow what is in the column now: Clear() (a space switch) reports no old items.
        var now = _browser.Tabs.ToHashSet();
        foreach (var gone in _watchedTabs.Where(t => !now.Contains(t)).ToList())
        {
            gone.PropertyChanged -= OnTabPropertyChanged;
            _watchedTabs.Remove(gone);
        }
        foreach (var tab in now)
        {
            if (_watchedTabs.Add(tab))
                tab.PropertyChanged += OnTabPropertyChanged;
        }
        RefreshTabs();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is Tab tab && tab.Id == _browser.ActiveTabId)
        {
            UpdateActiveWebViewState();
        }
        if (e.PropertyName is nameof(Tab.Label) or nameof(Tab.Title) or nameof(Tab.Favicon) or nameof(Tab.IsPinned) or nameof(Tab.PinLetter) or nameof(Tab.Monogram) or nameof(Tab.BlockedPopups))
        {
            RefreshTabs();
        }
    }

    private void OnBrowserPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Browser.ActiveTab):
            case nameof(Browser.ActiveTabId):
                UpdateActiveWebViewState();
                RefreshPasswordUi();
                RefreshTabs();
                break;
            case nameof(Browser.IsSidebar):
            case nameof(Browser.ColumnWidth):
            case nameof(Browser.IsFolded):
                RefreshLayout();
                RefreshTabs();
                break;
            case nameof(Browser.IsOmniboxOpen):
            case nameof(Browser.IsFieldVisible):
            case nameof(Browser.IsSwitcherMode):
            case nameof(Browser.TypedText):
            case nameof(Browser.PickedIndex):
            case nameof(Browser.FocusRequest):
            case nameof(Browser.Refusals):
                RefreshOmnibox();
                break;
            case nameof(Browser.IsFindOpen):
            case nameof(Browser.FindStatus):
                RefreshFindBar();
                break;
            case nameof(Browser.HiddenPanelOpen):
            case nameof(Browser.ActiveSiteHost):
                RefreshHiddenPanel();
                break;
            case nameof(Browser.PickingTrouble):
                UpdateActiveWebViewState();
                break;
            case nameof(Browser.PeekTab):
                RefreshPeek();
                break;
            case nameof(Browser.BookmarkConfirmation):
                RefreshBookmarkToast();
                break;
            case nameof(Browser.DownloadsPanelOpen):
                RefreshDownloads();
                break;
        }
    }

    private Guid? _wakePictureTab;

    private async void ShowWakePicture(Tab? active)
    {
        var picture = active?.WakePicture;
        if (active is null || picture is null || !active.IsAsleep)
        {
            WakePictureImage.Visibility = Visibility.Collapsed;
            WakePictureImage.Source = null;
            _wakePictureTab = null;
            return;
        }
        if (_wakePictureTab == active.Id) return;
        _wakePictureTab = active.Id;
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(picture));
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            WakePictureImage.Source = bitmap;
            WakePictureImage.Visibility = Visibility.Visible;
        }
        catch
        {
            WakePictureImage.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateActiveWebViewState()
    {
        var onScreen = _browser.PanesOnScreen.Select(t => t.Id).ToHashSet();
        foreach (var tab in _browser.Tabs)
        {
            if (tab.Host is WebView2TabHost host)
                host.SetVisible(tab.Id == _browser.ActiveTabId || onScreen.Contains(tab.Id));
        }
        if (_browser.PeekTab?.Host is WebView2TabHost peekHost)
            peekHost.SetVisible(true);

        var active = _browser.ActiveTab;
        HideExtrasCards();
        ShowWakePicture(active);
        PickingBanner.Visibility = active?.IsPicking == true ? Visibility.Visible : Visibility.Collapsed;
        PickingText.Text = _browser.PickingTrouble is { Length: > 0 } trouble
            ? "Cannot hide that: " + trouble + ". Try something else, or Esc to finish."
            : "Click what to hide. Up and down widen or narrow, Esc to finish.";
        LoadingBar.Visibility = active?.IsLoading == true ? Visibility.Visible : Visibility.Collapsed;

        if (active?.FailureMessage is { } msg)
        {
            ErrorOverlay.Visibility = Visibility.Visible;
            ErrorAddressText.Text = active.FailedAt is { } u ? Address.Format(u) : "";
            ErrorDetailText.Text = msg;
        }
        else
        {
            ErrorOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshLayout()
    {
        if (_browser.IsSidebar)
        {
            TopStripContainer.Visibility = Visibility.Collapsed;
            TitleBarRow.Height = new GridLength(30);
            PageCard.CornerRadius = new CornerRadius(Metrics.CardCornerRadius);
            PageCard.Margin = new Thickness(0, 0, Metrics.CardPadding, Metrics.CardPadding);

            if (_browser.IsFolded)
            {
                SidebarContainer.Visibility = Visibility.Collapsed;
                ColumnSplitter.Visibility = Visibility.Collapsed;
                SidebarColumnDef.Width = new GridLength(0);
                SplitterColumnDef.Width = new GridLength(0);
                FoldRevealSensor.Visibility = Visibility.Visible;
            }
            else
            {
                SidebarContainer.Visibility = Visibility.Visible;
                ColumnSplitter.Visibility = Visibility.Visible;
                SidebarColumnDef.Width = new GridLength(_browser.ColumnWidth);
                SplitterColumnDef.Width = new GridLength(6);
                FoldRevealSensor.Visibility = Visibility.Collapsed;
                FloatingSidebarOverlay.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            TopStripContainer.Visibility = Visibility.Visible;
            TitleBarRow.Height = new GridLength(Metrics.TopStripHeight);
            SidebarContainer.Visibility = Visibility.Collapsed;
            ColumnSplitter.Visibility = Visibility.Collapsed;
            SidebarColumnDef.Width = new GridLength(0);
            SplitterColumnDef.Width = new GridLength(0);
            FoldRevealSensor.Visibility = Visibility.Collapsed;
            FloatingSidebarOverlay.Visibility = Visibility.Collapsed;
            PageCard.CornerRadius = new CornerRadius(0);
            PageCard.Margin = new Thickness(0);
        }
    }

    private void RefreshTabs()
    {
        var pinned = _browser.Tabs.Where(t => t.IsPinned).ToList();
        var loose = _browser.Tabs.Where(t => !t.IsPinned).ToList();
        var foldersOn = _browser.PinFoldersEnabled;
        var topPins = foldersOn ? pinned.Where(p => p.PinFolderId is null || _browser.PinFolders.All(f => f.Id != p.PinFolderId)).ToList() : pinned;

        // Pinned squares (and, with folders on, the folders under them)
        PinnedWrapGrid.Children.Clear();
        PinnedPanelHost.Visibility = pinned.Count > 0 || (foldersOn && _browser.PinFolders.Count > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
        foreach (var pin in topPins)
        {
            PinnedWrapGrid.Children.Add(BuildPinSquare(pin));
        }
        RefreshPinFolders(pinned);

        // Sidebar tab rows: with groups on, a group's tabs sit under its header and fold away
        var rows = new List<FrameworkElement>();
        var rowTabs = new List<Tab>();
        var headed = new HashSet<Guid>();
        foreach (var tab in loose)
        {
            var group = _browser.GroupsEnabled ? _browser.GroupById(tab.GroupId) : null;
            if (group is not null && headed.Add(group.Id))
                rows.Add(BuildGroupHeader(group));
            if (group is { Collapsed: true } && tab.Id != _browser.ActiveTabId)
                continue;
            rows.Add(BuildTabRow(tab, group));
            rowTabs.Add(tab);
        }

        _syncingSelection = true;
        try
        {
            SidebarTabsList.ItemsSource = rows;
            var activeIdx = rows.FindIndex(r => r.Tag is Tab t && t.Id == _browser.ActiveTabId);
            SidebarTabsList.SelectedIndex = activeIdx;

            var floatingRows = loose.Select(t => BuildTabRow(t, null)).ToList();
            FloatingTabsList.ItemsSource = floatingRows;
            FloatingTabsList.SelectedIndex = loose.FindIndex(t => t.Id == _browser.ActiveTabId);
        }
        finally
        {
            _syncingSelection = false;
        }

        // Top strip items when in top-strip mode
        if (!_browser.IsSidebar)
        {
            TopStripTabsPanel.Children.Clear();
            foreach (var tab in _browser.Tabs)
            {
                TopStripTabsPanel.Children.Add(BuildTopStripTab(tab));
            }
        }
    }

    private FrameworkElement BuildPinSquare(Tab pin)
    {
        var selected = pin.Id == _browser.ActiveTabId;
        var bg = Application.Current.Resources[selected ? "PaletteWashBrush" : "PaletteHoverBrush"] as Brush;
        var border = new Border
        {
            Width = Metrics.PinSquareSize,
            Height = Metrics.PinSquareSize,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(2),
            Background = bg,
            Tag = pin,
            Child = BuildTabGlyph(pin, 16)
        };
        ToolTipService.SetToolTip(border, pin.Label);

        border.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(border).Properties;
            if (props.IsMiddleButtonPressed)
            {
                _browser.CloseTab(pin);
                e.Handled = true;
                return;
            }
            if (props.IsLeftButtonPressed)
            {
                if (IsTabDoubleClick(pin))
                {
                    _browser.DoubleClickTab(pin);
                    e.Handled = true;
                    return;
                }
                _browser.Select(pin);
            }
        };
        border.ContextFlyout = BuildTabMenu(pin);
        AttachReorder(border, pin);
        return border;
    }

    private FrameworkElement BuildTabRow(Tab tab, TabGroup? group = null)
    {
        // A page in the split on screen reads as selected too.
        var inSplit = _browser.ActiveSplit?.Contains(tab.Id) == true;
        var selected = tab.Id == _browser.ActiveTabId || inSplit;
        var picked = _picked.Contains(tab.Id);
        var rowBg = selected || picked
            ? Application.Current.Resources["PaletteWashBrush"] as Brush
            : Application.Current.Resources["PaletteTransparentBrush"] as Brush;
        var inkBrush = Application.Current.Resources[selected ? "PaletteInkBrush" : "PaletteMutedBrush"] as Brush;

        var grid = new Grid
        {
            Padding = new Thickness(8, 6, 6, 6),
            Background = rowBg,
            CornerRadius = new CornerRadius(8),
            Tag = tab,
            Margin = new Thickness(group is null ? 0 : 12, 0, 0, 0),
            BorderThickness = new Thickness(group is null ? 0 : 2, 0, 0, 0),
            BorderBrush = group?.Colour is { } gc ? Palette.SpaceBrush(gc, _browser.Appearance) : Res("PaletteHairlineBrush")
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var glyph = BuildTabGlyph(tab, 14);
        glyph.Margin = new Thickness(0, 0, 8, 0);
        // The site card: a click on the icon of the tab that is in front.
        glyph.Tapped += (_, e) =>
        {
            if (tab.Id != _browser.ActiveTabId || !_browser.Extras.SiteCard) return;
            _browser.RequestSiteCard();
            e.Handled = true;
        };
        Grid.SetColumn(glyph, 0);
        grid.Children.Add(glyph);

        FrameworkElement title = new TextBlock
        {
            Text = tab.Label,
            FontSize = 13,
            Foreground = inkBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (tab.IsPrivate)
        {
            // A private tab is marked in the column.
            var marked = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var mark = new FontIcon { Glyph = "\uE72E", FontSize = 10, Foreground = Application.Current.Resources["PaletteMutedBrush"] as Brush };
            ToolTipService.SetToolTip(mark, "Private tab");
            marked.Children.Add(mark);
            marked.Children.Add(title);
            title = marked;
        }
        title = AddPopupNote(title, tab);
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        var closeBtn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE711",
                FontSize = 10,
                Foreground = Application.Current.Resources["PaletteMutedBrush"] as Brush
            },
            Padding = new Thickness(4),
            Background = Application.Current.Resources["PaletteTransparentBrush"] as Brush,
            BorderThickness = new Thickness(0),
            Opacity = 0
        };
        closeBtn.Click += (_, _) => _browser.CloseTab(tab);
        Grid.SetColumn(closeBtn, 2);
        grid.Children.Add(closeBtn);

        grid.PointerEntered += (_, _) =>
        {
            if (tab.Id != _browser.ActiveTabId)
                grid.Background = Application.Current.Resources["PaletteHoverBrush"] as Brush;
            closeBtn.Opacity = 1;
        };
        grid.PointerExited += (_, _) =>
        {
            grid.Background = tab.Id == _browser.ActiveTabId
                ? Application.Current.Resources["PaletteWashBrush"] as Brush
                : Application.Current.Resources["PaletteTransparentBrush"] as Brush;
            closeBtn.Opacity = 0;
        };
        grid.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(grid).Properties;
            if (props.IsMiddleButtonPressed)
            {
                _browser.CloseTab(tab);
                e.Handled = true;
            }
            else if (_browser.GroupsEnabled && !tab.IsPinned && !tab.IsPrivate && KeyInput.IsDown(VirtualKey.Control)
                     && props.IsLeftButtonPressed)
            {
                // Ctrl+click picks tabs to make into a group together.
                if (!_picked.Remove(tab.Id)) _picked.Add(tab.Id);
                RefreshTabs();
                e.Handled = true;
            }
            else if (props.IsLeftButtonPressed && IsTabDoubleClick(tab))
            {
                _browser.DoubleClickTab(tab);
                e.Handled = true;
            }
        };
        grid.ContextFlyout = BuildTabMenu(tab);
        return grid;
    }

    private FrameworkElement BuildTopStripTab(Tab tab)
    {
        var selected = tab.Id == _browser.ActiveTabId;
        var bg = Application.Current.Resources[selected ? "PaletteWashBrush" : "PaletteTransparentBrush"] as Brush;
        var fg = Application.Current.Resources[selected ? "PaletteInkBrush" : "PaletteMutedBrush"] as Brush;

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(BuildTabGlyph(tab, 14));
        if (!tab.IsPinned)
        {
            panel.Children.Add(new TextBlock
            {
                Text = tab.Label,
                FontSize = 12,
                Foreground = fg,
                MaxWidth = 140,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var border = new Border
        {
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(7),
            Background = bg,
            Child = panel
        };
        border.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(border).Properties;
            if (props.IsMiddleButtonPressed)
            {
                _browser.CloseTab(tab);
                e.Handled = true;
                return;
            }
            if (props.IsLeftButtonPressed)
            {
                if (IsTabDoubleClick(tab))
                {
                    _browser.DoubleClickTab(tab);
                    e.Handled = true;
                    return;
                }
                _browser.Select(tab);
            }
        };
        border.ContextFlyout = BuildTabMenu(tab);
        AttachReorder(border, tab);
        return border;
    }

    /// <summary>
    /// Drag a pin square or a top-strip tab onto another one of the same kind to reorder it.
    /// (The side column's ListView reorders by itself.)
    /// </summary>
    private void AttachReorder(UIElement element, Tab tab)
    {
        element.CanDrag = true;
        element.AllowDrop = true;
        element.DragStarting += (_, e) =>
        {
            e.Data.SetText(tab.Id.ToString());
            e.Data.RequestedOperation = DataPackageOperation.Move;
            BeginTabDrag();
        };
        element.DropCompleted += (_, _) => EndTabDrag();
        element.DragOver += (_, e) => e.AcceptedOperation = DataPackageOperation.Move;
        element.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.Text)) return;
            var text = await e.DataView.GetTextAsync();
            if (!Guid.TryParse(text, out var draggedId)) return;
            var from = _browser.Tabs.ToList().FindIndex(t => t.Id == draggedId);
            var to = _browser.Tabs.IndexOf(tab);
            // A pin dropped on a pin of another folder (or the loose ones) goes where that pin is.
            if (from >= 0 && _browser.Tabs[from] is { IsPinned: true } dragged && tab.IsPinned && dragged.PinFolderId != tab.PinFolderId)
                _browser.MovePinToFolder(dragged, tab.PinFolderId);
            _browser.MoveTab(from, to);
        };
    }

    private static FrameworkElement BuildTabGlyph(Tab tab, double size)
    {
        if (!string.IsNullOrWhiteSpace(tab.Favicon) &&
            Uri.TryCreate(tab.Favicon, UriKind.Absolute, out var iconUri) &&
            iconUri.Scheme is "http" or "https" or "file")
        {
            return new Image
            {
                Width = size,
                Height = size,
                Source = new BitmapImage(iconUri),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(3),
            Background = Application.Current.Resources["PaletteHairlineBrush"] as Brush,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = tab.IsPinned ? (tab.PinLetter ?? tab.Monogram) : tab.Monogram,
                FontSize = Math.Max(9, size - 4),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Application.Current.Resources["PaletteInkBrush"] as Brush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private MenuFlyout BuildTabMenu(Tab tab)
    {
        var menu = new MenuFlyout();

        if (!tab.IsPrivate)
        {
            var pinItem = new MenuFlyoutItem { Text = tab.IsPinned ? "Unpin Tab" : "Pin Tab" };
            pinItem.Click += (_, _) =>
            {
                if (tab.IsPinned) _browser.UnpinTab(tab);
                else _browser.PinTab(tab);
            };
            menu.Items.Add(pinItem);
        }

        if (tab.IsPinned)
        {
            var homeItem = new MenuFlyoutItem { Text = "Go Home" };
            homeItem.Click += (_, _) => _browser.GoHome(tab);
            menu.Items.Add(homeItem);
        }

        var copyItem = new MenuFlyoutItem
        {
            Text = "Copy Address",
            IsEnabled = (tab.Url ?? tab.PendingUrl) is not null
        };
        copyItem.Click += (_, _) => _browser.CopyTabAddress(tab);
        menu.Items.Add(copyItem);

        var dupItem = new MenuFlyoutItem { Text = "Duplicate Tab" };
        dupItem.Click += (_, _) =>
        {
            var url = tab.Url ?? tab.PendingUrl;
            if (url is not null) _browser.NewTab(url, foreground: true);
        };
        menu.Items.Add(dupItem);

        var closeItem = new MenuFlyoutItem { Text = tab.IsPinned ? "Return to Home" : "Close Tab" };
        closeItem.Click += (_, _) => _browser.CloseTab(tab);
        menu.Items.Add(closeItem);

        AddGroupItems(menu, tab);
        AddPinFolderItems(menu, tab);
        AddSplitItems(menu, tab);
        AddBookmarkItem(menu, tab);

        return menu;
    }

    private void OnSidebarSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        if (SidebarTabsList.SelectedItem is FrameworkElement el && el.Tag is Tab tab)
            _browser.Select(tab);
    }

    private void OnFloatingSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        if (FloatingTabsList.SelectedItem is FrameworkElement el && el.Tag is Tab tab)
        {
            _browser.Select(tab);
            FloatingSidebarOverlay.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>The page would swallow a drop, so a cover goes over it for as long as a tab is being dragged.</summary>
    private void BeginTabDrag()
    {
        _lastTabClickId = null;
        if (_browser.SplitViewEnabled) PageStageOverlay.Visibility = Visibility.Visible;
    }

    private void EndTabDrag()
    {
        PageStageOverlay.Visibility = Visibility.Collapsed;
        ShowEdgeHint(null);
    }

    private void OnSidebarDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.Count == 1 && e.Items[0] is FrameworkElement { Tag: Tab tab })
        {
            e.Data.SetText(tab.Id.ToString());
            BeginTabDrag();
        }
    }

    private void OnSidebarTabsReordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        EndTabDrag();
        if (sender.ItemsSource is not IEnumerable<object> items) return;
        var reordered = items.OfType<FrameworkElement>().Select(el => el.Tag).OfType<Tab>().ToList();
        var pinned = _browser.Tabs.Where(t => t.IsPinned).ToList();
        var merged = pinned.Concat(reordered).ToList();
        if (merged.Count == _browser.Tabs.Count)
        {
            for (var i = 0; i < merged.Count; i++)
            {
                var currentIdx = _browser.Tabs.IndexOf(merged[i]);
                if (currentIdx >= 0 && currentIdx != i)
                    _browser.Tabs.Move(currentIdx, i);
            }
            _browser.RememberSession();
        }
    }

    private void RefreshOmnibox()
    {
        OmniboxOverlay.Visibility = _browser.IsFieldVisible ? Visibility.Visible : Visibility.Collapsed;
        OmniboxScrim.Visibility = _browser.ActiveTab is { IsBlank: false } ? Visibility.Visible : Visibility.Collapsed;
        OmniboxInput.PlaceholderText = _browser.IsSwitcherMode ? "Switch to an open tab" : "Enter a web address";
        OmniboxModeIcon.Glyph = _browser.IsSwitcherMode ? "\uE8FD" : "\uE721";

        if (_syncingOmniboxText == false && OmniboxInput.Text != _browser.TypedText)
        {
            _syncingOmniboxText = true;
            OmniboxInput.Text = _browser.TypedText;
            _syncingOmniboxText = false;
        }

        if (_browser.FocusRequest != _lastFocusRequest)
        {
            _lastFocusRequest = _browser.FocusRequest;
            DispatcherQueue.TryEnqueue(() =>
            {
                OmniboxInput.Focus(FocusState.Programmatic);
                OmniboxInput.SelectAll();
            });
        }

        RefreshSuggestions();
    }

    private void RefreshSuggestions()
    {
        if (!_browser.IsFieldVisible || _browser.Offers.Count == 0)
        {
            SuggestionsFrame.Visibility = Visibility.Collapsed;
            SuggestionsList.ItemsSource = null;
            return;
        }

        SuggestionsFrame.Visibility = Visibility.Visible;
        var rows = new List<FrameworkElement>();
        for (var i = 0; i < _browser.Offers.Count; i++)
        {
            var offer = _browser.Offers[i];
            var picked = _browser.PickedIndex == i;
            var grid = new Grid
            {
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(8),
                Background = Application.Current.Resources[picked ? "PaletteWashBrush" : "PaletteTransparentBrush"] as Brush,
                Tag = offer
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            left.Children.Add(new TextBlock
            {
                Text = offer.Kind == SuggestionKind.Search ? offer.Key : Address.WithoutWWW(offer.Key),
                FontSize = 13,
                Foreground = Application.Current.Resources["PaletteInkBrush"] as Brush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(offer.Title))
            {
                left.Children.Add(new TextBlock
                {
                    Text = offer.Title,
                    FontSize = 12,
                    Foreground = Application.Current.Resources["PaletteMutedBrush"] as Brush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            if (offer.Kind == SuggestionKind.Open)
            {
                var badge = new TextBlock
                {
                    Text = "Open tab",
                    FontSize = 11,
                    Foreground = Application.Current.Resources["PaletteMutedBrush"] as Brush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(badge, 1);
                grid.Children.Add(badge);
            }

            rows.Add(grid);
        }

        SuggestionsList.ItemsSource = rows;
        SuggestionsList.SelectedIndex = _browser.PickedIndex ?? -1;
    }

    private void RefreshFindBar()
    {
        FindBarOverlay.Visibility = _browser.IsFindOpen ? Visibility.Visible : Visibility.Collapsed;
        FindCountText.Text = _browser.FindStatus;
    }

    // Input & Event Handlers
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = IsKeyDown(VirtualKey.Control);
        var shift = IsKeyDown(VirtualKey.Shift);
        var alt = IsKeyDown(VirtualKey.Menu);

        if (alt && !ctrl && !shift && e.Key is VirtualKey.Left or VirtualKey.Right)
        {
            if (e.Key == VirtualKey.Left) _browser.Back();
            else _browser.Forward();
            e.Handled = true;
            return;
        }

        if (KeyInput.TryToKeyCombo(e.Key, ctrl, shift, alt, out var combo))
        {
            var cmd = Commands.Match(combo);
            if (cmd is not null)
            {
                cmd.Execute(_browser);
                e.Handled = true;
            }
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(RootGrid).Properties;
        if (props.IsXButton1Pressed)
        {
            _browser.Back();
            e.Handled = true;
        }
        else if (props.IsXButton2Pressed)
        {
            _browser.Forward();
            e.Handled = true;
        }
    }

    private static bool IsKeyDown(VirtualKey key) => KeyInput.IsDown(key);

    private void OnOmniboxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingOmniboxText) return;
        _syncingOmniboxText = true;
        _browser.UpdateTypedText(OmniboxInput.Text);
        _syncingOmniboxText = false;
    }

    private void OnOmniboxPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                _browser.SubmitOmnibox();
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                _browser.DismissOmnibox();
                e.Handled = true;
                break;
            case VirtualKey.Down:
                _browser.WalkSuggestion(1);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                _browser.WalkSuggestion(-1);
                e.Handled = true;
                break;
        }
    }

    private void OnSuggestionItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FrameworkElement el && el.Tag is Suggestion suggestion)
            _browser.TakeSuggestion(suggestion);
    }

    private void OnOmniboxScrimPressed(object sender, PointerRoutedEventArgs e) => _browser.DismissOmnibox();

    private async void OnFindTextChanged(object sender, TextChangedEventArgs e)
    {
        _browser.FindQuery = FindInputBox.Text;
        await _browser.StepFindAsync(forward: true, isNewQuery: true);
    }

    private async void OnFindKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            var shift = IsKeyDown(VirtualKey.Shift);
            await _browser.StepFindAsync(forward: !shift, isNewQuery: false);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            _browser.CloseFind();
            e.Handled = true;
        }
    }

    private async void OnFindNextClick(object sender, RoutedEventArgs e) => await _browser.StepFindAsync(forward: true);
    private async void OnFindPrevClick(object sender, RoutedEventArgs e) => await _browser.StepFindAsync(forward: false);
    private void OnFindCloseClick(object sender, RoutedEventArgs e) => _browser.CloseFind();

    // Splitter resize (180-400 px)
    private void OnSplitterPointerEntered(object sender, PointerRoutedEventArgs e) =>
        ColumnSplitter.ShowResizeCursor(true);

    private void OnSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitter) ColumnSplitter.ShowResizeCursor(false);
    }

    private void OnSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitter = true;
        _dragStartX = e.GetCurrentPoint(RootGrid).Position.X;
        _dragStartWidth = _browser.ColumnWidth;
        ColumnSplitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitter) return;
        var currentX = e.GetCurrentPoint(RootGrid).Position.X;
        var next = _dragStartWidth + (currentX - _dragStartX);
        _browser.SetColumnWidth(next, persist: false);
    }

    private void OnSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitter) return;
        _isDraggingSplitter = false;
        ColumnSplitter.ReleasePointerCapture(e.Pointer);
        ColumnSplitter.ShowResizeCursor(false);
        _browser.SetColumnWidth(_browser.ColumnWidth, persist: true);
    }

    private void OnFoldSensorPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_browser.IsFolded && _browser.IsSidebar)
            FloatingSidebarOverlay.Visibility = Visibility.Visible;
    }

    private void OnFloatingSidebarPointerExited(object sender, PointerRoutedEventArgs e) =>
        FloatingSidebarOverlay.Visibility = Visibility.Collapsed;

    // Button click handlers
    private void OnBackClick(object sender, RoutedEventArgs e) => _browser.Back();
    private void OnForwardClick(object sender, RoutedEventArgs e) => _browser.Forward();
    private void OnReloadClick(object sender, RoutedEventArgs e) => _browser.Reload();
    private void OnRetryClick(object sender, RoutedEventArgs e) => _browser.Reload();
    private void OnOpenAddressClick(object sender, RoutedEventArgs e) => _browser.EditAddress();
    private void OnToggleFoldClick(object sender, RoutedEventArgs e) => _browser.ToggleFold();
    private void OnNewTabClick(object sender, RoutedEventArgs e) => _browser.NewTab();
    private void OnSettingsClick(object sender, RoutedEventArgs e) => _browser.OpenSettings();
    private void OnHiddenCloseClick(object sender, RoutedEventArgs e) => _browser.HiddenPanelOpen = false;

    private void OnHideSomethingClick(object sender, RoutedEventArgs e)
    {
        _browser.HiddenPanelOpen = false;
        if (_browser.ActiveTab is { IsPicking: false }) _browser.ToggleHiding();
    }

    private void OnRestoreAllClick(object sender, RoutedEventArgs e) => _browser.RestoreAllHere();

    private void RefreshHiddenPanel()
    {
        HiddenPanel.Visibility = _browser.HiddenPanelOpen ? Visibility.Visible : Visibility.Collapsed;
        var host = _browser.ActiveSiteHost;
        HiddenTitle.Text = host.Length > 0 ? "Hidden on " + host : "Hidden on this site";
        HiddenRows.Children.Clear();
        foreach (var veil in _browser.HereVeils.ToList())
        {
            var row = new Grid { Padding = new Thickness(0, 8, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock
            {
                Text = veil.Label,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["PaletteInkBrush"]
            });
            text.Children.Add(new TextBlock
            {
                Text = veil.Date.ToLocalTime().ToString("d MMM yyyy"),
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["PaletteMutedBrush"]
            });
            Grid.SetColumn(text, 0);
            var undo = new Button
            {
                Content = "Undo",
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                Background = (Brush)Application.Current.Resources["PaletteWashBrush"],
                Foreground = (Brush)Application.Current.Resources["PaletteInkBrush"],
                VerticalAlignment = VerticalAlignment.Center
            };
            var captured = veil;
            undo.Click += (_, _) => _browser.RestoreVeil(captured);
            Grid.SetColumn(undo, 1);
            row.Children.Add(text);
            row.Children.Add(undo);
            HiddenRows.Children.Add(row);
        }
        var any = HiddenRows.Children.Count > 0;
        HiddenEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        HiddenRestoreAll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSiteMenuClick(object sender, RoutedEventArgs e)
    {
        var flyout = new MenuFlyout();
        void Add(string text, Action act, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += (_, _) => act();
            flyout.Items.Add(item);
        }

        var hasSite = _browser.ActiveSiteHost.Length > 0;
        Add(_browser.IsBlockerPausedHere ? "Turn on blocker for this site" : "Turn off blocker for this site",
            _browser.ToggleShieldForActiveSite, hasSite);
        Add("Hide Elements...  (Ctrl+Shift+H)", _browser.ToggleHiding, hasSite);
        Add("Hidden on this site...  (Ctrl+Shift+U)", _browser.ToggleHiddenPanel, hasSite);
        Add("Reading mode  (Ctrl+Shift+R)", _browser.ToggleReader, hasSite);

        // Phase 4: an item only while its feature is on.
        var x = _browser.Extras;
        if (x.Dusk) Add(_browser.IsActiveDark ? "Lighten this site  (Ctrl+Shift+D)" : "Darken this site  (Ctrl+Shift+D)", () => _browser.ToggleDusk(), hasSite);
        if (x.SiteStyles) Add("Edit site style…", () => _browser.EditSiteStyle(), hasSite);
        if (x.FloatVideo) Add("Float video  (Ctrl+Shift+P)", () => _ = _browser.ToggleFloatAsync(), hasSite);
        if (x.Capture)
        {
            Add("Capture visible page", () => _browser.RequestCapture(SearchWin.Capture.CaptureMode.Visible), hasSite);
            Add("Capture whole page", () => _browser.RequestCapture(SearchWin.Capture.CaptureMode.WholePage), hasSite);
            Add("Capture a region…", () => _browser.RequestCapture(SearchWin.Capture.CaptureMode.Region), hasSite);
        }
        if (x.SiteCard) Add("Site information…", _browser.RequestSiteCard, _browser.ActiveTab is not null);
        flyout.ShowAt((FrameworkElement)sender);
    }

    // Sleeping tabs

    private async void OnSleepTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_sleepTicking) return;
        _sleepTicking = true;
        try
        {
            RefreshLowMemory();
            await _browser.SleepTickAsync();
            _sleepTimer.Interval = _browser.Sleeper.TickEvery;
        }
        catch
        {
            // A tab that will not answer just stays awake until the next look.
        }
        finally
        {
            _sleepTicking = false;
        }
    }

    /// <summary>
    /// Windows telling the app memory is short (MemoryManager) or the machine itself running low
    /// (GlobalMemoryStatusEx) shortens every tab's wait to five minutes.
    /// </summary>
    private void WatchMemory()
    {
        try
        {
            Windows.System.MemoryManager.AppMemoryUsageLimitChanging += (_, _) =>
                DispatcherQueue.TryEnqueue(RefreshLowMemory);
            Windows.System.MemoryManager.AppMemoryUsageIncreased += (_, _) =>
                DispatcherQueue.TryEnqueue(RefreshLowMemory);
        }
        catch
        {
            // Not available: the polling in RefreshLowMemory still covers it.
        }
    }

    private void RefreshLowMemory()
    {
        var appHigh = false;
        try
        {
            var level = Windows.System.MemoryManager.AppMemoryUsageLevel;
            appHigh = level is Windows.System.AppMemoryUsageLevel.High or Windows.System.AppMemoryUsageLevel.OverLimit;
        }
        catch { }
        _browser.SetLowMemory(appHigh || MemoryPressure.SystemIsLow());
    }
}
