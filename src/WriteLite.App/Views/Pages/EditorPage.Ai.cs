using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using WriteLite.Controls;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.Ai;
using WriteLite.Services.Documents;
using WriteLite.Services.Lexical;
using MessageBox = System.Windows.MessageBox;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
// WinForms is enabled in this project and ships same-named menu and font types;
// the WPF ones are always what a FlowDocument surface means.
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;
using FontStyle = System.Windows.FontStyle;

namespace WriteLite.Views.Pages;

/// <summary>
/// The AI context menu and the navigable word panel.
/// </summary>
/// <remarks>
/// Two guarantees hold across everything here.
///
/// <em>Nothing leaves the machine.</em> Rewriting goes to the loopback model the
/// product already ships; lookups go to dictionary packs on disk. There is no code
/// path from this file to a network.
///
/// <em>Nothing is replaced without being seen.</em> Every AI result goes through
/// <see cref="AiPreviewWindow"/>, and the only way text reaches the document is an
/// outcome the user chose there. A cancelled operation leaves the document byte-for-byte
/// as it was.
/// </remarks>
public partial class EditorPage
{
    /// <summary>Trail length for word navigation. Long enough to retrace, short enough to stay a line.</summary>
    private const int MaxWordHistory = 30;

    private readonly List<WordVisit> _wordHistory = [];

    private IEditorAiService? _editorAi;
    private WriteLite.Services.Translation.TranslationService? _translation;
    private TextActionService? _textActions;

    /// <summary>Raised with the selected text when the user opens it in the translator page.</summary>
    public event Action<string>? OpenInTranslatorRequested;

    /// <summary>
    /// Wires the offline translator. Translation then runs on it rather than on the local
    /// language model — faster, better, and available even with WriteAI switched off.
    /// </summary>
    public void BindTranslation(WriteLite.Services.Translation.TranslationService translation)
        => _translation = translation;

