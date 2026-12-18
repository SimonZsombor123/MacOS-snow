using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FormsScreen = System.Windows.Forms.Screen;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace DesktopSnow;

internal sealed class SnowOverlayWindow : Window
{
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;
    private const int GroundColumnCount = 140;
    private const int LedgeColumnCount = 48;
    private const int MaximumFlakes = 520;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private readonly FormsScreen _screen;
    private readonly PixelRect _monitorBounds;
    private readonly WindowTracker _windowTracker;
    private readonly WindowSnowStore _windowSnowStore;
    private readonly SnowDrawingSurface _surface;
    private readonly double[] _ground = new double[GroundColumnCount];
    private readonly List<Snowflake> _flakes = [];
    private readonly List<WindowCollisionArea> _windowAreas = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private SnowfallSettings _settings;
    private TimeSpan _lastFrame;
    private double _spawnCredit;
    private double _scaleX = 1.0;
    private double _scaleY = 1.0;
    private double _windDirection;
    private int _windowVersion = -1;

    public SnowOverlayWindow(
        FormsScreen screen,
        WindowTracker windowTracker,
        WindowSnowStore windowSnowStore,
        SnowfallSettings settings)
    {
        _screen = screen;
        _monitorBounds = new PixelRect(
            screen.Bounds.Left,
            screen.Bounds.Top,
            screen.Bounds.Right,
            screen.Bounds.Bottom);
        _windowTracker = windowTracker;
        _windowSnowStore = windowSnowStore;
        _settings = settings.Copy();
        _surface = new SnowDrawingSurface
        {
            Focusable = false,
            IsHitTestVisible = false,
            ClipToBounds = true
        };
        _surface.DrawScene = RenderScene;
        Content = _surface;

        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;

        var dpi = GetMonitorDpi(screen.Bounds);
        _scaleX = dpi.X / 96.0;
        _scaleY = dpi.Y / 96.0;
        Left = screen.Bounds.Left / _scaleX;
        Top = screen.Bounds.Top / _scaleY;
        Width = screen.Bounds.Width / _scaleX;
        Height = screen.Bounds.Height / _scaleY;
        _windDirection = _random.NextDouble() < 0.5 ? -1 : 1;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
        CompositionTarget.Rendering += OnRendering;
    }

    public bool IsPaused { get; set; }

