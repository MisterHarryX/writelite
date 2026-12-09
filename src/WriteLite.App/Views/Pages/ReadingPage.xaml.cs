using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.Reading;
using Brush = System.Windows.Media.Brush;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DragDropEffects = System.Windows.DragDropEffects;
using DragDrop = System.Windows.DragDrop;
using DataObject = System.Windows.DataObject;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Point = System.Windows.Point;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using DragEventArgs = System.Windows.DragEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using TextBlock = System.Windows.Controls.TextBlock;
using UserControl = System.Windows.Controls.UserControl;

namespace WriteLite.Views.Pages;

/// <summary>
/// Reading: the shelf, and the reader that opens off it.
/// </summary>
/// <remarks>
/// One page holding two views rather than two rail entries. The rail says «Чтение»
/// and stays lit whether the reader is choosing a book or in the middle of one, which
/// is how the section reads as a place rather than as two unrelated screens — and it
/// means going back to the library never has to fight the rail's selection.
/// </remarks>
public partial class ReadingPage : UserControl
{
    /// <summary>The formats the document engine can already import.</summary>
    private static readonly string[] SupportedExtensions = [".pdf", ".docx", ".odt", ".txt", ".wlbook"];

    private ReadingLibraryService? _library;

    /// <summary>
    /// Cover pictures. Owned by the page because the shelf is the only place they are used.
    /// </summary>
    private readonly BookCoverStore _covers = new();

    public ReadingPage()
    {
        InitializeComponent();

        Reader.CloseRequested += ShowLibrary;
        Reader.WordNavigationRequested += word => WordNavigationRequested?.Invoke(word);

        // The shelf is redrawn when it is on screen, and marked stale when it is not.
        // Every highlight, every scroll stop and every double-clicked word raises this,
        // and rebuilding a wall of project cards behind an open book is work nobody can
        // see — the shelf is redrawn from the store on the way back to it anyway.
        Reader.ProjectChanged += () =>
        {
            if (IsReading)
            {
                _libraryStale = true;
                return;
            }

            Dispatcher.BeginInvoke(new Action(RenderLibrary));
        };
    }

    private bool _libraryStale;

    /// <summary>Raised when a word from a book should open in the dictionary.</summary>
    public event Action<string>? WordNavigationRequested;

    /// <summary>True while a book is open, so the shell knows Escape belongs to the reader.</summary>
    public bool IsReading => Reader.Visibility == Visibility.Visible;

    /// <summary>Turns back one page, for the shell shortcut. Does nothing with no book open.</summary>
    public void GoToPreviousPage() => Reader.GoToPreviousPage();

    /// <summary>Turns forward one page, for the shell shortcut.</summary>
    public void GoToNextPage() => Reader.GoToNextPage();

    public void Bind(ReadingLibraryService library, StudyCardDraftService? drafts)
    {
        _library = library;
        Reader.Bind(library, drafts);
        RenderLibrary();
    }

    /// <summary>Called when the page comes into view.</summary>
    public void Reload()
    {
        if (!IsReading)
        {
            RenderLibrary();
        }
    }

    /// <summary>
    /// Writes the reading position without putting the book away.
    /// </summary>
    /// <remarks>
    /// Called when the rail moves to another section. The book stays open, so coming
    /// back lands on the page that was being read rather than on the library — but the
    /// position is on disk from this moment, which is what makes a crash somewhere else
    /// in the application cost nothing here.
    /// </remarks>
    public void Suspend()
    {
        if (IsReading)
        {
            Reader.SavePositionNow();
        }
    }

    /// <summary>Closes the book and releases the document. Called when the application exits.</summary>
    public void Shutdown()
    {
        if (IsReading)
        {
            Reader.Close();
        }
    }

    // ── Library ──────────────────────────────────────────────────────────────

    /// <summary>Data format a book tile carries while it is dragged onto a folder.</summary>
    private const string BookDragFormat = "WriteLite.ReadingProject";

    /// <summary>The folder shown, or null for every book.</summary>
    private string? _folder;

    /// <summary>What the search box asks for, normalised; empty for no search.</summary>
    private string _search = string.Empty;

    private string? _continueId;

