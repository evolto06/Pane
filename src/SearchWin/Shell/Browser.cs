using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using SearchWin.Curtain;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Shield;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

public sealed record ClosedTabGhost(
    Uri Url,
    string Title,
    int Index,
    string? Name,
    bool Muted);

/// <summary>
/// Central browser state: tabs, lazy host creation, omnibox suggestions,
/// pins, session persistence, reopen stack, and find-on-page state.
/// </summary>
public sealed partial class Browser : ObservableObject, IDisposable
{
    public const int MaxClosedTabHistory = 20;

    private readonly ITabHostFactory _hostFactory;
    private readonly SessionStore _sessionStore;
    private readonly PinsStore _pinsStore;
    private readonly SettingsStore _settingsStore;
    private readonly HistoryStore _historyStore;
    private readonly HttpMessageHandler? _networkHandler;
    private readonly FaviconCache _faviconCache;
    private readonly Timer _debounceTimer;
    private readonly object _sessionGate = new();
    private readonly Stack<ClosedTabGhost> _closedStack = new();
    private bool _disposed;
    private bool _restoring;

    public ObservableCollection<Tab> Tabs { get; } = [];
    public FaviconCache Favicons => _faviconCache;

    /// <summary>
    /// Runs an action on the UI thread. The debounce timer fires on a pool thread but the session is
    /// built from <see cref="Tabs"/>, so the window supplies this. With none set (tests) it runs inline.
    /// </summary>
    public Action<Action>? UiPost { get; set; }
    public HistoryStore History => _historyStore;
    public AppSettings Settings => _settingsStore.Current;
    public ShieldPolicy Blocker { get; }
    public CurtainStore Veils { get; }
    public SleepManager Sleeper { get; }
    public int CreatedHostCount => _hostFactory.CreatedCount;
    public int AwakeTabCount => Tabs.Count(t => t.IsAwake);
    public int ClosedTabCount => _closedStack.Count;

    /// <summary>
    /// Debounce interval for session writes (kept under 1 s per Phase 1.9).
    /// </summary>
    public int SessionDebounceMs { get; init; } = 250;

    [ObservableProperty]
    private Tab? _activeTab;

    [ObservableProperty]
    private Guid? _activeTabId;

    [ObservableProperty]
    private bool _isSidebar = true;

    [ObservableProperty]
    private double _columnWidth = Metrics.ColumnDefaultWidth;

    [ObservableProperty]
    private bool _isFolded;

    [ObservableProperty]
    private AppearanceMode _appearance = AppearanceMode.System;

    // Omnibox state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFieldVisible))]
    private bool _isOmniboxOpen;

    [ObservableProperty]
    private bool _isSwitcherMode;

    [ObservableProperty]
    private string _typedText = "";

    [ObservableProperty]
    private string? _ending;

    [ObservableProperty]
    private int? _pickedIndex;

    [ObservableProperty]
    private int _refusals;

    [ObservableProperty]
    private int _focusRequest;

    public ObservableCollection<Suggestion> Offers { get; } = [];

    // Find bar state
    [ObservableProperty]
    private bool _isFindOpen;

    [ObservableProperty]
    private string _findQuery = "";

    [ObservableProperty]
    private string _findStatus = "";

    // Events for the UI shell
    public event Action<string>? CopyTextRequested;
    public event Func<string?>? PasteTextRequested;
    public event Action? RequestCloseWindow;
    public event Action? AppearanceChanged;
    public event Action? FindFocusRequested;

    public bool IsFieldVisible => IsOmniboxOpen || (ActiveTab?.IsBlank ?? true);

