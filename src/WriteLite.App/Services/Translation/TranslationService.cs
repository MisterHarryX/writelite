using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace WriteLite.Services.Translation;

/// <summary>A finished translation and what was done to protect it.</summary>
/// <param name="Text">The translated text.</param>
/// <param name="ElapsedMs">Wall time, for the status line.</param>
/// <param name="Protected">How many fragments were carried over unchanged or fixed by the glossary.</param>
public sealed record TranslationResult(string Text, long ElapsedMs, int Protected);

/// <summary>
/// The translation pipeline every surface uses: the translator page, the editor and the pen in
/// other applications.
/// </summary>
/// <remarks>
/// <para><b>What a sentence model gets wrong on its own.</b> Measured on the shipped ru↔en models
/// (2026-12-08): links lose their dots and slashes, «ivan.petrov@mail.ru» comes back as words,
/// identifiers like «getUserName()» are split and translated, product names are declined or
/// transliterated, and a «- » or «1. » list marker is read as part of the sentence. Each of those
/// is taken out of the text before the model sees it, replaced by a stand-in the model copies
/// through, and put back afterwards.</para>
///
/// <para><b>Glossary.</b> A term the user fixed is replaced by its translation (or by itself, to
/// keep it) through the same stand-ins, so the model cannot reinterpret it.</para>
///
/// <para><b>Stand-ins.</b> A short all-capital Latin token with a number, which both models copy
/// verbatim in either direction; any that do not come back are restored by appending, so nothing
/// the user wrote is ever silently lost.</para>
/// </remarks>
public sealed class TranslationService : ITextTranslator
{
    private readonly ITextTranslator _translator;

    public TranslationService(ITextTranslator translator, TranslationGlossary glossary)
    {
        _translator = translator ?? throw new ArgumentNullException(nameof(translator));
        Glossary = glossary ?? throw new ArgumentNullException(nameof(glossary));
    }

    public TranslationGlossary Glossary { get; }

    public bool IsAvailable(string from, string to) => _translator.Supports(from, to);

    bool ITextTranslator.Supports(string from, string to) => _translator.Supports(from, to);

    async Task<string> ITextTranslator.TranslateAsync(string text, string from, string to, CancellationToken cancellationToken)
        => (await TranslateAsync(text, from, to, cancellationToken).ConfigureAwait(false)).Text;

    /// <summary>Picks the direction from the text: Latin script means English.</summary>
    public static (string From, string To) DirectionFor(string text)
        => LanguageDetector.IsMostlyLatin(text) ? ("en", "ru") : ("ru", "en");

    public async Task<TranslationResult> TranslateAsync(
        string text,
        string from,
        string to,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(text)) return new TranslationResult(text, 0, 0);

        var glossary = Glossary.For(from, to);
        var output = new StringBuilder(text.Length + 16);
        var protectedCount = 0;

        var lines = text.Split('\n');
        for (var li = 0; li < lines.Length; li++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (li > 0) output.Append('\n');

            var line = lines[li];
            var cr = line.EndsWith('\r');
            if (cr) line = line[..^1];

            if (string.IsNullOrWhiteSpace(line))
            {
                output.Append(line);
            }
            else
            {
                var (prefix, body) = SplitListMarker(line);
                var (prepared, slots) = Protect(body, glossary);
                protectedCount += slots.Count;

                var translated = slots.Count == 0 || !string.IsNullOrWhiteSpace(StripPlaceholders(prepared))
                    ? await _translator.TranslateAsync(prepared, from, to, cancellationToken).ConfigureAwait(false)
                    : prepared;

                var restored = Restore(translated, slots);

                // A list item or a heading without final punctuation comes back with a period
                // the model added; the source had none, so neither does the translation.
                var trimmedBody = body.TrimEnd();
                if (trimmedBody.Length > 0 && !".!?…".Contains(trimmedBody[^1]) && restored.EndsWith('.') && !restored.EndsWith("..", StringComparison.Ordinal))
                {
                    restored = restored[..^1];
                }

                output.Append(prefix).Append(restored);
            }

            if (cr) output.Append('\r');
        }

