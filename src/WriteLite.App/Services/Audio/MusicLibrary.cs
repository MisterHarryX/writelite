using System.IO;
using System.Text.Json;
using WriteLite.Services.Storage;

namespace WriteLite.Services.Audio;

/// <summary>
/// What the user added to «Музыка»: folders (scanned with their subfolders) and single files,
/// plus favourites. Stored in %LOCALAPPDATA%\WriteLite\music-library.json.
/// </summary>
/// <remarks>
/// Paths only — no copies of the music. A folder is rescanned on every start, so songs added to
/// it in Explorer appear on their own; a file that no longer exists simply drops out.
/// </remarks>
public sealed class MusicLibrary
{
    public List<string> Folders { get; set; } = [];

    public List<string> Files { get; set; } = [];

    public List<string> Favorites { get; set; } = [];

    public string? LastTrack { get; set; }

    public double LastPositionSeconds { get; set; }

    public bool Shuffle { get; set; }

    /// <summary>The user's playlists, in the order they were made. Paths, like everything else here.</summary>
    public List<MusicPlaylist> Playlists { get; set; } = [];

    /// <summary>
    /// What «next» plays through: a playlist's name, <see cref="FavoritesQueue"/>, or null for the
    /// whole library.
    /// </summary>
    public string? ActiveQueue { get; set; }

    /// <summary>The queue key for «Избранное».</summary>
    public const string FavoritesQueue = "★favorites";

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WriteLite", "music-library.json");

    public static MusicLibrary Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<MusicLibrary>(File.ReadAllText(path)) ?? new MusicLibrary();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("music-library-load-failed", $"type={ex.GetType().Name}");
        }

        return new MusicLibrary();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicJsonFile.WriteSerialized(path, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CompatibilityLogger.Technical("music-library-save-failed", $"type={ex.GetType().Name}");
        }
    }
}

/// <summary>A named list of tracks, played in the order they were added.</summary>
public sealed class MusicPlaylist
{
    public string Name { get; set; } = string.Empty;

    public List<string> Tracks { get; set; } = [];
}
