using System.Windows;
using System.Windows.Documents;
using WriteLite.Documents.Model;
using WpfParagraph = System.Windows.Documents.Paragraph;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;

namespace WriteLite.Services.Reading;

/// <summary>
/// A book prepared for reading: its text, and the part of it that is on screen right now.
/// </summary>
/// <remarks>
/// <para>Everything the reader saves — a highlight, an annotation, a bookmark, the place it
/// stopped — is a character offset into <see cref="Text"/>. This type turns such an offset
/// into a position in the rendered <see cref="Flow"/> and back.</para>
///
/// <para><b>Only a window of the book is rendered.</b> The book itself is a
/// <see cref="BookContent"/>: plain data, built off the UI thread. <see cref="Render"/> turns a
/// range of it — in the reader, one page — into WPF blocks. That is the whole performance
/// story: opening a 700-page book creates a page's worth of objects instead of a book's worth,
/// and changing the type size, leading or measure re-lays out one page instead of all of them.
/// Offsets outside the window still resolve: <see cref="PointerAt"/> clamps to the window's
/// edge and <see cref="RangeFor"/> returns the part that is on screen, or nothing.</para>
///
/// <para>Structure and typography stay separate, as before: rendering creates the runs and the
/// offset map; <see cref="ApplyTypography"/> rewrites size-dependent metrics on the blocks that
/// exist, so no run — and no painted mark — is recreated by a change of type size.</para>
/// </remarks>
public sealed class ReadingDocument
{
    private readonly List<Span> _spans = [];
    private readonly Dictionary<Run, Span> _byRun = [];
    private readonly List<TypographyTarget> _typography = [];

    private ReadingDocument(BookContent content)
    {
        Content = content;
        Flow = new FlowDocument
        {
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left
        };
    }

    public BookContent Content { get; }

    /// <summary>The rendered window. The same instance for the life of the document.</summary>
    public FlowDocument Flow { get; }

    /// <summary>The type settings currently applied to <see cref="Flow"/>.</summary>
    public ReaderTypography Typography { get; private set; } = ReaderTypography.Default;

    /// <summary>The whole book as one string. Every stored coordinate indexes into this.</summary>
    public string Text => Content.Text;

    /// <summary>Offset at which each paragraph-like unit begins, for the coarse anchor fallback.</summary>
    public IReadOnlyList<int> BlockStarts => Content.BlockStarts;

    public int Length => Content.Length;

    /// <summary>Number of paragraph-like blocks, shown as the reader's "location" count.</summary>
    public int BlockCount => BlockStarts.Count;

    /// <summary>The book's headings in reading order, for the table of contents.</summary>
    public IReadOnlyList<(int Offset, int Level, string Title)> Headings => Content.Headings;

    /// <summary>First offset of the rendered window.</summary>
    public int WindowStart { get; private set; }

    /// <summary>Offset just past the rendered window.</summary>
    public int WindowEnd { get; private set; }

    // ── Building ─────────────────────────────────────────────────────────────

    /// <summary>Prepares a book for reading without rendering any of it yet.</summary>
    public static ReadingDocument Create(BookContent content, ReaderTypography? typography = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var reading = new ReadingDocument(content);
        reading.Typography = (typography ?? ReaderTypography.Default).Clamped();
        return reading;
    }

    /// <summary>
    /// Converts an imported document and renders all of it. For small documents and tests;
    /// the reader renders a page at a time through <see cref="Create"/> and <see cref="Render"/>.
    /// </summary>
    public static ReadingDocument Build(WlDocument document, ReaderTypography typography)
    {
        ArgumentNullException.ThrowIfNull(document);
        var reading = Create(BookContent.FromDocument(document), typography);
        reading.RenderAll();
        return reading;
    }

    /// <summary>Renders the whole book. Fine for a short document; the reader never needs it.</summary>
    public void RenderAll() => RenderBlocks(0, Content.Blocks.Count - 1);

