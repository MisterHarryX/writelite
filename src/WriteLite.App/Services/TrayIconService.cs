using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WriteLite.Resources;

namespace WriteLite.Services;

/// <summary>
/// The tray icon and its menu: «Открыть» and «Выйти», nothing else.
/// </summary>
/// <remarks>
/// The menu used to carry «Приостановить проверку» between them. Pausing lives in the
/// app's settings («Проверка текста»), where its state is visible; in the tray it was a
/// third choice in a menu people open to do one of two things.
///
/// Drawn by <see cref="TrayMenuRenderer"/> in the app's own dark palette rather than the
/// system's light WinForms menu, which looked like it belonged to a different program.
/// </remarks>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;

    public TrayIconService(Action openMainWindow, Action exitRequested)
    {
        var openItem = new ToolStripMenuItem(Strings.App_OpenFromTray);
        openItem.Font = new Font(TrayMenuRenderer.MenuFont, FontStyle.Bold);
        openItem.Click += (_, _) => openMainWindow();

        var exitItem = new ToolStripMenuItem(Strings.App_Exit);
        exitItem.Click += (_, _) => exitRequested();

        _menu = new ContextMenuStrip
        {
            Renderer = new TrayMenuRenderer(),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Padding = new Padding(4, 6, 4, 6),
            Font = TrayMenuRenderer.MenuFont,
            BackColor = TrayMenuRenderer.Background,
            ForeColor = TrayMenuRenderer.Text
        };

        foreach (var item in new[] { openItem, exitItem })
        {
            item.Padding = new Padding(10, 6, 24, 6);
            item.ForeColor = TrayMenuRenderer.Text;
        }

        _menu.Items.Add(openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Text = "WriteLite",
            Icon = AppIconLoader.CreateNotifyIcon(),
            Visible = true,
            ContextMenuStrip = _menu
        };

        // A single left click opens the window, as it does for most tray apps; the right
        // button keeps the menu.
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) openMainWindow();
        };
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}

/// <summary>The tray menu in WriteLite's palette: near-black surface, warm text, orange accent.</summary>
internal sealed class TrayMenuRenderer : ToolStripProfessionalRenderer
{
    public static readonly Color Background = Color.FromArgb(0x15, 0x15, 0x14);
    public static readonly Color Hover = Color.FromArgb(0x24, 0x22, 0x1F);
    public static readonly Color Border = Color.FromArgb(0x2C, 0x2B, 0x28);
    public static readonly Color Text = Color.FromArgb(0xED, 0xE9, 0xE3);
    public static readonly Color Brand = Color.FromArgb(0xF2, 0x6B, 0x0F);
    public static readonly Font MenuFont = new("Segoe UI", 10f);

    public TrayMenuRenderer() : base(new DarkColors())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Background);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        e.Graphics.DrawRectangle(pen, r);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        using (var path = Rounded(r, 5))
        using (var brush = new SolidBrush(Hover))
        {
            g.FillPath(brush, path);
        }

        // The rail's selection mark, in miniature.
        using var accent = new SolidBrush(Brand);
        g.FillRectangle(accent, new Rectangle(r.Left + 2, r.Top + 7, 2, Math.Max(2, r.Height - 14)));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Background;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Hover;
        public override Color ImageMarginGradientBegin => Background;
        public override Color ImageMarginGradientMiddle => Background;
        public override Color ImageMarginGradientEnd => Background;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
    }
}
