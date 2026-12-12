using SilverAudioPlayer.Shared.Metadata;
using SilverCraft.Ekorensis;
using SilverMagicBytes;

namespace SilverAudioPlayer.Shared;

/// <summary>
///     A interface that describes the User Interface
/// </summary>
public interface IPlayerEnvironment : ICodeInformation
{
    public Task<IMetadata?>? GetMetadataAsync(WrappedStream stream);
    public Task<IReadOnlyList<MimeType>> SupportedMimeTypes();
    public IDictionary<string, string>? GetEntriesForCurrentTrack();
    public void RegisterSongActionProvider(ISongActionProvider provider) { }
    public void UnregisterSongActionProvider(ISongActionProvider provider) { }
}

public interface IFullPlayerEnvironment : IPlayStreamProviderListener,
    ISyncEnvironmentListener, IMusicStatusInterfaceListenerAdmin, IConfigurableListener, ITimingListener
{

}