    /// <summary>
    /// Renders the blocks that overlap the character range [<paramref name="from"/>, <paramref name="to"/>).
    /// </summary>
    public void Render(int from, int to)
    {
        if (Content.Blocks.Count == 0)
        {
            RenderBlocks(0, -1);
            return;
        }

        var first = Content.BlockIndexAt(Math.Max(0, from));
        var last = Content.BlockIndexAt(Math.Max(from, to - 1));
        RenderBlocks(first, last);
    }

    /// <summary>True when the character at <paramref name="offset"/> is in the rendered window.</summary>
    public bool IsRendered(int offset) => _spans.Count > 0 && offset >= WindowStart && offset <= WindowEnd;

    private void RenderBlocks(int first, int last)
    {
        Flow.Blocks.Clear();
        _spans.Clear();
        _byRun.Clear();
        _typography.Clear();

        if (Content.Blocks.Count == 0 || last < first)
        {
            WindowStart = 0;
            WindowEnd = 0;
            ApplyTypography(Typography);
            return;
        }

        first = Math.Clamp(first, 0, Content.Blocks.Count - 1);
        last = Math.Clamp(last, first, Content.Blocks.Count - 1);

        for (var index = first; index <= last; index++)
        {
            var block = Content.Blocks[index];
            switch (block.Kind)
            {
                case BookBlockKind.Table:
                    AppendTable(block);
                    break;

                case BookBlockKind.Separator:
                    AppendSeparator(block);
                    break;

                default:
                    AppendParagraph(block);
                    break;
            }
        }

        WindowStart = Content.Blocks[first].Start;
        WindowEnd = Content.Blocks[last].End;
        ApplyTypography(Typography);
    }

    /// <summary>
    /// Re-sets every type-derived measurement on the rendered blocks.
    /// </summary>
    /// <remarks>
    /// Changing the type size is a visual preference, not a change to the book, so it must not
    /// reach the importer, the disk or the offset map. Cost is one pass over the blocks on
    /// screen, with no allocation per run.
    /// </remarks>
    public void ApplyTypography(ReaderTypography? typography)
    {
        var settings = (typography ?? ReaderTypography.Default).Clamped();
        Typography = settings;

        var size = settings.FontSize;

        Flow.FontSize = size;
        Flow.LineHeight = size * settings.LineSpacing;

        foreach (var target in _typography)
        {
            if (target.Paragraph is { } paragraph)
            {
                if (target.HeadingLevel > 0)
                {
                    // Scaled from the reader's own size rather than from the point sizes in
                    // the file, so a book whose H1 is 36 pt does not shout at 14.
                    var headingSize = size * HeadingScale(target.HeadingLevel);
                    paragraph.FontSize = headingSize;
                    paragraph.LineHeight = headingSize * 1.25;
                }
                else if (target.Role == TypographyRole.Quote)
                {
                    paragraph.FontSize = size * 0.94;
                    paragraph.LineHeight = size * 0.94 * settings.LineSpacing;
                }

                paragraph.TextIndent = target.Role == TypographyRole.BookBody ? size * 1.5 : 0;

                paragraph.Margin = target.Role switch
                {
                    TypographyRole.ListItem => new Thickness(
                        (size * 1.6 * (target.ListLevel + 1)) + target.IndentDip, 0, 0, size * 0.4),
                    TypographyRole.Heading => new Thickness(
                        target.IndentDip, size * 1.6, 0, size * 0.7),
                    TypographyRole.Quote => new Thickness(
                        size * 3 + target.IndentDip, size * 0.4, size * 1.5, size * 1.1),
                    TypographyRole.Verse => new Thickness(
                        size * 2 + target.IndentDip, 0, 0, size * 0.9),
                    TypographyRole.BookBody => new Thickness(target.IndentDip, 0, 0, size * 0.3),
                    TypographyRole.Separator => new Thickness(0, size * 1.2, 0, size * 1.2),
                    _ => new Thickness(target.IndentDip, 0, 0, size * 0.85)
                };

                continue;
            }

            if (target.Table is { } table)
            {
                table.Margin = new Thickness(0, size * 0.6, 0, size * 1.1);
                continue;
            }

            if (target.Cell is { } cell)
            {
                cell.Padding = new Thickness(0, size * 0.3, size, size * 0.3);
            }
        }
    }

