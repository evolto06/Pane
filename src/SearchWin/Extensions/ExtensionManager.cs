using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SearchWin.Extensions;

/// <summary>An extension as the WebView2 profile knows it.</summary>
public sealed record RuntimeExtension(string RuntimeId, string Name, bool Enabled);

/// <summary>
/// Where extensions are loaded: <c>CoreWebView2Profile.AddBrowserExtensionAsync</c> in the app, a fake in
/// tests. The environment must have <c>AreBrowserExtensionsEnabled = true</c>.
/// </summary>
public interface IExtensionRuntime
{
    Task<IReadOnlyList<RuntimeExtension>> ListAsync();
    Task<RuntimeExtension> AddAsync(string folder);
    Task RemoveAsync(string runtimeId);
    Task SetEnabledAsync(string runtimeId, bool enabled);
}

/// <summary>The bytes of a CRX from the store's public update address.</summary>
public interface ICrxSource
{
    Task<byte[]> FetchAsync(string id, CancellationToken cancel = default);
}

/// <summary>Fetches from the Chrome Web Store's update address. No cookies, no identifiers of the person.</summary>
public sealed class StoreCrxSource : ICrxSource
{
    private readonly HttpMessageHandler? _handler;

    public StoreCrxSource(HttpMessageHandler? handler = null) => _handler = handler;

    public async Task<byte[]> FetchAsync(string id, CancellationToken cancel = default)
    {
        using var http = _handler is null
            ? new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(60) }
            : new HttpClient(_handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(60) };
        using var response = await http.GetAsync(Crx.DownloadUri(id), cancel);
        if (!response.IsSuccessStatusCode)
            throw new CrxException(CrxFailure.Download, $"The Chrome Web Store answered {(int)response.StatusCode}.");
        var bytes = await response.Content.ReadAsByteArrayAsync(cancel);
        if (bytes.Length == 0)
            throw new CrxException(CrxFailure.Empty, "The Chrome Web Store has nothing for that id. It may have been taken down.");
        return bytes;
    }
}

/// <summary>
/// Installing, removing, turning off and reloading extensions. A store extension is fetched, its CRX3 signature
/// is checked against the id before anything is unpacked, and only then is it written and loaded.
/// </summary>
public sealed class ExtensionManager
{
    private readonly ExtensionsStore _store;
    private readonly ICrxSource _source;

    /// <summary>What it is for the moment: Settings › Extensions off means nothing is installed or loaded.</summary>
    public Func<bool> Enabled { get; set; } = () => true;

    public ExtensionManager(ExtensionsStore store, ICrxSource? source = null)
    {
        _store = store;
        _source = source ?? new StoreCrxSource();
    }

    public ExtensionsStore Store => _store;

    /// <summary>Pasting a store link or an id: fetch, verify, unpack, record, load.</summary>
    public async Task<InstalledExtension> InstallFromStoreAsync(string pasted, IExtensionRuntime? runtime, CancellationToken cancel = default)
    {
        if (!Enabled())
            throw new CrxException(CrxFailure.ExtensionsOff, "Turn on Extensions in Settings first.");
        var id = Crx.IdFromInput(pasted)
                 ?? throw new CrxException(CrxFailure.NotAnId, "That isn't a Chrome Web Store link or extension id.");

        var crx = await _source.FetchAsync(id, cancel);
        var zip = Crx.VerifiedZip(crx, id);            // before anything is unpacked
        if (_store.Find(id) is { } old && runtime is not null) await RemoveFromRuntimeAsync(old, runtime);
        var folder = _store.FolderFor(id);
        Crx.Unpack(zip, folder);

        var extension = ReadManifest(folder, id, unpacked: false);
        _store.Put(extension);
        await LoadAsync(extension, runtime);
        return extension;
    }

    /// <summary>An unpacked folder, for development.</summary>
    public async Task<InstalledExtension> LoadUnpackedAsync(string folder, IExtensionRuntime? runtime)
    {
        if (!Enabled())
            throw new CrxException(CrxFailure.ExtensionsOff, "Turn on Extensions in Settings first.");
        var full = Path.GetFullPath(folder);
        if (!File.Exists(Path.Combine(full, "manifest.json")))
            throw new CrxException(CrxFailure.Unpack, "That folder has no manifest.json.");
        var extension = ReadManifest(full, UnpackedId(full), unpacked: true);
        if (_store.Find(extension.Id) is { } old && runtime is not null) await RemoveFromRuntimeAsync(old, runtime);
        _store.Put(extension);
        await LoadAsync(extension, runtime);
        return extension;
    }

