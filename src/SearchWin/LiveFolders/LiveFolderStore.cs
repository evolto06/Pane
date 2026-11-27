using System.Net.Http;
using SearchWin.Store;

namespace SearchWin.LiveFolders;

/// <summary>A pin folder that follows a feed: its latest items, and when they were fetched.</summary>
public sealed class LiveFolder
{
    /// <summary>The id of the pin folder (PinFolder.Id) that follows the feed.</summary>
    public Guid Folder { get; set; }
    public string Feed { get; set; } = "";
    public string Title { get; set; } = "";
    public List<FeedItem> Items { get; set; } = [];
    public DateTimeOffset? Refreshed { get; set; }
    public string? Problem { get; set; }
}

/// <summary>
/// livefolders.json and the refreshing. Only folders the person made live are ever fetched, and only while
/// the setting is on: no request is made for anything else, and none at all at idle with no live folders.
/// </summary>
public sealed class LiveFolderStore
{
    /// <summary>How long a feed is left before it is fetched again.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);

    private const int MostBytes = 4_000_000;

    private readonly string _path;
    private readonly List<LiveFolder> _folders;
    private readonly HttpMessageHandler? _handler;

    public event Action? Changed;

    public LiveFolderStore(string rootFolder, HttpMessageHandler? handler = null)
    {
        _path = StorePaths.FilePath(rootFolder, "livefolders.json");
        _folders = JsonFile.Load<List<LiveFolder>>(_path, () => []);
        _handler = handler;
    }

    public IReadOnlyList<LiveFolder> All => _folders;

    public LiveFolder? For(Guid folder) => _folders.FirstOrDefault(f => f.Folder == folder);

    public LiveFolder Follow(Guid folder, Uri feed, string title)
    {
        var existing = For(folder);
        if (existing is null) _folders.Add(existing = new LiveFolder { Folder = folder });
        existing.Feed = feed.AbsoluteUri;
        existing.Title = title;
        existing.Items = [];
        existing.Refreshed = null;
        existing.Problem = null;
        Save();
        return existing;
    }

    public bool Forget(Guid folder)
    {
        var removed = _folders.RemoveAll(f => f.Folder == folder) > 0;
        if (removed) Save();
        return removed;
    }

    /// <summary>Folders that are due: never fetched, or fetched more than <see cref="Every"/> ago.</summary>
    public IEnumerable<LiveFolder> Due(DateTimeOffset now) =>
        _folders.Where(f => f.Refreshed is null || now - f.Refreshed.Value >= Every);

    /// <summary>Fetches one folder's feed. A feed that cannot be read leaves the old items and says why.</summary>
    public async Task<bool> RefreshAsync(LiveFolder folder, DateTimeOffset now, CancellationToken cancel = default)
    {
        try
        {
            if (FeedParser.Address(folder.Feed) is not { } url) throw new InvalidDataException("not an address");
            using var http = _handler is null
                ? new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) }
                : new HttpClient(_handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancel);
            if (bytes.Length > MostBytes) throw new InvalidDataException("too large");
            var read = FeedParser.Parse(bytes) ?? throw new InvalidDataException("not a feed");
            folder.Items = read.Items.ToList();
            if (read.Title.Length > 0 && string.IsNullOrWhiteSpace(folder.Title)) folder.Title = read.Title;
            folder.Problem = null;
            folder.Refreshed = now;
            Save();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException)
        {
            folder.Problem = "The feed couldn't be read.";
            folder.Refreshed = now; // try again at the next interval, not on every tick
            Save();
            return false;
        }
    }

    public async Task RefreshDueAsync(DateTimeOffset now, CancellationToken cancel = default)
    {
        foreach (var folder in Due(now).ToList())
            await RefreshAsync(folder, now, cancel);
    }

    private void Save()
    {
        JsonFile.Save(_path, _folders);
        Changed?.Invoke();
    }
}
