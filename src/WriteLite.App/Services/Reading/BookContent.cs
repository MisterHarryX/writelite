using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WriteLite.Documents;
using WriteLite.Documents.Model;

namespace WriteLite.Services.Reading;

public enum BookBlockKind : byte
{
    Paragraph,
    Heading,
    ListItem,
    Table,
    Separator,

    /// <summary>An epigraph or quotation: set in from both sides and in italics.</summary>
    Quote,

    /// <summary>Verse: line breaks are the poet's, so it is never justified.</summary>
    Verse
}

[Flags]
public enum BookRunStyle : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strike = 8,
    Muted = 16,
    Link = 32
}

/// <summary>A styled stretch inside one block's text.</summary>
public readonly record struct BookSpan(int Start, int Length, BookRunStyle Style);

/// <summary>One paragraph, heading, list item, table or section break of a book.</summary>
public sealed class BookBlock
{
    public BookBlockKind Kind { get; set; }

    /// <summary>Heading level 1–6, or list nesting depth.</summary>
    public int Level { get; set; }

    public TextAlign Alignment { get; set; }

    /// <summary>Indentation authored in the source, in device-independent pixels.</summary>
    public double IndentDip { get; set; }

    /// <summary>The block's characters. A list marker is part of it; hard line breaks are '\n'.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Styled ranges, relative to <see cref="Text"/>. Unstyled text has none.</summary>
    public List<BookSpan>? Spans { get; set; }

    /// <summary>Table cells, row by row. Only for <see cref="BookBlockKind.Table"/>.</summary>
    public List<string[]>? Rows { get; set; }

    public List<bool>? HeaderRows { get; set; }

    /// <summary>Where the block starts in <see cref="BookContent.Text"/>. Set by <see cref="BookContent.Seal"/>.</summary>
    public int Start { get; internal set; }

    /// <summary>Characters the block covers in <see cref="BookContent.Text"/>, separators excluded.</summary>
    public int Length { get; internal set; }

    /// <summary>Offsets of each table cell, for a table. Set by <see cref="BookContent.Seal"/>.</summary>
    public int[]? CellStarts { get; internal set; }

    public int End => Start + Length;
}

/// <summary>
/// A book reduced to what reading needs: blocks of text with a little styling, and nothing of
/// the windowing toolkit.
/// </summary>
/// <remarks>
/// <para><b>Why this exists.</b> The reader used to turn the imported document straight into
/// one WPF <c>FlowDocument</c> holding every paragraph of the book. That made opening a long
/// book slow (hundreds of thousands of WPF objects created on the UI thread) and every change
/// of leading or measure a relayout of the entire book — the lag that made the sliders stutter.
/// This model is built off the UI thread, can be written to a small cache file so the second
/// open of a book skips the importer entirely, and lets the reader render only the page that
/// is on screen.</para>
///
/// <para><b>The text is the coordinate system.</b> <see cref="Text"/> is flattened with exactly
/// the rules the reader has always used — a '\n' between blocks, '\n' or '\t' between table
/// cells — so every stored highlight, bookmark and reading position keeps pointing at the same
/// characters.</para>
/// </remarks>
public sealed class BookContent
{
    /// <summary>Bumped whenever flattening or import clean-up changes, so stale caches are rebuilt.</summary>
    public const int FormatVersion = 2;

    public const string FileExtension = ".wlbook";

    private int[] _blockStarts = [];
    private List<(int Offset, int Level, string Title)>? _headings;

    public string? Title { get; set; }

    public string? Author { get; set; }

    public string? Year { get; set; }

    public List<BookBlock> Blocks { get; } = [];

    /// <summary>The whole book as one string. Every stored coordinate indexes into this.</summary>
    public string Text { get; private set; } = string.Empty;

    /// <summary>Offsets where paragraph-like units begin (each table cell counts as one).</summary>
    public IReadOnlyList<int> BlockStarts => _blockStarts;

    public int Length => Text.Length;

    /// <summary>The book's headings in reading order, for the table of contents and running heads.</summary>
    public IReadOnlyList<(int Offset, int Level, string Title)> Headings => _headings ??= BuildHeadings();

