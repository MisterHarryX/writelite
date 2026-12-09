using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WriteLite.Resources;
using WriteLite.Services;
using WriteLite.Services.Ai;
using WriteLite.Services.Notes;
using WriteLite.Views.Notes;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using TextChangedEventArgs = System.Windows.Controls.TextChangedEventArgs;
using UserControl = System.Windows.Controls.UserControl;
using DragDropEffects = System.Windows.DragDropEffects;
using TextBox = System.Windows.Controls.TextBox;
using DragDrop = System.Windows.DragDrop;

namespace WriteLite.Views.Pages;

/// <summary>The folder the list shows.</summary>
public enum NotesFolderKind
{
    All,
    Pinned,
    Tasks,
    Calendar,
    Completed,
    Project,
    Trash,
}

/// <summary>
/// «Заметки»: folders, the notes of a folder grouped by date, and the open note side by side.
/// </summary>
/// <remarks>
/// <para>Modelled on Apple Notes because that is the layout people already know how to use: one
/// click opens a note beside the list, a new note is one key (Ctrl+N) away, and deleting puts the
/// note in «Недавно удалённые» for thirty days instead of asking «Вы уверены?». The note editor
/// is the same block editor as before — text, headings, checklists, pictures and drawings — now
/// embedded rather than navigated to.</para>
///
/// <para>Notes are grouped the way the eye scans them: pinned first, then «Сегодня», «Вчера»,
/// «Последние 7 дней», «Последние 30 дней», then by month. Each row shows the title, the date and
/// the first line of text, so a note can be found without opening it.</para>
/// </remarks>
public partial class NotesPage : UserControl
{
    private NotesService? _notes;
    private TextActionService? _ai;
    private Action? _changedHandler;
    private NotesFolderKind _folder = NotesFolderKind.All;
    private string? _projectId;
    private string _search = string.Empty;
    private NotesSort _sort = NotesSort.Modified;
    private string? _selectedId;
    private bool _refreshQueued;
    private bool _switching;

    public NotesPage()
    {
        InitializeComponent();
        EditorView.Embedded = true;
        EditorView.Closed += OnEditorClosed;
        EditorView.WordNavigationRequested += word => WordNavigationRequested?.Invoke(word);
        CalendarView.OpenRequested += note => OpenFromCalendar(note);
        BuildSmartFolders();
        BuildQuickCreate();
        SizeChanged += (_, _) => ApplyResponsiveLayout();
    }

    public event Action<string>? WordNavigationRequested;

    /// <summary>The scope new notes are created in (kept for callers of the previous page).</summary>
    public NotesScope Scope => _folder == NotesFolderKind.Project && _projectId is not null
        ? NotesScope.Project(_projectId)
        : NotesScope.Everything;

    internal NoteEditorView Editor => EditorView;

    internal NotesFolderKind Folder => _folder;

    public void Bind(NotesService notes)
    {
        if (_notes is not null && _changedHandler is not null)
        {
            _notes.Changed -= _changedHandler;
        }

        _notes = notes;
        _changedHandler = QueueRefresh;
        _notes.Changed += _changedHandler;
        _notes.PurgeExpiredTrash();
        CalendarView.Bind(notes);
        Reload();
    }

    public void BindAi(TextActionService? ai) => _ai = ai;

    public void Reload() => Refresh();

    public void CommitPendingEdits() => EditorView.Commit();

    // ── Folders ────────────────────────────────────────────────────────────────

    private readonly Dictionary<NotesFolderKind, (RadioButton Button, TextBlock Count)> _smart = [];

    private void BuildSmartFolders()
    {
        AddSmart(NotesFolderKind.All, "Все заметки", "WlIconNotes", isChecked: true);
        AddSmart(NotesFolderKind.Pinned, "Закреплённые", "WlIconPin");
        AddSmart(NotesFolderKind.Tasks, "Задачи", "WlIconTask");
        AddSmart(NotesFolderKind.Calendar, "Календарь", "WlIconCalendar");
        AddSmart(NotesFolderKind.Completed, "Выполненные", "WlIconCheck");
    }

    private void AddSmart(NotesFolderKind kind, string title, string icon, bool isChecked = false)
    {
        var (button, count) = FolderButton(title, icon, kind.ToString());
        button.IsChecked = isChecked;
        _smart[kind] = (button, count);
        SmartFolders.Children.Add(button);
    }

