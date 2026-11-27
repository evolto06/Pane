using System.IO;
using System.Text;
using System.Text.Json;
using SearchWin.Omnibox;

namespace SearchWin.Store;

public enum SuggestionKind
{
    Open,
    Visited,
    Bookmark,
    Known,
    Search,
    Suggested,
    Searched,
    Command
}

public sealed record Suggestion(
    string Key,
    string Title,
    Uri Url,
    SuggestionKind Kind,
    Guid? TabId = null,
    bool Pinned = false)
{
    public bool IsPlace => Kind is SuggestionKind.Open
        or SuggestionKind.Visited
        or SuggestionKind.Bookmark
        or SuggestionKind.Known
        or SuggestionKind.Searched;

    public string IdentityKey => Kind switch
    {
        SuggestionKind.Command => "command " + Key,
        SuggestionKind.Suggested => "suggested " + Key,
        SuggestionKind.Visited => HistoryStore.Identity(Url),
        SuggestionKind.Bookmark => HistoryStore.Identity(Url),
        SuggestionKind.Searched => "searched " + HistoryStore.Identity(Url),
        _ => Key
    };
}

/// <summary>
/// SPEC §3 Visit = { url, key, title, count, last }.
/// </summary>
public sealed record HistoryDay(string Label, DateOnly Day, IReadOnlyList<VisitRecord> Visits);

public sealed class VisitRecord
{
    public string Url { get; set; } = "";
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public int Count { get; set; }
    public DateTimeOffset Last { get; set; }
}

/// <summary>
/// History persistence and fuzzy address/title suggestions, ported from upstream History.swift.
/// </summary>
public sealed class HistoryStore : IDisposable
{
    /// <summary>Places kept in the file. (Upstream keeps 2,000; History is a page here, so it keeps more.)</summary>
    public const int Cap = 50_000;
    private const int SaveDelayMs = 1500;
    private const int MostVisits = 1_000_000_000;
    private const double FadingSeconds = 30.0 * 86_400.0;
    private static readonly double KnownWeight = Math.Log(1.5);

    private sealed record PageText(
        string Address,
        string Searchable,
        string Host,
        bool Homepage,
        string Findable,
        List<string> Trail,
        double Weight);

    private readonly string _filePath;
    private readonly DateTimeOffset _epoch = DateTimeOffset.UtcNow;
    private readonly Dictionary<string, VisitRecord> _visits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PageText> _pageText = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _weights = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visitedHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly Timer _saveTimer;
    private Task? _loading;
    private bool _indexed;
    private bool _dirty;
    private bool _disposed;

