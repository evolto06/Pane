using SearchWin.Extensions;
using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Chrome extensions (off by default): installed from a Web Store link in Settings, loaded into every profile
/// that is open with AddBrowserExtensionAsync, listed under the puzzle button, pinned beside it.
/// </summary>
public sealed partial class Browser
{
    private readonly Dictionary<string, IExtensionRuntime> _extensionRuntimes = new(StringComparer.Ordinal);

    public string ExtensionNotice { get; private set; } = "";
    public bool ExtensionBusy { get; private set; }

    /// <summary>Set by the window: picks a folder to load unpacked (null if cancelled).</summary>
    public Func<Task<string?>>? FolderPicker { get; set; }

    public bool ExtensionsEnabled => Extras.Extensions;

    /// <summary>A page's profile is ready: its extension support is known, and what is installed is loaded into it.</summary>
    public void OnProfileReady(string profileName, IExtensionRuntime runtime)
    {
        _extensionRuntimes[profileName] = runtime;
        if (Extras.Extensions) _ = SyncOneAsync(runtime);
    }

    private async Task SyncOneAsync(IExtensionRuntime runtime)
    {
        try { await ExtensionManager.SyncAsync(runtime); }
        catch (Exception) { Say("Extensions could not be loaded. Restart SearchWin after turning them on."); }
    }

    public async Task SyncExtensionsAsync()
    {
        foreach (var runtime in _extensionRuntimes.Values.ToList())
            await SyncOneAsync(runtime);
        ExtrasChanged?.Invoke();
    }

    private IExtensionRuntime? Runtime => _extensionRuntimes.Count == 0 ? null : new CompositeExtensionRuntime(_extensionRuntimes.Values.ToList());

    private void Say(string text)
    {
        ExtensionNotice = text;
        ExtrasChanged?.Invoke();
    }

    private async Task RunExtensionAsync(string busy, Func<IExtensionRuntime?, Task<string>> work)
    {
        ExtensionBusy = true;
        Say(busy);
        try
        {
            var runtime = Runtime;
            if (runtime is null && Extras.Extensions) throw new CrxException(CrxFailure.ExtensionsOff, "Open a page first, then try again.");
            Say(await work(runtime));
        }
        catch (CrxException ex) { Say(ex.Message); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        { Say("The Chrome Web Store could not be reached."); }
        catch (Exception) { Say("The extension could not be loaded. If you just turned extensions on, restart SearchWin."); }
        finally
        {
            ExtensionBusy = false;
            ExtrasChanged?.Invoke();
        }
    }

    public Task InstallExtensionAsync(string pasted) => RunExtensionAsync("Installing…", async rt =>
    {
        var e = await ExtensionManager.InstallFromStoreAsync(pasted, rt);
        return $"Installed {e.Name}.";
    });

    public Task LoadUnpackedExtensionAsync(string folder) => RunExtensionAsync("Loading…", async rt =>
    {
        var e = await ExtensionManager.LoadUnpackedAsync(folder, rt);
        return $"Loaded {e.Name} from its folder.";
    });

    public Task ReloadExtensionAsync(string id) => RunExtensionAsync("Reloading…", async rt =>
    {
        await ExtensionManager.ReloadAsync(id, rt);
        return "Reloaded.";
    });

    public Task RemoveExtensionAsync(string id) => RunExtensionAsync("Removing…", async rt =>
    {
        await ExtensionManager.RemoveAsync(id, rt);
        return "Removed.";
    });

    public Task SetExtensionEnabledAsync(string id, bool enabled) => RunExtensionAsync("Working…", async rt =>
    {
        await ExtensionManager.SetEnabledAsync(id, enabled, rt);
        return enabled ? "Turned on." : "Turned off.";
    });

    public void SetExtensionPinned(string id, bool pinned)
    {
        ExtensionList.SetPinned(id, pinned);
        ExtrasChanged?.Invoke();
    }

    /// <summary>The puzzle button's popup: the extension's own page in a tab (its popup runs in the profile that has it).</summary>
    public Tab? OpenExtensionPopup(InstalledExtension e)
    {
        if (!Extras.Extensions || !e.Enabled || string.IsNullOrEmpty(e.RuntimeId) || string.IsNullOrEmpty(e.Popup)) return null;
        var path = e.Popup.TrimStart('/');
        return Uri.TryCreate($"chrome-extension://{e.RuntimeId}/{path}", UriKind.Absolute, out var url) ? NewTab(url) : null;
    }
}
