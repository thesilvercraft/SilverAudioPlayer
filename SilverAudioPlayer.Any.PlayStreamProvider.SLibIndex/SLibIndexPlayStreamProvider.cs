using System.Composition;
using Avalonia.Threading;
using SilverAudioPlayer.Shared;

namespace SilverAudioPlayer.Any.PlayStreamProvider.SLibIndex;

[Export(typeof(IPlayStreamProvider))]
[Export(typeof(IMusicStatusInterface))]
public sealed class SLibIndexPlayStreamProvider : IPlayStreamProvider, IMusicStatusInterface, ISongActionProvider
{
    private static readonly SLibIndexAutoPlayController SharedController = new();
    private static SLibIndexWindow? _sharedWindow;

    public string Name => "SLibIndex Provider";
    public string Description => "Provides music from an SLibIndex server with persistent Auto-Play recommendations";
    public WrappedStream? Icon => null;
    public Version? Version => typeof(SLibIndexPlayStreamProvider).Assembly.GetName().Version;
    public string Licenses => "GPL-3.0-only";
    public List<Tuple<Uri, URLType>>? Links => null;

    public bool IsStarted => SharedController.IsStarted;

    public void StartIPC(IMusicStatusInterfaceListener listener)
    {
        SharedController.AttachStatusListener(listener);
        listener.RegisterSongActionProvider(this);
    }

    public void StopIPC(IMusicStatusInterfaceListener listener)
    {
        listener.UnregisterSongActionProvider(this);
        SharedController.DetachStatusListener(listener);
    }

    public void Use(IPlayStreamProviderListener env)
    {
        SharedController.AttachPlayListener(env);
        env.RegisterSongActionProvider(this);
        OpenWindow();
    }

    public IEnumerable<SongAction> GetActionsForSong(
        Song? song,
        IReadOnlyList<Song> selectedSongs,
        IPlayStreamProviderListener environment)
    {
        SharedController.AttachPlayListener(environment);

        var album = song?.Metadata?.Album?.Trim();
        if (string.IsNullOrWhiteSpace(album))
            yield break;

        yield return new SongAction($"Show Album: {album}", () =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                var win = OpenWindow();
                win.FilterToAlbum(album);
            });
            return Task.CompletedTask;
        });

        yield return new SongAction($"Add Album to Queue: {album}",
            () => SharedController.QueueAlbumAsync(album));

        yield return new SongAction($"Queue Rest of Album: {album}",
            () => SharedController.QueueAlbumAsync(album, song?.Metadata));
    }

    private static SLibIndexWindow OpenWindow()
    {
        if (_sharedWindow is { IsVisible: true })
        {
            _sharedWindow.Activate();
            return _sharedWindow;
        }

        _sharedWindow = new SLibIndexWindow(SharedController);
        _sharedWindow.Closed += (_, _) => _sharedWindow = null;
        _sharedWindow.Show();
        return _sharedWindow;
    }

    public void Dispose()
    {
    }
}
