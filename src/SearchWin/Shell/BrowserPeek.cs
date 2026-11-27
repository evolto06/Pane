using CommunityToolkit.Mvvm.ComponentModel;
using SearchWin.Omnibox;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Peek: shift-clicking a link opens it in a panel over the current page, which stays as it was
/// underneath. Esc, a click outside or the close button closes it; "Keep" turns it into a real tab right
/// after the current one, without reloading it. Off until turned on in Settings.
/// </summary>
public sealed partial class Browser
{
    /// <summary>The page in the panel; a tab that is not in the column until it is kept.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPeekOpen))]
    private Tab? _peekTab;

    public bool IsPeekOpen => PeekTab is not null;

    public bool PeekEnabled => Settings.Organizing.Peek;

    /// <summary>Opens a link in the panel (replacing any peek already open). Only web addresses peek.</summary>
    public Tab? OpenPeek(Uri url, Tab opener)
    {
        if (!PeekEnabled) return null;
        if (url.Scheme is not ("http" or "https")) return null;

        ClosePeek();
        var tab = new Tab { OpenerId = opener.Id, IsPrivate = opener.IsPrivate, SpaceId = opener.SpaceId ?? CurrentSpaceId };
        tab.Restore(url, Address.Pretty(url));
        EnsureHost(tab);
        PeekTab = tab;
        return tab;
    }

    /// <summary>Esc, a click outside the panel or the close button.</summary>
    public void ClosePeek()
    {
        if (PeekTab is not { } tab) return;
        PeekTab = null;
        tab.Host?.Dispose();
        tab.DetachHost();
        if (tab.IsPrivate) ReleasePrivateTab(tab);
    }

    /// <summary>"Keep": the peeked page becomes a tab right after the current one, still loaded.</summary>
    public Tab? KeepPeek()
    {
        if (PeekTab is not { } tab) return null;

        var current = ActiveTab;
        var pinned = Tabs.Count(t => t.IsPinned);
        var after = current is null ? Tabs.Count : Tabs.IndexOf(current) + 1;
        Tabs.Insert(Math.Clamp(after, pinned, Tabs.Count), tab);
        PeekTab = null; // the page and its host stay: the tab picks them up as they are
        Select(tab);
        return tab;
    }
}
