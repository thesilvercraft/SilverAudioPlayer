using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.Media.Session;
using Android.OS;
using SilverAudioPlayer.Shared;
using System;
using System.Collections.Generic;
using AndroidPlaybackState = Android.Media.Session.PlaybackState;
using AndroidPlaybackStateCode = Android.Media.Session.PlaybackStateCode;
using SapPlaybackState = SilverAudioPlayer.Shared.PlaybackState;

namespace Catenoid.Android;

public sealed class AndroidMediaSessionMsi : IMusicStatusInterface
{
    private const string ChannelId = "catenoid_playback";
    private const int NotificationId = 4101;

    private IMusicStatusInterfaceListener? _listener;
    private MediaSession? _session;
    private NotificationManager? _notificationManager;
    private Song? _currentSong;
    private SapPlaybackState _currentState = SapPlaybackState.Stopped;
    private Bitmap? _artBitmap;

    public bool IsStarted { get; private set; }
    public string Name => "Android MediaSession";
    public string Description => "Integrates playback with Android lockscreen and media notifications";
    public WrappedStream? Icon => null;
    public Version? Version => new(1, 0, 0, 0);
    public string Licenses => "GPL-3.0";
    public List<Tuple<Uri, URLType>>? Links => null;

    public void StartIPC(IMusicStatusInterfaceListener listener)
    {
        if (IsStarted) return;
        _listener = listener;
        var context = Application.Context;

        _notificationManager = context.GetSystemService(Context.NotificationService) as NotificationManager;
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && _notificationManager != null)
        {
            var channel = new NotificationChannel(ChannelId, "Playback", NotificationImportance.Low)
            {
                Description = "Media playback controls"
            };
            _notificationManager.CreateNotificationChannel(channel);
        }

        _session = new MediaSession(context, "CatenoidMediaSession");
        _session.SetCallback(new SessionCallback(listener));
        _session.Active = true;

        listener.TrackChangedNotification += OnTrackChanged;
        listener.PlayerStateChanged += OnStateChanged;
        listener.PositionChanged += OnPositionChanged;

        IsStarted = true;
        _currentSong = listener.GetCurrentTrack();
        _currentState = listener.GetState();
        UpdateSessionAndNotification();
    }

    public void StopIPC(IMusicStatusInterfaceListener listener)
    {
        if (!IsStarted) return;
        IsStarted = false;

        listener.TrackChangedNotification -= OnTrackChanged;
        listener.PlayerStateChanged -= OnStateChanged;
        listener.PositionChanged -= OnPositionChanged;

        try
        {
            _notificationManager?.Cancel(NotificationId);
            if (_session != null)
            {
                _session.Active = false;
                _session.Release();
                _session.Dispose();
                _session = null;
            }
        }
        catch
        {
            // Ignore cleanup errors
        }

        _artBitmap?.Dispose();
        _artBitmap = null;
        _listener = null;
    }

    private void OnTrackChanged(object? sender, Song? song)
    {
        _currentSong = song;
        UpdateSessionAndNotification();
    }

    private void OnStateChanged(object? sender, SapPlaybackState state)
    {
        _currentState = state;
        UpdateSessionAndNotification();
    }

    private void OnPositionChanged(object? sender, TimeSpan position)
    {
        UpdatePlaybackState(position);
    }

    private void UpdateSessionAndNotification()
    {
        if (!IsStarted || _session == null) return;

        var title = _currentSong?.Metadata?.Title ?? _currentSong?.TitleOrURL() ?? "Catenoid";
        var artist = _currentSong?.Metadata?.Artist ?? string.Empty;
        var album = _currentSong?.Metadata?.Album ?? string.Empty;
        var durationMs = (long)(_currentSong?.Metadata?.Duration ?? 0);

        _artBitmap?.Dispose();
        _artBitmap = null;
        var pic = _listener?.GetBestRepresentation(_currentSong?.Metadata?.Pictures);
        if (pic?.Data != null)
        {
            try
            {
                using var s = pic.Data.GetStream();
                _artBitmap = BitmapFactory.DecodeStream(s);
            }
            catch
            {
                _artBitmap = null;
            }
        }

        var metaBuilder = new MediaMetadata.Builder()
            .PutString(MediaMetadata.MetadataKeyTitle, title)!
            .PutString(MediaMetadata.MetadataKeyArtist, artist)!
            .PutString(MediaMetadata.MetadataKeyAlbum, album)!
            .PutLong(MediaMetadata.MetadataKeyDuration, durationMs)!;
        if (_artBitmap != null)
        {
            metaBuilder.PutBitmap(MediaMetadata.MetadataKeyAlbumArt, _artBitmap);
        }
        _session.SetMetadata(metaBuilder.Build());

        UpdatePlaybackState(TimeSpan.FromSeconds(_listener?.GetPosition() ?? 0));

        var context = Application.Context;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            context.CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            return;
        }

        if (_currentSong == null && _currentState == SapPlaybackState.Stopped)
        {
            _notificationManager?.Cancel(NotificationId);
            return;
        }

        var launchIntent = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName ?? string.Empty);
        PendingIntent? contentIntent = null;
        if (launchIntent != null)
        {
            contentIntent = PendingIntent.GetActivity(
                context, 0, launchIntent, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        }

        var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(context, ChannelId)
            : new Notification.Builder(context);

        builder.SetContentTitle(title)
            ?.SetContentText(string.IsNullOrEmpty(artist) ? album : artist)
            ?.SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay)
            ?.SetOngoing(_currentState == SapPlaybackState.Playing)
            ?.SetStyle(new Notification.MediaStyle().SetMediaSession(_session.SessionToken));

        if (contentIntent != null)
        {
            builder.SetContentIntent(contentIntent);
        }
        if (_artBitmap != null)
        {
            builder.SetLargeIcon(_artBitmap);
        }

        _notificationManager?.Notify(NotificationId, builder.Build());
    }

    private void UpdatePlaybackState(TimeSpan position)
    {
        if (_session == null) return;
        var code = _currentState switch
        {
            SapPlaybackState.Playing => AndroidPlaybackStateCode.Playing,
            SapPlaybackState.Paused => AndroidPlaybackStateCode.Paused,
            SapPlaybackState.Buffering => AndroidPlaybackStateCode.Buffering,
            _ => AndroidPlaybackStateCode.Stopped
        };
        var actions = AndroidPlaybackState.ActionPlay |
                      AndroidPlaybackState.ActionPause |
                      AndroidPlaybackState.ActionPlayPause |
                      AndroidPlaybackState.ActionStop |
                      AndroidPlaybackState.ActionSkipToNext |
                      AndroidPlaybackState.ActionSkipToPrevious |
                      AndroidPlaybackState.ActionSeekTo;
        var state = new AndroidPlaybackState.Builder()
            .SetActions(actions)!
            .SetState(code, (long)position.TotalMilliseconds, _currentState == SapPlaybackState.Playing ? 1.0f : 0f)!
            .Build();
        _session.SetPlaybackState(state);
    }

    public void Dispose()
    {
        if (_listener != null)
        {
            StopIPC(_listener);
        }
    }

    private sealed class SessionCallback(IMusicStatusInterfaceListener listener) : MediaSession.Callback
    {
        public override void OnPlay() => listener.Play();
        public override void OnPause() => listener.Pause();
        public override void OnStop() => listener.Stop();
        public override void OnSkipToNext() => listener.Next();
        public override void OnSkipToPrevious() => listener.Previous();
        public override void OnSeekTo(long pos) => listener.SetPosition(pos / 1000.0);
    }
}
