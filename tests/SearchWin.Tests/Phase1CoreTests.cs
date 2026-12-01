using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Shell;
using SearchWin.Store;
using SearchWin.Tabs;
using Xunit;

namespace SearchWin.Tests;

public sealed class Phase1CoreTests
{
    [Fact]
    public void P1_01_PaletteTokensAndNoColorLiteralsOutsideDesign()
    {
        // Verify all 10 SPEC §4 tokens exist as distinct light/dark pairs
        var tokens = new[]
        {
            Palette.Ground, Palette.Ink, Palette.Muted, Palette.Faint,
            Palette.Hairline, Palette.Wash, Palette.Hover, Palette.Frame,
            Palette.Safe, Palette.Unsafe
        };
        foreach (var pair in tokens)
        {
            Assert.NotEqual(pair.Light, pair.Dark);
        }

        var repoRoot = FindRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src", "SearchWin");
        var colorPattern = new Regex(@"#[0-9a-fA-F]{6}|Color\.FromArgb", RegexOptions.Compiled);

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".js", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".css", StringComparison.OrdinalIgnoreCase))
                continue;

            var normalized = file.Replace('\\', '/');
            if (normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("/Design/", StringComparison.OrdinalIgnoreCase))
                continue;

            var content = File.ReadAllText(file);
            Assert.False(colorPattern.IsMatch(content), $"Color literal found outside Design/ in {file}");
        }
    }

    [Fact]
    public async Task P1_02_SecondLaunchPassesUrlToRunningInstanceAndExits()
    {
        var channel = "SearchWin_Test_" + Guid.NewGuid().ToString("N");
        string? received = null;
        var tcs = new TaskCompletionSource<string>();

        using var primary = new SingleInstanceCoordinator(channel);
        primary.MessageReceived += msg =>
        {
            received = msg;
            tcs.TrySetResult(msg);
        };

        var primaryStarted = await primary.TryStartOrRedirectAsync([]);
        Assert.True(primaryStarted);

        using var secondary = new SingleInstanceCoordinator(channel);
        var secondaryIsPrimary = await secondary.TryStartOrRedirectAsync(["https://example.com/from-second"]);
        Assert.False(secondaryIsPrimary); // Second process exits immediately

        var delivered = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("https://example.com/from-second", delivered);
        Assert.Equal("https://example.com/from-second", received);
    }

    [Fact]
    public void P1_03_ClosingSelectedTabSelectsNeighborBelowOrAbove()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);

        var t1 = browser.NewTab(new Uri("https://one.example.com"));
        var t2 = browser.NewTab(new Uri("https://two.example.com"));
        var t3 = browser.NewTab(new Uri("https://three.example.com"));

        // Close middle tab (t2) -> selects neighbor below (t3)
        browser.Select(t2);
        browser.CloseTab(t2);
        Assert.Equal(t3.Id, browser.ActiveTabId);

        // Close last tab (t3) -> selects neighbor above (t1)
        browser.CloseTab(t3);
        Assert.Equal(t1.Id, browser.ActiveTabId);
    }

    [Fact]
    public void P1_04_Restore30TabsCreatesExactlyOneHost()
    {
        using var store = new TempStoreFolder();
        var sessionStore = new SessionStore(store.Path);

        var entries = Enumerable.Range(1, 30)
            .Select(i => new SessionEntry
            {
                Url = $"https://site{i}.example.com",
                Title = $"Site {i}"
            })
            .ToList();

        sessionStore.Write(new SessionShape { Tabs = entries, Active = 4 }, SessionStore.FirstSpaceId);

        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);
        browser.RestoreSession();

        Assert.Equal(30, browser.Tabs.Count);
        Assert.Equal(1, browser.CreatedHostCount);
        Assert.Equal(1, browser.AwakeTabCount);
        Assert.Equal(browser.Tabs[4].Id, browser.ActiveTabId);
        Assert.True(browser.Tabs[4].IsAwake);
        Assert.False(browser.Tabs[0].IsAwake);
    }

    [Fact]
    public void P1_04_SelectingLazyTabCreatesHostAndLoadsSavedUrl()
    {
        using var store = new TempStoreFolder();
        var sessionStore = new SessionStore(store.Path);
        sessionStore.Write(new SessionShape
        {
            Tabs =
            [
                new SessionEntry { Url = "https://first.example.com", Title = "First" },
                new SessionEntry { Url = "https://second.example.com/path", Title = "Second" }
            ],
            Active = 0
        }, SessionStore.FirstSpaceId);

        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);
        browser.RestoreSession();

        Assert.Equal(1, browser.CreatedHostCount);
        var lazyTab = browser.Tabs[1];
        Assert.False(lazyTab.IsAwake);

        browser.Select(lazyTab);
        Assert.Equal(2, browser.CreatedHostCount);
        Assert.True(lazyTab.IsAwake);
        var mockHost = Assert.IsType<MockTabHost>(lazyTab.Host);
        Assert.Contains(new Uri("https://second.example.com/path"), mockHost.NavigatedUrls);
    }

    [Fact]
    public void P1_06_SuggestionsFromHistoryAndOpenTabsTop6AndArrowReturn()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);

        // Seed history with 5 matching entries (fuzzy on host + title)
        for (var i = 1; i <= 5; i++)
        {
            browser.History.RecordVisit(
                new Uri($"https://alpha{i}.example.com/docs"),
                $"Alpha Documentation {i}",
                DateTimeOffset.UtcNow.AddMinutes(-i),
                persist: false);
        }

        // Seed 3 open tabs matching "alpha"
        var openAlpha1 = browser.NewTab(new Uri("https://open1.example.org/alpha"));
        openAlpha1.Title = "Open Alpha Tab 1";
        var openAlpha2 = browser.NewTab(new Uri("https://open2.example.org/alpha"));
        openAlpha2.Title = "Open Alpha Tab 2";
        var current = browser.NewTab(new Uri("https://current.example.org"));
        browser.Select(current);

        browser.EditAddress();
        browser.UpdateTypedText("alpha");

        Assert.Equal(6, browser.Offers.Count);
        Assert.Contains(browser.Offers, o => o.Kind == SuggestionKind.Visited);
        Assert.Contains(browser.Offers, o => o.Kind == SuggestionKind.Open);

        // Walk down to second suggestion, then up back to first, then Return
        browser.WalkSuggestion(1);
        Assert.Equal(0, browser.PickedIndex);
        browser.WalkSuggestion(1);
        Assert.Equal(1, browser.PickedIndex);
        browser.WalkSuggestion(-1);
        Assert.Equal(0, browser.PickedIndex);

        var expectedUrl = browser.Offers[0].Url;
        browser.SubmitOmnibox();

        Assert.False(browser.IsOmniboxOpen);
        Assert.Equal(expectedUrl, browser.ActiveTab?.Url);
    }

    [Fact]
    public void P1_06_NoNetworkRequestWhileTyping()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var handler = new RecordingHttpMessageHandler();
        using var browser = new Browser(factory, store.Path, handler);

        var tab = browser.NewTab(new Uri("https://start.example.com"));
        var initialNavCount = ((MockTabHost)tab.Host!).NavigatedUrls.Count;

        browser.EditAddress();
        foreach (var prefix in new[] { "g", "gi", "git", "gith", "githu", "github" })
        {
            browser.UpdateTypedText(prefix);
        }

        Assert.Equal(0, handler.RequestCount);
        Assert.Equal(initialNavCount, ((MockTabHost)tab.Host!).NavigatedUrls.Count);
    }

    [Fact]
    public void P1_07_WindowOpenFromUserClickOpensTabAfterCurrent()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);

        var t1 = browser.NewTab(new Uri("https://first.example.com"));
        var t2 = browser.NewTab(new Uri("https://second.example.com"));
        var t3 = browser.NewTab(new Uri("https://third.example.com"));
        browser.Select(t1);

        var opened = browser.HandleNewWindowRequest(t1, "https://popup.example.com/page", isUserInitiated: true);
        Assert.NotNull(opened);
        Assert.Equal(1, browser.Tabs.IndexOf(opened!));
        Assert.Equal(opened.Id, browser.ActiveTabId);
        Assert.Equal(t1.Id, opened.OpenerId);
        Assert.Equal(t2.Id, browser.Tabs[2].Id);
        Assert.Equal(t3.Id, browser.Tabs[3].Id);

        // Non-user-initiated popup is blocked
        var blocked = browser.HandleNewWindowRequest(t1, "https://ad.example.com", isUserInitiated: false);
        Assert.Null(blocked);
    }

    [Fact]
    public void P1_08_CtrlWOnPinReturnsHomeAndDeselects()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);

        var homeUrl = new Uri("https://mail.example.com/inbox");
        var pin = browser.NewTab(homeUrl);
        browser.PinTab(pin);

        var other = browser.NewTab(new Uri("https://docs.example.com"));
        browser.Select(pin);

        // Navigate the pin away from its home
        browser.NavigateTab(pin, new Uri("https://mail.example.com/thread/42"));
        Assert.Equal(new Uri("https://mail.example.com/thread/42"), pin.Url);

        // Ctrl+W (CloseFront) must NOT remove the pin; it resets it to home and deselects it
        Commands.Named("file.closeTab")!.Execute(browser);

        Assert.Contains(pin, browser.Tabs);
        Assert.True(pin.IsPinned);
        Assert.Equal(homeUrl, pin.Url);
        Assert.NotEqual(pin.Id, browser.ActiveTabId);
        Assert.Equal(other.Id, browser.ActiveTabId);
    }

    [Fact]
    public void P1_08_PinsJsonRoundTripPreservesUnknownFields()
    {
        using var store = new TempStoreFolder();
        var pinsPath = Path.Combine(store.Path, "pins.json");
        var spaceId = SessionStore.FirstSpaceId;
        var pinId = Guid.NewGuid();
        var folderId = Guid.NewGuid();
        var pairId = Guid.NewGuid();

        var inputJson = $$"""
        {
          "{{spaceId}}": [
            {
              "id": "{{pinId}}",
              "letter": "G",
              "home": "https://github.com",
              "title": "GitHub",
              "name": "Code",
              "listed": true,
              "folder": "{{folderId}}",
              "pair": "{{pairId}}",
              "titled": true,
              "futureField": "keep-me",
              "futureNumber": 42
            }
          ],
          "shared": [
            {
              "id": "{{Guid.NewGuid()}}",
              "letter": "M",
              "home": "https://mail.example.com",
              "title": "Mail",
              "extraFlag": true
            }
          ],
          "shared:00000000-0000-0000-0000-000000000099": [
            {
              "id": "{{Guid.NewGuid()}}",
              "letter": "W",
              "home": "https://work.example.com",
              "title": "Work"
            }
          ]
        }
        """;

        File.WriteAllText(pinsPath, inputJson);

        var pinsStore = new PinsStore(store.Path);
        var loaded = pinsStore.Read();
        pinsStore.Write(loaded);

        var roundTrippedJson = File.ReadAllText(pinsPath);
        using var doc = JsonDocument.Parse(roundTrippedJson);

        var spaceArr = doc.RootElement.GetProperty(spaceId.ToString());
        Assert.Equal(1, spaceArr.GetArrayLength());
        var firstPin = spaceArr[0];
        Assert.Equal("keep-me", firstPin.GetProperty("futureField").GetString());
        Assert.Equal(42, firstPin.GetProperty("futureNumber").GetInt32());
        Assert.Equal("Code", firstPin.GetProperty("name").GetString());
        Assert.True(firstPin.GetProperty("listed").GetBoolean());
        Assert.Equal(folderId, firstPin.GetProperty("folder").GetGuid());
        Assert.Equal(pairId, firstPin.GetProperty("pair").GetGuid());
        Assert.True(firstPin.GetProperty("titled").GetBoolean());

        var sharedArr = doc.RootElement.GetProperty("shared");
        Assert.True(sharedArr[0].GetProperty("extraFlag").GetBoolean());
        Assert.True(doc.RootElement.TryGetProperty("shared:00000000-0000-0000-0000-000000000099", out _));
    }

    [Fact]
    public async Task P1_09_TabOrSelectionChangeWritesSessionWithinOneSecond()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path) { SessionDebounceMs = 150 };

        var t1 = browser.NewTab(new Uri("https://one.example.com"));
        var t2 = browser.NewTab(new Uri("https://two.example.com"));
        browser.Select(t1);

        var sessionFile = Path.Combine(store.Path, "session.json");
        var deadline = DateTime.UtcNow.AddSeconds(1);
        while (!File.Exists(sessionFile) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(30);
        }

        Assert.True(File.Exists(sessionFile), "session.json should be written within 1 s");
        var written = new SessionStore(store.Path).Read(SessionStore.FirstSpaceId);
        Assert.Equal(2, written.Tabs.Count);
        Assert.Equal(0, written.Active);

        // Change selection and verify rewrite within 1 s
        browser.Select(t2);
        await Task.Delay(400);
        var updated = new SessionStore(store.Path).Read(SessionStore.FirstSpaceId);
        Assert.Equal(1, updated.Active);
    }

    [Fact]
    public void P1_09_SessionRoundTripWithPinsNamedTabsAndSelection()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        var pinId = Guid.Empty;
        var homeUrl = new Uri("https://pinned.example.com/home");

        using (var browser = new Browser(factory, store.Path))
        {
            var pin = browser.NewTab(homeUrl);
            pin.Title = "Pinned Home";
            browser.PinTab(pin);
            pinId = pin.PinId!.Value;

            var named = browser.NewTab(new Uri("https://docs.example.com"));
            named.Title = "Long Docs Title";
            named.Name = "My Docs";

            var third = browser.NewTab(new Uri("https://news.example.com"));
            third.Title = "News";

            browser.Select(named);
            browser.FlushSession();
        }

        using (var restoredBrowser = new Browser(new MockTabHostFactory(), store.Path))
        {
            restoredBrowser.RestoreSession();

            Assert.Equal(3, restoredBrowser.Tabs.Count);
            Assert.True(restoredBrowser.Tabs[0].IsPinned);
            Assert.Equal(homeUrl, restoredBrowser.Tabs[0].Home);
            Assert.Equal("My Docs", restoredBrowser.Tabs[1].Name);
            Assert.Equal(restoredBrowser.Tabs[1].Id, restoredBrowser.ActiveTabId);
            Assert.Equal(pinId, restoredBrowser.Tabs[0].PinId);
            Assert.False(restoredBrowser.Tabs[2].IsPinned);
        }
    }

    [Fact]
    public void P1_09_WriteIsAtomicReplacesInPlaceAndLeavesNoTempFiles()
    {
        using var store = new TempStoreFolder();
        var file = Path.Combine(store.Path, "session.json");

        AtomicFile.WriteAllBytes(file, "first"u8.ToArray());
        using (var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            // A reader that opened the file before an update sees one whole version, never a partial one.
            AtomicFile.WriteAllBytes(file, "second version"u8.ToArray());
            using var text = new StreamReader(reader);
            Assert.Equal("first", text.ReadToEnd());
        }

        Assert.Equal("second version", File.ReadAllText(file));
        Assert.Equal(["session.json"], Directory.GetFiles(store.Path).Select(f => Path.GetFileName(f)).ToArray());
    }

    [Fact]
    public void P1_04_RestoredTabShowsCachedFaviconWithoutWakingAHost()
    {
        using var store = new TempStoreFolder();
        new FaviconCache(store.Path).Save("cached.example.com", [0x89, 0x50, 0x4E, 0x47]);
        new SessionStore(store.Path).Write(new SessionShape
        {
            Tabs =
            [
                new SessionEntry { Url = "https://front.example.com", Title = "Front" },
                new SessionEntry { Url = "https://cached.example.com/a", Title = "Cached Title" }
            ],
            Active = 0
        });

        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);
        browser.RestoreSession();

        var lazy = browser.Tabs[1];
        Assert.False(lazy.IsAwake);
        Assert.Equal("Cached Title", lazy.Title);
        Assert.NotNull(lazy.Favicon);
        Assert.EndsWith("cached.example.com.png", lazy.Favicon, StringComparison.Ordinal);
        Assert.Null(browser.Tabs[0].Favicon); // nothing cached: the column shows the host's first letter
        Assert.Equal("F", browser.Tabs[0].Monogram);
        Assert.Equal(1, browser.CreatedHostCount);
    }

    [Fact]
    public void P1_09_CorruptSessionQuarantinedAndStartsWithBlankTab()
    {
        using var store = new TempStoreFolder();
        var sessionFile = Path.Combine(store.Path, "session.json");
        File.WriteAllText(sessionFile, "{ this is invalid json !!!");

        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);
        browser.RestoreSession();

        Assert.Single(browser.Tabs);
        Assert.True(browser.Tabs[0].IsBlank);
        Assert.False(File.Exists(sessionFile));

        var quarantined = Directory.GetFiles(store.Path, "session.unreadable-*.json");
        Assert.Single(quarantined);
    }

    [Fact]
    public void P1_09_CtrlShiftTReopensClosedTabsReverseOrderCap20()
    {
        using var store = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);

        var anchor = browser.NewTab(new Uri("https://anchor.example.com"));
        var created = new List<Tab>();
        for (var i = 1; i <= 25; i++)
        {
            created.Add(browser.NewTab(new Uri($"https://closed{i}.example.com")));
        }

        foreach (var tab in created)
        {
            browser.CloseTab(tab);
        }

        Assert.Equal(Browser.MaxClosedTabHistory, browser.ClosedTabCount);
        Assert.Single(browser.Tabs);
        Assert.Equal(anchor.Id, browser.Tabs[0].Id);

        // Reopen in reverse order (25 down to 6); 1..5 were evicted by cap of 20
        for (var expected = 25; expected >= 6; expected--)
        {
            Assert.True(browser.Reopen());
            Assert.Equal($"https://closed{expected}.example.com", Address.Format(browser.ActiveTab!.Url!));
        }

        Assert.False(browser.Reopen());
    }

    [Fact]
    public void P1_10_AllShortcutsRegisteredAndUnique()
    {
        var requiredKeys = new List<KeyCombo>
        {
            new("t"),
            new("w"),
            new("t", Shift: true),
            new("l"),
            new("k"),
            new("1"), new("2"), new("3"), new("4"), new("5"),
            new("6"), new("7"), new("8"), new("9"),
            new("[", Shift: true),
            new("]", Shift: true),
            new("tab"),
            new("tab", Shift: true),
            new("s"),
            new("s", Shift: true),
            new("d"),
            new("f"),
            new("c", Shift: true),
            new("v", Shift: true),
            new("p"),
            new(","),
            new("r"),
            new("r", Shift: true),
            new("["),
            new("]"),
            new("escape", Ctrl: false)
        };

        // Ensure every key has a unique command and no two commands share a key
        var keys = Commands.All
            .Where(c => c.DefaultKey.HasValue)
            .Select(c => c.DefaultKey!.Value.Normalize())
            .ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());

        foreach (var req in requiredKeys)
        {
            var matched = Commands.Match(req);
            Assert.NotNull(matched);
        }
    }

    [Fact]
    public void P1_10_EveryDefaultKeyReachesTheCommandTableFromAPage()
    {
        // Keys pressed inside a page come through page_keys.js, which reports "ctrl+shift+t" style names.
        var names = Commands.BridgeNames();
        foreach (var expected in new[]
        {
            "ctrl+t", "ctrl+w", "ctrl+shift+t", "ctrl+l", "ctrl+k", "ctrl+1", "ctrl+9",
            "ctrl+shift+[", "ctrl+shift+]", "ctrl+tab", "ctrl+shift+tab", "ctrl+s", "ctrl+shift+s",
            "ctrl+d", "ctrl+f", "ctrl+shift+c", "ctrl+shift+v", "ctrl+p", "ctrl+,", "ctrl+r",
            "ctrl+shift+r", "ctrl+[", "ctrl+]", "escape", "alt+left", "alt+right"
        })
        {
            Assert.Contains(expected, names);
            Assert.NotNull(Commands.MatchBridgeName(expected));
        }

        var script = SearchWin.Assets.Scripts.ScriptLoader.Load("page_keys.js");
        Assert.Contains("__TABLE__", script);
        Assert.Contains("__NONCE__", script);
    }

    [Fact]
    public void P1_10_DoubleClickTabAndCopyTabAddressCopyUrlWithoutWakingLazyTabs()
    {
        using var store = new TempStoreFolder();
        new SessionStore(store.Path).Write(new SessionShape
        {
            Tabs =
            [
                new SessionEntry { Url = "https://front.example.com/a", Title = "Front" },
                new SessionEntry { Url = "https://lazy.example.com/b?x=1", Title = "Lazy" }
            ],
            Active = 0
        });

        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, store.Path);
        var copied = new List<string>();
        browser.CopyTextRequested += copied.Add;
        browser.RestoreSession();

        var front = browser.Tabs[0];
        var lazy = browser.Tabs[1];
        Assert.False(lazy.IsAwake);

        // Double-clicking a normal tab copies its formatted URL (including lazy/inactive tabs without waking them).
        browser.DoubleClickTab(front);
        browser.DoubleClickTab(lazy);
        Assert.Equal(["https://front.example.com/a", "https://lazy.example.com/b?x=1"], copied);
        Assert.False(lazy.IsAwake);

        // Blank tab copies nothing.
        var blank = browser.NewTab();
        Assert.False(browser.CopyTabAddress(blank));
        Assert.Equal(2, copied.Count);

        // Pinned tab: double-click returns home if navigated away, or copies URL if already at home.
        var pinHome = new Uri("https://pin.example.com/home");
        var pin = browser.NewTab(pinHome);
        browser.PinTab(pin);
        browser.NavigateTab(pin, new Uri("https://pin.example.com/away"));

        browser.DoubleClickTab(pin);
        Assert.Equal(pinHome, pin.Url);
        Assert.Equal(2, copied.Count);

        browser.DoubleClickTab(pin);
        Assert.Equal(3, copied.Count);
        Assert.Equal("https://pin.example.com/home", copied[^1]);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SearchWin.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate SearchWin.sln above " + AppContext.BaseDirectory);
    }
}
