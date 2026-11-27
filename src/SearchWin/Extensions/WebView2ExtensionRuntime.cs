using Microsoft.Web.WebView2.Core;

namespace SearchWin.Extensions;

/// <summary>
/// The profile's own extension support: <c>CoreWebView2Profile.AddBrowserExtensionAsync</c> and friends. The
/// environment must have been made with <c>AreBrowserExtensionsEnabled = true</c> for these to work.
/// </summary>
public sealed class WebView2ExtensionRuntime : IExtensionRuntime
{
    private readonly CoreWebView2Profile _profile;

    public WebView2ExtensionRuntime(CoreWebView2Profile profile) => _profile = profile;

    public async Task<IReadOnlyList<RuntimeExtension>> ListAsync()
    {
        var list = await _profile.GetBrowserExtensionsAsync();
        return list.Select(e => new RuntimeExtension(e.Id, e.Name, e.IsEnabled)).ToList();
    }

    public async Task<RuntimeExtension> AddAsync(string folder)
    {
        var added = await _profile.AddBrowserExtensionAsync(folder);
        return new RuntimeExtension(added.Id, added.Name, added.IsEnabled);
    }

    public async Task RemoveAsync(string runtimeId)
    {
        var found = (await _profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id == runtimeId);
        if (found is not null) await found.RemoveAsync();
    }

    public async Task SetEnabledAsync(string runtimeId, bool enabled)
    {
        var found = (await _profile.GetBrowserExtensionsAsync()).FirstOrDefault(e => e.Id == runtimeId);
        if (found is not null) await found.EnableAsync(enabled);
    }
}
