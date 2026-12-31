using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using WebRadio.App.ViewModels;
using WebRadio.Infrastructure.Data;

namespace WebRadio.App
{
    public partial class TransferWindow : Window
    {
        private readonly SqliteStationRepository _repository;
        private readonly MainViewModel _main;

        public TransferWindow(SqliteStationRepository repository, MainViewModel main)
        { InitializeComponent(); _repository = repository; _main = main;
            PlaylistGroup.ItemsSource = new[]{"Без группы"}.Concat(repository.ReadGroups().Keys.Where(k=>k.Length>0)).ToArray();
            PlaylistGroup.SelectedIndex = Math.Max(0,PlaylistGroup.Items.IndexOf(main.ActiveGroup)); }

        private bool _busy;
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_busy) e.Cancel = true;
        }

        private void SetBusy(bool busy, string message)
        {
            _busy = busy;
            Scope.IsEnabled = PlaylistGroup.IsEnabled = ImportButton.IsEnabled = ExportButton.IsEnabled = !busy;
            Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            Status.Text = message;
        }

        private async void OnImport(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "Списки станций|*.json;*.m3u;*.m3u8;*.pls|Все файлы|*.*" };
            if (dialog.ShowDialog(this) != true) return;
            SetBusy(true, "Проверка файла…");
            try
            {
                var preview = await Task.Run(() => StationTransferService.Read(dialog.FileName));
                var playlist = !dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                if (playlist) foreach (var station in preview.Stations) station.IsFavorite = true;
                var duplicates = await Task.Run(() => _repository.CountDuplicates(preview));
                SetBusy(false, $"Найдено {preview.Stations.Count + preview.Rejected}; дубликатов минимум {duplicates}; отклонено {preview.Rejected}.");
                if (preview.Stations.Count == 0 && preview.FavoriteUuids.Count == 0) return;
                var answer = MessageBox.Show(this,
                    $"Найдено: {preview.Stations.Count + preview.Rejected}\nДубликаты: минимум {duplicates}\nОтклонено: {preview.Rejected}" +
                    (preview.IsSonara ? $"\nИзбранных UUID: {preview.FavoriteUuids.Count}. Неизвестные станции сохранятся до обновления каталога." : "") +
                    (preview.CredentialUrls > 0 ? $"\nАдреса с учётными данными исключены: {preview.CredentialUrls}" : "") +
                    "\n\nСоздать резервную копию базы и добавить станции?",
                    "Предпросмотр импорта", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) return;
                SetBusy(true, "Создание копии и импорт…");
                var group = PlaylistGroup.SelectedIndex > 0 ? (string)PlaylistGroup.SelectedItem : "";
                var outcome = await Task.Run(() =>
                {
                    var backup = _repository.CreateImportBackup();
                    var result = preview.IsSonara ? _repository.ImportSonara(preview) : _repository.ImportStations(preview.Stations, preview.Rejected, playlist ? group : null);
                    return new { backup, result };
                });
                await _main.ReloadAfterTransferAsync();
                SetBusy(false, $"Найдено {outcome.result.Found}; добавлено {outcome.result.Added}; дубликатов {outcome.result.Duplicates}; отклонено {outcome.result.Rejected}. Копия: {Path.GetFileName(outcome.backup)}");
            }
            catch (Exception ex)
            {
                SetBusy(false, "Ошибка импорта: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Импорт не выполнен", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void OnExport(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog { Filter = "Sonara backup v3|*.json|Web Radio JSON|*.json|M3U8 плейлист|*.m3u8|PLS плейлист|*.pls|M3U плейлист|*.m3u",
                FileName = "sonara-backup", DefaultExt = ".json" };
            if (dialog.ShowDialog(this) != true) return;
            SetBusy(true, "Подготовка экспорта…");
            try
            {
                var format = dialog.FilterIndex;
                var full = Scope.SelectedIndex == 1 && format != 1 && (format == 2 || PlaylistGroup.SelectedIndex <= 0);
                var stations = await Task.Run(() => full ? _repository.Search("") :
                    _repository.Search("",WebRadio.Core.Models.StationSection.Favorites)
                    .Concat(_repository.Search("",WebRadio.Core.Models.StationSection.Custom)).GroupBy(s => s.Id).Select(g => g.First()).ToList());
                var selection = format == 1 ? 0 : Scope.SelectedIndex;
                var chosen = stations.Where(s => selection == 1 || (selection == 2 && s.IsFavorite) ||
                    (selection == 3 && s.Source == "custom") ||
                    (selection == 0 && (s.Source == "custom" || s.IsFavorite))).ToArray();
                if (format >= 3)
                {
                    var group = PlaylistGroup.SelectedIndex > 0 ? (string)PlaylistGroup.SelectedItem : "";
                    if (group.Length > 0 || selection == 2)
                        chosen = _main.OrderedFavorites(stations.Where(s=>s.IsFavorite),group).ToArray();
                    chosen = chosen.Select(s => s.WithStreamUrl(s.GetStreamUrls().FirstOrDefault() ?? s.StreamUrl)).ToArray();
                }
                var credentialCount = StationTransferService.CountCredentialUrls(chosen);
                if (credentialCount > 0 && MessageBox.Show(this,
                    $"В {credentialCount} адресах есть учётные данные. Они будут исключены из экспорта. Продолжить?",
                    "Безопасность экспорта", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                { SetBusy(false, "Экспорт отменён."); return; }
                var isM3u = format >= 3;
                var count = await Task.Run(() =>
                {
                    var rows = StationTransferService.SelectSafe(chosen, format == 1).ToArray();
                    var exported = rows.Length;
                    if (exported <= 0 && chosen.Length > 0)
                        throw new InvalidDataException("Нет подходящих для экспорта станций. Файл не изменён.");
                    StationTransferService.Write(dialog.FileName,
                        format == 4 ? StationTransferService.ExportPls(rows) : isM3u ? StationTransferService.ExportM3u8(rows) :
                        format == 1 ? _repository.ExportSonaraBackup(rows) : StationTransferService.ExportJson(rows));
                    return exported;
                });
                SetBusy(false, $"Экспортировано {count}, пропущено {chosen.Length - count}. Файл: {Path.GetFileName(dialog.FileName)}");
            }
            catch (Exception ex)
            {
                SetBusy(false, "Ошибка экспорта: " + ex.Message);
                MessageBox.Show(this, ex.Message, "Экспорт не выполнен", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
