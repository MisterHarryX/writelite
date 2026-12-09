using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using WriteLite.Interop;

namespace WriteLite.Services.Shell;

/// <summary>
/// Makes a chromeless window size itself correctly when maximised, and gives it a
/// real fullscreen mode.
/// </summary>
/// <remarks>
/// Both jobs are the same job. A window with <c>WindowStyle=None</c> and a
/// <see cref="System.Windows.Shell.WindowChrome"/> still carries
/// <c>WS_THICKFRAME</c>, so Windows maximises it to the monitor inflated by the
/// resize frame rather than to the work area — and because the chrome has already
/// answered <c>WM_NCCALCSIZE</c> with "no non-client area", every one of those extra
/// pixels is live UI sitting under the taskbar. Answering <c>WM_GETMINMAXINFO</c>
/// decides how large "maximised" is, so the one handler both fixes the clipping and
/// implements fullscreen: work area normally, whole monitor when
/// <see cref="IsFullScreen"/> is set.
///
/// Nothing here uses a fixed offset or a negative margin. Every number comes from
/// <c>GetMonitorInfo</c> for the monitor the window is actually on, in physical
/// pixels, which is what makes it correct on a second screen and at every DPI — a DIP
/// constant would have been wrong at 125 %, 150 % and 175 % in three different ways.
///
/// A note on what the process actually declares, because this file used to claim
/// otherwise: WriteLite ships no application manifest, so it runs
/// <c>SYSTEM_AWARE</c> — measured, not assumed. Everything here is correct under that,
/// and correct under per-monitor awareness too, because it asks the monitor rather
/// than assuming a scale. What system awareness means in practice is that moving the
/// window to a screen with different scaling gets a bitmap stretch from Windows rather
/// than a re-layout, and that a scale change while running is not picked up until the
/// next start. The <c>WM_DPICHANGED</c> case below is therefore dormant on a
/// single-scale desktop; it is kept because it is the correct answer if the manifest
/// is ever added, and because it costs nothing when the message never arrives.
/// See FUTURE_WORK.md.
/// </remarks>
public sealed class ShellWindowBehavior : IDisposable
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmDpiChanged = 0x02E0;

    private const uint AbmGetState = 0x00000004;
    private const uint AbmGetAutoHideBarEx = 0x0000000B;
    private const int AbsAutoHide = 0x00000001;

    private readonly Window _window;
    private HwndSource? _source;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;
    private Rect _boundsBeforeFullScreen = Rect.Empty;
    private bool _changingState;
    private bool _disposed;

    public ShellWindowBehavior(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _window.StateChanged += OnStateChanged;

        if (new WindowInteropHelper(_window).Handle != IntPtr.Zero)
        {
            Attach();
        }
        else
        {
            _window.SourceInitialized += OnSourceInitialized;
        }
    }

    /// <summary>True while the window owns the whole display.</summary>
    public bool IsFullScreen { get; private set; }

    /// <summary>Raised after fullscreen is entered or left, so the shell can hide or restore its title bar.</summary>
    public event Action<bool>? FullScreenChanged;

    /// <summary>
    /// Enters or leaves fullscreen, restoring the exact previous geometry on the way out.
    /// </summary>
    public void ToggleFullScreen()
    {
        if (IsFullScreen)
        {
            ExitFullScreen();
        }
        else
        {
            EnterFullScreen();
        }
    }

    public void EnterFullScreen()
    {
        if (IsFullScreen || _disposed)
        {
            return;
        }

        // Remembered before anything moves. RestoreBounds is empty for a window that
        // has never been maximised, in which case the live rectangle is the truth.
        _stateBeforeFullScreen = _window.WindowState;
        _boundsBeforeFullScreen = _window.WindowState == WindowState.Normal
            ? new Rect(_window.Left, _window.Top, _window.Width, _window.Height)
            : _window.RestoreBounds;

        IsFullScreen = true;

        // Maximised already? The size is only recomputed when the window *becomes*
        // maximised, so it has to leave that state for the new answer to be asked for.
        _changingState = true;
        try
        {
            if (_window.WindowState == WindowState.Maximized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.WindowState = WindowState.Maximized;
        }
        finally
        {
            _changingState = false;
        }

        FullScreenChanged?.Invoke(true);
    }

    public void ExitFullScreen()
    {
        if (!IsFullScreen || _disposed)
        {
            return;
        }

        IsFullScreen = false;
        _window.WindowState = WindowState.Normal;

        if (_boundsBeforeFullScreen is { Width: > 0, Height: > 0 })
        {
            _window.Left = _boundsBeforeFullScreen.Left;
            _window.Top = _boundsBeforeFullScreen.Top;
            _window.Width = _boundsBeforeFullScreen.Width;
            _window.Height = _boundsBeforeFullScreen.Height;
        }

        if (_stateBeforeFullScreen == WindowState.Maximized)
        {
            _window.WindowState = WindowState.Maximized;
        }

        FullScreenChanged?.Invoke(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.SourceInitialized -= OnSourceInitialized;
        _window.StateChanged -= OnStateChanged;
        _source?.RemoveHook(OnWindowMessage);
        _source = null;
    }

    /// <summary>
    /// Leaves fullscreen when Windows restores the window by some other route.
    /// </summary>
    /// <remarks>
    /// F11 and Escape go through <see cref="ExitFullScreen"/>, but Win+Down, Aero Snap and
    /// the taskbar's own commands restore the window directly. Without this the window
    /// came back to normal size still believing it was fullscreen — no title bar, no way
    /// to drag it, and the next F11 "entering" a fullscreen it was already in.
    /// </remarks>
    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (!IsFullScreen || _changingState || _window.WindowState != WindowState.Normal)
        {
            return;
        }

        IsFullScreen = false;
        FullScreenChanged?.Invoke(false);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _window.SourceInitialized -= OnSourceInitialized;
        Attach();
    }

    private void Attach()
    {
        var handle = new WindowInteropHelper(_window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(OnWindowMessage);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case WmGetMinMaxInfo:
                ApplyMaximizedBounds(hwnd, lParam);
                handled = true;
                break;

            case WmDpiChanged when _window.WindowState == WindowState.Maximized:
                // Dragging a maximised window to a screen with different scaling gives
                // it a suggested rectangle computed from the old monitor. Re-asking
                // for the frame makes Windows send a fresh WM_GETMINMAXINFO, which is
                // the only value that is right for the monitor it has landed on.
                User32.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    User32.SwpNoZOrder | User32.SwpNoActivate | User32.SwpFrameChanged | User32.SwpNoSize | User32.SwpNoMove);
                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>Answers <c>WM_GETMINMAXINFO</c> with the work area, or the whole monitor in fullscreen.</summary>
    private void ApplyMaximizedBounds(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = User32.MonitorFromWindow(hwnd);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        if (!User32.TryGetMonitorInfo(monitor, out var info))
        {
            return;
        }

        var monitorRect = ToPixelRect(info.rcMonitor);
        var workRect = ToPixelRect(info.rcWork);

        var placement = IsFullScreen
            ? WindowPlacementMath.ForFullScreen(monitorRect)
            : WindowPlacementMath.ForWorkArea(monitorRect, workRect, FindAutoHideEdge(info.rcMonitor));

        var minMax = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMax.ptMaxPosition = new NativePoint { X = placement.X, Y = placement.Y };
        minMax.ptMaxSize = new NativePoint { X = placement.Width, Y = placement.Height };

        // The tracking maximum has to be raised as well: it defaults to the work area
        // of the *primary* monitor, which would cap a fullscreen window on a taller
        // secondary screen at the primary's height.
        minMax.ptMaxTrackSize = new NativePoint
        {
            X = Math.Max(minMax.ptMaxTrackSize.X, placement.Width),
            Y = Math.Max(minMax.ptMaxTrackSize.Y, placement.Height)
        };

        Marshal.StructureToPtr(minMax, lParam, fDeleteOld: true);
    }

    /// <summary>Which edge of this monitor holds an auto-hiding taskbar, if any.</summary>
    private static ScreenEdge FindAutoHideEdge(NativeRect monitor)
    {
        try
        {
            var state = new AppBarData { cbSize = (uint)Marshal.SizeOf<AppBarData>() };
            if ((SHAppBarMessage(AbmGetState, ref state).ToInt64() & AbsAutoHide) == 0)
            {
                return ScreenEdge.None;
            }

            for (uint edge = 0; edge <= 3; edge++)
            {
                var data = new AppBarData
                {
                    cbSize = (uint)Marshal.SizeOf<AppBarData>(),
                    uEdge = edge,
                    rc = monitor
                };

                if (SHAppBarMessage(AbmGetAutoHideBarEx, ref data) != IntPtr.Zero)
                {
                    // ABE_LEFT 0, ABE_TOP 1, ABE_RIGHT 2, ABE_BOTTOM 3.
                    return edge switch
                    {
                        0 => ScreenEdge.Left,
                        1 => ScreenEdge.Top,
                        2 => ScreenEdge.Right,
                        _ => ScreenEdge.Bottom
                    };
                }
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Shell not available (a session without Explorer). No taskbar to dodge.
        }

        return ScreenEdge.None;
    }

    // ── Interop ──────────────────────────────────────────────────────────────

    private static PixelRect ToPixelRect(NativeRect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public NativeRect rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern IntPtr SHAppBarMessage(uint message, ref AppBarData data);
}
