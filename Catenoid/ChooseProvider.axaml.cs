using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DynamicData;
using SilverAudioPlayer.Shared;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace Catenoid
{
    public class ChooseProviderDataContext
    {
        public ObservableCollection<InfoPRecord> playProviders { get; set; } = [];
        public bool? SetAsDefaultForFileType { get; set; } = false;
    }

    public partial class ChooseProvider : Window
    {
        ChooseProviderDataContext dc;
        public ChooseProvider()
        {
            InitializeComponent();
            this.DoAfterInitTasksF();
            dc = new();
            DataContext = dc;
            CapBox = this.FindControl<ListBox>("CapBox");
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    ConfirmSelection();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    Selected = null;
                    Close();
                    e.Handled = true;
                }
            };
        }

        private void ConfirmSelection()
        {
            if (CapBox?.SelectedItem is not InfoPRecord record) return;
            Selected = record.Item;
            Close();
        }

        private void ConfirmButton_Click(object? sender, RoutedEventArgs e) => ConfirmSelection();

        private void CapBox_DoubleTapped(object? sender, TappedEventArgs e) => ConfirmSelection();

        public bool? SetAsDefaultForFileType => dc.SetAsDefaultForFileType;

        public ICodeInformation? Selected = null;

        public async Task SetProvidersAsync(IEnumerable<ICodeInformation> providers)
        {
            dc.playProviders.Clear();
            var (records, _) = await Settings.GetInfoRecordsAsync([.. providers]);
            dc.playProviders.AddRange(records);
        }
    }
}