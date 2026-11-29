using System.Globalization;

namespace SearchWin.Tabs;

/// <summary>A WebView2 process as the environment lists it: its id, its kind (the enum's name) and the addresses of the frames it hosts.</summary>
public sealed record MemoryProcessInfo(int Pid, string Kind, IReadOnlyList<string> FrameUrls);

/// <summary>A process with its private memory read.</summary>
public sealed record MemorySample(int Pid, string Kind, long Bytes, IReadOnlyList<string> FrameUrls);

/// <summary>A tab as the report sees it. A tab without a host is asleep.</summary>
public sealed record MemoryTabInfo(Guid Id, string Title, Uri? Url, bool Awake);

public sealed record MemoryKindRow(string Kind, int Count, long Bytes);

/// <summary>One tab's line. Bytes is null for an awake tab whose page process could not be matched; SharedWith counts the other tabs in its process.</summary>
public sealed record MemoryTabRow(Guid Id, string Title, long? Bytes, bool Asleep, int SharedWith);

public sealed record MemorySnapshot(long TotalBytes, int ProcessCount, IReadOnlyList<MemoryKindRow> Kinds, IReadOnlyList<MemoryTabRow> Tabs);

/// <summary>Where the numbers come from. WebView2 and the OS are behind this so the arithmetic can be tested without them.</summary>
public interface IMemorySource
{
    int OwnPid { get; }

    /// <summary>Every WebView2 process of the shared environment (empty before the first page exists).</summary>
    Task<IReadOnlyList<MemoryProcessInfo>> ListProcessesAsync();

    /// <summary>Private memory of a process, or null if it has exited or cannot be read.</summary>
    long? PrivateBytes(int pid);
}

/// <summary>
/// "SearchWin is using 382 MB in 7 processes": the app's own process plus every WebView2 process, counted as
/// private memory (what Task Manager spreads over a dozen msedgewebview2.exe lines), by kind and by tab.
/// </summary>
public static class MemoryReport
{
    public const string AppKind = "SearchWin";

    public static async Task<MemorySnapshot> CollectAsync(IMemorySource source, IReadOnlyList<MemoryTabInfo> tabs)
    {
        var listed = await source.ListProcessesAsync();
        var samples = new List<MemorySample>();
        var seen = new HashSet<int>();

        if (source.PrivateBytes(source.OwnPid) is { } own && seen.Add(source.OwnPid))
            samples.Add(new MemorySample(source.OwnPid, AppKind, own, []));

        foreach (var p in listed)
        {
            if (!seen.Add(p.Pid)) continue;
            long? bytes;
            try { bytes = source.PrivateBytes(p.Pid); }
            catch { bytes = null; }
            if (bytes is null) continue; // it exited between listing and reading
            samples.Add(new MemorySample(p.Pid, p.Kind, bytes.Value, p.FrameUrls));
        }
        return Compute(samples, tabs);
    }

    public static MemorySnapshot Compute(IReadOnlyList<MemorySample> samples, IReadOnlyList<MemoryTabInfo> tabs)
    {
        var kinds = samples
            .GroupBy(s => KindLabel(s.Kind))
            .Select(g => new MemoryKindRow(g.Key, g.Count(), g.Sum(s => s.Bytes)))
            .OrderByDescending(k => k.Bytes)
            .ToList();

        // A page process is matched to a tab by the address of a frame it hosts. Several tabs on one address
        // (or one process hosting several) share it: the memory is split evenly and the tabs say so.
        var bytes = new Dictionary<Guid, long>();
        var shared = new Dictionary<Guid, int>();
        var awake = tabs.Where(t => t.Awake && t.Url is not null).ToList();
        foreach (var s in samples.Where(s => s.Kind == "Renderer"))
        {
            var owners = awake
                .Where(t => s.FrameUrls.Any(f => SameAddress(f, t.Url!)))
                .Select(t => t.Id).Distinct().ToList();
            if (owners.Count == 0) continue;
            var share = s.Bytes / owners.Count;
            foreach (var id in owners)
            {
                bytes[id] = bytes.GetValueOrDefault(id) + share;
                shared[id] = Math.Max(shared.GetValueOrDefault(id), owners.Count - 1);
            }
        }

        var rows = tabs
            .Select(t => !t.Awake
                ? new MemoryTabRow(t.Id, t.Title, null, true, 0)
                : new MemoryTabRow(t.Id, t.Title, bytes.TryGetValue(t.Id, out var b) ? b : null, false, shared.GetValueOrDefault(t.Id)))
            .OrderBy(r => r.Asleep)
            .ThenByDescending(r => r.Bytes ?? -1)
            .ToList();

        return new MemorySnapshot(samples.Sum(s => s.Bytes), samples.Count, kinds, rows);
    }

    public static string KindLabel(string kind) => kind switch
    {
        AppKind => "SearchWin app",
        "Browser" => "Browser",
        "Renderer" => "Pages",
        "Gpu" => "Graphics (GPU)",
        "Utility" => "Utility",
        "SandboxHelper" => "Sandbox helper",
        "PpapiPlugin" or "PpapiBroker" => "Plugin",
        _ => "Other",
    };

    /// <summary>The same page, ignoring a fragment, a trailing slash and case.</summary>
    public static bool SameAddress(string frame, Uri tab)
    {
        if (!Uri.TryCreate(frame, UriKind.Absolute, out var f)) return false;
        static string Key(Uri u) => u.GetLeftPart(UriPartial.Query).TrimEnd('/').ToLowerInvariant();
        return Key(f) == Key(tab);
    }

    public static string FormatBytes(long bytes)
    {
        const double mb = 1024.0 * 1024.0;
        var inv = CultureInfo.InvariantCulture;
        if (bytes >= 1024L * 1024 * 1024)
            return (bytes / (mb * 1024)).ToString("0.0", inv) + " GB";
        return Math.Round(bytes / mb).ToString("0", inv) + " MB";
    }

    public static string Summary(MemorySnapshot s) =>
        $"SearchWin is using {FormatBytes(s.TotalBytes)} in {s.ProcessCount} process{(s.ProcessCount == 1 ? "" : "es")}";

    public static string TabText(MemoryTabRow r)
    {
        if (r.Asleep) return "asleep";
        if (r.Bytes is null) return "not counted yet";
        var text = FormatBytes(r.Bytes.Value);
        return r.SharedWith > 0 ? $"{text} (shared with {r.SharedWith} other tab{(r.SharedWith == 1 ? "" : "s")})" : text;
    }

    /// <summary>What the Settings page shows, as plain data for its JSON.</summary>
    public static object PageData(MemorySnapshot s) => new
    {
        summary = Summary(s),
        kinds = s.Kinds.Select(k => new { title = k.Kind + (k.Count > 1 ? $" ({k.Count})" : ""), text = FormatBytes(k.Bytes) }).ToList(),
        tabs = s.Tabs.Select(t => new { title = t.Title, text = TabText(t) }).ToList(),
    };
}
