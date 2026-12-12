using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ReactiveUI;
using SilverAudioPlayer.Core;
using SilverAudioPlayer.Shared;
using SilverCraft.AvaloniaUtils;
using SilverCraft.Shared;
using System;
using System.ComponentModel;

namespace Catenoid;

public partial class MainWindow : Window, IWindowSuggestVisualChange
{
    public MainWindowContext dc => View.dc;
    public IFullPlayerEnvironment Env => View.Env;
    public Logic<MainWindowContext> Logic
    {
        get => View.Logic;
        set => View.Logic = value;
    }
    public IPlay? Player => View.Player;
    public Song? CurrentSong
    {
        get => View.CurrentSong;
        set => View.CurrentSong = value;
    }
    public Config config => View.config;
    public CommentXmlConfigReaderNotifyWhenChanged<Config> reader => View.reader;

    public MainWindow()
    {
        InitializeComponent();
    }

    public MainWindow(IServiceProvider provider) : this()
    {
        View.Initialize(provider);
        View.TitleChanged += nextTitle => Title = nextTitle;
        View.BackgroundChangeRequested += nextBg =>
        {
            var oldBackground = Background;
            Background = nextBg;
            if (oldBackground is IDisposable disposableBackground)
            {
                disposableBackground.Dispose();
            }
        };

        Closing += MainWindow_Closing;
        Opened += MainWindow_Opened;
        var ob = this.ObservableForProperty(x => x.Title, false);
        ob.Subscribe(x =>
        {
            if (x.Value != null)
            {
                dc.Title = x.Value;
            }
        });
        DataContext = dc;
        this.DoAfterInitTasksF(options: new()
        {
            SetBackground = false,
            SetTransparency = true,
            SetFontFamily = true,
        }, followOptionsOnCall: false);
    }

    private bool FirstThemeColrChange = true;

    public void SuggestVisualChange(StylingChangeData data, bool isColorSet)
    {
        if (isColorSet || !FirstThemeColrChange) return;
        if (data.Accent == null) return;
        var transparency = WindowExtensions.envBackend.GetBool("DisableSAPTransparency") == true
            ? 1
            : WindowExtensions.envBackend.GetDouble("BackgroundTransparency") ?? 0.75;
        Background = new SolidColorBrush((Color)data.Accent, transparency);
        FirstThemeColrChange = false;
    }

    public void Startup() => View.Startup();
    public void SetProgressBarColour(IBrush c) => View.SetProgressBarColour(c);
    public void RemoveTrack() => View.RemoveTrack();
    public void ClearAll(object sender, RoutedEventArgs e) => View.ClearAll(sender, e);
    public void AddFile(object sender, RoutedEventArgs e) => View.AddFile(sender, e);
    public void RemoveSelected(object sender, RoutedEventArgs e) => View.RemoveSelected(sender, e);

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        Logic.MainWindow_Opened(Env);
        if (!config.SaveLoadLoc) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new(config.Pos[0], config.Pos[1]);
        Width = config.Size[0];
        Height = config.Size[1];
        WindowState = config.State;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        View.Shutdown();
        if (config.SaveLoadLoc)
        {
            config.Pos = [Position.X, Position.Y];
            config.Size = [Width, Height];
            config.State = WindowState;
            reader.Write(config, App._configPath);
        }

        Environment.Exit(0);
    }
}