    private (RadioButton Button, TextBlock Count) FolderButton(string title, string icon, string tag)
    {
        var count = new TextBlock { Style = (Style)FindResource("WlMonoLabel"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var path = new System.Windows.Shapes.Path { Style = (Style)FindResource("WlIconSm") };
        path.SetResourceReference(System.Windows.Shapes.Path.DataProperty, icon);
        var label = new TextBlock { Text = title, Margin = new Thickness(9, 0, 30, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(path);
        row.Children.Add(label);
        var grid = new Grid();
        grid.Children.Add(row);
        grid.Children.Add(count);
        var button = new RadioButton
        {
            GroupName = "NotesFolders",
            Style = (Style)FindResource("FolderItem"),
            Content = grid,
            Tag = tag,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
            new System.Windows.Data.Binding("Foreground") { Source = button });
        button.Checked += Folder_Checked;
        return (button, count);
    }

    private void Folder_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        if (tag == "trash")
        {
            SelectFolder(NotesFolderKind.Trash, null);
        }
        else if (tag.StartsWith("project:", StringComparison.Ordinal))
        {
            SelectFolder(NotesFolderKind.Project, tag["project:".Length..]);
        }
        else if (Enum.TryParse<NotesFolderKind>(tag, out var kind))
        {
            SelectFolder(kind, null);
        }
    }

    internal void SelectFolder(NotesFolderKind kind, string? projectId)
    {
        if (_folder == kind && _projectId == projectId) return;
        _folder = kind;
        _projectId = projectId;
        var calendar = kind == NotesFolderKind.Calendar;
        CalendarView.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;
        ListPane.Visibility = calendar ? Visibility.Collapsed : Visibility.Visible;
        DetailPane.Visibility = calendar ? Visibility.Collapsed : Visibility.Visible;
        if (calendar)
        {
            EditorView.Commit();
            CalendarView.Refresh();
            return;
        }

        Refresh();
        ListScroll.ScrollToHome();
    }

    private void RenderFolders()
    {
        if (_notes is null) return;
        var all = _notes.All;
        var live = all.Where(n => !n.IsDeleted).ToList();
        _smart[NotesFolderKind.All].Count.Text = Count(live.Count);
        _smart[NotesFolderKind.Pinned].Count.Text = Count(live.Count(n => n.IsPinned));
        _smart[NotesFolderKind.Tasks].Count.Text = Count(live.Count(IsOpenTask));
        _smart[NotesFolderKind.Calendar].Count.Text = Count(live.Count(n => n.DueDate is { } d && d.Date == DateTime.Today && !n.IsCompleted));
        _smart[NotesFolderKind.Completed].Count.Text = Count(live.Count(n => n.IsCompleted));
        TrashCount.Text = Count(all.Count(n => n.IsDeleted));
        _smart[NotesFolderKind.Pinned].Button.Visibility = live.Any(n => n.IsPinned) || _folder == NotesFolderKind.Pinned
            ? Visibility.Visible
            : Visibility.Collapsed;

        FolderList.Children.Clear();
        foreach (var project in _notes.Projects)
        {
            var (button, count) = FolderButton(project.DisplayName, "WlIconFolder", "project:" + project.Id);
            count.Text = Count(live.Count(n => n.ProjectId == project.Id));
            button.IsChecked = _folder == NotesFolderKind.Project && _projectId == project.Id;
            button.ContextMenu = FolderMenu(project);
            button.AllowDrop = true;
            button.DragOver += (_, e) => e.Effects = e.Data.GetDataPresent("WriteLiteNoteId") ? DragDropEffects.Move : DragDropEffects.None;
            button.Drop += (_, e) =>
            {
                if (e.Data.GetData("WriteLiteNoteId") is string id) _notes.MoveNote(id, project.Id);
            };
            FolderList.Children.Add(button);
        }
    }

    private static string Count(int n) => n == 0 ? string.Empty : n.ToString(CultureInfo.InvariantCulture);

    private static bool IsOpenTask(Note n) =>
        !n.IsCompleted && n.Kind is NoteKind.Task or NoteKind.Checklist or NoteKind.Goal;

    private ContextMenu FolderMenu(NoteProject project)
    {
        var menu = NewMenu();
        menu.Items.Add(MenuEntry("Переименовать", () => RenameFolder(project)));
        if (project.Bookmarks.Count > 0)
        {
            var links = new MenuItem { Header = "Ссылки", Style = TryFindResource("WlMenuItem") as Style };
            foreach (var link in project.Bookmarks)
            {
                links.Items.Add(MenuEntry(link.Title, () => OpenLink(link.Target)));
            }

            menu.Items.Add(links);
        }

        menu.Items.Add(MenuEntry("Добавить ссылку из буфера обмена", () => AddLinkFromClipboard(project)));
        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        menu.Items.Add(MenuEntry("Удалить папку (заметки останутся)", () =>
        {
            _notes?.DeleteProject(project.Id);
            if (_projectId == project.Id) _smart[NotesFolderKind.All].Button.IsChecked = true;
        }));
        return menu;
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        NewFolderRow.Visibility = Visibility.Visible;
        NewFolderBox.Text = string.Empty;
        NewFolderBox.Focus();
    }

    private void NewFolderBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitNewFolder();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            NewFolderRow.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void NewFolderBox_LostFocus(object sender, RoutedEventArgs e) => CommitNewFolder();

    private void CommitNewFolder()
    {
        if (NewFolderRow.Visibility != Visibility.Visible) return;
        NewFolderRow.Visibility = Visibility.Collapsed;
        var name = (NewFolderBox.Text ?? string.Empty).Trim();
        if (name.Length == 0 || _notes is null) return;
        var project = _notes.CreateProject(name);
        RenderFolders();
        foreach (var child in FolderList.Children)
        {
            if (child is RadioButton { Tag: string tag } button && tag == "project:" + project.Id) button.IsChecked = true;
        }
    }

    private void RenameFolder(NoteProject project)
    {
        var box = new TextBox { Style = (Style)FindResource("WlSmallInput"), Text = project.Name, Margin = new Thickness(0, 0, 0, 6) };
        var index = FolderList.Children.Cast<UIElement>()
            .TakeWhile(c => c is not RadioButton { Tag: string t } || t != "project:" + project.Id).Count();
        FolderList.Children.Insert(Math.Min(index, FolderList.Children.Count), box);
        box.Focus();
        box.SelectAll();
        void Commit()
        {
            if (!FolderList.Children.Contains(box)) return;
            FolderList.Children.Remove(box);
            var name = (box.Text ?? string.Empty).Trim();
            if (name.Length > 0) _notes?.RenameProject(project.Id, name);
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Commit();
            if (e.Key == Key.Escape) FolderList.Children.Remove(box);
        };
        box.LostFocus += (_, _) => Commit();
    }

    private void AddLinkFromClipboard(NoteProject project)
    {
        string raw;
        try
        {
            raw = System.Windows.Clipboard.GetText().Trim();
        }
        catch
        {
            raw = string.Empty;
        }

        var (title, target) = ParseLink(raw);
        if (raw.Length == 0 || !IsOpenableTarget(target))
        {
            Notice.Show(this, Strings.Projects_BadLink);
            return;
        }

        _notes?.AddProjectBookmark(project.Id, title, target);
    }

    // ── The list ───────────────────────────────────────────────────────────────

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _refreshQueued = false;
            Refresh();
        }));
    }

    private void Refresh()
    {
        if (_notes is null) return;
        RenderFolders();
        if (_folder == NotesFolderKind.Calendar)
        {
            CalendarView.Refresh();
            return;
        }

        var notes = Visible().ToList();
        FolderTitle.Text = _folder switch
        {
            NotesFolderKind.Pinned => "Закреплённые",
            NotesFolderKind.Tasks => "Задачи",
            NotesFolderKind.Completed => "Выполненные",
            NotesFolderKind.Trash => "Недавно удалённые",
            NotesFolderKind.Project => _notes.FindProject(_projectId)?.DisplayName ?? "Папка",
            _ => "Все заметки",
        };
        StatusText.Text = $"{notes.Count} {RussianPlural.Form(notes.Count, "заметка", "заметки", "заметок")}";
        TrashBar.Visibility = _folder == NotesFolderKind.Trash && notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewNoteButton.IsEnabled = _folder != NotesFolderKind.Trash;

        NoteList.Children.Clear();
        string? section = null;
        foreach (var note in notes)
        {
            var heading = SectionOf(note);
            if (heading != section)
            {
                section = heading;
                NoteList.Children.Add(new TextBlock
                {
                    Text = heading,
                    Style = (Style)FindResource("WlMonoLabel"),
                    Margin = new Thickness(10, NoteList.Children.Count == 0 ? 6 : 16, 0, 6),
                });
            }

            NoteList.Children.Add(Row(note));
        }

        var empty = notes.Count == 0;
        ListEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ListEmptyTitle.Text = _search.Length > 0 ? "Ничего не найдено" : _folder == NotesFolderKind.Trash ? "Корзина пуста" : "Нет заметок";
        ListEmptyHint.Text = _search.Length > 0
            ? "Попробуйте другое слово."
            : _folder == NotesFolderKind.Trash ? "Удалённые заметки хранятся здесь 30 дней." : "Нажмите Ctrl+N, чтобы создать заметку.";

        // The open note left the folder (deleted, moved, completed): close it.
        if (_selectedId is not null && notes.All(n => n.Id != _selectedId) && !EditorView.IsOpen)
        {
            _selectedId = null;
        }

        UpdateDetail();
    }

    private IEnumerable<Note> Visible()
    {
        var all = _notes!.All;
        IEnumerable<Note> scope = _folder switch
        {
            NotesFolderKind.Trash => all.Where(n => n.IsDeleted),
            NotesFolderKind.Pinned => all.Where(n => !n.IsDeleted && n.IsPinned),
            NotesFolderKind.Tasks => all.Where(n => !n.IsDeleted && IsOpenTask(n)),
            NotesFolderKind.Completed => all.Where(n => !n.IsDeleted && n.IsCompleted),
            NotesFolderKind.Project => all.Where(n => !n.IsDeleted && n.ProjectId == _projectId),
            _ => all.Where(n => !n.IsDeleted),
        };

        if (_search.Length > 0)
        {
            scope = scope.Where(n => Matches(n, _search));
        }

        IOrderedEnumerable<Note> ordered = _folder == NotesFolderKind.Trash
            ? scope.OrderByDescending(n => n.DeletedAt)
            : scope.OrderByDescending(n => n.IsPinned);
        ordered = _sort switch
        {
            NotesSort.Created => ordered.ThenByDescending(n => n.CreatedAt),
            NotesSort.Title => ordered.ThenBy(n => n.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            NotesSort.DueDate => ordered.ThenBy(n => n.DueDate ?? DateTimeOffset.MaxValue),
            _ => ordered.ThenByDescending(n => n.ModifiedAt),
        };
        return ordered;
    }

    private static bool Matches(Note note, string needle) =>
        Contains(note.Title, needle) || Contains(note.Text, needle) || Contains(note.Category, needle)
        || note.Items.Any(i => Contains(i.Text, needle))
        || (note.Content?.Any(b => Contains(b.Text, needle)) ?? false);

    private static bool Contains(string? haystack, string needle) =>
        !string.IsNullOrEmpty(haystack) && haystack.Contains(needle, StringComparison.CurrentCultureIgnoreCase);

    private string SectionOf(Note note)
    {
        if (note.IsPinned && _folder != NotesFolderKind.Trash) return "ЗАКРЕПЛЁННЫЕ";
        if (_sort == NotesSort.Title) return "ПО НАЗВАНИЮ";
        if (_sort == NotesSort.DueDate) return note.DueDate is { } due ? due.ToString("MMMM yyyy", Ru).ToUpper(Ru) : "БЕЗ СРОКА";
        var stamp = (_folder == NotesFolderKind.Trash ? note.DeletedAt : _sort == NotesSort.Created ? note.CreatedAt : note.ModifiedAt)
                    ?? note.ModifiedAt;
        var days = (DateTime.Today - stamp.LocalDateTime.Date).TotalDays;
        return days switch
        {
            <= 0 => "СЕГОДНЯ",
            <= 1 => "ВЧЕРА",
            <= 7 => "ПОСЛЕДНИЕ 7 ДНЕЙ",
            <= 30 => "ПОСЛЕДНИЕ 30 ДНЕЙ",
            _ => stamp.LocalDateTime.Year == DateTime.Today.Year
                ? stamp.ToString("MMMM", Ru).ToUpper(Ru)
                : stamp.ToString("yyyy", Ru),
        };
    }

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>The colour and icon of each kind, so a list of notes reads at a glance.</summary>
    internal static (System.Windows.Media.Color Color, string Icon, string Name) KindLook(NoteKind kind) => kind switch
    {
        NoteKind.Task => (System.Windows.Media.Color.FromRgb(0xF2, 0x6B, 0x0F), "WlIconTask", "Задача"),
        NoteKind.Checklist => (System.Windows.Media.Color.FromRgb(0x3B, 0xB2, 0x73), "WlIconCheck", "Список"),
        NoteKind.Goal => (System.Windows.Media.Color.FromRgb(0xB0, 0x7C, 0xF0), "WlIconGoal", "Цель"),
        NoteKind.Event => (System.Windows.Media.Color.FromRgb(0xE5, 0xB9, 0x3C), "WlIconCalendar", "Событие"),
        _ => (System.Windows.Media.Color.FromRgb(0x5B, 0x8D, 0xEF), "WlIconNotes", "Заметка"),
    };

    /// <summary>A rounded tile with the kind's icon in its colour.</summary>
    private FrameworkElement KindTile(NoteKind kind, double size = 32)
    {
        var (color, icon, _) = KindLook(kind);
        var path = new System.Windows.Shapes.Path
        {
            Style = (Style)FindResource("WlIconSm"),
            Stroke = new SolidColorBrush(color),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        path.SetResourceReference(System.Windows.Shapes.Path.DataProperty, icon);
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 4),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2A, color.R, color.G, color.B)),
            Child = path,
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    private FrameworkElement Row(Note note)
    {
        var selected = note.Id == _selectedId;
        var title = new TextBlock
        {
            Text = note.DisplayTitle,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush(note.IsCompleted ? "WlTextMuted" : "WlText"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (note.IsCompleted) title.TextDecorations = TextDecorations.Strikethrough;

        var head = new DockPanel { LastChildFill = true };
        if (note.IsPinned && _folder != NotesFolderKind.Trash)
        {
            var pin = new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("WlIconSm"),
                Stroke = Brush("WlBrand"),
                Width = 12,
                Height = 12,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            pin.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "WlIconPin");
            DockPanel.SetDock(pin, Dock.Right);
            head.Children.Add(pin);
        }

        head.Children.Add(title);

        // Two lines of the text: enough to recognise a note without opening it.
        var preview = new TextBlock
        {
            Text = Preview(note),
            FontSize = 12.5,
            Foreground = Brush("WlTextSecondary"),
            TextTrimming = TextTrimming.WordEllipsis,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 36,
            Margin = new Thickness(0, 3, 0, 0),
        };

        var metaParts = new List<string> { WhenLabel(note) };
        if (_folder != NotesFolderKind.Project && note.ProjectId is not null && _notes?.FindProject(note.ProjectId) is { } project)
        {
            metaParts.Add(project.DisplayName);
        }

        if (!string.IsNullOrWhiteSpace(note.Category)) metaParts.Add("#" + note.Category);
        var meta = new TextBlock
        {
            Text = string.Join("  ·  ", metaParts),
            FontSize = 11.5,
            Foreground = Brush("WlTextMuted"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 5, 0, 0),
        };

        var text = new StackPanel();
        text.Children.Add(head);
        text.Children.Add(preview);
        text.Children.Add(meta);
        if (Badge(note) is { } badge) text.Children.Add(badge);
        if (ProgressBar(note) is { } bar) text.Children.Add(bar);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = KindTile(note.Kind);
        tile.Margin = new Thickness(0, 1, 12, 0);
        grid.Children.Add(tile);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (Thumbnail(note) is { } thumb)
        {
            Grid.SetColumn(thumb, 2);
            grid.Children.Add(thumb);
        }

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(12, 11, 12, 12),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 2, 0, 2),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = note.Id,
            BorderThickness = new Thickness(1),
            BorderBrush = selected ? Brush("WlBrandDim") : System.Windows.Media.Brushes.Transparent,
            Background = selected ? Brush("WlBrandSoft") : System.Windows.Media.Brushes.Transparent,
        };
        System.Windows.Automation.AutomationProperties.SetName(row, note.DisplayTitle);
        row.MouseEnter += (_, _) =>
        {
            if (note.Id == _selectedId) return;
            row.Background = Brush("WlHover");
            row.BorderBrush = Brush("WlLine");
        };
        row.MouseLeave += (_, _) =>
        {
            if (note.Id == _selectedId) return;
            row.Background = System.Windows.Media.Brushes.Transparent;
            row.BorderBrush = System.Windows.Media.Brushes.Transparent;
        };
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 1) Select(note);
        };
        row.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed && _folder != NotesFolderKind.Trash)
            {
                DragDrop.DoDragDrop(row, new System.Windows.DataObject("WriteLiteNoteId", note.Id), DragDropEffects.Move);
            }
        };
        row.ContextMenu = RowMenu(note);
        return row;
    }

    /// <summary>A thin bar under a checklist or a goal: how much of it is done.</summary>
    private FrameworkElement? ProgressBar(Note note)
    {
        if (note.Items.Count == 0) return null;
        var share = (double)note.DoneCount / note.Items.Count;
        var (color, _, _) = KindLook(note.Kind);
        var track = new Grid { Height = 3, Margin = new Thickness(0, 7, 24, 0) };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = Brush("WlLine") });
        var fill = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(color),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        track.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * share;
        track.Children.Add(fill);
        return track;
    }

    private string WhenLabel(Note note)
    {
        if (_folder == NotesFolderKind.Trash && note.DeletedAt is { } deleted)
        {
            var left = Math.Max(0, (int)Math.Ceiling((NotesService.TrashRetention - (DateTimeOffset.Now - deleted)).TotalDays));
            return $"{left} {RussianPlural.Form(left, "день", "дня", "дней")}";
        }

        var stamp = note.ModifiedAt.LocalDateTime;
        if (stamp.Date == DateTime.Today) return stamp.ToString("HH:mm", Ru);
        if (stamp.Date == DateTime.Today.AddDays(-1)) return "Вчера";
        if ((DateTime.Today - stamp.Date).TotalDays < 7) return stamp.ToString("dddd", Ru);
        return stamp.ToString(stamp.Year == DateTime.Today.Year ? "d MMM" : "dd.MM.yyyy", Ru);
    }

    private static string Preview(Note note)
    {
        var body = note.Content is { Count: > 0 }
            ? string.Join(" ", note.Content.Select(b => b.Text).Where(t => !string.IsNullOrWhiteSpace(t)))
            : note.Text;
        if (note.Items.Count > 0 && string.IsNullOrWhiteSpace(body))
        {
            body = string.Join(", ", note.Items.Select(i => i.Text));
        }

        body = body.Replace('\n', ' ').Trim();
        var title = note.DisplayTitle;
        if (body.StartsWith(title, StringComparison.Ordinal)) body = body[title.Length..].TrimStart(' ', '.', ':', '—');
        if (body.Length == 0)
        {
            var sketches = note.Content?.Count(b => b.Kind == NoteBlockKind.Sketch) ?? 0;
            var images = note.Content?.Count(b => b.Kind == NoteBlockKind.Image) ?? 0;
            return sketches > 0 ? "Рисунок" : images > 0 ? "Изображение" : "Нет текста";
        }

        return body.Length > 140 ? body[..140] : body;
    }

    private FrameworkElement? Badge(Note note)
    {
        string? text = null;
        var accent = false;
        if (note.Kind == NoteKind.Event && note.DueDate is { } at)
        {
            text = "◷ " + (note.IsAllDay ? at.ToString("d MMMM", Ru) : at.ToString("d MMMM, HH:mm", Ru));
        }
        else if (note.Items.Count > 0)
        {
            text = $"☑ {note.DoneCount} из {note.Items.Count}";
        }
        else if (note.DueDate is { } due && !note.IsCompleted)
        {
            accent = due.Date < DateTime.Today;
            text = (accent ? "Просрочено · " : "Срок · ") + due.ToString("d MMMM", Ru);
        }

        if (text is null) return null;
        return new TextBlock
        {
            Text = text,
            FontSize = 11,
            Margin = new Thickness(0, 5, 0, 0),
            Foreground = Brush(accent ? "WlBrand" : "WlTextSecondary"),
        };
    }

    private FrameworkElement? Thumbnail(Note note)
    {
        var image = note.Content?.FirstOrDefault(b => b.Kind == NoteBlockKind.Image && b.AssetId is not null);
        if (image?.AssetId is null || _notes is null) return null;
        try
        {
            var path = _notes.Assets.PathOf(note.Id, image.AssetId);
            if (path is null || !File.Exists(path)) return null;
            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 96;
            bitmap.UriSource = new Uri(path);
            bitmap.EndInit();
            return new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(10, 0, 0, 0),
                ClipToBounds = true,
                Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill },
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        catch
        {
            return null;
        }
    }

    private ContextMenu RowMenu(Note note)
    {
        var menu = NewMenu();
        if (note.IsDeleted)
        {
            menu.Items.Add(MenuEntry("Восстановить", () => _notes?.Restore(note.Id)));
            menu.Items.Add(MenuEntry("Удалить навсегда", () =>
            {
                if (note.Id == _selectedId) CloseEditorQuietly();
                _notes?.Delete(note.Id);
            }));
            return menu;
        }

        menu.Items.Add(MenuEntry(note.IsPinned ? "Открепить" : "Закрепить", () => _notes?.SetPinned(note.Id, !note.IsPinned)));
        if (note.IsCompletable)
        {
            menu.Items.Add(MenuEntry(note.IsCompleted ? "Вернуть в работу" : "Выполнено", () => _notes?.SetCompleted(note.Id, !note.IsCompleted)));
        }

        menu.Items.Add(MenuEntry("Дублировать", () => _notes?.Duplicate(note.Id)));
        if (_notes is not null && _notes.Projects.Count > 0)
        {
            var move = new MenuItem { Header = "Переместить в папку", Style = TryFindResource("WlMenuItem") as Style };
            move.Items.Add(MenuEntry("Без папки", () => _notes.MoveNote(note.Id, null), note.ProjectId is null));
            foreach (var project in _notes.Projects)
            {
                move.Items.Add(MenuEntry(project.DisplayName, () => _notes.MoveNote(note.Id, project.Id), note.ProjectId == project.Id));
            }

            menu.Items.Add(move);
        }

        menu.Items.Add(new Separator { Style = TryFindResource("WlMenuSeparator") as Style });
        menu.Items.Add(MenuEntry("Удалить", () => Trash(note)));
        return menu;
    }

    // ── Selection and the editor ───────────────────────────────────────────────

    private void Select(Note note)
    {
        if (_notes is null) return;
        if (note.IsDeleted)
        {
            // A deleted note is shown read-only by restoring it on purpose, not by opening it.
            _selectedId = note.Id;
            CloseEditorQuietly();
            EmptyTitle.Text = "Заметка в корзине";
            HighlightSelection();
            return;
        }

        Open(note);
    }

    public void Open(Note note)
    {
        if (_notes is null) return;
        var current = _notes.Find(note.Id) ?? note;
        if (EditorView.IsOpen && EditorView.NoteId == current.Id)
        {
            HighlightSelection();
            return;
        }

        _switching = true;
        try
        {
            // Leaving a fresh, empty note discards it — the same as Apple Notes.
            if (EditorView.IsOpen && EditorView.IsBlankNew)
            {
                EditorView.Close();
            }

            _selectedId = current.Id;
            EditorView.Open(_notes, current, _ai, string.Empty);
            EditorView.Visibility = Visibility.Visible;
            EmptyState.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _switching = false;
        }

        HighlightSelection();
    }

    private void OpenFromCalendar(Note note)
    {
        _smart[NotesFolderKind.All].Button.IsChecked = true;
        Open(note);
    }

    private void HighlightSelection()
    {
        foreach (var child in NoteList.Children)
        {
            if (child is Border { Tag: string id } row)
            {
                row.Background = id == _selectedId ? Brush("WlBrandSoft") : System.Windows.Media.Brushes.Transparent;
            }
        }
    }

    private void UpdateDetail()
    {
        var open = EditorView.IsOpen && _selectedId is not null;
        EditorView.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (open) return;

        var trash = _folder == NotesFolderKind.Trash;
        EmptyTitle.Text = trash ? "Недавно удалённые" : GreetingTitle();
        TodayText.Text = trash ? "Выберите заметку, чтобы восстановить её из контекстного меню." : TodaySummary();
        QuickCreate.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string GreetingTitle() => DateTime.Now.Hour switch
    {
        < 5 => "Тихой ночи",
        < 12 => "Доброе утро",
        < 18 => "Добрый день",
        _ => "Добрый вечер",
    };

    private void OnEditorClosed(NoteEditorView editor)
    {
        if (_switching) return;
        _selectedId = null;
        UpdateDetail();
        Refresh();
    }

    private void CloseEditorQuietly()
    {
        if (!EditorView.IsOpen) return;
        _switching = true;
        try
        {
            EditorView.Close();
        }
        finally
        {
            _switching = false;
        }

        UpdateDetail();
    }

    private void Trash(Note note)
    {
        if (_notes is null) return;
        if (note.Id == _selectedId)
        {
            CloseEditorQuietly();
            _selectedId = null;
        }

        _notes.MoveToTrash(note.Id);
    }

    private void NewNote_Click(object sender, RoutedEventArgs e) => CreateNote();

    private void NewKind_Click(object sender, RoutedEventArgs e)
    {
        var menu = NewMenu();
        foreach (var kind in new[] { NoteKind.Note, NoteKind.Task, NoteKind.Checklist, NoteKind.Goal, NoteKind.Event })
        {
            var (_, icon, name) = KindLook(kind);
            var item = MenuEntry(name, () => CreateNote(kind));
            item.Icon = KindTile(kind, 16);
            menu.Items.Add(item);
        }

        menu.PlacementTarget = NewKindButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>The three quick starts on the empty pane.</summary>
    private void BuildQuickCreate()
    {
        QuickCreate.Children.Clear();
        foreach (var (kind, title, hint) in new[]
                 {
                     (NoteKind.Note, "Заметка", "Мысль, черновик, конспект"),
                     (NoteKind.Checklist, "Список дел", "Пункты, которые можно отмечать"),
                     (NoteKind.Event, "Событие", "Встреча или дата в календаре"),
                 })
        {
            var card = new StackPanel();
            var tile = KindTile(kind, 36);
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            card.Children.Add(tile);
            card.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("WlText"),
                Margin = new Thickness(0, 12, 0, 0),
            });
            card.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 12,
                Foreground = Brush("WlTextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
            });

            var border = new Border
            {
                Child = card,
                Padding = new Thickness(14),
                Margin = new Thickness(5),
                CornerRadius = new CornerRadius(12),
                Background = Brush("WlSurface"),
                BorderBrush = Brush("WlLine"),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1),
            };
            System.Windows.Automation.AutomationProperties.SetName(border, "Создать: " + title);
            var chosen = kind;
            border.MouseEnter += (_, _) =>
            {
                border.BorderBrush = Brush("WlBrandDim");
                Lift(border, 1.03);
            };
            border.MouseLeave += (_, _) =>
            {
                border.BorderBrush = Brush("WlLine");
                Lift(border, 1.0);
            };
            border.MouseLeftButtonUp += (_, _) => CreateNote(chosen);
            QuickCreate.Children.Add(border);
        }
    }

    private static void Lift(FrameworkElement element, double scale)
    {
        if (element.RenderTransform is not ScaleTransform transform) return;
        var animation = new System.Windows.Media.Animation.DoubleAnimation(scale, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
        };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    /// <summary>«Сегодня: 2 задачи, 1 событие» — what is waiting, on the empty pane.</summary>
    private string TodaySummary()
    {
        if (_notes is null) return string.Empty;
        var live = _notes.All.Where(n => !n.IsDeleted && !n.IsCompleted).ToList();
        var today = DateTime.Today;
        var events = live.Count(n => n.Kind == NoteKind.Event && n.DueDate is { } d && d.LocalDateTime.Date == today);
        var due = live.Count(n => n.Kind != NoteKind.Event && n.DueDate is { } d && d.LocalDateTime.Date == today);
        var overdue = live.Count(n => n.Kind != NoteKind.Event && n.DueDate is { } d && d.LocalDateTime.Date < today);
        var parts = new List<string>();
        if (due > 0) parts.Add($"{due} {RussianPlural.Form(due, "дело", "дела", "дел")} на сегодня");
        if (events > 0) parts.Add($"{events} {RussianPlural.Form(events, "событие", "события", "событий")}");
        if (overdue > 0) parts.Add($"{overdue} {RussianPlural.Form(overdue, "просрочено", "просрочено", "просрочено")}");
        return parts.Count == 0
            ? "На сегодня ничего не запланировано. Начните с чего-нибудь простого:"
            : "Сегодня: " + string.Join(", ", parts) + ".";
    }

    // ── Quick capture ────────────────────────────────────────────────────────

    private void Capture_TextChanged(object sender, TextChangedEventArgs e)
    {
        var text = CaptureBox.Text ?? string.Empty;
        CapturePlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CapturePreview.Children.Clear();

        if (text.Trim().Length == 0)
        {
            CapturePreview.Visibility = Visibility.Collapsed;
            return;
        }

        var capture = QuickCaptureParser.Parse(text, DateTimeOffset.Now);
        foreach (var part in capture.Describe(DateTimeOffset.Now))
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 2, 8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Background = (Brush)FindResource(CapturePreview.Children.Count == 0 ? "WlBrandSoft" : "WlRaised"),
                Child = new TextBlock
                {
                    Text = part,
                    FontSize = 11.5,
                    Foreground = (Brush)FindResource(CapturePreview.Children.Count == 0 ? "WlBrand" : "WlTextSecondary")
                }
            };
            CapturePreview.Children.Add(chip);
        }

        CapturePreview.Visibility = Visibility.Visible;
    }

    private void Capture_FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        var focused = CaptureBox.IsKeyboardFocusWithin;
        CaptureHelp.Visibility = focused ? Visibility.Visible : Visibility.Collapsed;
        CaptureCard.BorderBrush = (Brush)FindResource(focused ? "WlLineAccent" : "WlLine");
    }

    private void Capture_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            CaptureBox.Text = string.Empty;
            e.Handled = true;
            return;
        }

        if (e.Key != System.Windows.Input.Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            return;
        }

        e.Handled = true;
        var open = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        CaptureNote(open);
    }

    /// <summary>Files what was typed as a note and, unless asked to open it, stays ready for the next one.</summary>
    private void CaptureNote(bool open)
    {
        if (_notes is null || string.IsNullOrWhiteSpace(CaptureBox.Text))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var capture = QuickCaptureParser.Parse(CaptureBox.Text, now);
        var title = capture.Title.Length > 0 ? capture.Title : capture.Items.FirstOrDefault() ?? "Заметка";

        if (_folder is NotesFolderKind.Trash or NotesFolderKind.Calendar or NotesFolderKind.Completed)
        {
            _smart[NotesFolderKind.All].Button.IsChecked = true;
        }

        var note = _notes.Create(capture.Kind, title, projectId: _folder == NotesFolderKind.Project ? _projectId : null);
        note.DueDate = capture.Due;
        note.IsAllDay = capture.Due is not null && !capture.HasTime;
        note.Category = capture.Category;
        foreach (var item in capture.Items)
        {
            note.Items.Add(new NoteChecklistItem { Text = item });
        }

        _notes.Update(note);
        if (capture.Pinned || _folder == NotesFolderKind.Pinned)
        {
            _notes.SetPinned(note.Id, true);
        }

        CaptureBox.Text = string.Empty;
        Refresh();

        var summary = string.Join(" · ", capture.Describe(now));
        Notice.Show(this, $"«{title}» — {summary.ToLower(System.Globalization.CultureInfo.CurrentCulture)}", NoticeKind.Success);

        if (open)
        {
            Open(note);
        }
        else
        {
            CaptureBox.Focus();
        }
    }

    public void CreateNote(NoteKind kind = NoteKind.Note)
    {
        if (_notes is null) return;
        if (_folder is NotesFolderKind.Trash or NotesFolderKind.Calendar or NotesFolderKind.Completed)
        {
            _smart[NotesFolderKind.All].Button.IsChecked = true;
        }

        if (_folder == NotesFolderKind.Tasks && kind == NoteKind.Note) kind = NoteKind.Checklist;
        _search = string.Empty;
        SearchBox.Text = string.Empty;
        var note = _notes.Create(kind, projectId: _folder == NotesFolderKind.Project ? _projectId : null);
        if (_folder == NotesFolderKind.Pinned) _notes.SetPinned(note.Id, true);
        Refresh();
        Open(note);
    }

    private void EmptyTrash_Click(object sender, RoutedEventArgs e)
    {
        if (_notes is null) return;
        if (Notice.Confirm(this, "Очистить корзину?", "Заметки из корзины будут удалены навсегда.", "Очистить")) _notes.EmptyTrash();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        _search = (SearchBox.Text ?? string.Empty).Trim();
        Refresh();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var menu = NewMenu();
        menu.PlacementTarget = SortButton;
        menu.Items.Add(MenuEntry("По дате изменения", () => SetSort(NotesSort.Modified), _sort == NotesSort.Modified));
        menu.Items.Add(MenuEntry("По дате создания", () => SetSort(NotesSort.Created), _sort == NotesSort.Created));
        menu.Items.Add(MenuEntry("По сроку", () => SetSort(NotesSort.DueDate), _sort == NotesSort.DueDate));
        menu.Items.Add(MenuEntry("По названию", () => SetSort(NotesSort.Title), _sort == NotesSort.Title));
        menu.IsOpen = true;
    }

    private void SetSort(NotesSort sort)
    {
        _sort = sort;
        Refresh();
    }

    private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl && e.Key == Key.N)
        {
            CreateNote();
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && !EditorView.IsKeyboardFocusWithin && !SearchBox.IsKeyboardFocusWithin
                 && _selectedId is not null && _notes?.Find(_selectedId) is { } note)
        {
            if (note.IsDeleted) _notes.Delete(note.Id);
            else Trash(note);
            e.Handled = true;
        }
    }

    private void ApplyResponsiveLayout()
    {
        // Narrow windows give the note the room: the folder column folds away first.
        FolderColumn.Width = ActualWidth < 900 ? new GridLength(0) : new GridLength(224);
        ListColumn.Width = ActualWidth < 700 ? new GridLength(240) : new GridLength(320);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private Brush Brush(string key) => TryFindResource(key) as Brush ?? System.Windows.Media.Brushes.Gray;

    private ContextMenu NewMenu() => new()
    {
        Style = TryFindResource("WlContextMenu") as Style,
    };

    private MenuItem MenuEntry(string header, Action action, bool isChecked = false)
    {
        var item = new MenuItem
        {
            Header = header,
            IsChecked = isChecked,
            Style = TryFindResource("WlMenuItem") as Style,
        };
        item.Click += (_, _) => action();
        return item;
    }

    internal static (string Title, string Target) ParseLink(string raw)
    {
        foreach (var separator in new[] { " — ", " - ", " | " })
        {
            var at = raw.LastIndexOf(separator, StringComparison.Ordinal);
            if (at > 0)
            {
                var title = raw[..at].Trim();
                var target = raw[(at + separator.Length)..].Trim();
                if (title.Length > 0 && target.Length > 0)
                {
                    return (title, NormalizeTarget(target));
                }
            }
        }

        var normalized = NormalizeTarget(raw);
        return (normalized, normalized);
    }

    private static string NormalizeTarget(string target) =>
        target.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + target : target.Trim('"');

    internal static bool IsOpenableTarget(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            return uri.Scheme is "http" or "https" or "mailto" || (uri.IsFile && (File.Exists(uri.LocalPath) || Directory.Exists(uri.LocalPath)));
        }

        return false;
    }

    /// <summary>Opens a folder link; a program or script opens its folder instead of running.</summary>
    private void OpenLink(string target)
    {
        try
        {
            if (!IsOpenableTarget(target)) return;
            var uri = new Uri(target, UriKind.Absolute);
            if (uri.IsFile && File.Exists(uri.LocalPath)
                && Path.GetExtension(uri.LocalPath).ToLowerInvariant() is ".exe" or ".bat" or ".cmd" or ".ps1" or ".vbs" or ".js" or ".msi" or ".lnk" or ".com" or ".scr")
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{uri.LocalPath}\"") { UseShellExecute = true });
                return;
            }

            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CompatibilityLogger.Technical("notes-link-open-failed", $"type={ex.GetType().Name}");
        }
    }
}