        return new TranslationResult(output.ToString(), sw.ElapsedMilliseconds, protectedCount);
    }

    // ── list markers ────────────────────────────────────────────────────────

    private static readonly Regex ListMarker = new(
        @"^(?<m>\s*(?:[-–—•*]|\d{1,3}[.)]|[a-zа-я][.)])\s+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static (string Prefix, string Body) SplitListMarker(string line)
    {
        var match = ListMarker.Match(line);
        if (!match.Success) return (string.Empty, line);
        var marker = match.Groups["m"].Value;
        return (marker, line[marker.Length..]);
    }

    // ── protection ──────────────────────────────────────────────────────────

    /// <summary>Fragments copied through untouched, most specific first.</summary>
    private static readonly Regex Untranslatable = new(
        string.Join("|",
            @"(?<url>(?:https?://|www\.)[^\s<>""«»]+[^\s<>""«».,;:!?)\]])",
            @"(?<mail>[\w.+-]+@[\w-]+(?:\.[\w-]+)+)",
            @"(?<path>(?:[A-Za-z]:\\|\\\\)[^\s""«»<>|]+)",
            @"(?<code>`[^`\n]+`)",
            @"(?<call>\b[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*\([^()\n]{0,40}\))",
            @"(?<ident>\b[a-z]+(?:[A-Z][a-z0-9]+)+\b|\b[A-Za-z]+(?:_[A-Za-z0-9]+)+\b)",
            @"(?<tag>[@#][\p{L}\p{N}_]{2,})"),
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal sealed record Slot(string Token, string Value);

    internal static (string Text, List<Slot> Slots) Protect(string text, IReadOnlyList<GlossaryEntry> glossary)
    {
        var slots = new List<Slot>();
        var builder = new StringBuilder(text.Length);
        var last = 0;

        // Technical fragments first, then glossary terms in what is left.
        foreach (Match match in Untranslatable.Matches(text))
        {
            builder.Append(text, last, match.Index - last);
            builder.Append(Stand(slots, match.Value));
            last = match.Index + match.Length;
        }

        builder.Append(text, last, text.Length - last);
        var prepared = builder.ToString();

        foreach (var entry in glossary)
        {
            Regex pattern;

            // The optional short tail admits inflected forms of a Russian term — «заявку»,
            // «заявки» for «заявка» — but only when the term is long enough that three more
            // letters cannot turn it into another word.
            var allowTail = entry.Source.Length >= 5 && entry.Source.Any(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я');
            if (!allowTail)
            {
                pattern = new Regex(
                    @"(?<![\p{L}\p{N}_])" + Regex.Escape(entry.Source) + @"(?![\p{L}\p{N}_])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            else
            {
                var stem = entry.Source.Length > 5 ? entry.Source[..^1] : entry.Source;
                pattern = new Regex(
                    @"(?<![\p{L}\p{N}_])" + Regex.Escape(stem) + @"[\p{L}]{0,3}(?![\p{L}\p{N}_])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }

            prepared = pattern.Replace(prepared, m =>
            {
                var value = entry.KeepAsIs ? m.Value : MatchCase(m.Value, entry.Target);
                return Stand(slots, value);
            });
        }

        return (prepared, slots);
    }

    /// <summary>The stand-in for slot <paramref name="index"/>.</summary>
    internal static string Token(int index) => $"QZ{index + 1}";

    private static string Stand(List<Slot> slots, string value)
    {
        var token = Token(slots.Count);
        slots.Add(new Slot(token, value));
        return token;
    }

    private static readonly Regex PlaceholderPattern = new(@"QZ\d+", RegexOptions.Compiled);

    private static string StripPlaceholders(string text) => PlaceholderPattern.Replace(text, string.Empty)
        .Trim(' ', ',', '.', ';', ':', '-', '—', '!', '?');

    internal static string Restore(string translated, IReadOnlyList<Slot> slots)
    {
        if (slots.Count == 0) return translated;
        var result = translated;
        var missing = new List<string>();

        // Highest number first, so «QZ1» never matches inside «QZ12».
        for (var i = slots.Count - 1; i >= 0; i--)
        {
            var slot = slots[i];
            var pattern = new Regex(@"(?<![A-Za-z])" + slot.Token + @"(?!\d)", RegexOptions.IgnoreCase);
            if (pattern.IsMatch(result))
            {
                result = pattern.Replace(result, slot.Value.Replace("$", "$$"), 1);
            }
            else
            {
                missing.Insert(0, slot.Value);
            }
        }

        // The model dropped a stand-in. Losing the user's link or name silently is the one
        // outcome that is not acceptable, so it is appended where the reader will see it.
        if (missing.Count > 0) result = result.TrimEnd() + " (" + string.Join(", ", missing) + ")";
        return result;
    }

    private static string MatchCase(string source, string target)
    {
        if (target.Length == 0 || source.Length == 0) return target;
        if (char.IsUpper(source[0]) && char.IsLower(target[0]))
        {
            return char.ToUpperInvariant(target[0]) + target[1..];
        }

        return target;
    }
}
