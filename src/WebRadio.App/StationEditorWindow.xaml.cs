using System.Windows;
using WebRadio.App.ViewModels;

namespace WebRadio.App
{
    public partial class StationEditorWindow : Window
    {
        public StationEditorWindow() { InitializeComponent(); }
        private async void Check_Click(object sender, RoutedEventArgs e)
        {
            await ((StationEditorViewModel)DataContext).CheckStreamAsync();
        }
        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (((StationEditorViewModel)DataContext).TryBuildDraft() != null) DialogResult = true;
        }
        private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; }
    }
}
