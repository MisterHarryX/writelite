using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WriteLite.Documents;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.Lexical;
using WriteLite.Services.Reading;
using Brush = System.Windows.Media.Brush;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using TextBlock = System.Windows.Controls.TextBlock;
using UserControl = System.Windows.Controls.UserControl;

namespace WriteLite.Views.Pages;

/// <summary>
/// The reading surface: one book, its marks, and the place it stopped.
/// </summary>
/// <remarks>
/// Calmer than the editor by construction. The editor exists to change a document, so
/// it earns a formatting toolbar and a live issue list; a reader changes nothing, so
/// the only controls are the ones that affect legibility — size, leading, measure —
/// and the only bright thing on screen is a mark the reader made.
///
/// Everything durable is a character offset into <see cref="ReadingDocument.Text"/>.
/// The rendered <see cref="FlowDocument"/> is rebuilt whenever the typography changes
/// and thrown away when the book closes, so no <see cref="TextPointer"/> is ever
/// stored; marks are re-placed through <see cref="ReadingAnchorResolver"/> on every
/// load, which is what makes them survive both a restart and a changed source file.
/// </remarks>
public partial class ReaderView : UserControl
{
    /// <summary>Quiet period before a scroll counts as a new reading position.</summary>
    private static readonly TimeSpan PositionSaveDelay = WriteLiteDefaults.Debounce.ReaderPositionSaveDelay;

    /// <summary>Width of the marks panel when it is shown.</summary>
    private const double PanelWidth = 340;

    /// <summary>Narrowest the reading column may become before the panel gives way to it.</summary>
    private const double MinimumTextWidth = 460;

    private readonly System.Windows.Threading.DispatcherTimer _positionTimer = new();
    private readonly System.Windows.Threading.DispatcherTimer _announceTimer = new();

    private ReadingLibraryService? _library;
    private StudyCardDraftService? _drafts;
    private ReadingProject? _project;
    private ReadingDocument? _document;
    private CancellationTokenSource? _loadCancellation;
    private PanelTab _tab = PanelTab.Annotations;
    private bool _suppressTypographyEvents;
    private bool _suppressPanelEvents;
    private bool _restoringPosition;
    private bool _hasRoomForPanel = true;

    /// <summary>
    /// The book's division into numbered pages, rebuilt only when the text changes.
    /// </summary>
    /// <remarks>
    /// Deliberately not rebuilt on a typography change. The division is a function of the
    /// document's characters and nothing else, which is the property that makes a page number
    /// worth showing at all — see <see cref="ReadingPagination"/>.
    /// </remarks>
    private ReadingPagination _pagination = ReadingPagination.Empty;

    /// <summary>Page shown in the box, so typing in it is not fought by every scroll event.</summary>
    private int _renderedPage;

    /// <summary>The page on screen, 1-based. Zero before a book is open.</summary>
    private int _page;

    /// <summary>When the last page turn happened, so one flick of the wheel turns one page.</summary>
    private DateTime _lastTurn = DateTime.MinValue;

    /// <summary>Wheel notches pushed against the edge of a page that is taller than the window.</summary>
    private int _edgePushes;

    public ReaderView()
    {
        InitializeComponent();
        SetHighlightTint(_highlightTint);

        _positionTimer.Interval = PositionSaveDelay;
        _positionTimer.Tick += (_, _) =>
        {
            _positionTimer.Stop();
            SavePosition();
        };

        // One timer for the status line rather than a fire-and-forget delay per
        // message: an acknowledgement queued before the reader left the page used to
        // come back two seconds later and redraw a summary for a book that was closed.
        _announceTimer.Interval = WriteLiteDefaults.Application.ReaderAnnounceDelay;
        _announceTimer.Tick += (_, _) =>
        {
            _announceTimer.Stop();
            RenderSummary();
        };

        // Assigned up front, and only ever refilled. A RichTextBox with no ContextMenu
        // gets the framework's own editor menu — TextBoxBase registers a class handler
        // for ContextMenuOpening, which runs before this control's instance handler —
        // so building the menu inside the handler produced Windows' Cut/Copy/Paste on
        // the first right-click and WriteLite's menu only from the second one onwards.
        Canvas.ContextMenu = new ContextMenu { Style = TryFindResource("WlContextMenu") as Style };
    }

    /// <summary>Raised when the reader wants to go back to the library.</summary>
    public event Action? CloseRequested;

    /// <summary>Raised when a word from the book should open in the dictionary.</summary>
    public event Action<string>? WordNavigationRequested;

    /// <summary>Raised after any change worth redrawing the library card for.</summary>
    public event Action? ProjectChanged;

    public ReadingProject? Project => _project;

    public void Bind(ReadingLibraryService library, StudyCardDraftService? drafts)
    {
        _library = library;
        _drafts = drafts;
    }

    // ── Opening ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Opens a project, restoring everything the reader left behind.
    /// </summary>
    /// <remarks>
    /// Import runs off the dispatcher: a two-hundred-page PDF is seconds of work and
    /// the shell has a responsiveness watchdog watching for exactly that. Layout has
    /// to happen on the UI thread, so the model crosses back and the
    /// <see cref="FlowDocument"/> is built here.
    /// </remarks>
    public async Task OpenAsync(ReadingProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var token = _loadCancellation.Token;

        _project = project;
        _document = null;
        _page = 0;

        TitleText.Text = project.Title;
        AutomationProperties.SetName(this, string.Format(Strings.Reader_AutomationNameFormat, project.Title));
        RenderTypographyControls(project.Typography);
        RenderSummary();

        ErrorState.Visibility = Visibility.Collapsed;
        Canvas.Document = new FlowDocument();
        PageFrame.Visibility = Visibility.Hidden;
        LoadingHint.Text = project.SourceFileName;
        Motion.Reveal(LoadingState, offset: 0);
        SetActionsEnabled(false);

        if (!File.Exists(project.SourcePath))
        {
            ShowMissingSource();
            return;
        }

        try
        {
            // Off the dispatcher: the first open of a PDF is the importer's work. Every open
            // after that reads the converted book from the cache, which is what makes a long
            // book open almost at once the second time.
            var cacheKey = string.IsNullOrWhiteSpace(project.Fingerprint) ? project.Id : project.Fingerprint;
            var (content, sourceTitle) = await Task.Run(
                () => BookLoader.LoadAsync(project.SourcePath, cacheKey, token), token);

            if (token.IsCancellationRequested)
            {
                return;
            }

            // The title of the document beats the filename, but only the first time:
            // a title the reader has renamed must not be overwritten on every open.
            if (string.IsNullOrWhiteSpace(project.Title) && sourceTitle is { Length: > 0 } title)
            {
                project.Title = title;
                TitleText.Text = title;
            }

            AdoptDocument(ReadingDocument.Create(content, project.Typography));
        }
        catch (OperationCanceledException)
        {
            // Another book is opening.
        }
        catch (DocumentFormatException exception)
        {
            ShowError(Strings.Reader_OpenFailedTitle, exception.UserMessage);
        }
        catch (Exception exception)
        {
            CompatibilityLogger.Technical("reading-open-failed", exception);
            ShowError(
                Strings.Reader_OpenFailedTitle,
                Strings.Reader_OpenFailedHint);
        }
    }

