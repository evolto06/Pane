using Microsoft.UI.Xaml;
using SearchWin.Design;
using SearchWin.Shell;
using SearchWin.Store;

namespace SearchWin;

public partial class App : Application
{
    private MainWindow? _window;
    private readonly SingleInstanceCoordinator? _singleInstance;
    private readonly string? _initialUrl;

    public App(SingleInstanceCoordinator? singleInstance = null, string? initialUrl = null)
    {
        _singleInstance = singleInstance;
        _initialUrl = initialUrl;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Palette brushes must exist before MainWindow's XAML resolves them, but creating
        // them in the App constructor fails fast inside WinUI (E_UNEXPECTED), so do it here.
        Palette.ApplyResources(Resources, AppearanceMode.System);
        DefaultBrowser.RegisterCurrentUser();

        _window = new MainWindow(_initialUrl);
        if (_singleInstance is not null)
        {
            _singleInstance.MessageReceived += msg => _window.HandleExternalActivation(msg);
        }
        _window.Activate();
    }
}