    public Browser(
        ITabHostFactory hostFactory,
        string? storeRoot = null,
        HttpMessageHandler? networkHandler = null,
        Func<DateTimeOffset>? clock = null)
    {
        _hostFactory = hostFactory;
        _networkHandler = networkHandler;
        var root = storeRoot ?? StorePaths.DefaultRootFolder();
        _settingsStore = new SettingsStore(root);
        _sessionStore = new SessionStore(root);
        _pinsStore = new PinsStore(root);
        _historyStore = new HistoryStore(root);

        _isSidebar = _settingsStore.Current.Sidebar;
        _columnWidth = Math.Clamp(_settingsStore.Current.ColumnWidth, Metrics.ColumnMinWidth, Metrics.ColumnMaxWidth);
        _isFolded = _settingsStore.Current.SidebarFolded;
        _appearance = _settingsStore.Current.Appearance;

        Blocker = new ShieldPolicy(_settingsStore.Current, _settingsStore.Save);
        Veils = new CurtainStore(root);
        Sleeper = new SleepManager(() => Tabs.ToList(), () => ActiveTabId, () => Settings.TabSleep, clock);
        Blocker.Changed += RefreshAllPageScripts;
        Veils.Changed += OnVeilsChanged;
        PrepareShield();

        _faviconCache = new FaviconCache(root);
        _debounceTimer = new Timer(_ => FlushOnUiThread(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>
    /// Restores the last session (tabs + pins). Only the selected tab creates a WebView2 host.
    /// </summary>
    public void RestoreSession()
    {
        _restoring = true;
        try
        {
            var saved = _sessionStore.Read(SessionStore.FirstSpaceId);
            var pinsData = _pinsStore.Read();
            var spacePins = pinsData.BySpace.GetValueOrDefault(SessionStore.FirstSpaceId) ?? [];

            Tabs.Clear();
            var bySavedIndex = new Dictionary<int, Tab>();

            for (var i = 0; i < saved.Tabs.Count; i++)
            {
                var entry = saved.Tabs[i];
                if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var savedUri) ||
                    string.Equals(entry.Url, "about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Uri? homeUri = null;
                if (!string.IsNullOrWhiteSpace(entry.Home) && Uri.TryCreate(entry.Home, UriKind.Absolute, out var parsedHome))
                    homeUri = parsedHome;

                var tab = new Tab
                {
                    PinLetter = entry.Pin,
                    PinId = entry.Pin is null ? null : entry.PinId,
                    Home = homeUri ?? (entry.Pin is not null ? savedUri : null),
                    Muted = entry.Muted,
                    GroupId = entry.GroupId
                };
                tab.Restore(savedUri, entry.Title, entry.Name);
                tab.Favicon = _faviconCache.Lookup(savedUri.Host)?.AbsoluteUri;
                if (entry.Pin is not null)
                    tab.PinTitle = entry.Title;
                if (entry.Touched is { } touched)
                    tab.Touch(touched > DateTimeOffset.UtcNow ? DateTimeOffset.UtcNow : touched);

                Tabs.Add(tab);
                bySavedIndex[i] = tab;
            }

            // Reconcile any pins from pins.json missing from session.json
            foreach (var pinDef in spacePins)
            {
                var existing = Tabs.FirstOrDefault(t => t.PinId == pinDef.Id)
                    ?? Tabs.FirstOrDefault(t => t.IsPinned && t.PinId is null && t.PinLetter == pinDef.Letter);
                if (existing is not null)
                {
                    existing.PinId = pinDef.Id;
                    existing.PinLetter = pinDef.Letter;
                    existing.Name = pinDef.Name;
                    existing.PinTitle = pinDef.Title;
                    if (Uri.TryCreate(pinDef.Home, UriKind.Absolute, out var pinHome))
                        existing.Home = pinHome;
                }
                else if (Uri.TryCreate(pinDef.Home, UriKind.Absolute, out var pinHome))
                {
                    var pinTab = new Tab
                    {
                        PinLetter = pinDef.Letter,
                        PinId = pinDef.Id,
                        Home = pinHome,
                        PinTitle = pinDef.Title
                    };
                    pinTab.Restore(pinHome, pinDef.Title, pinDef.Name);
                    pinTab.Favicon = _faviconCache.Lookup(pinHome.Host)?.AbsoluteUri;
                    Tabs.Insert(Tabs.Count(t => t.IsPinned), pinTab);
                }
            }

            if (Tabs.Count == 0)
            {
                var blank = new Tab();
                Tabs.Add(blank);
                Select(blank, writeSession: false);
                return;
            }

            Tab? front = null;
            if (saved.Active >= 0 && bySavedIndex.TryGetValue(saved.Active, out var activeByIndex))
            {
                front = activeByIndex;
            }
            front ??= Tabs.FirstOrDefault(t => !t.IsPinned) ?? Tabs[0];

            Select(front, writeSession: false);
        }
        finally
        {
            _restoring = false;
        }
    }

    public void Select(Tab tab, bool writeSession = true)
    {
        if (!Tabs.Contains(tab))
            return;

        if (ActiveTab is not null && ActiveTab.Id != tab.Id)
        {
            ActiveTab.Touch();
            ActiveTab.Host?.SetBackground(true);
        }

        ActiveTab = tab;
        ActiveTabId = tab.Id;
        tab.Touch();

        IsSwitcherMode = false;
        IsOmniboxOpen = false;
        TypedText = tab.IsBlank ? tab.Draft : "";
        Ending = null;
        PickedIndex = null;
        Offers.Clear();

        if (!tab.IsBlank)
        {
            var host = EnsureHost(tab);
            host.Resume();
            host.SetBackground(false);
            tab.IsSuspended = false;
        }
        RefreshHereVeils();

        OnPropertyChanged(nameof(IsFieldVisible));
        if (writeSession && !_restoring)
            RememberSession();
    }

    public ITabHost EnsureHost(Tab tab)
    {
        if (tab.Host is { } existing)
            return existing;

        var host = _hostFactory.CreateHost(tab);
        tab.AttachHost(host, navigatePending: true);
        return host;
    }

    public Tab NewTab(Uri? url = null, bool foreground = true, int? insertAt = null)
    {
        if (url is null)
        {
            // Reuse trailing blank tab if already present and not asked for explicit index
            var existingBlank = Tabs.LastOrDefault(t => t.IsBlank);
            if (existingBlank is not null)
            {
                Select(existingBlank);
                TypedText = "";
                FocusRequest++;
                return existingBlank;
            }
        }

        var tab = new Tab();
        if (url is not null)
            tab.Restore(url, Address.Pretty(url));

        var pinnedCount = Tabs.Count(t => t.IsPinned);
        var at = insertAt.HasValue
            ? Math.Clamp(insertAt.Value, pinnedCount, Tabs.Count)
            : Tabs.Count;
        Tabs.Insert(at, tab);

        if (foreground)
        {
            Select(tab);
            FocusRequest++;
        }
        else
        {
            RememberSession();
        }

        return tab;
    }

    /// <summary>
    /// Handles window.open / target="_blank" from a user click: opens a new tab right after the opener.
    /// </summary>
    public Tab? HandleNewWindowRequest(Tab opener, string uriString, bool isUserInitiated)
    {
        if (!isUserInitiated)
            return null;

        var openerIndex = Tabs.IndexOf(opener);
        var insertAt = openerIndex >= 0
            ? Math.Max(openerIndex + 1, Tabs.Count(t => t.IsPinned))
            : Tabs.Count;

        Uri? target = null;
        if (!string.IsNullOrWhiteSpace(uriString) && Uri.TryCreate(uriString, UriKind.Absolute, out var parsed))
            target = Address.Reachable(parsed) ?? parsed;

        // A page loaded from the web can't open the app's own pages.
        if (target is not null && !InternalPagePolicy.AllowsNavigation(target, opener.Url, browserInitiated: false))
            return null;

        var tab = new Tab { OpenerId = opener.Id };
        if (target is not null)
            tab.Restore(target, Address.Pretty(target));

        Tabs.Insert(insertAt, tab);
        Select(tab);
        return tab;
    }

    public void SelectTabNumber(int number)
    {
        if (Tabs.Count == 0) return;
        var index = number == 9 ? Tabs.Count - 1 : Math.Min(number - 1, Tabs.Count - 1);
        if (index >= 0 && index < Tabs.Count)
            Select(Tabs[index]);
    }

    public void StepTab(int delta)
    {
        if (Tabs.Count <= 1 || ActiveTab is null) return;
        var idx = Tabs.IndexOf(ActiveTab);
        if (idx < 0) return;
        var next = (idx + delta + Tabs.Count) % Tabs.Count;
        Select(Tabs[next]);
    }

    public void CloseFront()
    {
        if (IsOmniboxOpen && ActiveTab is { IsBlank: false })
        {
            DismissOmnibox();
            return;
        }
        if (IsFindOpen)
        {
            CloseFind();
            return;
        }
        if (ActiveTab is { } active)
            CloseTab(active);
    }

    public void CloseTab(Tab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0)
            return;

        // Pinned tabs are NEVER removed by Ctrl+W; they return to their home URL and deselect.
        if (tab.IsPinned)
        {
            var wasActive = ActiveTab?.Id == tab.Id;
            tab.ClearHostForPinReset(tab.Home);
            if (wasActive)
            {
                var next = Tabs
                    .Where(t => t.Id != tab.Id && !t.IsPinned)
                    .OrderByDescending(t => t.Touched)
                    .FirstOrDefault()
                    ?? Tabs.FirstOrDefault(t => t.Id != tab.Id && t.IsAwake);

                if (next is not null)
                {
                    Select(next);
                }
                else
                {
                    NewTab();
                }
            }
            RememberSession();
            return;
        }

        if (Tabs.Count == 1)
        {
            if (tab.IsBlank)
            {
                RequestCloseWindow?.Invoke();
                return;
            }

            PushClosedGhost(tab, 0);
            tab.Host?.Dispose();
            var fresh = new Tab();
            Tabs[0] = fresh;
            Select(fresh);
            return;
        }

        PushClosedGhost(tab, index);
        var closingActive = ActiveTab?.Id == tab.Id;
        tab.Host?.Dispose();
        Tabs.RemoveAt(index);

        if (closingActive)
        {
            // Select neighbor below, or above if it was the last tab.
            var nextIndex = Math.Min(index, Tabs.Count - 1);
            Select(Tabs[nextIndex]);
        }
        else
        {
            RememberSession();
        }
    }

    private void PushClosedGhost(Tab tab, int index)
    {
        var url = tab.PendingUrl ?? tab.Url;
        if (url is null) return;

        if (_closedStack.Count >= MaxClosedTabHistory)
        {
            // Rebuild keeping the newest (MaxClosedTabHistory - 1)
            var kept = _closedStack.Take(MaxClosedTabHistory - 1).Reverse().ToList();
            _closedStack.Clear();
            foreach (var item in kept)
                _closedStack.Push(item);
        }

        _closedStack.Push(new ClosedTabGhost(url, tab.Title, index, tab.Name, tab.Muted));
    }

    public bool Reopen()
    {
        if (_closedStack.Count == 0)
            return false;

        var ghost = _closedStack.Pop();
        var tab = new Tab { Muted = ghost.Muted };
        tab.Restore(ghost.Url, ghost.Title, ghost.Name);
        var pinnedCount = Tabs.Count(t => t.IsPinned);
        var insertAt = Math.Clamp(ghost.Index, pinnedCount, Tabs.Count);
        Tabs.Insert(insertAt, tab);
        Select(tab);
        return true;
    }

    public void PinTab(Tab tab)
    {
        if (!Tabs.Contains(tab) || tab.IsPinned)
            return;

        var currentUrl = tab.PendingUrl ?? tab.Url;
        if (currentUrl is null)
            return;

        tab.PinLetter = tab.Monogram;
        tab.PinId ??= Guid.NewGuid();
        tab.Home = currentUrl;
        tab.PinTitle = string.IsNullOrWhiteSpace(tab.Title) ? tab.DisplayHost : tab.Title;
        tab.NotifyPinChanged();

        var oldIndex = Tabs.IndexOf(tab);
        var targetIndex = Tabs.Count(t => t.IsPinned && t.Id != tab.Id);
        if (oldIndex >= 0 && oldIndex != targetIndex)
        {
            Tabs.Move(oldIndex, targetIndex);
        }

        SavePins();
        FlushSession();
    }

    public void UnpinTab(Tab tab)
    {
        if (!Tabs.Contains(tab) || !tab.IsPinned)
            return;

        tab.PinLetter = null;
        tab.PinId = null;
        tab.Home = null;
        tab.PinTitle = null;
        tab.NotifyPinChanged();

        var oldIndex = Tabs.IndexOf(tab);
        var targetIndex = Tabs.Count(t => t.IsPinned);
        if (oldIndex >= 0 && oldIndex != targetIndex && targetIndex < Tabs.Count)
        {
            Tabs.Move(oldIndex, targetIndex);
        }

        SavePins();
        FlushSession();
    }

    public void GoHome(Tab tab)
    {
        if (!tab.IsPinned || tab.Home is null)
            return;
        if (Tab.SamePage(tab.Home, tab.Url))
            return;
        NavigateTab(tab, tab.Home);
    }

    public void MoveTab(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Tabs.Count || toIndex < 0 || toIndex >= Tabs.Count || fromIndex == toIndex)
            return;

        var tab = Tabs[fromIndex];
        var target = Tabs[toIndex];
        if (tab.IsPinned != target.IsPinned)
            return;

        Tabs.Move(fromIndex, toIndex);
        if (tab.IsPinned) SavePins();
        RememberSession();
    }

    public void NavigateActive(Uri url)
    {
        var tab = ActiveTab ?? NewTab();
        NavigateTab(tab, url);
    }

    public void NavigateTab(Tab tab, Uri url, bool keepSleptHistory = false)
    {
        if (!keepSleptHistory)
        {
            tab.SleptHistory = [];
            tab.SleptHistoryIndex = -1;
        }
        var reachable = Address.Reachable(url) ?? url;
        tab.ClearPending();
        tab.FailureMessage = null;
        tab.FailedAt = null;
        tab.Url = reachable;
        tab.Favicon = _faviconCache.Lookup(reachable.Host)?.AbsoluteUri;
        var host = EnsureHost(tab);
        host.Navigate(reachable);
        RememberSession();
    }

    public void OnNavigationCommitted(Tab tab, Uri url)
    {
        tab.Url = url;
        if (ReferenceEquals(tab, ActiveTab)) RefreshHereVeils();
        tab.Favicon = _faviconCache.Lookup(url.Host)?.AbsoluteUri;
        tab.FailureMessage = null;
        tab.FailedAt = null;
        _historyStore.RecordVisit(url, tab.Title);
        RememberSession();
    }

    public void OnTitleChanged(Tab tab, string title)
    {
        tab.Title = title;
        if (tab.Url is { } url)
            _historyStore.Retitle(url, title);
        RememberSession();
    }

    public void OnNavigationFailed(Tab tab, Uri? failedUri, string message)
    {
        tab.IsLoading = false;
        tab.LoadProgress = 0;
        tab.FailedAt = failedUri ?? tab.Url;
        tab.FailureMessage = message;
    }

    // Omnibox / Commands
    public void EditAddress()
    {
        if (IsOmniboxOpen && !IsSwitcherMode && ActiveTab is { IsBlank: false })
        {
            DismissOmnibox();
            return;
        }

        IsSwitcherMode = false;
        IsOmniboxOpen = true;
        TypedText = ActiveTab?.Url is { } url ? Address.Editable(url) : "";
        RefreshSuggestions();
        FocusRequest++;
        OnPropertyChanged(nameof(IsFieldVisible));
    }

    public void SummonSwitcher()
    {
        if (IsOmniboxOpen && IsSwitcherMode)
        {
            DismissOmnibox();
            return;
        }

        IsSwitcherMode = true;
        IsOmniboxOpen = true;
        TypedText = "";
        RefreshSuggestions();
        FocusRequest++;
        OnPropertyChanged(nameof(IsFieldVisible));
    }

    public void DismissOmnibox()
    {
        IsSwitcherMode = false;
        if (ActiveTab is { IsBlank: false })
        {
            IsOmniboxOpen = false;
            TypedText = "";
            Offers.Clear();
            Ending = null;
            PickedIndex = null;
            ActiveTab.Host?.FocusPage();
        }
        else
        {
            Offers.Clear();
            Ending = null;
            PickedIndex = null;
        }
        OnPropertyChanged(nameof(IsFieldVisible));
    }

    public void UpdateTypedText(string text)
    {
        TypedText = text;
        if (ActiveTab is { IsBlank: true } blank && !IsSwitcherMode)
            blank.Draft = text;
        RefreshSuggestions();
    }

    /// <summary>
    /// Computes up to 6 suggestions purely from local History + open Tabs (never triggers network I/O).
    /// </summary>
    public void RefreshSuggestions()
    {
        Offers.Clear();
        Ending = null;
        PickedIndex = null;

        if (IsSwitcherMode)
        {
            var openMatches = GetOpenTabSuggestions(TypedText, includeActive: false, limit: 6);
            foreach (var item in openMatches)
                Offers.Add(item);

            if (!string.IsNullOrWhiteSpace(TypedText) && Offers.Count < 6)
            {
                var fallback = SuggestedDestinationFor(TypedText);
                if (fallback is not null)
                {
                    Offers.Add(new Suggestion(
                        TypedText.Trim(),
                        Address.UrlFrom(TypedText) is not null ? "Open in a new tab" : "Search in a new tab",
                        fallback,
                        SuggestionKind.Search));
                }
            }

            if (Offers.Count > 0)
                PickedIndex = 0;
            return;
        }

        var trimmed = TypedText.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return;

        // Combine open tabs + fuzzy history matches (host + title), deduplicated, capped at 6.
        var combined = new List<Suggestion>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        var openTabs = GetOpenTabSuggestions(trimmed, includeActive: false, limit: 6);
        var historyMatches = _historyStore.Suggestions(trimmed, limit: 6);

        // Rank open tabs and history matches into top 6
        foreach (var h in historyMatches)
        {
            if (combined.Count >= 6) break;
            if (seen.Add(HistoryStore.Identity(h.Url)))
                combined.Add(h);
        }

        foreach (var o in openTabs)
        {
            if (combined.Count >= 6) break;
            if (seen.Add(HistoryStore.Identity(o.Url)))
                combined.Add(o);
        }

        // If still room and typed isn't a URL, add search fallback
        if (combined.Count < 6 && Address.UrlFrom(trimmed) is null)
        {
            var searchUrl = SuggestedDestinationFor(trimmed);
            if (searchUrl is not null)
            {
                combined.Add(new Suggestion(
                    trimmed,
                    Settings.Engine.GetName(Settings.CustomEngine),
                    searchUrl,
                    SuggestionKind.Search));
            }
        }

        foreach (var item in combined.Take(6))
            Offers.Add(item);

        Ending = _historyStore.Completion(TypedText, Offers);
    }

    private List<Suggestion> GetOpenTabSuggestions(string query, bool includeActive, int limit)
    {
        var whole = query.Trim().ToLowerInvariant();
        var words = whole.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        var candidates = Tabs
            .Where(t => (includeActive || t.Id != ActiveTabId) && !t.IsBlank)
            .Select(t =>
            {
                var url = t.Url ?? t.PendingUrl!;
                var label = t.Label.ToLowerInvariant();
                var pretty = Address.Pretty(url).ToLowerInvariant();
                var score = 0;
                if (words.Length == 0)
                {
                    score = 1;
                }
                else if (label.StartsWith(whole, StringComparison.Ordinal) || pretty.StartsWith(whole, StringComparison.Ordinal))
                {
                    score = 3;
                }
                else
                {
                    var text = label + " " + pretty;
                    var parts = text.Split(new[] { ' ', '/', '.', '-', '_', '?', '&', '=' }, StringSplitOptions.RemoveEmptyEntries);
                    if (words.All(w => parts.Any(p => p.StartsWith(w, StringComparison.Ordinal))))
                        score = 2;
                    else if (whole.Length >= 2 && words.All(w => text.Contains(w, StringComparison.Ordinal)))
                        score = 1;
                }
                return (Tab: t, Url: url, Score: score);
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Tab.Touched)
            .Take(limit);

        return candidates
            .Select(x => new Suggestion(
                x.Tab.Label,
                Address.Pretty(x.Url),
                x.Url,
                SuggestionKind.Open,
                TabId: x.Tab.Id,
                Pinned: x.Tab.IsPinned))
            .ToList();
    }

    public void WalkSuggestion(int step)
    {
        if (Offers.Count == 0) return;

        if (PickedIndex is null)
        {
            PickedIndex = step > 0 ? 0 : Offers.Count - 1;
        }
        else
        {
            var next = PickedIndex.Value + step;
            PickedIndex = (next < 0 || next >= Offers.Count) ? null : next;
        }
    }

    public void SubmitOmnibox()
    {
        if (PickedIndex is { } picked && picked >= 0 && picked < Offers.Count)
        {
            TakeSuggestion(Offers[picked]);
            return;
        }

        if (IsSwitcherMode)
        {
            IsSwitcherMode = false;
            if (string.IsNullOrWhiteSpace(TypedText))
            {
                DismissOmnibox();
                return;
            }
        }

        Uri? target = null;
        if (!string.IsNullOrEmpty(Ending))
        {
            target = Address.Resolve(TypedText + Ending);
        }
        target ??= DestinationFor(TypedText);

        if (target is null)
        {
            Refusals++;
            return;
        }

        if (IsSwitcherMode)
        {
            NewTab(target);
        }
        else
        {
            NavigateActive(target);
        }

        IsOmniboxOpen = false;
        IsSwitcherMode = false;
        TypedText = "";
        Offers.Clear();
        Ending = null;
        PickedIndex = null;
        OnPropertyChanged(nameof(IsFieldVisible));
    }

    public void TakeSuggestion(Suggestion suggestion)
    {
        var fromSwitcher = IsSwitcherMode && ActiveTab is { IsBlank: false };
        IsSwitcherMode = false;

        if (suggestion.TabId is { } tabId && Tabs.FirstOrDefault(t => t.Id == tabId) is { } openTab)
        {
            Select(openTab);
        }
        else if (fromSwitcher)
        {
            NewTab(suggestion.Url);
        }
        else
        {
            NavigateActive(suggestion.Url);
        }

        IsOmniboxOpen = false;
        TypedText = "";
        Offers.Clear();
        Ending = null;
        PickedIndex = null;
        OnPropertyChanged(nameof(IsFieldVisible));
    }

    /// <summary>
    /// Only a committed address (Return, paste and go) may check the disk for a path.
    /// </summary>
    public Uri? DestinationFor(string typed) => Address.FileFrom(typed) ?? SuggestedDestinationFor(typed);

    /// <summary>
    /// Where typed text would go on the web: an address, a keyword search or the default engine.
    /// Never touches the disk, so it is safe to use while typing.
    /// </summary>
    public Uri? SuggestedDestinationFor(string typed)
    {
        var webUri = Address.Resolve(typed);
        if (webUri is not null)
            return webUri;

        var kw = KeywordEntry.Match(typed, Settings.Keywords);
        if (kw is not null)
        {
            var kwUrl = Engine.UrlFor(kw.Value.Query, kw.Value.Keyword.Template);
            if (kwUrl is not null)
                return kwUrl;
        }

        return Engine.UrlFor(typed, Settings.Engine.GetTemplate(Settings.CustomEngine));
    }

    // Navigation & View Commands
    public void Back()
    {
        if (ActiveTab is not { Host: { } host } tab) return;
        // A woken tab has no session history of its own: fall back on the one it kept.
        if (!host.CanGoBackNow && tab.SleptHistoryIndex > 0)
        {
            tab.SleptHistoryIndex--;
            NavigateTab(tab, tab.SleptHistory[tab.SleptHistoryIndex], keepSleptHistory: true);
            return;
        }
        host.GoBack();
    }

    public void Forward()
    {
        if (ActiveTab is not { Host: { } host } tab) return;
        if (!host.CanGoForwardNow && tab.SleptHistoryIndex >= 0 && tab.SleptHistoryIndex < tab.SleptHistory.Count - 1)
        {
            tab.SleptHistoryIndex++;
            NavigateTab(tab, tab.SleptHistory[tab.SleptHistoryIndex], keepSleptHistory: true);
            return;
        }
        host.GoForward();
    }
    public void Reload(bool bypassCache = false) => ActiveTab?.Host?.Reload(bypassCache);
    public void PrintActive() => ActiveTab?.Host?.Print();

    public void DuplicateActive()
    {
        var url = ActiveTab?.Url ?? ActiveTab?.PendingUrl;
        if (url is null) return;
        var idx = ActiveTab is not null ? Tabs.IndexOf(ActiveTab) + 1 : Tabs.Count;
        NewTab(url, foreground: true, insertAt: idx);
    }

    public void CopyAddressRequested()
    {
        var url = ActiveTab?.Url ?? ActiveTab?.PendingUrl;
        if (url is not null)
            CopyTextRequested?.Invoke(Address.Format(url));
    }

    public void PasteAndGoRequested()
    {
        var text = PasteTextRequested?.Invoke()?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        var url = DestinationFor(text);
        if (url is null)
        {
            Refusals++;
            return;
        }
        NavigateActive(url);
        IsOmniboxOpen = false;
        TypedText = "";
        OnPropertyChanged(nameof(IsFieldVisible));
    }

    public void ToggleSidebar()
    {
        IsSidebar = !IsSidebar;
        Settings.Sidebar = IsSidebar;
        _settingsStore.Save();
    }

    public void ToggleFold()
    {
        IsFolded = !IsFolded;
        Settings.SidebarFolded = IsFolded;
        _settingsStore.Save();
    }

    public void SetColumnWidth(double width, bool persist = true)
    {
        ColumnWidth = Math.Clamp(width, Metrics.ColumnMinWidth, Metrics.ColumnMaxWidth);
        if (persist)
        {
            Settings.ColumnWidth = ColumnWidth;
            _settingsStore.Save();
        }
    }

    public void SetAppearance(AppearanceMode mode)
    {
        Appearance = mode;
        Settings.Appearance = mode;
        _settingsStore.Save();
        foreach (var tab in Tabs)
            tab.Host?.ApplyColorScheme(mode);
        AppearanceChanged?.Invoke();
    }

    public void SetSearchEngine(SearchEngine engine, string? customTemplate = null)
    {
        Settings.Engine = engine;
        if (customTemplate is not null)
            Settings.CustomEngine = customTemplate;
        _settingsStore.Save();
    }

    public void OpenFind()
    {
        if (ActiveTab is null || ActiveTab.IsBlank) return;
        IsFindOpen = true;
        FindFocusRequested?.Invoke();
    }

    public async void CloseFind()
    {
        if (!IsFindOpen) return;
        IsFindOpen = false;
        FindQuery = "";
        FindStatus = "";
        if (ActiveTab?.Host is { } host)
        {
            await host.ClearFindAsync();
            host.FocusPage();
        }
    }

    public async Task StepFindAsync(bool forward, bool isNewQuery = false)
    {
        if (ActiveTab?.Host is null) return;
        var q = FindQuery.Trim();
        if (string.IsNullOrEmpty(q))
        {
            FindStatus = "";
            await ActiveTab.Host.ClearFindAsync();
            return;
        }

        var result = await ActiveTab.Host.FindAsync(q, forward, findNext: !isNewQuery);
        FindStatus = result.Count > 0 ? $"{result.Index} of {result.Count}" : "No matches";
    }

    public void HandleEscape()
    {
        if (HiddenPanelOpen)
        {
            HiddenPanelOpen = false;
            return;
        }
        if (ActiveTab is { IsPicking: true })
        {
            StopHiding();
            return;
        }
        if (ActiveTab is { IsReading: true })
        {
            ExitReader();
            return;
        }
        if (IsOmniboxOpen)
        {
            DismissOmnibox();
            return;
        }
        if (IsFindOpen)
        {
            CloseFind();
            return;
        }
        if (ActiveTab is { IsLoading: true })
        {
            ActiveTab.Host?.Stop();
        }
    }

    public void HandleExternalUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "--activate")
            return;

        var url = Address.FileFrom(raw) ?? Address.Resolve(raw);
        if (url is not null)
            NewTab(url, foreground: true);
    }

