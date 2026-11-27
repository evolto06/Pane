using CommunityToolkit.Mvvm.ComponentModel;
using SearchWin.Downloads;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Downloads: a download goes to the Downloads folder (or its space's own) with no Edge download UI,
/// and Ctrl+Shift+J lists them with progress, pause, resume, cancel and "Show in folder". Off until
/// turned on in Settings; with it off WebView2 handles downloads as it did in Phase 2.
/// </summary>
public sealed partial class Browser
{
    public DownloadsManager Downloads { get; } = new();

    public bool DownloadsEnabled => Settings.Organizing.Downloads;

    [ObservableProperty]
    private bool _downloadsPanelOpen;

    /// <summary>Ctrl+Shift+J.</summary>
    public void ToggleDownloads()
    {
        if (!DownloadsEnabled) return;
        DownloadsPanelOpen = !DownloadsPanelOpen;
    }

    /// <summary>Where a file from this tab's page goes: the space's own folder if it has one, else Downloads.</summary>
    public string DownloadPathFor(Tab tab, string suggestedName)
    {
        var space = SpaceById(tab.SpaceId ?? CurrentSpaceId);
        var folder = DownloadsManager.FolderFor(space?.Downloads, DownloadsManager.DefaultFolder());
        System.IO.Directory.CreateDirectory(folder);
        return DownloadsManager.UniquePath(folder, suggestedName);
    }

    /// <summary>
    /// A download started: it is listed (private tabs' are not) and the panel opens to show it.
    /// </summary>
    public DownloadItem? TrackDownload(Tab tab, IDownloadOperation operation, string path)
    {
        if (tab.IsPrivate) return null;
        var item = Downloads.Track(operation, path);
        DownloadsPanelOpen = true;
        return item;
    }
}
