using System.Collections.ObjectModel;
using System.IO;

namespace SearchWin.Downloads;

/// <summary>
/// The downloads list. A download that stops receiving data for <see cref="StallAfter"/> shows as
/// "Stalled", and goes back to in progress when data arrives again.
/// </summary>
public sealed class DownloadsManager
{
    public static readonly TimeSpan DefaultStallAfter = TimeSpan.FromSeconds(10);

    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();

    public TimeSpan StallAfter { get; }
    public ObservableCollection<DownloadItem> Items { get; } = [];

    /// <summary>Raised on the thread that reported the change; the window marshals it to the UI.</summary>
    public event Action<DownloadItem>? ItemChanged;

    public DownloadsManager(Func<DateTimeOffset>? clock = null, TimeSpan? stallAfter = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        StallAfter = stallAfter ?? DefaultStallAfter;
    }

    /// <summary>The folder a download goes to: the space's own if it has one that exists, else Downloads.</summary>
    public static string FolderFor(string? spaceFolder, string defaultFolder)
    {
        if (!string.IsNullOrWhiteSpace(spaceFolder))
        {
            try
            {
                var full = Path.GetFullPath(spaceFolder);
                Directory.CreateDirectory(full);
                return full;
            }
            catch
            {
                // Not a usable folder: fall back on Downloads.
            }
        }
        return defaultFolder;
    }

    public static string DefaultFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(profile, "Downloads");
    }

    /// <summary>A name not taken in the folder: "report.pdf", then "report (1).pdf", "report (2).pdf".</summary>
    public static string UniquePath(string folder, string suggestedName)
    {
        var clean = string.Concat(suggestedName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (clean.Length == 0) clean = "download";
        var stem = Path.GetFileNameWithoutExtension(clean);
        var ext = Path.GetExtension(clean);
        var path = Path.Combine(folder, clean);
        for (var n = 1; File.Exists(path) || File.Exists(path + ".crdownload"); n++)
            path = Path.Combine(folder, $"{stem} ({n}){ext}");
        return path;
    }

    /// <summary>Starts tracking a download.</summary>
    public DownloadItem Track(IDownloadOperation operation, string path)
    {
        var item = new DownloadItem
        {
            Url = operation.Url,
            Path = path,
            Started = _clock(),
            Operation = operation,
            LastActivity = _clock(),
            State = operation.State,
            BytesReceived = operation.BytesReceived,
            TotalBytes = operation.TotalBytes
        };
        lock (_gate) Items.Insert(0, item);

        operation.Changed += () => Apply(item);
        ItemChanged?.Invoke(item);
        return item;
    }

    /// <summary>Takes what the operation says now into the row.</summary>
    public void Apply(DownloadItem item)
    {
        var op = item.Operation;
        if (op is null) return;
        lock (_gate)
        {
            var received = op.BytesReceived;
            var moved = received != item.BytesReceived;
            if (moved)
                item.LastActivity = _clock();
            item.BytesReceived = received;
            item.TotalBytes = op.TotalBytes;

            var state = op.State;
            // A stalled download stays stalled until bytes move or it ends.
            if (state == DownloadState.InProgress && item.State == DownloadState.Stalled && !moved)
                state = DownloadState.Stalled;
            item.State = state;
        }
        ItemChanged?.Invoke(item);
    }

    /// <summary>
    /// Marks downloads that have been quiet too long as stalled. The window calls this on a timer.
    /// Returns how many rows changed.
    /// </summary>
    public int Tick()
    {
        var now = _clock();
        var changed = new List<DownloadItem>();
        lock (_gate)
        {
            foreach (var item in Items)
            {
                if (item.State == DownloadState.InProgress && now - item.LastActivity > StallAfter)
                {
                    item.State = DownloadState.Stalled;
                    changed.Add(item);
                }
            }
        }
        foreach (var item in changed) ItemChanged?.Invoke(item);
        return changed.Count;
    }

    public void Pause(DownloadItem item)
    {
        if (!item.CanPause) return;
        item.Operation?.Pause();
        item.State = DownloadState.Paused;
        ItemChanged?.Invoke(item);
    }

    public void Resume(DownloadItem item)
    {
        if (!item.CanResumeNow) return;
        item.LastActivity = _clock();
        item.Operation?.Resume();
        item.State = DownloadState.InProgress;
        ItemChanged?.Invoke(item);
    }

    public void Cancel(DownloadItem item)
    {
        if (!item.IsActive) return;
        item.Operation?.Cancel();
        item.State = DownloadState.Cancelled;
        ItemChanged?.Invoke(item);
    }

    /// <summary>Takes finished and failed rows off the list (never a running one).</summary>
    public void ClearFinished()
    {
        lock (_gate)
        {
            for (var i = Items.Count - 1; i >= 0; i--)
            {
                if (!Items[i].IsActive) Items.RemoveAt(i);
            }
        }
    }

    public bool AnyActive
    {
        get
        {
            lock (_gate) return Items.Any(i => i.IsActive);
        }
    }
}
