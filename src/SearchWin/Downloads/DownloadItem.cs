using CommunityToolkit.Mvvm.ComponentModel;

namespace SearchWin.Downloads;

public enum DownloadState
{
    InProgress,
    Paused,

    /// <summary>In progress, but no data has arrived for a while.</summary>
    Stalled,
    Completed,
    Cancelled,
    Failed
}

/// <summary>
/// What the browser can do with one running download. Wraps CoreWebView2DownloadOperation, so the
/// manager can be checked without a live page.
/// </summary>
public interface IDownloadOperation
{
    string Url { get; }
    string ResultFilePath { get; }
    long BytesReceived { get; }
    long? TotalBytes { get; }
    DownloadState State { get; }
    bool CanResume { get; }
    void Pause();
    void Resume();
    void Cancel();

    /// <summary>Raised when bytes arrive or the state changes (on any thread).</summary>
    event Action? Changed;
}

/// <summary>One row of the downloads list.</summary>
public sealed partial class DownloadItem : ObservableObject
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Url { get; init; } = "";
    public string Path { get; init; } = "";
    public string FileName => System.IO.Path.GetFileName(Path);
    public DateTimeOffset Started { get; init; }
    public IDownloadOperation? Operation { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(StatusText), nameof(IsActive), nameof(CanPause), nameof(CanResumeNow), nameof(IsFinished))]
    private DownloadState _state = DownloadState.InProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(StatusText))]
    private long _bytesReceived;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress), nameof(StatusText))]
    private long? _totalBytes;

    /// <summary>When data last arrived (or the download started), which the stall check counts from.</summary>
    public DateTimeOffset LastActivity { get; set; }

    /// <summary>0 to 1, or null while the size is not known.</summary>
    public double? Progress =>
        State == DownloadState.Completed ? 1.0
        : TotalBytes is > 0 ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0, 1)
        : null;

    public bool IsActive => State is DownloadState.InProgress or DownloadState.Paused or DownloadState.Stalled;
    public bool CanPause => State is DownloadState.InProgress or DownloadState.Stalled;
    public bool CanResumeNow => State == DownloadState.Paused;
    public bool IsFinished => State == DownloadState.Completed;

    public string StatusText => State switch
    {
        DownloadState.Completed => "Completed",
        DownloadState.Cancelled => "Cancelled",
        DownloadState.Failed => "Failed",
        DownloadState.Paused => "Paused, " + Sizes(),
        DownloadState.Stalled => "Stalled, " + Sizes(),
        _ => Sizes()
    };

    private string Sizes() => TotalBytes is > 0
        ? $"{Size(BytesReceived)} of {Size(TotalBytes.Value)}"
        : Size(BytesReceived);

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{bytes} B"
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }
}
