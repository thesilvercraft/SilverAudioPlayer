using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using Serilog;
using SilverAudioPlayer.Core;
using SilverAudioPlayer.Shared;
using SilverAudioPlayer.Shared.Metadata;
using SilverAudioPlayer.Shared.SilverPlaylist;
using SilverAudioPlayer.Shared.StandardRequests;
using SilverCraft.AvaloniaUtils;
using SilverCraft.Ekorensis;
using SilverCraft.Shared;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Catenoid;

public class MainWindowContext : PlayerContext
{
    private readonly MainView mainView;
    private GradientStops _GradientStops;
    private IBrush _pbForeGround;
    private string _Title = "Catenoid";
    private bool _isWideQueueLayout = true;
    public AvaloniaList<Song> queue = [];

    public MainWindowContext(MainView mv)
    {
        mainView = mv ?? throw new ArgumentNullException(nameof(mv));
        Selection = new SelectionModel<Song>
        {
            SingleSelect = false
        };
        GradientStops defPBStops =
        [
            new(KnownColor.Coral.ToColor(), 0),
            new(KnownColor.SilverCraftBlue.ToColor(), 1)
        ];
        _pbForeGround = PBForeground = WindowExtensions.envBackend.GetString("SAPPBColor")
            .ParseBackground(new LinearGradientBrush() { GradientStops = defPBStops });
        _GradientStops = GradientStops = PBForeground switch
        {
            LinearGradientBrush lgb => lgb.GradientStops,
            SolidColorBrush scb => [new GradientStop(scb.Color, 0)],
            _ => [new GradientStop(KnownColor.Coral.ToColor(), 0)]
        };
    }

    public bool IsWideQueueLayout
    {
        get => _isWideQueueLayout;
        set => this.RaiseAndSetIfChanged(ref _isWideQueueLayout, value);
    }

    public IBrush PBForeground
    {
        get => _pbForeGround;
        set => this.RaiseAndSetIfChanged(ref _pbForeGround, value);
    }

    public SelectionModel<Song> Selection { get; }

    public string Title
    {
        get => _Title;
        set => this.RaiseAndSetIfChanged(ref _Title, value);
    }

    public GradientStops GradientStops
    {
        get => _GradientStops;
        set => this.RaiseAndSetIfChanged(ref _GradientStops, value);
    }

    public void LyricsView() => mainView.OpenLyrics();
}

public partial class MainView : UserControl
{
    public MainWindowContext dc { get; private set; } = null!;
    public Logic<MainWindowContext> Logic { get; set; } = null!;
    public IFullPlayerEnvironment Env => Logic.PlayerEnvironment;
    public IPlay? Player => Logic.Player;

    public Song? CurrentSong
    {
        get => dc.CurrentSong;
        set => dc.CurrentSong = value;
    }

    public Config config => App.mwconfig;
    public CommentXmlConfigReaderNotifyWhenChanged<Config> reader => App.mwconfreader;

    private MetadataView? metadataView;
    private DispatcherTimer? _seekBarTimer;
    private bool _isSeekingWithPointer;
    private readonly Stack<List<(int Index, Song Song)>> _undoStack = new();
    private string? CurrentAlbumArtHash = null;
    private Timer? autoSaveTimer = null;
    private const string AutoSavePlaylistPath = "Playlists/Autosave/";
    private const string AutoSavePlaylistName = "AutoSave.spl.br";
    private readonly object _autoSaveLock = new();
    private Action? _onOverlayClosed;
    private const string TimestampFormat = @"hh\:mm\:ss\.ff";
    private readonly DataFormat<string> _queueReorderFormat =
        DataFormat.CreateStringApplicationFormat("SilverAudioPlayer.QueueReorder");

    public event Action<string>? TitleChanged;
    public event Action<IBrush>? BackgroundChangeRequested;

    public MainView()
    {
        InitializeComponent();
    }

    public MainView(IServiceProvider provider) : this()
    {
        Initialize(provider);
    }