    private static double HeadingScale(int level) => level switch
    {
        1 => 1.7,
        2 => 1.42,
        3 => 1.22,
        4 => 1.1,
        _ => 1.0
    };

    private void AppendParagraph(BookBlock block)
    {
        var paragraph = new WpfParagraph
        {
            TextAlignment = block.Alignment switch
            {
                TextAlign.Justify => TextAlignment.Justify,
                TextAlign.Center => TextAlignment.Center,
                TextAlign.Right => TextAlignment.Right,
                _ => TextAlignment.Left
            }
        };

        var role = block.Kind switch
        {
            BookBlockKind.Heading => TypographyRole.Heading,
            BookBlockKind.ListItem => TypographyRole.ListItem,
            BookBlockKind.Quote => TypographyRole.Quote,
            BookBlockKind.Verse => TypographyRole.Verse,
            _ when block.Alignment == TextAlign.Justify => TypographyRole.BookBody,
            _ => TypographyRole.Body
        };

        if (block.Kind == BookBlockKind.Heading)
        {
            paragraph.FontWeight = FontWeights.Medium;
        }
        else if (block.Kind == BookBlockKind.Quote)
        {
            paragraph.FontStyle = FontStyles.Italic;
        }
        else if (block.Kind == BookBlockKind.Verse)
        {
            paragraph.TextAlignment = TextAlignment.Left;
        }

        _typography.Add(TypographyTarget.ForParagraph(
            paragraph,
            role,
            block.Kind == BookBlockKind.Heading ? Math.Clamp(block.Level, 1, 6) : 0,
            block.Kind == BookBlockKind.ListItem ? block.Level : 0,
            block.IndentDip));

        AddInlines(paragraph, block);
        Flow.Blocks.Add(paragraph);
    }

    /// <summary>
    /// Splits a block's text at style boundaries and line breaks, one run per piece.
    /// </summary>
    private void AddInlines(WpfParagraph paragraph, BookBlock block)
    {
        var text = block.Text;
        if (text.Length == 0)
        {
            // An empty paragraph still occupies its offset; without a run there would be
            // nothing to anchor to and the spacing would collapse.
            AddRun(paragraph, string.Empty, block.Start, BookRunStyle.None);
            return;
        }

        var boundaries = new SortedSet<int> { 0, text.Length };
        if (block.Spans is { } spans)
        {
            foreach (var span in spans)
            {
                boundaries.Add(Math.Clamp(span.Start, 0, text.Length));
                boundaries.Add(Math.Clamp(span.Start + span.Length, 0, text.Length));
            }
        }

        var edges = boundaries.ToArray();
        for (var index = 0; index + 1 < edges.Length; index++)
        {
            var start = edges[index];
            var end = edges[index + 1];
            if (end <= start)
            {
                continue;
            }

            var style = BookRunStyle.None;
            if (block.Spans is { } covering)
            {
                foreach (var span in covering)
                {
                    if (span.Start <= start && span.Start + span.Length >= end)
                    {
                        style |= span.Style;
                    }
                }
            }

            // A hard break costs one character so the text keeps its shape, and the
            // LineBreak element itself carries no run.
            var cursor = start;
            while (cursor < end)
            {
                var newline = text.IndexOf('\n', cursor, end - cursor);
                var pieceEnd = newline < 0 ? end : newline;
                if (pieceEnd > cursor)
                {
                    AddRun(paragraph, text[cursor..pieceEnd], block.Start + cursor, style);
                }

                if (newline < 0)
                {
                    break;
                }

                paragraph.Inlines.Add(new LineBreak());
                cursor = newline + 1;
            }
        }

        if (paragraph.Inlines.Count == 0)
        {
            AddRun(paragraph, string.Empty, block.Start, BookRunStyle.None);
        }
    }

    private void AppendTable(BookBlock block)
    {
        var table = new Table { CellSpacing = 0 };
        _typography.Add(TypographyTarget.ForTable(table));

        var rows = block.Rows ?? [];
        var columns = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(row => row.Length));
        for (var index = 0; index < columns; index++)
        {
            table.Columns.Add(new TableColumn());
        }

        var group = new TableRowGroup();
        table.RowGroups.Add(group);

