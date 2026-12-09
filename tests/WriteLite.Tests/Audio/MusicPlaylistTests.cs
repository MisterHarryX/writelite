using System.IO;
using WriteLite.Services.Audio;

namespace WriteLite.Tests.Audio;

/// <summary>
/// Playlists and the shared volume of the music player, on a throwaway library: three empty
/// «.mp3» files in a temp folder and a library file next to them, never the user's own.
/// </summary>
[TestClass]
public sealed class MusicPlaylistTests
{
    private string _folder = null!;

    [TestInitialize]
    public void Setup()
    {
        _folder = Path.Combine(Path.GetTempPath(), "wl-music-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        foreach (var name in new[] { "Alpha - One.mp3", "Beta - Two.mp3", "Gamma - Three.mp3" })
        {
            File.WriteAllBytes(Path.Combine(_folder, name), []);
        }
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private AmbiencePlayer Player()
    {
        var player = new AmbiencePlayer { LibraryPath = Path.Combine(_folder, "library.json") };
        player.LoadTracks(Path.Combine(_folder, "none"), Path.Combine(_folder, "none"), new MusicLibrary { Folders = [_folder] });
        return player;
    }

    [STATestMethod]
    public void A_playlist_keeps_its_tracks_in_the_order_they_were_added_and_survives_a_restart()
    {
        var player = Player();
        var tracks = player.Tracks;
        var playlist = player.CreatePlaylist("Для работы");
        player.AddToPlaylist(playlist, tracks[2]);
        player.AddToPlaylist(playlist, tracks[0]);
        Assert.IsFalse(player.AddToPlaylist(playlist, tracks[0]), "A track is in a playlist once.");

        CollectionAssert.AreEqual(new[] { tracks[2], tracks[0] }, player.TracksOf("Для работы").ToList());

        var library = MusicLibrary.Load(player.LibraryPath);
        Assert.AreEqual("Для работы", library.Playlists.Single().Name);
        Assert.HasCount(2, library.Playlists[0].Tracks);
    }

    [STATestMethod]
    public void Names_are_unique_and_renaming_follows_the_playing_queue()
    {
        var player = Player();
        var first = player.CreatePlaylist("Утро");
        var second = player.CreatePlaylist("Утро");
        Assert.AreNotEqual(first.Name, second.Name);
        Assert.IsFalse(player.RenamePlaylist(second, "утро"), "Names differ by more than case.");

        player.ActiveQueue = "Утро";
        Assert.IsTrue(player.RenamePlaylist(first, "Вечер"));
        Assert.AreEqual("Вечер", player.ActiveQueue);

        player.DeletePlaylist(first);
        Assert.IsNull(player.ActiveQueue, "Deleting the playing playlist falls back to the whole library.");
    }

    [STATestMethod]
    public void Removing_a_track_from_the_library_removes_it_from_every_playlist()
    {
        var player = Player();
        var playlist = player.CreatePlaylist("Всё", player.Tracks);
        var gone = player.Tracks[1];

        player.Remove(gone);

        CollectionAssert.DoesNotContain(playlist.Tracks, gone.Path);
        Assert.HasCount(2, player.TracksOf("Всё"));
    }

    [STATestMethod]
    public void Skipping_is_possible_only_where_the_queue_has_somewhere_to_go()
    {
        var player = Player();
        Assert.IsTrue(player.CanSkip);

        var single = player.CreatePlaylist("Один", [player.Tracks[0]]);
        player.ActiveQueue = single.Name;
        Assert.IsFalse(player.CanSkip, "A one-track playlist has no next track.");

        player.ToggleFavorite(player.Tracks[0]);
        player.ToggleFavorite(player.Tracks[2]);
        player.ActiveQueue = MusicLibrary.FavoritesQueue;
        Assert.IsTrue(player.CanSkip);
        CollectionAssert.AreEqual(new[] { player.Tracks[0], player.Tracks[2] }, player.TracksOf(MusicLibrary.FavoritesQueue).ToList());
    }

    [STATestMethod]
    public void Every_volume_change_is_announced_once_so_both_players_follow()
    {
        var player = Player();
        var heard = 0;
        player.VolumeChanged += () => heard++;

        player.Volume = 0.3;
        player.Volume = 0.3;
        player.Volume = 2;

        Assert.AreEqual(2, heard, "The same level twice is not a change.");
        Assert.AreEqual(1, player.Volume, 1e-9, "Volume is clamped to 0–1.");
    }
}