    /// <summary>
    /// Opens history. With <paramref name="deferLoad"/> the file is read on a pool thread, so opening
    /// never holds the caller (the UI thread); anything that needs the visits waits for the read.
    /// </summary>
    public HistoryStore(string? rootFolder = null, string fileName = "history.json", bool deferLoad = false)
    {
        var root = rootFolder ?? StorePaths.DefaultRootFolder();
        _filePath = StorePaths.FilePath(root, fileName);
        _saveTimer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        if (deferLoad)
            _loading = Task.Factory.StartNew(Load, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        else
            Load();
    }

    /// <summary>Completes when the file has been read (already complete unless opened with deferLoad).</summary>
    public Task Loaded => _loading ?? Task.CompletedTask;

    /// <summary>Id of the thread the file was read on, for the check that it is not the caller's.</summary>
    public int LoadedOnThread { get; private set; }

    private void EnsureLoaded()
    {
        var task = _loading;
        if (task is { IsCompleted: false })
            task.GetAwaiter().GetResult();
    }

    /// <summary>Builds the suggestion index in the background so the first keystroke does not wait for it.</summary>
    public Task WarmIndexAsync() => Task.Run(EnsureIndex);

    private void EnsureIndex()
    {
        EnsureLoaded();
        lock (_gate)
        {
            if (_indexed) return;
            _pageText.Clear();
            _weights.Clear();
            _visitedHosts.Clear();
            foreach (var visit in _visits.Values)
            {
                if (Uri.TryCreate(visit.Url, UriKind.Absolute, out var uri))
                    Remember(visit, uri);
            }
            _indexed = true;
        }
    }

    public int Count
    {
        get
        {
            EnsureLoaded();
            lock (_gate) return _visits.Count;
        }
    }

    public static string Identity(Uri url)
    {
        if (!url.IsAbsoluteUri)
            return Address.Format(url);

        if (!string.Equals(url.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(url.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return Address.Format(url);
        }

        var builder = new UriBuilder(url)
        {
            Scheme = url.Scheme.ToLowerInvariant(),
            Host = url.Host.ToLowerInvariant(),
            UserName = "",
            Password = "",
            Fragment = ""
        };
        if (string.IsNullOrEmpty(builder.Path))
            builder.Path = "/";

        return builder.Uri.AbsoluteUri;
    }

    public static string Stripped(string address)
    {
        var text = address.Trim().ToLowerInvariant();
        if (text.StartsWith("https://", StringComparison.Ordinal))
            text = text[8..];
        else if (text.StartsWith("http://", StringComparison.Ordinal))
            text = text[7..];

        if (text.StartsWith("www.", StringComparison.Ordinal))
            text = text[4..];

        return text;
    }

    public void RecordVisit(Uri url, string title = "", DateTimeOffset? at = null, bool persist = true)
    {
        EnsureLoaded();
        lock (_gate) RecordVisitLocked(url, title, at);
        if (persist)
            ScheduleSave();
    }

    /// <summary>
    /// A visit brought over from another browser. An address that is already here is left as it is (so
    /// running an import twice changes nothing); a new one is added with the count and time it had. Returns
    /// whether anything was added.
    /// </summary>
    public bool ImportVisit(Uri url, string title, DateTimeOffset last, int count, bool persist = true)
    {
        EnsureLoaded();
        var added = false;
        lock (_gate)
        {
            if (url.Scheme.ToLowerInvariant() is not ("http" or "https")) return false;
            var clean = StripCredentials(url);
            var key = Identity(clean);
            if (!_visits.ContainsKey(key))
            {
                var visit = new VisitRecord
                {
                    Url = Address.Format(clean), Key = key, Title = title,
                    Count = Math.Clamp(count, 1, MostVisits), Last = last
                };
                _visits[key] = visit;
                if (_indexed) Remember(visit, clean);
                added = true;
            }
        }
        if (added && persist) ScheduleSave();
        return added;
    }

    private void RecordVisitLocked(Uri url, string title, DateTimeOffset? at)
    {
        var scheme = url.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https"))
            return;

        var clean = StripCredentials(url);
        var key = Identity(clean);
        var when = at ?? DateTimeOffset.UtcNow;

        if (_visits.TryGetValue(key, out var existing))
        {
            existing.Count = Math.Min(MostVisits, existing.Count + 1);
            existing.Last = when > existing.Last ? when : existing.Last;
            if (!string.IsNullOrWhiteSpace(title))
                existing.Title = title;
            existing.Url = Address.Format(clean);
            if (_indexed) Remember(existing, clean);
        }
        else
        {
            var visit = new VisitRecord
            {
                Url = Address.Format(clean),
                Key = key,
                Title = title,
                Count = 1,
                Last = when
            };
            _visits[key] = visit;
            if (_indexed) Remember(visit, clean);
        }
    }

    public void Retitle(Uri url, string title, bool persist = true)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;

        EnsureLoaded();
        lock (_gate)
        {
            var key = Identity(url);
            if (!_visits.TryGetValue(key, out var visit) || visit.Title == title)
                return;

            visit.Title = title;
            if (_indexed) Remember(visit, url);
        }
        if (persist)
            ScheduleSave();
    }

    public IReadOnlyList<Suggestion> Suggestions(string typed, int limit = 6)
    {
        EnsureIndex();
        lock (_gate)
            return SuggestionsLocked(typed, limit);
    }

    private IReadOnlyList<Suggestion> SuggestionsLocked(string typed, int limit)
    {
        var needle = Stripped(typed);
        if (string.IsNullOrEmpty(needle))
            return [];

        var needleBytes = Encoding.UTF8.GetBytes(needle);
        var words = needle
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Encoding.UTF8.GetBytes(w))
            .ToList();

        var fade = Math.Exp(-(DateTimeOffset.UtcNow - _epoch).TotalSeconds / FadingSeconds);
        var best = new List<(Suggestion Suggestion, double Score)>();

        bool Ahead(double score, string key, (Suggestion Suggestion, double Score) other) =>
            score == other.Score
                ? Encoding.UTF8.GetByteCount(key) < Encoding.UTF8.GetByteCount(other.Suggestion.Key)
                : score > other.Score;

        void Offer(string key, double score, Func<Suggestion?> make)
        {
            if (best.Count == limit && !Ahead(score, key, best[^1]))
                return;

            var made = make();
            if (made is null) return;

            var insertAt = best.FindIndex(x => Ahead(score, key, x));
            if (insertAt < 0) insertAt = best.Count;
            best.Insert(insertAt, (made, score));
            if (best.Count > limit)
                best.RemoveAt(best.Count - 1);
        }

        foreach (var (key, text) in _pageText)
        {
            if (!Holds(words, text.Findable)) continue;
            var fit = Fit(needleBytes, words, text.Searchable, text.Findable);
            if (fit is null) continue;
            if (!_visits.TryGetValue(key, out var visit)) continue;
            if (!Uri.TryCreate(visit.Url, UriKind.Absolute, out var uri)) continue;

            var pop = text.Trail.Count > 0 && _weights.TryGetValue(text.Trail[^1], out var w)
                ? Math.Max(0.0, w * fade)
                : 0.0;
            Offer(text.Address, fit.Value * Math.Log(2.0 + pop),
                () => new Suggestion(text.Address, visit.Title, uri, SuggestionKind.Visited));
        }

        // Typo forgiveness fallback when fewer than limit results and >= 3 chars
        if (best.Count < limit && needle.Length >= 3)
        {
            var existingUrls = best.Select(b => Identity(b.Suggestion.Url)).ToHashSet(StringComparer.Ordinal);
            foreach (var (key, text) in _pageText)
            {
                if (!_visits.TryGetValue(key, out var visit)) continue;
                if (!Uri.TryCreate(visit.Url, UriKind.Absolute, out var uri)) continue;
                if (existingUrls.Contains(Identity(uri))) continue;
                if (Fuzzy.Match(words, text.Findable) != 0) continue;

                var pop = text.Trail.Count > 0 && _weights.TryGetValue(text.Trail[^1], out var w)
                    ? Math.Max(0.0, w * fade)
                    : 0.0;
                Offer(text.Address, Math.Log(2.0 + pop),
                    () => new Suggestion(text.Address, visit.Title, uri, SuggestionKind.Visited));
            }
        }

        return best.Select(x => x.Suggestion).ToList();
    }

    public string? Completion(string typed, IReadOnlyList<Suggestion> options)
    {
        if (string.IsNullOrEmpty(typed))
            return null;

        var single = typed.Length == 1;
        if (single && options.Count > 0 && options[0].Kind != SuggestionKind.Visited)
            return null;

        var slice = single ? options.Take(1) : options;
        foreach (var option in slice)
        {
            foreach (var (key, target) in EndingsOf(option))
            {
                if (key.Length < typed.Length) continue;
                if (single && (key.Contains('/') || key.Contains('?') || key.Contains('#'))) continue;
                if (!key.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) continue;

                var rest = key[typed.Length..];
                if (string.IsNullOrEmpty(rest)) continue;

                var completed = Address.UrlFrom(typed + rest);
                if (completed is not null && Identity(completed) == target)
                    return rest;
            }
        }
        return null;
    }

    public void Clear()
    {
        EnsureLoaded();
        lock (_gate)
        {
            _visits.Clear();
            _pageText.Clear();
            _weights.Clear();
            _visitedHosts.Clear();
            _indexed = true;
        }
        Save();
    }

    /// <summary>Takes one place out of history; false if it was not there.</summary>
    public bool Remove(string key)
    {
        EnsureLoaded();
        bool removed;
        lock (_gate)
        {
            removed = _visits.Remove(key);
            if (removed) _indexed = false; // the index is rebuilt from what is left
        }
        if (removed) ScheduleSave();
        return removed;
    }

    /// <summary>Every place, newest first, optionally only those whose title or address hold every word.</summary>
    public IReadOnlyList<VisitRecord> Entries(string? query = null, int limit = int.MaxValue)
    {
        EnsureLoaded();
        var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.ToLowerInvariant()).ToArray();
        lock (_gate)
        {
            IEnumerable<VisitRecord> all = _visits.Values;
            if (words.Length > 0)
            {
                all = all.Where(v =>
                {
                    var text = (v.Title + " " + v.Url).ToLowerInvariant();
                    return words.All(w => text.Contains(w, StringComparison.Ordinal));
                });
            }
            return all.OrderByDescending(v => v.Last).Take(limit).ToList();
        }
    }

