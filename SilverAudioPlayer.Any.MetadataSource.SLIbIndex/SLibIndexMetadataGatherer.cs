using System.Collections.Concurrent;
using System.Composition;
using System.Diagnostics;
using System.Text.Json;
using SilverAudioPlayer.Shared;
using SilverAudioPlayer.Shared.Metadata;

namespace SilverAudioPlayer.Any.MetadataSource.SLIbIndex;

[Export(typeof(IMetadataProvider))]
public class SLibIndexMetadataGatherer : IMetadataProvider
{
    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SLibIndexRecommender");

    private static readonly string FullTracksCachePath = Path.Combine(CacheDir, "full_tracks_cache.json");

    private static readonly HttpClient SharedClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static readonly HttpClient FastClient = new()
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    private static readonly ConcurrentDictionary<Guid, SLibIndexMetadata> FullTrackCache = new();
    private static readonly ConcurrentDictionary<string, SLibIndexMetadata?> LyricsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock CacheInitLock = new();
    private static volatile bool _diskCacheLoaded;
    private static int _backgroundRefreshStarted;

    private readonly HttpClient _client;

    public SLibIndexMetadataGatherer() : this(FastClient)
    {
    }

    public SLibIndexMetadataGatherer(HttpClient client)
    {
        _client = client;
    }

    public string Name => "SLibIndex";
    public string Description => "Gathers metadata from SLibIndex";
    public WrappedStream? Icon => null;
    public Version? Version => null;
    public string Licenses => @"SilverAudioPlayer.Any.MetadataSource.SLIbIndex
    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.";

    public List<Tuple<Uri, URLType>>? Links => null;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private const string MagicString = "/api/tracks/";

    public async Task<IMetadata?> GetMetadata(WrappedStream stream)
    {
        if (stream is not WrappedHttpStream { Url: not null } s ||
            !s.Url.Contains(MagicString, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var indexOfDownload = s.Url.IndexOf("/download", StringComparison.OrdinalIgnoreCase);
        if (indexOfDownload < 0) return null;

        var apiTracksIdx = s.Url.IndexOf(MagicString, StringComparison.OrdinalIgnoreCase);
        if (apiTracksIdx < 0) return null;

        var apiBase = s.Url[..(apiTracksIdx + "/api".Length)];
        var guidPart = s.Url[(apiTracksIdx + MagicString.Length)..indexOfDownload];

        EnsureDiskCacheLoaded();
        TriggerBackgroundRefreshIfNeeded(apiBase);

        if (Guid.TryParse(guidPart, out var guid) && FullTrackCache.TryGetValue(guid, out var cachedFull))
        {
            return cachedFull;
        }

        var lyricUrl = s.Url[..indexOfDownload] + "/lyrics";
        if (LyricsCache.TryGetValue(lyricUrl, out var cachedLyrics))
            return cachedLyrics;

        try
        {
            using var resp = await _client.GetAsync(lyricUrl);
            if (!resp.IsSuccessStatusCode)
            {
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    LyricsCache.TryAdd(lyricUrl, null);
                }
                return null;
            }

            await using var bodyStream = await resp.Content.ReadAsStreamAsync();
            var lyricsInfo = await JsonSerializer.DeserializeAsync<LyricsInfo>(bodyStream, Options);
            if (lyricsInfo == null)
            {
                LyricsCache.TryAdd(lyricUrl, null);
                return null;
            }

            var hasSynced = lyricsInfo.syncedLyrics is { Count: > 0 };
            var hasPlain = !string.IsNullOrEmpty(lyricsInfo.lyrics);
            if (!hasSynced && !hasPlain)
            {
                LyricsCache.TryAdd(lyricUrl, null);
                return null;
            }

            var metadata = new SLibIndexMetadata
            {
                Guid = guid,
                SyncedLyrics = lyricsInfo.syncedLyrics,
                Lyrics = hasPlain ? lyricsInfo.lyrics : null
            };
            LyricsCache.TryAdd(lyricUrl, metadata);
            return metadata;
        }
        catch
        {
            return null;
        }
    }

    private static void EnsureDiskCacheLoaded()
    {
        if (_diskCacheLoaded) return;
        lock (CacheInitLock)
        {
            if (_diskCacheLoaded) return;
            try
            {
                if (File.Exists(FullTracksCachePath))
                {
                    var sw = Stopwatch.StartNew();
                    using var fs = File.OpenRead(FullTracksCachePath);
                    var items = JsonSerializer.Deserialize<List<SLibIndexMetadata>>(fs, Options);
                    if (items != null)
                    {
                        foreach (var item in items)
                        {
                            if (item.Guid != Guid.Empty)
                                FullTrackCache[item.Guid] = item;
                        }
                    }
                    Serilog.Log.Information("SLibIndexMetadataGatherer: loaded {Count} cached tracks in {Ms} ms",
                        FullTrackCache.Count, sw.ElapsedMilliseconds);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to load SLibIndex full tracks cache: {ex.Message}");
            }
            _diskCacheLoaded = true;
        }
    }

    private static void TriggerBackgroundRefreshIfNeeded(string apiBase)
    {
        var needsRefresh = !File.Exists(FullTracksCachePath) ||
                           (DateTime.UtcNow - File.GetLastWriteTimeUtc(FullTracksCachePath)).TotalHours >= 2.0;
        if (!needsRefresh) return;

        if (Interlocked.CompareExchange(ref _backgroundRefreshStarted, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                using var resp = await SharedClient.GetAsync($"{apiBase}/tracks", HttpCompletionOption.ResponseHeadersRead);
                if (!resp.IsSuccessStatusCode) return;

                Directory.CreateDirectory(CacheDir);
                var tmpPath = $"{FullTracksCachePath}.{Environment.ProcessId}.tmp";
                await using (var netStream = await resp.Content.ReadAsStreamAsync())
                await using (var fileStream = File.Create(tmpPath))
                {
                    await netStream.CopyToAsync(fileStream);
                }
                File.Move(tmpPath, FullTracksCachePath, overwrite: true);

                await using var readStream = File.OpenRead(FullTracksCachePath);
                var items = await JsonSerializer.DeserializeAsync<List<SLibIndexMetadata>>(readStream, Options);
                if (items != null)
                {
                    foreach (var item in items)
                    {
                        if (item.Guid != Guid.Empty)
                            FullTrackCache[item.Guid] = item;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to refresh SLibIndex full tracks cache: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _backgroundRefreshStarted, 0);
            }
        });
    }

    public bool CanGetMetadata(WrappedStream stream)
    {
        return stream is WrappedHttpStream { Url: not null } s &&
               s.Url.Contains(MagicString, StringComparison.OrdinalIgnoreCase) &&
               s.Url.Contains("/download", StringComparison.OrdinalIgnoreCase);
    }
}
