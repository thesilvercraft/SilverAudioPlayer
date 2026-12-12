using SilverAudioPlayer.Shared;
using SilverAudioPlayer.Shared.StandardRequests;
using SilverAudioPlayer.Shared.Metadata;
using SilverCraft.Ekorensis;
using SilverMagicBytes;

namespace SilverAudioPlayer.Core;

public abstract class BaseEnvironment<T> : IHaveConfigFilesWithKnownLocations, IFullPlayerEnvironment, IDisposable
    where T : PlayerContext
{
    public event EventHandler<Song?>? TrackChangedNotification;
    public event EventHandler<PlaybackState>? PlayerStateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    private readonly SortedSet<TimedEvent> _timedEvents = new();
    private readonly Lock _timeEventsLock = new();
    Logic<T> Logic;
    private bool _isDisposed = false;
    private Timer? _timer = null;
    protected internal IConfigPathProvider _configPathProvider;

    public BaseEnvironment(Logic<T> Logic, IConfigPathProvider configPathProvider)
    {
        this.Logic = Logic;
        _configPathProvider = configPathProvider;
        _timer = new Timer(TimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void LoadSong(WrappedStream s) => Logic.Mediator.SendCommand(new LoadSongMessage(s));

    public void LoadSong(WrappedStream s, IMetadata additionalMetadata) =>
        Logic.Mediator.SendCommand(new LoadSongMessage(s, additionalMetadata));

    public void ProcessFiles(IEnumerable<string> files) => Logic.Mediator.SendCommand(new ProcessFilesMessage(files));

    public void RegisterSongActionProvider(ISongActionProvider provider) =>
        Logic.RegisterSongActionProvider(provider);

    public void UnregisterSongActionProvider(ISongActionProvider provider) =>
        Logic.UnregisterSongActionProvider(provider);

    public void LoadSongs(IEnumerable<WrappedStream> streams) =>
        Logic.Mediator.SendCommand(new LoadSongsMessage(streams));

    public void LoadSongs(IEnumerable<Tuple<WrappedStream, IMetadata?>> streams) =>
        Logic.Mediator.SendCommand(new LoadSongsWithMetadataMessage(streams));

    public IEnumerable<string> FilterFiles(IEnumerable<string> files)
    {
        return Logic.Mediator.RequestQuery<IEnumerable<string>>(new FilterFilesQuery(files)) ?? [];
    }

    public bool AutoSortEnabled
    {
        get => Logic.AutoSortEnabled;
        set => Logic.AutoSortEnabled = value;
    }

    public virtual string Name => "SilverAudioPlayer Base Implementation";

    public virtual string Description => "The base implementation on which other player environments are based on";

    public virtual WrappedStream? Icon => null;

    public virtual Version? Version { get; } = typeof(WrappedStream).Assembly.GetName().Version;

    public virtual List<Tuple<Uri, URLType>>? Links =>
    [
        new Tuple<Uri, URLType>(new Uri(ConstantCodeInfo.GitRepo), URLType.Code),
    ];

    public Task<IMetadata?>? GetMetadataAsync(WrappedStream stream)
    {
        return Logic.GetMetadataFromStream(stream);
    }

    public virtual Task<List<Song>?> GetQueue()
    {
        //TODO ASK USER BEFORE GIVING OVER QUEUE
        return Task.FromResult(Logic.Mediator.RequestQuery<List<Song>>(new GetQueueQuery()));
    }

    public IPicture? GetBestRepresentation(IReadOnlyList<IPicture>? pictures, PictureType type = PictureType.Front)
    {
        if (pictures is null || pictures.Count == 0)
        {
            return null;
        }

        return pictures.FirstOrDefault(x => x.PicType == type) ?? pictures[0];
    }

    public void Play() => Logic.Play();

    public void Pause() => Logic.Pause();

    public void PlayPause() => Logic.PlayPause(true);

    public void Stop() => Logic.RemoveTrack();

    public void Next() => Logic.Next();

    public void Previous() => Logic.Previous();

    public void SetVolume(byte volume) => Logic.PlayerContext.Volume = volume;

    public byte GetVolume() => Logic.PlayerContext.Volume;

    public Song? GetCurrentTrack()
    {
        return Logic.PlayerContext.CurrentSong;
    }

    public IDictionary<string, string>? GetEntriesForCurrentTrack()
    {
        return Logic.PlayerContext?.CurrentSong?.Metadata?.Entries;
    }

    public double GetDuration() => Logic.Player?.Length()?.TotalSeconds ??
                                   (Logic.PlayerContext.CurrentSong?.Metadata?.Duration / 1000.0) ?? 0;


    public void SetPosition(double position) => Logic.Player?.SetPosition(TimeSpan.FromSeconds(position));

    public double GetPosition() => Logic.Player?.GetPosition().TotalSeconds ?? 0;

    public PlaybackState GetState()
    {
        var x = Logic.Player?.GetPlaybackState();
        if (x != null)
        {
            return (PlaybackState)x;
        }

        return PlaybackState.Stopped;
    }

    public RepeatState GetRepeat() => Logic.PlayerContext.LoopType;

    public void SetRepeat(RepeatState state) => Logic.PlayerContext.LoopType = state;

    public bool GetShuffle()
    {
        return false;
    }

    public void SetShuffle(bool shuffle)
    {
        //TODO SHUFFLE
    }

    public virtual void SetRating(byte rating)
    {
    }


    public string GetLyrics()
    {
        return Logic.PlayerContext.CurrentSong?.Metadata?.Lyrics ?? string.Empty;
    }

    public void FireTrackChangedNotification(Song? currentSong)
    {
        ClearTimedEvents();
        _ = Task.Run(() =>
        {
            try
            {
                TrackChangedNotification?.Invoke(this, currentSong);
            }
            catch (Exception ex)
            {
                Logic.Log?.Error(ex, "Error in TrackChangedNotification listener");
            }
        });
    }

    void ClearTimedEvents()
    {
        lock (_timeEventsLock)
        {
            foreach (var e in _timedEvents)
            {
                e.RemoveFromParent();
            }

            _timedEvents.Clear();
        }

        StopTimer();
    }

    public void FirePositionChanged(TimeSpan position)
    {
        _ = Task.Run(() =>
        {
            try
            {
                PositionChanged?.Invoke(this, position);
            }
            catch (Exception ex)
            {
                Logic.Log?.Error(ex, "Error in PositionChanged listener");
            }
        });
        TimerLogicOnPositionChanged(position.TotalSeconds);
    }

    public void FirePlayerStateChanged(PlaybackState state)
    {
        _ = Task.Run(() =>
        {
            try
            {
                PlayerStateChanged?.Invoke(this, state);
            }
            catch (Exception ex)
            {
                Logic.Log?.Error(ex, "Error in PlayerStateChanged listener");
            }
        });
        TimerLogicOnStateChanged(state);
    }


    public virtual string Licenses => string.Empty;


    public virtual string[] KnownConfigFileLocations =>
    [
        _configPathProvider.GetPath("SilverAudioPlayer.Config.xml"),
    ];

    public virtual IConfigurableWindow? TryGetWindow(IEnumerable<IConfigurableElement> elements)
    {
        return null;
    }

    public Task<IReadOnlyList<MimeType>> SupportedMimeTypes() =>
        Task.FromResult<IReadOnlyList<MimeType>>(Logic.PlayableMimes);

    void TimerLogicOnPositionChanged(double positionTotalSeconds)
    {
        TimerLogicOnStateChanged(GetState());
    }

    void TimerLogicOnStateChanged(PlaybackState state)
    {
        switch (state)
        {
            case PlaybackState.Stopped:
            case PlaybackState.Paused:
                StopTimer();
                break;

            case PlaybackState.Playing:
            case PlaybackState.Buffering:
                SetTimerToNextEvent();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }
    }

    private void StopTimer()
    {
        lock (_timeEventsLock)
        {
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    void SetTimerToNextEvent()
    {
        lock (_timeEventsLock)
        {
            if (_isDisposed || _timedEvents.Count == 0)
            {
                _timer?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }

            var currentPos = GetPosition();
            var next = _timedEvents.Min;

            if (next != null)
            {
                var delay = Math.Max(next.Time - currentPos - 0.01, 0.0);
                _timer?.Change(TimeSpan.FromSeconds(delay), Timeout.InfiniteTimeSpan);
            }
            else
            {
                _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    public void AddTimedEvent(TimedEvent timedEvent)
    {
        lock (_timeEventsLock)
        {
            _timedEvents.Add(timedEvent);
            timedEvent.AddToParent(this);

            if (GetState() == PlaybackState.Playing || GetState() == PlaybackState.Buffering)
            {
                SetTimerToNextEvent();
            }
        }
    }

    public void TimerElapsed(object? state)
    {
        if (_isDisposed) return;

        List<TimedEvent> eventsToInvoke;
        var position = GetPosition();
        lock (_timeEventsLock)
        {
            eventsToInvoke = _timedEvents.Where(x => x.Time <= position + 0.02).ToList();
        }

        if (eventsToInvoke.Count > 0)
        {
            var track = GetCurrentTrack();
            foreach (var e in eventsToInvoke)
            {
                e.Invoke(track, position);
            }
        }

        SetTimerToNextEvent();
    }


    public void RemoveTimedEvent(TimedEvent timedEvent)
    {
        lock (_timeEventsLock)
        {
            if (_timedEvents.Remove(timedEvent))
            {
                timedEvent.RemoveFromParent();
            }
        }
    }

    public virtual void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        ClearTimedEvents();
        lock (_timeEventsLock)
        {
            _timer?.Dispose();
            _timer = null;
        }

        GC.SuppressFinalize(this);
    }
}