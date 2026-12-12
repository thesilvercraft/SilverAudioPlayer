namespace SilverAudioPlayer.Shared;

/// <summary>
/// Represents an action that a plugin can inject into a song's context menu.
/// </summary>
public sealed record SongAction(string Label, Func<Task> Execute);

/// <summary>
/// Implemented by plugins that want to inject contextual actions when right-clicking a song in the player UI.
/// </summary>
public interface ISongActionProvider
{
    IEnumerable<SongAction> GetActionsForSong(
        Song? song,
        IReadOnlyList<Song> selectedSongs,
        IPlayStreamProviderListener environment);
}