    private void AdoptDocument(ReadingDocument reading)
    {
        _document = reading;
        _pagination = ReadingPagination.For(reading);
        _renderedPage = 0;
        Canvas.Document = reading.Flow;
        LoadingState.Visibility = Visibility.Collapsed;
        ErrorState.Visibility = Visibility.Collapsed;
        PageFrame.Visibility = Visibility.Visible;
        SetActionsEnabled(true);

        if (_project is not null)
        {
            _project.TextLength = reading.Length;
        }

        RunningTitle.Text = RunningTitleFor(_project, reading);
        ApplyComfort();
        ApplySheetWidth();

        var position = _project is null ? 0 : ReadingAnchorResolver.ClampPosition(_project.Position, reading.Length);
        ShowPage(_pagination.PageAt(position), focus: position > _pagination.OffsetOfPage(_pagination.PageAt(position)) ? position : null, animate: false);

        RenderPanel();
        RenderSummary();
        Motion.Reveal(PageFrame, offset: 8);
    }

    private static string RunningTitleFor(ReadingProject? project, ReadingDocument reading)
    {
        var title = project?.Title is { Length: > 0 } own ? own : reading.Content.Title ?? string.Empty;
        return reading.Content.Author is { Length: > 0 } author && !title.Contains(author, StringComparison.CurrentCultureIgnoreCase)
            ? $"{author} · {title}"
            : title;
    }

    private void ShowMissingSource()
    {
        LoadingState.Visibility = Visibility.Collapsed;
        SetActionsEnabled(false);
        ShowError(
            Strings.Reader_FileNotFoundTitle,
            string.Format(Strings.Reader_FileNotFoundHint, _project?.SourceFileName));

        RelocateButton.Visibility = Visibility.Visible;
    }

    private void ShowError(string title, string hint)
    {
        LoadingState.Visibility = Visibility.Collapsed;
        PageFrame.Visibility = Visibility.Collapsed;
        ErrorTitle.Text = title;
        ErrorHint.Text = hint;
        RelocateButton.Visibility = Visibility.Collapsed;
        Motion.Reveal(ErrorState);
    }

    private void SetActionsEnabled(bool enabled)
    {
        HighlightButton.IsEnabled = enabled;
        AnnotateButton.IsEnabled = enabled;
        CardButton.IsEnabled = enabled;
        BookmarkButton.IsEnabled = enabled;

        PageBox.IsEnabled = enabled;
        if (!enabled)
        {
            // A book that failed to open has no pages, and offering navigation for it would
            // be the interface claiming a state the reader is not in.
            PreviousPageButton.IsEnabled = false;
            NextPageButton.IsEnabled = false;
            SidePreviousButton.IsEnabled = false;
            SideNextButton.IsEnabled = false;
            PageBox.Text = string.Empty;
            PageCountText.Text = string.Empty;
            _pagination = ReadingPagination.Empty;
            _renderedPage = 0;
        }
    }

    private async void Relocate_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null || _library is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Strings.Reader_RelocateDialogTitle,
            Filter = string.Format(Strings.Reader_DocumentFilter, "*.pdf;*.docx;*.odt;*.txt", "*.*"),
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        _project.SourcePath = dialog.FileName;
        _project.SourceFileName = Path.GetFileName(dialog.FileName);
        _library.Save(_project);
        ProjectChanged?.Invoke();