    /// <summary>
    /// Puts the bundled classics on the shelf. Off the UI thread, because the first run writes a
    /// project file per book.
    /// </summary>
    public void SeedRecommendations()
    {
        if (_library is not { } library)
        {
            return;
        }

        var root = Path.Combine(AppContext.BaseDirectory, "resources", "books");
        _ = Task.Run(() =>
        {
            try
            {
                return library.SeedBundled(root);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                CompatibilityLogger.Technical("reading-seed-failed", exception);
                return 0;
            }
        }).ContinueWith(
            task =>
            {
                if (task.Result > 0 && !IsReading)
                {
                    RenderLibrary();
                }
            },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void RenderLibrary()
    {
        if (_library is null)
        {
            return;
        }

        var projects = _library.Projects;
        if (_folder is not null && !_library.Folders.Contains(_folder))
        {
            _folder = null;
        }

        RenderFolders(projects);

        var shown = projects
            .Where(project => _folder is null || project.Folder == _folder)
            .Where(Matches)
            .ToList();

        ProjectsPanel.Children.Clear();
        foreach (var project in shown)
        {
            ProjectsPanel.Children.Add(BuildBookTile(project));
        }

        ShelfTitle.Text = _search.Length > 0 ? "Найдено" : _folder ?? "Все книги";
        Controls.Type.SetTracked(ShelfCount, $"{shown.Count} {RussianPlural.Form(shown.Count, "КНИГА", "КНИГИ", "КНИГ")}");

        var empty = shown.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ProjectsPanel.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            (EmptyTitle.Text, EmptyHint.Text) = _search.Length > 0
                ? ("Ничего не нашлось", "Попробуйте другое слово из названия или фамилию автора.")
                : projects.Count == 0
                    ? (Strings.Reading_EmptyNoBooksTitle, Strings.Reading_EmptyNoBooksHint)
                    : ("В этой папке пока пусто", "Перетащите сюда книгу из «Все книги» или добавьте файл кнопкой «Добавить книгу».");
        }

        Motion.RevealSequence(ProjectsPanel.Children.OfType<FrameworkElement>(), maxSteps: 10);

        RenderContinue();
        RenderStatus(projects);
    }

    private bool Matches(ReadingProjectSummary project)
    {
        if (_search.Length == 0)
        {
            return true;
        }

        return Normalize(project.Title).Contains(_search, StringComparison.Ordinal)
               || Normalize(project.Author).Contains(_search, StringComparison.Ordinal)
               || Normalize(project.SourceFileName).Contains(_search, StringComparison.Ordinal);
    }

    private static string Normalize(string? text) =>
        (text ?? string.Empty).ToLower(System.Globalization.CultureInfo.CurrentCulture).Replace('ё', 'е').Trim();

    private void LibrarySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _search = Normalize(LibrarySearchBox.Text);
        RenderLibrary();
    }

