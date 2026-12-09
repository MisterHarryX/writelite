using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Automation;
using WriteLite.Models;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.Rules;
using WriteLite.Services.Ai;
using WriteLite.Services.Audio;
using WriteLite.Services.Diagnostics;
using WriteLite.Services.Grammar;
using WriteLite.Services.LanguageEngine;
using WriteLite.Services.Lexical;
using WriteLite.Services.Notes;
using WriteLite.Services.Reading;
using WriteLite.Language.Core;
using WriteLite.Language.Packs;
using WriteLite.Services.Settings;
using WriteLite.Services.Spelling;
using WriteLite.Views;
using MessageBox = System.Windows.MessageBox;

namespace WriteLite;

public partial class App : System.Windows.Application
{
    private BubbleWindow? _bubble;

    private SuggestionsWindow? _suggestions;


    private LexicalPopupWindow? _lexicalPopup;

    private InlineErrorOverlayController? _inlineOverlay;

    private OfflineLexicalKnowledgeService? _lexicalKnowledge;

    private TranslationIndex? _translations;

    private ILexicalReplacementService? _lexicalReplacement;

    private DoubleClickWordObserver? _doubleClickObserver;

    private CancellationTokenSource? _lexicalLookupCts;

    private void OpenSuggestions(object? sender, EventArgs e)
    {
        var snapshot = _corrections?.LatestSnapshot;
        if (snapshot is null || _suggestions is null || !snapshot.ShowMainUi) return;

        _bubble?.ClearUserHide();
        _monitor?.SetSuggestionsWindowOpen(true);
        _monitor?.SetPopupInteractionOpen(true);
        _suggestions.AvoidBounds = _bubble?.IndicatorBounds;
        _suggestions.ShowSnapshot(snapshot);
    }


    private void OnInlineIssueClicked(object? sender, InlineIssueClickedEventArgs args)
    {
        // «Скрыть подсказки к исправлению»: clicks on words only move the caret.
        if (!_settings.ShowCorrectionCards) return;

        var snapshot = _corrections?.LatestSnapshot;
        // No ShowMainUi gate: this is a click on a word the user saw underlined, and the click
        // itself (caret moved, focus re-announced) is what flips the "show only while editing"
        // state off. Gating on it refused exactly the clicks it was meant to serve.
        if (snapshot is null || !snapshot.Target.IsEditable || !snapshot.Issues.Contains(args.Issue)
            || !TextCorrectionService.IsRangeValid(snapshot.Text, args.Issue.Start, args.Issue.Length)
            || (args.Issue.Length > 0 && !string.Equals(snapshot.Text.Substring(args.Issue.Start, args.Issue.Length), args.Issue.Original, StringComparison.Ordinal)))
        {
            CompatibilityLogger.Technical("inline-stale-result-rejected", "reason=issue-not-current");
            return;
        }

        _corrections?.OpenCorrectionCard(snapshot, args.Issue, args.Anchor);
    }


    /// <summary>
    /// Closes the dictionary card when the user clicks anywhere that is not the card.
    /// </summary>
    /// <remarks>
    /// The dismissal the product promises — "click somewhere else and it goes away" — stated
    /// as the thing it actually is, rather than derived from field-monitor state. Both clicks
    /// of a double-click arrive here: the first closes whatever card is open, and the second
    /// is what opens the next one, so double-clicking a second word replaces the card instead
    /// of leaving the old one over the new word.
    /// </remarks>
    private void OnPrimaryButtonPressed(object? sender, System.Windows.Point physicalScreenPoint)
    {
        _lastPressPoint = physicalScreenPoint;
        // Decided at press time: a menu item closes its menu on release, so by the time the
        // release is handled the menu that was clicked may no longer be on screen.
        _pressWasOnOwnSurface = IsOwnWindowAt(physicalScreenPoint, out _pressSurface);
        _pressIssue = null;
        if (!_pressWasOnOwnSurface
            && _settings.ShowCorrectionCards
            && _inlineOverlay?.TryHitAt(physicalScreenPoint, out var pressed, out var pressedAnchor) == true
            && pressed is not null)
        {
            _pressIssue = (pressed, pressedAnchor);
        }

        // A click moves the caret: a completion chip offered for the old caret is stale.
        if (_pendingPrediction is not null) HidePrediction();

        if (_lexicalPopup is not { IsVisible: true } popup) return;
        if (popup.ContainsPhysicalPoint(physicalScreenPoint)) return;

        _lexicalLookupCts?.Cancel();
        popup.Hide();
        CompatibilityLogger.Technical("lexical-popup-dismissed", "reason=click-outside");
    }


