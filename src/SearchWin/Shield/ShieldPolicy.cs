using SearchWin.Store;

namespace SearchWin.Shield;

/// <summary>
/// The ad blocker's state: on or off, the sites it is paused for, and the start-up gate
/// (port of upstream Shield.whenReady). No counter, badge or notification.
/// </summary>
public sealed class ShieldPolicy
{
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(1);

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Action<TimeSpan, Action> _schedule;
    private readonly List<Action> _held = [];
    private readonly object _gate = new();
    private bool _settled;

    public ShieldMatcher Matcher { get; }
    public bool Preparing { get; private set; }
    public string? Trouble { get; private set; }

    /// <summary>Raised when the on/off state or the paused sites change.</summary>
    public event Action? Changed;

    public ShieldPolicy(AppSettings settings, Action save, Action<TimeSpan, Action>? schedule = null, ShieldMatcher? matcher = null)
    {
        _settings = settings;
        _save = save;
        _schedule = schedule ?? DefaultSchedule;
        Matcher = matcher ?? ShieldMatcher.Default;
    }

    private static void DefaultSchedule(TimeSpan delay, Action action)
    {
        System.Threading.Timer? timer = null;
        timer = new System.Threading.Timer(_ =>
        {
            timer?.Dispose();
            action();
        }, null, delay, Timeout.InfiniteTimeSpan);
    }

    public bool Enabled => _settings.Shielded;
    public IReadOnlyList<string> Paused => _settings.Shield.Paused;

    public void SetEnabled(bool on)
    {
        _settings.Shielded = on;
        _save();
        Changed?.Invoke();
    }

    public static string SiteKey(string? host)
    {
        var h = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }

    public bool IsPaused(string? host)
    {
        var key = SiteKey(host);
        if (key.Length == 0) return false;
        return _settings.Shield.Paused.Any(p => key == p || key.EndsWith("." + p, StringComparison.Ordinal));
    }

    public void Pause(string host, bool off)
    {
        var key = SiteKey(host);
        if (key.Length == 0) return;
        var list = _settings.Shield.Paused;
        if (off && !list.Contains(key)) list.Add(key);
        else if (!off) list.Remove(key);
        list.Sort(StringComparer.Ordinal);
        _save();
        Changed?.Invoke();
    }

    /// <summary>
    /// True when a request should get an empty 403. Checked per request, so turning Shield off applies
    /// from the next request on. The caller never asks about the main-frame document.
    /// </summary>
    public bool ShouldBlock(Uri request, Uri? page)
    {
        if (!Enabled) return false;
        if (page is not null && IsPaused(page.Host)) return false;
        return Matcher.IsBlocked(request, page);
    }

    // ---- start-up gate ----

    public void BeginPreparing()
    {
        lock (_gate) { Preparing = true; }
    }

    public void MarkReady(string? trouble = null)
    {
        Trouble = trouble;
        lock (_gate) { Preparing = false; }
        Release();
    }

    /// <summary>
    /// Runs <paramref name="load"/> now, or, while the list is being prepared, once it is ready or one
    /// second has passed. Only the first loads of a launch wait.
    /// </summary>
    public void WhenReady(Action load)
    {
        var wait = false;
        var first = false;
        lock (_gate)
        {
            if (!_settled && Preparing && Enabled)
            {
                wait = true;
                first = _held.Count == 0;
                _held.Add(load);
            }
        }

        if (!wait)
        {
            load();
            return;
        }

        if (first) _schedule(MaxWait, Release);
    }

    private void Release()
    {
        List<Action> loads;
        lock (_gate)
        {
            _settled = true;
            loads = [.. _held];
            _held.Clear();
        }
        foreach (var l in loads) l();
    }
}
