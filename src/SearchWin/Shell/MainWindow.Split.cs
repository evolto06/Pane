using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SearchWin.Tabs;
using Windows.ApplicationModel.DataTransfer;

namespace SearchWin.Shell;

/// <summary>
/// The page stage while a split is showing: panes in the stage's grid with draggable dividers and an
/// outline on the focused pane, and the drop that splits a page at one of its edges.
/// </summary>
public sealed partial class MainWindow
{
    private const double DividerWidth = 6;
    private const int MostCells = 2 * TabSplit.Most;
    private readonly List<UIElement> _stageDecor = [];
    private Border? _paneOutline;
    private SplitterHandle? _draggedDivider;
    private int _draggedDividerIndex;
    private double _dividerLast;
    private Border? _edgeHint;

    /// <summary>Lays the stage out for the split on screen (or for a single page).</summary>
    private void RefreshStage()
    {
        foreach (var decor in _stageDecor)
            WebViewHostContainer.Children.Remove(decor);
        _stageDecor.Clear();
        _paneOutline = null;
        WebViewHostContainer.RowDefinitions.Clear();
        WebViewHostContainer.ColumnDefinitions.Clear();

        var split = _browser.ActiveSplit;
        var panes = _browser.PanesOnScreen;
        var inPanes = panes.Select(t => t.Id).ToHashSet();

        if (split is null || panes.Count < 2)
        {
            foreach (var tab in _browser.Tabs)
            {
                if (tab.Host is WebView2TabHost host && !ReferenceEquals(tab, _browser.PeekTab))
                    host.Place(0, 0, new Thickness(0));
            }
            UpdateActiveWebViewState();
            return;
        }

        var horizontal = split.Axis == SplitAxis.Horizontal;
        for (var i = 0; i < panes.Count; i++)
        {
            var size = new GridLength(split.Sizes[Math.Min(i, split.Sizes.Count - 1)], GridUnitType.Star);
            AddDefinition(horizontal, size);
            if (i < panes.Count - 1)
                AddDefinition(horizontal, new GridLength(DividerWidth));
        }

        foreach (var tab in _browser.Tabs)
        {
            if (tab.Host is not WebView2TabHost host || ReferenceEquals(tab, _browser.PeekTab)) continue;
            var at = panes.ToList().FindIndex(p => p.Id == tab.Id);
            if (at < 0) host.Place(0, 0, new Thickness(0));
            else host.Place(horizontal ? 0 : 2 * at, horizontal ? 2 * at : 0, new Thickness(0));
        }

        for (var i = 0; i < panes.Count - 1; i++)
        {
            var divider = new SplitterHandle { Background = Res("PaletteTransparentBrush"), Tag = i };
            Grid.SetRow(divider, horizontal ? 0 : 2 * i + 1);
            Grid.SetColumn(divider, horizontal ? 2 * i + 1 : 0);
            divider.PointerEntered += (_, _) => divider.ShowResizeCursor(true, !horizontal);
            divider.PointerExited += (_, _) => { if (_draggedDivider != divider) divider.ShowResizeCursor(false); };
            divider.PointerPressed += OnDividerPressed;
            divider.PointerMoved += OnDividerMoved;
            divider.PointerReleased += OnDividerReleased;
            WebViewHostContainer.Children.Add(divider);
            _stageDecor.Add(divider);
        }

        var focused = Math.Max(0, panes.ToList().FindIndex(p => p.Id == split.Focused));
        _paneOutline = new Border
        {
            BorderBrush = Res("PalettePaneFocusBrush"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            IsHitTestVisible = false
        };
        Grid.SetRow(_paneOutline, horizontal ? 0 : 2 * focused);
        Grid.SetColumn(_paneOutline, horizontal ? 2 * focused : 0);
        WebViewHostContainer.Children.Add(_paneOutline);
        _stageDecor.Add(_paneOutline);

        // Keep the peek (if one is open) above the panes.
        RefreshPeek();
        UpdateActiveWebViewState();
    }

    private void AddDefinition(bool horizontal, GridLength length)
    {
        if (horizontal) WebViewHostContainer.ColumnDefinitions.Add(new ColumnDefinition { Width = length });
        else WebViewHostContainer.RowDefinitions.Add(new RowDefinition { Height = length });
    }

    /// <summary>Moves the outline and the focus without rebuilding the stage.</summary>
    private void OnDividerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not SplitterHandle divider || _browser.ActiveSplit is not { } split) return;
        _draggedDivider = divider;
        _draggedDividerIndex = (int)divider.Tag;
        _dividerLast = Coordinate(e, split);
        divider.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnDividerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_draggedDivider is null || _browser.ActiveSplit is not { } split) return;
        var now = Coordinate(e, split);
        var room = (split.Axis == SplitAxis.Horizontal ? WebViewHostContainer.ActualWidth : WebViewHostContainer.ActualHeight)
                   - DividerWidth * (split.Tabs.Count - 1);
        if (room <= 0) return;

        _browser.ResizeSplit(split, _draggedDividerIndex, (now - _dividerLast) / room, persist: false);
        _dividerLast = now;
        ApplySplitSizes(split);
    }

    private void OnDividerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_draggedDivider is null) return;
        _draggedDivider.ReleasePointerCapture(e.Pointer);
        _draggedDivider.ShowResizeCursor(false);
        _draggedDivider = null;
        _browser.RememberSession();
    }

    private double Coordinate(PointerRoutedEventArgs e, TabSplit split)
    {
        var p = e.GetCurrentPoint(WebViewHostContainer).Position;
        return split.Axis == SplitAxis.Horizontal ? p.X : p.Y;
    }

    private void ApplySplitSizes(TabSplit split)
    {
        for (var i = 0; i < split.Sizes.Count; i++)
        {
            var length = new GridLength(split.Sizes[i], GridUnitType.Star);
            if (split.Axis == SplitAxis.Horizontal)
            {
                if (2 * i < WebViewHostContainer.ColumnDefinitions.Count)
                    WebViewHostContainer.ColumnDefinitions[2 * i].Width = length;
            }
            else if (2 * i < WebViewHostContainer.RowDefinitions.Count)
            {
                WebViewHostContainer.RowDefinitions[2 * i].Height = length;
            }
        }
    }

    /// <summary>The split entries of a tab's context menu (only while Split View is on).</summary>
    private void AddSplitItems(MenuFlyout menu, Tab tab)
    {
        if (!_browser.SplitViewEnabled || tab.IsPinned || tab.IsBlank) return;

        menu.Items.Add(new MenuFlyoutSeparator());
        if (_browser.SplitOf(tab) is { } split)
        {
            var separate = new MenuFlyoutItem { Text = "Separate Split Tabs" };
            separate.Click += (_, _) => _browser.SeparateSplit(split);
            menu.Items.Add(separate);
        }
        else if (_browser.ActiveTab is { IsPinned: false } current && !ReferenceEquals(current, tab))
        {
            var join = new MenuFlyoutItem { Text = "Split with Current Tab" };
            join.Click += (_, _) => _browser.SplitDrop(tab, SplitEdge.Right);
            menu.Items.Add(join);
        }
    }

    // ---- dropping a tab on an edge of the page splits it there ----

    private void OnStageDragOver(object sender, DragEventArgs e)
    {
        if (!_browser.SplitViewEnabled || !e.DataView.Contains(StandardDataFormats.Text))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Move;
        ShowEdgeHint(EdgeAt(e));
    }

    private void OnStageDragLeave(object sender, DragEventArgs e) => ShowEdgeHint(null);

    private async void OnStageDrop(object sender, DragEventArgs e)
    {
        var edge = EdgeAt(e);
        ShowEdgeHint(null);
        if (!_browser.SplitViewEnabled) return;
        var tab = await DraggedTabAsync(e.DataView);
        if (tab is not null) _browser.SplitDrop(tab, edge);
    }

    /// <summary>The nearest edge of the page to the pointer.</summary>
    private SplitEdge EdgeAt(DragEventArgs e)
    {
        var p = e.GetPosition(PageStage);
        var w = Math.Max(1, PageStage.ActualWidth);
        var h = Math.Max(1, PageStage.ActualHeight);
        var left = p.X / w;
        var right = 1 - left;
        var top = p.Y / h;
        var bottom = 1 - top;
        var nearest = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        if (nearest == left) return SplitEdge.Left;
        if (nearest == right) return SplitEdge.Right;
        return nearest == top ? SplitEdge.Top : SplitEdge.Bottom;
    }

    /// <summary>Shows which half of the page the dragged tab would take.</summary>
    private void ShowEdgeHint(SplitEdge? edge)
    {
        if (edge is null)
        {
            if (_edgeHint is not null) _edgeHint.Visibility = Visibility.Collapsed;
            return;
        }

        _edgeHint ??= new Border
        {
            Background = Res("PaletteSelectionBrush"),
            BorderBrush = Res("PalettePaneFocusBrush"),
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false
        };
        if (!PageStageOverlay.Children.Contains(_edgeHint))
            PageStageOverlay.Children.Add(_edgeHint);

        _edgeHint.Visibility = Visibility.Visible;
        _edgeHint.HorizontalAlignment = edge switch
        {
            SplitEdge.Left => HorizontalAlignment.Left,
            SplitEdge.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Stretch
        };
        _edgeHint.VerticalAlignment = edge switch
        {
            SplitEdge.Top => VerticalAlignment.Top,
            SplitEdge.Bottom => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Stretch
        };
        _edgeHint.Width = edge is SplitEdge.Left or SplitEdge.Right ? Math.Max(1, PageStage.ActualWidth / 2) : double.NaN;
        _edgeHint.Height = edge is SplitEdge.Top or SplitEdge.Bottom ? Math.Max(1, PageStage.ActualHeight / 2) : double.NaN;
    }
}