    /// <summary>Inserts text at the caret (or over the selection), as one undoable edit.</summary>
    public void InsertTranslatedText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Editor.Focus();
        Editor.Selection.Text = text;
        Editor.CaretPosition = Editor.Selection.End;
    }
    private LexicalLookupService? _lexical;
    private CancellationTokenSource? _lookupCancellation;

    /// <summary>Wires the local model and the dictionary packs once the shell has them.</summary>
    public void BindAi(IEditorAiService? editorAi, LexicalLookupService? lexical)
    {
        _editorAi = editorAi;
        _lexical = lexical;
    }

    /// <summary>
    /// Wires the AI corrector shared with notes: «Узнать главное», «Объясни простыми
    /// словами», «Сократить», «Удлинить», «Переписать», «Исправить ошибки».
    /// </summary>
    /// <remarks>
    /// These work on the selection or, with nothing selected, on the whole document, and
    /// write back paragraph by paragraph so a heading stays a heading. The remaining
    /// rewrites — formal, casual, translate, a custom instruction — keep their
    /// selection-only path.
    /// </remarks>
    public void BindTextActions(TextActionService? textActions) => _textActions = textActions;

    /// <summary>
    /// Wires the application's checking stack into the editor's own analysis loop.
    /// </summary>
    /// <remarks>
    /// <para>Without this the editor checked documents with a private, deliberately minimal
    /// analyzer while the full stack — the form index, the language engine, the user
    /// dictionary and the ignore list, the punctuation model and WriteAI — existed a few
    /// metres away in the same process, wired only to the system-wide field monitor. The
    /// system tray watched other applications' text boxes with everything WriteLite has; the
    /// product's own editor watched with a fraction of it, and said «ЛОКАЛЬНАЯ ПРОВЕРКА»
    /// either way, because that label is a constant and not a report about a backend.</para>
    ///
    /// <para>Passing null restores the fallback, which is what an unbound host gets.</para>
    /// </remarks>
    /// <param name="fastAnalyzer">
    /// The native deterministic lane — rules and spelling only. Published first, on its own
    /// timescale, so the sidebar does not wait for the language engine or the model. Null
    /// leaves the editor single-lane, which is what it was before.
    /// </param>
    public void BindAnalyzer(ITextAnalyzer? analyzer, ITextAnalyzer? fastAnalyzer = null)
    {
        _analyzer = analyzer;
        _fastAnalyzer = fastAnalyzer;
        CompatibilityLogger.Technical(
            "editor-analyzer-bound",
            $"analyzer={analyzer?.GetType().Name ?? "none"} fast={fastAnalyzer?.GetType().Name ?? "none"} "
            + $"staged={(analyzer is IStagedTextAnalyzer ? 1 : 0)}");

        // What is on screen was checked by whatever was bound before. Re-check it against
        // the stack that is bound now, or the document open at startup keeps the fallback's
        // answer until the next keystroke.
        if (analyzer is not null)
        {
            _lastAnalyzedText = string.Empty;
            _lastAnalyzedIssues = [];
            _ = ScheduleAnalysisAsync(WriteLiteDefaults.Debounce.EditorPostRewriteRescanDelay);
        }
    }

    // ── Context menu ─────────────────────────────────────────────────────────

    private void Editor_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Right-clicking inside a selection must not collapse it: the selection is
        // what the menu is about to act on.
        var position = Editor.GetPositionFromPoint(e.GetPosition(Editor), snapToText: true);
        if (position is null)
        {
            Editor.ContextMenu = BuildContextMenu();
            return;
        }

        var selection = Editor.Selection;
        if (!selection.IsEmpty
            && position.CompareTo(selection.Start) >= 0
            && position.CompareTo(selection.End) <= 0)
        {
            Editor.ContextMenu = BuildContextMenu();
            return;
        }

        // Otherwise select the word under the cursor, so "Синонимы" has a subject
        // without the user having to select first.
        Editor.CaretPosition = position;
        SelectWordAt(position);
        Editor.ContextMenu = BuildContextMenu();
    }

    private void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // Keyboard invocation has no preview mouse event. Mouse invocation already
        // installed the menu before WPF chose which popup to open.
        Editor.ContextMenu ??= BuildContextMenu();
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu { Style = TryFindResource("WlContextMenu") as Style };
        var selection = Editor.Selection.Text;
        var hasSelection = !string.IsNullOrWhiteSpace(selection);

        // Enabled without a selection too: the corrector's actions then apply to the
        // whole document, and the selection-only rewrites below are disabled individually.
        var ai = new MenuItem
        {
            Header = "WriteLite AI",
            Style = TryFindResource("WlMenuItem") as Style
        };

        // The word the selection is about, with the punctuation a double-click drags
        // along stripped off. Before this, «слова.» failed an all-letters test and the
        // lookup entries were simply absent from the menu.
        var word = WordNavigation.Normalize(selection);

        if (word is not null)
        {
            ai.Items.Add(MenuAction(string.Format(Strings.EditorAi_WordMeaning, word), () => ShowWordPanelAsync(word)));
            ai.Items.Add(Separator());
        }

        ai.Items.Add(new MenuItem
        {
            Header = hasSelection ? Strings.AiAction_ScopeSelection : Strings.AiAction_ScopeDocument,
            IsEnabled = false,
            Style = TryFindResource("WlMenuItem") as Style
        });

        foreach (var operation in AiActionRunner.CoreActions)
        {
            if (operation is RewriteOperation.Shorten or RewriteOperation.Grammar)
            {
                ai.Items.Add(Separator());
            }

            var captured = operation;
            ai.Items.Add(MenuAction(AiActionRunner.Label(operation), () => RunRewriteAsync(captured)));
        }

        ai.Items.Add(Separator());
        ai.Items.Add(SelectionAction(Strings.EditorAi_ImproveStyle, RewriteOperation.ImproveStyle, hasSelection));
        ai.Items.Add(SelectionAction(Strings.EditorAi_MakeFormal, RewriteOperation.Formal, hasSelection));
        ai.Items.Add(SelectionAction(Strings.EditorAi_MakeCasual, RewriteOperation.Casual, hasSelection));
        ai.Items.Add(SelectionAction(Strings.EditorAi_Simplify, RewriteOperation.Simplify, hasSelection));
        var translateHeader = hasSelection && WriteLite.Services.Translation.LanguageDetector.IsMostlyLatin(Editor.Selection.Text)
            ? "Перевести на русский"
            : Strings.EditorAi_TranslateToEnglish;
        ai.Items.Add(SelectionAction(translateHeader, RewriteOperation.Translate, hasSelection));
        var openInTranslator = MenuAction("Открыть в переводчике", () =>
        {
            OpenInTranslatorRequested?.Invoke(Editor.Selection.Text);
            return Task.CompletedTask;
        });
        openInTranslator.IsEnabled = hasSelection;
        ai.Items.Add(openInTranslator);
        ai.Items.Add(Separator());
        ai.Items.Add(SelectionAction(Strings.EditorAi_CustomInstructionEllipsis, RewriteOperation.Custom, hasSelection));

        menu.Items.Add(ai);
        menu.Items.Add(Separator());

        // Top level, not inside the AI submenu: a dictionary lookup is not an AI
        // operation, and burying it two levels down is part of why the flow was never
        // found. The word is already normalised, so nothing has to be retyped.
        if (word is not null)
        {
            menu.Items.Add(MenuAction(string.Format(Strings.EditorAi_OpenInDictionary, word), () =>
            {
                WordNavigationRequested?.Invoke(word);
                return Task.CompletedTask;
            }));

            menu.Items.Add(Separator());
        }

        menu.Items.Add(CommandItem(Strings.EditorAi_Cut, ApplicationCommands.Cut));
        menu.Items.Add(CommandItem(Strings.EditorAi_Copy, ApplicationCommands.Copy));
        menu.Items.Add(CommandItem(Strings.EditorAi_Paste, ApplicationCommands.Paste));
        menu.Items.Add(Separator());
        menu.Items.Add(CommandItem(Strings.EditorAi_SelectAll, ApplicationCommands.SelectAll));

        return menu;
    }

    private MenuItem SelectionAction(string header, RewriteOperation operation, bool hasSelection)
    {
        var item = MenuAction(header, () => RunRewriteAsync(operation));
        item.IsEnabled = hasSelection;
        return item;
    }

    /// <summary>The toolbar's AI button: the corrector's actions, on the selection or the whole document.</summary>
    private void AiMenu_Click(object sender, RoutedEventArgs e)
    {
        var hasSelection = !string.IsNullOrWhiteSpace(Editor.Selection.Text);
        var menu = AiActionRunner.BuildMenu(
            this,
            hasSelection ? Strings.AiAction_ScopeSelection : Strings.AiAction_ScopeDocument,
            operation => _ = RunRewriteAsync(operation));

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private MenuItem MenuAction(string header, Func<Task> action)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = TryFindResource("WlMenuItem") as Style
        };

        item.Click += async (_, _) => await action();
        return item;
    }

    private MenuItem CommandItem(string header, RoutedUICommand command)
    {
        var item = new MenuItem
        {
            Header = header,
            Command = command,
            CommandTarget = Editor,
            Style = TryFindResource("WlMenuItem") as Style
        };

        return item;
    }

    private Separator Separator() => new() { Style = TryFindResource("WlMenuSeparator") as Style };

    /// <summary>
    /// Double-clicking a word fills the dictionary panel with it.
    /// </summary>
    /// <remarks>
    /// This is the gesture people already use, and until now it did nothing here: the
    /// panel could only be filled from a context-menu entry that itself rejected any
    /// selection carrying punctuation. The panel is only filled when it is already the
    /// visible tab — a double click in the middle of writing must not yank the side
    /// panel away from the issue list the writer was working through.
    /// </remarks>
    private void Editor_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_lexical is null || TabWord.IsChecked != true)
        {
            return;
        }

        if (WordNavigation.Normalize(Editor.Selection.Text) is { } word)
        {
            _ = LookupWordAsync(word, LexicalLanguage.Unknown, recordHistory: true);
        }
    }

    // ── Rewriting ────────────────────────────────────────────────────────────

    private void QuickAi_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<RewriteOperation>(tag, out var operation))
        {
            _ = RunRewriteAsync(operation);
        }
    }

    /// <summary>
    /// Runs one AI operation on the selection, previews it, and applies only what the user accepts.
    /// </summary>
    private async Task RunRewriteAsync(RewriteOperation operation)
    {
        if (_textActions is not null && AiActionRunner.CoreActions.Contains(operation))
        {
            RunTextAction(operation);
            return;
        }

        var offlineTranslation = operation == RewriteOperation.Translate && _translation is not null;
        if (_editorAi is null && !offlineTranslation)
        {
            ShowError(Strings.EditorAi_Unavailable, Strings.EditorAi_UnavailableHint);
            return;
        }

        var selection = Editor.Selection;
        var text = selection.Text;

        if (string.IsNullOrWhiteSpace(text))
        {
            ShowError(Strings.EditorAi_NothingToProcess, Strings.EditorAi_SelectSomething);
            return;
        }

        string? instruction = null;
        if (operation == RewriteOperation.Custom)
        {
            instruction = PromptForInstruction();
            if (string.IsNullOrWhiteSpace(instruction))
            {
                return;
            }
        }

        // Captured before the dialog opens: the pointers must describe the document
        // as it was when the user asked, and the selection can be lost to focus.
        var start = selection.Start;
        var end = selection.End;
        var request = new RewriteRequest(
            operation,
            text,
            ReadContext(start, before: true),
            ReadContext(end, before: false),
            instruction);

        Func<CancellationToken, Task<RewriteResult>> run = offlineTranslation
            ? async token =>
            {
                var (from, to) = WriteLite.Services.Translation.TranslationService.DirectionFor(text);
                if (_translation!.IsAvailable(from, to))
                {
                    var translated = await _translation.TranslateAsync(text, from, to, token);
                    return new RewriteResult(text, translated.Text, operation, "writelite-translate");
                }

                if (_editorAi is null) throw new InvalidOperationException("Файлы модели перевода не найдены.");
                return await _editorAi.RewriteAsync(request, token);
            }
            : token => _editorAi!.RewriteAsync(request, token);

        var preview = new AiPreviewWindow(
            OperationLabel(operation, instruction),
            run)
        {
            Owner = Window.GetWindow(this)
        };

        var accepted = preview.ShowDialog() == true;

        // Cancelling — by button, by Escape, or by closing the window — leaves the
        // document untouched. This is the guarantee, expressed as an early return.
        if (!accepted || preview.AcceptedText is not { Length: > 0 } replacement)
        {
            return;
        }

        ApplyRewrite(start, end, replacement, preview.Outcome);
    }

    /// <summary>
    /// Runs one of the corrector's actions on the selection, or on the whole document when
    /// nothing is selected, and writes back only what the user accepted.
    /// </summary>
    private void RunTextAction(RewriteOperation operation)
    {
        var document = Editor.Document;
        var selected = !string.IsNullOrWhiteSpace(Editor.Selection.Text);
        var pieces = (selected
                ? WriteLite.Views.Notes.RichTextPieces.FromSelection(document, Editor.Selection.Start, Editor.Selection.End)
                : WriteLite.Views.Notes.RichTextPieces.WholeDocument(document))
            .Where(piece => piece.Text.Trim().Length > 0)
            .ToList();

        if (pieces.Count == 0)
        {
            ShowError(Strings.EditorAi_NothingToProcess, Strings.EditorAi_SelectSomething);
            return;
        }

        var outcome = AiActionRunner.Run(
            Window.GetWindow(this),
            _textActions!,
            new TextActionRequest(operation, pieces.Select(piece => piece.Text).ToList()));

        if (outcome is null)
        {
            return;
        }

        _internalEdit = true;
        BeginUndoBatch();
        var stale = 0;

        try
        {
            if (outcome.Outcome == AiPreviewOutcome.Replace && !outcome.Result.IsAdvisory)
            {
                for (var index = 0; index < pieces.Count && index < outcome.Result.Suggestions.Count; index++)
                {
                    if (!WriteLite.Views.Notes.RichTextPieces.Apply(pieces[index], outcome.Result.Suggestions[index]))
                    {
                        stale++;
                    }
                }
            }
            else
            {
                InsertAnswerBelow(pieces[^1].Paragraph, outcome.Result);
            }
        }
        finally
        {
            EndUndoBatch();
            _internalEdit = false;
        }

        if (stale > 0)
        {
            ShowError(Strings.EditorAi_TextChanged, Strings.AiAction_TextChanged);
        }

        _documentGeneration++;
        MarkDirty();
        _ = ScheduleAnalysisAsync(WriteLiteDefaults.Debounce.EditorPostRewriteRescanDelay);
    }

    /// <summary>Puts an answer after the paragraph it is about: key points as a list, anything else as paragraphs.</summary>
    private void InsertAnswerBelow(System.Windows.Documents.Paragraph after, TextActionResult result)
    {
        Block anchor = after;
        while (anchor.Parent is not FlowDocument)
        {
            if (anchor.Parent is ListItem { List: { } list })
            {
                anchor = list;
            }
            else if (anchor.Parent is Block parent)
            {
                anchor = parent;
            }
            else
            {
                break;
            }
        }

        var host = anchor.SiblingBlocks ?? Editor.Document.Blocks;
        var lines = result.Suggestion.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();

        var blocks = new List<Block>();
        var heading = result.Operation switch
        {
            RewriteOperation.KeyPoints => Strings.AiAction_KeyPointsHeading,
            RewriteOperation.Explain => Strings.AiAction_ExplainHeading,
            _ => null
        };

        if (heading is not null)
        {
            blocks.Add(new System.Windows.Documents.Paragraph(new Run(heading)) { FontWeight = FontWeights.SemiBold });
        }

        if (result.Operation == RewriteOperation.KeyPoints)
        {
            var list = new List { MarkerStyle = TextMarkerStyle.Disc };
            foreach (var line in lines)
            {
                list.ListItems.Add(new ListItem(new System.Windows.Documents.Paragraph(new Run(line.TrimStart('—', '–', '-', '•', ' ')))));
            }

            blocks.Add(list);
        }
        else
        {
            blocks.AddRange(lines.Select(line => (Block)new System.Windows.Documents.Paragraph(new Run(line))));
        }

        foreach (var block in blocks)
        {
            host.InsertAfter(anchor, block);
            anchor = block;
        }

        Editor.CaretPosition = anchor.ContentEnd;
    }

    /// <summary>
    /// Writes an accepted suggestion into the document as a single undoable action.
    /// </summary>
    /// <remarks>
    /// One undo unit is the point: after accepting a rewrite, Ctrl+Z must restore
    /// exactly the original text in one press, not unwind it word by word.
    /// </remarks>
    private void ApplyRewrite(TextPointer start, TextPointer end, string replacement, AiPreviewOutcome outcome)
    {
        _internalEdit = true;
        BeginUndoBatch();

        try
        {
            if (outcome == AiPreviewOutcome.InsertBelow)
            {
                var paragraph = end.Paragraph;
                var host = paragraph is null ? Editor.Document.Blocks : HostCollectionOf(paragraph);
                var inserted = new System.Windows.Documents.Paragraph(new Run(replacement));

                if (paragraph is not null)
                {
                    host.InsertAfter(paragraph, inserted);
                }
                else
                {
                    host.Add(inserted);
                }

                Editor.CaretPosition = inserted.ContentEnd;
            }
            else
            {
                var range = new TextRange(start, end);
                var captured = CaptureFormatting(start);
                range.Text = replacement;
                ApplyCaptured(new TextRange(range.Start, range.End), captured);
                Editor.CaretPosition = range.End;
            }
        }
        catch (ArgumentException)
        {
            // The document changed under the preview; better to do nothing than to
            // write the suggestion into whatever now occupies those positions.
            ShowError(Strings.EditorAi_TextChanged, Strings.EditorAi_TextChangedHint);
        }
        finally
        {
            EndUndoBatch();
            _internalEdit = false;
        }

        _documentGeneration++;
        MarkDirty();
        _ = ScheduleAnalysisAsync(WriteLiteDefaults.Debounce.EditorPostRewriteRescanDelay);
    }

    /// <summary>Reads a bounded amount of text on one side of the selection.</summary>
    private static string ReadContext(TextPointer anchor, bool before)
    {
        try
        {
            var limit = TextRewriteService.MaxContextChars;
            var other = anchor.GetPositionAtOffset(before ? -limit * 2 : limit * 2, LogicalDirection.Forward)
                        ?? (before ? anchor.DocumentStart : anchor.DocumentEnd);

            var range = before ? new TextRange(other, anchor) : new TextRange(anchor, other);
            return range.Text;
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }

    private string? PromptForInstruction()
    {
        var dialog = new InstructionPrompt { Owner = Window.GetWindow(this) };
        return dialog.ShowDialog() == true ? dialog.Instruction : null;
    }

    private static string OperationLabel(RewriteOperation operation, string? instruction) => operation switch
    {
        RewriteOperation.Rewrite => Strings.EditorAi_Rewrite,
        RewriteOperation.ImproveStyle => Strings.EditorAi_ImproveStyle,
        RewriteOperation.Formal => Strings.EditorAi_Formal,
        RewriteOperation.Casual => Strings.EditorAi_Casual,
        RewriteOperation.Simplify => Strings.EditorAi_Simplify,
        RewriteOperation.Shorten => Strings.EditorAi_Shorten,
        RewriteOperation.Expand => Strings.EditorAi_Expand,
        RewriteOperation.Grammar => Strings.EditorAi_Grammar,
        RewriteOperation.Explain => Strings.EditorAi_Explain,
        RewriteOperation.Translate => Strings.EditorAi_Translate,
        RewriteOperation.Custom => instruction is { Length: > 0 } ? Shorten(instruction) : Strings.Suggestions_CustomInstruction,
        _ => Strings.EditorAi_Processing
    };

    private static string Shorten(string text) =>
        text.Length <= 60 ? text : text[..57] + "…";

    // ── Formatting capture ───────────────────────────────────────────────────

    /// <summary>
    /// Records the character formatting in force at a position.
    /// </summary>
    /// <remarks>
    /// Needed because setting <see cref="TextRange.Text"/> discards the range's
    /// formatting. Without capturing and re-applying it, correcting a typo inside a
    /// bold heading leaves the corrected word in body text.
    /// </remarks>
    private static CapturedFormatting CaptureFormatting(TextPointer position)
    {
        var element = position.Parent as TextElement ?? position.Paragraph;

        return new CapturedFormatting(
            element?.FontWeight,
            element?.FontStyle,
            element?.FontFamily,
            element?.FontSize,
            element?.Foreground,
            (element as Inline)?.TextDecorations);
    }

    private static void ApplyCaptured(TextRange range, CapturedFormatting formatting)
    {
        if (formatting.Weight is { } weight)
        {
            range.ApplyPropertyValue(TextElement.FontWeightProperty, weight);
        }

        if (formatting.Style is { } style)
        {
            range.ApplyPropertyValue(TextElement.FontStyleProperty, style);
        }

        if (formatting.Family is { } family)
        {
            range.ApplyPropertyValue(TextElement.FontFamilyProperty, family);
        }

        if (formatting.Size is { } size)
        {
            range.ApplyPropertyValue(TextElement.FontSizeProperty, size);
        }

        if (formatting.Foreground is { } foreground)
        {
            range.ApplyPropertyValue(TextElement.ForegroundProperty, foreground);
        }

        if (formatting.Decorations is { } decorations)
        {
            range.ApplyPropertyValue(Inline.TextDecorationsProperty, decorations);
        }
    }

    private readonly record struct CapturedFormatting(
        FontWeight? Weight,
        FontStyle? Style,
        System.Windows.Media.FontFamily? Family,
        double? Size,
        System.Windows.Media.Brush? Foreground,
        TextDecorationCollection? Decorations);

    // ── Word panel ───────────────────────────────────────────────────────────

    /// <summary>Selects the whole word a position falls inside.</summary>
    private void SelectWordAt(TextPointer position)
    {
        var start = position.GetInsertionPosition(LogicalDirection.Backward);
        var end = position.GetInsertionPosition(LogicalDirection.Forward);

        if (start is null || end is null)
        {
            return;
        }

        // Walk out to the word boundaries one insertion position at a time; the
        // alternative, EditingCommands.SelectLeftByWord, moves the caret and fires
        // selection events the panel would react to twice.
        var guard = 0;
        while (guard++ < 64
               && start.GetPointerContext(LogicalDirection.Backward) == TextPointerContext.Text
               && start.GetTextInRun(LogicalDirection.Backward) is { Length: > 0 } backward
               && char.IsLetterOrDigit(backward[^1]))
        {
            start = start.GetPositionAtOffset(-1, LogicalDirection.Backward) ?? start;
        }

        guard = 0;
        while (guard++ < 64
               && end.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text
               && end.GetTextInRun(LogicalDirection.Forward) is { Length: > 0 } forward
               && char.IsLetterOrDigit(forward[0]))
        {
            end = end.GetPositionAtOffset(1, LogicalDirection.Forward) ?? end;
        }

        Editor.Selection.Select(start, end);
    }

    /// <summary>Opens the word panel for a word, recording the step in the trail.</summary>
    private async Task ShowWordPanelAsync(string word, LexicalLanguage language = LexicalLanguage.Unknown)
    {
        TabWord.IsChecked = true;
        await LookupWordAsync(word, language, recordHistory: true);
    }

    private async Task LookupWordAsync(string word, LexicalLanguage language, bool recordHistory)
    {
        if (_lexical is null)
        {
            ShowWordMessage(Strings.EditorAi_DictionaryLoading);
            return;
        }

        _lookupCancellation?.Cancel();
        _lookupCancellation?.Dispose();
        _lookupCancellation = new CancellationTokenSource();
        var token = _lookupCancellation.Token;

        try
        {
            var sentence = ReadSurroundingSentence();
            var card = await _lexical.LookupAsync(word, sentence, language, token);

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (recordHistory)
            {
                PushWordHistory(word, language);
            }

            RenderWordCard(card);
        }
        catch (OperationCanceledException)
        {
            // A newer lookup owns the panel now.
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("editor-lexical-failed", exception);
            ShowWordMessage(Strings.EditorAi_LookupFailed);
        }
    }

    private string ReadSurroundingSentence()
    {
        var paragraph = Editor.Selection.Start.Paragraph;
        if (paragraph is null)
        {
            return string.Empty;
        }

        var text = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;
        return text.Length <= 600 ? text : text[..600];
    }

    private void RenderWordCard(LexicalCard card)
    {
        WordEmptyState.Visibility = Visibility.Collapsed;
        WordMessageText.Visibility = Visibility.Collapsed;

        if (card.IsEmpty)
        {
            WordArticle.Visibility = Visibility.Collapsed;
            ShowWordMessage(card.StatusMessage ?? Strings.Word_NotInDictionaries);

            // The AI actions stay reachable even without a dictionary entry: they
            // do not depend on the packs.
            WordActionsBlock.Visibility = Visibility.Visible;
            return;
        }

        WordArticle.Visibility = Visibility.Visible;
        WordTitleText.Text = card.Word;

        var grammar = new List<string>();
        if (card.PartOfSpeech.Length > 0)
        {
            grammar.Add(card.PartOfSpeech);
        }

        if (!string.Equals(card.Lemma, card.Word, StringComparison.CurrentCultureIgnoreCase))
        {
            grammar.Add(string.Format(Strings.Word_InitialForm, card.Lemma));
        }

        WordGrammarText.Text = string.Join(" · ", grammar);
        WordGrammarText.Visibility = grammar.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var definitions = card.Definitions
            .Select((definition, index) => new { Number = (index + 1).ToString("00"), definition.Definition })
            .Select(entry => new { entry.Number, Text = entry.Definition })
            .ToArray();

        DefinitionsList.ItemsSource = definitions;
        DefinitionsBlock.Visibility = definitions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        FillWordChips(SynonymsPanel, SynonymsBlock, card.Synonyms, canReplace: true);
        FillWordChips(AntonymsPanel, AntonymsBlock, card.Antonyms, canReplace: true);

        Controls.Type.SetTracked(
            TranslationsLabel,
            card.Language == LexicalLanguage.English ? Strings.Word_TranslationsRussian : Strings.Word_TranslationsEnglish);
        FillWordChips(TranslationsPanel, TranslationsBlock, card.Translations, canReplace: false);

        FormsText.Text = card.Forms.Count > 0 ? string.Join(" · ", card.Forms) : string.Empty;
        FormsBlock.Visibility = card.Forms.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        WordSourceText.Text = card.Provenance;
        WordActionsBlock.Visibility = Visibility.Visible;

        Motion.RevealSequence(
        [
            WordTitleText,
            DefinitionsBlock,
            SynonymsBlock,
            AntonymsBlock,
            TranslationsBlock,
            FormsBlock
        ]);
    }

    /// <summary>
    /// Builds one row of clickable related words.
    /// </summary>
    /// <remarks>
    /// Two gestures on purpose. A single click substitutes the word into the
    /// document, which is what someone reaching for a synonym while writing wants.
    /// A double click opens that word's own article, which is what turns the panel
    /// into a lexical database you can walk — the behaviour the dictionary page
    /// already has, brought to where the writing happens.
    /// </remarks>
    private void FillWordChips(
        System.Windows.Controls.Panel panel,
        FrameworkElement block,
        IReadOnlyList<LexicalWord> words,
        bool canReplace)
    {
        panel.Children.Clear();

        if (words.Count == 0)
        {
            block.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var word in words)
        {
            var chip = new WordChip
            {
                Word = word.Value,
                Language = word.Language,
                HasArticle = word.HasArticle,
                ToolTip = canReplace
                    ? Strings.Word_ChipReplaceHint
                    : Strings.Word_ChipViewHint
            };

            chip.MouseDoubleClick += async (_, args) =>
            {
                args.Handled = true;
                await ShowWordPanelAsync(word.Value, word.Language);
            };

            if (canReplace)
            {
                chip.Click += (_, _) => ReplaceSelectionWith(word.Value);
            }
            else if (word.HasArticle)
            {
                chip.Click += async (_, _) => await ShowWordPanelAsync(word.Value, word.Language);
            }

            panel.Children.Add(chip);
        }

        block.Visibility = Visibility.Visible;
    }

    /// <summary>Substitutes a chosen synonym for the selected word, keeping its formatting.</summary>
    private void ReplaceSelectionWith(string replacement)
    {
        var selection = Editor.Selection;
        if (selection.IsEmpty)
        {
            return;
        }

        _internalEdit = true;
        BeginUndoBatch();
        try
        {
            var captured = CaptureFormatting(selection.Start);
            selection.Text = replacement;
            ApplyCaptured(new TextRange(selection.Start, selection.End), captured);
        }
        finally
        {
            EndUndoBatch();
            _internalEdit = false;
        }

        _documentGeneration++;
        MarkDirty();
        _ = ScheduleAnalysisAsync(WriteLiteDefaults.Debounce.EditorPostRewriteRescanDelay);
    }

    private void ShowWordMessage(string message)
    {
        WordEmptyState.Visibility = Visibility.Collapsed;
        WordMessageText.Text = message;
        WordMessageText.Visibility = Visibility.Visible;
    }

    // ── Word trail ───────────────────────────────────────────────────────────

    private void PushWordHistory(string word, LexicalLanguage language)
    {
        var visit = new WordVisit(word, language);

        if (_wordHistory.Count > 0 && _wordHistory[^1] == visit)
        {
            return;
        }

        _wordHistory.Add(visit);

        if (_wordHistory.Count > MaxWordHistory)
        {
            _wordHistory.RemoveAt(0);
        }

        UpdateWordTrail();
    }

    private async void WordBack_Click(object sender, RoutedEventArgs e)
    {
        if (_wordHistory.Count < 2)
        {
            return;
        }

        _wordHistory.RemoveAt(_wordHistory.Count - 1);
        var previous = _wordHistory[^1];
        UpdateWordTrail();
        await LookupWordAsync(previous.Word, previous.Language, recordHistory: false);
    }

    private void UpdateWordTrail()
    {
        WordBackButton.IsEnabled = _wordHistory.Count > 1;

        if (_wordHistory.Count <= 1)
        {
            WordTrailText.Visibility = Visibility.Collapsed;
            return;
        }

        var recent = _wordHistory.TakeLast(4).Select(visit => visit.Word);
        WordTrailText.Text = (_wordHistory.Count > 4 ? "… → " : string.Empty) + string.Join(" → ", recent);
        WordTrailText.Visibility = Visibility.Visible;
    }

    private readonly record struct WordVisit(string Word, LexicalLanguage Language);
}

