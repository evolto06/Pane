using CommunityToolkit.Mvvm.ComponentModel;

namespace SearchWin.Tabs;

/// <summary>
/// The parts of a tab the sleeping rules look at, and what it keeps while asleep.
/// </summary>
public sealed partial class Tab
{
    /// <summary>Playing audio (CoreWebView2.IsDocumentPlayingAudio).</summary>
    [ObservableProperty]
    private bool _isAudible;

    /// <summary>Camera or microphone in use (reported by media_state.js).</summary>
    [ObservableProperty]
    private bool _inCall;

    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>Typed text not yet sent (reported by dirty.js).</summary>
    [ObservableProperty]
    private bool _hasUnsentText;

    /// <summary>TrySuspendAsync has been done and not undone.</summary>
    [ObservableProperty]
    private bool _isSuspended;

    [ObservableProperty]
    private bool _isAsleep;

    /// <summary>The picture shown until the woken page paints.</summary>
    [ObservableProperty]
    private byte[]? _wakePicture;

    /// <summary>Reading mode is up on this page.</summary>
    [ObservableProperty]
    private bool _isReading;

    /// <summary>Hide Elements picking is on in this tab.</summary>
    [ObservableProperty]
    private bool _isPicking;

    /// <summary>Scroll to put back once the next page has loaded (wake, leaving reading mode).</summary>
    public (double X, double Y)? PendingScroll { get; set; }

    /// <summary>Where the page was scrolled to when reading mode opened.</summary>
    public double ReaderScrollY { get; set; }

    /// <summary>
    /// The history the page had when it fell asleep. WebView2 cannot hand a session history to a new
    /// controller, so Back and Forward fall back on these.
    /// </summary>
    public List<Uri> SleptHistory { get; set; } = [];
    public int SleptHistoryIndex { get; set; } = -1;

    public DateTimeOffset? SleptAt { get; private set; }

    /// <summary>
    /// Lets go of the page: the host goes, the URL stays as the pending address so selecting the tab
    /// rebuilds it where it was.
    /// </summary>
    public void Sleep(byte[]? picture, (double X, double Y)? scroll, DateTimeOffset at)
    {
        var url = Url;
        Host?.Dispose();
        DetachHost();
        WakePicture = picture;
        PendingScroll = scroll;
        IsSuspended = false;
        IsAsleep = true;
        SleptAt = at;
        InCall = false;
        IsAudible = false;
        HasUnsentText = false;
        IsDownloading = false;
        IsReading = false;
        IsPicking = false;
        if (url is not null)
            SetPending(url);
    }

    /// <summary>The woken page painted: the picture goes.</summary>
    public void FinishWake()
    {
        WakePicture = null;
        IsAsleep = false;
    }
}
