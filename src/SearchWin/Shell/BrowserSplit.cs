using System.Collections.ObjectModel;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Split View: two to four pages side by side (or stacked) in one place of the row, with a focused
/// pane that the page commands act on (upstream Split.swift, SplitView.swift). Off until turned on.
/// </summary>
public sealed partial class Browser
{
    public ObservableCollection<TabSplit> Splits { get; } = [];

    public bool SplitViewEnabled => Settings.Organizing.SplitView;

    /// <summary>Raised when the shape of the visible split changed (panes added, removed, resized, focus moved).</summary>
    public event Action? SplitChanged;

    public TabSplit? SplitOf(Tab? tab) =>
        tab is null ? null : Splits.FirstOrDefault(s => s.Contains(tab.Id));

    /// <summary>The split on screen: the one the front tab is in (none while Split View is off).</summary>
    public TabSplit? ActiveSplit => SplitViewEnabled ? SplitOf(ActiveTab) : null;

    /// <summary>The panes on screen, in order (empty when no split is showing).</summary>
    public IReadOnlyList<Tab> PanesOnScreen
    {
        get
        {
            if (ActiveSplit is not { } split) return [];
            return split.Tabs.Select(id => Tabs.FirstOrDefault(t => t.Id == id)).OfType<Tab>().ToList();
        }
    }

    private IReadOnlyCollection<Guid> VisibleSplitIds() => ActiveSplit?.Tabs ?? [];

    /// <summary>Ctrl+Alt+N: the current tab and the next one, side by side.</summary>
    public bool SplitWithNext()
    {
        if (!SplitViewEnabled || ActiveTab is not { } current) return false;
        if (current.IsPinned || current.IsBlank) return false;

        var existing = SplitOf(current);
        var at = Tabs.IndexOf(current);
        if (existing is not null)
        {
            // Another page joins it, if there is room.
            if (existing.IsFull) return false;
            var after = Tabs.Skip(at + 1).FirstOrDefault(t => Splittable(t) && SplitOf(t) is null);
            if (after is null) return false;
            return JoinSplit(existing, after, atStart: false);
        }

        var next = Tabs.Skip(at + 1).FirstOrDefault(t => Splittable(t) && SplitOf(t) is null)
                   ?? Tabs.Take(at).LastOrDefault(t => Splittable(t) && SplitOf(t) is null);
        if (next is null) return false;
        return Pair(current, next, SplitAxis.Horizontal, otherFirst: false);
    }

    private static bool Splittable(Tab t) => !t.IsPinned && !t.IsBlank;

    /// <summary>
    /// A tab dragged onto the left, right, top or bottom edge of the page: it joins the page there.
    /// </summary>
    public bool SplitDrop(Tab dragged, SplitEdge edge)
    {
        if (!SplitViewEnabled || ActiveTab is not { } current || ReferenceEquals(dragged, current)) return false;
        if (!Tabs.Contains(dragged) || !Splittable(dragged) || !Splittable(current)) return false;

        var axis = edge is SplitEdge.Left or SplitEdge.Right ? SplitAxis.Horizontal : SplitAxis.Vertical;
        var draggedFirst = edge is SplitEdge.Left or SplitEdge.Top;

        var existing = SplitOf(current);
        if (SplitOf(dragged) is { } theirs)
        {
            // Already in a split: if it is this one, the drop just moves it to that side.
            if (theirs != existing) return false;
            if (existing.Axis != axis) return false;
            existing.Remove(dragged.Id);
            existing.Add(dragged.Id, atStart: draggedFirst);
            existing.Focused = dragged.Id;
            OnSplitShapeChanged();
            return true;
        }

        if (existing is null)
            return Pair(current, dragged, axis, otherFirst: draggedFirst);

        if (existing.IsFull || existing.Axis != axis) return false;
        return JoinSplit(existing, dragged, draggedFirst);
    }

    private bool Pair(Tab current, Tab other, SplitAxis axis, bool otherFirst)
    {
        var order = otherFirst ? new[] { other, current } : new[] { current, other };
        var split = new TabSplit(order.Select(t => t.Id), axis, focused: current.Id);
        Splits.Add(split);
        GatherSplit(split);
        EnsureSplitHosts(split);
        Select(current);
        OnSplitShapeChanged();
        return true;
    }

    private bool JoinSplit(TabSplit split, Tab tab, bool atStart)
    {
        split.Add(tab.Id, atStart);
        split.Focused = tab.Id;
        GatherSplit(split);
        EnsureSplitHosts(split);
        Select(tab);
        OnSplitShapeChanged();
        return true;
    }

    /// <summary>A split's tabs sit next to each other in the row, in the order they are shown.</summary>
    private void GatherSplit(TabSplit split)
    {
        var members = split.Tabs.Select(id => Tabs.FirstOrDefault(t => t.Id == id)).OfType<Tab>().ToList();
        if (members.Count == 0) return;
        var anchor = members.Min(t => Tabs.IndexOf(t));
        foreach (var tab in members)
        {
            var from = Tabs.IndexOf(tab);
            if (from != anchor) Tabs.Move(from, anchor);
            anchor = Tabs.IndexOf(tab) + 1;
        }
        RememberSession();
    }