/// <summary>
/// Asks for a free-form instruction.
/// </summary>
/// <remarks>
/// A window rather than a WinForms input box: this one has to look like the rest of
/// the product, and it is the only place the user types something the model will act on.
/// </remarks>
public sealed class InstructionPrompt : Window
{
    private readonly System.Windows.Controls.TextBox _input;

    public InstructionPrompt()
    {
        Title = Strings.Suggestions_CustomInstruction;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = System.Windows.Media.Brushes.Transparent;
        ShowInTaskbar = false;

        _input = new System.Windows.Controls.TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 76,
            Style = TryFindResource("WlTextInput") as Style
        };

        var hint = new TextBlock
        {
            Text = Strings.EditorAi_InstructionHint,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            Style = TryFindResource("WlCaption") as Style
        };

        var title = new TextBlock
        {
            Text = Strings.EditorAi_InstructionTitle,
            Margin = new Thickness(0, 0, 0, 8),
            Style = TryFindResource("WlCardTitle") as Style
        };

        var ok = new System.Windows.Controls.Button
        {
            Content = Strings.EditorAi_Execute,
            IsDefault = true,
            MinHeight = 30,
            Style = TryFindResource("WlPrimaryButton") as Style
        };
        ok.Click += (_, _) => { DialogResult = true; };

        var cancel = new System.Windows.Controls.Button
        {
            Content = Strings.EditorAi_Cancel,
            IsCancel = true,
            Margin = new Thickness(0, 0, 6, 0),
            Style = TryFindResource("WlTextButton") as Style
        };

        var actions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        actions.Children.Add(cancel);
        actions.Children.Add(ok);

        var stack = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };
        stack.Children.Add(title);
        stack.Children.Add(hint);
        stack.Children.Add(_input);
        stack.Children.Add(actions);

        Content = new Border
        {
            Background = TryFindResource("WlBgBase") as System.Windows.Media.Brush,
            BorderBrush = TryFindResource("WlLineStrong") as System.Windows.Media.Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = stack
        };

        Loaded += (_, _) => _input.Focus();
    }

    public string Instruction => _input.Text.Trim();
}
