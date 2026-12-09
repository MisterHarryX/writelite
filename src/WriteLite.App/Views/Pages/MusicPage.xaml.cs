using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WriteLite.Services.Audio;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using UserControl = System.Windows.Controls.UserControl;

namespace WriteLite.Views.Pages;

/// <summary>
/// «Музыка»: the full player behind the rail's mini player — now playing, seek, shuffle, repeat,
/// volume, and the library with search and favourites.
/// </summary>
/// <remarks>
/// The player itself is the one <see cref="AmbiencePlayer"/> of the process, so music keeps
/// playing on every page and while the window is hidden in the tray; this page only shows it.
/// The library (folders and files the user added) is remembered between runs, and so are the
/// track and the second where playback stopped.
/// </remarks>
public partial class MusicPage : UserControl
{
    private readonly ObservableCollection<TrackRow> _rows = [];
    private AmbiencePlayer? _player;
    private bool _seeking;
    private bool _syncing;
    private string _search = string.Empty;

    /// <summary>What the list shows: null for everything, the favourites key, or a playlist's name.</summary>
    private string? _view;

    /// <summary>Set while the name box is open for a playlist just made, so Escape deletes it again.</summary>
    private bool _namingNew;

    public MusicPage()
    {
        InitializeComponent();
        TrackList.ItemsSource = _rows;
    }

    public void Bind(AmbiencePlayer player)
    {
        if (_player is not null)
        {
            _player.StateChanged -= OnStateChanged;
            _player.ProgressChanged -= OnProgress;
            _player.VolumeChanged -= OnVolumeChanged;
        }

        _player = player;
        _player.StateChanged += OnStateChanged;
        _player.ProgressChanged += OnProgress;
        _player.VolumeChanged += OnVolumeChanged;
        Reload();
    }

    public void Reload()
    {
        RenderPlaylistTabs();
        RenderRows();
        RenderNowPlaying();
        OnProgress();
    }

