using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ReactiveUI;
using Serilog;
using SilverAudioPlayer.Shared.Metadata;

namespace Catenoid;

public partial class PictureViewer : Window
{
    private readonly IReadOnlyList<IPicture> pictures = [];
    private int pos;
    private readonly DContext x;


    public PictureViewer()
    {
        InitializeComponent();
        this.DoAfterInitTasksF();
        x = new DContext { Picture = null }; DataContext = x;
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Left)
            {
                Left(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Right)
            {
                Right(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) && e.Key == Avalonia.Input.Key.C)
            {
                Copy(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Avalonia.Input.Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    public PictureViewer(IReadOnlyList<IPicture>? pictures) : this()
    {
        if (pictures == null)
        {
            Close();
            Log.Error("The pictureviewer was initialised with NULL pictures???????");
            return;
        }
        this.pictures = pictures;
        if (pictures.Count == 0)
        {
            Close();
            Log.Error("The pictureviewer was initialised with no pictures???????");
            return;
        }
        ChangePicture();
    }
    void ChangePicture()
    {
        if (pos < 0 || pos >= pictures.Count) return;
        try
        {
            using var data = pictures[pos].Data?.GetStream();
            if (data != null)
            {
                var next = new Bitmap(data);
                var prev = x.Picture;
                x.Picture = next;
                prev?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to decode picture at index {Index}", pos);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        var prev = x.Picture;
        x.Picture = null;
        prev?.Dispose();
        base.OnClosed(e);
    }

    private void Left(object? sender, RoutedEventArgs e)
    {
        if (pos <= 0) return;
        pos--;
        ChangePicture();
    }

    private void Right(object? sender, RoutedEventArgs e)
    {
        if (pos >= pictures.Count - 1) return;
        pos++;
        ChangePicture();
    }

    private async void Copy(object? sender, RoutedEventArgs e)
    {
        if (pos < 0 || pos >= pictures.Count) return;
        var wrappedStream = pictures[pos].Data;
        if (wrappedStream == null) return;
        if (await this.SetClipboardImage(wrappedStream, Log.Logger))
        {
            SAPAWindowExtensions.Toast(SAPAWindowExtensions.CopiedToClipboard);
        }
    }
}
public class DContext : ReactiveObject
{
    private Bitmap? picture = null;

    public Bitmap? Picture
    {
        get => picture;
        set => this.RaiseAndSetIfChanged(ref picture, value);
    }
}