    private System.Windows.Point _lastPressPoint;
    private bool _pressWasOnOwnSurface;
    private string? _pressSurface;
    private (TextIssue Issue, Rect Anchor)? _pressIssue;
    private long _lastIssueClickTick;

    /// <summary>
    /// A click has gone through to the field. On an underlined word it opens that word's card —
    /// the caret is already inside the word, where the field put it. Anywhere else in the field
    /// it closes an open card: the user has moved on.
    /// </summary>
    private void OnPrimaryButtonReleased(object? sender, System.Windows.Point physicalScreenPoint)
    {
        if (_inlineOverlay is null || _corrections is null) return;
        if (_corrections.IsPointOnCard(physicalScreenPoint)) return;

        // A click on one of WriteLite's own windows lying over the field (the panel, the
        // indicator) is not a click on the text under it.
        string? releaseSurface = null;
        if (_pressWasOnOwnSurface || IsOwnWindowAt(physicalScreenPoint, out releaseSurface))
        {
            CompatibilityLogger.Technical("inline-click-skipped",
                $"reason=own-surface window={_pressSurface ?? releaseSurface ?? "?"}");
            return;
        }

        // A drag selects text; it is not a click on a word.
        if (Math.Abs(physicalScreenPoint.X - _lastPressPoint.X) > 6 || Math.Abs(physicalScreenPoint.Y - _lastPressPoint.Y) > 6)
        {
            return;
        }

        if (!_settings.ShowCorrectionCards)
        {
            // «Скрыть подсказки к исправлению»: the click only moves the caret.
        }
        else if (_pressIssue is { } pressed)
        {
            // The word that was underlined when the button went down. The layer may be hidden
            // by now — the click itself moved the caret — but the user aimed at what they saw.
            _pressIssue = null;
            _lastIssueClickTick = Environment.TickCount64;
            _inlineOverlay.OpenIssue(pressed.Issue, pressed.Anchor);
            return;
        }
        else if (_inlineOverlay.TryClickAt(physicalScreenPoint))
        {
            _lastIssueClickTick = Environment.TickCount64;
            return;
        }
        else
        {
            CompatibilityLogger.Technical("inline-click-miss", "reason=no-underline-at-press");
        }

        if (_corrections.IsCardOpen && _inlineOverlay.IsOverField(physicalScreenPoint))
        {
            _corrections.DismissCorrectionCard();
            CompatibilityLogger.Technical("correction-popup-dismissed", "reason=click-in-field");
        }
    }

    /// <summary>
    /// True when one of WriteLite's own visible surfaces — a window, a menu, a popup — other than
    /// the underline layer is at the point.
    /// </summary>
    /// <remarks>
    /// <para>By screen rectangle, not WindowFromPoint: the underline layer covers the field and
    /// is itself a WriteLite window, so a hit test would always answer "ours".</para>
    ///
    /// <para>Every presentation source, not just <c>Application.Windows</c>: the pen's menu is a
    /// popup and is not in that list. A click on «Показать подчёркивание ошибок» went through
    /// this check, landed on the underline the same click had just brought back, and opened a
    /// card the user had not asked for.</para>
    /// </remarks>
    /// <summary>
    /// True when the window the user actually sees at this point is one of WriteLite's own.
    /// </summary>
    /// <remarks>
    /// Asks Windows which window is on top there, rather than testing every WriteLite window's
    /// rectangle. The rectangle test ignored z-order: with the main window open behind a
    /// messenger, every click in the messenger landed "inside" it and was dropped as
    /// own-surface, so underlined words stopped opening their cards. The click-through overlay
    /// is invisible to <c>WindowFromPoint</c> and is skipped explicitly as well.
    /// </remarks>
    private bool IsOwnWindowAt(System.Windows.Point physicalScreenPoint, out string? which)
    {
        which = null;
        var hit = WindowFromPoint(new NativePoint { X = (int)physicalScreenPoint.X, Y = (int)physicalScreenPoint.Y });
        if (hit == IntPtr.Zero) return false;

        var root = GetAncestor(hit, GaRoot);
        if (root == IntPtr.Zero) root = hit;

        foreach (var source in System.Windows.PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().ToArray())
        {
            if (source.IsDisposed || source.RootVisual is WriteLite.Views.InlineErrorOverlayWindow) continue;
            if (source.Handle == root || source.Handle == hit)
            {
                which = source.RootVisual?.GetType().Name ?? "popup";
                return true;
            }
        }

        return false;
    }

