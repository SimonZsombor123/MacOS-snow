using System.Windows;

namespace DesktopSnow;

public partial class App : System.Windows.Application
{
    private SnowfallApplication? _snowfall;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _snowfall = new SnowfallApplication();
        _snowfall.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _snowfall?.Dispose();
        base.OnExit(e);
    }
}
