namespace SearchWin.Tabs;

/// <summary>
/// How soon tabs sleep, as chosen in Settings (upstream SleepPace).
/// </summary>
public enum SleepPace
{
    Later,
    Normal,
    Sooner
}

public static class SleepPolicy
{
    /// <summary>When windows reports memory is short the wait never exceeds this.</summary>
    public static readonly TimeSpan LowMemoryWait = TimeSpan.FromMinutes(5);

    /// <summary>Away this long, a tab sleeps.</summary>
    public static TimeSpan Wait(SleepPace pace)
    {
#if DEBUG
        // Debug builds only: SEARCHWIN_SLEEP_SECONDS shortens the wait so sleep can be watched by hand.
        if (int.TryParse(Environment.GetEnvironmentVariable("SEARCHWIN_SLEEP_SECONDS"), out var debugSeconds) && debugSeconds > 0)
            return TimeSpan.FromSeconds(debugSeconds);
#endif
        return WaitFor(pace);
    }

    private static TimeSpan WaitFor(SleepPace pace) => pace switch
    {
        SleepPace.Later => TimeSpan.FromHours(2),
        SleepPace.Sooner => TimeSpan.FromMinutes(10),
        _ => TimeSpan.FromMinutes(30)
    };

    public static TimeSpan Wait(SleepPace pace, bool lowMemory)
    {
        var wait = Wait(pace);
        return lowMemory && wait > LowMemoryWait ? LowMemoryWait : wait;
    }

    /// <summary>The first stage (TrySuspendAsync) starts at a third of the wait.</summary>
    public static TimeSpan SuspendAfter(TimeSpan wait) => wait / 3;

    public static string Detail(SleepPace pace) => pace switch
    {
        SleepPace.Later => "After two hours away.",
        SleepPace.Sooner => "After ten minutes away.",
        _ => "After half an hour away."
    };
}

/// <summary>
/// The tabs that never sleep, because waking them couldn't give back what they were doing.
/// </summary>
public static class SleepGuard
{
    /// <summary>Why the tab has to stay awake, or null when nothing keeps it.</summary>
    public static string? Reason(Tab tab, bool isVisible)
    {
        if (isVisible) return "on screen";
        if (tab.IsPinned) return "pinned";
        if (tab.Host is null) return "no page";
        if (tab.IsBlank) return "blank";
        if (tab.IsAudible) return "playing sound";
        if (tab.InCall) return "on a call";
        if (tab.IsDownloading) return "downloading";
        if (tab.HasUnsentText) return "holding something typed";
        return null;
    }
}

/// <summary>
/// Puts idle tabs to sleep in two stages: TrySuspendAsync first, then, at the full wait, a picture
/// (CapturePreviewAsync) and the WebView2 is disposed. The clock is injectable.
/// </summary>
public sealed class SleepManager
{
    private readonly Func<IReadOnlyList<Tab>> _tabs;
    private readonly Func<Guid?> _activeId;
    private readonly Func<SleepPace> _pace;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<IReadOnlyCollection<Guid>>? _alsoVisible;

    public bool LowMemory { get; set; }

    /// <param name="alsoVisible">Other tabs on screen with the active one (the panes of a split).</param>
    public SleepManager(Func<IReadOnlyList<Tab>> tabs, Func<Guid?> activeId, Func<SleepPace> pace,
        Func<DateTimeOffset>? clock = null, Func<IReadOnlyCollection<Guid>>? alsoVisible = null)
    {
        _tabs = tabs;
        _activeId = activeId;
        _pace = pace;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _alsoVisible = alsoVisible;
    }

    private bool IsVisible(Tab tab) =>
        tab.Id == _activeId() || (_alsoVisible?.Invoke().Contains(tab.Id) ?? false);

    public TimeSpan CurrentWait => SleepPolicy.Wait(_pace(), LowMemory);

    /// <summary>How often to look: a quarter of the wait, between 5 and 60 seconds.</summary>
    public TimeSpan TickEvery => TimeSpan.FromSeconds(Math.Min(60, Math.Max(5, CurrentWait.TotalSeconds / 4)));

    /// <summary>Looks at every awake tab once. Returns how many went fully to sleep.</summary>
    public async Task<int> TickAsync()
    {
        var slept = 0;
        var wait = CurrentWait;
        var suspendAt = SleepPolicy.SuspendAfter(wait);
        var now = _clock();

        var idle = _tabs()
            .Where(t => t.Host is not null && SleepGuard.Reason(t, IsVisible(t)) is null)
            .OrderBy(t => t.Touched)
            .ToList();

        foreach (var tab in idle)
        {
            var away = now - tab.Touched;
            if (away >= wait)
            {
                if (await SleepAsync(tab, wait)) slept++;
            }
            else if (away >= suspendAt && !tab.IsSuspended && tab.Host is { } host)
            {
                await host.SuspendAsync();
                tab.IsSuspended = true;
                tab.Host?.SetBackground(true);
            }
        }

        return slept;
    }

    /// <summary>
    /// Asks again at each step, since each takes a moment and the tab may have been used meanwhile.
    /// </summary>
    public async Task<bool> SleepAsync(Tab tab, TimeSpan? wait = null)
    {
        var limit = wait ?? CurrentWait;
        var host = tab.Host;
        if (host is null || SleepGuard.Reason(tab, IsVisible(tab)) is not null) return false;
        var touched = tab.Touched;

        if (!tab.IsSuspended)
        {
            await host.SuspendAsync();
            tab.IsSuspended = true;
        }

        // A suspended page cannot be pictured: wake it for the shot.
        host.Resume();
        var picture = await WithTimeout(host.CapturePreviewAsync(), TimeSpan.FromSeconds(3));
        double? x = null, y = null;
        var scrollJson = await WithTimeout(host.RunScriptAsync("JSON.stringify([window.scrollX, window.scrollY])"), TimeSpan.FromSeconds(2));
        if (TryParseScroll(scrollJson, out var sx, out var sy)) { x = sx; y = sy; }

        if (tab.Host != host || tab.Touched != touched ||
            SleepGuard.Reason(tab, IsVisible(tab)) is not null ||
            _clock() - tab.Touched < limit)
        {
            if (tab.Host == host && tab.IsSuspended)
                await host.SuspendAsync();
            return false;
        }

        // Keep what Back and Forward had; WebView2 can't hand a history to the next controller.
        if (tab.Url is { } current)
        {
            if (tab.SleptHistory.Count == 0)
            {
                tab.SleptHistory = [current];
                tab.SleptHistoryIndex = 0;
            }
        }

        tab.Sleep(picture, x is null ? null : (x.Value, y!.Value), _clock());
        return true;
    }

    private static async Task<T?> WithTimeout<T>(Task<T> task, TimeSpan limit)
    {
        try
        {
            var done = await Task.WhenAny(task, Task.Delay(limit));
            return done == task ? await task : default;
        }
        catch
        {
            return default;
        }
    }

    private static bool TryParseScroll(string? json, out double x, out double y)
    {
        x = y = 0;
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var el = doc.RootElement;
            if (el.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                using var inner = System.Text.Json.JsonDocument.Parse(el.GetString() ?? "[]");
                el = inner.RootElement.Clone();
            }
            if (el.ValueKind != System.Text.Json.JsonValueKind.Array || el.GetArrayLength() < 2) return false;
            x = el[0].GetDouble();
            y = el[1].GetDouble();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
