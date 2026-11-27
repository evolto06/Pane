namespace SearchWin.Extensions;

/// <summary>Every open profile as one runtime: an extension is added to, removed from and switched in all of them.</summary>
public sealed class CompositeExtensionRuntime : IExtensionRuntime
{
    private readonly IReadOnlyList<IExtensionRuntime> _all;

    public CompositeExtensionRuntime(IReadOnlyList<IExtensionRuntime> all) => _all = all;

    public Task<IReadOnlyList<RuntimeExtension>> ListAsync() => _all[0].ListAsync();

    public async Task<RuntimeExtension> AddAsync(string folder)
    {
        RuntimeExtension? first = null;
        Exception? last = null;
        foreach (var r in _all)
        {
            try { first ??= await r.AddAsync(folder); }
            catch (Exception ex) { last = ex; } // a profile that cannot hold extensions (InPrivate) is skipped
        }
        return first ?? throw last ?? new InvalidOperationException("No profile to load into.");
    }

    public async Task RemoveAsync(string runtimeId)
    {
        foreach (var r in _all)
        {
            try { await r.RemoveAsync(runtimeId); } catch (Exception) { }
        }
    }

    public async Task SetEnabledAsync(string runtimeId, bool enabled)
    {
        foreach (var r in _all)
        {
            try { await r.SetEnabledAsync(runtimeId, enabled); } catch (Exception) { }
        }
    }
}
