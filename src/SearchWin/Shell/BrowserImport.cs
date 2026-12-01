using SearchWin.Import;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Bring Things Over: bookmarks, history and open tabs from Chrome and Edge, bookmarks from Firefox, and Arc's
/// spaces and pins. Importing the same thing again adds nothing.
/// </summary>
public sealed partial class Browser
{
    public string ImportNotice { get; private set; } = "";

    /// <summary>Runs one import by source name: chrome, edge, firefox or arc, from the places they keep things.</summary>
    public async Task<ImportSummary> ImportFromAsync(string source)
    {
        var result = await Task.Run(() => source switch
        {
            "chrome" => ImportFromChromium("Chrome", ImportSources.ChromeRoot),
            "edge" => ImportFromChromium("Edge", ImportSources.EdgeRoot),
            "firefox" => ImportFromFirefox(ImportSources.FirefoxRoot),
            "arc" => ImportFromArcFile(ImportSources.ArcSidebarFile()),
            _ => new ImportSummary(Problem: "Unknown source.")
        });
        FinishImport(result);
        return result;
    }

    private void FinishImport(ImportSummary result)
    {
        ImportNotice = result.Describe();
        ExtrasChanged?.Invoke();
    }

    public ImportSummary ImportFromChromium(string label, string userData)
    {
        var profiles = ImportSources.ChromiumProfiles(userData);
        if (profiles.Count == 0) return new ImportSummary(Problem: $"{label} was not found on this computer.");
        var service = new ImportService(_bookmarksStore, _historyStore);
        var total = new ImportSummary();
        foreach (var profile in profiles)
        {
            var tabs = AddImportedTabs(ImportSources.ChromiumOpenTabs(profile));
            total += new ImportSummary(
                Bookmarks: service.AddBookmarks(label, ImportSources.ChromiumBookmarks(profile)),
                History: service.AddHistory(ImportSources.ChromiumHistory(profile)),
                Tabs: tabs);
        }
        return total;
    }

    public ImportSummary ImportFromFirefox(string profilesFolder)
    {
        var profiles = ImportSources.FirefoxProfiles(profilesFolder);
        if (profiles.Count == 0) return new ImportSummary(Problem: "Firefox was not found on this computer.");
        var service = new ImportService(_bookmarksStore, _historyStore);
        var total = new ImportSummary();
        foreach (var profile in profiles)
            total += new ImportSummary(Bookmarks: service.AddBookmarks("Firefox", ImportSources.FirefoxBookmarks(profile)));
        return total;
    }

    /// <summary>Open tabs come in asleep (no page is made for them) and only for addresses not already open.</summary>
    private int AddImportedTabs(IEnumerable<Uri> urls)
    {
        var added = 0;
        foreach (var url in urls)
        {
            if (Tabs.Any(t => (t.Url ?? t.PendingUrl) is { } u && Tab.SamePage(url, u))) continue;
            NewTab(url, foreground: false);
            added++;
        }
        return added;
    }

    public ImportSummary ImportFromArcFile(string? file)
    {
        if (file is null || ArcSidebar.Read(file) is not { } data)
            return new ImportSummary(Problem: "Arc's sidebar file (StorableSidebar.json) was not found.");
        return ImportArc(data);
    }

    /// <summary>
    /// Arc's spaces become spaces (matched by name, so again adds none) and its pins become pins, folders kept.
    /// With Spaces off everything goes into the one space there is.
    /// </summary>
    public ImportSummary ImportArc(ArcSidebarData data)
    {
        int spaces = 0, pins = 0;
        var pinData = _pinsStore.Read();

        int AddPins(Guid space, IEnumerable<ArcNode> nodes)
        {
            var list = pinData.BySpace.TryGetValue(space, out var l) ? l : pinData.BySpace[space] = [];
            var folders = _pinFoldersStore.Read(space);
            var added = 0;

            void Walk(IEnumerable<ArcNode> level, Guid? folder)
            {
                foreach (var node in level)
                {
                    if (node.Item is { } item)
                    {
                        if (list.Any(p => string.Equals(p.Home, item.Url.AbsoluteUri, StringComparison.OrdinalIgnoreCase))) continue;
                        var host = item.Url.Host.StartsWith("www.", StringComparison.Ordinal) ? item.Url.Host[4..] : item.Url.Host;
                        list.Add(new PinDef
                        {
                            Id = Guid.NewGuid(), Letter = host.Length > 0 ? char.ToUpperInvariant(host[0]).ToString() : "•",
                            Home = item.Url.AbsoluteUri, Title = item.Title, Folder = folder
                        });
                        added++;
                    }
                    else if (node.Folder is { } name && node.Children is { } kids)
                    {
                        var f = folders.FirstOrDefault(x => x.Name == name && x.Parent == folder);
                        if (f is null) folders.Add(f = new PinFolder { Name = name, Parent = folder });
                        Walk(kids, f.Id);
                    }
                }
            }

            Walk(nodes, null);
            _pinFoldersStore.Write(space, folders);
            return added;
        }

        foreach (var arc in data.Spaces)
        {
            Guid target;
            if (SpacesEnabled)
            {
                var existing = Spaces.FirstOrDefault(s => string.Equals(s.Name, arc.Name, StringComparison.Ordinal));
                if (existing is null) spaces++;
                target = (existing ?? AddSpace(arc.Name, sharesSignIns: arc.Profile == "Default")).Id;
            }
            else
            {
                target = Space.FirstId;
            }
            pins += AddPins(target, arc.Pinned);
        }

        if (data.Favorites.Count > 0)
            pins += AddPins(Space.FirstId, data.Favorites.Select(i => new ArcNode(i, null, null)));

        _pinsStore.Write(pinData);
        ReloadSpaceTabs();
        return new ImportSummary(Spaces: spaces, Pins: pins);
    }

    /// <summary>Reads the front space's tabs and pins again from their files (after an import wrote to them).</summary>
    private void ReloadSpaceTabs()
    {
        FlushSession();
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
        LoadSpaceTabs(CurrentSpaceId, carry);
        SpacesChanged?.Invoke();
    }
}