    public void ApplySettings(SnowfallSettings settings)
    {
        _settings = settings.Copy();
        _settings.ClampValues();
        _windowVersion = -1;
        _surface.InvalidateVisual();
    }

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
            throw new Win32Exception(
                Marshal.GetLastPInvokeError(),
                "Could not enable click-through overlay styles.");
        }

        if (!SetWindowPos(
            handle,
            HwndTopmost,
            _screen.Bounds.Left,
            _screen.Bounds.Top,
            _screen.Bounds.Width,
            _screen.Bounds.Height,
            SwpNoActivate | SwpShowWindow))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not position the desktop overlay.");
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        SyncWindowSnapshot();
        var frameTime = e is RenderingEventArgs renderingArgs
            ? renderingArgs.RenderingTime
            : _clock.Elapsed;
        var now = _clock.Elapsed;
        var delta = Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.05);
        _lastFrame = now;

        _windowSnowStore.Advance(frameTime, delta, _settings);
        MeltGroundSnow(delta);
        if (!IsPaused && delta > 0)
        {
            AdvanceSnow(delta);
        }

        _surface.InvalidateVisual();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnRendering;
    }

    private void SyncWindowSnapshot()
    {
        if (_windowVersion == _windowTracker.Version)
        {
            return;
        }

        _windowVersion = _windowTracker.Version;
        _windowSnowStore.Sync(_windowTracker.Windows, _windowVersion);
        _windowAreas.Clear();

        foreach (var tracked in _windowTracker.Windows)
        {
            if (!tracked.FrameBounds.Intersects(_monitorBounds))
            {
                continue;
            }

            var frame = tracked.FrameBounds;
            var left = (frame.Left - _monitorBounds.Left) / _scaleX;
            var top = (frame.Top - _monitorBounds.Top) / _scaleY;
            var right = (frame.Right - _monitorBounds.Left) / _scaleX;
            var bottom = (frame.Bottom - _monitorBounds.Top) / _scaleY;
            _windowAreas.Add(new WindowCollisionArea(tracked.Handle, left, top, right, bottom));
        }
    }

    private void AdvanceSnow(double delta)
    {
        var width = _surface.ActualWidth;
        var height = _surface.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var areaScale = screenAreaScale();
        var target = Math.Clamp(
            (int)(160 * areaScale * _settings.Intensity),
            55,
            MaximumFlakes);
        _spawnCredit += delta * target / 12.0;
        if (_flakes.Count >= MaximumFlakes)
        {
            _spawnCredit = 0;
        }

        while (_spawnCredit >= 1 && _flakes.Count < MaximumFlakes)
        {
            SpawnFlake(width);
            _spawnCredit -= 1;
        }

        for (var i = _flakes.Count - 1; i >= 0; i--)
        {
            var flake = _flakes[i];
            var oldY = flake.Y;
            flake.Age += delta;
            flake.Rotation = NormalizeAngle(flake.Rotation + flake.Spin * delta);
            flake.Wobble += delta * flake.WobbleSpeed;
            var wind = _settings.WindStrength;
            flake.X += (
                flake.Drift +
                _windDirection * wind * 7 +
                Math.Sin(flake.Wobble + flake.WindPhase) * wind * 11) * delta;
            flake.Y += flake.Speed * _settings.FallingSpeed * delta;

            if (TryCollideWithWindow(flake, oldY))
            {
                _flakes.RemoveAt(i);
                continue;
            }

            var radius = flake.Radius;
            if (_settings.BottomAccumulation &&
                flake.Y + radius >= height - GetGroundHeight(flake.X, width))
            {
                AddGroundSnow(flake.X, width, radius);
                _flakes.RemoveAt(i);
                continue;
            }

            if (flake.Age >= flake.Lifetime ||
                flake.Y - radius > height ||
                flake.X < -radius * 2 ||
                flake.X > width + radius * 2)
            {
                _flakes.RemoveAt(i);
            }
        }
    }

    private double screenAreaScale() =>
        _monitorBounds.Width * (double)_monitorBounds.Height / (1920.0 * 1080.0);

    private void MeltGroundSnow(double delta)
    {
        var melt = _settings.MeltingSpeed * delta * 0.11;
        for (var i = 0; i < _ground.Length; i++)
        {
            _ground[i] = Math.Max(0, _ground[i] - melt);
        }
    }

    private void SpawnFlake(double width)
    {
        var radius = (0.55 + _random.NextDouble() * 3.2) * _settings.FlakeSize;
        var depth = Math.Clamp((radius - 0.5) / 3.7, 0, 1);
        _flakes.Add(new Snowflake
        {
            X = _random.NextDouble() * width,
            Y = -radius - _random.NextDouble() * 24,
            Radius = radius,
            Speed = (23 + depth * 44 + _random.NextDouble() * 28) *
                    (0.72 + _random.NextDouble() * 0.5),
            Opacity = (0.38 + _random.NextDouble() * 0.55) * _settings.SnowOpacity,
            Drift = (_random.NextDouble() - 0.5) * 8,
            Wobble = _random.NextDouble() * Math.PI * 2,
            WobbleSpeed = 0.4 + _random.NextDouble() * 1.4,
            WindPhase = _random.NextDouble() * Math.PI * 2,
            Rotation = _random.NextDouble() * 360,
            Spin = (_random.NextDouble() - 0.5) * 100,
            Lifetime = 17 + _random.NextDouble() * 27,
            FadeStart = 0.78 + _random.NextDouble() * 0.12
        });
    }

    private bool TryCollideWithWindow(Snowflake flake, double oldY)
    {
        foreach (var area in _windowAreas)
        {
            if (flake.X + flake.Radius <= area.Left ||
                flake.X - flake.Radius >= area.Right)
            {
                continue;
            }

            if (oldY < area.Top &&
                flake.Y + flake.Radius >= area.Top &&
                flake.X >= area.Left &&
                flake.X <= area.Right)
            {
                if (_settings.WindowAccumulation)
                {
                    var physicalX = _monitorBounds.Left + flake.X * _scaleX;
                    var growth = Math.Max(0.06, flake.Radius * 0.055) *
                                 _settings.AccumulationAmount * _scaleY;
                    var maximum = 9.0 * _settings.AccumulationAmount * _scaleY;
                    _ = _windowSnowStore.Deposit(area.Handle, physicalX, growth, maximum);
                }

                return true;
            }

            if (flake.Y + flake.Radius > area.Top &&
                flake.Y - flake.Radius < area.Bottom)
            {
                return true;
            }
        }

        return false;
    }

    private void AddGroundSnow(double x, double width, double radius)
    {
        if (_settings.AccumulationAmount <= 0)
        {
            return;
        }

        var column = Math.Clamp(
            (int)(x / width * GroundColumnCount),
            0,
            GroundColumnCount - 1);
        var growth = Math.Max(0.05, radius * 0.035) * _settings.AccumulationAmount;
        var maximum = 17.0 * _settings.AccumulationAmount;
        for (var offset = -3; offset <= 3; offset++)
        {
            var index = column + offset;
            if (index >= 0 && index < GroundColumnCount)
            {
                _ground[index] = Math.Min(
                    maximum,
                    _ground[index] + growth / (Math.Abs(offset) + 1));
            }
        }
    }

    private double GetGroundHeight(double x, double width)
    {
        if (!_settings.BottomAccumulation)
        {
            return 0;
        }

        var index = Math.Clamp(
            (int)(x / width * GroundColumnCount),
            0,
            GroundColumnCount - 1);
        return _ground[index];
    }

    private void RenderScene(DrawingContext drawingContext)
    {
        var width = _surface.ActualWidth;
        var height = _surface.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (_settings.WindowAccumulation)
        {
            DrawWindowSnow(drawingContext);
        }
        if (_settings.BottomAccumulation)
        {
            DrawGroundSnow(drawingContext, width, height);
        }

        foreach (var flake in _flakes)
        {
            if (IsInsideWindow(flake.X, flake.Y, flake.Radius))
            {
                continue;
            }

            var fade = GetFade(flake);
            if (fade <= 0)
            {
                continue;
            }

            DrawFlake(drawingContext, flake, fade);
        }
    }

    private void DrawGroundSnow(DrawingContext drawingContext, double width, double height)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            for (var i = 0; i < GroundColumnCount - 1; i++)
            {
                var left = i * width / (GroundColumnCount - 1);
                var right = (i + 1) * width / (GroundColumnCount - 1);
                var leftTop = height - _ground[i];
                var rightTop = height - _ground[i + 1];
                if ((_ground[i] < 0.02 &&
                     _ground[i + 1] < 0.02) ||
                    IsOccludedByWindow(left, Math.Min(leftTop, rightTop), right, height, IntPtr.Zero))
                {
                    continue;
                }

                context.BeginFigure(new Point(left, height), true, true);
                context.LineTo(new Point(left, leftTop), true, true);
                context.LineTo(new Point(right, rightTop), true, true);
                context.LineTo(new Point(right, height), true, true);
            }
        }

        geometry.Freeze();
        drawingContext.PushOpacity(_settings.SnowOpacity);
        drawingContext.DrawGeometry(GroundAccumulationBrush, null, geometry);
        drawingContext.Pop();
    }

    private void DrawWindowSnow(DrawingContext drawingContext)
    {
        if (!_windowSnowStore.States.Any())
        {
            return;
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var snow in _windowSnowStore.States)
            {
                var bounds = snow.Bounds;
                var left = (bounds.Left - _monitorBounds.Left) / _scaleX;
                var right = (bounds.Right - _monitorBounds.Left) / _scaleX;
                var top = (bounds.Top - _monitorBounds.Top) / _scaleY;
                if (right <= 0 ||
                    left >= _surface.ActualWidth ||
                    top <= 0)
                {
                    continue;
                }

                if (snow.Surface.Max() < 0.08)
                {
                    continue;
                }

                left = Math.Max(0, left);
                right = Math.Min(_surface.ActualWidth, right);
                if (right <= left)
                {
                    continue;
                }

                for (var i = 0; i < LedgeColumnCount - 1; i++)
                {
                    var x1 = Math.Clamp(
                        (bounds.Left - _monitorBounds.Left) / _scaleX +
                        (bounds.Right - bounds.Left) / _scaleX * i / (LedgeColumnCount - 1),
                        left,
                        right);
                    var x2 = Math.Clamp(
                        (bounds.Left - _monitorBounds.Left) / _scaleX +
                        (bounds.Right - bounds.Left) / _scaleX * (i + 1) / (LedgeColumnCount - 1),
                        left,
                        right);
                    var y1 = top - snow.Surface[i] / _scaleY;
                    var y2 = top - snow.Surface[i + 1] / _scaleY;
                    if (x2 <= x1 ||
                        (snow.Surface[i] < 0.04 && snow.Surface[i + 1] < 0.04) ||
                        IsOccludedByWindow(
                            x1,
                            Math.Min(y1, y2),
                            x2,
                            top,
                            snow.Handle))
                    {
                        continue;
                    }

                    context.BeginFigure(new Point(x1, top), true, true);
                    context.LineTo(new Point(x1, y1), true, true);
                    context.LineTo(new Point(x2, y2), true, true);
                    context.LineTo(new Point(x2, top), true, true);
                }
            }
        }

        geometry.Freeze();
        drawingContext.PushOpacity(_settings.SnowOpacity);
        drawingContext.DrawGeometry(WindowAccumulationBrush, null, geometry);
        drawingContext.Pop();
    }

    private bool IsOccludedByWindow(
        double left,
        double top,
        double right,
        double bottom,
        IntPtr exceptHandle)
    {
        foreach (var area in _windowAreas)
        {
            if (area.Handle != exceptHandle &&
                left < area.Right &&
                right > area.Left &&
                top < area.Bottom &&
                bottom > area.Top)
            {
                return true;
            }
        }

        return false;
    }

    private void DrawFlake(DrawingContext dc, Snowflake flake, double fade)
    {
        var opacity = Math.Clamp(flake.Opacity * fade, 0, 1);
        var radius = flake.Radius;
        var center = new Point(flake.X, flake.Y);
        dc.PushOpacity(opacity);

        if (radius < 2.3)
        {
            dc.DrawEllipse(SoftSnowBrush, null, center, radius, radius);
        }
        else
        {
            dc.DrawEllipse(SoftSnowBrush, null, center, radius, radius);
            var pen = radius > 3.0 ? ForegroundPen : MidgroundPen;
            var rotation = flake.Rotation * Math.PI / 180;
            var branchLength = radius * 0.56;
            for (var arm = 0; arm < 6; arm++)
            {
                var angle = rotation + arm * Math.PI / 3;
                var end = new Point(
                    center.X + Math.Cos(angle) * radius * 0.92,
                    center.Y + Math.Sin(angle) * radius * 0.92);
                dc.DrawLine(pen, center, end);

                var branchOrigin = new Point(
                    center.X + Math.Cos(angle) * branchLength,
                    center.Y + Math.Sin(angle) * branchLength);
                var branchAngle = Math.PI / 4;
                DrawBranch(dc, pen, branchOrigin, angle + Math.PI + branchAngle, radius);
                DrawBranch(dc, pen, branchOrigin, angle + Math.PI - branchAngle, radius);
            }
        }

        dc.Pop();
    }

    private static void DrawBranch(DrawingContext dc, Pen pen, Point origin, double angle, double radius)
    {
        var end = new Point(
            origin.X + Math.Cos(angle) * radius * 0.26,
            origin.Y + Math.Sin(angle) * radius * 0.26);
        dc.DrawLine(pen, origin, end);
    }

    private bool IsInsideWindow(double x, double y, double radius)
    {
        foreach (var area in _windowAreas)
        {
            if (x + radius > area.Left &&
                x - radius < area.Right &&
                y + radius > area.Top &&
                y - radius < area.Bottom)
            {
                return true;
            }
        }

        return false;
    }

    private static double GetFade(Snowflake flake)
    {
        if (flake.Age < flake.Lifetime * flake.FadeStart)
        {
            return 1;
        }

        var fadeDuration = flake.Lifetime * (1 - flake.FadeStart);
        return Math.Clamp((flake.Lifetime - flake.Age) / fadeDuration, 0, 1);
    }

    private static double NormalizeAngle(double angle)
    {
        if (angle >= 360)
        {
            return angle % 360;
        }

        if (angle < 0)
        {
            return 360 + angle % 360;
        }

        return angle;
    }

    private static (uint X, uint Y) GetMonitorDpi(System.Drawing.Rectangle bounds)
    {
        var center = new NativePoint(
            bounds.Left + bounds.Width / 2,
            bounds.Top + bounds.Height / 2);
        var monitor = MonitorFromPoint(center, 2);
        if (monitor == IntPtr.Zero)
        {
            throw new Win32Exception("Could not find the display associated with a snow overlay.");
        }

        var result = GetDpiForMonitor(monitor, 0, out var dpiX, out var dpiY);
        if (result != 0)
        {
            throw new InvalidOperationException(
                $"Could not read the display DPI (HRESULT 0x{result:X8}).");
        }

        return (dpiX, dpiY);
    }

    private sealed class Snowflake
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Radius { get; init; }
        public double Speed { get; init; }
        public double Opacity { get; init; }
        public double Drift { get; init; }
        public double Wobble { get; set; }
        public double WobbleSpeed { get; init; }
        public double WindPhase { get; init; }
        public double Rotation { get; set; }
        public double Spin { get; init; }
        public double Lifetime { get; init; }
        public double FadeStart { get; init; }
        public double Age { get; set; }
    }

    private sealed class SnowDrawingSurface : FrameworkElement
    {
        public Action<DrawingContext>? DrawScene { get; set; }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            DrawScene?.Invoke(drawingContext);
        }
    }

    private readonly record struct WindowCollisionArea(
        IntPtr Handle,
        double Left,
        double Top,
        double Right,
        double Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly Brush SoftSnowBrush = CreateSoftSnowBrush();
    private static readonly Pen MidgroundPen = CreateSnowPen(0.62, 0.5);
    private static readonly Pen ForegroundPen = CreateSnowPen(0.86, 0.68);
    private static readonly Brush GroundAccumulationBrush = CreateGroundAccumulationBrush();
    private static readonly Brush WindowAccumulationBrush =
        CreateSolidSnowBrush(Color.FromArgb(218, 246, 250, 255));

    private static Brush CreateSoftSnowBrush()
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(245, 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(178, 240, 248, 255), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 220, 238, 255), 1));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGroundAccumulationBrush()
    {
        var brush = new LinearGradientBrush(
            Color.FromArgb(188, 248, 251, 255),
            Color.FromArgb(70, 220, 237, 250),
            90);
        brush.Freeze();
        return brush;
    }

    private static Brush CreateSolidSnowBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateSnowPen(double opacity, double thickness)
    {
        var brush = new SolidColorBrush(Color.FromArgb(
            (byte)(255 * opacity),
            245,
            250,
            255));
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }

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
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
