using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FlowDirection = System.Windows.FlowDirection;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace WriteLite.Controls;

/// <summary>
/// A cloth-bound book cover in the manner of a nineteenth-century edition: a coloured binding,
/// a gilt double frame with corner ornaments, the author and title stamped in gold, and a small
/// vignette. Drawn, not loaded, so every book on the shelf has one without shipping a picture.
/// </summary>
/// <remarks>
/// The binding colour and the vignette are chosen from the title by a stable hash, so a book
/// keeps its cover from one run to the next and two books on the same shelf rarely match.
/// </remarks>
public sealed class ClassicBookCover : FrameworkElement
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ClassicBookCover),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AuthorProperty = DependencyProperty.Register(
        nameof(Author), typeof(string), typeof(ClassicBookCover),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty YearProperty = DependencyProperty.Register(
        nameof(Year), typeof(string), typeof(ClassicBookCover),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Color[] Bindings =
    [
        Color.FromRgb(0x6B, 0x1F, 0x24), // burgundy
        Color.FromRgb(0x22, 0x40, 0x2F), // forest
        Color.FromRgb(0x1D, 0x2C, 0x4A), // navy
        Color.FromRgb(0x4B, 0x2E, 0x1E), // umber
        Color.FromRgb(0x23, 0x22, 0x20), // black cloth
        Color.FromRgb(0x1C, 0x46, 0x44), // teal
        Color.FromRgb(0x3E, 0x23, 0x46), // plum
        Color.FromRgb(0x4A, 0x45, 0x22), // olive
    ];

    private static readonly Color Gold = Color.FromRgb(0xD8, 0xB7, 0x6E);
    private static readonly Color GoldDeep = Color.FromRgb(0xA8, 0x86, 0x45);
    private static readonly FontFamily Serif = new("Georgia, Palatino Linotype, Times New Roman");

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Author
    {
        get => (string)GetValue(AuthorProperty);
        set => SetValue(AuthorProperty, value);
    }

    public string Year
    {
        get => (string)GetValue(YearProperty);
        set => SetValue(YearProperty, value);
    }

    /// <summary>FNV-1a: stable across runs, unlike <see cref="string.GetHashCode()"/>.</summary>
    private static uint Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text ?? string.Empty)
        {
            hash = (hash ^ ch) * 16777619u;
        }

        return hash;
    }

    private static Color Shade(Color color, double factor) => Color.FromRgb(
        (byte)Math.Clamp(color.R * factor, 0, 255),
        (byte)Math.Clamp(color.G * factor, 0, 255),
        (byte)Math.Clamp(color.B * factor, 0, 255));

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 132 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 196 : availableSize.Height);

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 20 || height < 30)
        {
            return;
        }

        var hash = Hash(Title + "|" + Author);
        var cloth = Bindings[hash % (uint)Bindings.Length];
        var scale = width / 132.0;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Binding: light from the upper left, a darker spine down the left edge.
        var binding = new LinearGradientBrush(Shade(cloth, 1.28), Shade(cloth, 0.78), new Point(0, 0), new Point(1, 1));
        binding.Freeze();
        var bounds = new Rect(0, 0, width, height);
        var outline = new RectangleGeometry(bounds, 3 * scale, 3 * scale);
        dc.DrawGeometry(binding, null, outline);

        var spineWidth = 9 * scale;
        var spine = new LinearGradientBrush(
            [
                new GradientStop(Color.FromArgb(0x70, 0, 0, 0), 0),
                new GradientStop(Color.FromArgb(0x20, 0, 0, 0), 0.7),
                new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 0.85),
                new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 1)
            ],
            new Point(0, 0), new Point(1, 0));
        spine.Freeze();
        dc.PushClip(outline);
        dc.DrawRectangle(spine, null, new Rect(0, 0, spineWidth, height));

        // A faint cloth weave: two families of hairlines.
        var weave = new Pen(new SolidColorBrush(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF)), 0.6);
        weave.Freeze();
        for (var y = 2.0; y < height; y += 3 * scale)
        {
            dc.DrawLine(weave, new Point(spineWidth, y), new Point(width, y));
        }

        dc.Pop();

        var gold = new SolidColorBrush(Gold);
        gold.Freeze();
        var goldDeep = new SolidColorBrush(GoldDeep);
        goldDeep.Freeze();
        var frameOuter = new Pen(gold, 1.1 * scale);
        var frameInner = new Pen(goldDeep, 0.6 * scale);
        frameOuter.Freeze();
        frameInner.Freeze();

        // Gilt double frame.
        var left = spineWidth + 7 * scale;
        var inset = 8 * scale;
        var outer = new Rect(left, inset, width - left - inset, height - 2 * inset);
        var inner = new Rect(outer.X + 4 * scale, outer.Y + 4 * scale, outer.Width - 8 * scale, outer.Height - 8 * scale);
        dc.DrawRectangle(null, frameOuter, outer);
        dc.DrawRectangle(null, frameInner, inner);

        // Corner ornaments: a small lozenge with a dot at each corner of the outer frame.
        foreach (var corner in new[] { outer.TopLeft, outer.TopRight, outer.BottomLeft, outer.BottomRight })
        {
            DrawLozenge(dc, gold, corner, 4.2 * scale);
        }

        var centre = inner.X + inner.Width / 2;

        // Author, small capitals at the head of the board.
        var author = (Author ?? string.Empty).ToUpper(CultureInfo.CurrentCulture);
        if (author.Length > 0)
        {
            var authorText = Text(author, 7.4 * scale, gold, FontWeights.Normal, inner.Width - 10 * scale, dpi);
            authorText.MaxLineCount = 2;
            authorText.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(authorText, new Point(centre - authorText.Width / 2, inner.Y + 9 * scale));
        }

        // Title in the upper third, as large as it can be and still fit in four lines.
        var title = Title ?? string.Empty;
        var size = 15.5 * scale;
        FormattedText titleText;
        do
        {
            titleText = Text(title, size, new SolidColorBrush(Color.FromRgb(0xF1, 0xE3, 0xC0)), FontWeights.SemiBold, inner.Width - 14 * scale, dpi);
            titleText.MaxLineCount = 4;
            titleText.Trimming = TextTrimming.WordEllipsis;
            size -= 0.8 * scale;
        }
        while ((titleText.Height > inner.Height * 0.4 || titleText.MinWidth > inner.Width - 14 * scale) && size > 8 * scale);

        var titleTop = inner.Y + inner.Height * 0.2;
        dc.DrawText(titleText, new Point(centre - titleText.Width / 2, titleTop));

        // Rule with a dot, under the title.
        var ruleY = titleTop + titleText.Height + 7 * scale;
        var rule = new Pen(goldDeep, 0.7 * scale);
        rule.Freeze();
        dc.DrawLine(rule, new Point(centre - 18 * scale, ruleY), new Point(centre - 4 * scale, ruleY));
        dc.DrawLine(rule, new Point(centre + 4 * scale, ruleY), new Point(centre + 18 * scale, ruleY));
        dc.DrawEllipse(gold, null, new Point(centre, ruleY), 1.4 * scale, 1.4 * scale);

        // Vignette in the lower half.
        var vignetteCentre = new Point(centre, inner.Y + inner.Height * 0.74);
        var radius = Math.Min(inner.Width, inner.Height) * 0.16;
        switch ((hash >> 8) % 3)
        {
            case 0:
                DrawWreath(dc, gold, goldDeep, vignetteCentre, radius, scale);
                break;
            case 1:
                DrawRosette(dc, gold, goldDeep, vignetteCentre, radius, scale);
                break;
            default:
                DrawSun(dc, gold, goldDeep, vignetteCentre, radius, scale);
                break;
        }

        // Year at the foot.
        if (!string.IsNullOrWhiteSpace(Year))
        {
            var yearText = Text(Year, 7 * scale, goldDeep, FontWeights.Normal, inner.Width, dpi);
            dc.DrawText(yearText, new Point(centre - yearText.Width / 2, inner.Bottom - yearText.Height - 6 * scale));
        }

        // Page block edge at the right, a hairline of paper.
        var pages = new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xF5, 0xEE, 0xDC)), 1);
        pages.Freeze();
        dc.DrawLine(pages, new Point(width - 0.5, 3 * scale), new Point(width - 0.5, height - 3 * scale));
    }

    private static FormattedText Text(string text, double size, Brush brush, FontWeight weight, double maxWidth, double dpi)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(Serif, FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            dpi)
        {
            MaxTextWidth = Math.Max(10, maxWidth),
            TextAlignment = TextAlignment.Center
        };

        return formatted;
    }

    private static void DrawLozenge(DrawingContext dc, Brush brush, Point at, double size)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(at.X, at.Y - size), true, true);
            context.LineTo(new Point(at.X + size, at.Y), true, false);
            context.LineTo(new Point(at.X, at.Y + size), true, false);
            context.LineTo(new Point(at.X - size, at.Y), true, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    /// <summary>A laurel wreath: two branches of leaves curving up to meet, open at the top.</summary>
    private static void DrawWreath(DrawingContext dc, Brush gold, Brush deep, Point centre, double radius, double scale)
    {
        var stem = new Pen(deep, 0.8 * scale);
        stem.Freeze();
        dc.DrawGeometry(null, stem, Arc(centre, radius, -50, 230));

        for (var side = -1; side <= 1; side += 2)
        {
            for (var step = 0; step < 7; step++)
            {
                var angle = (90 + side * (25 + step * 19)) * Math.PI / 180;
                var at = new Point(centre.X + radius * Math.Cos(angle), centre.Y + radius * Math.Sin(angle));
                var leaf = new EllipseGeometry(at, 3.4 * scale, 1.5 * scale)
                {
                    Transform = new RotateTransform((angle * 180 / Math.PI) + 90 + side * 35, at.X, at.Y)
                };
                dc.DrawGeometry(gold, null, leaf);
            }
        }

        dc.DrawEllipse(gold, null, new Point(centre.X, centre.Y + radius), 1.8 * scale, 1.8 * scale);
    }

    /// <summary>An eight-petalled rosette inside a ring.</summary>
    private static void DrawRosette(DrawingContext dc, Brush gold, Brush deep, Point centre, double radius, double scale)
    {
        var ring = new Pen(deep, 0.8 * scale);
        ring.Freeze();
        dc.DrawEllipse(null, ring, centre, radius, radius);

        for (var petal = 0; petal < 8; petal++)
        {
            var angle = petal * 45.0;
            var at = new Point(centre.X, centre.Y - radius * 0.48);
            var shape = new EllipseGeometry(at, radius * 0.16, radius * 0.42)
            {
                Transform = new RotateTransform(angle, centre.X, centre.Y)
            };
            dc.DrawGeometry(petal % 2 == 0 ? gold : deep, null, shape);
        }

        dc.DrawEllipse(gold, null, centre, radius * 0.16, radius * 0.16);
    }

    /// <summary>A small sun: a disc with alternating long and short rays.</summary>
    private static void DrawSun(DrawingContext dc, Brush gold, Brush deep, Point centre, double radius, double scale)
    {
        var ray = new Pen(gold, 0.9 * scale);
        var shortRay = new Pen(deep, 0.8 * scale);
        ray.Freeze();
        shortRay.Freeze();
        for (var index = 0; index < 16; index++)
        {
            var angle = index * Math.PI / 8;
            var inner = radius * 0.45;
            var outer = index % 2 == 0 ? radius : radius * 0.75;
            dc.DrawLine(
                index % 2 == 0 ? ray : shortRay,
                new Point(centre.X + inner * Math.Cos(angle), centre.Y + inner * Math.Sin(angle)),
                new Point(centre.X + outer * Math.Cos(angle), centre.Y + outer * Math.Sin(angle)));
        }

        dc.DrawEllipse(gold, null, centre, radius * 0.32, radius * 0.32);
        dc.DrawEllipse(deep, null, centre, radius * 0.16, radius * 0.16);
    }

    private static Geometry Arc(Point centre, double radius, double fromDegrees, double toDegrees)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var from = fromDegrees * Math.PI / 180;
            var to = toDegrees * Math.PI / 180;
            context.BeginFigure(new Point(centre.X + radius * Math.Cos(from), centre.Y + radius * Math.Sin(from)), false, false);
            context.ArcTo(
                new Point(centre.X + radius * Math.Cos(to), centre.Y + radius * Math.Sin(to)),
                new Size(radius, radius), 0, toDegrees - fromDegrees > 180, SweepDirection.Clockwise, true, false);
        }

        geometry.Freeze();
        return geometry;
    }
}
