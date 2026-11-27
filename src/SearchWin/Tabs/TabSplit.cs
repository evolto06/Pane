namespace SearchWin.Tabs;

public enum SplitAxis
{
    /// <summary>Side by side, the first on the left.</summary>
    Horizontal,

    /// <summary>One above the other, the first on top.</summary>
    Vertical
}

/// <summary>Where on the page a tab is dropped to split it there.</summary>
public enum SplitEdge
{
    Left,
    Right,
    Top,
    Bottom
}

/// <summary>
/// Tabs shown side by side (or one above another) sharing one place in the row (upstream Split.swift).
/// Two to four pages. The first tab is the split's place among the others; the rest follow it.
/// </summary>
public sealed class TabSplit
{
    /// <summary>The most pages one split holds; past four each is too narrow to read.</summary>
    public const int Most = 4;

    /// <summary>The smallest share a page may be given (dragging a divider stops here).</summary>
    public const double LeastShare = 0.1;

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>In the order they are shown.</summary>
    public List<Guid> Tabs { get; }

    public SplitAxis Axis { get; set; }

    /// <summary>Each page's share of the stage, in the same order, adding up to 1.</summary>
    public List<double> Sizes { get; private set; }

    /// <summary>The page last focused.</summary>
    public Guid? Focused { get; set; }

    public TabSplit(IEnumerable<Guid> tabs, SplitAxis axis = SplitAxis.Horizontal, IEnumerable<double>? sizes = null, Guid? focused = null)
    {
        Tabs = tabs.ToList();
        Axis = axis;
        Sizes = Even(Tabs.Count);
        if (sizes is not null)
        {
            var given = sizes.ToList();
            if (given.Count == Tabs.Count) Sizes = Clamp(given);
        }
        Focused = focused is { } f && Tabs.Contains(f) ? f : Tabs.FirstOrDefault();
    }

    public bool IsFull => Tabs.Count >= Most;
    public bool Contains(Guid tab) => Tabs.Contains(tab);

    public static List<double> Even(int count) =>
        count <= 0 ? [] : Enumerable.Repeat(1.0 / count, count).ToList();

    /// <summary>Shares each at least <see cref="LeastShare"/>, adding up to 1.</summary>
    public static List<double> Clamp(IReadOnlyList<double> sizes)
    {
        var n = sizes.Count;
        if (n == 0) return [];
        var floor = Math.Min(LeastShare, 1.0 / n);
        var cleaned = sizes.Select(s => double.IsFinite(s) && s > 0 ? s : floor).ToList();
        var total = cleaned.Sum();
        var scaled = cleaned.Select(s => Math.Max(floor, s / total)).ToList();
        var again = scaled.Sum();
        return scaled.Select(s => s / again).ToList();
    }

    /// <summary>Drags the divider between page <paramref name="index"/> and the next by <paramref name="delta"/> of the stage.</summary>
    public void MoveDivider(int index, double delta)
    {
        if (index < 0 || index >= Tabs.Count - 1) return;
        var pair = Sizes[index] + Sizes[index + 1];
        var first = Math.Clamp(Sizes[index] + delta, LeastShare, pair - LeastShare);
        Sizes[index] = first;
        Sizes[index + 1] = pair - first;
    }

    /// <summary>Adds a page at the end (or the start), giving it an even share and scaling the rest.</summary>
    public void Add(Guid tab, bool atStart = false)
    {
        if (IsFull || Tabs.Contains(tab)) return;
        var share = 1.0 / (Tabs.Count + 1);
        var scaled = Sizes.Select(s => s * (1 - share)).ToList();
        if (atStart)
        {
            Tabs.Insert(0, tab);
            scaled.Insert(0, share);
        }
        else
        {
            Tabs.Add(tab);
            scaled.Add(share);
        }
        Sizes = Clamp(scaled);
    }

    /// <summary>Takes a page out; the rest share its space in proportion.</summary>
    public void Remove(Guid tab)
    {
        var at = Tabs.IndexOf(tab);
        if (at < 0) return;
        Tabs.RemoveAt(at);
        var rest = Sizes.Where((_, i) => i != at).ToList();
        Sizes = rest.Count == 0 ? [] : Clamp(rest.Select(s => s).ToList());
        if (Focused == tab)
            Focused = Tabs.Count == 0 ? null : Tabs[Math.Min(at, Tabs.Count - 1)];
    }

    /// <summary>Exchanges the first two pages (the Swap Pages command).</summary>
    public void Swap(int a, int b)
    {
        if (a < 0 || b < 0 || a >= Tabs.Count || b >= Tabs.Count || a == b) return;
        (Tabs[a], Tabs[b]) = (Tabs[b], Tabs[a]);
        (Sizes[a], Sizes[b]) = (Sizes[b], Sizes[a]);
    }

    public int FocusedIndex => Focused is { } f ? Math.Max(0, Tabs.IndexOf(f)) : 0;
}
