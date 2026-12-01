using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SearchWin.Assets.Scripts;
using SearchWin.Extensions;
using SearchWin.Import;
using SearchWin.LiveFolders;
using SearchWin.Passwords;
using SearchWin.Permissions;
using SearchWin.Popups;
using SearchWin.Shell;
using SearchWin.Store;
using SearchWin.Tabs;
using SearchWin.Updater;
using Xunit;

namespace SearchWin.Tests;

internal sealed class FakeSecrets : ISecretStore
{
    private readonly Dictionary<(string, string), string> _all = [];
    public IReadOnlyList<SavedAccount> List() => _all.Keys.Select(k => new SavedAccount(k.Item1, k.Item2)).ToList();
    public string? GetPassword(string site, string username) => _all.GetValueOrDefault((site, username));
    public void Put(string site, string username, string password) => _all[(site, username)] = password;
    public bool Remove(string site, string username) => _all.Remove((site, username));
}

internal sealed class FakeVerifier(bool ok) : IUserVerifier
{
    public int Asked { get; private set; }
    public Task<bool> VerifyAsync(string reason) { Asked++; return Task.FromResult(ok); }
}

internal sealed class MapHandler : HttpMessageHandler
{
    public Dictionary<string, byte[]> Responses { get; } = [];
    public List<HttpRequestMessage> Requests { get; } = [];
    public int Count => Requests.Count;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (Responses.TryGetValue(request.RequestUri!.AbsoluteUri, out var body))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

internal sealed class FakeRuntime : IExtensionRuntime
{
    public List<string> Added { get; } = [];
    public List<RuntimeExtension> Loaded { get; } = [];

    public Task<IReadOnlyList<RuntimeExtension>> ListAsync() => Task.FromResult<IReadOnlyList<RuntimeExtension>>(Loaded.ToList());

    public Task<RuntimeExtension> AddAsync(string folder)
    {
        Added.Add(folder);
        var e = new RuntimeExtension("rt-" + Loaded.Count, Path.GetFileName(folder), true);
        Loaded.Add(e);
        return Task.FromResult(e);
    }

    public Task RemoveAsync(string runtimeId) { Loaded.RemoveAll(e => e.RuntimeId == runtimeId); return Task.CompletedTask; }
    public Task SetEnabledAsync(string runtimeId, bool enabled) => Task.CompletedTask;
}

internal sealed class FakeCrxSource(byte[] bytes) : ICrxSource
{
    public Task<byte[]> FetchAsync(string id, CancellationToken cancel = default) => Task.FromResult(bytes);
}

public sealed class Phase4ExtrasTests
{
    private static JsonElement Json(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static Browser Open(TempStoreFolder temp, params string[] on)
    {
        var browser = new Browser(new MockTabHostFactory(), temp.Path) { SecretStore = new FakeSecrets(), PasswordVerifier = new FakeVerifier(true) };
        foreach (var key in on) Assert.True(browser.SetExtra(key, true));
        browser.RestoreSession();
        return browser;
    }

    // ---- 4.1 Chrome extensions ----

    private static byte[] Varint(int v)
    {
        var bytes = new List<byte>();
        while (v >= 0x80) { bytes.Add((byte)(v | 0x80)); v >>= 7; }
        bytes.Add((byte)v);
        return bytes.ToArray();
    }

    private static byte[] Field(int field, byte[] data) => [.. Varint(field << 3 | 2), .. Varint(data.Length), .. data];

    private static byte[] ZipOf(string manifest = """{"name":"Test Extension","version":"1.2","manifest_version":3,"action":{"default_popup":"popup.html"}}""")
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("manifest.json");
            using var w = new StreamWriter(entry.Open());
            w.Write(manifest);
        }
        return memory.ToArray();
    }

    /// <summary>A CRX3 as the store serves it: signed by a fresh key whose id is the extension's id.</summary>
    private static (byte[] Crx, string Id, byte[] Zip) MakeCrx(byte[]? zip = null)
    {
        zip ??= ZipOf();
        using var rsa = RSA.Create(2048);
        var spki = rsa.ExportSubjectPublicKeyInfo();
        var idBytes = SHA256.HashData(spki).AsSpan(0, 16).ToArray();
        var signed = Field(1, idBytes);
        var message = new List<byte>();
        message.AddRange(Encoding.ASCII.GetBytes("CRX3 SignedData"));
        message.Add(0);
        message.AddRange(BitConverter.GetBytes((uint)signed.Length));
        message.AddRange(signed);
        message.AddRange(zip);
        var signature = rsa.SignData(message.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var header = Field(2, [.. Field(1, spki), .. Field(2, signature)]).Concat(Field(10000, signed)).ToArray();
        var crx = new List<byte>();
        crx.AddRange(Encoding.ASCII.GetBytes("Cr24"));
        crx.AddRange(BitConverter.GetBytes(3u));
        crx.AddRange(BitConverter.GetBytes((uint)header.Length));
        crx.AddRange(header);
        crx.AddRange(zip);
        return (crx.ToArray(), Crx.Letters(idBytes), zip);
    }

    [Fact]
    public async Task P4_01_TheCrxComesFromTheStoresPublicUpdateUrlWithNoCookies()
    {
        var id = new string('a', 32);
        var url = Crx.DownloadUri(id);
        Assert.Equal("clients2.google.com", url.Host);
        Assert.Equal("https", url.Scheme);
        Assert.Contains("acceptformat=crx3", url.Query);
        Assert.Contains(Uri.EscapeDataString("id=" + id), url.Query);

        var (crx, realId, _) = MakeCrx();
        var handler = new MapHandler();
        handler.Responses[Crx.DownloadUri(realId).AbsoluteUri] = crx;
        var bytes = await new StoreCrxSource(handler).FetchAsync(realId);
        Assert.Equal(crx, bytes);
        Assert.Single(handler.Requests);
        Assert.False(handler.Requests[0].Headers.Contains("Cookie"));

        // Links and bare ids.
        Assert.Equal(id, Crx.IdFromInput("https://chromewebstore.google.com/detail/some-name/" + id));
        Assert.Equal(id, Crx.IdFromInput(id));
        Assert.Null(Crx.IdFromInput("https://evil.example/detail/" + id));
    }

    [Fact]
    public void P4_01_TheSignatureIsCheckedAgainstTheIdBeforeAnythingIsUnpacked()
    {
        var (crx, id, zip) = MakeCrx();
        Assert.Equal(zip, Crx.VerifiedZip(crx, id));

        // A changed zip, a changed header, and somebody else's id: each is refused with a clear message.
        var tamperedZip = (byte[])crx.Clone();
        tamperedZip[^5] ^= 0x55;
        var e1 = Assert.Throws<CrxException>(() => Crx.VerifiedZip(tamperedZip, id));
        Assert.Equal(CrxFailure.BadSignature, e1.Failure);
        Assert.Contains("signature", e1.Message);
        Assert.Equal(CrxFailure.BadSignature, Assert.Throws<CrxException>(() => Crx.VerifiedZip(crx, new string('b', 32))).Failure);
        Assert.Equal(CrxFailure.NotCrx, Assert.Throws<CrxException>(() => Crx.VerifiedZip([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13], id)).Failure);
    }

    [Fact]
    public async Task P4_01_ATamperedCrxIsRejectedAndNothingIsUnpackedOrRecorded()
    {
        using var temp = new TempStoreFolder();
        var (crx, id, _) = MakeCrx();
        crx[^3] ^= 0x01;
        var store = new ExtensionsStore(temp.Path);
        var runtime = new FakeRuntime();
        var manager = new ExtensionManager(store, new FakeCrxSource(crx));

        var ex = await Assert.ThrowsAsync<CrxException>(() => manager.InstallFromStoreAsync(id, runtime));
        Assert.Equal(CrxFailure.BadSignature, ex.Failure);
        Assert.False(Directory.Exists(store.FolderFor(id)));
        Assert.Empty(store.Items);
        Assert.Empty(runtime.Added);
    }

    [Fact]
    public async Task P4_01_AGoodCrxIsUnpackedRecordedAndLoadedThenCanBeTurnedOffReloadedAndRemoved()
    {
        using var temp = new TempStoreFolder();
        var (crx, id, _) = MakeCrx();
        var store = new ExtensionsStore(temp.Path);
        var runtime = new FakeRuntime();
        var manager = new ExtensionManager(store, new FakeCrxSource(crx));

        var e = await manager.InstallFromStoreAsync("https://chromewebstore.google.com/detail/x/" + id, runtime);
        Assert.Equal("Test Extension", e.Name);
        Assert.Equal("popup.html", e.Popup);
        Assert.Equal(store.FolderFor(id), Assert.Single(runtime.Added));
        Assert.True(File.Exists(Path.Combine(store.FolderFor(id), "manifest.json")));
        Assert.Equal("rt-0", store.Find(id)!.RuntimeId);

        // Off: out of the profile. On: back in.
        await manager.SetEnabledAsync(id, false, runtime);
        Assert.Empty(runtime.Loaded);
        await manager.SetEnabledAsync(id, true, runtime);
        Assert.Single(runtime.Loaded);

        // Removing deletes what the app unpacked.
        await manager.RemoveAsync(id, runtime);
        Assert.Empty(store.Items);
        Assert.Empty(runtime.Loaded);
        Assert.False(Directory.Exists(store.FolderFor(id)));

        // Persisted by the store, atomically written.
        Assert.Empty(new ExtensionsStore(temp.Path).Items);
    }

    [Fact]
    public async Task P4_01_AnUnpackedFolderLoadsAndReloadsFromItsFolderAndIsNeverDeleted()
    {
        using var temp = new TempStoreFolder();
        using var dev = new TempStoreFolder();
        File.WriteAllText(Path.Combine(dev.Path, "manifest.json"), """{"name":"Mine","version":"0.1"}""");
        var store = new ExtensionsStore(temp.Path);
        var runtime = new FakeRuntime();
        var manager = new ExtensionManager(store);

        var e = await manager.LoadUnpackedAsync(dev.Path, runtime);
        Assert.True(e.Unpacked);
        File.WriteAllText(Path.Combine(dev.Path, "manifest.json"), """{"name":"Mine","version":"0.2"}""");
        await manager.ReloadAsync(e.Id, runtime);
        Assert.Equal("0.2", store.Find(e.Id)!.Version);
        Assert.Equal(2, runtime.Added.Count);

        await manager.RemoveAsync(e.Id, runtime);
        Assert.True(File.Exists(Path.Combine(dev.Path, "manifest.json")));
        await Assert.ThrowsAsync<CrxException>(() => manager.LoadUnpackedAsync(temp.Path, runtime));
    }

    [Fact]
    public async Task P4_01_ExtensionsOffMeansNothingIsInstalledOrLoaded()
    {
        using var temp = new TempStoreFolder();
        var (crx, id, _) = MakeCrx();
        var manager = new ExtensionManager(new ExtensionsStore(temp.Path), new FakeCrxSource(crx)) { Enabled = () => false };
        Assert.Equal(CrxFailure.ExtensionsOff, (await Assert.ThrowsAsync<CrxException>(() => manager.InstallFromStoreAsync(id, new FakeRuntime()))).Failure);
    }

    [Fact]
    public void P4_01_ZipEntriesThatEscapeTheFolderAndThemesAreRefused()
    {
        using var temp = new TempStoreFolder();
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write("{}");
            using (var w = new StreamWriter(zip.CreateEntry("../escape.txt").Open())) w.Write("x");
        }
        Assert.Equal(CrxFailure.Unpack, Assert.Throws<CrxException>(() => Crx.Unpack(memory.ToArray(), Path.Combine(temp.Path, "out"))).Failure);
        Assert.False(File.Exists(Path.Combine(temp.Path, "escape.txt")));
        Assert.Equal(CrxFailure.Theme, Assert.Throws<CrxException>(() => Crx.Unpack(ZipOf("""{"name":"t","theme":{}}"""), Path.Combine(temp.Path, "theme"))).Failure);
    }