    /// <summary>The rail's mini player moved the volume: follow it.</summary>
    private void OnVolumeChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_player is null || Math.Abs(VolumeSlider.Value - _player.Volume) < 0.0005) return;
        _syncing = true;
        VolumeSlider.Value = _player.Volume;
        _syncing = false;
    });

    private void OnStateChanged() => Dispatcher.BeginInvoke(() =>
    {
        RenderNowPlaying();
        RefreshMarkers();
    });

    private void RenderRows()
    {
        _rows.Clear();
        if (_player is null) return;
        var favorites = _view == MusicLibrary.FavoritesQueue;
        IEnumerable<AmbienceTrack> source = _view is null ? _player.Tracks : _player.TracksOf(_view);
        foreach (var track in source)
        {
            if (_search.Length > 0
                && !(track.Title.Contains(_search, StringComparison.CurrentCultureIgnoreCase)
                     || (track.Artist?.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            {
                continue;
            }

            _rows.Add(new TrackRow(track, this));
        }

        EmptyState.Visibility = _view is null && _player.Tracks.Count <= 2 && _search.Length == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        RenderPlaylistHeader(favorites);
        RefreshMarkers();
    }

    private void RefreshMarkers()
    {
        foreach (var row in _rows) row.Refresh();
    }

    private void RenderNowPlaying()
    {
        if (_player is null) return;
        _syncing = true;
        var current = _player.Current;
        NowTitle.Text = current?.Title ?? "Ничего не выбрано";
        NowArtist.Text = current?.Artist ?? (current is null ? "Добавьте музыку ниже" : "Неизвестный исполнитель");
        PlayIcon.Data = (Geometry)FindResource(_player.IsPlaying ? "WlIconPause" : "WlIconPlay");
        PlayButton.ToolTip = _player.IsPlaying ? "Пауза" : "Воспроизвести";
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, (string)PlayButton.ToolTip);
        ShuffleButton.IsChecked = _player.IsShuffle;
        RepeatButton.IsChecked = _player.IsLooping;
        VolumeSlider.Value = _player.Volume;
        PaintArtwork(current);
        _syncing = false;
    }

    /// <summary>A colour per track, so the artwork changes with the music even without covers.</summary>
    private void PaintArtwork(AmbienceTrack? track)
    {
        var hash = (track?.Title ?? string.Empty).Aggregate(17, (h, c) => h * 31 + c);
        var hue = Math.Abs(hash % 360);
        ArtStop1.Color = FromHsl(hue, 0.78, 0.52);
        ArtStop2.Color = FromHsl((hue + 40) % 360, 0.6, 0.14);
    }

    private static Color FromHsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private void OnProgress()
    {
        if (_player is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_seeking) SeekSlider.Value = _player.Progress;
            ElapsedText.Text = Format(_player.Position);
            DurationText.Text = Format(_player.Duration);
        });
    }

    private static string Format(TimeSpan time) =>
        time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    // ── Transport ──────────────────────────────────────────────────────────────

    private void Play_Click(object sender, RoutedEventArgs e) => _player?.TogglePlayPause();

    private void Next_Click(object sender, RoutedEventArgs e) => _player?.Next();

    private void Previous_Click(object sender, RoutedEventArgs e) => _player?.Previous();

    private void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_player is null) return;
        _player.IsShuffle = ShuffleButton.IsChecked == true;
        _player.SaveLibrary();
    }

    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        if (_player is not null) _player.IsLooping = RepeatButton.IsChecked == true;
    }

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || _player is null) return;
        // The player tells the rail's mini player, which saves the level.
        _player.Volume = VolumeSlider.Value;
    }

    private void Seek_MouseDown(object sender, MouseButtonEventArgs e) => _seeking = true;

    private void Seek_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _seeking = false;
        _player?.Seek(SeekSlider.Value);
    }

    // ── Library ────────────────────────────────────────────────────────────────

    private void TrackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TrackList.SelectedItem is TrackRow row) _player?.PlayTrack(row.Track, _view);
    }

    private void TrackList_KeyDown(object sender, KeyEventArgs e)
    {
        if (TrackList.SelectedItem is not TrackRow row || _player is null) return;
        if (e.Key == Key.Enter)
        {
            _player.PlayTrack(row.Track, _view);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            _player.Remove(row.Track);
            RenderRows();
            e.Handled = true;
        }
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TrackRow row } && _player is not null)
        {
            _player.ToggleFavorite(row.Track);
            if (_view == MusicLibrary.FavoritesQueue) RenderRows();
            else row.Refresh();
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        _view = sender == TabFavorites ? MusicLibrary.FavoritesQueue
            : sender is RadioButton { Tag: string playlist } ? playlist
            : null;
        CloseNameBox(commit: false);
        RenderRows();
    }

    // ── Playlists ──────────────────────────────────────────────────────────────

    private void RenderPlaylistTabs()
    {
        PlaylistTabs.Children.Clear();
        if (_player is null) return;
        foreach (var playlist in _player.Playlists)
        {
            var tab = new RadioButton
            {
                Content = playlist.Name,
                Tag = playlist.Name,
                GroupName = "MusicTabs",
                Style = (Style)FindResource("WlTabButton"),
                IsChecked = string.Equals(_view, playlist.Name, StringComparison.Ordinal),
                AllowDrop = true,
            };
            tab.Checked += Tab_Checked;
            System.Windows.Automation.AutomationProperties.SetName(tab, "Плейлист " + playlist.Name);
            PlaylistTabs.Children.Add(tab);
        }

        if (_view is not null && _view != MusicLibrary.FavoritesQueue && _player.FindPlaylist(_view) is null)
        {
            _view = null;
            TabAll.IsChecked = true;
        }
    }

    private void RenderPlaylistHeader(bool favorites)
    {
        if (_player is null || _view is null)
        {
            PlaylistHeader.Visibility = Visibility.Collapsed;
            return;
        }

        var count = _player.TracksOf(_view).Count;
        PlaylistHeader.Visibility = Visibility.Visible;
        PlaylistTitle.Text = favorites ? "Избранное" : _view;
        PlaylistCount.Text = count == 0
            ? favorites ? "Отмечайте треки звёздочкой — они соберутся здесь." : "Пока пусто: нажмите «+» у трека во вкладке «Все треки»."
            : $"{count} {Plural(count, "трек", "трека", "треков")}"
              + (string.Equals(_player.ActiveQueue, _view, StringComparison.Ordinal) ? " · играет сейчас" : string.Empty);
        PlayPlaylistButton.IsEnabled = count > 0;
        RenamePlaylistButton.Visibility = favorites ? Visibility.Collapsed : Visibility.Visible;
        DeletePlaylistButton.Visibility = favorites ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Plural(int n, string one, string few, string many) =>
        (n % 10 == 1 && n % 100 != 11) ? one
        : (n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14) ? few
        : many;

    private void NewPlaylist_Click(object sender, RoutedEventArgs e) => CreateAndOpen(null);

    /// <summary>Makes a playlist — empty, or holding one track — opens it and asks for its name.</summary>
    private void CreateAndOpen(AmbienceTrack? first)
    {
        if (_player is null) return;
        var playlist = _player.CreatePlaylist(_player.FreePlaylistName(), first is null ? null : [first]);
        _view = playlist.Name;
        RenderPlaylistTabs();
        RenderRows();
        _namingNew = first is null;
        OpenNameBox(playlist.Name);
    }

    private void PlayPlaylist_Click(object sender, RoutedEventArgs e)
    {
        _player?.PlayQueue(_view);
        RenderRows();
    }

    private void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_view is not null && _view != MusicLibrary.FavoritesQueue)
        {
            _namingNew = false;
            OpenNameBox(_view);
        }
    }

    private void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_player is null || _view is null || _player.FindPlaylist(_view) is not { } playlist) return;
        if (!Notice.Confirm(this, $"Удалить плейлист «{playlist.Name}»?", "Сами треки останутся в библиотеке.")) return;
        _player.DeletePlaylist(playlist);
        _view = null;
        TabAll.IsChecked = true;
        RenderPlaylistTabs();
        RenderRows();
    }

    private void OpenNameBox(string name)
    {
        PlaylistTitle.Visibility = Visibility.Collapsed;
        PlaylistNameBox.Visibility = Visibility.Visible;
        PlaylistNameBox.Text = name;
        Dispatcher.BeginInvoke(() =>
        {
            PlaylistNameBox.Focus();
            PlaylistNameBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CloseNameBox(bool commit)
    {
        if (PlaylistNameBox.Visibility != Visibility.Visible) return;
        PlaylistNameBox.Visibility = Visibility.Collapsed;
        PlaylistTitle.Visibility = Visibility.Visible;
        if (_player is null || _view is null || _player.FindPlaylist(_view) is not { } playlist) return;

        if (commit && _player.RenamePlaylist(playlist, PlaylistNameBox.Text))
        {
            _view = playlist.Name;
        }
        else if (!commit && _namingNew && playlist.Tracks.Count == 0)
        {
            // Escape on a playlist just made and still empty: it was never wanted.
            _player.DeletePlaylist(playlist);
            _view = null;
            TabAll.IsChecked = true;
        }

        _namingNew = false;
        RenderPlaylistTabs();
        RenderRows();
    }

    private void PlaylistName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CloseNameBox(commit: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseNameBox(commit: false);
            e.Handled = true;
        }
    }

    private void PlaylistName_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CloseNameBox(commit: true);

    // ── Track menu: add to a playlist, remove ───────────────────────────────────

    private void TrackMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TrackRow row } button) ShowTrackMenu(row, button);
    }

    private void TrackList_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (TrackList.SelectedItem is TrackRow row) ShowTrackMenu(row, TrackList);
    }

    private void ShowTrackMenu(TrackRow row, FrameworkElement target)
    {
        if (_player is null) return;
        var menu = new ContextMenu { Style = (Style)FindResource("WlContextMenu"), PlacementTarget = target };
        var itemStyle = (Style)FindResource("WlMenuItem");
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, Style = itemStyle, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        foreach (var playlist in _player.Playlists)
        {
            var already = playlist.Tracks.Contains(row.Track.Path, StringComparer.OrdinalIgnoreCase);
            Item(already ? $"✓ Уже в «{playlist.Name}»" : $"В плейлист «{playlist.Name}»", () =>
            {
                _player.AddToPlaylist(playlist, row.Track);
                RenderRows();
            }, enabled: !already);
        }

        Item("Новый плейлист с этим треком…", () => CreateAndOpen(row.Track));
        menu.Items.Add(new Separator { Style = (Style)FindResource("WlMenuSeparator") });

        if (_view is not null && _view != MusicLibrary.FavoritesQueue && _player.FindPlaylist(_view) is { } open)
        {
            Item($"Убрать из «{open.Name}»", () =>
            {
                _player.RemoveFromPlaylist(open, row.Track);
                RenderRows();
            });
        }

        Item(_player.IsFavorite(row.Track) ? "Убрать из избранного" : "В избранное", () =>
        {
            _player.ToggleFavorite(row.Track);
            RenderRows();
        });
        Item("Убрать из библиотеки", () =>
        {
            _player.Remove(row.Track);
            RenderPlaylistTabs();
            RenderRows();
        });

        menu.IsOpen = true;
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        _search = (SearchBox.Text ?? string.Empty).Trim();
        RenderRows();
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = "Добавить музыку",
            Filter = "Музыка|" + string.Join(";", AmbiencePlayer.SupportedExtensions.Select(x => "*" + x)),
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Add(dialog.FileNames);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Папка с музыкой" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Add([dialog.FolderName]);
    }

    private void AddMyMusic_Click(object sender, RoutedEventArgs e) =>
        Add([Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)]);

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Add(paths);
    }

    private void Add(IReadOnlyList<string> paths)
    {
        if (_player is null) return;
        var added = _player.AddFiles(paths);
        RenderRows();
        WriteLite.Services.CompatibilityLogger.Technical("music-library-added", $"tracks={added}");
    }

    /// <summary>One row of the track list.</summary>
    public sealed class TrackRow(AmbienceTrack track, MusicPage page) : INotifyPropertyChanged
    {
        public AmbienceTrack Track { get; } = track;

        public string Title => Track.Title;

        public string Artist => Track.Artist ?? string.Empty;

        private bool IsCurrent => page._player?.Current == Track;

        public string Marker => IsCurrent ? (page._player!.IsPlaying ? "▶" : "❚❚") : string.Empty;

        public Brush MarkerBrush => (Brush)page.FindResource("WlBrand");

        public FontWeight Weight => IsCurrent ? FontWeights.SemiBold : FontWeights.Normal;

        public string Star => page._player?.IsFavorite(Track) == true ? "★" : "☆";

        public Brush StarBrush => (Brush)page.FindResource(page._player?.IsFavorite(Track) == true ? "WlBrand" : "WlTextSubtle");

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
