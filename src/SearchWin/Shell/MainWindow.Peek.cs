using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// The peek panel: the peeked page's own WebView2 over a scrim, with a bar to keep or close it. Every
/// piece lives in the stage's grid, scrim below the page and bar above, so nothing is re-parented and
/// "Keep" hands the same page to a new tab without reloading it.
/// </summary>
public sealed partial class MainWindow
{
    private const int PeekSpan = MostCells + 1;
    private Border? _peekScrim;
    private Border? _peekBar;
    private Tab? _peekShown;

    private void RefreshPeek()
    {
        var peek = _browser.PeekTab;
        if (ReferenceEquals(peek, _peekShown) && (peek is null || _peekScrim is not null))
        {
            if (peek is not null) KeepPeekOnTop();
            return;
        }

        if (_peekScrim is not null) WebViewHostContainer.Children.Remove(_peekScrim);
        if (_peekBar is not null) WebViewHostContainer.Children.Remove(_peekBar);
        _peekScrim = null;
        _peekBar = null;

        // A page that was kept goes back to filling its place; one that was closed is already gone.
        var previous = _peekShown;
        _peekShown = peek;
        if (previous is not null && previous.Host is WebView2TabHost kept && _browser.Tabs.Contains(previous))
        {
            kept.Place(0, 0, new Thickness(0));
            RefreshStage();
        }

        if (peek?.Host is not WebView2TabHost host) return;

        _peekScrim = new Border { Background = Res("PaletteScrimBrush") };
        _peekScrim.PointerPressed += (_, e) => { _browser.ClosePeek(); e.Handled = true; };
        Grid.SetRowSpan(_peekScrim, PeekSpan);
        Grid.SetColumnSpan(_peekScrim, PeekSpan);

        // Below the peeked page, above everything else.
        var at = WebViewHostContainer.Children.IndexOf(host.View);
        if (at < 0) at = WebViewHostContainer.Children.Count;
        WebViewHostContainer.Children.Insert(at, _peekScrim);

        host.Place(0, 0, new Thickness(56, 52, 56, 24), PeekSpan);
        host.SetVisible(true);

        _peekBar = BuildPeekBar(peek);
        Grid.SetRowSpan(_peekBar, PeekSpan);
        Grid.SetColumnSpan(_peekBar, PeekSpan);
        WebViewHostContainer.Children.Add(_peekBar);
    }

    private void KeepPeekOnTop()
    {
        if (_peekBar is null || _peekShown?.Host is not WebView2TabHost host) return;
        // A later-made page sits above the peek in the stage's order; move the parts back above it.
        var children = WebViewHostContainer.Children;
        if (children.IndexOf(host.View) < children.Count - 2 && _peekScrim is not null)
        {
            children.Remove(_peekScrim);
            children.Insert(children.IndexOf(host.View), _peekScrim);
        }
    }

    private Border BuildPeekBar(Tab peek)
    {
        var host = (peek.Url ?? peek.PendingUrl)?.Host ?? "";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = "Peeking at " + host,
            FontSize = 12,
            Foreground = Res("PaletteMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 360,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var keep = new Button
        {
            Content = "Keep",
            Padding = new Thickness(12, 4, 12, 4),
            CornerRadius = new CornerRadius(8),
            Background = Res("PaletteWashBrush"),
            Foreground = Res("PaletteInkBrush"),
            BorderThickness = new Thickness(0)
        };
        keep.Click += (_, _) => _browser.KeepPeek();
        row.Children.Add(keep);

        var close = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 11, Foreground = Res("PaletteMutedBrush") },
            Padding = new Thickness(6),
            Background = Res("PaletteTransparentBrush"),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(close, "Close (Esc)");
        close.Click += (_, _) => _browser.ClosePeek();
        row.Children.Add(close);

        return new Border
        {
            Child = row,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12, 4, 6, 4),
            CornerRadius = new CornerRadius(10),
            Background = Res("PaletteGroundBrush"),
            BorderBrush = Res("PaletteHairlineBrush"),
            BorderThickness = new Thickness(1)
        };
    }
}
