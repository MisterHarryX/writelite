namespace WriteLite.Services.Personal;

/// <summary>
/// Where a Tab completion may be offered: only where the user is writing new text.
/// </summary>
/// <remarks>
/// <para>Prediction reads the text before the caret, so on its own it cannot tell a word being
/// typed from a word being edited. Clicking into «ссмысле» to fix the extra letter left «сс»
/// before the caret, and the chip offered to complete it to «смысле» — completing a word that
/// was already written, right in front of the text it would duplicate.</para>
///
/// <para>The rule: the rest of the line after the caret must be empty (whitespace only). That
/// keeps prediction at the end of a message, the end of a paragraph, or the end of a line in a
/// longer text, and never inside a word or a sentence that already goes on.</para>
/// </remarks>
public static class PredictionPlacement
{
    /// <summary>True when nothing but whitespace follows <paramref name="caret"/> on its line.</summary>
    public static bool IsAtEndOfWrittenText(string text, int caret)
    {
        if (caret < 0 || caret > text.Length) return false;
        for (var i = caret; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\n' or '\r' or '\u2028' or '\u2029') return true;
            if (!char.IsWhiteSpace(c) && c != '\uFFFC') return false;
        }

        return true;
    }

    /// <summary>The same test for text known to start at the caret (the editor's paragraph tail).</summary>
    public static bool IsEmptyTail(string textAfterCaret) => IsAtEndOfWrittenText(textAfterCaret, 0);
}
