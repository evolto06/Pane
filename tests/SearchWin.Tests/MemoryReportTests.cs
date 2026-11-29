using Xunit;
using System.IO;
using System.Text.Json;
using SearchWin.Shell;
using SearchWin.Store;
using SearchWin.Tabs;

namespace SearchWin.Tests;

/// <summary>The Settings > Tabs memory readout and the "Share one page process" switch.</summary>
public class MemoryReportTests
{
    private const long Mb = 1024 * 1024;

    private sealed class FakeSource : IMemorySource
    {
        public int OwnPid => 1;
        public List<MemoryProcessInfo> Processes { get; } = [];
        public Dictionary<int, long> Bytes { get; } = new() { [1] = 100 * Mb };
        public Task<IReadOnlyList<MemoryProcessInfo>> ListProcessesAsync() => Task.FromResult<IReadOnlyList<MemoryProcessInfo>>(Processes);
        public long? PrivateBytes(int pid) => Bytes.TryGetValue(pid, out var b) ? b : null;
    }

    private static MemoryTabInfo Tab(string title, string? url, bool awake = true) =>
        new(Guid.NewGuid(), title, url is null ? null : new Uri(url), awake);

    [Fact]
    public async Task Collect_TotalsTheAppAndEveryProcessAndGroupsThemByKind()
    {
        var source = new FakeSource();
        source.Processes.Add(new(10, "Browser", []));
        source.Processes.Add(new(11, "Renderer", ["https://a.example/"]));
        source.Processes.Add(new(12, "Renderer", ["https://b.example/"]));
        source.Processes.Add(new(13, "Gpu", []));
        source.Bytes[10] = 50 * Mb; source.Bytes[11] = 80 * Mb; source.Bytes[12] = 40 * Mb; source.Bytes[13] = 30 * Mb;

        var snap = await MemoryReport.CollectAsync(source, []);

        Assert.Equal(300 * Mb, snap.TotalBytes);
        Assert.Equal(5, snap.ProcessCount);
        Assert.Equal("SearchWin is using 300 MB in 5 processes", MemoryReport.Summary(snap));
        var pages = Assert.Single(snap.Kinds, k => k.Kind == "Pages");
        Assert.Equal(2, pages.Count);
        Assert.Equal(120 * Mb, pages.Bytes);
        Assert.Contains(snap.Kinds, k => k.Kind == "SearchWin app" && k.Bytes == 100 * Mb);
        Assert.Equal(snap.Kinds.OrderByDescending(k => k.Bytes).ToList(), snap.Kinds);
    }

    [Fact]
    public async Task Collect_SkipsAProcessThatExitedAndNeverThrows()
    {
        var source = new FakeSource();
        source.Processes.Add(new(10, "Renderer", []));   // exited: no bytes
        source.Processes.Add(new(10, "Renderer", []));   // listed twice
        source.Processes.Add(new(11, "Utility", []));
        source.Bytes[11] = 20 * Mb;
        var snap = await MemoryReport.CollectAsync(source, []);
        Assert.Equal(2, snap.ProcessCount);
        Assert.Equal(120 * Mb, snap.TotalBytes);
        Assert.Equal("SearchWin is using 100 MB in 1 process", MemoryReport.Summary(new MemorySnapshot(100 * Mb, 1, [], [])));
    }

    [Fact]
    public void Compute_AttributesAPageProcessToItsTabAndSplitsASharedOne()
    {
        var a = Tab("A", "https://a.example/page");
        var b = Tab("B", "https://b.example/");
        var c = Tab("C", "https://c.example/");
        var sleeper = Tab("Zzz", "https://z.example/", awake: false);
        var samples = new List<MemorySample>
        {
            new(11, "Renderer", 90 * Mb, ["https://a.example/page#top"]),
            new(12, "Renderer", 60 * Mb, ["https://b.example", "https://c.example/"]),
            new(13, "Renderer", 10 * Mb, ["https://nobody.example/"]),
        };

        var snap = MemoryReport.Compute(samples, [sleeper, c, b, a]);

        var rowA = Assert.Single(snap.Tabs, r => r.Id == a.Id);
        var rowB = Assert.Single(snap.Tabs, r => r.Id == b.Id);
        var rowC = Assert.Single(snap.Tabs, r => r.Id == c.Id);
        Assert.Equal(90 * Mb, rowA.Bytes);
        Assert.Equal(30 * Mb, rowB.Bytes);
        Assert.Equal(30 * Mb, rowC.Bytes);
        Assert.Equal(1, rowB.SharedWith);
        Assert.Equal("90 MB", MemoryReport.TabText(rowA));
        Assert.Equal("30 MB (shared with 1 other tab)", MemoryReport.TabText(rowB));

        var asleep = snap.Tabs.Single(r => r.Id == sleeper.Id);
        Assert.True(asleep.Asleep);
        Assert.Equal("asleep", MemoryReport.TabText(asleep));
        Assert.Equal(sleeper.Id, snap.Tabs[^1].Id); // sleeping tabs come last
        Assert.Equal(a.Id, snap.Tabs[0].Id);        // the biggest awake one first
    }

