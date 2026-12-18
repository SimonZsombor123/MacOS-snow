using System.Threading;
using System.Windows;

namespace DesktopSnow;

public partial class App : System.Windows.Application
{
    private SnowfallApplication? _snowfall;
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstanceMutex = new Mutex(
            initiallyOwned: true,
            @"Local\DesktopSnowMacOSEdition",
            out _ownsMutex);
        if (!_ownsMutex)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        try
        {
            _snowfall = new SnowfallApplication();
            _snowfall.Start();
        }
        catch (Exception exception)
        {
            _snowfall?.Dispose();
            System.Windows.MessageBox.Show(
                $"Desktop Snow could not start.\n\n{exception.Message}",
                "Desktop Snow",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _snowfall?.Dispose();
        if (_ownsMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
