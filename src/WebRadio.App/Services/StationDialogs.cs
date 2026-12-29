using System.Windows;
using WebRadio.App.ViewModels;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.App.Services
{
    public sealed class StationDialogs : IStationDialogs
    {
        private readonly StreamAvailabilityProbe _probe;
        public StationDialogs(StreamAvailabilityProbe probe) { _probe = probe; }

        public StationDraft Edit(StationDraft initial, bool isNew)
        {
            var viewModel = new StationEditorViewModel(initial, _probe);
            var window = new StationEditorWindow
            {
                Owner = Application.Current.MainWindow,
                Title = isNew ? "Добавить станцию" : "Редактировать станцию",
                DataContext = viewModel
            };
            return window.ShowDialog() == true ? viewModel.TryBuildDraft() : null;
        }

        public bool ConfirmDelete(RadioStation station)
        {
            return MessageBox.Show(Application.Current.MainWindow,
                "Удалить свою станцию «" + station.Name + "»?",
                "Удаление станции", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }
    }
}
