using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DesktopSnow;

internal sealed class SnowfallApplication : IDisposable
{
    private const string StartupValueName = "DesktopSnowMacOSEdition";
    private readonly List<SnowOverlayWindow> _overlays = [];
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _startupItem;
    private bool _isPaused;
    private bool _disposed;

    public SnowfallApplication()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Snowfall intensity"));

        var intensityMenu = (ToolStripMenuItem)menu.Items[0];
        AddIntensityOption(intensityMenu, "Light", 0.55);
        AddIntensityOption(intensityMenu, "Medium", 1.0, isChecked: true);
        AddIntensityOption(intensityMenu, "Heavy", 1.8);

        _pauseItem = new ToolStripMenuItem("Pause snowfall", null, (_, _) => TogglePause());
        menu.Items.Add(_pauseItem);

        _startupItem = new ToolStripMenuItem(
            "Start with Windows",
            null,
            (_, _) => ToggleStartup());
        _startupItem.Checked = IsStartupEnabled();
        menu.Items.Add(_startupItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem(
            "Exit",
            null,
            (_, _) => System.Windows.Application.Current.Shutdown()));

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Desktop Snow – macOS Edition",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => TogglePause();
    }

    public void Start()
    {
        foreach (var screen in Screen.AllScreens)
        {
            var overlay = new SnowOverlayWindow(screen);
            _overlays.Add(overlay);
            overlay.Show();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trayIcon.Visible = false;
        _trayIcon.Dispose();

        foreach (var overlay in _overlays)
        {
            overlay.Close();
        }
    }

    private void AddIntensityOption(
        ToolStripMenuItem parent,
        string label,
        double intensity,
        bool isChecked = false)
    {
        var item = new ToolStripMenuItem(label)
        {
            Checked = isChecked,
            CheckOnClick = false
        };
        item.Click += (_, _) =>
        {
            foreach (ToolStripMenuItem option in parent.DropDownItems)
            {
                option.Checked = ReferenceEquals(option, item);
            }

            foreach (var overlay in _overlays)
            {
                overlay.Intensity = intensity;
            }
        };
        parent.DropDownItems.Add(item);
    }

    private void TogglePause()
    {
        _isPaused = !_isPaused;
        _pauseItem.Text = _isPaused ? "Resume snowfall" : "Pause snowfall";

        foreach (var overlay in _overlays)
        {
            overlay.IsPaused = _isPaused;
        }
    }

    private void ToggleStartup()
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            writable: true);

        if (runKey is null)
        {
            throw new InvalidOperationException("The Windows startup registry key could not be opened.");
        }

        if (_startupItem.Checked)
        {
            runKey.DeleteValue(StartupValueName, throwOnMissingValue: false);
            _startupItem.Checked = false;
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("The application executable path could not be determined.");
        }

        runKey.SetValue(StartupValueName, $"\"{executablePath}\"");
        _startupItem.Checked = true;
    }

    private static bool IsStartupEnabled()
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run");
        return runKey?.GetValue(StartupValueName) is not null;
    }
}