    /// <summary>The Reload button of an unpacked extension: out of the profile and back in, from the folder.</summary>
    public async Task ReloadAsync(string id, IExtensionRuntime? runtime)
    {
        if (_store.Find(id) is not { Unpacked: true } e) return;
        var fresh = ReadManifest(e.Folder, e.Id, unpacked: true);
        fresh.Enabled = e.Enabled;
        _store.Put(fresh);
        if (runtime is null) return;
        await RemoveFromRuntimeAsync(e, runtime);
        if (fresh.Enabled) await LoadAsync(fresh, runtime);
    }

    public async Task RemoveAsync(string id, IExtensionRuntime? runtime)
    {
        if (_store.Find(id) is not { } e) return;
        if (runtime is not null) await RemoveFromRuntimeAsync(e, runtime);
        _store.Remove(id);
        // A folder the app unpacked goes with the extension; one the person pointed at never does.
        if (!e.Unpacked && Directory.Exists(e.Folder))
        {
            try { Directory.Delete(e.Folder, recursive: true); } catch { }
        }
    }

    public async Task SetEnabledAsync(string id, bool enabled, IExtensionRuntime? runtime)
    {
        if (!_store.SetEnabled(id, enabled) || _store.Find(id) is not { } e || runtime is null) return;
        if (enabled) await LoadAsync(e, runtime);
        else await RemoveFromRuntimeAsync(e, runtime);
    }

    /// <summary>
    /// At startup (and when the setting goes on): every extension that is on is in the profile, every one
    /// that is off is not. With the feature off nothing is loaded.
    /// </summary>
    public async Task SyncAsync(IExtensionRuntime runtime)
    {
        var known = await runtime.ListAsync();
        foreach (var e in _store.Items.ToList())
        {
            var loaded = known.FirstOrDefault(k => SameFolderName(k, e));
            var shouldLoad = Enabled() && e.Enabled;
            if (shouldLoad && loaded is null) await LoadAsync(e, runtime);
            else if (!shouldLoad && loaded is not null) await runtime.RemoveAsync(loaded.RuntimeId);
        }
    }

    /// <summary>The profile's extension that is this one: by the id it was given at the last load, else by name.</summary>
    private static bool SameFolderName(RuntimeExtension k, InstalledExtension e) =>
        !string.IsNullOrEmpty(e.RuntimeId)
            ? string.Equals(k.RuntimeId, e.RuntimeId, StringComparison.Ordinal)
            : string.Equals(k.Name, e.Name, StringComparison.Ordinal);

    private async Task LoadAsync(InstalledExtension e, IExtensionRuntime? runtime)
    {
        if (runtime is null || !e.Enabled || !Enabled()) return;
        var added = await runtime.AddAsync(e.Folder);
        if (e.RuntimeId != added.RuntimeId)
        {
            e.RuntimeId = added.RuntimeId;
            _store.Update();
        }
    }

    private static async Task RemoveFromRuntimeAsync(InstalledExtension e, IExtensionRuntime runtime)
    {
        var loaded = (await runtime.ListAsync()).FirstOrDefault(k => SameFolderName(k, e));
        if (loaded is not null) await runtime.RemoveAsync(loaded.RuntimeId);
    }

    /// <summary>The id Chrome gives a folder loaded unpacked, from its path. The manifest's own key is ignored.</summary>
    public static string UnpackedId(string folder) =>
        Crx.Letters(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(folder))).AsSpan(0, 16));

    private static InstalledExtension ReadManifest(string folder, string id, bool unpacked)
    {
        string name = id, version = "";
        string? popup = null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString() ?? id;
            if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String) version = v.GetString() ?? "";
            foreach (var key in new[] { "action", "browser_action", "page_action" })
            {
                if (root.TryGetProperty(key, out var action) && action.ValueKind == JsonValueKind.Object &&
                    action.TryGetProperty("default_popup", out var p) && p.ValueKind == JsonValueKind.String)
                {
                    popup = p.GetString();
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new CrxException(CrxFailure.Unpack, "The extension's manifest couldn't be read.");
        }
        return new InstalledExtension
        {
            Id = id, Name = name, Version = version, Folder = folder, Unpacked = unpacked, Enabled = true, Popup = popup
        };
    }
}