        await OpenAsync(_project);
    }

    // ── Marks on the page ────────────────────────────────────────────────────

    /// <summary>
    /// Paints every stored highlight and annotation onto the rendered document.
    /// </summary>
    /// <remarks>
    /// Annotations are painted after highlights so that a passage carrying both shows
    /// the annotation's tint — the one with the reader's words attached is the one
    /// worth finding again.
    /// </remarks>
    private void ApplyMarks()
    {
        if (_document is null || _project is null)
        {
            return;
        }

        foreach (var highlight in _project.Highlights)
        {
            Paint(highlight.Anchor, highlight.Tint);
        }

        foreach (var annotation in _project.Annotations)
        {
            Paint(annotation.Anchor, annotation.Tint);
        }
    }

    private void Paint(ReadingAnchor anchor, HighlightTint tint)
    {
        if (_document is null)
        {
            return;
        }

        var resolution = ReadingAnchorResolver.Resolve(_document.Text, anchor);
        if (!resolution.IsPlaced)
        {
            return;
        }

        // A shifted anchor is corrected in place, so the next save records where the
        // passage actually is rather than making every load search for it again.
        if (resolution.Status == AnchorStatus.Shifted)
        {
            anchor.Start = resolution.Start;
            anchor.Length = resolution.Length;
        }

        _document.RangeFor(resolution.Start, resolution.Length)
            ?.ApplyPropertyValue(TextElement.BackgroundProperty, TintBrush(tint));
    }

    private Brush TintBrush(HighlightTint tint) => (Brush)FindResource(tint switch
    {
        HighlightTint.Sage => "WlMarkSage",
        HighlightTint.Coral => "WlMarkCoral",
        HighlightTint.Neutral => "WlMarkNeutral",
        _ => "WlMarkAmber"
    });

    private Brush TintDot(HighlightTint tint) => (Brush)FindResource(tint switch
    {
        HighlightTint.Sage => "WlMarkSageSolid",
        HighlightTint.Coral => "WlMarkCoralSolid",
        HighlightTint.Neutral => "WlMarkNeutralSolid",
        _ => "WlMarkAmberSolid"
    });

    // ── Selection ────────────────────────────────────────────────────────────

    /// <summary>
    /// What was selected, frozen at the moment it was read.
    /// </summary>
    /// <remarks>
    /// Every action the reader can start from a selection runs against one of these
    /// rather than against <c>Canvas.Selection</c>. A live <see cref="TextSelection"/>
    /// belongs to the control that owns the caret, and opening a context menu moves
    /// focus to the menu's popup — which is why «Выделить» and «Создать карточку» could
    /// be pressed on visibly selected text and do nothing at all. Plain numbers and a
    /// string cannot be invalidated by focus, by a relayout, or by the reader clicking
    /// somewhere else while a modal editor is open.
    /// </remarks>
    private sealed record ReaderSelection(
        string ProjectId,
        string Text,
        int Start,
        int End,
        int BlockIndex,
        int ReaderPosition)
    {
        public int Length => End - Start;

        /// <summary>A fresh anchor for this selection. Never shared between two stored marks.</summary>
        public ReadingAnchor ToAnchor() => new()
        {
            Start = Start,
            Length = Length,
            Quote = Text,
            BlockIndex = BlockIndex
        };
    }

    /// <summary>Freezes whatever is selected right now, or null when nothing usable is.</summary>
    private ReaderSelection? CaptureSelection()
    {
        if (_document is null || _project is null)
        {
            return null;
        }

        var selection = Canvas.Selection;
        if (selection is null || selection.IsEmpty)
        {
            return null;
        }

        var start = _document.OffsetOf(selection.Start);
        var end = _document.OffsetOf(selection.End);

        // A backwards drag hands back its ends in the order they were made.
        if (end < start)
        {
            (start, end) = (end, start);
        }

        start = Math.Clamp(start, 0, _document.Length);
        end = Math.Clamp(end, 0, _document.Length);

        if (end <= start)
        {
            return null;
        }

        var quote = _document.Text[start..end];
        if (string.IsNullOrWhiteSpace(quote))
        {
            return null;
        }

        return new ReaderSelection(
            _project.Id,
            quote,
            start,
            end,
            BlockIndexAt(start),
            _project.Position);
    }

    private int BlockIndexAt(int offset)
    {
        if (_document is null)
        {
            return 0;
        }

        var index = 0;
        for (var i = 0; i < _document.BlockStarts.Count; i++)
        {
            if (_document.BlockStarts[i] <= offset)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    /// <summary>
    /// Checks a snapshot is still usable, and says so in the status bar when it is not.
    /// </summary>
    /// <remarks>
    /// A snapshot belonging to a different project is refused rather than applied to the
    /// book that happens to be open: closing one book and opening another while a menu
    /// was up must not put a highlight at those offsets in the new one.
    /// </remarks>
    private bool Usable([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] ReaderSelection? selection)
    {
        if (selection is not null && selection.ProjectId == _project?.Id)
        {
            return true;
        }

        Announce(Strings.Reader_SelectFragment);
        return false;
    }

    // ── Actions ──────────────────────────────────────────────────────────────

    // The toolbar reads the selection as it stands; the context menu hands over the
    // snapshot it took when it opened. Both arrive here as a plain value, and neither
    // path reaches for a live TextSelection after focus has moved on — which is what
    // made these actions silently do nothing when started from the menu.

    /// <summary>The colour «Выделить» paints with, wherever it is pressed.</summary>
    private HighlightTint _highlightTint = HighlightTint.Amber;

    private void Highlight_Click(object sender, RoutedEventArgs e) =>
        AddHighlight(_highlightTint, CaptureSelection());

    /// <summary>The four colours, as a menu under the toolbar's chevron.</summary>
    private void HighlightColour_Click(object sender, RoutedEventArgs e)
    {
        var selection = CaptureSelection();
        var menu = new ContextMenu
        {
            Style = TryFindResource("WlContextMenu") as Style,
            PlacementTarget = HighlightButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };

        foreach (var (header, tint) in TintChoices())
        {
            menu.Items.Add(TintItem(header, tint, selection));
        }

        menu.IsOpen = true;
    }

    private static (string Header, HighlightTint Tint)[] TintChoices() =>
    [
        (Strings.Reader_TintAmber, HighlightTint.Amber),
        (Strings.Reader_TintSage, HighlightTint.Sage),
        (Strings.Reader_TintCoral, HighlightTint.Coral),
        (Strings.Reader_TintNeutral, HighlightTint.Neutral)
    ];

    private void SetHighlightTint(HighlightTint tint)
    {
        _highlightTint = tint;
        if (HighlightSwatch is not null)
        {
            HighlightSwatch.Fill = TintDot(tint);
        }
    }

    private void AddHighlight(HighlightTint tint, ReaderSelection? selection)
    {
        if (_project is null || !Usable(selection))
        {
            return;
        }

        var anchor = selection.ToAnchor();

        // Highlighting the same passage twice recolours it rather than stacking two
        // marks the reader would then have to delete one at a time.
        var existing = _project.Highlights.FirstOrDefault(mark =>
            mark.Anchor.Start == anchor.Start && mark.Anchor.Length == anchor.Length);

        if (existing is not null)
        {
            existing.Tint = tint;
        }
        else
        {
            _project.Highlights.Add(new Highlight { Anchor = anchor, Tint = tint });
        }

        Paint(anchor, tint);
        Commit(Strings.Reader_FragmentHighlighted);
    }

    private void Annotate_Click(object sender, RoutedEventArgs e) => AddAnnotation(CaptureSelection());

    private void AddAnnotation(ReaderSelection? selection)
    {
        if (_project is null || !Usable(selection))
        {
            return;
        }

        var editor = new AnnotationEditorWindow(selection.Text) { Owner = Window.GetWindow(this) };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        // Re-checked after the modal: the reader may have closed the book behind it.
        if (_project is null || _project.Id != selection.ProjectId)
        {
            return;
        }

        var anchor = selection.ToAnchor();

        _project.Annotations.Add(new Annotation
        {
            Anchor = anchor,
            Note = editor.Note,
            Tint = editor.Tint,
            Tag = editor.TagText
        });

        Paint(anchor, editor.Tint);
        ShowPanelTab(PanelTab.Annotations);
        Commit(Strings.Reader_AnnotationSaved);
    }

    private void Card_Click(object sender, RoutedEventArgs e) =>
        CreateCard(CaptureSelection(), useAi: false);

    private void CreateCard(ReaderSelection? selection, bool useAi)
    {
        if (_project is null || !Usable(selection))
        {
            return;
        }

        var editor = new StudyCardEditorWindow(selection.Text, _drafts) { Owner = Window.GetWindow(this) };

        if (useAi)
        {
            editor.StartWithAiDraft();
        }

        if (editor.ShowDialog() != true)
        {
            return;
        }

        if (_project is null || _project.Id != selection.ProjectId)
        {
            return;
        }

        _project.Cards.Add(new StudyCard
        {
            Front = editor.Front,
            Back = editor.Back,
            Source = selection.ToAnchor(),
            DraftedByAi = editor.UsedAi
        });

        ShowPanelTab(PanelTab.Cards);
        Commit(Strings.Reader_CardCreated);
    }

    private void Bookmark_Click(object sender, RoutedEventArgs e) => AddBookmark(CaptureSelection());

    private void AddBookmark(ReaderSelection? selection)
    {
        if (_project is null || _document is null)
        {
            return;
        }

        // A bookmark is about where the reader is, so it works with nothing selected —
        // but a selection is a more precise statement of where than the viewport is.
        var offset = selection is not null && selection.ProjectId == _project.Id
            ? selection.Start
            : VisiblePosition();

        _project.Bookmarks.Add(new Bookmark
        {
            Offset = offset,
            Fraction = ReadingAnchorResolver.Fraction(offset, _document.Length),
            Preview = _document.Preview(offset)
        });

        ShowPanelTab(PanelTab.Bookmarks);
        Commit(Strings.Reader_BookmarkAdded);
    }

    /// <summary>
    /// The one ending shared by every action that changes the project.
    /// </summary>
    /// <remarks>
    /// Panel, counts, disk and acknowledgement in one place, in that order. The panel
    /// used to be redrawn as a side effect of <c>TabX.IsChecked = true</c>, which fires
    /// <c>Checked</c> only when the tab actually changes — so adding a second annotation
    /// while the annotations tab was already selected updated nothing, and the reader
    /// had to leave the section and come back to see their own note. Refreshing here
    /// rather than through a toggle's event is what makes "it appears immediately" a
    /// property of the action instead of an accident of which tab was open.
    /// </remarks>
    private void Commit(string? announcement = null)
    {
        RenderPanel();
        RenderSummary();
        SaveSettings();

        if (announcement is not null)
        {
            Announce(announcement);
        }
    }

    /// <summary>Selects a panel tab and renders it, whether or not the selection changed.</summary>
    private void ShowPanelTab(PanelTab tab)
    {
        _tab = tab;

        _suppressPanelEvents = true;
        try
        {
            TabAnnotations.IsChecked = tab == PanelTab.Annotations;
            TabBookmarks.IsChecked = tab == PanelTab.Bookmarks;
            TabCards.IsChecked = tab == PanelTab.Cards;
        }
        finally
        {
            _suppressPanelEvents = false;
        }
    }

    /// <summary>
    /// Confirms an action in the status bar rather than with a popup.
    /// </summary>
    /// <remarks>
    /// A reader is reading. A toast over the text would be the single most intrusive
    /// thing on the surface, so the acknowledgement goes where the counts already
    /// live and is replaced by them a moment later.
    /// </remarks>
    private void Announce(string message)
    {
        Controls.Type.SetTracked(SummaryText, message);
        Motion.Reveal(SummaryText, offset: 0);

        // Restarted rather than queued, so two actions in a row leave one pending
        // restore rather than two, and closing the book cancels it outright.
        _announceTimer.Stop();
        _announceTimer.Start();
    }

    // ── Panel ────────────────────────────────────────────────────────────────

    private void PanelTab_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _suppressPanelEvents)
        {
            return;
        }

        _tab = sender switch
        {
            _ when ReferenceEquals(sender, TabBookmarks) => PanelTab.Bookmarks,
            _ when ReferenceEquals(sender, TabCards) => PanelTab.Cards,
            _ => PanelTab.Annotations
        };

        RenderPanel();
    }

    private void PanelToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        ApplyPanelVisibility(reveal: PanelToggle.IsChecked == true);
    }

    /// <summary>
    /// Steps the marks panel aside when there is not enough room for it and the text.
    /// </summary>
    /// <remarks>
    /// The same rule the navigation rail follows, for the same reason. The panel was a
    /// fixed 340 px column beside a star column with no floor, so narrowing the window
    /// took the width out of the reading canvas until the book itself was a few
    /// characters wide and then gone — the panel was the last thing standing on a
    /// surface whose entire job is to show text. Below the threshold the panel yields;
    /// the toggle's state is untouched, so widening the window brings it back exactly
    /// as the reader left it.
    /// </remarks>
    private void Reader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || !IsInitialized)
        {
            return;
        }

        var roomForPanel = e.NewSize.Width >= PanelWidth + MinimumTextWidth;
        if (roomForPanel == _hasRoomForPanel)
        {
            return;
        }

        _hasRoomForPanel = roomForPanel;
        ApplyPanelVisibility(reveal: false);
    }

    private void ApplyPanelVisibility(bool reveal)
    {
        var open = PanelToggle.IsChecked == true && _hasRoomForPanel;

        Panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PanelColumn.Width = open ? new GridLength(PanelWidth) : new GridLength(0);

        if (open && reveal)
        {
            Motion.Reveal(Panel, offset: 0);
        }
    }

    private void RenderPanel()
    {
        MarksList.Children.Clear();

        if (_project is null)
        {
            return;
        }

        var rendered = _tab switch
        {
            PanelTab.Bookmarks => RenderBookmarks(),
            PanelTab.Cards => RenderCards(),
            _ => RenderAnnotations()
        };

        PanelEmpty.Visibility = rendered == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (rendered == 0)
        {
            (PanelEmptyTitle.Text, PanelEmptyHint.Text) = _tab switch
            {
                PanelTab.Bookmarks => (Strings.Reader_BookmarksEmptyTitle,
                    Strings.Reader_BookmarksEmptyHint),
                PanelTab.Cards => (Strings.Reader_CardsEmptyTitle,
                    Strings.Reader_CardsEmptyHint),
                _ => (Strings.Reader_AnnotationsEmptyTitle,
                    Strings.Reader_AnnotationsEmptyHint)
            };
        }

        Motion.RevealSequence(MarksList.Children.OfType<FrameworkElement>(), maxSteps: 4);
    }

    private int RenderAnnotations()
    {
        var annotations = _project!.Annotations.OrderBy(item => item.Anchor.Start).ToList();

        foreach (var annotation in annotations)
        {
            var row = NewRow(() => GoTo(annotation.Anchor));

            var body = new StackPanel();

            body.Children.Add(Header(
                TintDot(annotation.Tint),
                annotation.CreatedAt,
                () =>
                {
                    _project.Annotations.Remove(annotation);
                    Unpaint(annotation.Anchor);
                    Commit();
                },
                Strings.Reader_DeleteAnnotation));

            var quote = new Border { Style = (Style)FindResource("WlQuoteBlock"), Margin = new Thickness(0, 8, 0, 0) };
            quote.Child = new TextBlock
            {
                Text = Shorten(annotation.Anchor.Quote, 190),
                Style = (Style)FindResource("WlQuoteText")
            };
            body.Children.Add(quote);

            if (!string.IsNullOrWhiteSpace(annotation.Note))
            {
                body.Children.Add(new TextBlock
                {
                    Text = annotation.Note,
                    Style = (Style)FindResource("WlNoteText"),
                    Margin = new Thickness(0, 10, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(annotation.Tag))
            {
                body.Children.Add(Badge(annotation.Tag!));
            }

            if (IsDetached(annotation.Anchor))
            {
                body.Children.Add(DetachedNote());
            }

            row.Child = body;
            MarksList.Children.Add(row);
        }

        return annotations.Count;
    }

    private int RenderBookmarks()
    {
        var bookmarks = _project!.Bookmarks.OrderBy(item => item.Offset).ToList();

        foreach (var bookmark in bookmarks)
        {
            var row = NewRow(() => GoToOffset(bookmark.Offset));
            var body = new StackPanel();

            body.Children.Add(Header(
                (Brush)FindResource("WlBrand"),
                bookmark.CreatedAt,
                () =>
                {
                    _project.Bookmarks.Remove(bookmark);
                    Commit();
                },
                Strings.Reader_DeleteBookmark,
                $"{(int)Math.Round(bookmark.Fraction * 100)}%"));

            body.Children.Add(new TextBlock
            {
                Text = bookmark.DisplayTitle,
                Style = (Style)FindResource("WlNoteText"),
                Margin = new Thickness(0, 8, 0, 0)
            });

            row.Child = body;
            MarksList.Children.Add(row);
        }

        return bookmarks.Count;
    }

    private int RenderCards()
    {
        var cards = _project!.Cards.OrderByDescending(item => item.CreatedAt).ToList();

        foreach (var card in cards)
        {
            var row = NewRow(() =>
            {
                if (card.Source is { } source)
                {
                    GoTo(source);
                }
            });

            var body = new StackPanel();

            body.Children.Add(Header(
                (Brush)FindResource("WlTextMuted"),
                card.CreatedAt,
                () =>
                {
                    _project.Cards.Remove(card);
                    Commit();
                },
                Strings.Reader_DeleteCard,
                card.DraftedByAi ? "AI" : null));

            body.Children.Add(new TextBlock
            {
                Text = card.Front,
                Style = (Style)FindResource("WlNoteText"),
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 8, 0, 0)
            });

            body.Children.Add(new TextBlock
            {
                Text = Shorten(card.Back, 220),
                Style = (Style)FindResource("WlQuoteText"),
                FontStyle = FontStyles.Normal,
                Margin = new Thickness(0, 6, 0, 0)
            });

            var edit = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("WlTextButton"),
                Content = Strings.Reader_EditCard,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Margin = new Thickness(-6, 6, 0, 0)
            };

            edit.Click += (_, args) =>
            {
                args.Handled = true;
                EditCard(card);
            };

            body.Children.Add(edit);

            row.Child = body;
            MarksList.Children.Add(row);
        }

        return cards.Count;
    }

    private void EditCard(StudyCard card)
    {
        var editor = new StudyCardEditorWindow(card.Source?.Quote ?? string.Empty, _drafts)
        {
            Owner = Window.GetWindow(this)
        };

        editor.Prefill(card.Front, card.Back);

        if (editor.ShowDialog() != true)
        {
            return;
        }

        card.Front = editor.Front;
        card.Back = editor.Back;
        card.ModifiedAt = DateTimeOffset.Now;
        card.DraftedByAi = card.DraftedByAi || editor.UsedAi;

        Commit();
    }

    private Border NewRow(Action activate)
    {
        var row = new Border { Style = (Style)FindResource("WlMarkRow") };
        row.MouseLeftButtonUp += (_, _) => activate();
        return row;
    }

    private FrameworkElement Header(
        Brush dot,
        DateTimeOffset when,
        Action delete,
        string deleteTooltip,
        string? badge = null)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = dot,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0)
        };

        var meta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var date = new TextBlock { Style = (Style)FindResource("WlMonoLabel") };
        Controls.Type.SetTracked(date, when.ToString("d MMM yyyy").ToUpperInvariant());
        date.Foreground = (Brush)FindResource("WlTextMuted");
        meta.Children.Add(date);

        if (badge is not null)
        {
            var chip = new Border { Style = (Style)FindResource("WlNoteBadge"), Margin = new Thickness(8, 0, 0, 0) };
            var chipText = new TextBlock { Style = (Style)FindResource("WlMonoLabel") };
            Controls.Type.SetTracked(chipText, badge);
            chipText.Foreground = (Brush)FindResource("WlTextMuted");
            chip.Child = chipText;
            meta.Children.Add(chip);
        }

        var remove = new System.Windows.Controls.Button
        {
            Style = (Style)FindResource("WlIconButton"),
            Width = 26,
            Height = 26,
            ToolTip = deleteTooltip,
            Content = new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("WlIconSm"),
                Data = (Geometry)FindResource("WlIconTrash"),
                Stroke = (Brush)FindResource("WlTextMuted")
            }
        };

        AutomationProperties.SetName(remove, deleteTooltip);
        remove.Click += (_, args) =>
        {
            args.Handled = true;
            delete();
        };

        Grid.SetColumn(mark, 0);
        Grid.SetColumn(meta, 1);
        Grid.SetColumn(remove, 2);
        header.Children.Add(mark);
        header.Children.Add(meta);
        header.Children.Add(remove);
        return header;
    }

    private FrameworkElement Badge(string tag)
    {
        var badge = new Border
        {
            Style = (Style)FindResource("WlNoteBadge"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Margin = new Thickness(0, 9, 0, 0)
        };

        var text = new TextBlock { Style = (Style)FindResource("WlMonoLabel") };
        Controls.Type.SetTracked(text, tag.ToUpperInvariant());
        text.Foreground = (Brush)FindResource("WlTextMuted");
        badge.Child = text;
        return badge;
    }

    private FrameworkElement DetachedNote()
    {
        var text = new TextBlock
        {
            Style = (Style)FindResource("WlCaption"),
            Text = Strings.Reader_DetachedMarkNote,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        text.Foreground = (Brush)FindResource("WlWarning");
        return text;
    }

    private bool IsDetached(ReadingAnchor anchor) =>
        _document is not null && !ReadingAnchorResolver.Resolve(_document.Text, anchor).IsPlaced;

    private void Unpaint(ReadingAnchor anchor)
    {
        if (_document is null || _project is null)
        {
            return;
        }

        _document.RangeFor(anchor.Start, anchor.Length)
            ?.ApplyPropertyValue(TextElement.BackgroundProperty, null);

        // Another mark may cover the same words; repainting restores whichever of
        // them is still there rather than leaving a hole in an overlapping passage.
        ApplyMarks();
    }

    private static string Shorten(string text, int max)
    {
        var clean = text.Replace('\n', ' ').Replace('\t', ' ').Trim();
        clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s{2,}", " ");
        return clean.Length <= max ? clean : clean[..max].TrimEnd() + "…";
    }

    // ── Navigation ───────────────────────────────────────────────────────────

    private void GoTo(ReadingAnchor anchor)
    {
        if (_document is null)
        {
            return;
        }

        var resolution = ReadingAnchorResolver.Resolve(_document.Text, anchor);
        if (!resolution.IsPlaced)
        {
            Announce(Strings.Reader_FragmentNotFound);
            return;
        }

        GoToOffset(resolution.Start);

        // Selecting the passage on arrival is what makes the jump land somewhere
        // rather than merely near somewhere.
        if (_document.RangeFor(resolution.Start, resolution.Length) is { } range)
        {
            Canvas.Selection.Select(range.Start, range.End);
        }
    }

    private void GoToOffset(int offset) => GoToOffset(offset, lead: true);

    /// <summary>
    /// Shows the page holding <paramref name="offset"/> and brings that character into view.
    /// </summary>
    /// <param name="lead">Whether to leave a third of a viewport above the target when the page is taller than the window.</param>
    private void GoToOffset(int offset, bool lead)
    {
        if (_document is null)
        {
            return;
        }

        offset = Math.Clamp(offset, 0, _document.Length);
        var page = _pagination.PageAt(offset);
        if (page != _page || !_document.IsRendered(offset))
        {
            ShowPage(page, focus: offset > _pagination.OffsetOfPage(page) ? offset : null, lead: lead);
            return;
        }

        ScrollToCharacter(offset, lead);
    }

    /// <summary>
    /// Renders one page of the book and makes it the reader's position.
    /// </summary>
    /// <param name="focus">A character on the page to scroll to; null for the top of the page.</param>
    /// <param name="fromEnd">Show the bottom of the page (turning back through a tall page).</param>
    private void ShowPage(int page, int? focus = null, bool fromEnd = false, bool lead = true, bool animate = true)
    {
        if (_document is null)
        {
            return;
        }

        var clamped = Math.Clamp(page, 1, _pagination.PageCount);
        var start = _pagination.OffsetOfPage(clamped);
        var end = clamped < _pagination.PageCount ? _pagination.OffsetOfPage(clamped + 1) : _document.Length;

        var forward = clamped >= _page;
        _page = clamped;
        _edgePushes = 0;

        // One page of objects instead of the whole book: this is why opening, resizing and
        // every typography change are immediate now.
        _document.Render(start, Math.Max(start + 1, end));
        ApplyMarks();
        RenderRunningChapter(start);
        RenderFolio();

        _restoringPosition = true;
        CanvasScroll.ScrollToVerticalOffset(0);

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (_document is null || _page != clamped)
                {
                    return;
                }

                if (focus is { } target)
                {
                    ScrollToCharacter(target, lead);
                }
                else if (fromEnd)
                {
                    CanvasScroll.ScrollToEnd();
                }

                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => _restoringPosition = false));
            }));

        if (animate)
        {
            Motion.Reveal(PageSheet, offset: 0);
            TurnSlide(forward);
        }

        var position = focus ?? start;
        RenderProgress(position);
        RenderPage(position, force: true);
    }

    /// <summary>A short slide in the direction of the turn, the way a page moves under a hand.</summary>
    private void TurnSlide(bool forward)
    {
        if (!Motion.IsEnabled)
        {
            return;
        }

        var shift = PageFrame.RenderTransform as TranslateTransform;
        if (shift is null || shift.IsFrozen)
        {
            shift = new TranslateTransform();
            PageFrame.RenderTransform = shift;
        }

        shift.BeginAnimation(
            TranslateTransform.XProperty,
            new System.Windows.Media.Animation.DoubleAnimation(forward ? 18 : -18, 0, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
            });
    }

    private void ScrollToCharacter(int offset, bool lead)
    {
        if (_document is null)
        {
            return;
        }

        try
        {
            var rect = _document.PointerAt(offset).GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty)
            {
                return;
            }

            var origin = Canvas.TranslatePoint(new Point(0, rect.Top), CanvasScroll);
            var leadHeight = lead ? CanvasScroll.ViewportHeight / 3 : 24;
            _restoringPosition = true;
            CanvasScroll.ScrollToVerticalOffset(Math.Max(0, CanvasScroll.VerticalOffset + origin.Y - leadHeight));
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => _restoringPosition = false));
        }
        catch (InvalidOperationException)
        {
            // Layout not ready yet; the page is already showing.
        }
    }

    /// <summary>The chapter the page belongs to, for the right side of the running head.</summary>
    private void RenderRunningChapter(int pageStart)
    {
        if (_document is null)
        {
            RunningChapter.Text = string.Empty;
            return;
        }

        var chapter = string.Empty;
        foreach (var heading in _document.Headings)
        {
            if (heading.Offset > pageStart + 1)
            {
                break;
            }

            chapter = heading.Title;
        }

        RunningChapter.Text = chapter;
    }

    private void RenderFolio()
    {
        FolioText.Text = $"— {_page} —";
        FolioOf.Text = $"СТРАНИЦА {_page} ИЗ {_pagination.PageCount}";
        AutomationProperties.SetName(Folio, string.Format(Strings.Reader_PageOf, _page, _pagination.PageCount));
    }

    /// <summary>
    /// The offset of the first character visible at the top of the viewport.
    /// </summary>
    /// <remarks>
    /// The page start when the page fits on screen, otherwise the character under the top
    /// edge of the viewport. Only answerable once WPF has laid the page out; until then the last
    /// known position is the honest answer, since the reader has not moved.
    /// </remarks>
    private int VisiblePosition()
    {
        if (_document is null)
        {
            return 0;
        }

        var pageStart = _pagination.OffsetOfPage(Math.Max(1, _page));
        if (CanvasScroll.VerticalOffset < 1 || !Canvas.IsMeasureValid || !Canvas.IsArrangeValid)
        {
            return _page > 0 ? pageStart : _project?.Position ?? 0;
        }

        try
        {
            var top = CanvasScroll.TranslatePoint(new Point(0, 0), Canvas);
            var pointer = Canvas.GetPositionFromPoint(new Point(12, Math.Max(0, top.Y + 8)), snapToText: true);
            return pointer is null ? pageStart : Math.Max(pageStart, _document.OffsetOf(pointer));
        }
        catch (InvalidOperationException)
        {
            return pageStart;
        }
    }

    private void Canvas_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_document is null || _restoringPosition || Math.Abs(e.VerticalChange) < 0.5)
        {
            return;
        }

        RenderProgress(VisiblePosition());

        // Debounced: scrolling fires continuously and the position is only interesting
        // once the reader has stopped somewhere.
        _positionTimer.Stop();
        _positionTimer.Start();
    }

    /// <summary>
    /// The wheel scrolls a tall page, and turns the page once it is pushed past either edge.
    /// </summary>
    /// <remarks>
    /// A page that fits the window turns on one notch, like flicking a page. A page taller than
    /// the window scrolls first; at its edge it takes a second push to turn, so the reader who
    /// is still reading the last lines is not thrown onto the next page by the same gesture.
    /// A short cool-down keeps a trackpad's momentum from turning five pages at once.
    /// </remarks>
    private void Canvas_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_document is null || (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            return;
        }

        var down = e.Delta < 0;
        var atBottom = CanvasScroll.VerticalOffset >= CanvasScroll.ScrollableHeight - 1;
        var atTop = CanvasScroll.VerticalOffset <= 1;

        if ((down && !atBottom) || (!down && !atTop))
        {
            _edgePushes = 0;
            return;
        }

        e.Handled = true;
        if (DateTime.UtcNow - _lastTurn < TimeSpan.FromMilliseconds(320))
        {
            return;
        }

        if (CanvasScroll.ScrollableHeight > 1 && ++_edgePushes < 2)
        {
            return;
        }

        if (down && _page < _pagination.PageCount)
        {
            TurnTo(_page + 1, fromEnd: false);
        }
        else if (!down && _page > 1)
        {
            TurnTo(_page - 1, fromEnd: true);
        }
    }

    private void CanvasScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            ApplySheetWidth();
        }
    }

    /// <summary>
    /// Sizes the sheet to the reader's measure, or to the window when the window is narrower.
    /// </summary>
    private void ApplySheetWidth()
    {
        var measure = _project?.Typography.ContentWidth ?? 720;
        var padding = PageSheet.Padding.Left + PageSheet.Padding.Right;
        var available = Math.Max(320, CanvasScroll.ActualWidth - 2 * SidePreviousButton.Width - 24);
        var width = Math.Min(measure + padding, available);
        PageFrame.Width = width;
    }

    private void SavePosition()
    {
        if (_project is null || _document is null || _library is null)
        {
            return;
        }

        var position = VisiblePosition();
        if (position == _project.Position)
        {
            return;
        }

        _project.Position = position;
        _project.Progress = ReadingAnchorResolver.Fraction(position, _document.Length);
        _project.LastOpenedAt = DateTimeOffset.Now;
        SaveSettings();
        RenderSummary();
    }

    private void RenderProgress(int position)
    {
        if (_document is null)
        {
            return;
        }

        var fraction = ReadingAnchorResolver.Fraction(position, _document.Length);
        Controls.Type.SetTracked(ProgressText, $"{(int)Math.Round(fraction * 100)}%");
        ProgressFill.Width = 72 * fraction;

        var block = BlockIndexAt(position) + 1;
        Controls.Type.SetTracked(
            LocationText,
            _document.BlockCount > 0 ? string.Format(Strings.Reader_ParagraphOf, block, _document.BlockCount) : string.Empty);
    }

    // ── Pages ────────────────────────────────────────────────────────────────

    /// <summary>Puts the current page in the toolbar without fighting the reader for the box.</summary>
    /// <remarks>
    /// The box is left alone while it has focus, except after a navigation the reader just
    /// asked for — overwriting a half-typed page number is how a jump-to field becomes unusable.
    /// </remarks>
    private void RenderPage(int position, bool force = false)
    {
        var page = _page > 0 ? _page : _pagination.PageAt(position);

        // Plain Text, not Controls.Type tracking: tracking spaces the digits of "367" apart.
        PageCountText.Text = $"/ {_pagination.PageCount}";

        PreviousPageButton.IsEnabled = page > 1;
        NextPageButton.IsEnabled = page < _pagination.PageCount;
        SidePreviousButton.IsEnabled = page > 1;
        SideNextButton.IsEnabled = page < _pagination.PageCount;

        var unchanged = page == _renderedPage;
        _renderedPage = page;

        if (!force && (unchanged || PageBox.IsKeyboardFocusWithin))
        {
            return;
        }

        PageBox.Text = page.ToString();
    }

    /// <summary>The page the reader is on.</summary>
    private int CurrentPage => _page > 0 ? _page : _pagination.PageAt(VisiblePosition());

    /// <summary>
    /// Moves the reader to a page and records its first character as the position.
    /// </summary>
    /// <remarks>
    /// Saved at once rather than left to the scroll handler, because a page turn is an explicit
    /// statement about where the reader wants to be and should survive the application closing
    /// a moment later.
    /// </remarks>
    private void GoToPage(int page) => TurnTo(page, fromEnd: false, announce: true);

    private void TurnTo(int page, bool fromEnd, bool announce = false)
    {
        if (_document is null || _project is null)
        {
            return;
        }

        var clamped = Math.Clamp(page, 1, _pagination.PageCount);
        _lastTurn = DateTime.UtcNow;
        ShowPage(clamped, fromEnd: fromEnd);

        var offset = _pagination.OffsetOfPage(clamped);
        _project.Position = offset;
        _project.Progress = ReadingAnchorResolver.Fraction(offset, _document.Length);
        _project.LastOpenedAt = DateTimeOffset.Now;
        SaveSettings();

        if (announce)
        {
            Announce(string.Format(Strings.Reader_PageOf, clamped, _pagination.PageCount));
        }
    }

    /// <summary>Turns back one page. Public because the shell binds a shortcut to it.</summary>
    public void GoToPreviousPage()
    {
        if (CurrentPage > 1)
        {
            TurnTo(CurrentPage - 1, fromEnd: false, announce: false);
        }
    }

    /// <summary>Turns forward one page. Public because the shell binds a shortcut to it.</summary>
    public void GoToNextPage()
    {
        if (CurrentPage < _pagination.PageCount)
        {
            TurnTo(CurrentPage + 1, fromEnd: false, announce: false);
        }
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e) => GoToPreviousPage();

    private void NextPage_Click(object sender, RoutedEventArgs e) => GoToNextPage();

    private void PageBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
        {
            return;
        }

        e.Handled = true;
        CommitPageBox();

        // Focus goes back to the text, because the reason for typing a page number is to
        // read that page.
        Canvas.Focus();
    }

    private void PageBox_LostFocus(object sender, RoutedEventArgs e) => CommitPageBox();

    /// <summary>
    /// Acts on whatever is in the page box, and puts the real page back when it is not a page.
    /// </summary>
    private void CommitPageBox()
    {
        if (_document is null)
        {
            return;
        }

        if (int.TryParse(PageBox.Text?.Trim(), out var page) && _pagination.IsValidPage(page))
        {
            if (page != CurrentPage)
            {
                GoToPage(page);
                return;
            }
        }

        RenderPage(_pagination.OffsetOfPage(CurrentPage), force: true);
    }

    private void RenderSummary()
    {
        if (_project is null)
        {
            return;
        }

        Controls.Type.SetTracked(SummaryText, _project.Summary().ToUpperInvariant());
    }

    // ── Typography ───────────────────────────────────────────────────────────

    private void RenderTypographyControls(ReaderTypography typography)
    {
        _suppressTypographyEvents = true;
        try
        {
            SpacingSlider.Value = typography.LineSpacing;
            WidthSlider.Value = typography.ContentWidth;
            Controls.Type.SetTracked(FontSizeText, ((int)typography.FontSize).ToString());
        }
        finally
        {
            _suppressTypographyEvents = false;
        }
    }

    private void FontSmaller_Click(object sender, RoutedEventArgs e) => AdjustFont(-1);

    private void FontLarger_Click(object sender, RoutedEventArgs e) => AdjustFont(+1);

    private void AdjustFont(double delta)
    {
        if (_project is null)
        {
            return;
        }

        _project.Typography.FontSize = Math.Clamp(_project.Typography.FontSize + delta, 12, 32);
        Controls.Type.SetTracked(FontSizeText, ((int)_project.Typography.FontSize).ToString());
        ApplyTypography();
    }

    private void Spacing_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTypographyEvents || _project is null)
        {
            return;
        }

        _project.Typography.LineSpacing = e.NewValue;
        ApplyTypography();
    }

    private void Width_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressTypographyEvents || _project is null)
        {
            return;
        }

        _project.Typography.ContentWidth = e.NewValue;

        // Measure touches nothing but the sheet: it only has to be told how wide to be,
        // and only one page has to be laid out again.
        ApplySheetWidth();
        SaveSettings();
    }

    /// <summary>
    /// Re-sets the reader's typography on the page that is open.
    /// </summary>
    /// <remarks>
    /// Type size, leading and measure are properties of the reader, not of the book, and only
    /// one page is rendered — so a change re-lays out that page and nothing else. The page stays
    /// the same page: its division is a function of the text, not of the type.
    /// </remarks>
    private void ApplyTypography()
    {
        if (_project is null || _document is null)
        {
            return;
        }

        _document.ApplyTypography(_project.Typography);
        ApplyComfort();
        ApplySheetWidth();
        SaveSettings();
    }

    // ── Canvas interaction ───────────────────────────────────────────────────

    /// <summary>
    /// Double-clicking a word offers it to the dictionary.
    /// </summary>
    /// <remarks>
    /// The same gesture, the same normalisation and the same destination as in the
    /// editor. A reader meeting an unfamiliar word is the case the dictionary exists
    /// for, so it must not require a different move here than it does there.
    /// </remarks>
    private void Canvas_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CaptureSelection() is not { } selection)
        {
            return;
        }

        var word = WordNavigation.Normalize(selection.Text);
        if (word is null)
        {
            return;
        }

        RememberWord(word, selection.Start);
        Announce(string.Format(Strings.Reader_WordForDictionary, word.ToUpperInvariant()));
    }

    private void RememberWord(string word, int offset)
    {
        if (_project is null || _document is null)
        {
            return;
        }

        _project.Words.RemoveAll(existing =>
            string.Equals(existing.Word, word, StringComparison.CurrentCultureIgnoreCase));

        _project.Words.Insert(0, new InterestingWord { Word = word, Offset = offset });

        // A reading list of words is a trail, not an archive: the last fifty are
        // useful, the five hundredth is noise in a file that has to load quickly.
        if (_project.Words.Count > 50)
        {
            _project.Words.RemoveRange(50, _project.Words.Count - 50);
        }

        SaveSettings();
    }

    /// <summary>
    /// Fills the reader's one context menu, against the selection as it stands now.
    /// </summary>
    /// <remarks>
    /// The menu object itself is created in the constructor and never replaced, because
    /// a <see cref="RichTextBox"/> whose <c>ContextMenu</c> is null when this event is
    /// raised gets the framework's built-in editor menu instead — the class handler on
    /// <c>TextBoxBase</c> runs ahead of this one. Refilling a menu that already exists
    /// means there is exactly one menu system in the reader and the first right-click
    /// shows the same thing as the tenth.
    ///
    /// The selection is captured here, once, and every item closes over that snapshot.
    /// By the time an item is clicked the popup has taken focus and the live selection
    /// is no longer something to rely on.
    /// </remarks>
    private void Canvas_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Canvas.ContextMenu;
        if (menu is null || _document is null || _project is null)
        {
            // Nothing is open. Suppressing the event is what keeps Windows' own
            // Cut/Copy/Paste from appearing over an empty reading surface.
            e.Handled = true;
            return;
        }

        // Taken once, here, and closed over by every item below. Nothing on this menu
        // ever consults the live selection again.
        var selection = CaptureSelection();
        var hasSelection = selection is not null;

        menu.Items.Clear();

        // «Выделить» does what the toolbar button does — paints at once in the current
        // colour. It used to be a parent of four colour items, but the menu style has no
        // submenu, so the click opened nothing and nothing was highlighted.
        var highlight = new MenuItem
        {
            Header = Strings.Reader_Highlight,
            IsEnabled = hasSelection,
            Style = TryFindResource("WlMenuItem") as Style,
            Icon = Swatch(_highlightTint)
        };
        highlight.Click += (_, _) => AddHighlight(_highlightTint, selection);
        menu.Items.Add(highlight);
        menu.Items.Add(TintRow(selection, hasSelection, menu));

        menu.Items.Add(Action(Strings.Reader_AddAnnotation, hasSelection, () => AddAnnotation(selection)));
        menu.Items.Add(Action(Strings.Reader_CreateCard, hasSelection, () => CreateCard(selection, useAi: false)));

        if (_drafts?.IsAvailable == true)
        {
            menu.Items.Add(Action(
                Strings.Reader_CreateCardAi,
                hasSelection,
                () => CreateCard(selection, useAi: true)));
        }

        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        menu.Items.Add(Action(Strings.Reader_AddBookmark, true, () => AddBookmark(selection)));

        var word = selection is null ? null : WordNavigation.Normalize(selection.Text);
        if (word is not null)
        {
            menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
            menu.Items.Add(Action(string.Format(Strings.Reader_OpenInDictionary, word), true, () =>
            {
                RememberWord(word, selection!.Start);
                WordNavigationRequested?.Invoke(word);
            }));
        }

        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });

        // Copy runs off the snapshot too. ApplicationCommands.Copy would be routed to a
        // control whose selection the popup has already taken focus away from.
        menu.Items.Add(Action(Strings.EditorAi_Copy, hasSelection, () => CopySelection(selection!)));
    }

    private void CopySelection(ReaderSelection selection)
    {
        try
        {
            System.Windows.Clipboard.SetText(selection.Text);
        }
        catch (System.Runtime.InteropServices.ExternalException exception)
        {
            // Another process is holding the clipboard open. Worth saying, not worth
            // losing the reader's place over.
            CompatibilityLogger.Technical("reading-copy-failed", exception);
            Announce(Strings.Reader_ClipboardBusy);
        }
    }

    private System.Windows.Shapes.Rectangle Swatch(HighlightTint tint, double size = 10) => new()
    {
        Width = size,
        Height = size,
        RadiusX = 2,
        RadiusY = 2,
        Fill = TintDot(tint)
    };

    /// <summary>A colour choice: makes it the current colour and paints the selection with it.</summary>
    private MenuItem TintItem(string header, HighlightTint tint, ReaderSelection? selection)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = TryFindResource("WlMenuItem") as Style,
            Icon = Swatch(tint),
            FontWeight = tint == _highlightTint ? FontWeights.SemiBold : FontWeights.Normal
        };

        item.Click += (_, _) =>
        {
            SetHighlightTint(tint);
            if (selection is not null) AddHighlight(tint, selection);
        };
        return item;
    }

    /// <summary>The four colours in one row of the context menu, the current one ringed.</summary>
    private MenuItem TintRow(ReaderSelection? selection, bool enabled, ContextMenu menu)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (header, tint) in TintChoices())
        {
            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 0),
                CornerRadius = new CornerRadius(5),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = header,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderBrush = tint == _highlightTint ? (Brush)FindResource("WlText") : System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                Child = Swatch(tint, 14),
                IsEnabled = enabled,
                Opacity = enabled ? 1 : 0.4
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, header);
            swatch.MouseLeftButtonUp += (_, args) =>
            {
                args.Handled = true;
                menu.IsOpen = false;
                SetHighlightTint(tint);
                AddHighlight(tint, selection);
            };
            row.Children.Add(swatch);
        }

        return new MenuItem
        {
            Header = row,
            StaysOpenOnClick = true,
            Style = TryFindResource("WlMenuItem") as Style,
            Focusable = false
        };
    }

    private MenuItem Action(string header, bool enabled, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = enabled,
            Style = TryFindResource("WlMenuItem") as Style
        };

        item.Click += (_, _) => action();
        return item;
    }

    // ── Lifecycle ────────────────────────────────────────────────────────────

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        Close();
        CloseRequested?.Invoke();
    }

    /// <summary>Flushes the reading position without putting the book away.</summary>
    public void SavePositionNow()
    {
        _positionTimer.Stop();
        SavePosition();
        _library?.Flush();
    }

    /// <summary>Writes the position and releases the document. Called when the reader leaves.</summary>
    public void Close()
    {
        SavePositionNow();

        _announceTimer.Stop();
        _loadCancellation?.Cancel();
        _document = null;
        _page = 0;
        Canvas.Document = new FlowDocument();

        // Emptied rather than replaced: the menu object stays, because a RichTextBox
        // without one falls back to the framework's editor menu. Clearing the items also
        // drops the snapshots they were holding for a book that is no longer open.
        if (Canvas.ContextMenu is { } menu)
        {
            menu.IsOpen = false;
            menu.Items.Clear();
        }
    }

    /// <summary>
    /// Records a change to the project and lets the disk catch up.
    /// </summary>
    /// <remarks>
    /// The in-memory project is already correct by the time this is called, and the
    /// library index and the shelf update from it immediately; only the file write is
    /// deferred and coalesced. Every one of these used to be two synchronous JSON
    /// writes on the dispatcher, on a path that runs on every scroll stop, every
    /// double-clicked word and every tick of the leading slider.
    /// </remarks>
    private void SaveSettings()
    {
        if (_project is null || _library is null)
        {
            return;
        }

        _library.SaveDeferred(_project);
        ProjectChanged?.Invoke();
    }

    private enum PanelTab
    {
        Annotations,
        Bookmarks,
        Cards
    }
}
