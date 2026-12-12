using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using QRCoder;
using SilverAudioPlayer.Core;
using SilverAudioPlayer.Shared;
using SkiaSharp;

namespace Catenoid;

public sealed record NetworkEndpointOption(string Label, string Url)
{
    public override string ToString() => Label;
}

public partial class PairPhoneWindow : Window
{
    private const int DefaultJukePort = 36169;
    private readonly MainView? _mainView;
    private Bitmap? _qrBitmap;

    public PairPhoneWindow()
    {
        InitializeComponent();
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

    public PairPhoneWindow(MainView mainView) : this()
    {
        _mainView = mainView;
        PopulateAddresses();
        UpdateServerStatus();
    }

    protected override void OnClosed(EventArgs e)
    {
        var bmp = _qrBitmap;
        _qrBitmap = null;
        QrImage.Source = null;
        bmp?.Dispose();
        base.OnClosed(e);
    }

    private void PopulateAddresses()
    {
        var options = GetLanEndpoints(DefaultJukePort);
        AddressCombo.ItemsSource = options;
        if (options.Count > 0)
        {
            AddressCombo.SelectedIndex = 0;
            UpdateQr(options[0].Url);
        }
    }

    internal static List<NetworkEndpointOption> GetLanEndpoints(int port)
    {
        var list = new List<NetworkEndpointOption>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    var url = $"http://{ip}:{port}/";
                    list.Add(new NetworkEndpointOption($"{ni.Name}: {ip}", url));
                }
            }
        }
        catch
        {
            // Fall back to localhost below if network enumeration fails
        }

        if (list.Count == 0)
        {
            list.Add(new NetworkEndpointOption("Localhost", $"http://localhost:{port}/"));
        }

        return list;
    }

    private void AddressCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (AddressCombo.SelectedItem is NetworkEndpointOption option)
        {
            UpdateQr(option.Url);
        }
    }

    private void UpdateQr(string url)
    {
        UrlBox.Text = url;
        var nextBmp = RenderQrBitmap(url, pixelsPerModule: 8);
        var prev = _qrBitmap;
        _qrBitmap = nextBmp;
        QrImage.Source = nextBmp;
        prev?.Dispose();
    }

    internal static Bitmap RenderQrBitmap(string content, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        const int quietZone = 4;
        var moduleCount = matrix.Count;
        var size = (moduleCount + quietZone * 2) * pixelsPerModule;

        var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = false };
        for (var y = 0; y < moduleCount; y++)
        {
            var row = matrix[y];
            for (var x = 0; x < moduleCount; x++)
            {
                if (!row[x]) continue;
                var left = (x + quietZone) * pixelsPerModule;
                var top = (y + quietZone) * pixelsPerModule;
                canvas.DrawRect(left, top, pixelsPerModule, pixelsPerModule, paint);
            }
        }

        using var image = surface.Snapshot();
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream();
        encoded.SaveTo(ms);
        ms.Position = 0;
        return new Bitmap(ms);
    }

    private void UpdateServerStatus()
    {
        var juke = FindSilverJukePlugin();
        if (juke == null)
        {
            ServerStatusText.Text = "Remote server plugin (SilverJuke) is not loaded.";
            StartServerButton.IsVisible = false;
            return;
        }

        if (juke.IsStarted)
        {
            ServerStatusText.Text = "Remote server is running.";
            StartServerButton.IsVisible = false;
        }
        else
        {
            ServerStatusText.Text = "Remote server is stopped.";
            StartServerButton.IsVisible = true;
        }
    }

    private IMusicStatusInterface? FindSilverJukePlugin()
    {
        return (_mainView?.Logic as ILogicImportable)?.MusicStatusInterfaces?
            .FirstOrDefault(m => string.Equals(m.Name, "SilverJuke", StringComparison.OrdinalIgnoreCase));
    }

    private void StartServer_Click(object? sender, RoutedEventArgs e)
    {
        if (_mainView == null) return;
        var juke = FindSilverJukePlugin();
        if (juke == null) return;

        if (juke.GetType().FullName is { } fullName)
        {
            _mainView.config.BlockedPlugins.Remove(fullName);
        }

        if (!juke.IsStarted)
        {
            juke.StartIPC(_mainView.Env);
        }
        UpdateServerStatus();
    }

    private async void CopyUrl_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard == null || string.IsNullOrEmpty(UrlBox.Text)) return;
            await Clipboard.SetTextAsync(UrlBox.Text);
            SAPAWindowExtensions.Toast(SAPAWindowExtensions.CopiedToClipboard);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to copy pairing URL to clipboard");
        }
    }
}