    public void Initialize(IServiceProvider provider)
    {
        _seekBarTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _seekBarTimer.Tick += SeekBarUpdate;
        dc = new MainWindowContext(this)
        {
            ServiceProvider = provider,
            SetLoopType = lt =>
            {
                if (config.LoopType != lt)
                {
                    config.LoopType = lt;
                    reader.Write(config, App._configPath);
                }

                dc?.RaisePropertyChanged(nameof(dc.LoopType));
                if (Player is not ILoop loop) return;
                if (dc is { LoopType: RepeatState.One })
                {
                    loop.EnableLoop();
                }
                else
                {
                    loop.DisableLoop();
                }
            },
            GetLoopType = () => config.LoopType,
            VolumeChanged = vol =>
            {
                if (config.Volume != vol)
                {
                    config.Volume = vol;
                }

                Player?.SetVolume(vol);
                dc?.RaisePropertyChanged(nameof(dc.Volume));
            },
            GetVolume = () => config.Volume
        };
        dc.GetQueue = () => dc.queue;
        dc.SetQueue = q =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (q is AvaloniaList<Song> l)
                {
                    dc.queue = l;
                }
                else
                {
                    var n = new AvaloniaList<Song>(q);
                    dc.queue = n;
                }

                dc.RaisePropertyChanged(nameof(dc.Queue));
            });
        };
        Logic = new Logic<MainWindowContext>(dc)
        {
            CheckIfPluginAllowed = s => !config.BlockedPlugins.Contains(s),
            ChoosePlayProvider = async (x, m) =>
            {
                var playProviders = x.ToList();
                if (playProviders.Count < 2)
                {
                    return playProviders.FirstOrDefault();
                }

                if (config.PreferredPlayers.TryGetValue(m.MimeType.Common, out var v))
                {
                    var y = playProviders.FirstOrDefault(playProvider => playProvider.GetType().FullName == v);
                    if (y != null)
                    {
                        return y;
                    }
                }

                return await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (TopLevel.GetTopLevel(this) is Window hostWindow)
                    {
                        ChooseProvider w = new();
                        await w.SetProvidersAsync(playProviders);
                        await w.ShowDialog(hostWindow);

                        if (w.SetAsDefaultForFileType == true && w.Selected?.GetType().FullName is { } fullName)
                        {
                            config.PreferredPlayers[m.MimeType.Common] = fullName;
                            reader.Write(config, App._configPath);
                        }
                        return (IPlayProvider?)w.Selected;
                    }

                    var tcs = new TaskCompletionSource<IPlayProvider?>();
                    ShowChooseProviderOverlay(playProviders, (selected, setAsDefault) =>
                    {
                        if (setAsDefault && selected?.GetType().FullName is { } fullName)
                        {
                            config.PreferredPlayers[m.MimeType.Common] = fullName;
                            reader.Write(config, App._configPath);
                        }
                        tcs.TrySetResult(selected);
                    });
                    return await tcs.Task;
                });
            },
        };
        Logic.Mediator.OnMessageReceived += HandleMediatorMessage;
        Logic.DoQueueManipulationAction = action => Dispatcher.UIThread.Invoke(action);
        Logic.QueueManager.GetQueueSnapshot = () => Dispatcher.UIThread.CheckAccess()
            ? dc.queue.ToList()
            : Dispatcher.UIThread.Invoke(() => dc.queue.ToList());
        Logic.PlayerEnvironment = new SapAvaloniaPlayerEnviroment(Logic,
            Logic.PlayerContext.ServiceProvider.GetRequiredService<IConfigPathProvider>());

        AddHandler(DragDrop.DropEvent, Drop);
        AddHandler(DragDrop.DragOverEvent, DragOver);
        PlayButton.Click += PlayButton_Click;
        PauseButton.Click += PauseButton_Click;
        StopButton.Click += StopButton_Click;
        PB.PointerPressed += PB_PointerPressed;
        PB.PointerMoved += PB_PointerMoved;
        PB.PointerReleased += PB_PointerReleased;
        PB.KeyDown += PB_KeyDown;
        SizeChanged += MainView_SizeChanged;
        KeyDown += MainView_KeyDown;
        mainListBox.DoubleTapped += TreeView_DoubleTapped;
        mainListBox.KeyUp += TreeView_KeyPressed;
        Settings.Click += Settings_Click;
        CommandMenu.Click += CommandMenuClick;
        RepeatButton.Click += RepeatButton_Click;
        config.PropertyChanged += Config_PropertyChanged;
        DataContext = dc;
        BlurredBackgroundImage.Opacity = config.AlbumArtTransparency;
    }

    private void HandleMediatorMessage(object? sender, IMessage message)
    {
        switch (message)
        {
            case ResetUiScrollBarMessage:
                Dispatcher.UIThread.Post(() =>
                {
                    PB.Value = 0;
                    LT.Text = TimeSpan.Zero.ToString();
                    _seekBarTimer?.Start();
                });
                break;
            case SetScrollBarTextMessage m:
                Dispatcher.UIThread.Post(() =>
                {
                    PB.Maximum = m.Duration.TotalMilliseconds;
                    RT.Text = m.Duration.ToString(TimestampFormat);
                });
                break;
            case RefreshMetadataAndScrollBarMessage:
                Dispatcher.UIThread.Post(RefreshMetadataAndScrollBar);
                break;
            case ShowPlayerMessageBoxMessage m:
                Dispatcher.UIThread.Post(() => ShowStatus(m.Title, m.Message));
                break;
            case PostToUiMessage m:
                Dispatcher.UIThread.Post(m.Action);
                break;
        }
    }

    private void RefreshMetadataAndScrollBar()
    {
        if (_seekBarTimer is { IsEnabled: false }) _seekBarTimer.Start();
        if (CurrentSong?.Metadata == null) return;

        if (CurrentSong.Metadata.Title != null)
        {
            var nextTitle = CurrentSong.TitleOrURL() + " - Catenoid";
            dc.Title = nextTitle;
            TitleChanged?.Invoke(nextTitle);
        }

        var resourceName = CurrentSong.Metadata.SyncedLyrics?.Count is not null and not 0
            ? "SystemControlForegroundAccentBrush"
            : "SystemControlForegroundBaseHighBrush";
        if (this.TryFindResource(resourceName, ActualThemeVariant, out var result) && result is IBrush brush)
        {
            LyricsButton.Foreground = brush;
        }
        else
        {
            Log.Error("Failed to find {ResourceName}", resourceName);
        }

        HandleSongChangingImage();
    }

    private void HandleSongChangingImage()
    {
        if (CurrentSong?.Metadata?.Pictures?.Any() == true)
        {
            var newPicture = CurrentSong.Metadata.Pictures[0];

            var skip = Dispatcher.UIThread.Invoke(() =>
            {
                if (Image.Source != null && newPicture.Hash == CurrentAlbumArtHash)
                    return true;
                CurrentAlbumArtHash = newPicture.Hash;
                return false;
            });

            if (skip) return;

            var imageData = newPicture.Data;
            if (imageData == null) return;

            try
            {
                using var imageDataStream = imageData.GetStream();
                var rawImageStream = new MemoryStream();
                imageDataStream.CopyTo(rawImageStream);
                rawImageStream.Position = 0;

                MemoryStream? blurredStream = null;

                if (!config.DisableAlbumArtBlur)
                {
                    blurredStream = new MemoryStream();
                    using var stream = imageData.GetStream();
                    using var writableBitmap = SKBitmap.Decode(stream);
                    var info = new SKImageInfo(writableBitmap.Info.Width, writableBitmap.Info.Height);
                    using var surface = SKSurface.Create(info);

                    var canvas = surface.Canvas;
                    using var paint = new SKPaint();
                    paint.ImageFilter = SKImageFilter.CreateBlur(4, 4);
                    canvas.DrawBitmap(writableBitmap, SKPoint.Empty, paint: paint);

                    using var snapshot = surface.Snapshot();
                    using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 76);
                    using var imgStream = encoded.AsStream();
                    imgStream.CopyTo(blurredStream);
                    blurredStream.Position = 0;
                }

                Dispatcher.UIThread.InvokeAsync(() =>
                {
                    using (rawImageStream)
                    {
                        var newBmp = new Bitmap(rawImageStream);
                        var oldSource = Image.Source;
                        Image.Source = newBmp;

                        if (oldSource is IDisposable disposableSource)
                        {
                            disposableSource.Dispose();
                        }
                    }

                    if (config.DisableAlbumArtBlur || blurredStream == null) return;
                    using (blurredStream)
                    {
                        var blurBmp = new Bitmap(blurredStream);
                        var oldBlurSource = BlurredBackgroundImage.Source;
                        BlurredBackgroundImage.Opacity = config.AlbumArtTransparency;
                        BlurredBackgroundImage.Source = blurBmp;
                        AlbumArtScrim.IsVisible = true;

                        if (oldBlurSource is IDisposable disposableBlurSource)
                        {
                            disposableBlurSource.Dispose();
                        }

                        BackgroundChangeRequested?.Invoke(Brushes.Transparent);
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error loading image into main view");
            }
        }
        else
        {
            Dispatcher.UIThread.InvokeAsync(() =>
            {
                Image.Source = null;
                CurrentAlbumArtHash = null;

                var oldBlurSource = BlurredBackgroundImage.Source;
                BlurredBackgroundImage.Source = null;
                AlbumArtScrim.IsVisible = false;
                if (oldBlurSource is IDisposable disposableBlurSource)
                {
                    disposableBlurSource.Dispose();
                }

                if (config.DisableAlbumArtBlur) return;

                BackgroundChangeRequested?.Invoke(WindowExtensions.envBackend.GetString("SAPColor").ParseBackground());
            });
        }
    }

    public void Startup()
    {
        try
        {
            FindPrevShutdownAndLoad();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception trying to load previous tracks");
        }
    }

    public void Shutdown()
    {
        Logic.StopAutoLoading = true;
        config.PropertyChanged -= Config_PropertyChanged;
        if (config.AutoSave)
        {
            AutoSave(null);
        }

        Parallel.ForEach([.. Logic.MusicStatusInterfaces],
            musicStatusInterface => Logic.RemoveMsi(musicStatusInterface, Env));
        if (Player != null) Player.TrackEnd -= Logic.OutputDevice_PlaybackStopped;
        Logic.StopAutoLoading = true;
        Player?.Stop();
    }

    void FindPrevShutdownAndLoad()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Log.Information("FindPrevShutdownAndLoad: starting");
        ChangeAutoSaveInterval(config.AutoSaveInterval);
        if (!config.AutoSave || dc.Queue.Count != 0) return;
        var dirpath = Logic.PlayerContext.ServiceProvider.GetRequiredService<IConfigPathProvider>()
            .GetPath(AutoSavePlaylistPath);
        if (!Directory.Exists(dirpath)) return;
        var filepath = Path.Combine(dirpath, AutoSavePlaylistName);
        if (!File.Exists(filepath)) return;
        var pl = Logic.TryReadPlaylist(new WrappedFileStream(filepath));
        var trackCount = pl?.Tracks.Count() ?? 0;
        Log.Information("FindPrevShutdownAndLoad: TryReadPlaylist took {Ms} ms (tracks={Count})",
            sw.ElapsedMilliseconds, trackCount);
        if (pl == null || trackCount == 0) return;

        ShowProgress($"Restoring {trackCount} track(s)...");
        _ = Task.Run(() =>
        {
            try
            {
                var idx = 0;
                foreach (var song in pl.Tracks)
                {
                    foreach (var source in song.TrackLoadInfos)
                    {
                        var t0 = sw.ElapsedMilliseconds;
                        Logic.AddWithURLBad(source.URL, source.Source == "http", false);
                        Log.Information("FindPrevShutdownAndLoad: track {Idx} ({Url}) took {Ms} ms",
                            idx, source.URL, sw.ElapsedMilliseconds - t0);
                        break;
                    }
                    idx++;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    HideProgress();
                    if (pl.IndexOfActive == null) return;
                    var activeIdx = pl.IndexOfActive.Value;
                    var activePos = pl.PositionOfActive ?? 1;
                    if (dc.Queue.Count <= activeIdx) return;
                    var tActive = sw.ElapsedMilliseconds;
                    Logic.HandleSongChanging(dc.Queue[activeIdx]);
                    Logic.SetPosition(activePos);
                    Log.Information("FindPrevShutdownAndLoad: HandleSongChanging + SetPosition took {Ms} ms (total={TotalMs} ms)",
                        sw.ElapsedMilliseconds - tActive, sw.ElapsedMilliseconds);
                });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception restoring previous tracks in background");
                Dispatcher.UIThread.Post(() =>
                {
                    HideProgress();
                    ShowStatus("Could not restore previous session", ex.Message);
                });
            }
        });
    }

    private void Config_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender != reader) return;
        switch (e.PropertyName)
        {
            case "LoopType":
                dc?.SetLoopType?.Invoke(config.LoopType);
                break;
            case "Volume":
                dc?.VolumeChanged?.Invoke(config.Volume);
                break;
            case "AlbumArtTransparency":
                Dispatcher.UIThread.Post(() => BlurredBackgroundImage.Opacity = config.AlbumArtTransparency);
                break;
            case "AutoSaveInterval":
                ChangeAutoSaveInterval(config.AutoSaveInterval);
                break;
        }
    }

    void ChangeAutoSaveInterval(double s)
    {
        if (s > 1)
        {
            if (autoSaveTimer == null)
            {
                autoSaveTimer = new(AutoSave, null, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(s));
            }
            else
            {
                autoSaveTimer?.Change(TimeSpan.Zero, TimeSpan.FromSeconds(s));
            }
            return;
        }

        autoSaveTimer?.Dispose();
        autoSaveTimer = null;
    }

    private void AutoSave(object? state)
    {
        try
        {
            if (dc?.queue == null) return;
            Log.Information("Autosaving");
            var queue = Logic.GetQueueCopy();
            var dirpath = Logic.PlayerContext.ServiceProvider.GetRequiredService<IConfigPathProvider>()
                .GetPath(AutoSavePlaylistPath);
            Directory.CreateDirectory(dirpath);
            lock (_autoSaveLock)
            {
                using var s = new FileStream(Path.Combine(dirpath, AutoSavePlaylistName), FileMode.Create,
                    FileAccess.Write, FileShare.ReadWrite);
                SilverPlaylistHelper.SerialiseBrotli(SilverPlaylistHelper.FromQueueCopy(queue, Env), s);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during autosave");
        }
    }

    private void RepeatButton_Click(object? sender, RoutedEventArgs e)
    {
        dc.LoopType = dc.LoopType switch
        {
            RepeatState.None => RepeatState.One,
            RepeatState.One => RepeatState.Queue,
            RepeatState.Queue => RepeatState.None,
            _ => dc.LoopType
        };
    }

    public void SetProgressBarColour(IBrush c)
    {
        dc.GradientStops = c switch
        {
            LinearGradientBrush lgb => lgb.GradientStops,
            SolidColorBrush scb => [new(scb.Color, 0)],
            _ => [new(KnownColor.Coral.ToColor(), 0)]
        };
    }

    private void Settings_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mw)
        {
            var s = new Settings(mw);
            s.Show();
            return;
        }
        ShowSimpleSettingsOverlay();
    }

    private void CommandMenuClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window)
        {
            CommandPalette p = new();
            p.Show();
            return;
        }
        ShowCommandPaletteOverlay();
    }

    private void LyricsButton_Click(object? sender, RoutedEventArgs e) => OpenLyrics();

    public void OpenLyrics()
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mw)
        {
            LyricsView i = new(mw);
            i.Show();
            return;
        }
        ShowLyricsOverlay();
    }

    public void Metadata_Click(object? sender, PointerPressedEventArgs e)
    {
        if (CurrentSong == null) return;
        var point = e.GetCurrentPoint(sender as Control);
        if (TopLevel.GetTopLevel(this) is Window)
        {
            if (point.Properties.IsRightButtonPressed)
            {
                RawMetadataView rawMetadataView = new(CurrentSong);
                rawMetadataView.Show();
                return;
            }

            metadataView = new MetadataView();
            metadataView.LoadSong(CurrentSong);
            metadataView.Show();
            return;
        }
        ShowMetadataOverlay(CurrentSong);
    }

    private void QueueManagement(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mw)
        {
            PlaylistWindow playlistWindow = new(mw);
            playlistWindow.Show();
        }
    }

    public void OpenPairPhone()
    {
        if (TopLevel.GetTopLevel(this) is Window)
        {
            PairPhoneWindow pairWindow = new(this);
            pairWindow.Show();
            return;
        }

        var endpoints = PairPhoneWindow.GetLanEndpoints(36169);
        var url = endpoints[0].Url;
        var qrBitmap = PairPhoneWindow.RenderQrBitmap(url, 8);
        var qrImage = new Image
        {
            Source = qrBitmap,
            Width = 220,
            Height = 220
        };
        RenderOptions.SetBitmapInterpolationMode(qrImage, BitmapInterpolationMode.None);
        var qrBorder = new Border
        {
            Background = Brushes.White,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = qrImage
        };
        var urlBox = new TextBox { Text = url, IsReadOnly = true };
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(new TextBlock
        {
            Text = "Scan this QR code with your phone to control playback on the same network.",
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(qrBorder);
        stack.Children.Add(urlBox);
        ShowOverlay("Pair phone", new ScrollViewer { Content = stack }, onClosed: () =>
        {
            qrImage.Source = null;
            qrBitmap.Dispose();
        });
    }

    private void TreeView_DoubleTapped(object? sender, RoutedEventArgs e) => TreeViewPressed();

    private void TreeView_KeyPressed(object? sender, KeyEventArgs e)
    {
        if (e.Handled || mainListBox.ContextMenu?.IsOpen == true) return;
        if (e.Key is Key.Enter or Key.Space)
        {
            TreeViewPressed();
        }
    }

    void TreeViewPressed()
    {
        if (mainListBox.SelectedItem is Song song)
        {
            Logic.HandleSongChanging(song);
        }
    }

    private void StopButton_Click(object? sender, RoutedEventArgs e) => RemoveTrack();
    private void PauseButton_Click(object? x, RoutedEventArgs y) => Logic.Pause();
    private void PlayButton_Click(object? x, RoutedEventArgs y) => Logic.Play();

    public void RemoveTrack()
    {
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            dc.Title = "Catenoid";
            TitleChanged?.Invoke("Catenoid");
        });
        Logic.RemoveTrack();
    }

    private async void QueueItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control control) return;
        if (!e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) return;
        if (control.DataContext is not Song song) return;
        var sourceIndex = dc.Queue.IndexOf(song);
        if (sourceIndex < 0) return;

        mainListBox.SelectedItem = song;

        var dragData = new DataTransfer();
        dragData.Add(DataTransferItem.Create(_queueReorderFormat, sourceIndex.ToString()));
        await DragDrop.DoDragDropAsync(e, dragData, DragDropEffects.Move);
    }

    private void UpdateSeekFromPointer(PointerEventArgs e, bool commitToPlayer)
    {
        if (PB.Bounds.Width <= 0 || PB.Maximum <= PB.Minimum) return;
        var sp = e.GetPosition(PB);
        var ratio = Math.Clamp(sp.X / PB.Bounds.Width, 0, 1);
        var a = PB.Minimum + (PB.Maximum - PB.Minimum) * ratio;
        PB.Value = a;
        var at = TimeSpan.FromMilliseconds(a);
        LT.Text = at.ToString(TimestampFormat);
        if (commitToPlayer)
        {
            Player?.SetPosition(at);
        }
    }

    private void PB_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(PB).Properties.IsLeftButtonPressed) return;
        _isSeekingWithPointer = true;
        UpdateSeekFromPointer(e, commitToPlayer: false);
    }

    private void PB_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isSeekingWithPointer) return;
        UpdateSeekFromPointer(e, commitToPlayer: false);
    }

    private void PB_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isSeekingWithPointer)
        {
            _isSeekingWithPointer = false;
        }
        UpdateSeekFromPointer(e, commitToPlayer: true);
    }

    private void PB_KeyDown(object? sender, KeyEventArgs e)
    {
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? TimeSpan.FromSeconds(30)
            : TimeSpan.FromSeconds(5);

        if (e.Key == Key.Left)
        {
            SeekByDelta(-step);
            e.Handled = true;
        }
        else if (e.Key == Key.Right)
        {
            SeekByDelta(step);
            e.Handled = true;
        }
    }

    private void SeekByDelta(TimeSpan delta)
    {
        if (PB.Maximum <= 0) return;
        var current = Player?.GetPosition() ?? TimeSpan.FromMilliseconds(PB.Value);
        var targetMs = Math.Clamp((current + delta).TotalMilliseconds, PB.Minimum, PB.Maximum);
        var target = TimeSpan.FromMilliseconds(targetMs);
        PB.Value = targetMs;
        LT.Text = target.ToString(TimestampFormat);
        Player?.SetPosition(target);
    }

    private void SeekBarUpdate(object? sender, EventArgs e)
    {
        try
        {
            if (!IsVisible) return;
            var state = Player?.GetPlaybackState();
            switch (state)
            {
                case PlaybackState.Playing:
                {
                    if (_isSeekingWithPointer) break;
                    var x = Player?.GetPosition() ?? TimeSpan.Zero;
                    PB.Value = x.TotalMilliseconds % PB.Maximum;
                    LT.Text = x.ToString(TimestampFormat);
                    if (x.TotalMilliseconds >= PB.Maximum)
                    {
                        _seekBarTimer?.Stop();
                    }
                    break;
                }
                case PlaybackState.Paused or PlaybackState.Buffering:
                    break;
                default:
                    _seekBarTimer?.Stop();
                    break;
            }
        }
        catch (Exception ex)
        {
            Logic.Log.Error(ex, "Error in SeekBarTimer Tick");
            _seekBarTimer?.Stop();
        }
    }

    private int GetDropTargetIndex(DragEventArgs e)
    {
        var point = e.GetPosition(mainListBox);
        for (var i = 0; i < mainListBox.ItemCount; i++)
        {
            if (mainListBox.ContainerFromIndex(i) is Control container && container.Bounds.Contains(point))
            {
                return i;
            }
        }

        return dc.Queue.Count;
    }

    private void ReorderQueueItem(int sourceIndex, int targetIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= dc.Queue.Count) return;
        targetIndex = Math.Clamp(targetIndex, 0, dc.Queue.Count);
        if (sourceIndex == targetIndex || sourceIndex + 1 == targetIndex) return;

        var song = dc.Queue[sourceIndex];
        Logic.ReorderQueue(sourceIndex, targetIndex);
        mainListBox.SelectedItem = song;
    }

    private void DragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Formats.Contains(_queueReorderFormat))
        {
            e.DragEffects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (e.Source is Control { Name: "MoveTarget" })
            e.DragEffects &= DragDropEffects.Move;
        else if (e.DataTransfer.Formats.Any(x => x == DataFormat.Text || x == DataFormat.File) ||
                 e.DataTransfer.Formats.Any(x =>
                     x.Identifier is "UniformResourceLocatorW" or "text/x-moz-url" or "text/uri-list"))
            e.DragEffects = DragDropEffects.Copy;
        else
            e.DragEffects = DragDropEffects.None;
    }

    private void Drop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Formats.Contains(_queueReorderFormat))
        {
            var sourceIndexText = e.DataTransfer.TryGetValue(_queueReorderFormat) as string;
            if (sourceIndexText != null && int.TryParse(sourceIndexText, out var sourceIndex))
            {
                var targetIndex = GetDropTargetIndex(e);
                ReorderQueueItem(sourceIndex, targetIndex);
                e.DragEffects = DragDropEffects.Move;
                e.Handled = true;
                return;
            }
        }

        if (e.Source is Control { Name: "MoveTarget" })
            e.DragEffects &= DragDropEffects.Move;
        else
            e.DragEffects &= DragDropEffects.Copy;
        if (e.DataTransfer.Formats.Any(x => x == DataFormat.File))
        {
            var files = e!.DataTransfer.TryGetFiles();
            if (files != null)
            {
                ProcessDroppedFiles(files.Select(x => x.TryGetLocalPath()).Where(x => x != null).Cast<string>());
            }
        }

        if (e.DataTransfer.Formats.All(x =>
                x.Identifier != "UniformResourceLocatorW" &&
                x.Identifier is not "text/x-moz-url" and not "text/uri-list" and not "Text")) return;

        var url = e!.DataTransfer!.TryGetText();
        if (url == null && e.DataTransfer.Formats.Any(x => x.Identifier == "text/x-moz-url"))
        {
            url = e!.DataTransfer.TryGetValue(DataFormat.CreateStringPlatformFormat("text/x-moz-url"));
        }
        else if (url == null && e.DataTransfer.Formats.Any(x => x.Identifier == "text/uri-list"))
        {
            url = e!.DataTransfer.TryGetValue(DataFormat.CreateStringPlatformFormat("text/uri-list"));
        }

        if (string.IsNullOrEmpty(url)) return;
        if (url.Contains('\n'))
        {
            ProcessDroppedFiles(url.Split('\n'));
        }
        else
        {
            ProcessDroppedFiles([url]);
        }
    }

    private void ProcessDroppedFiles(IEnumerable<string> files)
    {
        var paths = files.ToArray();
        if (paths.Length == 0) return;
        ShowProgress($"Loading {paths.Length} item(s)...");
        _ = Task.Run(() =>
        {
            try
            {
                Logic.ProcessFiles(paths);
                Dispatcher.UIThread.Post(HideProgress);
            }
            catch (Exception ex)
            {
                Logic.Log?.Error(ex, "Failed to load dropped files");
                Dispatcher.UIThread.Post(() =>
                {
                    HideProgress();
                    ShowStatus("Could not load files", ex.Message);
                });
            }
        });
    }

    private void PushUndoSnapshot(IEnumerable<Song?> songs)
    {
        var snapshot = new List<(int Index, Song Song)>();
        foreach (var song in songs)
        {
            if (song == null) continue;
            var idx = dc.queue.IndexOf(song);
            if (idx >= 0)
            {
                snapshot.Add((idx, song));
            }
        }

        if (snapshot.Count > 0)
        {
            snapshot.Sort((a, b) => a.Index.CompareTo(b.Index));
            _undoStack.Push(snapshot);
            UpdateUndoMenuState();
        }
    }

    private void UpdateUndoMenuState()
    {
        if (UndoMenuItem == null) return;
        UndoMenuItem.IsEnabled = _undoStack.Count > 0;
        UndoMenuItem.Header = _undoStack.Count > 0
            ? $"Undo remove ({_undoStack.Peek().Count})"
            : "Undo";
    }

    public void UndoLastRemoval(object? sender, RoutedEventArgs? e)
    {
        if (_undoStack.Count == 0) return;
        var items = _undoStack.Pop();
        foreach (var (index, song) in items)
        {
            var insertAt = Math.Clamp(index, 0, dc.queue.Count);
            if (!dc.queue.Contains(song))
            {
                dc.queue.Insert(insertAt, song);
            }
        }
        UpdateUndoMenuState();
        ShowStatus(null, $"Restored {items.Count} track(s) to queue.");
    }

    public void ClearAll(object? sender, RoutedEventArgs? e)
    {
        if (dc.queue.Count == 0) return;
        PushUndoSnapshot(dc.queue.ToList());
        Logic.ClearAll();
        ShowStatus(null, "Queue cleared. Press Ctrl+Z to undo.");
    }

    public async void AddFile(object? sender, RoutedEventArgs? e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider == null) return;

            var (mimeTypes, fileExten) = Logic.SupportedTrackAndPlaylistMimes();
            fileExten = fileExten.Select(x => '*' + x).ToList();
            if (OperatingSystem.IsAndroid())
            {
                mimeTypes =
                [
                    .. mimeTypes,
                    "audio/*",
                    "audio/flac",
                    "audio/x-flac",
                    "audio/mpeg",
                    "audio/mp3",
                    "audio/ogg",
                    "audio/wav",
                    "audio/mp4",
                    "audio/aac",
                    "text/plain",
                    "application/octet-stream"
                ];
            }
            var fileDialogFilters = new List<FilePickerFileType>
            {
                new("Audio and playlists")
                {
                    Patterns = [.. fileExten, "*.lrc"],
                    MimeTypes = mimeTypes
                },
                new("All files")
                    { Patterns = ["*"], MimeTypes = ["*/*"] }
            };

            fileDialogFilters.AddRange(Logic.PlayableMimes.Where(x => x.FileExtensions.Length > 0).Select(mime =>
                new FilePickerFileType(mime.FileExtensions[0].ToUpper() + " files")
                {
                    MimeTypes = mime.AlternativeTypes.Union(new List<string>() { mime.Common }).ToList(),
                    Patterns = mime.FileExtensions.Select(x => "*" + x).ToList()
                }));

            fileDialogFilters.AddRange(Logic.PlaylistReaders.SelectMany(x => x.SupportedMimes).Distinct()
                .Where(x => x.FileExtensions.Length > 0).Select(mime =>
                    new FilePickerFileType(mime.FileExtensions[0].ToUpper() + " files")
                    {
                        MimeTypes = mime.AlternativeTypes.Union(new List<string>() { mime.Common }).ToList(),
                        Patterns = mime.FileExtensions.Select(x => "*" + x).ToList()
                    }));

            var u = config.DialogStartLoc;
            IStorageFolder? musicfolder = null;
            if (!string.IsNullOrEmpty(u))
            {
                if (Enum.TryParse<WellKnownFolder>(u, out var folder))
                {
                    musicfolder = await topLevel.StorageProvider.TryGetWellKnownFolderAsync(folder);
                }
                else
                {
                    musicfolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(u);
                }
            }

            var a = await topLevel.StorageProvider.OpenFilePickerAsync(new()
            {
                AllowMultiple = true,
                Title = "Add files to the queue",
                FileTypeFilter = fileDialogFilters,
                SuggestedStartLocation = musicfolder
            });
            if (a != null && a.Count > 0)
            {
                var resolvedPaths = new List<string>(a.Count);
                var pickedLrcs = new List<string>();
                string? batchCacheDir = null;
                foreach (var file in a)
                {
                    var local = file.TryGetLocalPath();
                    string resolved;
                    if (!string.IsNullOrEmpty(local) && File.Exists(local))
                    {
                        resolved = local;
                    }
                    else
                    {
                        batchCacheDir ??= Path.Combine(Path.GetTempPath(), "CatenoidPicked", Guid.NewGuid().ToString("N")[..8]);
                        Directory.CreateDirectory(batchCacheDir);
                        var safeName = Path.GetFileName(file.Name);
                        if (string.IsNullOrWhiteSpace(safeName)) safeName = $"{Guid.NewGuid():N}.audio";
                        var destPath = Path.Combine(batchCacheDir, safeName);
                        await using var src = await file.OpenReadAsync();
                        await using var dst = File.Create(destPath);
                        await src.CopyToAsync(dst);
                        resolved = destPath;
                    }

                    if (resolved.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase))
                    {
                        pickedLrcs.Add(resolved);
                    }
                    else
                    {
                        resolvedPaths.Add(resolved);
                    }
                }

                if (pickedLrcs.Count > 0)
                {
                    ApplyPickedLrcFiles(pickedLrcs);
                }
                if (resolvedPaths.Count > 0)
                {
                    ProcessDroppedFiles(resolvedPaths);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to open file picker");
            ShowStatus("Could not open files", ex.Message);
        }
    }

    public void RemoveSelected(object? sender, RoutedEventArgs? e)
    {
        var selected = dc.Selection.SelectedItems.Where(x => x != null).ToList();
        if (selected.Count == 0) return;
        PushUndoSnapshot(selected);
        Logic.RemoveSongs(selected);
    }

    private void ShowInFolder(object? sender, RoutedEventArgs e)
    {
        foreach (var selected in dc.Selection.SelectedItems)
        {
            var url = selected?.URI;
            if (!string.IsNullOrEmpty(url))
            {
                EnvironmentExtensions.OpenFolder(url);
            }
        }
    }

    private async void SaveQueue(object? sender, RoutedEventArgs? e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider == null) return;

            var a = await topLevel.StorageProvider.SaveFilePickerAsync(new()
            {
                DefaultExtension = ".spl.br",
                FileTypeChoices =
                [
                    new FilePickerFileType("Brotli compressed SilverAudioPlayer playlist file (.spl.br)")
                    {
                        MimeTypes = ["application/silverplaylist+br"],
                        Patterns = ["*.spl.br"]
                    }
                ]
            });
            if (a == null) return;
            var queue = Logic.GetQueueCopy();
            await using var stream = await a.OpenWriteAsync();
            SilverPlaylistHelper.SerialiseBrotli(SilverPlaylistHelper.FromQueueCopy(queue, Env), stream);
            ShowStatus(null, $"Saved queue ({queue.Count} tracks).");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save queue");
            ShowStatus("Could not save queue", ex.Message);
        }
    }

    private void QueueContextMenu_Opening(object? sender, CancelEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        for (var i = menu.Items.Count - 1; i >= 0; i--)
        {
            if (menu.Items[i] is Control { Tag: "PluginSongAction" })
            {
                menu.Items.RemoveAt(i);
            }
        }

        var selectedSongs = mainListBox.SelectedItems?.OfType<Song>().ToList() ?? [];
        var targetSong = selectedSongs.FirstOrDefault() ?? CurrentSong;

        var providers = Logic.GetSongActionProviders();

        var injected = new List<SongAction>();
        foreach (var provider in providers)
        {
            try
            {
                injected.AddRange(provider.GetActionsForSong(targetSong, selectedSongs, Env));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error getting song actions from {provider.GetType().Name}: {ex.Message}");
            }
        }

        if (injected.Count == 0) return;

        menu.Items.Add(new Separator { Tag = "PluginSongAction" });
        foreach (var action in injected)
        {
            var item = new MenuItem
            {
                Header = action.Label,
                Tag = "PluginSongAction"
            };
            item.Click += async (_, _) =>
            {
                try
                {
                    await action.Execute();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error executing song action '{action.Label}': {ex.Message}");
                }
            };
            menu.Items.Add(item);
        }
    }

    private void ShowStatus(string? title, string message)
    {
        StatusTitleText.Text = title ?? string.Empty;
        StatusTitleText.IsVisible = !string.IsNullOrWhiteSpace(title);
        StatusMessageText.Text = message;
        LoadProgressBar.IsVisible = false;
        StatusBanner.IsVisible = true;
    }

    private void ShowProgress(string message)
    {
        StatusTitleText.Text = string.Empty;
        StatusTitleText.IsVisible = false;
        StatusMessageText.Text = message;
        LoadProgressBar.IsVisible = true;
        StatusBanner.IsVisible = true;
    }

    private void HideProgress()
    {
        LoadProgressBar.IsVisible = false;
        if (!StatusTitleText.IsVisible)
        {
            StatusBanner.IsVisible = false;
        }
    }

    private void DismissStatus_Click(object? sender, RoutedEventArgs e)
    {
        StatusBanner.IsVisible = false;
    }

    private void MainView_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var height = e.NewSize.Height;
        dc.IsWideQueueLayout = width >= 520;

        if (width < 520)
        {
            // Mobile / 21:9 Portrait: queue at top, controls at bottom in thumb reach
            MainGrid.RowDefinitions = new RowDefinitions("*,Auto,Auto");
            Grid.SetRow(mainListBox, 0);
            Grid.SetRow(StatusBanner, 1);
            Grid.SetRow(HeaderBorder, 2);

            Grid.SetRow(AlbumArtBorder, 0);
            Grid.SetColumn(AlbumArtBorder, 0);
            Grid.SetColumnSpan(AlbumArtBorder, 2);
            AlbumArtBorder.HorizontalAlignment = HorizontalAlignment.Center;
            AlbumArtBorder.Width = 96;
            AlbumArtBorder.Height = 96;
            AlbumArtBorder.Margin = new Thickness(0, 0, 0, 4);
            AlbumArtBorder.IsVisible = height >= 640;

            Grid.SetRow(ControlsContainer, 1);
            Grid.SetColumn(ControlsContainer, 0);
            Grid.SetColumnSpan(ControlsContainer, 2);
            ControlsContainer.Margin = new Thickness(0, 4, 0, 4);

            Grid.SetRow(PrimaryControlsGrid, 0);
            Grid.SetColumn(PrimaryControlsGrid, 0);
            Grid.SetColumnSpan(PrimaryControlsGrid, 2);

            Grid.SetRow(SecondaryControlsGrid, 1);
            Grid.SetColumn(SecondaryControlsGrid, 0);
            Grid.SetColumnSpan(SecondaryControlsGrid, 2);
            SecondaryControlsGrid.IsVisible = height >= 340;

            PB.Height = 36;
            VolumeBar.IsVisible = height >= 320;
            SetControlHeights(48, 44);
            return;
        }

        // Desktop & Landscape: header at top, queue below
        MainGrid.RowDefinitions = new RowDefinitions("Auto,Auto,*");
        Grid.SetRow(HeaderBorder, 0);
        Grid.SetRow(StatusBanner, 1);
        Grid.SetRow(mainListBox, 2);

        if (width >= 600 && height < 460)
        {
            // 21:9 Landscape / short wide phone layout: side-by-side art + single compact controls row
            Grid.SetRow(AlbumArtBorder, 0);
            Grid.SetColumn(AlbumArtBorder, 0);
            Grid.SetColumnSpan(AlbumArtBorder, 1);
            AlbumArtBorder.HorizontalAlignment = HorizontalAlignment.Left;
            AlbumArtBorder.Width = 108;
            AlbumArtBorder.Height = 108;
            AlbumArtBorder.Margin = new Thickness(0);
            AlbumArtBorder.IsVisible = true;

            Grid.SetRow(ControlsContainer, 0);
            Grid.SetColumn(ControlsContainer, 1);
            Grid.SetColumnSpan(ControlsContainer, 1);
            ControlsContainer.Margin = new Thickness(8, 2, 0, 2);

            Grid.SetRow(PrimaryControlsGrid, 0);
            Grid.SetColumn(PrimaryControlsGrid, 0);
            Grid.SetColumnSpan(PrimaryControlsGrid, 1);

            Grid.SetRow(SecondaryControlsGrid, 0);
            Grid.SetColumn(SecondaryControlsGrid, 1);
            Grid.SetColumnSpan(SecondaryControlsGrid, 1);
            SecondaryControlsGrid.IsVisible = true;

            PB.Height = 28;
            VolumeBar.IsVisible = height >= 340;
            SetControlHeights(44, 44);
        }
        else if (width < 760)
        {
            // Medium / compact tablet layout
            Grid.SetRow(AlbumArtBorder, 0);
            Grid.SetColumn(AlbumArtBorder, 0);
            Grid.SetColumnSpan(AlbumArtBorder, 1);
            AlbumArtBorder.HorizontalAlignment = HorizontalAlignment.Left;
            AlbumArtBorder.Width = 128;
            AlbumArtBorder.Height = 128;
            AlbumArtBorder.Margin = new Thickness(0);
            AlbumArtBorder.IsVisible = true;

            Grid.SetRow(ControlsContainer, 0);
            Grid.SetColumn(ControlsContainer, 1);
            Grid.SetColumnSpan(ControlsContainer, 1);
            ControlsContainer.Margin = new Thickness(8, 4, 0, 4);

            Grid.SetRow(PrimaryControlsGrid, 0);
            Grid.SetColumn(PrimaryControlsGrid, 0);
            Grid.SetColumnSpan(PrimaryControlsGrid, 2);

            Grid.SetRow(SecondaryControlsGrid, 1);
            Grid.SetColumn(SecondaryControlsGrid, 0);
            Grid.SetColumnSpan(SecondaryControlsGrid, 2);
            SecondaryControlsGrid.IsVisible = true;

            PB.Height = 40;
            VolumeBar.IsVisible = true;
            SetControlHeights(52, 46);
        }
        else
        {
            // Desktop / large layout: 256x256 art with zero margin + single 7-button row
            Grid.SetRow(AlbumArtBorder, 0);
            Grid.SetColumn(AlbumArtBorder, 0);
            Grid.SetColumnSpan(AlbumArtBorder, 1);
            AlbumArtBorder.HorizontalAlignment = HorizontalAlignment.Left;
            AlbumArtBorder.Width = 256;
            AlbumArtBorder.Height = 256;
            AlbumArtBorder.Margin = new Thickness(0);
            AlbumArtBorder.IsVisible = true;

            Grid.SetRow(ControlsContainer, 0);
            Grid.SetColumn(ControlsContainer, 1);
            Grid.SetColumnSpan(ControlsContainer, 1);
            ControlsContainer.Margin = new Thickness(10, 10, 0, 10);

            Grid.SetRow(PrimaryControlsGrid, 0);
            Grid.SetColumn(PrimaryControlsGrid, 0);
            Grid.SetColumnSpan(PrimaryControlsGrid, 1);

            Grid.SetRow(SecondaryControlsGrid, 0);
            Grid.SetColumn(SecondaryControlsGrid, 1);
            Grid.SetColumnSpan(SecondaryControlsGrid, 1);
            SecondaryControlsGrid.IsVisible = true;

            PB.Height = 50;
            VolumeBar.IsVisible = true;
            SetControlHeights(70, 70);
        }
    }

    private void SetControlHeights(double primaryHeight, double secondaryHeight)
    {
        PlayButton.Height = primaryHeight;
        PauseButton.Height = primaryHeight;
        StopButton.Height = primaryHeight;
        RepeatButton.Height = secondaryHeight;
        LyricsButton.Height = secondaryHeight;
        Settings.Height = secondaryHeight;
        CommandMenu.Height = secondaryHeight;
    }

    private async void MainView_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (ctrl && e.Key == Key.Z)
        {
            UndoLastRemoval(sender, null);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.O)
        {
            AddFile(sender, null);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.S)
        {
            SaveQueue(sender, null);
            e.Handled = true;
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (ctrl && e.Key == Key.C && clipboard != null)
        {
            var selected = dc.Selection.SelectedItems.Where(x => x != null).Cast<Song>().ToList();
            if (selected.Count == 0 && CurrentSong != null)
            {
                selected.Add(CurrentSong);
            }
            if (selected.Count > 0)
            {
                var text = string.Join(Environment.NewLine, selected.Select(s => s.URI));
                await clipboard.SetTextAsync(text);
                ShowStatus(null, $"Copied {selected.Count} track path(s) to clipboard.");
                e.Handled = true;
            }
            return;
        }

        if (ctrl && e.Key == Key.V && clipboard != null)
        {
            using var data = await clipboard.TryGetDataAsync();
            var text = data != null ? await data.TryGetTextAsync() : null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length > 0)
                {
                    ProcessDroppedFiles(lines);
                    e.Handled = true;
                }
            }
            return;
        }

        if (e.Key == Key.Delete && mainListBox.IsKeyboardFocusWithin)
        {
            RemoveSelected(sender, null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.MediaPlayPause || (e.Key == Key.Space && !mainListBox.IsKeyboardFocusWithin && e.Source is not Button))
        {
            if (Player?.GetPlaybackState() == PlaybackState.Playing)
            {
                Logic.Pause();
            }
            else
            {
                Logic.Play();
            }
            e.Handled = true;
        }
    }

    private void CloseOverlay_Click(object? sender, RoutedEventArgs e)
    {
        var onClosed = _onOverlayClosed;
        _onOverlayClosed = null;
        OverlayContent.Content = null;
        SingleViewOverlay.IsVisible = false;
        onClosed?.Invoke();
    }

    private void ShowOverlay(string title, Control content, Action? onClosed = null)
    {
        var prevClosed = _onOverlayClosed;
        _onOverlayClosed = null;
        prevClosed?.Invoke();

        _onOverlayClosed = onClosed;
        OverlayTitleText.Text = title;
        OverlayContent.Content = content;
        SingleViewOverlay.IsVisible = true;
    }

    private void ShowChooseProviderOverlay(List<IPlayProvider> providers, Action<IPlayProvider?, bool> onSelected)
    {
        var list = new ListBox
        {
            ItemsSource = providers.Select(p => p.Name).ToList(),
            SelectedIndex = 0
        };
        var defaultBox = new CheckBox { Content = "Set as default for this file type" };
        var confirm = new Button { Content = "Use", MinHeight = 44 };
        confirm.Click += (_, _) =>
        {
            var idx = list.SelectedIndex;
            var chosen = idx >= 0 && idx < providers.Count ? providers[idx] : providers.FirstOrDefault();
            _onOverlayClosed = null;
            CloseOverlay_Click(null, new RoutedEventArgs());
            onSelected(chosen, defaultBox.IsChecked == true);
        };
        var panel = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto"), RowSpacing = 8 };
        panel.Children.Add(list);
        Grid.SetRow(defaultBox, 1);
        panel.Children.Add(defaultBox);
        Grid.SetRow(confirm, 2);
        panel.Children.Add(confirm);
        ShowOverlay("Choose player", panel, onClosed: () => onSelected(null, false));
    }

    private void ShowLyricsOverlay()
    {
        var lyricsText = CurrentSong?.Metadata?.SyncedLyrics is { Count: > 0 } synced
            ? string.Join(Environment.NewLine, synced.Select(l => l.Content))
            : CurrentSong?.Metadata?.Lyrics ?? "No lyrics available for the current track.";
        var scroll = new ScrollViewer
        {
            Content = new SelectableTextBlock
            {
                Text = lyricsText,
                FontSize = Math.Max(16, config.LyricsFontSize * 0.5),
                TextWrapping = TextWrapping.Wrap
            }
        };
        ShowOverlay("Lyrics", scroll);
    }

    private void ShowMetadataOverlay(Song song)
    {
        var m = song.Metadata;
        var lines = new List<string>
        {
            $"Title: {m?.Title ?? song.URI}",
            $"Artist: {m?.Artist ?? "Unknown"}",
            $"Album: {m?.Album ?? "Unknown"}",
            $"Track: {m?.TrackNumber}",
            $"Disc: {m?.DiscNumber}",
            $"Year: {m?.Year}",
            $"Duration: {m?.Duration}"
        };
        var scroll = new ScrollViewer
        {
            Content = new SelectableTextBlock
            {
                Text = string.Join(Environment.NewLine, lines),
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap
            }
        };
        ShowOverlay("Metadata", scroll);
    }

    private void ShowSimpleSettingsOverlay()
    {
        var autoSave = new ToggleSwitch
        {
            IsChecked = config.AutoSave,
            OnContent = "On",
            OffContent = "Off"
        };
        autoSave.IsCheckedChanged += (_, _) => config.AutoSave = autoSave.IsChecked == true;

        var fontSize = new NumericUpDown
        {
            Value = (decimal)config.LyricsFontSize,
            Minimum = 12,
            Maximum = 120
        };
        fontSize.ValueChanged += (_, _) =>
        {
            if (fontSize.Value.HasValue) config.LyricsFontSize = (double)fontSize.Value.Value;
        };

        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(new TextBlock { Text = "Autosave on exit", FontWeight = FontWeight.SemiBold });
        stack.Children.Add(autoSave);
        stack.Children.Add(new TextBlock { Text = "Lyrics font size", FontWeight = FontWeight.SemiBold });
        stack.Children.Add(fontSize);
        ShowOverlay("Settings", new ScrollViewer { Content = stack });
    }

    private void ShowCommandPaletteOverlay()
    {
        var search = new TextBox { PlaceholderText = "Search commands..." };
        var list = new ListBox
        {
            ItemsSource = App.CommandPalette.Search(string.Empty),
            ItemTemplate = new FuncDataTemplate<ICommandPaletteItem>((item, _) =>
                new TextBlock { Text = item?.HumanName ?? string.Empty })
        };
        search.TextChanged += (_, _) => list.ItemsSource = App.CommandPalette.Search(search.Text ?? string.Empty);
        list.Tapped += (_, _) =>
        {
            if (list.SelectedItem is ICommandPaletteItem item)
            {
                CloseOverlay_Click(null, new RoutedEventArgs());
                item.Execute(Env);
            }
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8 };
        grid.Children.Add(search);
        Grid.SetRow(list, 1);
        grid.Children.Add(list);
        ShowOverlay("Commands", grid);
    }

    private void ApplyPickedLrcFiles(List<string> lrcPaths)
    {
        foreach (var lrcPath in lrcPaths)
        {
            try
            {
                var stem = Path.GetFileNameWithoutExtension(lrcPath);
                var text = File.ReadAllText(lrcPath);
                var parsed = LrcParser.Parse(text);
                var target = dc.queue.FirstOrDefault(s =>
                    string.Equals(Path.GetFileNameWithoutExtension(s.URI), stem, StringComparison.OrdinalIgnoreCase))
                    ?? CurrentSong;
                if (target?.Metadata is MetadataCombo combo)
                {
                    target.Metadata = new MetadataCombo([.. combo.OriginalMetadata, new LrcSidecarMetadata(text, parsed)], []);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to load picked LRC file {Path}", lrcPath);
            }
        }
        ShowStatus(null, $"Loaded {lrcPaths.Count} lyric file(s).");
    }

    public async void AddFolder(object? sender, RoutedEventArgs? e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.StorageProvider == null) return;

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = "Select music folder"
            });
            var folder = folders?.FirstOrDefault();
            if (folder == null) return;

            var localPath = folder.TryGetLocalPath();
            if (!string.IsNullOrEmpty(localPath) && Directory.Exists(localPath))
            {
                ProcessDroppedFiles([localPath]);
                return;
            }

            ShowProgress("Scanning folder...");
            var cacheDir = Path.Combine(Path.GetTempPath(), "CatenoidPicked", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(cacheDir);
            var filesToLoad = new List<string>();
            await foreach (var item in folder.GetItemsAsync())
            {
                if (item is IStorageFile storageFile)
                {
                    var name = Path.GetFileName(storageFile.Name);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var dest = Path.Combine(cacheDir, name);
                    await using var src = await storageFile.OpenReadAsync();
                    await using var dst = File.Create(dest);
                    await src.CopyToAsync(dst);
                    if (!dest.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase))
                    {
                        filesToLoad.Add(dest);
                    }
                }
            }
            HideProgress();
            if (filesToLoad.Count > 0)
            {
                ProcessDroppedFiles(filesToLoad);
            }
        }
        catch (Exception ex)
        {
            HideProgress();
            Log.Error(ex, "Failed to open folder");
            ShowStatus("Could not open folder", ex.Message);
        }
    }

    public void ShowConfigurableOverlay(string title, IEnumerable<IConfigurableElement> elements)
    {
        var stack = new StackPanel { Spacing = 10 };
        foreach (var element in elements)
        {
            stack.Children.Add(BuildConfigurableControl(element));
        }
        ShowOverlay(title, new ScrollViewer { Content = stack });
    }

    private static Control BuildConfigurableControl(IConfigurableElement element)
    {
        switch (element)
        {
            case IConfigurableCheckBox checkBox:
                var sw = new ToggleSwitch
                {
                    IsChecked = checkBox.Toggled,
                    OnContent = checkBox.Content,
                    OffContent = checkBox.Content
                };
                sw.IsCheckedChanged += (_, _) => checkBox.Toggled = sw.IsChecked == true;
                return sw;
            case IConfigurableTextBox textBox:
                var tb = new TextBox
                {
                    Text = textBox.Content,
                    PlaceholderText = textBox.Placeholder
                };
                tb.TextChanged += (_, _) => textBox.Content = tb.Text ?? string.Empty;
                return tb;
            case IConfigurableLabel label:
                return new TextBlock { Text = label.Content, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            case IConfigurableRow row:
                var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                foreach (var child in row.Content)
                {
                    rowPanel.Children.Add(BuildConfigurableControl(child));
                }
                return rowPanel;
            case IConfigurableButton button:
                var btn = new Button { Content = button.Content, MinHeight = 44 };
                btn.Click += (_, _) => button.Click();
                return btn;
            default:
                return new TextBlock { Text = element.ToString() ?? string.Empty };
        }
    }

    private sealed class LrcSidecarMetadata(string lyrics, IList<LyricPhrase> syncedLyrics) : IMetadata
    {
        public string? Title => null;
        public string? Artist => null;
        public string? Album => null;
        public string? Genre => null;
        public string[]? Comments => null;
        public int? TrackNumber => null;
        public int? DiscNumber => null;
        public int? Year => null;
        public string[]? Composers => null;
        public string? Lyrics => lyrics;
        public IList<LyricPhrase>? SyncedLyrics => syncedLyrics;
        public double? Duration => null;
        public ulong? Bitrate => null;
        public ulong? SampleRate => null;
        public uint? Channels => null;
        public int? BitsPerSample => null;
        public IReadOnlyList<IPicture>? Pictures => null;
        public IDictionary<string, string>? Entries => null;
        public void Dispose() { }
    }
}
