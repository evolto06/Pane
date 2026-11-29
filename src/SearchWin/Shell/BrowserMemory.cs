using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>The memory readout in Settings > Tabs: gathered when the Settings page asks, shown from the last answer.</summary>
public sealed partial class Browser
{
    private bool _memoryBusy;

    /// <summary>Where process memory is read (the window sets it; tests may set a fake).</summary>
    public IMemorySource? MemorySource { get; set; }

    public MemorySnapshot? LastMemory { get; private set; }

    public async Task RefreshMemoryAsync()
    {
        if (MemorySource is not { } source || _memoryBusy) return;
        _memoryBusy = true;
        try
        {
            var tabs = Tabs.Where(t => t.IsWeb)
                .Select(t => new MemoryTabInfo(t.Id, t.IsPrivate ? "Private tab" : t.Label, t.Url ?? t.PendingUrl, t.IsAwake))
                .ToList();
            LastMemory = await MemoryReport.CollectAsync(source, tabs);
        }
        catch
        {
            // The readout is a convenience; a failed read leaves the last one up.
        }
        finally
        {
            _memoryBusy = false;
        }
    }
}
