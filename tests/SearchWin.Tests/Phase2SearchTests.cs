using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using SearchWin.Assets.Scripts;
using SearchWin.Curtain;
using SearchWin.Design;
using SearchWin.Omnibox;
using SearchWin.Shell;
using SearchWin.Shield;
using SearchWin.Store;
using SearchWin.Tabs;
using Xunit;

namespace SearchWin.Tests;

internal sealed class RecordingScriptSink : IDocumentScriptSink
{
    public List<string> Added { get; } = [];
    public List<string> Removed { get; } = [];

    public Task<string> AddDocumentCreatedAsync(string script)
    {
        Added.Add(script);
        return Task.FromResult("id" + Added.Count);
    }

    public void RemoveDocumentCreated(string id) => Removed.Add(id);
}

internal sealed class FakeClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan by) => Now += by;
}

public sealed class Phase2SearchTests
{
    private static readonly Uri NewsPage = new("https://news.example/story");

    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static JsonElement ReadSettingsFile(string folder)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "settings.json")));
        return doc.RootElement.Clone();
    }

    // ---------------------------------------------------------------- 2.1 Shield: network blocking

    [Fact]
    public void P2_01_BlocksListedDomainAndSubdomainsWhenThirdParty()
    {
        var matcher = ShieldMatcher.Default;
        foreach (var domain in Lists.Unwanted)
        {
            Assert.True(matcher.IsBlocked($"https://{domain}/x.js", "https://news.example/"), domain);
            Assert.True(matcher.IsBlocked($"https://cdn.sub.{domain}:8443/x.js", "https://news.example/"), domain);
            // Same site as the page: first-party, left alone.
            Assert.False(matcher.IsBlocked($"https://{domain}/x.js", $"https://{domain}/"), domain);
        }
    }

    [Fact]
    public void P2_01_MatcherAgreesWithUpstreamRegexPlusThirdParty()
    {
        var matcher = ShieldMatcher.Default;
        foreach (var domain in Lists.Unwanted)
        {
            var regex = new Regex(@"^https?://([^/]+\.)?" + Regex.Escape(domain) + @"[:/]");
            var urls = new[]
            {
                $"https://{domain}/a", $"http://www.{domain}/a", $"https://a.b.{domain}:81/a",
                $"https://not{domain}/a", $"https://{domain}.evil.example/a", $"https://x-{domain}/a",
                $"https://evil.example/{domain}/a", $"https://evil.example/?u={domain}/"
            };
            foreach (var url in urls)
            {
                var expected = regex.IsMatch(url);
                Assert.Equal(expected, matcher.IsBlocked(url, "https://news.example/"));
            }
        }
    }

    [Fact]
    public void P2_01_GoogleTagManagerBlockedFromNewsButNotFromItself()
    {
        var matcher = ShieldMatcher.Default;
        Assert.True(matcher.IsBlocked("https://www.googletagmanager.com/gtm.js", "https://news.example/"));
        Assert.False(matcher.IsBlocked("https://www.googletagmanager.com/gtm.js", "https://googletagmanager.com/"));
    }

    [Fact]
    public void P2_01_NotDoubleclickIsNotBlockedBecauseOnlyWholeLabelsMatch()
    {
        var matcher = ShieldMatcher.Default;
        Assert.False(matcher.IsBlocked("https://notdoubleclick.net/x", "https://news.example/"));
        Assert.True(matcher.IsBlocked("https://ad.doubleclick.net/x", "https://news.example/"));
    }

    [Fact]
    public void P2_01_MatchingAUrlTakesUnder50MicrosecondsOnAverage()
    {
        var matcher = ShieldMatcher.Default;
        var urls = new List<string>(10_000);
        for (var i = 0; i < 10_000; i++)
        {
            urls.Add((i % 4) switch
            {
                0 => $"https://static{i}.{Lists.Unwanted[i % Lists.Unwanted.Count]}/p/{i}.js?x=1",
                1 => $"https://cdn{i}.example-{i % 97}.com/assets/{i}.png",
                2 => $"https://www.site{i % 211}.org/article/{i}",
                _ => $"https://api.vendor{i % 53}.co.uk/v1/items/{i}?q=search"
            });
        }
        var page = "https://news.example/";

        // Warm up the JIT, then time the whole batch.
        foreach (var u in urls.Take(500)) matcher.IsBlocked(u, page);
        var blocked = 0;
        var sw = Stopwatch.StartNew();
        foreach (var u in urls)
            if (matcher.IsBlocked(u, page)) blocked++;
        sw.Stop();

        var averageMicroseconds = sw.Elapsed.TotalMilliseconds * 1000.0 / urls.Count;
        Assert.True(blocked > 2000);
        Assert.True(averageMicroseconds < 50, $"average {averageMicroseconds:F2} us");
    }

    [Fact]
    public void P2_01_YouTubeAdPathsAreBlockedEvenFirstPartyButNotTheVideo()
    {
        var matcher = ShieldMatcher.Default;
        Assert.True(matcher.IsBlocked("https://www.youtube.com/api/stats/ads?ver=2", "https://www.youtube.com/watch?v=1"));
        Assert.True(matcher.IsBlocked("https://www.youtube.com/pagead/viewthroughconversion/1", "https://www.youtube.com/watch?v=1"));
        Assert.False(matcher.IsBlocked("https://www.youtube.com/watch?v=1", "https://www.youtube.com/"));
        Assert.False(matcher.IsBlocked("https://www.youtube.com/youtubei/v1/player?key=1", "https://www.youtube.com/watch?v=1"));
        // YouTube's own blocker test script is let through on YouTube's pages only.
        Assert.False(matcher.IsBlocked("https://static.doubleclick.net/instream/ad_status.js", "https://www.youtube.com/watch?v=1"));
        Assert.True(matcher.IsBlocked("https://static.doubleclick.net/instream/ad_status.js", "https://news.example/"));
    }

    // ---------------------------------------------------------------- 2.2 Shield: cosmetic hiding

    [Fact]
    public void P2_02_StylesheetHasEveryGenericSlotAndSiteSlotsOnlyOnTheirDomains()
    {
        var plain = ShieldCosmetics.Stylesheet("example.org");
        foreach (var slot in Lists.Slots)
            Assert.Contains(slot, plain);
        Assert.DoesNotContain("top-fronts-banner-ad-container", plain);
        Assert.DoesNotContain("shreddit-ad-post", plain);
        Assert.DoesNotContain("headerAd", plain);
        Assert.DoesNotContain("#billboard-wrapper", plain);

        var plainRules = ShieldCosmetics.SelectorsFor("example.org");
        Assert.Single(plainRules);

        Assert.Contains(".top-fronts-banner-ad-container", ShieldCosmetics.Stylesheet("www.theguardian.com"));
        Assert.Contains("#billboard-wrapper", ShieldCosmetics.Stylesheet("independent.co.uk"));
        Assert.Contains(".ad-slot-header__wrapper", ShieldCosmetics.Stylesheet("edition.cnn.com"));
        Assert.Contains(".headerAd, .homePageAdSquare", ShieldCosmetics.Stylesheet("albumoftheyear.org"));
        foreach (var r in Lists.Reddit)
            Assert.Contains(r, ShieldCosmetics.Stylesheet("old.reddit.com"));

        // The plain ".ad" slot belongs to AS and El Pais only.
        Assert.Contains(".ad", ShieldCosmetics.SelectorsFor("as.com"));
        Assert.Contains(".ad", ShieldCosmetics.SelectorsFor("elpais.com"));
        Assert.DoesNotContain(".ad", ShieldCosmetics.SelectorsFor("example.org"));
        Assert.DoesNotContain(".ad", ShieldCosmetics.SelectorsFor("alas.com"));

        // Reddit's rules only on reddit.
        Assert.DoesNotContain(ShieldCosmetics.SelectorsFor("notreddit.com"), s => s.Contains("shreddit-ad-post"));
    }

    [Fact]
    public async Task P2_02_ShieldCssIsRegisteredToRunAtDocumentCreation()
    {
        using var temp = new TempStoreFolder();
        var settings = new AppSettings();
        var policy = new ShieldPolicy(settings, () => { });
        var sink = new RecordingScriptSink();

        await new PageScriptSet().InstallAllAsync(sink, policy, new CurtainStore(temp.Path));

        // The sink only offers registration for document creation, so a script in it runs before any
        // script of the page and before the first frame: no .adsbygoogle box is ever drawn.
        var shield = Assert.Single(sink.Added, s => s.Contains("searchwin-shield"));
        Assert.Contains(".adsbygoogle", shield);
        Assert.Contains("window.__searchWinSheet(\"searchwin-shield\"", shield);
        Assert.DoesNotContain("__DATA__", shield);
        Assert.DoesNotContain("/*__", shield);
        Assert.Contains("\"enabled\":true", shield);
    }

    // ---------------------------------------------------------------- 2.3 Shield: pause and startup

    [Fact]
    public void P2_03_PausedHostIsSavedInSettingsJsonUnderShieldPaused()
    {
        using var temp = new TempStoreFolder();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path);
        var tab = browser.NewTab(new Uri("https://www.shop.example/cart"));

        Assert.True(browser.Blocker.ShouldBlock(new Uri("https://ad.doubleclick.net/x"), new Uri("https://shop.example/")));
        browser.ToggleShieldForActiveSite();

        var saved = ReadSettingsFile(temp.Path);
        var paused = saved.GetProperty("shield").GetProperty("paused").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["shop.example"], paused);
        Assert.False(browser.Blocker.ShouldBlock(new Uri("https://ad.doubleclick.net/x"), new Uri("https://www.shop.example/")));
        Assert.True(browser.Blocker.ShouldBlock(new Uri("https://ad.doubleclick.net/x"), new Uri("https://other.example/")));

        browser.ToggleShieldForActiveSite();
        Assert.True(browser.Blocker.ShouldBlock(new Uri("https://ad.doubleclick.net/x"), new Uri("https://www.shop.example/")));
        Assert.NotNull(tab);
    }

    [Fact]
    public async Task P2_03_PausedSiteGetsAScriptThatDoesNothingThere()
    {
        using var temp = new TempStoreFolder();
        var settings = new AppSettings();
        var policy = new ShieldPolicy(settings, () => { });
        policy.Pause("shop.example", true);
        var sink = new RecordingScriptSink();
        await new PageScriptSet().RefreshAsync(sink, policy, new CurtainStore(temp.Path));
        Assert.Contains(sink.Added, s => s.Contains("\"paused\":[\"shop.example\"]"));
    }

    [Fact]
    public void P2_03_FirstNavigationWaitsForShieldButNoMoreThanOneSecond_Scheduled()
    {
        var scheduled = new List<(TimeSpan Delay, Action Run)>();
        var policy = new ShieldPolicy(new AppSettings(), () => { }, (d, a) => scheduled.Add((d, a)));
        policy.BeginPreparing();

        var loads = 0;
        policy.WhenReady(() => loads++);
        policy.WhenReady(() => loads++);

        Assert.Equal(0, loads);
        var timer = Assert.Single(scheduled);
        Assert.Equal(TimeSpan.FromSeconds(1), timer.Delay);

        // One second passes without the list being ready: the loads go anyway.
        timer.Run();
        Assert.Equal(2, loads);

        // After that nothing waits again, even while "preparing".
        policy.WhenReady(() => loads++);
        Assert.Equal(3, loads);
    }

    [Fact]
    public void P2_03_FirstNavigationGoesAsSoonAsShieldIsReady()
    {
        var scheduled = new List<(TimeSpan Delay, Action Run)>();
        var policy = new ShieldPolicy(new AppSettings(), () => { }, (d, a) => scheduled.Add((d, a)));
        policy.BeginPreparing();
        var loads = 0;
        policy.WhenReady(() => loads++);
        Assert.Equal(0, loads);

        policy.MarkReady();
        Assert.Equal(1, loads);

        // The one-second timer firing later changes nothing.
        scheduled[0].Run();
        Assert.Equal(1, loads);
    }

    [Fact]
    public void P2_03_NothingWaitsWhenShieldIsOffOrNotPreparing()
    {
        var off = new ShieldPolicy(new AppSettings { Shielded = false }, () => { });
        off.BeginPreparing();
        var ran = false;
        off.WhenReady(() => ran = true);
        Assert.True(ran);

        var idle = new ShieldPolicy(new AppSettings(), () => { });
        ran = false;
        idle.WhenReady(() => ran = true);
        Assert.True(ran);
    }

    [Fact]
    public async Task P2_03_WaitIsOneSecondOnTheRealClock()
    {
        var policy = new ShieldPolicy(new AppSettings(), () => { });
        policy.BeginPreparing();
        var done = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = Stopwatch.StartNew();
        policy.WhenReady(() => done.TrySetResult(sw.Elapsed));

        var waited = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.InRange(waited.TotalMilliseconds, 800, 2500);
    }

    [Fact]
    public async Task P2_03_TurningShieldOffStopsBlockingFromTheNextRequestWithoutARestart()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, temp.Path);
        browser.NewTab(new Uri("https://news.example/"));
        var host = factory.CreatedHosts[0];

        var tracker = new Uri("https://www.google-analytics.com/collect");
        Assert.True(browser.Blocker.ShouldBlock(tracker, NewsPage));

        SettingsCatalog.Apply(browser, "shield.enabled", Json("false"));
        Assert.False(browser.Blocker.ShouldBlock(tracker, NewsPage));
        Assert.False(ReadSettingsFile(temp.Path).GetProperty("shielded").GetBoolean());
        // Open pages are told, so their next document gets a script with Shield off.
        Assert.Equal(1, host.RefreshScriptsCount);

        var sink = new RecordingScriptSink();
        await new PageScriptSet().RefreshAsync(sink, browser.Blocker, browser.Veils);
        Assert.Contains(sink.Added, s => s.Contains("\"enabled\":false"));

        SettingsCatalog.Apply(browser, "shield.enabled", Json("true"));
        Assert.True(browser.Blocker.ShouldBlock(tracker, NewsPage));
    }

    // ---------------------------------------------------------------- 2.4 Hide Elements

    private static Browser BrowserWithTab(TempStoreFolder temp, MockTabHostFactory factory, string url, Func<DateTimeOffset>? clock = null)
    {
        var browser = new Browser(factory, temp.Path, clock: clock);
        browser.NewTab(new Uri(url));
        return browser;
    }

    [Fact]
    public void P2_04_HiddenElementIsSavedAsAVeilUnderItsHostInHiddenJson()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://www.example.com/news");

        // What the picker posts, as the host receives it.
        var message = Json("""
            {"type":"veil","selector":"#cookie-banner","label":"Cookie banner","note":"1200x90 · bottom centre","print":"","family":""}
            """);
        browser.HandlePageMessage(browser.ActiveTab!, message);

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "hidden.json")));
        var list = doc.RootElement.GetProperty("example.com");
        Assert.Equal(1, list.GetArrayLength());
        var veil = list[0];
        Assert.Equal("#cookie-banner", veil.GetProperty("selector").GetString());
        Assert.Equal("Cookie banner", veil.GetProperty("label").GetString());
        Assert.Equal("1200x90 · bottom centre", veil.GetProperty("note").GetString());
        Assert.True(veil.TryGetProperty("date", out var date));
        Assert.True(DateTimeOffset.TryParse(date.GetString(), out _));
        Assert.False(veil.TryGetProperty("print", out _));

        // A second store reading the same folder sees it (it survives a restart).
        var again = new CurtainStore(temp.Path);
        Assert.Equal("#cookie-banner", Assert.Single(again.VeilsOn("example.com")).Selector);
    }

    [Fact]
    public async Task P2_04_SavedSelectorsAreRegisteredAtDocumentCreationAsDisplayNone()
    {
        using var temp = new TempStoreFolder();
        var store = new CurtainStore(temp.Path);
        store.Hide(new Veil { Selector = "#cookie-banner", Label = "Cookie banner" }, "example.com");
        store.Hide(new Veil { Selector = "div.promo", Label = "Promo", Print = "div\n\nhello world today", Family = "div.promo" }, "example.com");
        store.Hide(new Veil { Selector = "#other", Label = "Other" }, "other.org");

        var sink = new RecordingScriptSink();
        await new PageScriptSet().RefreshAsync(sink, new ShieldPolicy(new AppSettings(), () => { }), store);

        var script = Assert.Single(sink.Added, s => s.Contains("searchwin-veil"));
        // The rule is in the script that runs when the document is created, so the element has
        // display:none before the first frame is drawn; nothing is applied by waiting for the DOM.
        Assert.Contains("display: none !important", script);
        Assert.Contains("#cookie-banner", script);
        Assert.Contains("window.__searchWinApplyVeils(css)", script);
        Assert.DoesNotContain("__MAP__", script);

        var css = store.Css("example.com");
        Assert.Contains(":is(#cookie-banner)", css);
        Assert.Contains("searchwin-guard", css);
        Assert.DoesNotContain("#other", css);
    }

    [Fact]
    public void P2_04_AVeilThatMatchesNothingOrCannotBeParsedNeverThrowsAndTheRestStillApply()
    {
        using var temp = new TempStoreFolder();
        var store = new CurtainStore(temp.Path);
        store.Hide(new Veil { Selector = "#gone-since-the-redesign", Label = "Gone" }, "example.com");
        store.Hide(new Veil { Selector = "div[unclosed", Label = "Broken" }, "example.com");
        store.Hide(new Veil { Selector = "} body { display:none", Label = "Escape attempt" }, "example.com");
        store.Hide(new Veil { Selector = "x */ y", Label = "Comment end" }, "example.com");
        store.Hide(new Veil { Selector = ".still-here", Label = "Still here" }, "example.com");

        var css = store.Css("example.com");

        // Each selector stands alone in its own rule; one that could break out of its rule is left out.
        Assert.Contains(":is(#gone-since-the-redesign)", css);
        Assert.Contains(":is(.still-here)", css);
        Assert.DoesNotContain("body { display:none", css);
        Assert.DoesNotContain("x */ y", css);
        var rules = css.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(rules, r => Assert.Equal(1, r.Split("{").Length - 1));
        Assert.Equal(3, rules.Length);

        // Building the page script from it doesn't throw either.
        Assert.False(string.IsNullOrEmpty(store.MapJson()));
    }

    [Fact]
    public void P2_04_HidingInOneTabHidesItInEveryOpenTabOfTheSameSiteAtOnce()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/a");
        var second = browser.NewTab(new Uri("https://www.example.com/b"));
        var third = browser.NewTab(new Uri("https://elsewhere.org/"));
        var hosts = factory.CreatedHosts;
        Assert.Equal(3, hosts.Count);

        browser.HandlePageMessage(second, Json("""{"type":"veil","selector":"#popup","label":"Popup"}"""));

        Assert.Contains(hosts[0].Scripts, s => s.Contains("__searchWinApplyVeils") && s.Contains("#popup"));
        Assert.Contains(hosts[1].Scripts, s => s.Contains("__searchWinApplyVeils") && s.Contains("#popup"));
        Assert.DoesNotContain(hosts[2].Scripts, s => s.Contains("__searchWinApplyVeils"));
        // Every page also gets the new document-created script for its next load.
        Assert.All(hosts, h => Assert.Equal(1, h.RefreshScriptsCount));
        Assert.NotNull(third);
    }

    [Fact]
    public void P2_04_UndoBringsAnItemBackAtOnceAndTheListShowsLabelAndDate()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/a");
        var tab = browser.ActiveTab!;
        browser.HandlePageMessage(tab, Json("""{"type":"veil","selector":"#one","label":"One"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"veil","selector":"#two","label":"Two"}"""));

        browser.ToggleHiddenPanel();
        Assert.True(browser.HiddenPanelOpen);
        Assert.Equal(["One", "Two"], browser.HereVeils.Select(v => v.Label));
        Assert.All(browser.HereVeils, v => Assert.True(v.Date > DateTimeOffset.UtcNow.AddMinutes(-1)));

        var scriptsBefore = factory.CreatedHosts[0].Scripts.Count;
        browser.RestoreVeil(browser.HereVeils[0]);

        Assert.Equal(["Two"], browser.HereVeils.Select(v => v.Label));
        Assert.DoesNotContain("#one", browser.Veils.Css("example.com"));
        // The open page is told straight away.
        Assert.True(factory.CreatedHosts[0].Scripts.Count > scriptsBefore);
        Assert.DoesNotContain("#one", factory.CreatedHosts[0].Scripts[^1]);

        browser.RestoreAllHere();
        Assert.Empty(browser.HereVeils);
        Assert.Empty(browser.Veils.VeilsOn("example.com"));
    }

    // ---------------------------------------------------------------- 2.5 Reading mode

    [Fact]
    public void P2_05_APageWithoutAnArticleShowsANoteInsteadOfAnEmptyPage()
    {
        var script = ScriptLoader.Load("reader.js");
        // When no part of the page carries enough prose, the reader draws the note and says "none".
        Assert.Matches(new Regex(@"if \(!article\) \{[\s\S]*?No article on this page|NOTE = ""No article on this page"""), script);
        Assert.Matches(new Regex(@"if \(!article\) \{[\s\S]*?present\([\s\S]*?return ""none:"""), script);

        var parsed = ReaderResult.Parse("\"none:120\"");
        Assert.Equal(ReaderOutcome.NoArticle, parsed.Outcome);
        Assert.Equal(120, parsed.ScrollY);
    }

    [Fact]
    public async Task P2_05_NotePageCanBeLeftWithEscapeAtTheOriginalScrollPosition()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/search?q=cats");
        var host = factory.CreatedHosts[0];
        host.OnScript = _ => "\"none:75\"";

        var result = await browser.ToggleReaderAsync();
        Assert.Equal(ReaderOutcome.NoArticle, result.Outcome);
        Assert.True(browser.ActiveTab!.IsReading);

        var run = Assert.Single(host.Scripts);
        Assert.Contains("No article on this page", run);
        Assert.Contains("testnonce", run);
        Assert.DoesNotContain("__SHEET__", run);
        Assert.DoesNotContain("__LOOK__", run);

        // Esc puts the original page back at its scroll position.
        browser.HandleEscape();
        Assert.False(browser.ActiveTab.IsReading);
        Assert.Equal(1, host.ReloadCount);
        Assert.Equal((0d, 75d), browser.ActiveTab.PendingScroll);
    }

    [Fact]
    public async Task P2_05_SecondToggleLeavesReadingMode()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/post");
        var host = factory.CreatedHosts[0];
        host.OnScript = _ => "\"read:640\"";

        Assert.Equal(ReaderOutcome.Read, (await browser.ToggleReaderAsync()).Outcome);
        Assert.True(browser.ActiveTab!.IsReading);
        await browser.ToggleReaderAsync();

        Assert.False(browser.ActiveTab.IsReading);
        Assert.Equal(1, host.ReloadCount);
        Assert.Equal((0d, 640d), browser.ActiveTab.PendingScroll);
    }

    [Fact]
    public async Task P2_05_ReadingModeIsNotOfferedOnTheAppsOwnPages()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = new Browser(factory, temp.Path);
        browser.OpenSettings();
        var result = await browser.ToggleReaderAsync();
        Assert.Equal(ReaderOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public void P2_05_ReaderSheetFollowsTheThemeThroughPaletteVariables()
    {
        var sheet = PageScripts.ReaderSheet();
        Assert.Contains("--r-ground", sheet);
        Assert.Contains("prefers-color-scheme:dark", sheet);
        Assert.Contains("data-searchwin-look=dark", sheet);
        Assert.Contains("Segoe UI Variable", sheet);
        Assert.Contains("Georgia", sheet);
        Assert.DoesNotContain("__PALETTE__", sheet);
    }

    // ---------------------------------------------------------------- 2.6 Sleeping tabs

    private sealed class SleepRig : IDisposable
    {
        public TempStoreFolder Temp { get; } = new();
        public FakeClock Clock { get; } = new();
        public MockTabHostFactory Factory { get; } = new();
        public Browser Browser { get; }
        public Tab Idle { get; }
        public Tab Front { get; }
        public MockTabHost IdleHost => Factory.CreatedHosts[0];

        public SleepRig(SleepPace pace)
        {
            Browser = new Browser(Factory, Temp.Path, clock: () => Clock.Now);
            Browser.SetTabSleep(pace);
            Idle = Browser.NewTab(new Uri("https://idle.example/page"));
            Front = Browser.NewTab(new Uri("https://front.example/page"));
            // The moment the idle tab was last left.
            Idle.Touch(Clock.Now);
            Front.Touch(Clock.Now);
        }

        public async Task<int> AfterAsync(TimeSpan span)
        {
            Clock.Advance(span);
            return await Browser.SleepTickAsync();
        }

        public void Dispose()
        {
            Browser.Dispose();
            Temp.Dispose();
        }
    }

    [Theory]
    [InlineData(SleepPace.Normal, 30)]
    [InlineData(SleepPace.Later, 120)]
    [InlineData(SleepPace.Sooner, 10)]
    public async Task P2_06_ABackgroundTabSleepsAfterTheWaitForItsPace(SleepPace pace, int minutes)
    {
        using var rig = new SleepRig(pace);
        Assert.Equal(TimeSpan.FromMinutes(minutes), rig.Browser.Sleeper.CurrentWait);

        // A minute short of the wait: not asleep.
        await rig.AfterAsync(TimeSpan.FromMinutes(minutes - 1));
        Assert.NotNull(rig.Idle.Host);
        Assert.False(rig.Idle.IsAsleep);

        // At the wait: asleep, its host gone.
        Assert.Equal(1, await rig.AfterAsync(TimeSpan.FromMinutes(1)));
        Assert.Null(rig.Idle.Host);
        Assert.True(rig.Idle.IsAsleep);
        Assert.True(rig.IdleHost.Disposed);
        // The tab on screen is never touched.
        Assert.NotNull(rig.Front.Host);
    }

    [Fact]
    public async Task P2_06_TheTimerCountsFromTheMomentTheTabWasLastLeft()
    {
        using var rig = new SleepRig(SleepPace.Sooner);
        await rig.AfterAsync(TimeSpan.FromMinutes(8));

        // Used again: leaving it restarts the count.
        rig.Browser.Select(rig.Idle);
        rig.Idle.Touch(rig.Clock.Now);
        rig.Browser.Select(rig.Front);
        rig.Idle.Touch(rig.Clock.Now);

        await rig.AfterAsync(TimeSpan.FromMinutes(8));
        Assert.NotNull(rig.Idle.Host);
        await rig.AfterAsync(TimeSpan.FromMinutes(3));
        Assert.Null(rig.Idle.Host);
    }

    [Fact]
    public async Task P2_06_TheVisibleTabNeverSleeps()
    {
        using var rig = new SleepRig(SleepPace.Sooner);
        await rig.AfterAsync(TimeSpan.FromHours(5));
        Assert.Equal(rig.Front.Id, rig.Browser.ActiveTabId);
        Assert.NotNull(rig.Front.Host);
        Assert.False(rig.Front.IsAsleep);
    }

    public static IEnumerable<object[]> Busy =>
    [
        ["pinned"], ["audio"], ["call"], ["download"], ["typed"]
    ];

    [Theory]
    [MemberData(nameof(Busy))]
    public async Task P2_06_ATabDoingSomethingNeverSleeps(string reason)
    {
        using var rig = new SleepRig(SleepPace.Sooner);
        switch (reason)
        {
            case "pinned": rig.Browser.PinTab(rig.Idle); break;
            case "audio": rig.Idle.IsAudible = true; break;
            case "call": rig.Browser.HandlePageMessage(rig.Idle, Json("""{"type":"media","value":true}""")); break;
            case "download": rig.Idle.IsDownloading = true; break;
            case "typed": rig.Browser.HandlePageMessage(rig.Idle, Json("""{"type":"dirty","value":true}""")); break;
        }

        await rig.AfterAsync(TimeSpan.FromHours(3));
        Assert.NotNull(rig.Idle.Host);
        Assert.False(rig.IdleHost.Disposed);
        Assert.False(rig.Idle.IsAsleep);

        // Once it stops, it can sleep after the wait.
        switch (reason)
        {
            case "pinned": rig.Browser.UnpinTab(rig.Idle); break;
            case "audio": rig.Idle.IsAudible = false; break;
            case "call": rig.Browser.HandlePageMessage(rig.Idle, Json("""{"type":"media","value":false}""")); break;
            case "download": rig.Idle.IsDownloading = false; break;
            case "typed": rig.Browser.HandlePageMessage(rig.Idle, Json("""{"type":"dirty","value":false}""")); break;
        }
        await rig.AfterAsync(TimeSpan.FromMinutes(11));
        Assert.Null(rig.Idle.Host);
    }

    [Fact]
    public void P2_06_DirtyScriptListensForInputEventsAndSubmits()
    {
        var script = ScriptLoader.Load("dirty.js");
        Assert.Contains("\"input\"", script);
        Assert.Contains("\"submit\"", script);
        Assert.Contains("type: \"dirty\"", script);
        Assert.Contains("isTrusted", script);
    }

    [Fact]
    public async Task P2_06_FirstStageIsSuspendThenAtTheFullWaitAPictureAndDispose()
    {
        using var rig = new SleepRig(SleepPace.Normal);

        // Past a third of the wait: only the first stage.
        await rig.AfterAsync(TimeSpan.FromMinutes(12));
        Assert.Equal(1, rig.IdleHost.SuspendCount);
        Assert.Equal(0, rig.IdleHost.CaptureCount);
        Assert.False(rig.IdleHost.Disposed);
        Assert.True(rig.Idle.IsSuspended);

        // Looking again doesn't suspend twice.
        await rig.AfterAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(1, rig.IdleHost.SuspendCount);

        // At the full wait: a screenshot, then the controller goes.
        rig.IdleHost.OnScript = _ => "\"[0,120.5]\"";
        await rig.AfterAsync(TimeSpan.FromMinutes(14));
        Assert.Equal(1, rig.IdleHost.CaptureCount);
        Assert.True(rig.IdleHost.Disposed);
        Assert.Equal(["suspend", "resume", "capture"], rig.IdleHost.Calls.SkipWhile(c => c != "suspend"));
        Assert.Equal(new byte[] { 1, 2, 3 }, rig.Idle.WakePicture);
        Assert.Equal((0d, 120.5d), rig.Idle.PendingScroll);
    }

    [Fact]
    public async Task P2_06_WakingRebuildsThePageAtTheSameUrlAndShowsThePictureUntilItPaints()
    {
        using var rig = new SleepRig(SleepPace.Sooner);
        await rig.AfterAsync(TimeSpan.FromMinutes(11));
        Assert.True(rig.Idle.IsAsleep);
        Assert.Equal(1, rig.Factory.CreatedHosts.Count(h => h.Disposed));
        var created = rig.Factory.CreatedCount;

        rig.Browser.Select(rig.Idle);

        Assert.Equal(created + 1, rig.Factory.CreatedCount);
        var woken = rig.Factory.CreatedHosts[^1];
        Assert.Equal(new Uri("https://idle.example/page"), Assert.Single(woken.NavigatedUrls));
        // The picture stays until the first paint (the host calls FinishWake).
        Assert.NotNull(rig.Idle.WakePicture);
        Assert.True(rig.Idle.IsAsleep);
        rig.Idle.FinishWake();
        Assert.Null(rig.Idle.WakePicture);
    }

    [Fact]
    public async Task P2_06_BackAndForwardStillWorkOnAWokenTab()
    {
        using var rig = new SleepRig(SleepPace.Sooner);
        rig.Idle.SleptHistory = [new Uri("https://idle.example/one"), new Uri("https://idle.example/page")];
        rig.Idle.SleptHistoryIndex = 1;
        await rig.AfterAsync(TimeSpan.FromMinutes(11));
        rig.Browser.Select(rig.Idle);

        rig.Browser.Back();
        Assert.Equal(new Uri("https://idle.example/one"), rig.Idle.Url);
        rig.Browser.Forward();
        Assert.Equal(new Uri("https://idle.example/page"), rig.Idle.Url);
    }

    [Fact]
    public async Task P2_06_LowMemoryDropsTheWaitToFiveMinutes()
    {
        using var rig = new SleepRig(SleepPace.Later);
        Assert.Equal(TimeSpan.FromHours(2), rig.Browser.Sleeper.CurrentWait);

        rig.Browser.SetLowMemory(true);
        Assert.Equal(TimeSpan.FromMinutes(5), rig.Browser.Sleeper.CurrentWait);
        Assert.Equal(TimeSpan.FromMinutes(5), SleepPolicy.Wait(SleepPace.Normal, lowMemory: true));
        Assert.Equal(TimeSpan.FromMinutes(5), SleepPolicy.Wait(SleepPace.Sooner, lowMemory: true));

        await rig.AfterAsync(TimeSpan.FromMinutes(4));
        Assert.NotNull(rig.Idle.Host);
        await rig.AfterAsync(TimeSpan.FromMinutes(2));
        Assert.Null(rig.Idle.Host);

        // Back to normal when memory recovers.
        rig.Browser.SetLowMemory(false);
        Assert.Equal(TimeSpan.FromHours(2), rig.Browser.Sleeper.CurrentWait);
    }

    [Fact]
    public async Task P2_06_AbandonedWhenTheTabIsUsedWhileItIsBeingPictured()
    {
        using var rig = new SleepRig(SleepPace.Sooner);
        rig.IdleHost.OnScript = _ =>
        {
            // The person comes back to the tab while the picture is being taken.
            rig.Idle.Touch(rig.Clock.Now);
            return null;
        };
        await rig.AfterAsync(TimeSpan.FromMinutes(11));
        Assert.NotNull(rig.Idle.Host);
        Assert.False(rig.Idle.IsAsleep);
    }

    // ---------------------------------------------------------------- 2.7 Theming

    [Fact]
    public void P2_07_AppearanceReachesEveryOpenPageWithoutAReload()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/");
        browser.NewTab(new Uri("https://example.org/"));

        browser.SetAppearance(AppearanceMode.Dark);

        Assert.All(factory.CreatedHosts, h =>
        {
            Assert.Equal([AppearanceMode.Dark], h.ColorSchemes);
            Assert.Equal(0, h.ReloadCount);
        });
    }

    // ---------------------------------------------------------------- 2.8 Settings page

    [Fact]
    public void P2_08_ChangingASettingWritesSettingsJsonAndTakesEffectWithoutARestart()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/");

        // Search engine
        Assert.True(SettingsCatalog.Apply(browser, "engine.name", Json("\"DuckDuckGo\"")));
        Assert.Equal("DuckDuckGo", ReadSettingsFile(temp.Path).GetProperty("engine").GetString());
        Assert.Equal("duckduckgo.com", browser.DestinationFor("hello there")!.Host);

        // Custom engine address
        Assert.True(SettingsCatalog.Apply(browser, "engine.name", Json("\"Custom\"")));
        Assert.True(SettingsCatalog.Apply(browser, "engine.custom", Json("\"https://find.example/?q=%s\"")));
        Assert.Equal("find.example", browser.DestinationFor("hello there")!.Host);
        Assert.Equal("https://find.example/?q=%s", ReadSettingsFile(temp.Path).GetProperty("customEngine").GetString());

        // Shield
        Assert.True(SettingsCatalog.Apply(browser, "shield.enabled", Json("false")));
        Assert.False(browser.Blocker.Enabled);
        Assert.False(ReadSettingsFile(temp.Path).GetProperty("shielded").GetBoolean());

        // Sleep timing
        Assert.True(SettingsCatalog.Apply(browser, "tabs.sleep", Json("\"Sooner\"")));
        Assert.Equal(TimeSpan.FromMinutes(10), browser.Sleeper.CurrentWait);
        Assert.Equal("Sooner", ReadSettingsFile(temp.Path).GetProperty("tabSleep").GetString());

        // Appearance
        Assert.True(SettingsCatalog.Apply(browser, "appearance", Json("\"Dark\"")));
        Assert.Equal(AppearanceMode.Dark, browser.Appearance);
        Assert.Equal("Dark", ReadSettingsFile(temp.Path).GetProperty("appearance").GetString());
        Assert.Equal([AppearanceMode.Dark], factory.CreatedHosts[0].ColorSchemes);

        // Tab position
        Assert.True(SettingsCatalog.Apply(browser, "tabs.position", Json("\"Top\"")));
        Assert.False(browser.IsSidebar);
        Assert.False(ReadSettingsFile(temp.Path).GetProperty("sidebar").GetBoolean());
        Assert.True(SettingsCatalog.Apply(browser, "tabs.position", Json("\"Sidebar\"")));
        Assert.True(browser.IsSidebar);

        // The next launch reads them back.
        using var next = new Browser(new MockTabHostFactory(), temp.Path);
        Assert.Equal(SearchEngine.Custom, next.Settings.Engine);
        Assert.False(next.Blocker.Enabled);
        Assert.Equal(SleepPace.Sooner, next.Settings.TabSleep);
        Assert.Equal(AppearanceMode.Dark, next.Appearance);
    }

    [Fact]
    public void P2_08_BadValuesAreRefusedAndChangeNothing()
    {
        using var temp = new TempStoreFolder();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path);
        Assert.False(SettingsCatalog.Apply(browser, "engine.name", Json("\"NotAnEngine\"")));
        Assert.False(SettingsCatalog.Apply(browser, "appearance", Json("42")));
        Assert.False(SettingsCatalog.Apply(browser, "no.such.setting", Json("true")));
        Assert.Equal(SearchEngine.Google, browser.Settings.Engine);
        Assert.Equal(AppearanceMode.System, browser.Appearance);
    }

    [Fact]
    public void P2_08_SettingsMessageFromThePageAppliesAndAnswersWithTheNewState()
    {
        using var temp = new TempStoreFolder();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path);

        var state = browser.HandleSettingsMessage(Json("""{"type":"settings","op":"set","id":"appearance","value":"Light"}"""));
        using var doc = JsonDocument.Parse(state);
        Assert.Equal("Light", doc.RootElement.GetProperty("values").GetProperty("appearance").GetString());
        var sections = doc.RootElement.GetProperty("sections").EnumerateArray().Select(s => s.GetProperty("title").GetString());
        Assert.Equal(["General", "Tabs", "Search engine", "Shield", "Appearance", "Extensions"], sections);

        browser.HandleSettingsMessage(Json("""{"type":"settings","op":"action","id":"shield.unpause","value":"gone.example"}"""));
        browser.Blocker.Pause("shop.example", true);
        var again = JsonDocument.Parse(browser.HandleSettingsMessage(Json("""{"type":"settings","op":"get"}"""))).RootElement;
        Assert.Equal("shop.example", again.GetProperty("paused")[0].GetString());
    }

    [Fact]
    public void P2_08_SettingsOpensInATabOrSwitchesToItIfAlreadyOpen()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://example.com/");
        var count = browser.Tabs.Count;

        browser.OpenSettings();
        Assert.Equal(count + 1, browser.Tabs.Count);
        var settings = browser.ActiveTab!;
        Assert.Equal(Browser.SettingsUrl, settings.Url);
        Assert.Equal("search://settings", Address.Format(Browser.SettingsUrl));

        browser.NewTab(new Uri("https://other.example/"));
        Assert.NotEqual(settings.Id, browser.ActiveTabId);

        browser.OpenSettings();
        Assert.Equal(settings.Id, browser.ActiveTabId);
        Assert.Equal(count + 2, browser.Tabs.Count);
    }

    [Fact]
    public void P2_08_SettingsPageIsServedFromAppAssetsWithTheFiveSectionsAndASearchBox()
    {
        var page = InternalPageServer.TryGet(new Uri("search://settings/"));
        Assert.NotNull(page);
        Assert.StartsWith("text/html", page!.ContentType);
        var html = System.Text.Encoding.UTF8.GetString(page.Body);
        Assert.Contains("id=\"find\"", html);
        Assert.Contains("--ground", html);
        Assert.DoesNotContain("__PALETTE__", html);
        Assert.NotNull(InternalPageServer.TryGet(new Uri("search://settings/settings.js")));
        Assert.NotNull(InternalPageServer.TryGet(new Uri("search://settings/settings.css")));
        Assert.Null(InternalPageServer.TryGet(new Uri("search://settings/secret.txt")));
        Assert.Null(InternalPageServer.TryGet(new Uri("https://example.com/")));
        Assert.Equal(["General", "Tabs", "Search engine", "Shield", "Appearance", "Extensions"], SettingsCatalog.Sections.Select(s => s.Title));
    }

    [Fact]
    public void P2_08_AWebPageCannotOpenOrScriptSearchPages()
    {
        var settings = new Uri("search://settings");
        var web = new Uri("https://evil.example/page");

        // A navigation to it from an https page (link, redirect, script) is refused ...
        Assert.False(InternalPagePolicy.AllowsNavigation(settings, web, browserInitiated: false));
        Assert.False(InternalPagePolicy.AllowsNavigation(settings, null, browserInitiated: false));
        // ... while the browser's own (field, command, menu) and another search page's are not.
        Assert.True(InternalPagePolicy.AllowsNavigation(settings, web, browserInitiated: true));
        Assert.True(InternalPagePolicy.AllowsNavigation(settings, new Uri("search://settings/"), browserInitiated: false));
        Assert.True(InternalPagePolicy.AllowsNavigation(web, web, browserInitiated: false));

        // Its assets are not served to an https page asking (fetch, iframe, script src).
        Assert.False(InternalPagePolicy.AllowsRequest(new Uri("search://settings/settings.js"), web));
        Assert.True(InternalPagePolicy.AllowsRequest(new Uri("search://settings/settings.js"), settings));

        // Only the settings page may send settings messages.
        Assert.False(InternalPagePolicy.MayChangeSettings(web));
        Assert.False(InternalPagePolicy.MayChangeSettings(null));
        Assert.True(InternalPagePolicy.MayChangeSettings(new Uri("search://settings/")));
    }

    [Fact]
    public void P2_08_AWebPageCannotOpenSearchPagesInANewTab()
    {
        using var temp = new TempStoreFolder();
        var factory = new MockTabHostFactory();
        using var browser = BrowserWithTab(temp, factory, "https://evil.example/");
        var opener = browser.ActiveTab!;
        var count = browser.Tabs.Count;

        Assert.Null(browser.HandleNewWindowRequest(opener, "search://settings", isUserInitiated: true));
        Assert.Equal(count, browser.Tabs.Count);

        // A normal link still opens.
        Assert.NotNull(browser.HandleNewWindowRequest(opener, "https://example.com/next", isUserInitiated: true));
        Assert.Equal(count + 1, browser.Tabs.Count);

        // From the settings page itself, another search page is fine.
        browser.OpenSettings();
        var settings = browser.ActiveTab!;
        Assert.NotNull(browser.HandleNewWindowRequest(settings, "search://settings", isUserInitiated: true));
    }

    // ---------------------------------------------------------------- shortcuts

    [Fact]
    public void P2_Shortcuts_ReaderHideAndHiddenHaveKeysAndReachThePageBridge()
    {
        Assert.Equal("view.reader", Commands.Match(new KeyCombo("r", Shift: true))!.Id);
        Assert.Equal("view.hide", Commands.Match(new KeyCombo("h", Shift: true))!.Id);
        Assert.Equal("view.hidden", Commands.Match(new KeyCombo("u", Shift: true))!.Id);
        Assert.Equal("view.reloadOrigin", Commands.Match(new KeyCombo("r", Alt: true))!.Id);
        foreach (var name in new[] { "ctrl+shift+r", "ctrl+shift+h", "ctrl+shift+u", "ctrl+alt+r", "ctrl+," })
            Assert.NotNull(Commands.MatchBridgeName(name));

        var keys = Commands.All.Where(c => c.DefaultKey.HasValue).Select(c => c.DefaultKey!.Value.Normalize()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void P2_Scripts_AreEmbeddedFilesWithTheirPlaceholdersAndNoColorLiterals()
    {
        foreach (var name in new[]
        {
            "shield.js", "youtube_page.js", "curtain_style.js", "curtain_marks.js", "curtain_picker.js",
            "page_sheets.js", "reader.js", "reader.css", "dirty.js", "media_state.js", "settings.js", "settings.css", "settings.html"
        })
        {
            var text = ScriptLoader.Load(name);
            Assert.False(string.IsNullOrWhiteSpace(text), name);
            Assert.False(Regex.IsMatch(text, @"#[0-9a-fA-F]{6}\b|rgba?\("), "color literal in " + name);
        }

        var picker = PageScripts.Picker("n0nce");
        Assert.DoesNotContain("__COLORS__", picker);
        Assert.DoesNotContain("/*__", picker);
        Assert.Contains("\"n0nce\"", picker);
    }
}