        var cellIndex = 0;
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var wpfRow = new WpfTableRow();
            var header = block.HeaderRows is { } headers && rowIndex < headers.Count && headers[rowIndex];

            foreach (var value in row)
            {
                var cell = new WpfTableCell { BorderThickness = new Thickness(0, 0, 0, 1) };
                cell.SetResourceReference(WpfTableCell.BorderBrushProperty, "WlLineSoft");
                _typography.Add(TypographyTarget.ForCell(cell));

                var paragraph = new WpfParagraph { Margin = new Thickness(0) };
                if (header)
                {
                    paragraph.FontWeight = FontWeights.Medium;
                }

                var start = block.CellStarts is { } starts && cellIndex < starts.Length ? starts[cellIndex] : block.Start;
                AddRun(paragraph, value ?? string.Empty, start, BookRunStyle.None);
                cellIndex++;

                cell.Blocks.Add(paragraph);
                wpfRow.Cells.Add(cell);
            }

            group.Rows.Add(wpfRow);
        }

        Flow.Blocks.Add(table);
    }

    /// <summary>
    /// A section break: a small centred ornament, as a printed book sets one.
    /// </summary>
    /// <remarks>
    /// The ornament is a run the offset map does not know about, so it occupies no character
    /// of <see cref="Text"/>; an empty, recorded run beside it keeps the break's own offset.
    /// </remarks>
    private void AppendSeparator(BookBlock block)
    {
        var rule = new WpfParagraph { TextAlignment = TextAlignment.Center };
        _typography.Add(TypographyTarget.ForParagraph(rule, TypographyRole.Separator, 0, 0, 0));

        AddRun(rule, string.Empty, block.Start, BookRunStyle.None);
        var ornament = new Run("⁂");
        ornament.SetResourceReference(TextElement.ForegroundProperty, "WlTextSubtle");
        rule.Inlines.Add(ornament);
        Flow.Blocks.Add(rule);
    }

    /// <summary>Adds one run to a paragraph and records where its text starts.</summary>
    private void AddRun(WpfParagraph paragraph, string value, int start, BookRunStyle style)
    {
        var run = new Run(value);

        if (style != BookRunStyle.None)
        {
            if (style.HasFlag(BookRunStyle.Bold)) run.FontWeight = FontWeights.SemiBold;
            if (style.HasFlag(BookRunStyle.Italic)) run.FontStyle = FontStyles.Italic;
            if (style.HasFlag(BookRunStyle.Underline)) run.TextDecorations = TextDecorations.Underline;
            if (style.HasFlag(BookRunStyle.Strike)) run.TextDecorations = TextDecorations.Strikethrough;

            if (style.HasFlag(BookRunStyle.Muted))
            {
                run.SetResourceReference(TextElement.ForegroundProperty, "WlTextSubtle");
            }
            else if (style.HasFlag(BookRunStyle.Link))
            {
                run.SetResourceReference(TextElement.ForegroundProperty, "WlBrand");
            }
        }

        var span = new Span(run, start, value.Length);
        _spans.Add(span);
        _byRun[run] = span;
        paragraph.Inlines.Add(run);
    }

    // ── Offsets ↔ pointers ───────────────────────────────────────────────────

    /// <summary>The position in the rendered window for a character offset, clamped to the window.</summary>
    public TextPointer PointerAt(int offset)
    {
        if (_spans.Count == 0)
        {
            return Flow.ContentStart;
        }

        offset = Math.Clamp(offset, 0, Length);

        if (offset < _spans[0].Start)
        {
            return _spans[0].Run.ContentStart;
        }

        var index = FindSpan(offset);
        var span = _spans[index];

        if (offset >= span.Start + span.Length)
        {
            // Inside a gap. The next run's first character is where a reader lands.
            if (index + 1 < _spans.Count)
            {
                return _spans[index + 1].Run.ContentStart;
            }

            return span.Run.ContentEnd;
        }

        return span.Run.ContentStart.GetPositionAtOffset(offset - span.Start, LogicalDirection.Forward)
               ?? span.Run.ContentStart;
    }

    /// <summary>The character offset of a position in the rendered document.</summary>
    public int OffsetOf(TextPointer? pointer)
    {
        if (pointer is null || _spans.Count == 0)
        {
            return _spans.Count == 0 ? 0 : WindowStart;
        }

        if (pointer.Parent is Run run && _byRun.TryGetValue(run, out var span))
        {
            var within = run.ContentStart.GetOffsetToPosition(pointer);
            return Math.Clamp(span.Start + within, 0, Length);
        }

        // Between runs — at a paragraph edge, on a table structure element or on an ornament.
        // Walk forward to the next run and report where that begins.
        var cursor = pointer.GetNextInsertionPosition(LogicalDirection.Forward);
        var guard = 0;
        while (cursor is not null && guard++ < 64)
        {
            if (cursor.Parent is Run next && _byRun.TryGetValue(next, out var nextSpan))
            {
                return nextSpan.Start;
            }

            cursor = cursor.GetNextInsertionPosition(LogicalDirection.Forward);
        }

        return Math.Min(Length, WindowEnd);
    }

    /// <summary>
    /// The rendered range covering a stored span, cut to the window, or null when none of it is on screen.
    /// </summary>
    public TextRange? RangeFor(int start, int length)
    {
        if (length <= 0 || _spans.Count == 0)
        {
            return null;
        }

        var from = Math.Max(start, WindowStart);
        var to = Math.Min(start + length, WindowEnd);
        if (to <= from)
        {
            return null;
        }

        var begin = PointerAt(from);
        var end = PointerAt(to);
        return begin.CompareTo(end) < 0 ? new TextRange(begin, end) : null;
    }

    /// <summary>A short excerpt starting at an offset, for bookmark and card previews.</summary>
    public string Preview(int offset, int maxLength = 90)
    {
        if (Length == 0)
        {
            return string.Empty;
        }

        var start = Math.Clamp(offset, 0, Math.Max(0, Length - 1));

        // Start at a word boundary so a preview never opens mid-word.
        while (start > 0 && !char.IsWhiteSpace(Text[start - 1]) && offset - start < 24)
        {
            start--;
        }

        var end = Math.Min(Length, start + maxLength);
        var excerpt = Text[start..end].Replace('\n', ' ').Replace('\t', ' ').Trim();
        excerpt = System.Text.RegularExpressions.Regex.Replace(excerpt, @"\s{2,}", " ");

        return end < Length && excerpt.Length > 0 ? excerpt + "…" : excerpt;
    }

    private int FindSpan(int offset)
    {
        var low = 0;
        var high = _spans.Count - 1;
        var result = 0;

        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (_spans[middle].Start <= offset)
            {
                result = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }

    private sealed record Span(Run Run, int Start, int Length);

    private enum TypographyRole
    {
        Body,
        BookBody,
        ListItem,
        Heading,
        Quote,
        Verse,
        Separator,
        Table,
        TableCell
    }

    /// <summary>One rendered block whose metrics are a function of the reader's type size.</summary>
    private readonly struct TypographyTarget
    {
        private TypographyTarget(
            TypographyRole role,
            WpfParagraph? paragraph,
            Table? table,
            WpfTableCell? cell,
            int headingLevel,
            int listLevel,
            double indentDip)
        {
            Role = role;
            Paragraph = paragraph;
            Table = table;
            Cell = cell;
            HeadingLevel = headingLevel;
            ListLevel = listLevel;
            IndentDip = indentDip;
        }

        public TypographyRole Role { get; }

        public WpfParagraph? Paragraph { get; }

        public Table? Table { get; }

        public WpfTableCell? Cell { get; }

        public int HeadingLevel { get; }

        public int ListLevel { get; }

        public double IndentDip { get; }

        public static TypographyTarget ForParagraph(
            WpfParagraph paragraph, TypographyRole role, int headingLevel, int listLevel, double indentDip) =>
            new(role, paragraph, null, null, headingLevel, listLevel, indentDip);

        public static TypographyTarget ForTable(Table table) =>
            new(TypographyRole.Table, null, table, null, 0, 0, 0);

        public static TypographyTarget ForCell(WpfTableCell cell) =>
            new(TypographyRole.TableCell, null, null, cell, 0, 0, 0);
    }
}