    /// <summary>Entries grouped by local calendar day, newest day first ("Today", "Yesterday", then the date).</summary>
    public IReadOnlyList<HistoryDay> Days(string? query, int limit, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return Entries(query, limit)
            .GroupBy(v => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(v.Last, zone).DateTime))
            .OrderByDescending(g => g.Key)
            .Select(g => new HistoryDay(
                g.Key == today ? "Today" : g.Key == today.AddDays(-1) ? "Yesterday"
                    : g.Key.ToString("dddd, d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
                g.Key,
                g.ToList()))
            .ToList();
    }

    private void ScheduleSave()
    {
        if (_disposed) return;
        _dirty = true;
        _saveTimer.Change(SaveDelayMs, Timeout.Infinite);
    }

    /// <summary>Writes history now if anything changed since it was last written.</summary>
    public void Flush()
    {
        if (!_dirty) return;
        Save();
    }

    public void Save()
    {
        EnsureLoaded();
        List<VisitRecord> list;
        lock (_gate)
        {
            _dirty = false;
            var now = DateTimeOffset.UtcNow;
            list = _visits.Values
                .OrderByDescending(v => v.Count * Math.Exp(-Math.Max(0, (now - v.Last).TotalDays) / 30.0))
                .Take(Cap)
                .ToList();
        }
        AtomicFile.WriteJson(_filePath, list, StorePaths.CompactJsonOptions);
    }

