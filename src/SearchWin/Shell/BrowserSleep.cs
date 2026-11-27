using SearchWin.Tabs;

namespace SearchWin.Shell;

/// <summary>
/// Sleeping tabs: the periodic look, low memory, and the settings the pace is chosen with.
/// </summary>
public sealed partial class Browser
{
    /// <summary>Looks at every awake tab once. The window calls this on a timer.</summary>
    public Task<int> SleepTickAsync() => Sleeper.TickAsync();

    /// <summary>Windows reports memory is short: the wait drops to five minutes.</summary>
    public void SetLowMemory(bool low) => Sleeper.LowMemory = low;

    public void SetTabSleep(SleepPace pace)
    {
        Settings.TabSleep = pace;
        _settingsStore.Save();
        OnPropertyChanged(nameof(Settings));
    }
}