    private void LibrarySearch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && LibrarySearchBox.Text.Length > 0)
        {
            LibrarySearchBox.Text = string.Empty;
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Enter
                 && ProjectsPanel.Children.OfType<FrameworkElement>().FirstOrDefault()?.Tag is string id)
        {
            OpenProject(id);
            e.Handled = true;
        }
    }

    // ── Folders ──────────────────────────────────────────────────────────────

    private TextBox? _newFolderBox;

    private void RenderFolders(IReadOnlyList<ReadingProjectSummary> projects)
    {
        if (_library is null)
        {
            return;
        }

        FolderStrip.Children.Clear();
        FolderStrip.Children.Add(FolderChip("Все книги", null, projects.Count));

        foreach (var folder in _library.Folders)
        {
            FolderStrip.Children.Add(FolderChip(folder, folder, projects.Count(project => project.Folder == folder)));
        }

        if (_newFolderBox is not null)
        {
            FolderStrip.Children.Add(_newFolderBox);
            return;
        }

        var add = new Button
        {
            Style = (Style)FindResource("WlTextButton"),
            Content = "+ Папка",
            Margin = new Thickness(4, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Новая папка для книг"
        };
        add.Click += (_, _) => StartNewFolder();
        FolderStrip.Children.Add(add);
    }

    /// <summary>One folder in the strip: a name, a count, an underline when it is the one shown.</summary>
    private FrameworkElement FolderChip(string label, string? folder, int count)
    {
        var active = _folder == folder;

        var text = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        text.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource(active ? "WlText" : "WlTextSecondary"),
            VerticalAlignment = VerticalAlignment.Center
        });
        text.Children.Add(new TextBlock
        {
            Text = count.ToString(),
            FontSize = 11,
            Margin = new Thickness(7, 1, 0, 0),
            Foreground = (Brush)FindResource(active ? "WlBrand" : "WlTextMuted"),
            VerticalAlignment = VerticalAlignment.Center
        });

        var underline = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            Margin = new Thickness(0, 9, 0, 0),
            Background = active ? (Brush)FindResource("WlBrand") : Brushes.Transparent
        };

        var stack = new StackPanel();
        stack.Children.Add(text);
        stack.Children.Add(underline);

        var chip = new Border
        {
            Child = stack,
            Padding = new Thickness(10, 6, 10, 0),
            Margin = new Thickness(0, 0, 6, 0),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            AllowDrop = folder is not null,
            Tag = folder
        };

        AutomationProperties.SetName(chip, $"{label}, {count}");
        chip.MouseEnter += (_, _) => chip.Background = (Brush)FindResource("WlHover");
        chip.MouseLeave += (_, _) => chip.Background = Brushes.Transparent;
        chip.MouseLeftButtonUp += (_, _) =>
        {
            _folder = folder;
            RenderLibrary();
        };

        if (folder is not null)
        {
            chip.DragOver += (_, args) =>
            {
                args.Effects = args.Data.GetDataPresent(BookDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
                chip.Background = (Brush)FindResource("WlBrandSoft");
                args.Handled = true;
            };
            chip.DragLeave += (_, _) => chip.Background = Brushes.Transparent;
            chip.Drop += (_, args) =>
            {
                args.Handled = true;
                if (args.Data.GetData(BookDragFormat) is string id && _library is not null)
                {
                    _library.MoveToFolder(id, folder);
                    Notice.Show(this, $"Книга перемещена в «{folder}».", NoticeKind.Success);
                    RenderLibrary();
                }
            };

            chip.ContextMenuOpening += (_, args) =>
            {
                args.Handled = true;
                chip.ContextMenu = BuildFolderMenu(folder);
                chip.ContextMenu.IsOpen = true;
            };
        }

        return chip;
    }

    private ContextMenu BuildFolderMenu(string folder)
    {
        var menu = new ContextMenu { Style = TryFindResource("WlContextMenu") as Style };
        menu.Items.Add(Item("Переименовать папку", () => RenameFolder(folder)));

        if (folder == ReadingLibraryService.RecommendationsFolder)
        {
            menu.Items.Add(Item("Вернуть удалённые книги", () =>
            {
                _library?.RestoreBundled(Path.Combine(AppContext.BaseDirectory, "resources", "books"));
                RenderLibrary();
            }));
        }

        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        menu.Items.Add(Item("Удалить папку", async () =>
        {
            if (await Notice.ConfirmAsync(this, $"Удалить папку «{folder}»?", "Книги из неё останутся в библиотеке, в разделе «Все книги».", "Удалить папку"))
            {
                _library?.DeleteFolder(folder);
                if (_folder == folder)
                {
                    _folder = null;
                }

                RenderLibrary();
            }
        }));

        return menu;
    }

    /// <summary>Opens a name field right in the folder strip; Enter makes the folder.</summary>
    private void StartNewFolder(string? moveProjectId = null)
    {
        _newFolderBox = new TextBox
        {
            Style = (Style)FindResource("WlSmallInput"),
            Width = 170,
            Margin = new Thickness(4, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Tag = "Название папки"
        };
        AutomationProperties.SetName(_newFolderBox, "Название новой папки");

        var box = _newFolderBox;
        var done = false;

        void Finish(bool create)
        {
            if (done)
            {
                return;
            }

            done = true;
            _newFolderBox = null;
            if (create && _library is not null && box.Text.Trim().Length > 0)
            {
                var name = _library.CreateFolder(box.Text);
                if (name is null)
                {
                    Notice.Show(this, "Папка с таким названием уже есть.", NoticeKind.Warning);
                }
                else
                {
                    _folder = name;
                    if (moveProjectId is not null)
                    {
                        _library.MoveToFolder(moveProjectId, name);
                    }
                }
            }

            RenderLibrary();
        }

        box.KeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Enter)
            {
                args.Handled = true;
                Finish(create: true);
            }
            else if (args.Key == System.Windows.Input.Key.Escape)
            {
                args.Handled = true;
                Finish(create: false);
            }
        };
        box.LostKeyboardFocus += (_, _) => Finish(create: true);

        RenderLibrary();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() => box.Focus()));
    }

    private void RenameFolder(string folder)
    {
        var prompt = new TextPromptWindow("Название папки", folder) { Owner = Window.GetWindow(this) };
        if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.Value) && _library is not null)
        {
            if (_library.RenameFolder(folder, prompt.Value))
            {
                if (_folder == folder)
                {
                    _folder = prompt.Value.Trim();
                }
            }
            else
            {
                Notice.Show(this, "Не удалось переименовать: такое название уже есть.", NoticeKind.Warning);
            }

            RenderLibrary();
        }
    }

    // ── Continue ─────────────────────────────────────────────────────────────

    /// <summary>The book «Продолжить чтение» would open, or null when there is none started.</summary>
    public string? ContinueCandidateTitle =>
        _library?.ContinueReading is { Progress: > 0.001 } candidate ? candidate.Title : null;

    /// <summary>Opens the book the home page offered to continue.</summary>
    public void ContinueLast()
    {
        if (_library?.ContinueReading is { Progress: > 0.001 } candidate)
        {
            OpenProject(candidate.Id);
        }
    }

    private void RenderContinue()
    {
        var candidate = _library?.ContinueReading;

        // Only offered once there is something to continue, and not over a search.
        if (candidate is null || candidate.Progress <= 0.001 || _search.Length > 0)
        {
            ContinueSection.Visibility = Visibility.Collapsed;
            _continueId = null;
            return;
        }

        _continueId = candidate.Id;
        ContinueSection.Visibility = Visibility.Visible;
        ContinueTitle.Text = candidate.Title;
        ContinueDetails.Text = string.IsNullOrWhiteSpace(candidate.Author)
            ? candidate.Details()
            : $"{candidate.Author} · {(int)Math.Round(Math.Clamp(candidate.Progress, 0, 1) * 100)}% прочитано";
        ContinueProgress.Width = 380 * Math.Clamp(candidate.Progress, 0, 1);
        ContinueCoverHost.Child = BuildCover(candidate, 74, 110);

        AutomationProperties.SetName(ContinueSection, string.Format(Strings.Reading_ContinueAutomation, candidate.Title));
    }

    private void RenderStatus(IReadOnlyList<ReadingProjectSummary> projects)
    {
        if (projects.Count == 0)
        {
            Controls.Type.SetTracked(StatusText, Strings.Reading_NoProjectsTracked);
            return;
        }

        var annotations = projects.Sum(project => project.AnnotationCount);
        var cards = projects.Sum(project => project.CardCount);
        var started = projects.Count(project => project.Progress > 0.001);

        Controls.Type.SetTracked(
            StatusText,
            $"{projects.Count} {RussianPlural.Form(projects.Count, "КНИГА", "КНИГИ", "КНИГ")} · " +
            $"{started} В ЧТЕНИИ · " +
            $"{annotations} {RussianPlural.Form(annotations, "ПОМЕТКА", "ПОМЕТКИ", "ПОМЕТОК")} · " +
            $"{cards} {RussianPlural.Form(cards, "КАРТОЧКА", "КАРТОЧКИ", "КАРТОЧЕК")}");
    }

    // ── Book tiles ───────────────────────────────────────────────────────────

    private const double TileWidth = 148;
    private const double CoverHeight = 218;

    /// <summary>A book on the shelf: its cover, title, author and how far it has been read.</summary>
    private FrameworkElement BuildBookTile(ReadingProjectSummary project)
    {
        var cover = new Grid { Width = TileWidth, Height = CoverHeight };
        var coverFace = BuildCover(project, TileWidth, CoverHeight);
        var lift = new TranslateTransform();

        var shadow = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 16,
            ShadowDepth = 5,
            Direction = 270,
            Opacity = 0.45,
            Color = Colors.Black
        };

        var frame = new Border
        {
            Child = coverFace,
            CornerRadius = new CornerRadius(3),
            ClipToBounds = true,
            Effect = shadow,
            RenderTransform = lift
        };
        cover.Children.Add(frame);

        if (project.Progress > 0.001)
        {
            // A ribbon bookmark hanging from the top edge marks a book in progress.
            var ribbon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M0,0 L12,0 L12,26 L6,21 L0,26 Z"),
                Fill = (Brush)FindResource("WlBrand"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -2, 16, 0),
                RenderTransform = lift
            };
            cover.Children.Add(ribbon);

            var track = new Border
            {
                Height = 3,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)),
                RenderTransform = lift
            };
            var fill = new Border
            {
                Height = 3,
                Width = TileWidth * Math.Clamp(project.Progress, 0, 1),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = (Brush)FindResource("WlBrand"),
                RenderTransform = lift
            };
            cover.Children.Add(track);
            cover.Children.Add(fill);
        }

        var body = new StackPanel { Width = TileWidth };
        body.Children.Add(cover);

        body.Children.Add(new TextBlock
        {
            Text = project.Title,
            Style = (Style)FindResource("WlCardTitle"),
            FontFamily = new FontFamily("Georgia, Palatino Linotype, Times New Roman"),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 40,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 12, 0, 0)
        });

        var meta = string.IsNullOrWhiteSpace(project.Author) ? project.SourceFormat : project.Author!;
        if (project.Progress > 0.001)
        {
            meta += $" · {(int)Math.Round(Math.Clamp(project.Progress, 0, 1) * 100)}%";
        }

        body.Children.Add(new TextBlock
        {
            Text = meta,
            Style = (Style)FindResource("WlCaption"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 4, 0, 0)
        });

        if (!ReadingLibraryService.SourceExists(project))
        {
            var warning = new TextBlock
            {
                Text = Strings.Reading_FileMissing,
                Style = (Style)FindResource("WlCaption"),
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };

            warning.Foreground = (Brush)FindResource("WlWarning");
            body.Children.Add(warning);
        }

        var tile = new Border
        {
            Child = body,
            Margin = new Thickness(0, 0, 26, 30),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = project.Id,
            Focusable = true,
            FocusVisualStyle = null
        };

        AutomationProperties.SetName(tile, string.IsNullOrWhiteSpace(project.Author)
            ? string.Format(Strings.Reading_ProjectAutomation, project.Title)
            : $"{project.Author}. {project.Title}");

        // The cover rises a little under the pointer, the way a book is lifted off a shelf.
        void Lift(double to, double blur)
        {
            var duration = TimeSpan.FromMilliseconds(160);
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            lift.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(to, duration) { EasingFunction = ease });
            shadow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, new System.Windows.Media.Animation.DoubleAnimation(blur, duration));
        }

        tile.MouseEnter += (_, _) => Lift(-5, 26);
        tile.MouseLeave += (_, _) => Lift(0, 16);
        tile.KeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Enter)
            {
                args.Handled = true;
                OpenProject(project.Id);
            }
        };

        // Click opens; a short drag files the book into a folder in the strip above.
        Point? pressedAt = null;
        tile.PreviewMouseLeftButtonDown += (_, args) => pressedAt = args.GetPosition(tile);
        tile.PreviewMouseMove += (_, args) =>
        {
            if (pressedAt is not { } start || args.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            {
                return;
            }

            var now = args.GetPosition(tile);
            if (Math.Abs(now.X - start.X) < 6 && Math.Abs(now.Y - start.Y) < 6)
            {
                return;
            }

            pressedAt = null;
            DragDrop.DoDragDrop(tile, new DataObject(BookDragFormat, project.Id), DragDropEffects.Move);
        };
        tile.MouseLeftButtonUp += (_, _) =>
        {
            if (pressedAt is not null)
            {
                pressedAt = null;
                OpenProject(project.Id);
            }
        };

        tile.ContextMenuOpening += (_, args) =>
        {
            args.Handled = true;
            tile.ContextMenu = BuildProjectMenu(project);
            tile.ContextMenu.IsOpen = true;
        };

        return tile;
    }

    private ContextMenu BuildProjectMenu(ReadingProjectSummary project)
    {
        var menu = new ContextMenu { Style = TryFindResource("WlContextMenu") as Style };

        menu.Items.Add(Item(Strings.Reading_MenuOpen, () => OpenProject(project.Id)));

        // «Переместить в» — every folder, «Без папки» and a new one.
        var move = new MenuItem { Header = "Переместить в папку", Style = TryFindResource("WlMenuItem") as Style };
        foreach (var folder in _library?.Folders ?? [])
        {
            var target = folder;
            var entry = Item(folder, () =>
            {
                _library?.MoveToFolder(project.Id, target);
                Notice.Show(this, $"«{project.Title}» — в папке «{target}».", NoticeKind.Success);
                RenderLibrary();
            });
            entry.IsChecked = project.Folder == folder;
            move.Items.Add(entry);
        }

        if (move.Items.Count > 0)
        {
            move.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        }

        var none = Item("Без папки", () =>
        {
            _library?.MoveToFolder(project.Id, null);
            RenderLibrary();
        });
        none.IsChecked = project.Folder is null;
        move.Items.Add(none);
        move.Items.Add(Item("Новая папка…", () => StartNewFolder(project.Id)));
        menu.Items.Add(move);

        menu.Items.Add(Item(Strings.Reading_MenuRename, () => Rename(project)));
        if (!project.IsBundled)
        {
            menu.Items.Add(Item(Strings.Reading_MenuRelocate, () => Relocate(project)));
        }

        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        menu.Items.Add(Item(
            _covers.Has(project.Id) ? Strings.Reading_MenuReplaceCover : Strings.Reading_MenuChooseCover,
            () => ChooseCover(project)));

        if (_covers.Has(project.Id))
        {
            menu.Items.Add(Item(Strings.Reading_MenuRemoveCover, () => RemoveCover(project)));
        }

        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        menu.Items.Add(Item("Удалить из библиотеки", () => DeleteProject(project)));

        return menu;
    }

    private MenuItem Item(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = TryFindResource("WlMenuItem") as Style
        };

        item.Click += (_, _) => action();
        return item;
    }

    // ── Covers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The book's cover: the picture the reader chose, or a drawn cloth binding in the classic manner.
    /// </summary>
    private FrameworkElement BuildCover(ReadingProjectSummary project, double width, double height)
    {
        if (_covers.Load(project.Id) is { } image)
        {
            var picture = new System.Windows.Controls.Image
            {
                Source = image,
                Stretch = Stretch.UniformToFill,
                Width = width,
                Height = height,
                Focusable = false
            };

            AutomationProperties.SetName(picture, string.Empty);
            return picture;
        }

        return new Controls.ClassicBookCover
        {
            Title = project.Title,
            Author = project.Author ?? string.Empty,
            Year = string.Empty,
            Width = width,
            Height = height
        };
    }

    private void ChooseCover(ReadingProjectSummary project)
    {
        if (_library is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Strings.Reading_CoverDialogTitle,
            Filter = Strings.Reading_CoverFilter,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (_library.Load(project.Id) is not { } stored)
        {
            return;
        }

        var result = _covers.Set(project.Id, dialog.FileName, stored.CoverVersion);
        if (!result.Succeeded)
        {
            Notice.Show(this, result.Message, NoticeKind.Warning);
            return;
        }

        stored.CoverVersion = result.Version;
        _library.Save(stored);
        RenderLibrary();
    }

    private void RemoveCover(ReadingProjectSummary project)
    {
        if (_library is null || !_covers.Remove(project.Id))
        {
            return;
        }

        if (_library.Load(project.Id) is { } stored)
        {
            // The counter is not reset. It is a cache key, and a book that gets a new cover
            // after this one must not reuse a URI the image cache has already seen.
            _library.Save(stored);
        }

        RenderLibrary();
    }

    // ── Opening ──────────────────────────────────────────────────────────────

    private void OpenBook_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Strings.Reading_OpenBook,
            Filter = Strings.Reading_OpenFilter,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            OpenFile(dialog.FileName);
        }
    }

    private void Continue_Click(object sender, MouseButtonEventArgs e)
    {
        if (_continueId is { } id)
        {
            OpenProject(id);
        }
    }

    private void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_continueId is { } id)
        {
            OpenProject(id);
        }
    }

    /// <summary>
    /// Opens a file as a reading project, reusing the existing one for this book.
    /// </summary>
    /// <remarks>
    /// Identity comes from the file's content, so opening the same book a second time
    /// — from a different folder, under a new name — returns to the project that
    /// already holds the marks rather than starting an empty one beside it.
    /// </remarks>
    private void OpenFile(string path)
    {
        if (_library is null)
        {
            return;
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (!SupportedExtensions.Contains(extension))
        {
            Notice.Show(this, Strings.Reading_UnsupportedMessage, NoticeKind.Warning);
            return;
        }

        try
        {
            var project = _library.OpenOrCreate(path);

            // A book added while a folder is open goes into that folder.
            if (_folder is not null && project.Folder is null)
            {
                project.Folder = _folder;
                _library.Save(project);
            }

            RenderLibrary();
            ShowReader(project);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
            CompatibilityLogger.Technical("reading-openfile-failed", exception);
            Notice.Show(this, Strings.Reading_OpenFailedMessage, NoticeKind.Warning);
        }
    }

    private void OpenProject(string projectId)
    {
        if (_library?.Load(projectId) is not { } project)
        {
            return;
        }

        project.LastOpenedAt = DateTimeOffset.Now;
        _library.Save(project);
        ShowReader(project);
    }

    private void ShowReader(ReadingProject project)
    {
        LibraryView.Visibility = Visibility.Collapsed;
        Reader.Visibility = Visibility.Visible;
        Motion.Reveal(Reader, offset: 8);

        _ = Reader.OpenAsync(project);
    }

    private void ShowLibrary()
    {
        Reader.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        RenderLibrary();
        Motion.Reveal(LibraryView, offset: 6);
    }

    /// <summary>Closes the book if one is open. Returns false when there was nothing to close.</summary>
    public bool TryCloseReader()
    {
        if (!IsReading)
        {
            return false;
        }

        Reader.Close();
        ShowLibrary();
        return true;
    }

    // ── Project management ───────────────────────────────────────────────────

    private void Rename(ReadingProjectSummary project)
    {
        var prompt = new TextPromptWindow(Strings.Reading_RenamePrompt, project.Title)
        {
            Owner = Window.GetWindow(this)
        };

        if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.Value))
        {
            _library?.Rename(project.Id, prompt.Value);
            RenderLibrary();
        }
    }

    private void Relocate(ReadingProjectSummary summary)
    {
        if (_library?.Load(summary.Id) is not { } project)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Strings.Reading_RelocateTitle,
            Filter = Strings.Reading_RelocateFilter,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        project.SourcePath = dialog.FileName;
        project.SourceFileName = Path.GetFileName(dialog.FileName);
        _library.Save(project);
        RenderLibrary();
    }

    private async void DeleteProject(ReadingProjectSummary project)
    {
        var message = project.IsBundled
            ? "Книгу можно вернуть: правый клик по папке «Рекомендации» → «Вернуть удалённые книги»."
            : "Пометки, закладки и карточки этой книги будут удалены. Сам файл останется на диске.";

        if (!await Notice.ConfirmAsync(this, $"Удалить «{project.Title}» из библиотеки?", message))
        {
            return;
        }

        _library?.Delete(project.Id);

        // The cover belongs to the project, so it goes with it. Left behind it would be
        // an orphan under the data directory that nothing could ever name again.
        _covers.Remove(project.Id);
        RenderLibrary();
    }

    // ── Drag and drop ────────────────────────────────────────────────────────

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedBook(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (DroppedBook(e) is { } path)
        {
            e.Handled = true;
            OpenFile(path);
        }
    }

    private static string? DroppedBook(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            || e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] paths)
        {
            return null;
        }

        return paths.FirstOrDefault(path =>
            SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()));
    }
}
