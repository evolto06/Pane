using System.IO;
using SearchWin.Omnibox;
using Xunit;

namespace SearchWin.Tests;

public sealed class AddressAndEngineTests
{
    [Theory]
    [InlineData("example.com", "https://example.com")]
    [InlineData("localhost:3000", "http://localhost:3000")]
    [InlineData("192.168.1.10", "http://192.168.1.10")]
    [InlineData("10.io", "https://10.io")]
    [InlineData("printer.local", "http://printer.local")]
    [InlineData("0.0.0.0:8080/x", "http://localhost:8080/x")]
    [InlineData("about:blank", "about:blank")]
    public void P1_05_AddressTableValidUrls(string typed, string expected)
    {
        var resolved = Address.Resolve(typed);
        Assert.NotNull(resolved);
        Assert.Equal(expected, Address.Format(resolved!));
    }

    [Theory]
    [InlineData("hello world")]
    [InlineData("todo")]
    [InlineData("v1.2.3")]
    [InlineData("me@example.com")]
    [InlineData("ftp://x.org")]
    public void P1_05_AddressTableSearches(string typed)
    {
        Assert.Null(Address.UrlFrom(typed));
        var url = Engine.UrlFor(typed, SearchEngine.Google.GetTemplate());
        Assert.NotNull(url);
        Assert.StartsWith("https://www.google.com/search?q=", Address.Format(url!), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("localhost", "http://localhost")]
    [InlineData("localhost:3000/test", "http://localhost:3000/test")]
    [InlineData("LOCALHOST:3000/Status?item=ABC#Top", "http://LOCALHOST:3000/Status?item=ABC#Top")]
    [InlineData("Dev.LocalHost:3000/Dashboard", "http://Dev.LocalHost:3000/Dashboard")]
    [InlineData("Printer.LOCAL:8080/Status", "http://Printer.LOCAL:8080/Status")]
    [InlineData("127.0.0.1:5173", "http://127.0.0.1:5173")]
    [InlineData("10.0.0.5", "http://10.0.0.5")]
    [InlineData("172.16.0.1", "http://172.16.0.1")]
    [InlineData("172.31.255.254", "http://172.31.255.254")]
    [InlineData("172.32.0.1", "https://172.32.0.1")]
    [InlineData("Example.COM/Status", "https://Example.COM/Status")]
    [InlineData("https://LOCALHOST:3000", "https://LOCALHOST:3000")]
    public void P1_05_LocalhostGetsHttp(string typed, string expected)
    {
        var uri = Address.UrlFrom(typed);
        Assert.NotNull(uri);
        Assert.Equal(expected, Address.Format(uri!));
    }

    [Fact]
    public void P1_05_UpstreamAddressTests()
    {
        using var dir = new TempStoreFolder();
        // Upstream also uses a "?" in the second name, but Windows forbids "?" in file names, so
        // that escaping is checked on its own in P1_05_FileUrlsEscapeQueryAndFragmentCharacters.
        foreach (var name in new[] { "report.pdf", "résumé #1 100%.html" })
        {
            var file = Path.Combine(dir.Path, name);
            File.WriteAllText(file, "local file");

            var fileUrl = Address.FileFrom($" {file}\n");
            Assert.Null(Address.UrlFrom(file));
            Assert.NotNull(fileUrl);
            Assert.True(fileUrl!.IsFile);
            Assert.Equal(Path.GetFullPath(file), Path.GetFullPath(fileUrl.LocalPath));
            Assert.Empty(fileUrl.Query);
            Assert.Empty(fileUrl.Fragment);
            Assert.Equal(fileUrl, Address.UrlFrom(fileUrl.AbsoluteUri));
        }

        Assert.Null(Address.FileFrom(dir.Path));
        Assert.Null(Address.FileFrom(Path.Combine(dir.Path, "missing.pdf")));

        foreach (var bad in new[] { "", "two words", "./report.pdf", "person@example.com", "javascript:alert(1)" })
        {
            Assert.Null(Address.UrlFrom(bad));
            Assert.Null(Address.FileFrom(bad));
        }

        Assert.Equal("https://example.com/a?q=b#c", Address.Format(Address.UrlFrom("https://example.com/a?q=b#c")!));

        // Other app schemes (upstream testAnotherAppsSchemeTypedGoesToThatApp)
        string? SomeApp(Uri _) => "SomeExternalApp";
        Assert.Equal("vnc://192.168.1.20", Address.OtherAppFrom("vnc://192.168.1.20", SomeApp)?.OriginalString);
        Assert.Equal("ssh://me@box.local", Address.OtherAppFrom(" ssh://me@box.local ", SomeApp)?.OriginalString);
        Assert.Null(Address.OtherAppFrom("vnc://host", _ => null));
        foreach (var mine in new[] { "https://example.com", "http://a.b", "file:///tmp", "search://settings", "javascript://x%0Aalert(1)", "about://blank" })
        {
            Assert.Null(Address.OtherAppFrom(mine, SomeApp));
        }
        Assert.Null(Address.OtherAppFrom("vnc host", SomeApp));
        Assert.Null(Address.OtherAppFrom("what is vnc://", SomeApp));
        Assert.Null(Address.OtherAppFrom("1abc://x", SomeApp));
        Assert.Null(Address.UrlFrom("vnc://192.168.1.20"));
    }

    [Fact]
    public void P1_05_FileUrlsEscapeQueryAndFragmentCharacters()
    {
        // Mirrors upstream's "résumé #1? 100%.html" case without a file that Windows cannot create.
        var path = @"C:\docs\résumé #1? 100%.html";
        var url = Address.CreateFileUri(path);
        Assert.True(url.IsFile);
        Assert.Empty(url.Query);
        Assert.Empty(url.Fragment);
        Assert.Equal(path, url.LocalPath);
        Assert.Equal(url, Address.UrlFrom(url.AbsoluteUri));
    }

    [Fact]
    public void P1_05_OnlyRegularFilesAreAccepted()
    {
        using var dir = new TempStoreFolder();
        var file = Path.Combine(dir.Path, "regular.txt");
        File.WriteAllText(file, "text");

        Assert.NotNull(Address.FileFrom(file));
        Assert.Null(Address.FileFrom(dir.Path));                           // a folder
        Assert.Null(Address.FileFrom(Path.Combine(dir.Path, "missing")));  // nothing there
        Assert.Null(Address.FileFrom("/dev/zero"));                        // a device path from another OS

        var link = Path.Combine(dir.Path, "link");
        try
        {
            File.CreateSymbolicLink(link, file);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // Making a link needs a privilege this machine may not grant; the rest already ran.
        }
        Assert.Null(Address.FileFrom(link));
        File.Delete(file);
        Assert.Null(Address.FileFrom(link)); // a broken link is not a regular file either
    }

    [Fact]
    public void P1_05_HomeRelativePath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var dir = new TempStoreFolder();
        if (!dir.Path.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            return; // Upstream skips this too when the checkout is outside the home folder.

        var file = Path.Combine(dir.Path, "home-relative.txt");
        File.WriteAllText(file, "x");
        var relative = "~/" + Path.GetRelativePath(home, file).Replace('\\', '/');
        var url = Address.FileFrom(relative);
        Assert.NotNull(url);
        Assert.Equal(Path.GetFullPath(file), Path.GetFullPath(url!.LocalPath));
    }

    [Fact]
    public void P1_05_OnlyCommittedDestinationsResolvePaths()
    {
        using var dir = new TempStoreFolder();
        var file = Path.Combine(dir.Path, Guid.NewGuid().ToString("N") + ".html");
        File.WriteAllText(file, "fixture");
        var fileUrl = Address.FileFrom(file)!;

        using var browser = new SearchWin.Shell.Browser(new MockTabHostFactory(), dir.Path);
        var template = browser.Settings.Engine.GetTemplate(browser.Settings.CustomEngine);

        browser.EditAddress();
        browser.UpdateTypedText(file);
        Assert.Null(browser.Ending);
        Assert.DoesNotContain(browser.Offers, o => o.Url.IsFile); // typing never resolves a path

        Assert.Equal(fileUrl, browser.DestinationFor(file));      // committing does
        Assert.Equal(fileUrl, browser.DestinationFor(fileUrl.AbsoluteUri));
        Assert.Equal(Engine.UrlFor("/dev/zero", template), browser.DestinationFor("/dev/zero"));

        File.Delete(file);
        Assert.Equal(Engine.UrlFor(file, template), browser.DestinationFor(file));
    }

    [Fact]
    public void P1_05_UpstreamKeywordAddressTests()
    {
        var typed = "www.youtube.com/results?search_query=%s";
        Assert.Equal("https://www.youtube.com/results?search_query=%s", KeywordEntry.Address(typed));
        Assert.Null(KeywordEntry.Problem("yt", typed, []));

        Assert.Equal("http://example.com/?q=%s", KeywordEntry.Address(" http://example.com/?q=%s "));
        Assert.Equal("", KeywordEntry.Address(""));

        Assert.NotNull(KeywordEntry.Problem("yt", "www.youtube.com/results?search_query=", []));
        Assert.NotNull(KeywordEntry.Problem("yt", "%s.example.com", []));
        Assert.NotNull(KeywordEntry.Problem("yt", "javascript:alert(%s)", []));
    }

    [Theory]
    [InlineData(SearchEngine.Google, "", "hello world & more!", "https://www.google.com/search?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.DuckDuckGo, "", "hello world & more!", "https://duckduckgo.com/?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Bing, "", "hello world & more!", "https://www.bing.com/search?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Ecosia, "", "hello world & more!", "https://www.ecosia.org/search?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Startpage, "", "hello world & more!", "https://www.startpage.com/sp/search?query=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Kagi, "", "hello world & more!", "https://kagi.com/search?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Brave, "", "hello world & more!", "https://search.brave.com/search?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Qwant, "", "hello world & more!", "https://www.qwant.com/?q=hello%20world%20%26%20more%21")]
    [InlineData(SearchEngine.Custom, "search.nixos.org/packages?query={searchTerms}", "hello world & more!", "https://search.nixos.org/packages?query=hello%20world%20%26%20more%21")]
    public void P1_05_AllSearchEnginesAndCustomTemplatePercentEncode(
        SearchEngine engine,
        string custom,
        string query,
        string expected)
    {
        var template = engine.GetTemplate(custom);
        var url = Engine.UrlFor(query, template);
        Assert.NotNull(url);
        Assert.Equal(expected, Address.Format(url!));
    }
}