    private void EnsureSplitHosts(TabSplit split)
    {
        foreach (var id in split.Tabs)
        {
            if (Tabs.FirstOrDefault(t => t.Id == id) is not { IsBlank: false } tab) continue;
            var host = EnsureHost(tab);
            host.Resume();
            host.SetBackground(false);
            tab.IsSuspended = false;
        }
    }

    /// <summary>Ctrl+Alt+Left and Ctrl+Alt+Right: focus moves to the previous or next pane, stopping at the ends.</summary>
    public bool FocusPane(int step)
    {
        if (ActiveSplit is not { } split) return false;
        var at = split.FocusedIndex + step;
        if (at < 0 || at >= split.Tabs.Count) return false;
        var tab = Tabs.FirstOrDefault(t => t.Id == split.Tabs[at]);
        if (tab is null) return false;
        Select(tab);
        return true;
    }

    /// <summary>A click or key inside a pane's page makes it the focused pane.</summary>
    public void PaneFocused(Tab tab)
    {
        if (ActiveSplit is { } split && split.Contains(tab.Id) && ActiveTabId != tab.Id)
            Select(tab);
    }

    /// <summary>Puts the two first panes the other way round.</summary>
    public void SwapSplit()
    {
        if (ActiveSplit is not { } split || split.Tabs.Count < 2) return;
        split.Swap(0, 1);
        GatherSplit(split);
        OnSplitShapeChanged();
    }

    /// <summary>"Separate split tabs": both tabs stay, as ordinary tabs.</summary>
    public void SeparateSplit(TabSplit? split = null)
    {
        split ??= ActiveSplit;
        if (split is null || !Splits.Contains(split)) return;
        Splits.Remove(split);
        OnSplitShapeChanged();
        RememberSession();
    }

    /// <summary>Drags the divider after pane <paramref name="index"/> by a fraction of the stage.</summary>
    public void ResizeSplit(TabSplit split, int index, double delta, bool persist = true)
    {
        if (!Splits.Contains(split)) return;
        split.MoveDivider(index, delta);
        SplitChanged?.Invoke();
        if (persist) RememberSession();
    }

    /// <summary>Takes a tab out of its split (it is closing, or going away). One page left is no split.</summary>
    private Tab? ReleaseFromSplit(Tab tab)
    {
        var split = SplitOf(tab);
        if (split is null) return null;
        split.Remove(tab.Id);

        Tab? inheritor = split.Tabs.Count == 0 ? null : Tabs.FirstOrDefault(t => t.Id == split.Tabs[0]);
        if (split.Tabs.Count < 2)
            Splits.Remove(split);
        OnSplitShapeChanged();
        return inheritor;
    }

    private void OnSplitShapeChanged()
    {
        OnPropertyChanged(nameof(ActiveSplit));
        OnPropertyChanged(nameof(PanesOnScreen));
        SplitChanged?.Invoke();
    }

    // ---- session ----

    private List<SessionSplit> BuildSplits(Dictionary<Guid, int> entryIndex)
    {
        var result = new List<SessionSplit>();
        foreach (var split in Splits)
        {
            var kept = split.Tabs.Where(entryIndex.ContainsKey).ToList();
            if (kept.Count < 2) continue; // a private page is never saved, so a split of it isn't either

            // Sizes of the pages that were kept, scaled to add up to 1.
            var sizes = TabSplit.Clamp(kept.Select(id => split.Sizes[split.Tabs.IndexOf(id)]).ToList());
            result.Add(new SessionSplit
            {
                Tabs = kept.Select(id => entryIndex[id]).ToList(),
                Axis = split.Axis == SplitAxis.Vertical ? "vertical" : "horizontal",
                Sizes = sizes,
                Focused = split.Focused is { } f && entryIndex.TryGetValue(f, out var fi) ? fi : null
            });
        }
        return result;
    }

    private void RestoreSplits(SessionShape saved, Dictionary<int, Tab> bySavedIndex)
    {
        foreach (var s in saved.Splits)
        {
            var tabs = new List<Tab>();
            foreach (var index in s.Tabs)
            {
                if (bySavedIndex.TryGetValue(index, out var tab) && !tab.IsPinned && !tabs.Contains(tab) &&
                    Splits.All(x => !x.Contains(tab.Id)))
                    tabs.Add(tab);
            }
            if (tabs.Count < 2) continue;
            tabs = tabs.Take(TabSplit.Most).ToList();

            var sizes = s.Sizes.Count == s.Tabs.Count && tabs.Count == s.Tabs.Count ? s.Sizes : null;
            var axis = string.Equals(s.Axis, "vertical", StringComparison.OrdinalIgnoreCase)
                ? SplitAxis.Vertical
                : SplitAxis.Horizontal;
            Guid? focused = s.Focused is { } fi && bySavedIndex.TryGetValue(fi, out var ft) && tabs.Contains(ft) ? ft.Id : null;
            Splits.Add(new TabSplit(tabs.Select(t => t.Id), axis, sizes, focused));
        }
    }
}
