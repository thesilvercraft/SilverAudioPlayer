using SilverAudioPlayer.Shared;
using SilverAudioPlayer.Shared.Metadata;

namespace SilverAudioPlayer.Any.MetadataSource.SLIbIndex;

public class SLibIndexMetadata : IMetadata
{
    public void Dispose()
    {
    }

    public Guid Guid { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? Genre { get; set; }
    public int? Year { get; set; }
    public ulong? Bitrate { get; set; }
    public ulong? SampleRate { get; set; }
    public uint? Channels { get; set; }
    public int? TrackNumber { get; set; }
    public int? DiscNumber { get; set; }
    public string[]? Comments { get; set; }
    public IDictionary<string, string>? Entries { get; set; }
    public double? Duration { get; set; }
    public string? Lyrics { get; set; }
    public IList<LyricPhrase>? SyncedLyrics { get; set; }
    public IReadOnlyList<IPicture>? Pictures => null;
}