    private const uint GaRoot = 2;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private void OnWheelScrolled(object? sender, System.Windows.Point physicalScreenPoint)
    {
        if (_inlineOverlay?.IsOverField(physicalScreenPoint) != true) return;
        _inlineOverlay.NotifyScrolled();
        if (_pendingPrediction is not null) HidePrediction();
    }

    private void OnWordDoubleClicked(object? sender, WordDoubleClickedEventArgs args)
    {
        // A double-click on an underlined word: its first click has already opened the
        // correction card, which is what the user wants for a misspelling. A dictionary card
        // on top would cover it — or, for a word the dictionary does not know, replace it with
        // nothing.
        if (Environment.TickCount64 - _lastIssueClickTick < 900)
        {
            CompatibilityLogger.Technical("lexical-dblclick-ignored", "reason=underlined-word-card-open");
            return;
        }

        var snapshot = _corrections?.LatestSnapshot;
        var lexicalCardAvailable = _settings.LexicalCardEnabled
                                   && _lexicalKnowledge is not null
                                   && _lexicalPopup is not null;
        // Double-click is reserved for the dictionary card. A single click on
        // an underline opens the correction card. Only fall back to correction
        // here when the lexical card is explicitly unavailable.
        if (!lexicalCardAvailable
            && snapshot is not null
            && snapshot.Target.IsEditable
            && snapshot.ShowMainUi
            && snapshot.Target.Identity.RuntimeId == args.TargetId
            && snapshot.GenerationId == args.GenerationId
            && snapshot.TextVersion == args.TextVersion)
        {
            var issue = CorrectionInteractionResolver.FindIssueAtRange(
                snapshot.Issues, args.Range.Start, args.Range.Length);
            if (issue is not null
                && TextCorrectionService.IsRangeValid(snapshot.Text, issue.Start, issue.Length)
                && (issue.Length == 0 || string.Equals(
                    snapshot.Text.Substring(issue.Start, issue.Length), issue.Original, StringComparison.Ordinal)))
            {
                _lexicalLookupCts?.Cancel();
                _lexicalPopup?.Hide();
                CompatibilityLogger.Technical("double-click-correction-priority",
                    $"rule={issue.RuleId} generation={snapshot.GenerationId}");
                OnInlineIssueClicked(this, new InlineIssueClickedEventArgs(issue, args.Anchor));
                return;
            }
        }

        if (!lexicalCardAvailable || _lexicalKnowledge is null || _lexicalPopup is null)
            return;

        _monitor?.SetPopupInteractionOpen(true);
        _lexicalPopup.ShowLoading(
            args.Range,
            args.Anchor,
            args.RequestId,
            args.TargetId,
            args.GenerationId,
            args.TextVersion,
            args.FullText);

        _lexicalLookupCts?.Cancel();
        _lexicalLookupCts?.Dispose();
        _lexicalLookupCts = new CancellationTokenSource();
        var token = _lexicalLookupCts.Token;
        var requestId = args.RequestId;

        _ = Task.Run(async () =>
        {
            try
            {
                // The word's own script decides which pack answers. Russian was passed here
                // unconditionally, which the service happened to survive because it re-detects
                // the language itself — but it meant the request said one thing and the answer
                // another, and anything downstream that trusted the request was wrong about
                // every English word.
                var request = new LexicalLookupRequest(
                    args.Range.Word,
                    args.Range.Sentence,
                    args.FullText,
                    args.Range.Start,
                    args.Range.Length,
                    args.Range.Language,
                    requestId,
                    args.GenerationId,
                    args.TextVersion,
                    args.TargetId);

                var result = await _lexicalKnowledge.LookupAsync(request, token).ConfigureAwait(true);
                if (token.IsCancellationRequested) return;

                // Read from the same index the dictionary page and the editor's word panel
                // use, on this worker rather than the dispatcher: it is a SQLite query, and
                // this path runs while the user is typing in someone else's window.
                var translations = ResolveCardTranslations(result, args.Range);
                if (token.IsCancellationRequested) return;
                if (_lexicalPopup.CurrentRequestId > requestId)
                {
                    CompatibilityLogger.Technical("lexical-stale-result-rejected", $"request={requestId}");
                    return;
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested) return;
                    _lexicalPopup.ShowResult(
                        result,
                        args.Range,
                        args.FullText,
                        args.TargetId,
                        args.GenerationId,
                        args.TextVersion,
                        args.SupportsDirectWrite,
                        args.Anchor,
                        requestId,
                        translations);
                });
            }
            catch (OperationCanceledException)
            {
                // newer lookup owns the UI
            }
            catch (Exception ex)
            {
                CompatibilityLogger.AccessError("lexical-lookup", null, ex);
                await Dispatcher.InvokeAsync(() =>
                    _lexicalPopup.ShowError(Strings.App_PopupLoadFailed, requestId));
            }
        }, token);
    }


    /// <summary>
    /// Takes the user from the card over another application to the full dictionary article.
    /// </summary>
    /// <remarks>
    /// Routed through <c>MainWindow.OpenWordInDictionary</c>, which is the one destination the
    /// editor, the reader and the notes board already navigate to. The card is deliberately
    /// dismissed on the way: it is a summary of the article now being opened, and leaving it
    /// floating over the main window would be two views of one word on screen at once.
    /// </remarks>
    private void OnLexicalFullArticleRequested(object? sender, string word)
    {
        _lexicalLookupCts?.Cancel();
        _lexicalPopup?.Hide();

        OpenMainWindow();
        _mainWindow?.OpenWordInDictionary(word);
        CompatibilityLogger.Technical("lexical-card-open-full-article", "ok=1");
    }


    /// <summary>
    /// The cross-language glosses for a card's word, or nothing when none are installed.
    /// </summary>
    /// <remarks>
    /// The lemma is tried before the surface form because the index is keyed by lemma, and
    /// the language the lookup actually resolved to is preferred over the word's script —
    /// they agree except where the pack knows better.
    /// </remarks>
    private IReadOnlyList<string> ResolveCardTranslations(LexicalLookupResult result, WordRange range)
    {
        if (_translations is null) return [];

        var language = result.Language == LexicalLanguage.Unknown ? range.Language : result.Language;
        if (language == LexicalLanguage.Unknown) return [];

        try
        {
            var values = _translations.Translate(result.Lemma, language);
            if (values.Count == 0 && !string.Equals(result.Lemma, range.Word, StringComparison.OrdinalIgnoreCase))
            {
                values = _translations.Translate(range.Word, language);
            }

            return values;
        }
        catch (Exception exception)
        {
            // A damaged translation file costs the card its translation tab, not the card.
            CompatibilityLogger.Technical("lexical-translations-failed", $"type={exception.GetType().Name}");
            return [];
        }
    }


    private async void OnLexicalReplaceRequested(object? sender, LexicalReplaceRequestedEventArgs args)
    {
        if (_lexicalReplacement is null) return;

        var snapshot = _corrections?.LatestSnapshot;
        if (snapshot is null)
        {
            CompatibilityLogger.Technical("lexical-replace-rejected", "reason=no-snapshot");
            return;
        }

        // Prefer live target identity from the active snapshot.
        if (!LexicalRequestValidator.IsCurrent(
                snapshot.Target.Identity.RuntimeId,
                snapshot.GenerationId,
                snapshot.TextVersion,
                args.TargetId,
                args.GenerationId,
                args.TextVersion))
        {
            CompatibilityLogger.Technical("lexical-replace-rejected", "reason=stale-target-generation-or-text");
            return;
        }

        var read = await snapshot.Target.TryReadTextAsync();
        var liveText = read.Succeeded ? read.Text : snapshot.Text;
        var supportsWrite = snapshot.Target.SupportsDirectWrite;

        var replaceRequest = new LexicalReplacementRequest(
            args.TargetId,
            args.GenerationId,
            args.TextVersion,
            liveText,
            args.Start,
            args.Length,
            args.OriginalWord,
            args.Replacement,
            supportsWrite,
            IsPassword: false,
            IsReadOnly: !supportsWrite);

        var outcome = _lexicalReplacement.TryReplace(replaceRequest);
        if (!outcome.Success || outcome.NewText is null)
        {
            CompatibilityLogger.Technical("lexical-replace-rejected", $"reason={outcome.FailureReason}");
            if (outcome.OfferCopyOnly)
            {
                try { System.Windows.Clipboard.SetText(args.Replacement); } catch { /* ignore */ }
                WriteLite.Views.Notice.Show(null, Strings.App_ReplaceFailedCopied);
            }

            return;
        }

        if (_corrections is { } coordinator)
        {
            await coordinator.ReplaceTargetTextAsync(snapshot, liveText => CanonicalCorrection.TryBind(
                    liveText, args.Start, args.Length, args.OriginalWord, args.Replacement, out var correction)
                        == CorrectionBindingStatus.Bound && correction is not null
                ? correction
                : null);
        }

        _lexicalPopup?.Hide();
    }


}
