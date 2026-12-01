using System.Collections.ObjectModel;
using SearchWin.Omnibox;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Spaces: each has its own tabs (its own session file), its own pins, and either shares Personal's
/// sign-ins or has a WebView2 profile of its own. Off until turned on in Settings; with it off there is
/// only Personal and the app is the Phase 2 app.
/// </summary>
public sealed partial class Browser
{
    private readonly SpacesStore _spacesStore;

    public ObservableCollection<Space> Spaces { get; } = [];

    public Guid CurrentSpaceId { get; private set; } = Space.FirstId;

    public Space CurrentSpace => Spaces.FirstOrDefault(s => s.Id == CurrentSpaceId) ?? Spaces[0];

    public bool SpacesEnabled => Settings.Organizing.Spaces;

    /// <summary>Raised after the column's tabs were swapped for another space's, and when a space's look changes.</summary>
    public event Action? SpacesChanged;

    /// <summary>Raised with the profile name of a deleted space, so the host layer can remove its data.</summary>
    public event Action<string>? ProfileRemoved;

    public Space? SpaceById(Guid? id) => id is { } g ? Spaces.FirstOrDefault(s => s.Id == g) : null;

    private void LoadSpaces()
    {
        Spaces.Clear();
        foreach (var space in _spacesStore.Read())
            Spaces.Add(space);

        // The space that was in front at the last close, but only while spaces are on and it still exists.
        CurrentSpaceId = SpacesEnabled && Settings.ActiveSpace is { } last && Spaces.Any(s => s.Id == last)
            ? last
            : Space.FirstId;
    }

    private void SaveSpaces() => _spacesStore.Write(Spaces);

    /// <summary>The profile a tab's page runs in, from its space (or the private profile).</summary>
    public ProfileChoice ProfileFor(Tab tab) =>
        ProfilePolicy.For(SpaceById(tab.SpaceId ?? CurrentSpaceId), tab.IsPrivate);

    public Space AddSpace(string? name, int colour = 0, bool sharesSignIns = true, string? icon = null, string? downloads = null)
    {
        var space = new Space
        {
            Id = Guid.NewGuid(),
            Name = SpacesStore.CleanName(name, "Space " + (Spaces.Count + 1)),
            Colour = SearchWin.Design.Palette.ClampSpaceColour(colour),
            Icon = icon,
            SharesSignIns = sharesSignIns,
            Downloads = string.IsNullOrWhiteSpace(downloads) ? null : downloads
        };
        Spaces.Add(space);
        SaveSpaces();
        SpacesChanged?.Invoke();
        return space;
    }

    public bool RenameSpace(Guid id, string name)
    {
        var space = SpaceById(id);
        if (space is null) return false;
        space.Name = SpacesStore.CleanName(name, space.Name);
        SaveSpaces();
        SpacesChanged?.Invoke();
        return true;
    }

    public bool SetSpaceColour(Guid id, int colour)
    {
        var space = SpaceById(id);
        if (space is null) return false;
        space.Colour = SearchWin.Design.Palette.ClampSpaceColour(colour);
        SaveSpaces();
        SpacesChanged?.Invoke();
        return true;
    }

    public bool SetSpaceDownloads(Guid id, string? folder)
    {
        var space = SpaceById(id);
        if (space is null) return false;
        space.Downloads = string.IsNullOrWhiteSpace(folder) ? null : folder;
        SaveSpaces();
        return true;
    }

    /// <summary>Ctrl+Alt+1 to 9 (and clicking a space's icon): the Nth space, counting from 1.</summary>
    public bool SwitchSpaceNumber(int number)
    {
        if (!SpacesEnabled || number < 1 || number > Spaces.Count) return false;
        return SwitchSpace(Spaces[number - 1].Id);
    }

    /// <summary>Next or previous space, stopping at the ends as the swipe does.</summary>
    public bool StepSpace(int delta)
    {
        if (!SpacesEnabled) return false;
        var at = Spaces.ToList().FindIndex(s => s.Id == CurrentSpaceId);
        var next = at + delta;
        if (next < 0 || next >= Spaces.Count) return false;
        return SwitchSpace(Spaces[next].Id);
    }

    public bool SwitchSpace(Guid id)
    {
        if (!SpacesEnabled) return false;
        return SwitchSpaceCore(id);
    }