    // ── Flattening ───────────────────────────────────────────────────────────

    /// <summary>Computes <see cref="Text"/> and every offset. Call once the blocks are final.</summary>
    public BookContent Seal()
    {
        var text = new StringBuilder();
        var starts = new List<int>();

        foreach (var block in Blocks)
        {
            if (block.Kind == BookBlockKind.Table)
            {
                var rows = block.Rows ?? [];
                var cells = new List<int>();
                block.Start = starts.Count > 0 ? text.Length + 1 : text.Length;

                foreach (var row in rows)
                {
                    for (var index = 0; index < row.Length; index++)
                    {
                        if (starts.Count > 0)
                        {
                            text.Append(index == 0 ? '\n' : '\t');
                        }

                        starts.Add(text.Length);
                        cells.Add(text.Length);
                        text.Append(row[index] ?? string.Empty);
                    }
                }

                block.CellStarts = [.. cells];
                block.Start = cells.Count > 0 ? cells[0] : text.Length;
                block.Length = text.Length - block.Start;
                continue;
            }

            if (starts.Count > 0)
            {
                text.Append('\n');
            }

            block.Start = text.Length;
            starts.Add(text.Length);
            text.Append(block.Text);
            block.Length = block.Text.Length;
        }

        Text = text.ToString();
        _blockStarts = [.. starts];
        _headings = null;
        return this;
    }