    public void Dispose()
    {
        if (_disposed) return;
        try { Flush(); } catch { }
        _disposed = true;
        _saveTimer.Dispose();
    }

    /// <summary>
    /// A fast read of the file's five fields with Utf8JsonReader (about 20% quicker than the general serializer);
    /// null for anything unexpected, which then goes through the general serializer.
    /// </summary>
    private static List<VisitRecord>? ReadVisits(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return null;

            var list = new List<VisitRecord>(Math.Max(16, utf8.Length / 120));
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray) return list;
                if (reader.TokenType != JsonTokenType.StartObject) return null;

                var visit = new VisitRecord();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) return null;
                    var isUrl = reader.ValueTextEquals("url"u8);
                    var isKey = !isUrl && reader.ValueTextEquals("key"u8);
                    var isTitle = !isUrl && !isKey && reader.ValueTextEquals("title"u8);
                    var isCount = !isUrl && !isKey && !isTitle && reader.ValueTextEquals("count"u8);
                    var isLast = !isUrl && !isKey && !isTitle && !isCount && reader.ValueTextEquals("last"u8);
                    if (!reader.Read()) return null;

                    if (isUrl) visit.Url = reader.GetString() ?? "";
                    else if (isKey) visit.Key = reader.GetString() ?? "";
                    else if (isTitle) visit.Title = reader.GetString() ?? "";
                    else if (isCount) visit.Count = reader.TryGetInt32(out var n) ? n : MostVisits;
                    else if (isLast) visit.Last = reader.GetDateTimeOffset();
                    else reader.Skip();
                }
                list.Add(visit);
            }
            return null; // ended before the closing bracket
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Load()
    {
        LoadedOnThread = Environment.CurrentManagedThreadId;
        if (!File.Exists(_filePath))
            return;

        try
        {
            var bytes = File.ReadAllBytes(_filePath);
            var list = ReadVisits(bytes) ?? JsonSerializer.Deserialize<List<VisitRecord>>(bytes, StorePaths.JsonOptions);
            if (list is null) return;

            lock (_gate)
            {
                foreach (var visit in list)
                {
                    visit.Count = Math.Clamp(visit.Count, 0, MostVisits);
                    if (string.IsNullOrEmpty(visit.Url)) continue;

                    // Written by this app, so already clean: only an odd line takes the slow, careful path.
                    if (string.IsNullOrEmpty(visit.Key) || visit.Url.Contains('@'))
                    {
                        if (!Uri.TryCreate(visit.Url, UriKind.Absolute, out var uri))
                            continue;
                        var clean = StripCredentials(uri);
                        visit.Url = Address.Format(clean);
                        visit.Key = Identity(clean);
                    }
                    _visits[visit.Key] = visit;
                }
                _indexed = false;
            }
        }
        catch
        {
            StorePaths.Quarantine(_filePath);
        }
    }

    private void Remember(VisitRecord visit, Uri url)
    {
        var text = BuildPageText(url, visit.Title);
        var weight = visit.Count * Math.Exp((visit.Last - _epoch).TotalSeconds / FadingSeconds);
        text = text with { Weight = weight };

        if (_pageText.TryGetValue(visit.Key, out var old))
            Credit(old, -old.Weight);

        Credit(text, weight);
        _pageText[visit.Key] = text;
        if (!string.IsNullOrEmpty(text.Host))
            _visitedHosts.Add(text.Host);
    }

    private void Credit(PageText text, double delta)
    {
        foreach (var prefix in text.Trail)
        {
            _weights[prefix] = (_weights.TryGetValue(prefix, out var cur) ? cur : 0.0) + delta;
        }
    }

    private static PageText BuildPageText(Uri url, string title)
    {
        var builder = new UriBuilder(url) { Fragment = "" };
        var shown = builder.Uri;
        var address = Address.Editable(shown);
        var searchable = Stripped(address);
        var host = shown.Host.ToLowerInvariant();
        var bareHost = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        var path = shown.AbsolutePath;
        var homepage = string.IsNullOrEmpty(path) || path == "/";
        var findable = title.ToLowerInvariant() + " " + searchable;
        return new PageText(address, searchable, bareHost, homepage, findable, BuildTrail(searchable), 0.0);
    }

    private static List<string> BuildTrail(string searchable)
    {
        var own = searchable.EndsWith('/') ? searchable[..^1] : searchable;
        var qIdx = own.IndexOfAny(['?', '#']);
        var path = qIdx >= 0 ? own[..qIdx] : own;
        var trail = new List<string>();
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '/')
                trail.Add(path[..i]);
        }
        if (path.Length < own.Length)
            trail.Add(path);
        trail.Add(own);
        return trail;
    }

    private static bool Holds(List<byte[]> words, string findable)
    {
        var bytes = Encoding.UTF8.GetBytes(findable);
        foreach (var word in words)
        {
            if (!Fuzzy.Contains(bytes, word))
                return false;
        }
        return true;
    }

    private static double? Fit(byte[] needle, List<byte[]> words, string address, string findable)
    {
        var addrBytes = Encoding.UTF8.GetBytes(address);
        if (addrBytes.AsSpan().StartsWith(needle))
            return 4.0;

        var end = address.IndexOfAny(['/', '?', '#']);
        var hostSpan = end >= 0 ? addrBytes.AsSpan(0, end) : addrBytes.AsSpan();
        if (Fuzzy.StartsWord(needle, hostSpan))
            return 3.0;

        if (needle.Length < 3)
            return null;

        var findBytes = Encoding.UTF8.GetBytes(findable);
        return words.All(w => Fuzzy.StartsWord(w, findBytes)) ? 2.0 : 1.0;
    }

    private static IEnumerable<(string Key, string Target)> EndingsOf(Suggestion option)
    {
        yield return (option.Key, Identity(option.Url));
        if (option.Key.StartsWith("www.", StringComparison.OrdinalIgnoreCase) &&
            option.Url.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            var builder = new UriBuilder(option.Url) { Host = option.Url.Host[4..] };
            yield return (option.Key[4..], Identity(builder.Uri));
        }
    }

    private static Uri StripCredentials(Uri url)
    {
        if (string.IsNullOrEmpty(url.UserInfo))
            return url;
        var builder = new UriBuilder(url) { UserName = "", Password = "" };
        return builder.Uri;
    }
}
