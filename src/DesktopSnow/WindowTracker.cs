using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace DesktopSnow;

internal sealed class WindowTracker : IDisposable
{
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WineventOutOfContext = 0x0000;
    private const uint DwmwaExtendedFrameBounds = 9;
    private const uint DwmwaCloaked = 14;
    private const int ObjIdWindow = 0;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020;
    private const long WsExNoActivate = 0x08000000;

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _fallbackTimer;
    private readonly WinEventProc _winEventCallback;
    private TrackedWindow[] _windows = [];
    private IntPtr _hook;
    private int _refreshQueued;
    private volatile bool _disposed;

    public WindowTracker(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventCallback = OnWinEvent;
        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            Refresh();
        };
        _fallbackTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _fallbackTimer.Tick += (_, _) => Refresh();
    }

    public int Version { get; private set; }
    public IReadOnlyList<TrackedWindow> Windows => _windows;
    public event EventHandler? Updated;

    public void Start()
    {
        _hook = SetWinEventHook(
            EventObjectCreate,
            EventObjectLocationChange,
            IntPtr.Zero,
            _winEventCallback,
            0,
            0,
            WineventOutOfContext);
        if (_hook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not start desktop window tracking.");
        }

        _fallbackTimer.Start();
        Refresh();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Stop();
        _fallbackTimer.Stop();
        if (_hook != IntPtr.Zero)
        {
            _ = UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private void OnWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        if (_disposed ||
            _dispatcher.HasShutdownStarted ||
            window == IntPtr.Zero ||
            objectId != ObjIdWindow ||
            childId != 0 ||
            (eventType != EventObjectCreate &&
             eventType != EventObjectLocationChange &&
             eventType != 0x8001 &&
             eventType != 0x8002 &&
             eventType != 0x8003))
        {
            return;
        }

        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }));
    }

    private void Refresh()
    {
        var windows = new List<TrackedWindow>();
        var succeeded = EnumWindows((handle, _) =>
        {
            var threadId = GetWindowThreadProcessId(handle, out var ownerProcessId);
            if (!IsWindowVisible(handle) ||
                IsIconic(handle) ||
                threadId == 0 ||
                IsOverlayWindow(handle, ownerProcessId))
            {
                return true;
            }

            _ = DwmGetWindowAttribute(
                handle,
                DwmwaCloaked,
                out int cloaked,
                sizeof(int));
            if (cloaked != 0)
            {
                return true;
            }

            var className = new char[128];
            _ = GetClassName(handle, className, className.Length);
            var windowClass = new string(className).TrimEnd('\0');
            if (windowClass is "Progman" or "WorkerW" or "SHELLDLL_DefView")
            {
                return true;
            }

            if (!TryGetWindowBounds(handle, out var trackedWindow) ||
                trackedWindow.FrameBounds.Width < 80 ||
                trackedWindow.FrameBounds.Height < 40)
            {
                return true;
            }

            windows.Add(trackedWindow);
            return true;
        }, IntPtr.Zero);

        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not enumerate desktop windows.");
        }

        var snapshot = windows.ToArray();
        if (_windows.AsSpan().SequenceEqual(snapshot))
        {
            return;
        }

        _windows = snapshot;
        Version++;
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsOverlayWindow(IntPtr handle, uint processId)
    {
        var currentProcessId = (uint)Environment.ProcessId;
        if (processId != currentProcessId)
        {
            return false;
        }

        var extendedStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        return (extendedStyle & (WsExTransparent | WsExNoActivate)) ==
               (WsExTransparent | WsExNoActivate);
    }

    private static bool TryGetWindowBounds(IntPtr handle, out TrackedWindow window)
    {
        PixelRect frame;
        if (DwmGetWindowAttribute(
                handle,
                DwmwaExtendedFrameBounds,
                out NativeRect extendedBounds,
                Marshal.SizeOf<NativeRect>()) == 0 &&
            extendedBounds.Right > extendedBounds.Left &&
            extendedBounds.Bottom > extendedBounds.Top)
        {
            frame = new PixelRect(
                extendedBounds.Left,
                extendedBounds.Top,
                extendedBounds.Right,
                extendedBounds.Bottom);
        }
        else if (GetWindowRect(handle, out var windowBounds) &&
            windowBounds.Right > windowBounds.Left &&
            windowBounds.Bottom > windowBounds.Top)
        {
            frame = new PixelRect(
                windowBounds.Left,
                windowBounds.Top,
                windowBounds.Right,
                windowBounds.Bottom);
        }
        else
        {
            window = default;
            return false;
        }

        var client = frame;
        if (GetClientRect(handle, out var clientRect))
        {
            var topLeft = new NativePoint { X = clientRect.Left, Y = clientRect.Top };
            var bottomRight = new NativePoint { X = clientRect.Right, Y = clientRect.Bottom };
            if (ClientToScreen(handle, ref topLeft) && ClientToScreen(handle, ref bottomRight))
            {
                client = new PixelRect(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
            }
        }

        window = new TrackedWindow(handle, frame, client);
        return true;
    }

    private delegate void WinEventProc(
        IntPtr hook,
        uint eventType,
        IntPtr window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr module,
        WinEventProc callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr handle, int index);

    private static IntPtr GetWindowLongPtr(IntPtr handle, int index) =>
        IntPtr.Size == 8
            ? GetWindowLongPtr64(handle, index)
            : new IntPtr(GetWindowLong32(handle, index));

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr handle, out NativeRect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr handle, ref NativePoint point);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr handle,
        uint attribute,
        out NativeRect value,
        int valueSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr handle,
        uint attribute,
        out int value,
        int valueSize);
}

internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    public bool Intersects(PixelRect other) =>
        Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
}

internal readonly record struct TrackedWindow(
    IntPtr Handle,
    PixelRect FrameBounds,
    PixelRect ClientBounds);