    private bool SwitchSpaceCore(Guid id)
    {
        if (id == CurrentSpaceId || Spaces.All(s => s.Id != id)) return false;

        // What the space being left has now, to the file it belongs to.
        FlushSession();

        // Private tabs belong to no space; they come along. Everything else is let go, so the
        // space left costs nothing (its tabs are just addresses in its session file again).
        var carry = Tabs.Where(t => t.IsPrivate).ToList();
        foreach (var tab in Tabs.Where(t => !t.IsPrivate))
        {
            tab.Host?.Dispose();
            tab.DetachHost();
        }
        CloseTransientPanels();
        ClearPasswords();

        ActiveTab = null;
        ActiveTabId = null;
        CurrentSpaceId = id;
        Settings.ActiveSpace = id;
        _settingsStore.Save();

        LoadSpaceTabs(id, carry);
        SpacesChanged?.Invoke();
        OnPropertyChanged(nameof(CurrentSpace));
        return true;
    }

    /// <summary>
    /// Deletes a space (never Personal): its tabs close, its session file, pins and folders are removed,
    /// and its WebView2 profile with the sign-ins in it goes. The window asks first.
    /// </summary>
    public bool DeleteSpace(Guid id)
    {
        var space = SpaceById(id);
        if (space is null || space.IsFirst) return false;

        if (id == CurrentSpaceId)
        {
            if (!SwitchSpaceCore(Space.FirstId)) return false;
        }

        _sessionStore.Delete(id);
        var pins = _pinsStore.Read();
        if (pins.BySpace.Remove(id))
            _pinsStore.Write(pins);
        _pinFoldersStore.Remove(id);

        var profile = ProfilePolicy.For(space, false);
        Spaces.Remove(space);
        SaveSpaces();
        if (profile.Name is { } name)
        {
            _hostFactory.DeleteProfile(name);
            ProfileRemoved?.Invoke(name);
        }
        SpacesChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Fills the column from a space's session file: tabs (only the selected one gets a page), groups,
    /// pin folders and splits. <paramref name="carry"/> are private tabs that stay on the end.
    /// </summary>
    private void LoadSpaceTabs(Guid space, IReadOnlyList<Tab>? carry)
    {
        _restoring = true;
        try
        {
            var saved = _sessionStore.Read(space);
            var pinsData = _pinsStore.Read();
            var spacePins = pinsData.BySpace.GetValueOrDefault(space) ?? [];

            Tabs.Clear();
            Groups.Clear();
            Splits.Clear();
            PinFolders.Clear();
            foreach (var folder in _pinFoldersStore.Read(space))
                PinFolders.Add(folder);
            foreach (var g in saved.Groups ?? [])
            {
                if (g.Id == Guid.Empty || Groups.Any(x => x.Id == g.Id)) continue;
                Groups.Add(new TabGroup { Id = g.Id, Name = g.Name, Collapsed = g.Collapsed, Colour = g.Colour });
            }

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
                    GroupId = entry.Pin is null && entry.GroupId is { } gid && Groups.Any(g => g.Id == gid) ? gid : null,
                    SpaceId = space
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
                    existing.PinFolderId = FolderOrNull(pinDef.Folder);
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
                        PinTitle = pinDef.Title,
                        PinFolderId = FolderOrNull(pinDef.Folder),
                        SpaceId = space
                    };
                    pinTab.Restore(pinHome, pinDef.Title, pinDef.Name);
                    pinTab.Favicon = _faviconCache.Lookup(pinHome.Host)?.AbsoluteUri;
                    Tabs.Insert(Tabs.Count(t => t.IsPinned), pinTab);
                }
            }

            // A group nobody is in goes.
            for (var i = Groups.Count - 1; i >= 0; i--)
            {
                var id = Groups[i].Id;
                if (Tabs.All(t => t.GroupId != id)) Groups.RemoveAt(i);
            }

            RestoreSplits(saved, bySavedIndex);

            if (Tabs.Count == 0)
            {
                var blank = new Tab { SpaceId = space };
                Tabs.Add(blank);
                foreach (var t in carry ?? []) Tabs.Add(t);
                Select(blank, writeSession: false);
                return;
            }

            Tab? front = null;
            if (saved.Active >= 0 && bySavedIndex.TryGetValue(saved.Active, out var activeByIndex))
            {
                front = activeByIndex;
            }
            front ??= Tabs.FirstOrDefault(t => !t.IsPinned) ?? Tabs[0];

            foreach (var t in carry ?? []) Tabs.Add(t);
            Select(front, writeSession: false);
        }
        finally
        {
            _restoring = false;
        }
    }

    private Guid? FolderOrNull(Guid? folder) =>
        folder is { } id && PinFolders.Any(f => f.Id == id) ? id : null;
}
