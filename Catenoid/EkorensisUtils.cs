using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using SilverAudioPlayer.Shared;
using SilverCraft.Ekonrensis.Avalonia;
using SilverCraft.Ekorensis;

namespace Catenoid;

public static class EkorensisUtils
{
    public static void LaunchConfigurableWindow(IAmConfigurable configurable)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime &&
            App.mainView != null)
        {
            var title = configurable is ICodeInformation info ? $"Configure {info.Name}" : "Configure";
            App.mainView.ShowConfigurableOverlay(title, configurable.GetElements());
            return;
        }

        EkonrensisWindow cw = new();
        cw.HandleConfiguration(configurable);
        if (configurable is ICodeInformation codeInfo)
        {
            cw.SetTitle($"Configuring {codeInfo.Name}");
        }
        cw.Show();
    }
}
