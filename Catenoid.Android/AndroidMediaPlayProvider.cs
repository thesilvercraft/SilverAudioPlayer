using Android.Media;
using SilverAudioPlayer.Shared;
using SilverMagicBytes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Catenoid.Android;

public sealed class AndroidMediaPlayProvider : IPlayProvider
{
    private static readonly MimeType M4AMime = new("audio/mp4", [".m4a", ".mp4", ".aac"]);

    public IReadOnlyList<MimeType>? SupportedMimes { get; } =
    [
        KnownMimes.FLACMime,
        KnownMimes.MP3Mime,
        KnownMimes.OGGMime,
        KnownMimes.WAVMime,
        KnownMimes.AiffMime,
        M4AMime
    ];

    public string Name => "Android MediaPlayer";
    public string Description => "Native Android audio playback via android.media.MediaPlayer";
    public WrappedStream? Icon => null;
    public Version? Version => new(1, 0, 0, 0);
    public string Licenses => "GPL-3.0";
    public List<Tuple<Uri, URLType>>? Links => null;

    public bool CanPlayFile(WrappedStream stream)
    {
        try
        {
            if (SupportedMimes == null) return false;
            return SupportedMimes.Any(m => m == stream.MimeType);
        }
        catch
        {
            return false;
        }
    }

    public IPlay? GetPlayer(WrappedStream stream, IPlayerEnvironment? playerEnvironment = null)
    {
        try
        {
            return new AndroidMediaPlay(stream);
        }
        catch
        {
            return null;
        }
    }

    public Task OnStartup() => Task.CompletedTask;
}

public sealed class AndroidMediaPlay : IPlay, ILoop
{
    private MediaPlayer? _player;
    private string? _tempFilePath;
    private PlaybackState _state = PlaybackState.Stopped;
    private bool _disposed;

    public AndroidMediaPlay(WrappedStream stream)
    {
        try
        {
            _player = new MediaPlayer();
            _player.Completion += (_, _) =>
            {
                _state = PlaybackState.Stopped;
                TrackEnd?.Invoke(this, EventArgs.Empty);
            };

            if (stream is WrappedFileStream fileStream && File.Exists(fileStream.URL))
            {
                _player.SetDataSource(fileStream.URL);
            }
            else
            {
                var ext = stream.MimeType?.FileExtensions.FirstOrDefault() ?? ".audio";
                _tempFilePath = Path.Combine(Path.GetTempPath(), $"catenoid_play_{Guid.NewGuid():N}{ext}");
                using (var src = stream.GetStream())
                using (var dst = File.Create(_tempFilePath))
                {
                    src.CopyTo(dst);
                }
                _player.SetDataSource(_tempFilePath);
            }

            _player.Prepare();
            IsTrackLoaded = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool IsTrackLoaded { get; private set; }
    public bool CanLoop => true;

    public event EventHandler<object>? TrackEnd;
    public event EventHandler<object>? TrackPause;
    public event EventHandler<TimeSpan>? PositionChanged;

    public void EnableLoop()
    {
        if (_player != null) _player.Looping = true;
    }

    public void DisableLoop()
    {
        if (_player != null) _player.Looping = false;
    }

    public void Play()
    {
        if (_player == null || _disposed) return;
        _player.Start();
        _state = PlaybackState.Playing;
    }

    public void Pause()
    {
        if (_player == null || _disposed) return;
        if (_player.IsPlaying)
        {
            _player.Pause();
            _state = PlaybackState.Paused;
            TrackPause?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Resume()
    {
        if (_player == null || _disposed) return;
        _player.Start();
        _state = PlaybackState.Playing;
    }

    public void Stop()
    {
        if (_player == null || _disposed) return;
        try
        {
            if (_player.IsPlaying) _player.Stop();
        }
        catch
        {
            // Ignore state errors during stop
        }
        _state = PlaybackState.Stopped;
        IsTrackLoaded = false;
    }

    public void SetVolume(byte volume)
    {
        if (_player == null || _disposed) return;
        var v = Math.Clamp(volume / 100f, 0f, 1f);
        _player.SetVolume(v, v);
    }

    public TimeSpan GetPosition()
    {
        if (_player == null || _disposed) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(Math.Max(0, _player.CurrentPosition));
    }

    public void SetPosition(TimeSpan position)
    {
        if (_player == null || _disposed) return;
        var ms = (int)Math.Clamp(position.TotalMilliseconds, 0, Math.Max(0, _player.Duration));
        _player.SeekTo(ms);
        PositionChanged?.Invoke(this, position);
    }

    public PlaybackState? GetPlaybackState() => _state;

    public TimeSpan? Length()
    {
        if (_player == null || _disposed) return null;
        var dur = _player.Duration;
        return dur > 0 ? TimeSpan.FromMilliseconds(dur) : null;
    }

    public uint? ChannelCount() => 2;
    public long? GetSampleRate() => null;
    public uint? GetBitsPerSample() => null;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _player?.Release();
            _player?.Dispose();
        }
        catch
        {
            // Ignore release errors
        }
        _player = null;

        if (_tempFilePath != null && File.Exists(_tempFilePath))
        {
            try
            {
                File.Delete(_tempFilePath);
            }
            catch
            {
                // Ignore temp cleanup errors
            }
        }
        _tempFilePath = null;
    }
}
