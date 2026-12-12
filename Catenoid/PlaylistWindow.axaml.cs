using System;
using System.IO;
using System.Linq;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using SilverAudioPlayer.Shared;
using SilverAudioPlayer.Shared.SilverPlaylist;

namespace Catenoid;

public partial class PlaylistWindow : Window
{
    readonly bool FolderWatcher = true;
    private readonly PlaylistWindowContext dataContext = new();
    private readonly MainWindow? mainWindow;
    private readonly FileSystemWatcher? watcher;
    private readonly string PlaylistPath = string.Empty;

    public PlaylistWindow()
    {
        InitializeComponent();
        DataContext = dataContext;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
        this.DoAfterInitTasksF();
    }

    public PlaylistWindow(MainWindow mainWindow) : this()
    {
        this.mainWindow = mainWindow;
        PlaylistPath = mainWindow.Logic.PlayerContext.ServiceProvider.GetRequiredService<IConfigPathProvider>().GetPath("Playlists");
        Directory.CreateDirectory(PlaylistPath);
        dataContext.Playlists.AddRange(Directory.GetFiles(PlaylistPath, "*.spl.br"));

        if (!FolderWatcher) return;
        watcher = new FileSystemWatcher
        {
            Path = PlaylistPath,
            EnableRaisingEvents = true,
            Filter = "*.spl.br"
        };
        watcher.Created += WatcherOnCreated;
        watcher.Renamed += WatcherOnRenamed;
        watcher.Deleted += WatcherOnDeleted;
    }

    private void WatcherOnDeleted(object sender, FileSystemEventArgs e)
    {
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            dataContext.Playlists.Remove(e.FullPath);
        });
    }

    private void WatcherOnRenamed(object sender, RenamedEventArgs e)
    {
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            dataContext.Playlists.Remove(e.OldFullPath);
            if (e.FullPath.EndsWith(".spl.br", StringComparison.OrdinalIgnoreCase) &&
                !dataContext.Playlists.Contains(e.FullPath))
            {
                dataContext.Playlists.Add(e.FullPath);
            }
        });
    }

    private void WatcherOnCreated(object sender, FileSystemEventArgs e)
    {
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!dataContext.Playlists.Contains(e.FullPath))
            {
                dataContext.Playlists.Add(e.FullPath);
            }
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        if (watcher != null)
        {
            watcher.Created -= WatcherOnCreated;
            watcher.Renamed -= WatcherOnRenamed;
            watcher.Deleted -= WatcherOnDeleted;
            watcher.Dispose();
        }
        base.OnClosed(e);
    }

    private void SavePlaylistClick(object? sender, RoutedEventArgs e)
    {
        if (mainWindow == null || string.IsNullOrEmpty(PlaylistPath)) return;
        var rawName = PlaylistFileName.Text?.Trim();
        if (string.IsNullOrEmpty(rawName)) return;

        var safeName = Path.GetFileName(rawName);
        if (string.IsNullOrWhiteSpace(safeName)) return;
        if (!safeName.EndsWith(".spl.br", StringComparison.OrdinalIgnoreCase))
        {
            safeName += ".spl.br";
        }

        try
        {
            Directory.CreateDirectory(PlaylistPath);
            var targetPath = Path.Combine(PlaylistPath, safeName);
            var queue = mainWindow.Logic.GetQueueCopy();
            using var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            SilverPlaylistHelper.SerialiseBrotli(SilverPlaylistHelper.FromQueueCopy(queue, mainWindow.Env), fs);
            if (!FolderWatcher && !dataContext.Playlists.Contains(targetPath))
            {
                dataContext.Playlists.Add(targetPath);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save playlist {Name}", safeName);
            ShowPlaylistStatus($"Could not save playlist: {ex.Message}", isError: true);
            return;
        }
        ShowPlaylistStatus($"Saved playlist {safeName}.", isError: false);
    }

    private void DeleteSelected(object? sender, RoutedEventArgs e)
    {
        var selected = dataContext.Selection.SelectedItems.Where(x => !string.IsNullOrEmpty(x)).ToList();
        foreach (var selectionSelectedItem in selected)
        {
            if (selectionSelectedItem == null) continue;
            try
            {
                if (File.Exists(selectionSelectedItem))
                {
                    File.Delete(selectionSelectedItem);
                }
                if (!FolderWatcher)
                {
                    dataContext.Playlists.Remove(selectionSelectedItem);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to delete playlist {Path}", selectionSelectedItem);
                ShowPlaylistStatus($"Could not delete playlist: {ex.Message}", isError: true);
            }
        }
    }

    private void LoadSelectedClick(object? sender, RoutedEventArgs e) => LoadSelectedPlaylist();

    private void PlaylistListBox_OnDoubleTapped(object? sender, TappedEventArgs e) => LoadSelectedPlaylist();

    private void PlaylistListBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            LoadSelectedPlaylist();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelected(sender, e);
            e.Handled = true;
        }
    }

    private void LoadSelectedPlaylist()
    {
        if (mainWindow == null) return;
        if (dataContext.Selection.SelectedItems.Count != 1) return;
        var playlist = dataContext.Selection.SelectedItems[0];
        if (string.IsNullOrEmpty(playlist) || !File.Exists(playlist)) return;

        try
        {
            using var playlistStream = new WrappedFileStream(playlist);
            var pl = mainWindow.Logic.TryReadPlaylist(playlistStream);
            if (pl == null)
            {
                ShowPlaylistStatus("Could not read the selected playlist.", isError: true);
                return;
            }
            foreach (var song in pl.Tracks)
            {
                foreach (var source in song.TrackLoadInfos)
                {
                    mainWindow.Logic.AddWithURLBad(source.URL, source.Source == "http", false);
                    break;
                }
            }
            ShowPlaylistStatus($"Loaded playlist {Path.GetFileName(playlist)}.", isError: false);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load playlist {Path}", playlist);
            ShowPlaylistStatus($"Could not load playlist: {ex.Message}", isError: true);
        }
    }

    private void ShowPlaylistStatus(string message, bool isError)
    {
        PlaylistStatusText.Text = message;
        PlaylistStatusText.Foreground = isError
            ? Avalonia.Media.Brush.Parse("#D32F2F")
            : Avalonia.Media.Brushes.Gray;
        PlaylistStatusText.IsVisible = true;
    }
}

public partial class PlaylistWindowContext :ObservableObject
{
    [ObservableProperty] public AvaloniaList<string> playlists=new();
    public SelectionModel<string> Selection { get; } = new();
}