    // ---- 4.2 Passwords ----

    [Fact]
    public void P4_02_CredentialsLiveOnlyInCredentialManagerNeverInJsonOrLogs()
    {
        Assert.Equal("SearchWin:site:", PasswordVaultSecretStore.ResourcePrefix);

        // The real vault, under a throwaway resource name of this test's own.
        var tag = "SearchWinTest:" + Guid.NewGuid().ToString("N") + ":";
        var vault = new PasswordVaultSecretStore(tag);
        try
        {
            vault.Put("example.com", "me", "p4ssw0rd-real");
            Assert.Equal("p4ssw0rd-real", vault.GetPassword("example.com", "me"));
            Assert.Equal(new SavedAccount("example.com", "me"), Assert.Single(vault.List()));
            Assert.StartsWith(tag, vault.ResourceFor("example.com"));
        }
        finally
        {
            vault.Remove("example.com", "me");
        }
        Assert.Empty(vault.List());

        // Whole flow through the browser: nothing it writes to its folder holds the password.
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var secrets = (FakeSecrets)browser.SecretStore!;
        var tab = browser.NewTab(new Uri("https://login.example/"));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://login.example","username":"me","password":"hunter2-secret"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://login.example","hasPasswordForm":false}"""));
        Assert.True(browser.SavePendingLogin());
        browser.FlushSession();
        Assert.Equal("hunter2-secret", secrets.GetPassword("login.example", "me"));
        foreach (var file in Directory.EnumerateFiles(temp.Path, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("hunter2-secret", File.ReadAllText(file));
    }

    [Fact]
    public void P4_02_ASavedPasswordIsNeverOfferedToAnotherSiteOrACrossOriginFrame()
    {
        var store = new FakeSecrets();
        var service = new PasswordsService(store, new FakeVerifier(true));
        Assert.True(service.Save(new Uri("https://accounts.bank.example/login"), "me", "pw"));
        Assert.Equal("bank.example", Assert.Single(service.All()).Site);

        // Same registrable domain, another subdomain: yes.
        Assert.Single(service.OffersFor(new Uri("https://www.bank.example/")));
        // Another site, a look-alike, a suffix trick, plain http: no.
        foreach (var other in new[] { "https://bank.example.evil.test/", "https://evilbank.example/", "https://other.example/", "http://bank.example/", "https://bank.example.attacker.org/login" })
            Assert.Empty(service.OffersFor(new Uri(other)));
        // Inside a frame of another origin than the page: no. Of the page's own origin: yes.
        var top = new Uri("https://www.bank.example/");
        Assert.Empty(service.OffersFor(top, new Uri("https://ads.tracker.example/frame")));
        Assert.Empty(service.OffersFor(top, new Uri("https://login.bank.example/frame")));
        Assert.Single(service.OffersFor(top, new Uri("https://www.bank.example/frame")));
        Assert.Null(service.PasswordToFill(new Uri("https://other.example/"), null, "bank.example", "me"));
        Assert.Equal("pw", service.PasswordToFill(top, null, "bank.example", "me"));

        // Localhost over http is fine; any other http is not.
        Assert.True(FillPolicy.MayOffer("localhost", new Uri("http://localhost:3000/"), null));
        Assert.False(FillPolicy.MayOffer("example.com", new Uri("http://example.com/")));
    }

    [Fact]
    public void P4_02_NothingIsFilledUntilAnAccountIsPickedAndAFocusOnlyOffers()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var host = (MockTabHost)browser.EnsureHost(browser.NewTab(new Uri("https://site.example/")));
        browser.SavedPasswords.Save(new Uri("https://site.example/"), "me", "pw");
        var tab = browser.ActiveTab!;

        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"focus","origin":"https://site.example","field":"password","x":10,"y":20,"w":100,"h":20}"""));
        Assert.NotNull(browser.CurrentOffer);
        Assert.Equal(10, browser.CurrentOffer!.X);
        Assert.DoesNotContain(host.Scripts, s => s.Contains("__searchWinFill"));

        // A focus reported from another origin than the page is dropped.
        browser.DismissOffer();
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"focus","origin":"https://evil.example","field":"password","x":1,"y":1}"""));
        Assert.Null(browser.CurrentOffer);
    }

    [Fact]
    public void P4_02_SavingIsOfferedOnlyAfterASignInSucceeded()
    {
        var tracker = new LoginTracker();
        var tab = Guid.NewGuid();
        tracker.Submitted(tab, "example.com", "me", "pw");
        // The form came back (wrong password): nothing to save.
        Assert.Null(tracker.Loaded(tab, "example.com", pageHasPasswordForm: true));
        Assert.False(tracker.Has(tab));

        tracker.Submitted(tab, "example.com", "me", "pw");
        // Landed on another site: nothing.
        Assert.Null(tracker.Loaded(tab, "other.example", pageHasPasswordForm: false));

        tracker.Submitted(tab, "example.com", "me", "pw");
        var offer = tracker.Loaded(tab, "example.com", pageHasPasswordForm: false);
        Assert.Equal("me", offer!.Username);
        Assert.Null(tracker.Loaded(tab, "example.com", false)); // dropped once decided

        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var t = browser.NewTab(new Uri("https://example.com/login"));
        browser.HandlePageMessage(t, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"pw"}"""));
        browser.HandlePageMessage(t, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":true}"""));
        Assert.Null(browser.CurrentSavePrompt);
        browser.HandlePageMessage(t, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"pw"}"""));
        browser.HandlePageMessage(t, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false}"""));
        Assert.NotNull(browser.CurrentSavePrompt);
        Assert.Empty(browser.SavedPasswords.All());
        browser.DismissSavePrompt();
        Assert.Empty(browser.SavedPasswords.All());
    }

    [Fact]
    public void P4_02_SpaSignInOffersToSaveWithoutNavigation()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var tab = browser.NewTab(new Uri("https://example.com/login"));

        // A single-page app submits with script and removes the form; the document never reloads.
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"pw"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false}"""));

        Assert.NotNull(browser.CurrentSavePrompt);
        Assert.Equal(tab.Id, browser.ActiveSavePrompt!.Login.Tab);
        Assert.Empty(browser.SavedPasswords.All());

        Assert.True(browser.SavePendingLogin());
        Assert.Null(browser.CurrentSavePrompt);
        Assert.Equal("pw", ((FakeSecrets)browser.SecretStore!).GetPassword("example.com", "me"));
    }

    [Fact]
    public void P4_02_FailedSignInDropsThePendingLogin()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var tab = browser.NewTab(new Uri("https://example.com/login"));

        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"wrong"}"""));
        // The form is still there after the wait: the password did not work.
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"stalled","origin":"https://example.com"}"""));
        // A later page on the same site must not turn the old attempt into a save prompt.
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false}"""));

        Assert.Null(browser.CurrentSavePrompt);
        Assert.Empty(browser.SavedPasswords.All());
    }

    [Fact]
    public void P4_02_WithdrawCoversAPendingOrShownSignIn()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var tab = browser.NewTab(new Uri("https://example.com/login"));

        // The page withdrew before the loaded message: nothing is held, so nothing is offered.
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"pw","attempt":"a1"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"withdraw","origin":"https://example.com","attempt":"a1"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false,"attempt":"a1"}"""));
        Assert.Null(browser.CurrentSavePrompt);

        // The prompt was already shown: a withdraw takes it back.
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"pw","attempt":"a2"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false,"attempt":"a2"}"""));
        Assert.NotNull(browser.CurrentSavePrompt);
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"withdraw","origin":"https://example.com","attempt":"a2"}"""));
        Assert.Null(browser.CurrentSavePrompt);
        Assert.Empty(browser.SavedPasswords.All());
    }

    [Fact]
    public void P4_02_AnOlderAttemptCannotStallOrWithdrawANewerOne()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var tab = browser.NewTab(new Uri("https://example.com/login"));

        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"old","attempt":"a1"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"new","attempt":"a2"}"""));
        // Late messages from the first attempt must leave the second alone.
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"stalled","origin":"https://example.com","attempt":"a1"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false,"attempt":"a2"}"""));
        Assert.NotNull(browser.CurrentSavePrompt);

        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"withdraw","origin":"https://example.com","attempt":"a1"}"""));
        Assert.NotNull(browser.CurrentSavePrompt);

        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"withdraw","origin":"https://example.com","attempt":"a2"}"""));
        Assert.Null(browser.CurrentSavePrompt);
    }

    [Fact]
    public void P4_02_SavePromptBelongsToTheActiveTab()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var first = browser.NewTab(new Uri("https://one.example.com/login"));
        var second = browser.NewTab(new Uri("https://two.example.com/"));

        browser.Select(first);
        browser.HandlePageMessage(first, Json("""{"type":"form","op":"submit","origin":"https://one.example.com","username":"me","password":"pw"}"""));
        browser.HandlePageMessage(first, Json("""{"type":"form","op":"loaded","origin":"https://one.example.com","hasPasswordForm":false}"""));
        Assert.NotNull(browser.ActiveSavePrompt);

        browser.Select(second);
        Assert.NotNull(browser.CurrentSavePrompt);
        Assert.Null(browser.ActiveSavePrompt);

        browser.Select(first);
        Assert.NotNull(browser.ActiveSavePrompt);
    }

    [Fact]
    public void P4_02_EscapeDismissesTheSavePrompt()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var tab = browser.NewTab(new Uri("https://example.com/login"));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"submit","origin":"https://example.com","username":"me","password":"pw"}"""));
        browser.HandlePageMessage(tab, Json("""{"type":"form","op":"loaded","origin":"https://example.com","hasPasswordForm":false}"""));
        Assert.NotNull(browser.CurrentSavePrompt);

        browser.HandleEscape();

        Assert.Null(browser.CurrentSavePrompt);
    }

    [Fact]
    public void P4_02_ClosingATabDropsItsPendingLoginAndPrompt()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "passwords");
        var first = browser.NewTab(new Uri("https://one.example.com/login"));
        browser.NewTab(new Uri("https://two.example.com/"));

        browser.Select(first);
        browser.HandlePageMessage(first, Json("""{"type":"form","op":"submit","origin":"https://one.example.com","username":"me","password":"pw"}"""));
        browser.HandlePageMessage(first, Json("""{"type":"form","op":"loaded","origin":"https://one.example.com","hasPasswordForm":false}"""));
        Assert.NotNull(browser.CurrentSavePrompt);

        browser.CloseTab(first);

        Assert.Null(browser.CurrentSavePrompt);
        Assert.Empty(browser.SavedPasswords.All());
    }

    [Fact]
    public async Task P4_02_ImportFromACsvAddsOnceAndCopyingNeedsWindowsHello()
    {
        const string csv = "name,url,username,password,note\r\nBank,https://bank.example/login,me,\"p,w\"\"1\",\r\nBad,ftp://x.example/,a,b,\r\n";
        var store = new FakeSecrets();
        var denied = new FakeVerifier(false);
        var service = new PasswordsService(store, denied);

        Assert.Equal(new ImportCount(1, 0, 0), service.ImportCsv(csv));
        Assert.Equal(new ImportCount(0, 0, 1), service.ImportCsv(csv));
        Assert.Equal("p,w\"1", store.GetPassword("bank.example", "me"));

        Assert.Null(await service.PasswordToCopyAsync("bank.example", "me"));
        Assert.Equal(1, denied.Asked);
        var allowed = new PasswordsService(store, new FakeVerifier(true));
        Assert.Equal("p,w\"1", await allowed.PasswordToCopyAsync("bank.example", "me"));
    }

    // ---- 4.3 / 4.4 / 4.5 scripts and shortcuts ----

    [Fact]
    public void P4_03_FloatVideoAndDuskShortcutsAreBoundOnceAndOnlyBridgedWhileTheirFeatureIsOn()
    {
        Assert.Equal("view.float", Commands.MatchBridgeName("ctrl+shift+p")!.Id);
        Assert.Equal("view.dusk", Commands.MatchBridgeName("ctrl+shift+d")!.Id);
        var keys = Commands.All.Where(c => c.DefaultKey.HasValue).Select(c => c.DefaultKey!.Value.Normalize()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());

        using var temp = new TempStoreFolder();
        using var browser = Open(temp);
        Assert.DoesNotContain("ctrl+shift+p", Commands.BridgeNames(browser.FeatureOn));
        browser.SetExtra("floatVideo", true);
        Assert.Contains("ctrl+shift+p", Commands.BridgeNames(browser.FeatureOn));
        Assert.Contains("requestPictureInPicture", PageScripts.Float());
    }

    [Fact]
    public async Task P4_04_DarkenIsRememberedPerSiteAndRunsInThePage()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "dusk");
        var tab = browser.NewTab(new Uri("https://www.news.example/story"));
        var host = (MockTabHost)browser.EnsureHost(tab);

        Assert.True(browser.ToggleDusk());
        Assert.True(browser.IsActiveDark);
        Assert.Contains("news.example", PageScripts.Dusk(browser.DuskSites));
        Assert.Contains(host.Scripts, s => s.Contains("__searchWinDuskState"));
        Assert.Contains("news.example", File.ReadAllText(Path.Combine(temp.Path, "dusk.json")));

        // Remembered: a new browser on the same folder knows it. The script keeps images and SVG as they are.
        using var again = Open(temp, "dusk");
        Assert.True(again.DuskSites.IsDark("news.example"));
        var script = ScriptLoader.Load("dusk.js");
        Assert.Contains("IMG", script);
        Assert.Contains("SVG", script);
        Assert.DoesNotContain("invert(", script);

        Assert.False(browser.ToggleDusk());
        Assert.False(browser.DuskSites.IsDark("news.example"));
        await Task.CompletedTask;
    }

    [Fact]
    public void P4_05_SiteStylesAreKeptPerSiteInjectedAtDocumentCreationAndCanBeOff()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "siteStyles");
        var tab = browser.NewTab(new Uri("https://docs.example/x"));
        var host = (MockTabHost)browser.EnsureHost(tab);

        browser.SaveSiteStyle("docs.example", "body{max-width:60ch}", off: false);
        Assert.Contains("max-width:60ch", PageScripts.SiteStyles(browser.Styles));
        Assert.Contains(host.Scripts, s => s.Contains("__searchWinApplySiteStyle") && s.Contains("max-width:60ch"));
        Assert.Contains("__searchWinSheet", PageScripts.SiteStyles(browser.Styles)); // adopted sheet: before the document has a body

        browser.SaveSiteStyle("docs.example", "body{max-width:60ch}", off: true);
        Assert.DoesNotContain("max-width:60ch", PageScripts.SiteStyles(browser.Styles));
        Assert.Equal("body{max-width:60ch}", browser.Styles.Find("docs.example")!.Css); // kept, just off
        Assert.Equal("{}", browser.Styles.MapJson());

        // A feature that is off registers nothing.
        using var off = Open(new TempStoreFolder());
        Assert.All(off.BuildExtraScripts("n").Values, v => Assert.Equal("", v));
    }

    [Fact]
    public void P4_06_CaptureNamesFilesAfterTheSiteAndTheTime()
    {
        var name = SearchWin.Capture.CaptureNaming.FileName(new DateTimeOffset(2026, 11, 28, 14, 3, 9, TimeSpan.Zero), "news.example/..\\x");
        Assert.EndsWith("capture 2026-11-28 at 14.03.09.png", name);
        Assert.DoesNotContain("\\", name);
        Assert.DoesNotContain("/", name);
    }

    // ---- 4.7 Site card and permissions ----

    [Fact]
    public async Task P4_07_PermissionRequestedAsksOncePerSiteAndTheAnswerIsSavedAndApplied()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp);
        var tab = browser.NewTab(new Uri("https://meet.example/room"));
        var asked = new List<(string, PermissionKind)>();
        browser.PermissionPrompt = (host, kind) => { asked.Add((host, kind)); return Task.FromResult<bool?>(true); };
        var origin = new Uri("https://meet.example/room");

        Assert.True(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Camera));
        Assert.True(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Camera));
        Assert.Single(asked);
        // A different kind is a different question.
        Assert.True(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Microphone));
        Assert.Equal(2, asked.Count);

        // Saved: a new run of the app does not ask again.
        using var again = Open(temp);
        var tab2 = again.NewTab(origin);
        again.PermissionPrompt = (_, _) => throw new InvalidOperationException("asked again");
        Assert.True(await again.DecidePermissionAsync(tab2, origin, PermissionKind.Camera));

        // A refusal is kept too, and the card can change it.
        browser.PermissionPrompt = (_, _) => Task.FromResult<bool?>(false);
        Assert.False(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Location));
        Assert.False(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Location));
        browser.SetSitePermission(tab, PermissionKind.Location, PermissionAnswer.Allow);
        Assert.True(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Location));
        Assert.Equal(PermissionAnswer.Allow, browser.DescribeActiveSite()!.Permissions[PermissionKind.Location]);

        // A dismissed question keeps nothing.
        browser.PermissionPrompt = (_, _) => Task.FromResult<bool?>(null);
        Assert.False(await browser.DecidePermissionAsync(tab, origin, PermissionKind.Notifications));
        Assert.Equal(PermissionAnswer.Ask, browser.SitePermissions.Get("meet.example", PermissionKind.Notifications));
    }

    [Fact]
    public async Task P4_07_APrivateTabsAnswerIsNotWrittenDown()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp);
        browser.SetOrganizing("privateTabs", true);
        var tab = browser.NewPrivateTab(new Uri("https://p.example/"))!;
        browser.PermissionPrompt = (_, _) => Task.FromResult<bool?>(true);
        Assert.True(await browser.DecidePermissionAsync(tab, new Uri("https://p.example/"), PermissionKind.Camera));
        Assert.False(File.Exists(Path.Combine(temp.Path, "permissions.json")));
    }

    [Fact]
    public void P4_07_TheCardShowsSecureAndUnsecureConnectionsAndIsOnByDefaultButOffable()
    {
        Assert.Equal(ConnectionKind.Secure, SiteCard.ConnectionOf(new Uri("https://a.example/")));
        Assert.Equal(ConnectionKind.Insecure, SiteCard.ConnectionOf(new Uri("http://a.example/")));
        Assert.Equal(ConnectionKind.Local, SiteCard.ConnectionOf(new Uri("search://settings")));

        using var temp = new TempStoreFolder();
        using var browser = Open(temp);
        browser.NewTab(new Uri("http://a.example/"));
        Assert.True(browser.Extras.SiteCard);
        Assert.Equal(ConnectionKind.Insecure, browser.DescribeActiveSite()!.Connection);
        browser.SetExtra("siteCard", false);
        Assert.Null(browser.DescribeActiveSite());
    }

    // ---- 4.8 Blocked pop-ups ----

    [Fact]
    public void P4_08_APopupOpenedWithoutAUserGestureIsBlocked()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp);
        var tab = browser.NewTab(new Uri("https://site.example/"));
        var before = browser.Tabs.Count;

        Assert.Null(browser.HandleNewWindowRequest(tab, "https://ads.example/x", isUserInitiated: false));
        Assert.Equal(before, browser.Tabs.Count);
        Assert.Empty(tab.BlockedPopups); // the note is off by default

        // A click opens it, as before.
        Assert.NotNull(browser.HandleNewWindowRequest(tab, "https://site.example/next", isUserInitiated: true));
    }

    [Fact]
    public void P4_08_WithTheNoteOnABlockedPopupIsKeptOpensFromTheNoteAndAlwaysAllowWorks()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp, "blockedPopups");
        var tab = browser.NewTab(new Uri("https://site.example/"));

        Assert.Null(browser.HandleNewWindowRequest(tab, "https://other.example/win", false));
        Assert.Null(browser.HandleNewWindowRequest(tab, "javascript:alert(1)", false));
        Assert.Equal(2, tab.BlockedPopups.Count);
        Assert.Null(PopupSites.Openable(tab.BlockedPopups[1].Url)); // never a javascript: address

        var count = browser.Tabs.Count;
        Assert.NotNull(browser.OpenBlockedPopup(tab, tab.BlockedPopups[0]));
        Assert.Equal(count + 1, browser.Tabs.Count);
        Assert.Single(tab.BlockedPopups);

        for (var i = 0; i < 9; i++) browser.HandleNewWindowRequest(tab, $"https://x{i}.example/", false);
        Assert.Equal(PopupSites.Kept, tab.BlockedPopups.Count);

        browser.AlwaysAllowPopups(tab);
        Assert.Empty(tab.BlockedPopups);
        Assert.NotNull(browser.HandleNewWindowRequest(tab, "https://other.example/win", false));
        Assert.Contains("site.example", File.ReadAllText(Path.Combine(temp.Path, "popups.json")));
    }

    // ---- 4.9 Bring Things Over ----

    private static string MakeChromeProfile(string userData)
    {
        var profile = Path.Combine(userData, "Default");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "Bookmarks"), """
            {"roots":{"bookmark_bar":{"children":[
              {"type":"url","name":"One","url":"https://one.example/"},
              {"type":"folder","name":"Reading","children":[{"type":"url","name":"Two","url":"https://two.example/a"}]},
              {"type":"url","name":"Bad","url":"javascript:alert(1)"}]},"other":{"children":[]}}}
            """);
        using (var db = SqliteReader.Create(Path.Combine(profile, "History")))
        {
            db.Execute("CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT, visit_count INTEGER, last_visit_time INTEGER)");
            db.Execute("INSERT INTO urls(url,title,visit_count,last_visit_time) VALUES('https://one.example/','One',3,13300000000000000)");
            db.Execute("INSERT INTO urls(url,title,visit_count,last_visit_time) VALUES('https://three.example/p','Three',1,13300000100000000)");
            db.Execute("INSERT INTO urls(url,title,visit_count,last_visit_time) VALUES('file:///c:/x','Local',1,13300000100000000)");
        }
        return userData;
    }

    [Fact]
    public void P4_09_RunningAChromeImportTwiceDoesNotCreateDuplicates()
    {
        using var temp = new TempStoreFolder();
        using var chrome = new TempStoreFolder();
        MakeChromeProfile(chrome.Path);
        using var browser = Open(temp);

        var first = browser.ImportFromChromium("Chrome", chrome.Path);
        Assert.Equal(2, first.Bookmarks);
        Assert.Equal(2, first.History);
        var marks = browser.Bookmarks.Sites().Count();
        var folders = browser.Bookmarks.Folders().Count();
        var visits = browser.History.Count;
        Assert.Equal(2, visits);

        var second = browser.ImportFromChromium("Chrome", chrome.Path);
        Assert.True(second.IsEmpty, second.Describe());
        Assert.Equal(marks, browser.Bookmarks.Sites().Count());
        Assert.Equal(folders, browser.Bookmarks.Folders().Count());
        Assert.Equal(visits, browser.History.Count);

        // The folder structure came along, under a folder named for where it came from.
        var top = browser.Bookmarks.Roots.Single(b => b.Title == "Imported from Chrome");
        Assert.Contains(top.Children!, c => c.Title == "Bookmarks bar");
        Assert.Equal("Chrome was not found on this computer.", browser.ImportFromChromium("Chrome", Path.Combine(chrome.Path, "nope")).Problem);
    }

    [Fact]
    public void P4_09_FirefoxBookmarksAndArcSpacesAndPinsImportOnceToo()
    {
        using var temp = new TempStoreFolder();
        using var ff = new TempStoreFolder();
        var profile = Path.Combine(ff.Path, "abc.default");
        Directory.CreateDirectory(profile);
        using (var db = SqliteReader.Create(Path.Combine(profile, "places.sqlite")))
        {
            db.Execute("CREATE TABLE moz_places(id INTEGER PRIMARY KEY, url TEXT, title TEXT)");
            db.Execute("CREATE TABLE moz_bookmarks(id INTEGER PRIMARY KEY, type INTEGER, fk INTEGER, parent INTEGER, position INTEGER, title TEXT)");
            db.Execute("INSERT INTO moz_places VALUES(1,'https://ff.example/','FF')");
            db.Execute("INSERT INTO moz_bookmarks VALUES(1,2,NULL,0,0,'')");
            db.Execute("INSERT INTO moz_bookmarks VALUES(2,2,NULL,1,0,'toolbar')");
            db.Execute("INSERT INTO moz_bookmarks VALUES(3,1,1,2,0,'FF')");
        }
        using var browser = Open(temp);
        browser.SetOrganizing("spaces", true);
        Assert.Equal(1, browser.ImportFromFirefox(ff.Path).Bookmarks);
        Assert.True(browser.ImportFromFirefox(ff.Path).IsEmpty);

        const string arc = """
            {"sidebar":{"containers":[{"spaces":[{"title":"Work","profile":{"default":{}},"newContainerIDs":["pinned","c1","unpinned","c2"]}],
             "items":[{"id":"c1","childrenIds":["t1","f1"]},
              {"id":"t1","title":"Docs","data":{"tab":{"savedURL":"https://docs.example/","savedTitle":"Docs"}}},
              {"id":"f1","title":"Group","childrenIds":["t2"],"data":{"list":{}}},
              {"id":"t2","data":{"tab":{"savedURL":"https://user:secret@two.example/","savedTitle":"Two"}}}]}]}}
            """;
        var data = ArcSidebar.Parse(arc)!;
        Assert.Equal("Work", Assert.Single(data.Spaces).Name);
        var first = browser.ImportArc(data);
        Assert.Equal(1, first.Spaces);
        Assert.Equal(2, first.Pins);
        Assert.True(browser.ImportArc(data).IsEmpty);
        Assert.Single(browser.Spaces, s => s.Name == "Work");
        var pins = new PinsStore(temp.Path).Read().BySpace[browser.Spaces.Single(s => s.Name == "Work").Id];
        Assert.Equal(2, pins.Count);
        Assert.DoesNotContain(pins, p => p.Home.Contains("secret"));
    }

    [Fact]
    public void P4_09_SessionFilesGiveTheLastPageOfEachTab()
    {
        byte[] Command(byte id, byte[] payload) => [.. BitConverter.GetBytes((ushort)(payload.Length + 1)), id, .. payload];
        byte[] Nav(int tab, int index, string url)
        {
            var u = Encoding.UTF8.GetBytes(url);
            var body = new List<byte>();
            body.AddRange(BitConverter.GetBytes(tab));
            body.AddRange(BitConverter.GetBytes(index));
            body.AddRange(BitConverter.GetBytes(u.Length));
            body.AddRange(u);
            return [.. BitConverter.GetBytes(body.Count), .. body];
        }
        var file = new List<byte>(Encoding.ASCII.GetBytes("SNSS"));
        file.AddRange(BitConverter.GetBytes(1));
        file.AddRange(Command(6, Nav(1, 0, "https://a.example/")));
        file.AddRange(Command(6, Nav(1, 1, "https://a.example/two")));
        file.AddRange(Command(6, Nav(2, 0, "https://b.example/")));
        Assert.Equal(["https://a.example/two", "https://b.example/"], Snss.Tabs(file.ToArray()).Select(u => u.AbsoluteUri));
        Assert.Empty(Snss.Tabs([1, 2, 3]));
    }

    // ---- 4.10 Live folders and routes ----

    [Fact]
    public async Task P4_10_FeedsAreReadRssAndAtomAndOnlyDueOnesAreFetched()
    {
        const string rss = """<rss version="2.0"><channel><title>News</title><item><title>First</title><link>https://n.example/1</link></item><item><title>Bad</title><link>javascript:x</link></item></channel></rss>""";
        const string atom = """<feed xmlns="http://www.w3.org/2005/Atom"><title>Blog</title><entry><title>Post</title><link href="https://b.example/p" rel="alternate"/></entry></feed>""";
        var r = FeedParser.Parse(rss)!;
        Assert.Equal("News", r.Title);
        Assert.Equal("https://n.example/1", Assert.Single(r.Items).Link);
        Assert.Equal("https://b.example/p", Assert.Single(FeedParser.Parse(atom)!.Items).Link);
        Assert.Null(FeedParser.Parse("<html><body>no</body></html>"));
        Assert.Null(FeedParser.Parse("""<!DOCTYPE x [<!ENTITY a "b">]><rss><channel><title>t</title></channel></rss>"""));

        using var temp = new TempStoreFolder();
        var handler = new MapHandler();
        handler.Responses["https://n.example/feed.xml"] = Encoding.UTF8.GetBytes(rss);
        var store = new LiveFolderStore(temp.Path, handler);
        var folder = Guid.NewGuid();
        var live = store.Follow(folder, new Uri("https://n.example/feed.xml"), "Mine");
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await store.RefreshDueAsync(t0);
        Assert.Equal(1, handler.Count);
        Assert.Single(live.Items);
        await store.RefreshDueAsync(t0.AddMinutes(10));
        Assert.Equal(1, handler.Count);
        await store.RefreshDueAsync(t0.AddMinutes(31));
        Assert.Equal(2, handler.Count);

        Assert.Single(new LiveFolderStore(temp.Path).All); // kept
    }

    [Fact]
    public async Task P4_10_LiveFoldersMakeNoRequestWhileOffAndRouteRulesPickTheMostSpecificSite()
    {
        using var temp = new TempStoreFolder();
        var handler = new RecordingHttpMessageHandler();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path, handler);
        browser.RestoreSession();
        await browser.RefreshFeedsAsync();
        Assert.Equal(0, handler.RequestCount);
        Assert.False(File.Exists(Path.Combine(temp.Path, "livefolders.json")));

        Assert.Equal("notion.so", SpaceRoutes.SiteOf("https://www.Notion.so/x"));
        Assert.Equal("notion.so", SpaceRoutes.SiteOf("*.notion.so"));
        Assert.Null(SpaceRoutes.SiteOf("not a site"));

        browser.SetOrganizing("spaces", true);
        var work = browser.AddSpace("Work");
        var docs = browser.AddSpace("Docs");
        browser.SetExtra("spaceRoutes", true);
        Assert.True(browser.AddRoute("notion.so", work.Id));
        Assert.True(browser.AddRoute("wiki.notion.so", docs.Id));
        Assert.Equal(work.Id, browser.RouteForOutsideLink(new Uri("https://www.notion.so/page")));
        Assert.Equal(docs.Id, browser.RouteForOutsideLink(new Uri("https://team.wiki.notion.so/page")));
        Assert.Null(browser.RouteForOutsideLink(new Uri("https://example.com/")));

        // A link from another app opens in the routed space.
        browser.HandleExternalUrl("https://notion.so/a");
        Assert.Equal(work.Id, browser.CurrentSpaceId);
        browser.SetExtra("spaceRoutes", false);
        Assert.Null(browser.RouteForOutsideLink(new Uri("https://notion.so/a")));
    }

    // ---- 4.11 Updater (notify-only) ----

    private static byte[] Release(string tag, string page = "https://github.com/evolto06/Pane/releases/tag/TAG", bool prerelease = false) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { tag_name = tag, html_url = page.Replace("TAG", tag), draft = false, prerelease }));

    private static Browser UpdaterBrowser(TempStoreFolder temp, MapHandler handler, string current = "1.0.0")
    {
        var browser = new Browser(new MockTabHostFactory(), temp.Path) { UpdateHandler = handler, CurrentVersion = Version.Parse(current) };
        browser.RestoreSession();
        return browser;
    }

    [Fact]
    public async Task P4_11_TheUpdaterAsksOncePerDayWithNothingAboutThePerson()
    {
        var handler = new MapHandler();
        handler.Responses[UpdateCheck.Feed.AbsoluteUri] = Release("v2.0.0");
        var check = new UpdateCheck(new Version(1, 0, 0, 0), handler);
        var now = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset? last = null;

        var first = await check.CheckIfDueAsync(last, now, at => last = at);
        Assert.Equal(UpdateOutcome.Available, first.Outcome);
        Assert.Equal("2.0.0", first.Update!.Version);
        Assert.Equal(now, last);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.github.com/repos/evolto06/Pane/releases/latest", request.RequestUri!.AbsoluteUri); // no query string, no id
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.False(request.Headers.Contains("Cookie"));
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.Equal("Pane", Assert.Single(request.Headers.UserAgent).Product!.ToString()); // GitHub needs one; no version

        Assert.Equal(UpdateOutcome.NotDue, (await check.CheckIfDueAsync(last, now.AddHours(23), at => last = at)).Outcome);
        Assert.Single(handler.Requests);
        Assert.NotEqual(UpdateOutcome.NotDue, (await check.CheckIfDueAsync(last, now.AddHours(25), at => last = at)).Outcome);
        Assert.Equal(2, handler.Count);
    }

    [Theory]
    [InlineData("v1.0.0", "1.0.0.0", UpdateOutcome.UpToDate)]
    [InlineData("1.0", "1.0.0.0", UpdateOutcome.UpToDate)]
    [InlineData("v0.9.9", "1.0.0.0", UpdateOutcome.UpToDate)]
    [InlineData("v1.0.1", "1.0.0.0", UpdateOutcome.Available)]
    [InlineData("V1.10.0", "1.9.0.0", UpdateOutcome.Available)]
    [InlineData("nightly", "1.0.0.0", UpdateOutcome.Failed)]
    public void P4_11_TheReleaseTagIsComparedWithTheRunningVersion(string tag, string current, UpdateOutcome expected)
    {
        var json = Encoding.UTF8.GetString(Release(tag));
        Assert.Equal(expected, UpdateCheck.Read(json, Version.Parse(current)).Outcome);
    }

    [Fact]
    public void P4_11_AReleasePageOffGitHubOrAPreReleaseIsNeverOffered()
    {
        var elsewhere = Encoding.UTF8.GetString(Release("v9.0.0", "https://evil.example/TAG"));
        Assert.Equal(UpdateOutcome.Failed, UpdateCheck.Read(elsewhere, new Version(1, 0)).Outcome);
        var plain = Encoding.UTF8.GetString(Release("v9.0.0", "http://github.com/evolto06/Pane/releases/tag/TAG"));
        Assert.Equal(UpdateOutcome.Failed, UpdateCheck.Read(plain, new Version(1, 0)).Outcome);
        var pre = Encoding.UTF8.GetString(Release("v9.0.0", prerelease: true));
        Assert.Equal(UpdateOutcome.UpToDate, UpdateCheck.Read(pre, new Version(1, 0)).Outcome);
    }

    [Fact]
    public async Task P4_11_ANewerReleaseIsAnnouncedOnceAndOpensItsPageNothingIsDownloaded()
    {
        using var temp = new TempStoreFolder();
        var handler = new MapHandler();
        handler.Responses[UpdateCheck.Feed.AbsoluteUri] = Release("v2.0.0");
        using var browser = UpdaterBrowser(temp, handler);
        Assert.True(browser.Extras.Updater);

        var shown = 0;
        browser.UpdateAvailable += () => shown++;
        await browser.CheckForUpdateAsync();
        await browser.CheckForUpdateAsync(DateTimeOffset.UtcNow.AddDays(2)); // a second check finds the same version
        Assert.Equal(1, shown);
        Assert.Equal("Pane 2.0.0 is available.", browser.UpdateNotice);
        Assert.All(handler.Requests, r => Assert.Equal(UpdateCheck.Feed, r.RequestUri)); // only the feed: no download

        var tab = browser.OpenUpdatePage();
        Assert.NotNull(tab);
        Assert.Equal("https://github.com/evolto06/Pane/releases/tag/v2.0.0", tab!.Url!.AbsoluteUri);
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "Updates")));
    }

    [Fact]
    public async Task P4_11_AFoundReleaseIsRememberedUntilThisBuildIsAsNew()
    {
        using var temp = new TempStoreFolder();
        var handler = new MapHandler();
        handler.Responses[UpdateCheck.Feed.AbsoluteUri] = Release("v2.0.0");
        using (var browser = UpdaterBrowser(temp, handler))
            await browser.CheckForUpdateAsync();

        // The next launch shows it without asking again (the check is not due).
        using (var again = UpdaterBrowser(temp, handler))
        {
            var shown = 0;
            again.UpdateAvailable += () => shown++;
            await again.CheckForUpdateAsync();
            Assert.Equal(1, shown);
            Assert.Single(handler.Requests);
        }

        // Once this build is 2.0.0, it is no longer offered.
        using var updated = UpdaterBrowser(temp, handler, current: "2.0.0");
        Assert.Null(updated.NewerRelease);
        Assert.Null(updated.OpenUpdatePage());
    }

    [Fact]
    public async Task P4_11_WithTheUpdaterOffNoRequestIsMade()
    {
        using var temp = new TempStoreFolder();
        var handler = new MapHandler();
        using var browser = UpdaterBrowser(temp, handler);
        browser.SetExtra("updater", false);
        await browser.CheckForUpdateAsync();
        Assert.Equal(0, handler.Count);
    }

    // ---- 4.11 Update and restart ----

    private const string Releases = "https://github.com/evolto06/Pane/releases/download/v2.0.0/";

    private static byte[] ReleaseZip(bool withExe = true)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in withExe ? new[] { "Pane.exe", "LICENSE", "Pane.dll" } : new[] { "LICENSE" })
                using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("new " + name);
        }
        return memory.ToArray();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] ReleaseWithAssets(string rid, string? zipHost = null, bool withSetup = true)
    {
        var assets = new List<object>
        {
            new { name = $"Pane-2.0.0-{rid}.zip", browser_download_url = (zipHost ?? Releases) + $"Pane-2.0.0-{rid}.zip" },
            new { name = "SHA256SUMS.txt", browser_download_url = Releases + "SHA256SUMS.txt" }
        };
        if (withSetup)
            assets.Add(new { name = $"Pane-2.0.0-{rid}-setup.exe", browser_download_url = Releases + $"Pane-2.0.0-{rid}-setup.exe" });
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            tag_name = "v2.0.0",
            html_url = "https://github.com/evolto06/Pane/releases/tag/v2.0.0",
            draft = false,
            prerelease = false,
            assets
        }));
    }

    private static readonly byte[] SetupBytes = Encoding.UTF8.GetBytes("MZ pretend setup");

    private sealed class InstallRig : IDisposable
    {
        public TempStoreFolder Store { get; } = new();
        public TempStoreFolder App { get; } = new();
        public MapHandler Handler { get; } = new();
        public List<System.Diagnostics.ProcessStartInfo> Started { get; } = [];
        public Browser Browser { get; }
        public int Quits;

        public InstallRig(byte[] zip, string? sumsHash = null, bool releaseFolder = true, bool installed = false, bool withSetup = true)
        {
            var rid = UpdateCheck.RuntimeId!;
            var zipName = $"Pane-2.0.0-{rid}.zip";
            var setupName = $"Pane-2.0.0-{rid}-setup.exe";
            Handler.Responses[UpdateCheck.Feed.AbsoluteUri] = ReleaseWithAssets(rid, withSetup: withSetup);
            Handler.Responses[Releases + zipName] = zip;
            Handler.Responses[Releases + setupName] = SetupBytes;
            Handler.Responses[Releases + "SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(
                $"{sumsHash ?? Sha(zip)}  {zipName}\n{sumsHash ?? Sha(SetupBytes)}  {setupName}\n{new string('0', 64)}  other.zip\n");
            File.WriteAllText(Path.Combine(App.Path, "Pane.exe"), "old");
            if (releaseFolder) File.WriteAllText(Path.Combine(App.Path, "LICENSE"), "MIT");
            if (installed) File.WriteAllText(Path.Combine(App.Path, "unins000.exe"), "uninstaller");
            Browser = new Browser(new MockTabHostFactory(), Store.Path)
            {
                UpdateHandler = Handler,
                CurrentVersion = new Version(1, 0, 0),
                AppFolder = App.Path,
                AppProcessId = 4242,
                UpdateProcessStarter = info => { Started.Add(info); return true; }
            };
            Browser.RestoreSession();
            Browser.QuitForUpdate += () => Quits++;
        }

        public void Dispose()
        {
            Browser.Dispose();
            Store.Dispose();
            App.Dispose();
        }
    }

    [Fact]
    public void P4_11_TheZipForThisPCAndTheChecksumListAreTakenFromTheRelease()
    {
        var json = Encoding.UTF8.GetString(ReleaseWithAssets("win-arm64"));
        var arm = UpdateCheck.Read(json, new Version(1, 0), "win-arm64").Update!;
        Assert.True(arm.CanInstall);
        Assert.Equal(Releases + "Pane-2.0.0-win-arm64.zip", arm.Zip);
        Assert.Equal(Releases + "SHA256SUMS.txt", arm.Sums);

        // No zip for this architecture: the release is still offered, but only as a page.
        Assert.False(UpdateCheck.Read(json, new Version(1, 0), "win-x64").Update!.CanInstall);

        // A download address off GitHub is ignored.
        var elsewhere = Encoding.UTF8.GetString(ReleaseWithAssets("win-x64", "https://evil.example/"));
        Assert.Null(UpdateCheck.Read(elsewhere, new Version(1, 0), "win-x64").Update!.Zip);
    }

    [Fact]
    public void P4_11_TheChecksumListIsReadInSha256sumFormat()
    {
        var hash = new string('a', 64);
        Assert.Equal(hash, UpdateInstall.ExpectedHash($"{new string('b', 64)}  x.zip\r\n{hash}  Pane-2.0.0-win-x64.zip\r\n", "Pane-2.0.0-win-x64.zip"));
        Assert.Equal(hash, UpdateInstall.ExpectedHash($"{hash} *Pane.zip", "Pane.zip"));
        Assert.Null(UpdateInstall.ExpectedHash($"{hash}  Pane.zip", "Other.zip"));
        Assert.Null(UpdateInstall.ExpectedHash($"{new string('z', 64)}  Pane.zip", "Pane.zip"));
    }

    [Fact]
    public async Task P4_11_UpdateAndRestartDownloadsChecksUnpacksAndHandsOverToTheHelper()
    {
        using var rig = new InstallRig(ReleaseZip());
        await rig.Browser.CheckForUpdateAsync();
        Assert.Null(rig.Browser.UpdateBlocker);
        Assert.Single(rig.Handler.Requests); // nothing is downloaded before the button is pressed
        Assert.Empty(rig.Started);

        Assert.Null(await rig.Browser.UpdateNowAsync());
        Assert.Equal(1, rig.Quits);

        var staged = Path.Combine(rig.Store.Path, "Updates", "staged-2.0.0");
        Assert.Equal("new Pane.exe", File.ReadAllText(Path.Combine(staged, "Pane.exe")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(rig.App.Path, "Pane.exe"))); // the helper copies, after Pane exits
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(rig.Store.Path, "Updates"), "*.partial"));

        var helper = Assert.Single(rig.Started);
        Assert.Equal("powershell.exe", helper.FileName);
        var args = helper.ArgumentList.ToList();
        string After(string flag) => args[args.IndexOf(flag) + 1];
        Assert.Equal("4242", After("-WaitPid"));
        Assert.Equal(staged, After("-From"));
        Assert.Equal(rig.App.Path.TrimEnd('\\'), After("-To"));
        Assert.Equal(Path.Combine(rig.App.Path, "Pane.exe"), After("-Exe"));
        Assert.Contains("robocopy", File.ReadAllText(After("-File")));
    }

    [Fact]
    public async Task P4_11_AnAlteredOrIncompleteDownloadIsRejectedAndPaneStaysOpen()
    {
        using (var rig = new InstallRig(ReleaseZip(), sumsHash: new string('0', 64)))
        {
            await rig.Browser.CheckForUpdateAsync();
            Assert.Contains("checksum", await rig.Browser.UpdateNowAsync());
            Assert.Empty(rig.Started);
            Assert.Equal(0, rig.Quits);
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(rig.Store.Path, "Updates")));
        }
        using (var rig = new InstallRig(ReleaseZip(withExe: false)))
        {
            await rig.Browser.CheckForUpdateAsync();
            Assert.Contains("does not contain Pane", await rig.Browser.UpdateNowAsync());
            Assert.Empty(rig.Started);
            Assert.False(Directory.Exists(Path.Combine(rig.Store.Path, "Updates", "staged-2.0.0")));
        }
    }

    [Fact]
    public async Task P4_11_ABuildFolderIsNeverUpdatedInPlace()
    {
        using var rig = new InstallRig(ReleaseZip(), releaseFolder: false);
        await rig.Browser.CheckForUpdateAsync();
        Assert.NotNull(rig.Browser.UpdateBlocker);
        Assert.NotNull(await rig.Browser.UpdateNowAsync());
        Assert.Single(rig.Handler.Requests); // only the daily check
        Assert.Empty(rig.Started);
    }

    [Fact]
    public async Task P4_11_AnInstalledCopyUpdatesByRunningTheCheckedSetupSilently()
    {
        using var rig = new InstallRig(ReleaseZip(), installed: true, releaseFolder: false);
        await rig.Browser.CheckForUpdateAsync();
        Assert.Null(rig.Browser.UpdateBlocker);
        Assert.True(rig.Browser.UpdateAsksForApproval);

        Assert.Null(await rig.Browser.UpdateNowAsync());
        Assert.Equal(1, rig.Quits);
        var setupName = $"Pane-2.0.0-{UpdateCheck.RuntimeId}-setup.exe";
        Assert.DoesNotContain(rig.Handler.Requests, r => r.RequestUri!.AbsoluteUri.EndsWith(".zip")); // the setup, not the zip
        var setup = Path.Combine(rig.Store.Path, "Updates", setupName);
        Assert.Equal(SetupBytes, File.ReadAllBytes(setup));

        var args = Assert.Single(rig.Started).ArgumentList.ToList();
        Assert.Equal(setup, args[args.IndexOf("-Setup") + 1]);
        Assert.DoesNotContain("-From", args);
        Assert.Equal(Path.Combine(rig.App.Path, "Pane.exe"), args[args.IndexOf("-Exe") + 1]);
    }

    [Fact]
    public async Task P4_11_AnInstalledCopyWithoutASetupInTheReleaseOrWithAnAlteredSetupIsNotUpdated()
    {
        using (var rig = new InstallRig(ReleaseZip(), installed: true, withSetup: false))
        {
            await rig.Browser.CheckForUpdateAsync();
            Assert.NotNull(rig.Browser.UpdateBlocker);
            Assert.NotNull(await rig.Browser.UpdateNowAsync());
            Assert.Empty(rig.Started);
        }
        using (var rig = new InstallRig(ReleaseZip(), installed: true, sumsHash: new string('0', 64)))
        {
            await rig.Browser.CheckForUpdateAsync();
            Assert.Contains("checksum", await rig.Browser.UpdateNowAsync());
            Assert.Empty(rig.Started);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(rig.Store.Path, "Updates")));
        }
    }

    [Fact]
    public void P4_11_TheSetupScriptInstallsUnderProgramFilesAndNeverStartsPaneElevated()
    {
        var iss = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "installer", "Pane.iss"));
        Assert.Contains(@"DefaultDirName={autopf}\Pane", iss);
        Assert.Contains("PrivilegesRequired=admin", iss);
        Assert.Contains("D18CD2FC-CDCB-479B-84FD-8CAC99FB11C6", iss); // the AppId later setups find the install by
        Assert.Contains("runasoriginaluser", iss);
        Assert.Contains("Local\\SearchWin_SingleInstance_v1_Mutex", iss);
        Assert.DoesNotContain("[UninstallDelete]\r\nType: filesandordirs", iss);
        Assert.Equal("Pane-2.0.0-win-x64-setup.exe", UpdateCheck.SetupName("2.0.0", "win-x64"));
        Assert.Contains("OutputBaseFilename=Pane-{#AppVersion}-{#Rid}-setup", iss);
    }

    // ---- exit criteria: off by default, and the pieces ----

    [Fact]
    public void P4_Off_EveryExtraIsOffByDefaultExceptSiteCardAndUpdaterAndOffChangesNothing()
    {
        using var temp = new TempStoreFolder();
        using var browser = new Browser(new MockTabHostFactory(), temp.Path);
        browser.RestoreSession();
        foreach (var key in ExtrasSettings.Keys)
            Assert.Equal(key is "siteCard" or "updater", browser.GetExtra(key));

        // With everything off a page gets no Phase 4 script, no shortcut, no store, no file.
        Assert.All(browser.BuildExtraScripts("n").Values, v => Assert.Equal("", v));
        var names = Commands.BridgeNames(browser.FeatureOn);
        Assert.DoesNotContain("ctrl+shift+p", names);
        Assert.DoesNotContain("ctrl+shift+d", names);
        browser.ToggleDusk();
        Assert.Null(browser.ToggleFloatAsync().GetAwaiter().GetResult());
        Assert.False(browser.EditSiteStyle());
        browser.FlushSession();
        foreach (var name in new[] { "dusk.json", "sitestyles.json", "permissions.json", "popups.json", "livefolders.json", "extensions.json" })
            Assert.False(File.Exists(Path.Combine(temp.Path, name)), name);

        // Turning one on and off again returns to that state.
        Assert.True(browser.SetExtra("dusk", true));
        Assert.NotEqual("", browser.BuildExtraScripts("n")[Browser.SlotDusk]);
        Assert.True(browser.SetExtra("dusk", false));
        Assert.Equal("", browser.BuildExtraScripts("n")[Browser.SlotDusk]);
        Assert.False(browser.SetExtra("nonsense", true));
    }

    [Fact]
    public void P4_Settings_TheExtraSettingsAreInTheCatalogAndApplyThroughTheSettingsPage()
    {
        using var temp = new TempStoreFolder();
        using var browser = Open(temp);
        foreach (var key in ExtrasSettings.Keys)
            Assert.NotNull(SettingsCatalog.Find("extras." + key));
        Assert.True(SettingsCatalog.Apply(browser, "extras.dusk", Json("true")));
        Assert.True(browser.Extras.Dusk);
        Assert.False(SettingsCatalog.Apply(browser, "extras.dusk", Json("\"yes\"")));

        var state = browser.HandleSettingsMessage(Json("""{"type":"settings","op":"set","id":"extras.floatVideo","value":true}"""));
        using var doc = JsonDocument.Parse(state);
        Assert.True(doc.RootElement.GetProperty("values").GetProperty("extras.floatVideo").GetBoolean());
        Assert.Contains(doc.RootElement.GetProperty("sections").EnumerateArray(), s => s.GetProperty("id").GetString() == "extensions");
        Assert.True(doc.RootElement.TryGetProperty("lists", out _));

        // Settings written to settings.json.
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(temp.Path, "settings.json")));
        Assert.True(file.RootElement.GetProperty("extras").GetProperty("floatVideo").GetBoolean());
    }

    [Fact]
    public void P4_Scripts_AreEmbeddedFilesWithTheirPlaceholdersAndNoColorLiterals()
    {
        foreach (var name in new[] { "forms.js", "float_video.js", "dusk.js", "site_styles.js" })
        {
            var text = ScriptLoader.Load(name);
            Assert.False(string.IsNullOrWhiteSpace(text), name);
            Assert.False(Regex.IsMatch(text, @"#[0-9a-fA-F]{6}\b|rgba?\("), "color literal in " + name);
        }
        var forms = PageScripts.Forms("n0nce");
        Assert.DoesNotContain("__NONCE__", forms);
        Assert.Contains("\"n0nce\"", forms);
        Assert.Contains("window !== window.top", forms); // a frame never reports
        using var temp = new TempStoreFolder();
        var dusk = PageScripts.Dusk(new SearchWin.Dusk.DuskStore(temp.Path));
        Assert.DoesNotContain("__HOSTS__", dusk);
        Assert.DoesNotContain("__LEVELS__", dusk);
        Assert.Matches("\"ground\":0\\.1", dusk);
    }
}