    [Fact]
    public void Compute_AnAwakeTabWithNoMatchingProcessIsNotCountedYet()
    {
        var t = Tab("Lonely", "https://lonely.example/");
        var snap = MemoryReport.Compute([], [t]);
        Assert.Equal("not counted yet", MemoryReport.TabText(snap.Tabs.Single()));
    }

    [Theory]
    [InlineData(0L, "0 MB")]
    [InlineData(382L * Mb, "382 MB")]
    [InlineData(1536L * Mb, "1.5 GB")]
    public void FormatBytes_UsesMbThenGb(long bytes, string expected) =>
        Assert.Equal(expected, MemoryReport.FormatBytes(bytes));

    [Theory]
    [InlineData("Gpu", "Graphics (GPU)")]
    [InlineData("Renderer", "Pages")]
    [InlineData("Whatever", "Other")]
    public void KindLabel_NamesTheKinds(string kind, string label) => Assert.Equal(label, MemoryReport.KindLabel(kind));

    [Fact]
    public async Task Settings_ShowsTheReadoutAfterTheBrowserHasCountedAndTheTabsSection_IsUnchanged()
    {
        using var temp = new TempStoreFolder();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path);
        browser.RestoreSession();
        var tab = browser.NewTab(new Uri("https://a.example/"));
        var source = new FakeSource();
        source.Processes.Add(new(11, "Renderer", ["https://a.example/"]));
        source.Bytes[11] = 50 * Mb;
        browser.MemorySource = source;

        using (var before = JsonDocument.Parse(SettingsCatalog.SnapshotJson(browser)))
            Assert.Equal(JsonValueKind.Null, before.RootElement.GetProperty("memory").ValueKind);

        await browser.RefreshMemoryAsync();
        using var doc = JsonDocument.Parse(SettingsCatalog.SnapshotJson(browser));
        var memory = doc.RootElement.GetProperty("memory");
        Assert.Equal("SearchWin is using 150 MB in 2 processes", memory.GetProperty("summary").GetString());
        Assert.Contains(memory.GetProperty("tabs").EnumerateArray(), t => t.GetProperty("text").GetString() == "50 MB");
        Assert.NotNull(SettingsCatalog.Find("tabs.memory"));
        Assert.Equal("tabs", SettingsCatalog.Find("tabs.memory")!.Section);
        Assert.Equal(["General", "Tabs", "Search engine", "Shield", "Appearance", "Extensions"], SettingsCatalog.Sections.Select(s => s.Title));
        Assert.NotNull(tab);
    }

    // ---- Share one page process ----

    [Fact]
    public void WebViewArguments_AreNoneByDefaultAndExactlyTheTwoFlagsWhenOn()
    {
        Assert.Null(WebViewArguments.Build(false));
        Assert.Equal("--renderer-process-limit=1 --disable-site-isolation-trials", WebViewArguments.Build(true));
    }

    [Fact]
    public void WebViewArguments_KeepOtherArgumentsAndNeverRepeatOurs()
    {
        Assert.Equal("--foo=1 --renderer-process-limit=1 --disable-site-isolation-trials", WebViewArguments.Build(true, "--foo=1"));
        Assert.Equal("--renderer-process-limit=1 --disable-site-isolation-trials", WebViewArguments.Build(true, "--renderer-process-limit=1"));
        Assert.Equal("--foo=1", WebViewArguments.Build(false, "--foo=1"));
    }

    [Fact]
    public void ShareProcess_IsOffByDefaultAndTheSettingIsStored()
    {
        using var temp = new TempStoreFolder();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path);
        browser.RestoreSession();
        Assert.False(browser.Extras.ShareProcess);
        Assert.Null(WebViewArguments.Build(browser.Extras.ShareProcess));

        var def = SettingsCatalog.Find("extras.shareProcess");
        Assert.NotNull(def);
        Assert.Equal("tabs", def!.Section);
        Assert.Equal("toggle", def.Kind);
        Assert.Contains("restarting", def.Detail);
        Assert.Contains("crash every tab", def.Detail);

        using var doc = JsonDocument.Parse("true");
        Assert.True(SettingsCatalog.Apply(browser, "extras.shareProcess", doc.RootElement));
        Assert.True(browser.Extras.ShareProcess);
        Assert.Equal(WebViewArguments.Build(true), WebViewArguments.Build(browser.Extras.ShareProcess));
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "settings.json")));
        Assert.True(file.RootElement.GetProperty("extras").GetProperty("shareProcess").GetBoolean());
    }
}
