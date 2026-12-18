namespace DesktopSnow;

internal sealed class WindowSnowStore
{
    private const int SurfaceColumnCount = 48;
    private const double SuddenMoveThreshold = 160;
    private readonly Dictionary<IntPtr, WindowSnowState> _states = [];
    private readonly HashSet<IntPtr> _liveHandles = [];
    private readonly List<IntPtr> _expiredHandles = [];
    private int _lastVersion = -1;
    private TimeSpan _lastAdvanceTime;

    public IEnumerable<WindowSnowState> States => _states.Values;

    public void Sync(IReadOnlyList<TrackedWindow> windows, int version)
    {
        if (_lastVersion == version)
        {
            return;
        }

        _lastVersion = version;
        _liveHandles.Clear();
        foreach (var tracked in windows)
        {
            _liveHandles.Add(tracked.Handle);
            if (!_states.TryGetValue(tracked.Handle, out var state))
            {
                _states.Add(tracked.Handle, new WindowSnowState(tracked.Handle, tracked.FrameBounds));
                continue;
            }

            var oldBounds = state.Bounds;
            if (Math.Abs(oldBounds.Left - tracked.FrameBounds.Left) > SuddenMoveThreshold ||
                Math.Abs(oldBounds.Top - tracked.FrameBounds.Top) > SuddenMoveThreshold)
            {
                state.ReduceBy(0.45);
            }

            state.Bounds = tracked.FrameBounds;
            state.IsOrphaned = false;
            state.OrphanAge = 0;
        }

        foreach (var state in _states.Values)
        {
            if (!_liveHandles.Contains(state.Handle))
            {
                state.IsOrphaned = true;
            }
        }
    }

    public bool Deposit(IntPtr handle, double physicalX, double amount, double maximum)
    {
        if (!_states.TryGetValue(handle, out var state) ||
            state.IsOrphaned ||
            state.Bounds.Width <= 0 ||
            maximum <= 0)
        {
            return false;
        }

        var relativeX = (physicalX - state.Bounds.Left) / state.Bounds.Width;
        var column = Math.Clamp((int)(relativeX * SurfaceColumnCount), 0, SurfaceColumnCount - 1);
        for (var offset = -2; offset <= 2; offset++)
        {
            var index = column + offset;
            if (index >= 0 && index < SurfaceColumnCount)
            {
                var weight = 1.0 / (Math.Abs(offset) + 1);
                state.Surface[index] = Math.Min(maximum, state.Surface[index] + amount * weight);
            }
        }

        return true;
    }

    public void Advance(TimeSpan frameTime, double delta, SnowfallSettings settings)
    {
        if (frameTime == _lastAdvanceTime || delta <= 0)
        {
            return;
        }

        _lastAdvanceTime = frameTime;
        var melt = settings.MeltingSpeed * delta * 0.1;
        _expiredHandles.Clear();
        foreach (var state in _states.Values)
        {
            state.Melt(melt * (state.IsOrphaned ? 2.5 : 1));
            if (state.IsOrphaned)
            {
                state.OrphanAge += delta;
                if (state.OrphanAge > 8 || state.Surface.Max() < 0.04)
                {
                    _expiredHandles.Add(state.Handle);
                }
            }
        }

        foreach (var handle in _expiredHandles)
        {
            _states.Remove(handle);
        }
    }
}

internal sealed class WindowSnowState(IntPtr handle, PixelRect bounds)
{
    public IntPtr Handle { get; } = handle;
    public PixelRect Bounds { get; set; } = bounds;
    public double[] Surface { get; } = new double[48];
    public bool IsOrphaned { get; set; }
    public double OrphanAge { get; set; }

    public void Melt(double amount)
    {
        for (var i = 0; i < Surface.Length; i++)
        {
            Surface[i] = Math.Max(0, Surface[i] - amount);
        }
    }

    public void ReduceBy(double fraction)
    {
        for (var i = 0; i < Surface.Length; i++)
        {
            Surface[i] *= 1 - fraction;
        }
    }
}
