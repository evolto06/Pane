using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SearchWin.Shell;
using WinRT;

namespace SearchWin;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        ComWrappersSupport.InitializeComWrappers();

        using var singleInstance = new SingleInstanceCoordinator();
        var isPrimary = singleInstance.TryStartOrRedirectAsync(args).GetAwaiter().GetResult();
        if (!isPrimary)
        {
            return 0;
        }

        // An update that was downloaded and checked is installed now, at the start, never in the middle of a session.
        if (SearchWin.Updater.UpdateLaunch.TryInstallPending())
        {
            return 0;
        }

        var launchArg = SingleInstanceCoordinator.ExtractLaunchArgument(args);
        var initialUrl = launchArg == "--activate" ? null : launchArg;

        Application.Start(callbackParams =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            var app = new App(singleInstance, initialUrl);
            GC.KeepAlive(app);
        });

        return 0;
    }
}
