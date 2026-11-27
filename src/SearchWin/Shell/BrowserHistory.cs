using System.Text.Json;
using SearchWin.Omnibox;
using SearchWin.Store;

namespace SearchWin.Shell;

/// <summary>
/// The History page (Ctrl+Y): search://history, grouped by day, searchable, with deletion of single
/// entries or all history. (Recording itself is Phase 1: every navigation records or updates a Visit,
/// and a private tab records nothing.) Off until turned on in Settings.
/// </summary>
public sealed partial class Browser
{
    /// <summary>The most entries one answer to the History page carries.</summary>
    public const int HistoryPageLimit = 500;

    public static readonly Uri HistoryUrl = new InternalPage(InternalPageKind.History).Url;

    public bool HistoryPageEnabled => Settings.Organizing.HistoryPage;

    public void OpenHistory()
    {
        if (!HistoryPageEnabled) return;
        OpenInternalTab(HistoryUrl, "History");
    }

    /// <summary>A request from search://history. Returns the state to post back.</summary>
    public string HandleHistoryMessage(JsonElement msg)
    {
        var op = Str(msg, "op");
        var query = Str(msg, "query") ?? "";

        if (HistoryPageEnabled)
        {
            switch (op)
            {
                case "remove":
                    if (Str(msg, "key") is { Length: > 0 } key)
                        _historyStore.Remove(key);
                    break;
                case "clear":
                    _historyStore.Clear();
                    break;
            }
        }

        return HistorySnapshotJson(query);
    }

    public string HistorySnapshotJson(string query, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        var days = _historyStore.Days(query, HistoryPageLimit, now ?? DateTimeOffset.UtcNow, zone);
        var state = new
        {
            enabled = HistoryPageEnabled,
            query,
            total = _historyStore.Count,
            days = days.Select(d => new
            {
                label = d.Label,
                visits = d.Visits.Select(v => new { key = v.Key, title = v.Title, url = v.Url, time = v.Last })
            })
        };
        return JsonSerializer.Serialize(state, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    /// <summary>Settings: Clear History (no key of its own).</summary>
    public void ClearHistory() => _historyStore.Clear();
}
