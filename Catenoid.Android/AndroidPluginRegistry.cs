using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilverAudioPlayer.Any.MemoryProvider.SilverConfigMemoryProvider;
using SilverAudioPlayer.Any.MetadataSource.File;
using SilverAudioPlayer.Any.MetadataSource.Z440AtlCore;
using SilverAudioPlayer.Any.PlayListReader.M3U;
using SilverAudioPlayer.Any.PlayListReader.SPL;
using SilverAudioPlayer.Core;
using SilverAudioPlayer.Shared;
using System;
using SerilogLogger = Serilog.ILogger;

namespace Catenoid.Android;

public static class AndroidPluginRegistry
{
    public static void Register(ILogicImportable logic, IServiceProvider services)
    {
        var logger = services.GetRequiredService<SerilogLogger>();
        var atlLogger = services.GetRequiredService<ILogger<AtlCoreFileMetadataProvider>>();
        var configPathProvider = services.GetRequiredService<IConfigPathProvider>();

        logic.MemoryProvider = new SilverConfigMemoryProvider(logger, configPathProvider);
        logic.PlayProviders =
        [
            new AndroidMediaPlayProvider()
        ];
        logic.MetadataProviders =
        [
            new AtlCoreFileMetadataProvider(atlLogger),
            new FileMetadataProvider()
        ];
        logic.PlaylistReaders =
        [
            new SplPlaylistParser(),
            new M3UPlaylistParser()
        ];
        logic.MusicStatusInterfaces =
        [
            new AndroidMediaSessionMsi()
        ];
        logic.WakeLockInterfaces = [];
        logic.PlayStreamProviders = [];
        logic.SyncPlugins = [];
        logic.MetadataGatherers = [];
    }
}
