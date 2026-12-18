using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FormsScreen = System.Windows.Forms.Screen;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;

namespace DesktopSnow;

internal sealed class SnowOverlayWindow : Window
{
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint DwmwaCloaked = 14;
    private const int GroundColumnCount = 100;
    private const int MaximumFlakes = 650;

    private readonly FormsScreen _screen;
    private readonly Canvas _canvas;
    private readonly Path _groundPath;
    private readonly Path _windowLedgePath;
    private readonly List<Snowflake> _flakes = [];
    private readonly double[] _ground = new double[GroundColumnCount];
    private readonly Dictionary<IntPtr, WindowLedge> _windowLedges = [];
    private readonly DispatcherTimer _frameTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private TimeSpan _lastFrame;
    private TimeSpan _lastLedgeRefresh;
    private double _spawnCredit;
    private double _intensity = 1.0;
    private double _scaleX = 1.0;
    private double _scaleY = 1.0;

    public SnowOverlayWindow(FormsScreen screen)
    {
        _screen = screen;
        _canvas = new Canvas
        {
            ClipToBounds = true,
            IsHitTestVisible = false,
            Background = MediaBrushes.Transparent
        };
        _groundPath = new Path
        {
            Fill = new SolidColorBrush(MediaColor.FromArgb(190, 245, 250, 255)),
            IsHitTestVisible = false
        };
        _windowLedgePath = new Path
        {
            Fill = new SolidColorBrush(MediaColor.FromArgb(220, 245, 250, 255)),
            IsHitTestVisible = false
        };
        _canvas.Children.Add(_groundPath);
        _canvas.Children.Add(_windowLedgePath);
        Content = _canvas;

        AllowsTransparency = true;
        Background = MediaBrushes.Transparent;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;

        var bounds = screen.Bounds;
        var monitorDpi = GetMonitorDpi(bounds);
        _scaleX = monitorDpi.X / 96.0;
        _scaleY = monitorDpi.Y / 96.0;
        Left = bounds.Left / _scaleX;
        Top = bounds.Top / _scaleY;
        Width = bounds.Width / _scaleX;
        Height = bounds.Height / _scaleY;

        _frameTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _frameTimer.Tick += OnFrame;
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) => _frameTimer.Stop();
    }

    public double Intensity
    {
        get => _intensity;
        set => _intensity = Math.Clamp(value, 0.1, 3.0);
    }

    public bool IsPaused { get; set; }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var extendedStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        Marshal.SetLastPInvokeError(0);
        var previousStyle = SetWindowLongPtr(
            handle,
            GwlExStyle,
            new IntPtr(extendedStyle | WsExTransparent | WsExToolWindow | WsExNoActivate));
        if (previousStyle == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not enable click-through overlay styles.");
        }

        var bounds = _screen.Bounds;
        if (!SetWindowPos(
            handle,
            HwndTopmost,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            SwpNoActivate | SwpShowWindow))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not position the desktop overlay.");
        }
        _lastFrame = _clock.Elapsed;
        _frameTimer.Start();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        var delta = Math.Clamp((now - _lastFrame).TotalSeconds, 0.0, 0.1);
        _lastFrame = now;

        if (!IsPaused)
        {
            UpdateFlakes(delta);
        }

        if (!IsPaused && now - _lastLedgeRefresh >= TimeSpan.FromSeconds(1))
        {
            _lastLedgeRefresh = now;
            RefreshWindowLedges();
        }
    }

    private void UpdateFlakes(double delta)
    {
        var width = _canvas.ActualWidth;
        var height = _canvas.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var target = Math.Clamp(
            (int)(width * height / (1920.0 * 1080.0) * 190 * _intensity),
            40,
            MaximumFlakes);
        _spawnCredit += delta * target / 2.4;
        while (_spawnCredit >= 1 && _flakes.Count < MaximumFlakes)
        {
            SpawnFlake(width);
            _spawnCredit -= 1;
        }

        for (var i = _flakes.Count - 1; i >= 0; i--)
        {
            var flake = _flakes[i];
            flake.Wobble += delta * flake.WobbleSpeed;
            flake.X += (flake.Drift + Math.Sin(flake.Wobble) * 8) * delta;
            flake.Y += flake.Speed * delta;
            Canvas.SetLeft(flake.Shape, flake.X - flake.Radius);
            Canvas.SetTop(flake.Shape, flake.Y - flake.Radius);

            var groundIndex = Math.Clamp(
                (int)(flake.X / width * GroundColumnCount),
                0,
                GroundColumnCount - 1);
            var landingHeight = height - _ground[groundIndex];
            if (flake.Y + flake.Radius >= landingHeight)
            {
                AddGroundSnow(groundIndex, flake.Radius);
                RemoveFlake(i);
                continue;
            }

            if (flake.Y - flake.Radius > height || flake.X < -20 || flake.X > width + 20)
            {
                RemoveFlake(i);
            }
        }

        UpdateGroundPath(width, height);
    }

    private void SpawnFlake(double width)
    {
        var radius = 0.8 + _random.NextDouble() * 2.7;
        var opacity = 0.35 + _random.NextDouble() * 0.6;
        var shape = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Fill = MediaBrushes.White,
            Opacity = opacity,
            IsHitTestVisible = false
        };

        var flake = new Snowflake
        {
            Shape = shape,
            X = _random.NextDouble() * width,
            Y = -radius - _random.NextDouble() * 30,
            Radius = radius,
            Speed = 24 + _random.NextDouble() * 72,
            Drift = (_random.NextDouble() - 0.5) * 20,
            Wobble = _random.NextDouble() * Math.PI * 2,
            WobbleSpeed = 0.6 + _random.NextDouble() * 1.8
        };

        _flakes.Add(flake);
        _canvas.Children.Add(shape);
    }

    private void AddGroundSnow(int column, double radius)
    {
        var growth = Math.Max(0.35, radius * 0.18) * _intensity;
        for (var offset = -2; offset <= 2; offset++)
        {
            var index = column + offset;
            if (index >= 0 && index < GroundColumnCount)
            {
                _ground[index] = Math.Min(70, _ground[index] + growth / (Math.Abs(offset) + 1));
            }
        }
    }

    private void UpdateGroundPath(double width, double height)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var step = width / (GroundColumnCount - 1);
            context.BeginFigure(
                new WpfPoint(0, height),
                isFilled: true,
                isClosed: true);
            for (var i = 0; i < GroundColumnCount; i++)
            {
                context.LineTo(
                    new WpfPoint(i * step, height - _ground[i]),
                    isStroked: true,
                    isSmoothJoin: true);
            }

            context.LineTo(new WpfPoint(width, height), isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        _groundPath.Data = geometry;
    }

    private void RefreshWindowLedges()
    {
        var bounds = _screen.Bounds;
        var monitorRect = new NativeRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        var visibleWindows = new List<(IntPtr Handle, NativeRect Rect)>();

        EnumWindows((handle, _) =>
        {
            if (handle == new WindowInteropHelper(this).Handle ||
                !IsWindowVisible(handle) ||
                IsIconic(handle))
            {
                return true;
            }

            _ = DwmGetWindowAttribute(
                handle,
                DwmwaCloaked,
                out int cloaked,
                Marshal.SizeOf<int>());
            if (cloaked != 0 || !GetWindowRect(handle, out var rect) || !rect.Intersects(monitorRect))
            {
                return true;
            }

            var className = new char[256];
            _ = GetClassName(handle, className, className.Length);
            var classNameText = new string(className).TrimEnd('\0');
            if (classNameText is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            {
                return true;
            }

            visibleWindows.Add((handle, rect));
            return true;
        }, IntPtr.Zero);

        var updated = new Dictionary<IntPtr, WindowLedge>();
        foreach (var (handle, rect) in visibleWindows)
        {
            var thickness = _windowLedges.TryGetValue(handle, out var previous)
                ? Math.Min(12, previous.Thickness + 0.45 * _intensity)
                : 0.45 * _intensity;
            updated[handle] = new WindowLedge(rect, thickness);
        }

        _windowLedges.Clear();
        foreach (var entry in updated)
        {
            _windowLedges.Add(entry.Key, entry.Value);
        }

        UpdateWindowLedgePath();
    }

    private void UpdateWindowLedgePath()
    {
        var bounds = _screen.Bounds;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var ledge in _windowLedges.Values)
            {
                var left = (Math.Max(ledge.Rect.Left, bounds.Left) - bounds.Left) / _scaleX;
                var right = (Math.Min(ledge.Rect.Right, bounds.Right) - bounds.Left) / _scaleX;
                var top = (ledge.Rect.Top - bounds.Top) / _scaleY;
                var thickness = ledge.Thickness / _scaleY;
                if (right <= left || top < 0 || top > _canvas.ActualHeight || thickness <= 0)
                {
                    continue;
                }

                context.BeginFigure(new WpfPoint(left, top), isFilled: true, isClosed: true);
                context.LineTo(new WpfPoint(left + 3, top - thickness * 0.45), true, true);
                context.LineTo(new WpfPoint(right - 4, top - thickness), true, true);
                context.LineTo(new WpfPoint(right, top), true, true);
            }
        }

        geometry.Freeze();
        _windowLedgePath.Data = geometry;
    }

    private void RemoveFlake(int index)
    {
        _canvas.Children.Remove(_flakes[index].Shape);
        _flakes.RemoveAt(index);
    }

    private static (uint X, uint Y) GetMonitorDpi(System.Drawing.Rectangle bounds)
    {
        var center = new NativePoint(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        var monitor = MonitorFromPoint(center, 2);
        if (monitor != IntPtr.Zero &&
            GetDpiForMonitor(monitor, 0, out var dpiX, out var dpiY) == 0)
        {
            return (dpiX, dpiY);
        }

        return (96, 96);
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    private sealed class Snowflake
    {
        public required Ellipse Shape { get; init; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Radius { get; init; }
        public double Speed { get; init; }
        public double Drift { get; init; }
        public double Wobble { get; set; }
        public double WobbleSpeed { get; init; }
    }

    private readonly record struct WindowLedge(NativeRect Rect, double Thickness);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeRect(int left, int top, int right, int bottom)
    {
        public readonly int Left = left;
        public readonly int Top = top;
        public readonly int Right = right;
        public readonly int Bottom = bottom;

        public bool Intersects(NativeRect other) =>
            Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
    }

    private static readonly IntPtr HwndTopmost = new(-1);
    private const int GwlExStyle = -20;

    private static IntPtr GetWindowLongPtr(IntPtr handle, int index) =>
        IntPtr.Size == 8
            ? GetWindowLongPtr64(handle, index)
            : new IntPtr(GetWindowLong32(handle, index));

    private static IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value) =>
        IntPtr.Size == 8
            ? SetWindowLongPtr64(handle, index, value)
            : new IntPtr(SetWindowLong32(handle, index, value.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr handle, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr handle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr handle,
        uint attribute,
        out int value,
        int valueSize);
}