    public void SaveWindowBounds(WindowBounds bounds)
    {
        Settings.Window = bounds;
        _settingsStore.Save();
    }

    public void RememberSession()
    {
        if (_disposed || _restoring) return;
        _debounceTimer.Change(SessionDebounceMs, Timeout.Infinite);
    }

    private void FlushOnUiThread()
    {
        if (_disposed) return;
        if (UiPost is { } post)
            post(FlushSession);
        else
            FlushSession();
    }

    public void FlushSession()
    {
        if (_disposed) return;
        lock (_sessionGate)
        {
            _debounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
            var shape = BuildSessionShape();
            _sessionStore.Write(shape, SessionStore.FirstSpaceId);
        }
    }

    public SessionShape BuildSessionShape()
    {
        var entries = new List<SessionEntry>();
        var activeIdx = -1;

        foreach (var tab in Tabs)
        {
            var url = tab.PendingUrl ?? tab.Url;
            if (url is null)
                continue;

            if (tab.Id == ActiveTabId)
                activeIdx = entries.Count;

            entries.Add(new SessionEntry
            {
                Url = Address.Format(url),
                Title = tab.Title,
                Pin = tab.PinLetter,
                Name = tab.Name,
                Home = tab.IsPinned && tab.Home is not null ? Address.Format(tab.Home) : null,
                GroupId = tab.GroupId,
                PinId = tab.IsPinned ? tab.PinId : null,
                Touched = tab.Touched,
                Muted = tab.Muted
            });
        }

        return new SessionShape
        {
            Tabs = entries,
            Active = activeIdx < 0 ? 0 : activeIdx
        };
    }

    private void SavePins()
    {
        var data = _pinsStore.Read();
        var list = Tabs
            .Where(t => t.IsPinned)
            .Select(t => new PinDef
            {
                Id = t.PinId ?? Guid.NewGuid(),
                Letter = t.PinLetter ?? t.Monogram,
                Home = Address.Format(t.Home ?? t.PendingUrl ?? t.Url!),
                Title = t.PinTitle ?? t.Title,
                Name = t.Name,
                Titled = t.PinTitle is not null ? true : null
            })
            .ToList();

        if (list.Count > 0)
            data.BySpace[SessionStore.FirstSpaceId] = list;
        else
            data.BySpace.Remove(SessionStore.FirstSpaceId);

        _pinsStore.Write(data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        FlushSession();
        _disposed = true;
        _debounceTimer.Dispose();
        foreach (var tab in Tabs)
            tab.Host?.Dispose();
    }
}
