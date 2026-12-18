using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Security;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using Microsoft.Win32;
using FormsScreen = System.Windows.Forms.Screen;
using MessageBox = System.Windows.MessageBox;

namespace DesktopSnow;

internal sealed class SnowfallApplication : IDisposable
{
    private const string StartupValueName = "DesktopSnowMacOSEdition";
    private readonly List<SnowOverlayWindow> _overlays = [];
    private readonly SettingsStore _settingsStore = new();
    private readonly WindowTracker _windowTracker;
    private readonly WindowSnowStore _windowSnowStore = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly Icon _snowflakeIcon;
    private SnowfallSettings _settings;
    private SettingsWindow? _settingsWindow;
    private bool _isPaused;
    private volatile bool _disposed;
    private int _displayRefreshQueued;

    public SnowfallApplication()
    {
        _settings = _settingsStore.Load();
        _settings.StartWithWindows = IsStartupEnabled();
        _windowTracker = new WindowTracker(System.Windows.Application.Current.Dispatcher);

        _contextMenu = new ContextMenuStrip();
        var settingsItem = new ToolStripMenuItem("Open settings", null, (_, _) => OpenSettings());
        _contextMenu.Items.Add(settingsItem);
        _contextMenu.Items.Add(new ToolStripSeparator());

        var intensityMenu = new ToolStripMenuItem("Snowfall intensity");
        AddIntensityOption(intensityMenu, "Light", 0.45);
        AddIntensityOption(intensityMenu, "Natural", 1.0);
        AddIntensityOption(intensityMenu, "Heavy", 1.8);
        _contextMenu.Items.Add(intensityMenu);

        _pauseItem = new ToolStripMenuItem("Pause snowfall", null, (_, _) => TogglePause());
        _contextMenu.Items.Add(_pauseItem);
        _startupItem = new ToolStripMenuItem(
            "Start with Windows",
            null,
            (_, _) => ToggleStartup());
        _startupItem.Checked = _settings.StartWithWindows;
        _contextMenu.Items.Add(_startupItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(new ToolStripMenuItem(
            "Exit",
            null,
            (_, _) => System.Windows.Application.Current.Shutdown()));

        _snowflakeIcon = SnowflakeIcon.Create();
        _trayIcon = new NotifyIcon
        {
            Icon = _snowflakeIcon,
            Text = "Desktop Snow – macOS Edition",
            ContextMenuStrip = _contextMenu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => TogglePause();
    }

    public void Start()
    {
        _windowTracker.Start();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        if (_settings.StartWithWindows)
        {
            try
            {
                SetStartupRegistration(enabled: true);
            }
            catch (Exception exception) when (
                exception is UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
            {
                ShowError("Could not register Desktop Snow to start with Windows.", exception);
            }
        }

        RecreateOverlays();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _windowTracker.Dispose();
        _settingsWindow?.Close();

        foreach (var overlay in _overlays)
        {
            overlay.Close();
        }

        _overlays.Clear();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _contextMenu.Dispose();
        _snowflakeIcon.Dispose();
    }

    private void RecreateOverlays()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var overlay in _overlays)
        {
            overlay.Close();
        }

        _overlays.Clear();
        foreach (var screen in FormsScreen.AllScreens)
        {
            var overlay = new SnowOverlayWindow(
                screen,
                _windowTracker,
                _windowSnowStore,
                _settings)
            {
                IsPaused = _isPaused
            };
            _overlays.Add(overlay);
            overlay.Show();
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        if (_disposed ||
            dispatcher.HasShutdownStarted ||
            Interlocked.Exchange(ref _displayRefreshQueued, 1) != 0)
        {
            return;
        }

        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            Interlocked.Exchange(ref _displayRefreshQueued, 0);
            RecreateOverlays();
        }));
    }

    private void AddIntensityOption(ToolStripMenuItem parent, string label, double intensity)
    {
        var item = new ToolStripMenuItem(label);
        item.Click += (_, _) =>
        {
            var settings = _settings.Copy();
            settings.Intensity = intensity;
            ApplySettings(settings, persist: true);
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
        var settings = _settings.Copy();
        settings.StartWithWindows = !_settings.StartWithWindows;
        ApplySettings(settings, persist: true);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _settingsStore);
        _settingsWindow.SettingsChanged += settings => ApplySettings(settings, persist: false);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    private void ApplySettings(SnowfallSettings settings, bool persist)
    {
        settings.ClampValues();
        if (settings.StartWithWindows != _settings.StartWithWindows)
        {
            try
            {
                SetStartupRegistration(settings.StartWithWindows);
            }
            catch (Exception exception) when (
                exception is UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
            {
                ShowError("Could not update the Windows startup setting.", exception);
                _settingsWindow?.RestoreSettings(_settings);
                return;
            }
        }

        _settings = settings.Copy();
        _startupItem.Checked = _settings.StartWithWindows;
        if (persist)
        {
            _settingsWindow?.RestoreSettings(_settings);
        }
        foreach (var overlay in _overlays)
        {
            overlay.ApplySettings(_settings);
        }

        if (persist)
        {
            try
            {
                _settingsStore.Save(_settings);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
            {
                ShowError("Could not save Desktop Snow settings.", exception);
            }
        }
    }

    private static void SetStartupRegistration(bool enabled)
    {
        using var runKey = enabled
            ? Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                writable: true)
            : Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                writable: true);
        if (runKey is null)
        {
            if (!enabled)
            {
                return;
            }

            throw new InvalidOperationException("The Windows startup registry key could not be opened.");
        }

        if (!enabled)
        {
            runKey.DeleteValue(StartupValueName, throwOnMissingValue: false);
            return;
        }

        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("The application executable path could not be determined.");
        }

        runKey.SetValue(StartupValueName, $"\"{executablePath}\"");
    }

    private static bool IsStartupEnabled()
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Run");
        return runKey?.GetValue(StartupValueName) is not null;
    }

    private static void ShowError(string action, Exception exception)
    {
        MessageBox.Show(
            $"{action}\n\n{exception.Message}",
            "Desktop Snow",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private static class SnowflakeIcon
    {
        public static Icon Create()
        {
            using var bitmap = new Bitmap(32, 32);
            using (var graphics = Graphics.FromImage(bitmap))
            using (var pen = new Pen(Color.FromArgb(224, 242, 255), 2.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);
                const float center = 16;
                const float length = 13;

                for (var arm = 0; arm < 6; arm++)
                {
                    var angle = arm * Math.PI / 3;
                    var endX = center + Math.Cos(angle) * length;
                    var endY = center + Math.Sin(angle) * length;
                    graphics.DrawLine(pen, center, center, (float)endX, (float)endY);

                    var branchX = center + Math.Cos(angle) * length * 0.62;
                    var branchY = center + Math.Sin(angle) * length * 0.62;
                    foreach (var direction in new[] { -1, 1 })
                    {
                        var branchAngle = angle + Math.PI + direction * Math.PI / 4;
                        graphics.DrawLine(
                            pen,
                            (float)branchX,
                            (float)branchY,
                            (float)(branchX + Math.Cos(branchAngle) * 5),
                            (float)(branchY + Math.Sin(branchAngle) * 5));
                    }
                }
            }

            var iconHandle = bitmap.GetHicon();
            try
            {
                return (Icon)Icon.FromHandle(iconHandle).Clone();
            }
            finally
            {
                _ = DestroyIcon(iconHandle);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
