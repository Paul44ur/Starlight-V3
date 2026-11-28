using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Serilog;
using Starlight.Events;

namespace Starlight.Overlay;

/// <summary>
/// What is still drawn over other apps (plan 5.4, the user's choice on 28 Nov 2026): the red frame round the screen while
/// Starlight controls mouse and keyboard, and the pointer to a target. One click-through layer per monitor. It only
/// listens to events; it never calls tools.
/// </summary>
public sealed partial class OverlayManager : IDisposable
{
    /// <summary>Where the pointer line starts: the top centre of the main monitor, this far down (DIP).</summary>
    private const double PointerStartDip = 24;

    private readonly Dispatcher _ui;
    private readonly List<IDisposable> _subs = [];
    private readonly List<LayerWindow> _layers = [];
    private readonly DispatcherTimer _keepOnTop;
    private readonly DispatcherTimer _pointerTimer = new();
    private List<MonitorInfo> _monitors = [];
    private bool _hiddenForFullScreen;
    private bool _controlActive;

    public OverlayManager(EventHub events)
    {
        _ui = Dispatcher.CurrentDispatcher;
        _pointerTimer.Tick += (_, _) => { _pointerTimer.Stop(); ClearPointer(); };
        _keepOnTop = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => KeepOnTop(), _ui);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _subs.Add(events.Subscribe<PointAt>(e => OnUi(() => Point(e))));
        _subs.Add(events.Subscribe<ClearPointer>(_ => OnUi(ClearPointer)));
        _subs.Add(events.Subscribe<ControlActive>(e => OnUi(() => { _controlActive = e.Active; _layers.ForEach(l => l.ShowControlFrame(e.Active)); })));
        _subs.Add(events.Subscribe<KillSwitchChanged>(e => OnUi(() =>
        {
            if (e.Engaged)
            {
                ClearPointer();
                _controlActive = false;
                _layers.ForEach(l => l.ShowControlFrame(false));
            }
        })));
    }

    public void Show()
    {
        Build();
        _keepOnTop.Start();
    }

    private void Build()
    {
        foreach (var l in _layers)
        {
            l.Close();
        }
        _layers.Clear();
        _monitors = Native.Monitors();
        if (_monitors.Count == 0)
        {
            Log.Warning("No monitors found for the overlay");
            return;
        }
        Log.Information("Overlay on {Count} monitors: {Monitors}", _monitors.Count,
            string.Join("; ", _monitors.Select(m => $"{m.Name} {m.Width}x{m.Height} at {m.X},{m.Y} {m.Scale * 100:0} %{(m.Primary ? " primary" : "")}")));
        foreach (var m in _monitors)
        {
            var layer = new LayerWindow(m);
            layer.Show();
            layer.Place();
            _layers.Add(layer);
        }
        // A rebuild (display change) must keep the frame and the full-screen hiding.
        _layers.ForEach(l => l.ShowControlFrame(_controlActive));
        if (_hiddenForFullScreen)
        {
            _layers.ForEach(l => l.Visibility = Visibility.Hidden);
        }
    }

    private void Point(PointAt e)
    {
        if (_monitors.Count == 0)
        {
            return;
        }
        var (ox, oy) = OverlayGeometry.PointerStart(_monitors, 0, PointerStartDip);
        foreach (var l in _layers)
        {
            l.DrawPointer(ox, oy, e.Target, e.Label, e.Exact);
        }
        _pointerTimer.Stop();
        _pointerTimer.Interval = e.Duration > TimeSpan.Zero ? e.Duration : TimeSpan.FromSeconds(6);
        _pointerTimer.Start();
    }

    private void ClearPointer() => _layers.ForEach(l => l.ClearPointer());

    private void KeepOnTop()
    {
        var fullScreen = FullScreenAppRunning();
        if (fullScreen != _hiddenForFullScreen)
        {
            _hiddenForFullScreen = fullScreen;
            var v = fullScreen ? Visibility.Hidden : Visibility.Visible;
            _layers.ForEach(l => l.Visibility = v);
            Log.Information(fullScreen ? "Full-screen app: overlay hidden" : "Overlay shown again");
        }
        if (!fullScreen)
        {
            _layers.ForEach(Native.BringToTop);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out Rect rect);

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
    private static unsafe partial int GetClassName(nint hwnd, char* name, int max);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref Win32MonitorInfo info);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Win32MonitorInfo
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
    }

    /// <summary>A game or presentation in full screen: the overlay must not cover it.</summary>
    private static bool FullScreenAppRunning()
    {
        if (SHQueryUserNotificationState(out var state) != 0)
        {
            return false;
        }
        var fg = GetForegroundWindow();
        var ours = false;
        var covers = false;
        var shell = false;
        if (fg != 0)
        {
            GetWindowThreadProcessId(fg, out var pid);
            ours = pid == (uint)Environment.ProcessId;
            shell = IsShellWindow(fg);
            var info = new Win32MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<Win32MonitorInfo>() };
            if (GetWindowRect(fg, out var r) && GetMonitorInfo(MonitorFromWindow(fg, 2), ref info))
            {
                covers = r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
            }
        }
        return OverlayRules.HideForFullScreen(state, ours, shell, covers);
    }

    private static unsafe bool IsShellWindow(nint hwnd)
    {
        var buf = stackalloc char[64];
        var n = GetClassName(hwnd, buf, 64);
        var name = new string(buf, 0, Math.Max(0, n));
        return name is "Progman" or "WorkerW" or "Shell_TrayWnd";
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => OnUi(() =>
    {
        // Shutting down (a queued rebuild can arrive after Dispose): build nothing.
        if (_disposed)
        {
            return;
        }
        Log.Information("Display settings changed; rebuilding the overlay");
        Build();
    });

    private void OnUi(Action a) => _ui.BeginInvoke(a);

    private bool _disposed;

    public void Dispose()
    {
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _subs.ForEach(s => s.Dispose());
        _keepOnTop.Stop();
        _pointerTimer.Stop();
        _ui.Invoke(() => _layers.ForEach(l => l.Close()));
    }
}
