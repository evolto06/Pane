using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SearchWin.Downloads;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace SearchWin.Shell;

/// <summary>
/// The downloads list (Ctrl+Shift+J): progress, pause, resume, cancel, "Show in folder", and dragging a
/// finished file out into another window or the desktop.
/// </summary>
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _downloadsRedraw;
    private DispatcherQueueTimer? _downloadsTick;

    private void StartDownloadsUi()
    {
        _downloadsRedraw = DispatcherQueue.CreateTimer();
        _downloadsRedraw.Interval = TimeSpan.FromMilliseconds(250);
        _downloadsRedraw.IsRepeating = false;
        _downloadsRedraw.Tick += (_, _) => RefreshDownloads();

        // Looks for downloads that have gone quiet ("Stalled").
        _downloadsTick = DispatcherQueue.CreateTimer();
        _downloadsTick.Interval = TimeSpan.FromSeconds(2);
        _downloadsTick.IsRepeating = true;
        _downloadsTick.Tick += (_, _) => { if (_browser.DownloadsEnabled) _browser.Downloads.Tick(); };
        _downloadsTick.Start();

        _browser.Downloads.ItemChanged += _ => DispatcherQueue.TryEnqueue(() =>
        {
            if (!(_downloadsRedraw?.IsRunning ?? false)) _downloadsRedraw?.Start();
        });
    }

    private void RefreshDownloads()
    {
        DownloadsPanel.Visibility = _browser.DownloadsPanelOpen && _browser.DownloadsEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (DownloadsPanel.Visibility == Visibility.Collapsed) return;

        DownloadRows.Children.Clear();
        foreach (var item in _browser.Downloads.Items.ToList())
            DownloadRows.Children.Add(BuildDownloadRow(item));

        var any = DownloadRows.Children.Count > 0;
        DownloadsEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        DownloadsClear.Visibility = _browser.Downloads.Items.Any(i => !i.IsActive) ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement BuildDownloadRow(DownloadItem item)
    {
        var row = new Grid { Padding = new Thickness(0, 8, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 3 };
        text.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Res("PaletteInkBrush")
        });
        text.Children.Add(new TextBlock
        {
            Text = item.StatusText,
            FontSize = 11.5,
            Foreground = item.State is DownloadState.Stalled or DownloadState.Failed
                ? Res("PaletteUnsafeBrush")
                : Res("PaletteMutedBrush")
        });
        if (item.IsActive)
        {
            var bar = new ProgressBar { Height = 3, Minimum = 0, Maximum = 1 };
            if (item.Progress is { } p) bar.Value = p;
            else bar.IsIndeterminate = true;
            text.Children.Add(bar);
        }
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        if (item.CanPause) buttons.Children.Add(IconButton("", "Pause", () => _browser.Downloads.Pause(item)));
        if (item.CanResumeNow) buttons.Children.Add(IconButton("", "Resume", () => _browser.Downloads.Resume(item)));
        if (item.IsActive) buttons.Children.Add(IconButton("", "Cancel", () => _browser.Downloads.Cancel(item)));
        if (item.IsFinished) buttons.Children.Add(IconButton("", "Show in folder", () => ShowInFolder(item.Path)));
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);

        // A finished file can be dragged out as the file itself.
        if (item.IsFinished)
        {
            row.CanDrag = true;
            row.DragStarting += async (_, e) =>
            {
                var deferral = e.GetDeferral();
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(item.Path);
                    e.Data.SetStorageItems([file]);
                    e.Data.RequestedOperation = DataPackageOperation.Copy;
                }
                catch
                {
                    e.Cancel = true;
                }
                finally
                {
                    deferral.Complete();
                }
            };
        }
        return row;
    }

    private Button IconButton(string glyph, string tip, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = Res("PaletteInkBrush") },
            Padding = new Thickness(7),
            Background = Res("PaletteTransparentBrush"),
            BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    private static void ShowInFolder(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Explorer could not be started: nothing more to do.
        }
    }

    private void OnDownloadsCloseClick(object sender, RoutedEventArgs e) => _browser.DownloadsPanelOpen = false;

    private void OnDownloadsClearClick(object sender, RoutedEventArgs e)
    {
        _browser.Downloads.ClearFinished();
        RefreshDownloads();
    }
}