    /// <summary>The index of the block containing (or nearest after) an offset.</summary>
    public int BlockIndexAt(int offset)
    {
        var low = 0;
        var high = Blocks.Count - 1;
        var result = 0;

        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (Blocks[middle].Start <= offset)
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

    private List<(int Offset, int Level, string Title)> BuildHeadings()
    {
        var list = new List<(int, int, string)>();
        foreach (var block in Blocks)
        {
            if (block.Kind != BookBlockKind.Heading)
            {
                continue;
            }

            var title = Regex.Replace(block.Text.Replace('\n', ' '), @"\s{2,}", " ").Trim();
            if (title.Length == 0)
            {
                continue;
            }

            if (title.Length > 80)
            {
                title = title[..80] + "…";
            }

            list.Add((block.Start, Math.Max(1, block.Level), title));
        }

        return list;
    }

    // ── From an imported document ────────────────────────────────────────────

    /// <summary>
    /// Converts an imported document. Safe to call off the UI thread.
    /// </summary>
    /// <remarks>
    /// A PDF arrives as pages, and a page boundary is not a break in the text: it falls in the
    /// middle of sentences, and every page repeats the same running title and a page number.
    /// Shown as they were, those became a rule across the page mid-sentence and a stray line of
    /// header text — so for a PDF the boundaries are dropped, a paragraph the page cut in two is
    /// joined back together, and lines that repeat at the top or bottom of most pages are removed.
    /// </remarks>
    public static BookContent FromDocument(WlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var content = new BookContent
        {
            Title = document.Metadata.Title,
            Author = document.Metadata.Author
        };

        var isPdf = document.Metadata.SourceFormat == DocumentFormat.Pdf;
        var numbering = new Dictionary<int, int>();

        if (isPdf)
        {
            foreach (var page in PdfPages(document))
            {
                AppendPdfPage(content.Blocks, page, numbering);
            }
        }
        else
        {
            foreach (var block in document.Blocks)
            {
                switch (block)
                {
                    case DocumentParagraph paragraph:
                        content.Blocks.Add(FromParagraph(paragraph, numbering));
                        break;

                    case DocumentTable table:
                        content.Blocks.Add(FromTable(table));
                        numbering.Clear();
                        break;

                    case PageBreak:
                        content.Blocks.Add(new BookBlock { Kind = BookBlockKind.Separator });
                        numbering.Clear();
                        break;
                }
            }
        }

        return content.Seal();
    }

    private static BookBlock FromParagraph(DocumentParagraph source, Dictionary<int, int> numbering)
    {
        var block = new BookBlock
        {
            Kind = BookBlockKind.Paragraph,
            Alignment = source.Format.Alignment,
            IndentDip = source.Format.IndentLeftPt > 0 ? source.Format.IndentLeftPt * 96 / 72 : 0
        };

        if (source.IsHeading)
        {
            block.Kind = BookBlockKind.Heading;
            block.Level = Math.Clamp(source.OutlineLevel ?? 1, 1, 6);
            numbering.Clear();
        }

        var text = new StringBuilder();
        var spans = new List<BookSpan>();

        if (source.List is { } list)
        {
            if (block.Kind != BookBlockKind.Heading)
            {
                block.Kind = BookBlockKind.ListItem;
            }

            block.Level = block.Kind == BookBlockKind.Heading ? block.Level : list.Level;
            var marker = list.Kind == ListKind.Numbered ? $"{Next(numbering, list.Level)}. " : "• ";
            spans.Add(new BookSpan(0, marker.Length, BookRunStyle.Muted));
            text.Append(marker);
        }
        else
        {
            numbering.Clear();
        }

        foreach (var inline in source.Inlines)
        {
            switch (inline)
            {
                case TextRun run when run.Text.Length > 0:
                    var style = StyleOf(run.Format);
                    if (style != BookRunStyle.None)
                    {
                        spans.Add(new BookSpan(text.Length, run.Text.Length, style));
                    }

                    text.Append(run.Text);
                    break;

                case HyperlinkRun link when link.Text.Length > 0:
                    spans.Add(new BookSpan(text.Length, link.Text.Length, BookRunStyle.Link));
                    text.Append(link.Text);
                    break;

                case LineBreakRun:
                    text.Append('\n');
                    break;

                case ImageRun image when !string.IsNullOrWhiteSpace(image.Description):
                    spans.Add(new BookSpan(text.Length, image.Description!.Length, BookRunStyle.Muted));
                    text.Append(image.Description);
                    break;
            }
        }

        block.Text = text.ToString();
        block.Spans = spans.Count > 0 ? spans : null;
        return block;
    }

    private static BookBlock FromTable(DocumentTable table)
    {
        var rows = new List<string[]>();
        var headers = new List<bool>();

        foreach (var row in table.Rows)
        {
            rows.Add([.. row.Cells.Select(cell => cell.ToPlainText())]);
            headers.Add(row.IsHeader);
        }

        return new BookBlock { Kind = BookBlockKind.Table, Rows = rows, HeaderRows = headers };
    }

    private static BookRunStyle StyleOf(RunFormatting format)
    {
        var style = BookRunStyle.None;
        if (format.Bold) style |= BookRunStyle.Bold;
        if (format.Italic) style |= BookRunStyle.Italic;
        if (format.Underline) style |= BookRunStyle.Underline;
        if (format.Strikethrough) style |= BookRunStyle.Strike;
        return style;
    }

    private static int Next(Dictionary<int, int> numbering, int level)
    {
        numbering.TryGetValue(level, out var current);
        numbering[level] = current + 1;

        foreach (var deeper in numbering.Keys.Where(key => key > level).ToList())
        {
            numbering.Remove(deeper);
        }

        return current + 1;
    }

    // ── PDF clean-up ─────────────────────────────────────────────────────────

    private static readonly Regex PageNumberLine = new(
        @"^[\s\-–—.·•\[\(]*(?:\d{1,4}|[IVXLCDMivxlcdm]{1,7})[\s\-–—.·•\]\)]*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Digits = new(@"\d+", RegexOptions.CultureInvariant);

    private static List<List<BlockElement>> PdfPages(WlDocument document)
    {
        var pages = new List<List<BlockElement>> { new() };
        foreach (var block in document.Blocks)
        {
            if (block is PageBreak)
            {
                pages.Add([]);
                continue;
            }

            pages[^1].Add(block);
        }

        StripRunningLines(pages);
        return pages;
    }

    /// <summary>
    /// Removes page numbers and the running title a printed book repeats on every page.
    /// </summary>
    /// <remarks>
    /// Only the first two and last two short lines of a page are candidates, and a line is
    /// removed only when the same text (digits ignored) sits in that position on a quarter of
    /// the pages or more — a sentence that merely happens to open two pages is not a header.
    /// </remarks>
    private static void StripRunningLines(List<List<BlockElement>> pages)
    {
        static string? Key(BlockElement block) =>
            block is DocumentParagraph paragraph && paragraph.ToPlainText().Trim() is { Length: > 0 and <= 120 } text
                ? Digits.Replace(text.ToLowerInvariant(), "#")
                : null;

        static IEnumerable<int> EdgeIndexes(List<BlockElement> page)
        {
            var count = page.Count;
            var indexes = new SortedSet<int>();
            for (var i = 0; i < Math.Min(2, count); i++) indexes.Add(i);
            for (var i = Math.Max(0, count - 2); i < count; i++) indexes.Add(i);
            return indexes;
        }

        var counts = new Dictionary<string, int>();
        foreach (var page in pages)
        {
            foreach (var key in EdgeIndexes(page).Select(index => Key(page[index])).OfType<string>().Distinct())
            {
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        var threshold = Math.Max(3, (int)Math.Ceiling(pages.Count * 0.25));

        foreach (var page in pages)
        {
            foreach (var index in EdgeIndexes(page).Reverse().ToList())
            {
                if (index >= page.Count || page[index] is not DocumentParagraph paragraph)
                {
                    continue;
                }

                var text = paragraph.ToPlainText().Trim();
                var key = Key(paragraph);
                var running = key is not null && pages.Count >= 3 && counts.GetValueOrDefault(key) >= threshold;
                if (running || (pages.Count > 1 && PageNumberLine.IsMatch(text)))
                {
                    page.RemoveAt(index);
                }
            }
        }
    }

    private static void AppendPdfPage(List<BookBlock> target, List<BlockElement> page, Dictionary<int, int> numbering)
    {
        var first = true;
        foreach (var element in page)
        {
            switch (element)
            {
                case DocumentParagraph paragraph:
                    var block = FromParagraph(paragraph, numbering);
                    if (block.Text.Trim().Length == 0)
                    {
                        // Empty lines left by the page layout carry nothing for a reader.
                        continue;
                    }

                    if (first && target.Count > 0 && target[^1] is { } previous && ContinuesAcrossPage(previous, block))
                    {
                        Join(previous, block);
                    }
                    else
                    {
                        target.Add(block);
                    }

                    break;

                case DocumentTable table:
                    target.Add(FromTable(table));
                    numbering.Clear();
                    break;
            }

            first = false;
        }
    }

    /// <summary>True when the first paragraph of a page is the rest of the last one of the previous page.</summary>
    private static bool ContinuesAcrossPage(BookBlock previous, BookBlock next)
    {
        if (previous.Kind is not (BookBlockKind.Paragraph or BookBlockKind.ListItem)
            || next.Kind != BookBlockKind.Paragraph)
        {
            return false;
        }

        var tail = previous.Text.TrimEnd();
        var head = next.Text.TrimStart();
        if (tail.Length == 0 || head.Length == 0)
        {
            return false;
        }

        var last = tail[^1];
        var firstChar = head[0];

        // A sentence that ended cleanly is a real paragraph end, unless what follows plainly
        // continues it in lower case.
        if (last is '.' or '!' or '?' or '…' or '»' or '"' or ')' or ':')
        {
            return char.IsLower(firstChar) && last is not ('.' or '!' or '?' or '…');
        }

        return char.IsLower(firstChar)
               || char.IsDigit(firstChar)
               || firstChar is ',' or ';' or '—' or '–' or ')' or '»'
               || char.IsLetter(last)
               || last is ',' or ';' or '-' or '—' or '–' or '­';
    }

    private static void Join(BookBlock previous, BookBlock next)
    {
        var tail = previous.Text.TrimEnd();
        var trimmedRight = previous.Text.Length - tail.Length;
        var head = next.Text.TrimStart();
        var trimmedLeft = next.Text.Length - head.Length;

        string glue;
        if (tail.Length > 1 && (tail[^1] == '-' || tail[^1] == '­') && char.IsLetter(tail[^2])
            && head.Length > 0 && char.IsLower(head[0]))
        {
            // A word hyphenated across the page: "государ-" + "ство".
            tail = tail[..^1];
            glue = string.Empty;
        }
        else
        {
            glue = " ";
        }

        var offset = tail.Length + glue.Length;
        var spans = previous.Spans?
            .Where(span => span.Start < tail.Length)
            .Select(span => span with { Length = Math.Min(span.Length, tail.Length - span.Start) })
            .ToList() ?? [];

        if (next.Spans is { } nextSpans)
        {
            foreach (var span in nextSpans)
            {
                var start = span.Start - trimmedLeft;
                if (start + span.Length <= 0)
                {
                    continue;
                }

                spans.Add(new BookSpan(offset + Math.Max(0, start), span.Length + Math.Min(0, start), span.Style));
            }
        }

        _ = trimmedRight;
        previous.Text = tail + glue + head;
        previous.Spans = spans.Count > 0 ? spans : null;
    }

    // ── Files ────────────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Reads a book file (gzip-compressed JSON). Returns null when it is not one.</summary>
    public static BookContent? ReadFile(string path, out BookFileStamp stamp)
    {
        stamp = default;
        try
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            var dto = JsonSerializer.Deserialize<BookFileDto>(gzip, JsonOptions);
            if (dto?.Blocks is null)
            {
                return null;
            }

            stamp = new BookFileStamp(dto.Version, dto.SourceLength, dto.SourceTicks);
            return FromDto(dto);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or JsonException or InvalidDataException or NotSupportedException)
        {
            CompatibilityLogger.Technical("book-file-read-failed", exception);
            return null;
        }
    }

    public static BookContent? ReadFile(string path) => ReadFile(path, out _);

    /// <summary>Writes a book file atomically. Failure is logged and otherwise ignored: it is a cache.</summary>
    public void WriteFile(string path, long sourceLength = 0, long sourceTicks = 0)
    {
        var temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = File.Create(temporary))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            {
                JsonSerializer.Serialize(gzip, ToDto(sourceLength, sourceTicks), JsonOptions);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            CompatibilityLogger.Technical("book-file-write-failed", exception);
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private BookFileDto ToDto(long sourceLength, long sourceTicks) => new()
    {
        Version = FormatVersion,
        Title = Title,
        Author = Author,
        Year = Year,
        SourceLength = sourceLength,
        SourceTicks = sourceTicks,
        Blocks = [.. Blocks.Select(block => new BookBlockDto
        {
            Kind = KindCode(block.Kind),
            Level = block.Level,
            Align = block.Alignment switch
            {
                TextAlign.Center => "c",
                TextAlign.Right => "r",
                TextAlign.Justify => "j",
                _ => null
            },
            Indent = block.IndentDip,
            Text = block.Kind == BookBlockKind.Table ? null : block.Text,
            Spans = block.Spans?.Select(span => new[] { span.Start, span.Length, (int)span.Style }).ToList(),
            Rows = block.Rows,
            HeaderRows = block.HeaderRows?.Any(header => header) == true ? block.HeaderRows : null
        })]
    };

    private static BookContent FromDto(BookFileDto dto)
    {
        var content = new BookContent { Title = dto.Title, Author = dto.Author, Year = dto.Year };
        foreach (var item in dto.Blocks!)
        {
            if (item is null)
            {
                continue;
            }

            var block = new BookBlock
            {
                Kind = KindFromCode(item.Kind),
                Level = item.Level,
                Alignment = item.Align switch
                {
                    "c" => TextAlign.Center,
                    "r" => TextAlign.Right,
                    "j" => TextAlign.Justify,
                    _ => TextAlign.Left
                },
                IndentDip = item.Indent,
                Text = item.Text ?? string.Empty,
                Rows = item.Rows,
                HeaderRows = item.HeaderRows
            };

            if (item.Spans is { Count: > 0 } spans)
            {
                block.Spans = [];
                foreach (var span in spans)
                {
                    if (span is not { Length: 3 })
                    {
                        continue;
                    }

                    var start = Math.Clamp(span[0], 0, block.Text.Length);
                    var length = Math.Clamp(span[1], 0, block.Text.Length - start);
                    if (length > 0)
                    {
                        block.Spans.Add(new BookSpan(start, length, (BookRunStyle)span[2]));
                    }
                }
            }

            if (block.Kind == BookBlockKind.Table && (block.Rows is null || block.Rows.Count == 0))
            {
                continue;
            }

            content.Blocks.Add(block);
        }

        return content.Seal();
    }

    private static string KindCode(BookBlockKind kind) => kind switch
    {
        BookBlockKind.Heading => "h",
        BookBlockKind.ListItem => "li",
        BookBlockKind.Table => "tbl",
        BookBlockKind.Separator => "sep",
        BookBlockKind.Quote => "q",
        BookBlockKind.Verse => "v",
        _ => "p"
    };

    private static BookBlockKind KindFromCode(string? code) => code switch
    {
        "h" => BookBlockKind.Heading,
        "li" => BookBlockKind.ListItem,
        "tbl" => BookBlockKind.Table,
        "sep" => BookBlockKind.Separator,
        "q" => BookBlockKind.Quote,
        "v" => BookBlockKind.Verse,
        _ => BookBlockKind.Paragraph
    };

    private sealed class BookFileDto
    {
        [JsonPropertyName("v")] public int Version { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("author")] public string? Author { get; set; }
        [JsonPropertyName("year")] public string? Year { get; set; }
        [JsonPropertyName("srcLen")] public long SourceLength { get; set; }
        [JsonPropertyName("srcTicks")] public long SourceTicks { get; set; }
        [JsonPropertyName("blocks")] public List<BookBlockDto?>? Blocks { get; set; }
    }

    private sealed class BookBlockDto
    {
        [JsonPropertyName("k")] public string? Kind { get; set; }
        [JsonPropertyName("l")] public int Level { get; set; }
        [JsonPropertyName("a")] public string? Align { get; set; }
        [JsonPropertyName("in")] public double Indent { get; set; }
        [JsonPropertyName("t")] public string? Text { get; set; }
        [JsonPropertyName("s")] public List<int[]>? Spans { get; set; }
        [JsonPropertyName("rows")] public List<string[]>? Rows { get; set; }
        [JsonPropertyName("hr")] public List<bool>? HeaderRows { get; set; }
    }
}

/// <summary>What a cached book file says about the source it was made from.</summary>
public readonly record struct BookFileStamp(int Version, long SourceLength, long SourceTicks);

/// <summary>
/// Loads a book for reading: from the bundled file, from the cache, or by importing the source.
/// </summary>
public static class BookLoader
{
    private static readonly DocumentSerializer Serializer = new();

    /// <summary>Where converted books are kept between sessions.</summary>
    public static string CacheRoot { get; set; } = Path.Combine(Storage.WriteLiteDataPaths.ReadingRoot, "cache");

    /// <summary>
    /// Returns the book behind <paramref name="sourcePath"/>. Runs on a worker thread.
    /// </summary>
    /// <remarks>
    /// The first open of a PDF is the importer's work and takes what it takes. Every open after
    /// that reads the converted book from the cache — one small compressed file — which is what
    /// makes a 700-page book open in a fraction of a second the second time.
    /// </remarks>
    public static async Task<(BookContent Content, string? Title)> LoadAsync(
        string sourcePath,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        if (string.Equals(Path.GetExtension(sourcePath), BookContent.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            var bundled = BookContent.ReadFile(sourcePath)
                          ?? throw new DocumentFormatException("wlbook-unreadable", "Не удалось прочитать файл книги.");
            return (bundled, bundled.Title);
        }

        var info = new FileInfo(sourcePath);
        var cachePath = CachePath(cacheKey);

        if (File.Exists(cachePath)
            && BookContent.ReadFile(cachePath, out var stamp) is { } cached
            && stamp.Version == BookContent.FormatVersion
            && stamp.SourceLength == info.Length
            && stamp.SourceTicks == info.LastWriteTimeUtc.Ticks)
        {
            return (cached, cached.Title);
        }

        var imported = await Serializer.LoadAsync(sourcePath, cancellationToken: cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var content = BookContent.FromDocument(imported.Document);
        content.WriteFile(cachePath, info.Length, info.LastWriteTimeUtc.Ticks);
        return (content, imported.Document.Metadata.Title);
    }

    public static string CachePath(string cacheKey)
    {
        var safe = string.Concat((cacheKey ?? "book").Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        return Path.Combine(CacheRoot, safe + BookContent.FileExtension);
    }
}
