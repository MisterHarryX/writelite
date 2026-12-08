using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WriteLite.Interop;
using WriteLite.Models;
using WriteLite.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace WriteLite.Views;

/// <summary>
/// A single non-activating, fully click-through drawing surface for the underlines.
/// </summary>
/// <remarks>
/// Until December 2026 the word rectangles under each underline caught the mouse, so a click
/// on an underlined word opened its card but never reached the field: the caret could not be
/// put inside a word WriteLite had flagged, which is exactly where the user needs it when the
/// suggested fix is wrong. Every click now goes to the field; the app learns of clicks on
/// underlined words from its low-level mouse hook and asks <see cref="TryHitTestPhysical"/>.
/// </remarks>
public sealed class InlineErrorOverlayWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int HtClient = 1;
    private const int HtTransparent = -1;
    private readonly InlineIssueSurface _surface = new();
    private HwndSource? _source;
    private IReadOnlyList<InlineIssueGeometry> _issues = [];
    private double _dpiX = 1;
    private double _dpiY = 1;
    private TextIssue? _mouseDownIssue;

    public InlineErrorOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        IsHitTestVisible = true;
        Content = _surface;
        SourceInitialized += OnSourceInitialized;
        CompatibilityLogger.Technical("inline-overlay-created", "instance=1");
    }

    public event EventHandler<InlineIssueClickedEventArgs>? IssueClicked;

    public void ShowIssues(Rect fieldBounds, IReadOnlyList<InlineIssueGeometry> issues)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiX = dpi.DpiScaleX;
        _dpiY = dpi.DpiScaleY;
        var field = OverlayPlacementService.Scale(fieldBounds, _dpiX, _dpiY);

        Left = Math.Round(field.Left);
        Top = Math.Round(field.Top);
        Width = Math.Max(1, Math.Ceiling(field.Width));
        Height = Math.Max(1, Math.Ceiling(field.Height));
        _issues = issues;
        _surface.UpdateIssues(issues, fieldBounds, _dpiX, _dpiY);

        if (!IsVisible)
        {
            Show();
            CompatibilityLogger.Technical("inline-overlay-shown", $"geometryCount={issues.Count}");
        }
        EnsureSelectiveHitTestStyle();
        CompatibilityLogger.Technical("inline-overlay-reused", $"issueCount={issues.Count}");
    }

    public new void Hide()
    {
        if (IsVisible)
        {
            base.Hide();
            CompatibilityLogger.Technical("inline-overlay-hidden", "instance=retained");
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _source = PresentationSource.FromVisual(this) as HwndSource;
        if (_source is null) return;

        // AllowsTransparency can leave WS_EX_TRANSPARENT on some WPF configurations.
        // That style bypasses WM_NCHITTEST entirely, so remove it and perform selective
        // click-through ourselves below.
        _source.AddHook(WndProc);
        EnsureSelectiveHitTestStyle();
    }

    private void EnsureSelectiveHitTestStyle()
    {
        if (_source is null || _source.Handle == IntPtr.Zero)
        {
            return;
        }

        // WPF may reapply layered-window extended styles when a transparent
        // Window is shown again. Reassert the selective policy after every Show:
        // the HWND itself must be eligible for WM_NCHITTEST, while NOACTIVATE
        // preserves the caret and focus in the host editor.
        var before = User32.GetWindowLongPtr(_source.Handle, User32.GwlExStyle);
        var after = before | User32.WsExTransparent | User32.WsExNoActivate;
        if (after != before)
        {
            User32.SetWindowLongPtr(_source.Handle, User32.GwlExStyle, after);
        }

        User32.SetWindowPos(
            _source.Handle,
            User32.HwndTopmost,
            0,
            0,
            0,
            0,
            User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate | User32.SwpShowWindow);
        CompatibilityLogger.Technical(
            "inline-overlay-style",
            $"transparent={((after & User32.WsExTransparent) != 0 ? 1 : 0)} noActivate={((after & User32.WsExNoActivate) != 0 ? 1 : 0)}");
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is not (WmNcHitTest or WmLButtonDown or WmLButtonUp))
        {
            return IntPtr.Zero;
        }

        // WM_NCHITTEST contains screen pixels, while button messages contain client
        // pixels.  Treating both as screen coordinates was the reason an apparently
        // visible underline could never be clicked unless the overlay happened to be at
        // the origin of the primary monitor.
        var point = message == WmNcHitTest
            ? ScreenPointFromLParam(lParam)
            : ScreenPointFromClientLParam(hwnd, lParam);
        var issue = _surface.HitTestScreen(point);
        if (message == WmNcHitTest)
        {
            handled = true;
            CompatibilityLogger.Technical("inline-hit-test", $"x={point.X:F0} y={point.Y:F0}");
            CompatibilityLogger.Technical(issue is null ? "inline-hit-miss" : "inline-hit-match",
                $"x={point.X:F0} y={point.Y:F0}");
            return new IntPtr(ResolveNcHitTest(issue is not null));
        }

        if (message == WmLButtonDown)
        {
            _mouseDownIssue = issue;
            CompatibilityLogger.Technical("inline-left-button-down", $"matched={(_mouseDownIssue is null ? 0 : 1)}");
            handled = issue is not null;
            return IntPtr.Zero;
        }

        CompatibilityLogger.Technical("inline-left-button-up", $"matched={(issue is null ? 0 : 1)}");
        if (issue is not null && ReferenceEquals(issue, _mouseDownIssue) && _surface.TryGetScreenAnchor(issue, out var anchor))
        {
            CompatibilityLogger.Technical("inline-issue-clicked", $"rule={issue.RuleId}");
            IssueClicked?.Invoke(this, new InlineIssueClickedEventArgs(issue, anchor));
            handled = true;
        }
        _mouseDownIssue = null;
        return IntPtr.Zero;
    }

    /// <summary>
    /// The underlined issue at a physical screen point, with its anchor, when the layer is up.
    /// </summary>
    public bool TryHitTestPhysical(Point physicalScreenPoint, out TextIssue? issue, out Rect anchor)
    {
        issue = null;
        anchor = Rect.Empty;
        if (!IsVisible || _source is null) return false;

        issue = _surface.HitTestScreen(physicalScreenPoint);
        return issue is not null && _surface.TryGetScreenAnchor(issue, out anchor);
    }

    public static int ResolveNcHitTest(bool isOverIssue) => isOverIssue ? HtClient : HtTransparent;
    public static Rect CreateHitArea(Rect line, bool insertion) => InlineIssueSurface.CreateHitArea(line, insertion);

    private static Point ScreenPointFromLParam(IntPtr lParam) => new(
        unchecked((short)(long)lParam),
        unchecked((short)((long)lParam >> 16)));

    private static Point ScreenPointFromClientLParam(IntPtr hwnd, IntPtr lParam)
    {
        var point = new NativePoint
        {
            X = unchecked((short)(long)lParam),
            Y = unchecked((short)((long)lParam >> 16))
        };
        User32.ClientToScreen(hwnd, ref point);
        return new Point(point.X, point.Y);
    }

    private sealed class InlineIssueSurface : FrameworkElement
    {
        private readonly List<(TextIssue Issue, Rect Hit, Rect Anchor)> _hits = [];
        private readonly List<(TextIssue Issue, Rect Rect)> _lines = [];

        public void UpdateIssues(IReadOnlyList<InlineIssueGeometry> issues, Rect fieldBounds, double dpiX, double dpiY)
        {
            _hits.Clear();
            _lines.Clear();
            foreach (var geometry in issues)
            {
                foreach (var screenRect in geometry.Rectangles)
                {
                    var local = new Rect(
                        screenRect.X / dpiX - fieldBounds.X / dpiX,
                        screenRect.Y / dpiY - fieldBounds.Y / dpiY,
                        screenRect.Width / dpiX,
                        screenRect.Height / dpiY);
                    if (local.Width <= 0 || local.Height <= 0) continue;
                    _lines.Add((geometry.Issue, local));
                    _hits.Add((geometry.Issue, CreateHitArea(local, geometry.Issue.Length == 0), local));
                }
            }

            InvalidateVisual();
        }

        public TextIssue? HitTestScreen(Point screenPoint)
        {
            // Let WPF perform the screen-pixel to local-DIP conversion.  This is
            // per-monitor-DPI aware and correctly handles monitors at negative origins.
            var local = PointFromScreen(screenPoint);
            return _hits.FirstOrDefault(hit => hit.Hit.Contains(local)).Issue;
        }

        public bool TryGetScreenAnchor(TextIssue issue, out Rect anchor)
        {
            var hit = _hits.FirstOrDefault(candidate => ReferenceEquals(candidate.Issue, issue));
            if (hit.Issue is null) { anchor = Rect.Empty; return false; }
            var topLeft = PointToScreen(hit.Anchor.TopLeft);
            var dpi = VisualTreeHelper.GetDpi(this);
            anchor = new Rect(topLeft, new Size(hit.Anchor.Width * dpi.DpiScaleX, hit.Anchor.Height * dpi.DpiScaleY));
            return true;
        }

        public static Rect CreateHitArea(Rect line, bool insertion) => insertion
            ? new Rect(line.Left - 3, line.Bottom - 11, 10, 12)
            : new Rect(line.Left - 2, line.Top - 2, Math.Max(8, line.Width) + 4, line.Height + 4);

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            // A per-pixel-alpha layered window does not receive mouse input on
            // completely transparent pixels. Alpha=1 is visually imperceptible
            // but keeps the exact word rectangles eligible for WM_NCHITTEST.
            var hitBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0));
            hitBrush.Freeze();
            foreach (var hit in _hits)
            {
                drawingContext.DrawRectangle(hitBrush, null, hit.Hit);
            }

            foreach (var (issue, rect) in _lines)
            {
                var style = InlineIssuePresentation.StyleFor(issue);
                var brush = new SolidColorBrush(style.Color) { Opacity = style.Opacity };
                brush.Freeze();
                var pen = new Pen(brush, style.Thickness)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };
                pen.Freeze();

                if (issue.Length == 0)
                {
                    // Quiet insertion caret marker — short vertical tick, not a full-field line.
                    drawingContext.DrawGeometry(null, pen, IssueWaveGeometry.BuildInsertionTick(rect));
                    continue;
                }

                // Never stretch a decoration across the whole field when geometry is missing:
                // lines are only added when UIA returned a non-empty range rectangle.
                if (rect.Width < 1 || rect.Height < 1) continue;

                drawingContext.DrawGeometry(null, pen, IssueWaveGeometry.BuildWave(rect, style.WaveHeight));
            }
        }
    }
}
