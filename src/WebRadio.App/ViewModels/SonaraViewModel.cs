using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using WebRadio.App.Commands;
using WebRadio.App.Services;
using WebRadio.Core.Models;
using WebRadio.Core.Services;
using WebRadio.Infrastructure.Data;

namespace WebRadio.App.ViewModels
{
    public sealed partial class MainViewModel
    {
        private SonaraCatalogService _sonaraCatalog;
        private ISessionTiming _timing;
        private CancellationTokenSource _advanceCancellation;
        private CancellationTokenSource _sleepCancellation;
        private CancellationTokenSource _catalogCancellation = new CancellationTokenSource();
        private readonly HashSet<string> _failedStations = new HashSet<string>();
        private bool _autoSelecting;
        private DateTime? _playingSince;
        private int _advanceSeconds;
        private int _sleepMinutes = 30;
        private string _sleepStatus = "Таймер выключен";
        private string _countryFilter = "";
        private string _genreFilter = "";
        private int _minimumBitrate;
        private int _sortMode;
        private bool _shutdownScheduled;
        private bool _sleepWillShutdown;
        public event EventHandler<CancelEventArgs> ShutdownConfirmationRequested;
        public event EventHandler ShutdownRequested;
        public ICommand CancelAdvanceCommand { get; private set; }
        public ICommand AdvanceNowCommand { get; private set; }
        public ICommand EditStreamsCommand { get; private set; }
        public ICommand StartSleepCommand { get; private set; }
        public ICommand CancelSleepCommand { get; private set; }
        public ICommand CancelShutdownCommand { get; private set; }
        public ICommand CopyStreamCommand { get; private set; }
        public bool ShutdownAfterSleep { get; set; }
        public bool ShutdownScheduled { get => _shutdownScheduled; set => SetField(ref _shutdownScheduled, value); }
        public int SleepMinutes { get => _sleepMinutes; set => SetField(ref _sleepMinutes, value); }
        public string SleepStatus { get => _sleepStatus; private set { if (SetField(ref _sleepStatus, value)) OnPropertyChanged(nameof(SleepButtonText)); } }
        public string SleepButtonText => SleepStatus.StartsWith("Осталось ", StringComparison.Ordinal) ? "◷ " + SleepStatus.Substring("Осталось ".Length) : "◷ Таймер";
        public string SleepActionLabel => _sleepCancellation == null ? "" : _sleepWillShutdown ? "По окончании: выключить Windows" : "По окончании: остановить радио";
        public int AdvanceSeconds { get => _advanceSeconds; private set { SetField(ref _advanceSeconds, value); OnPropertyChanged(nameof(HasPendingAdvance)); OnPropertyChanged(nameof(AdvanceLabel)); } }
        public bool HasPendingAdvance => AdvanceSeconds > 0;
        public string AdvanceLabel => "Следующая (" + AdvanceSeconds + ")";
        public bool AutoNext
        {
            get => _preferences.AutoNext;
            set { _preferences.AutoNext = value; if (!value) CancelAutoAdvance(true); OnPropertyChanged(); SavePreferences(); }
        }
        public bool LightTheme
        {
            get => _preferences.LightTheme;
            set { _preferences.LightTheme = value; OnPropertyChanged(); SavePreferences(); }
        }
        public string CountryFilter { get => _countryFilter; set { if (SetField(ref _countryFilter, value ?? "")) { NotifyFiltersChanged(); QueueSearch(true); } } }
        public string GenreFilter { get => _genreFilter; set { if (SetField(ref _genreFilter, value ?? "")) { NotifyFiltersChanged(); QueueSearch(true); } } }
        public int MinimumBitrate { get => _minimumBitrate; set { if (SetField(ref _minimumBitrate, Math.Max(0, value))) { NotifyFiltersChanged(); QueueSearch(false); } } }
        public int SortMode { get => _sortMode; set { if (value >= 0 && SetField(ref _sortMode, value)) { if (value >= 3) CurrentSection = StationSection.All; OnPropertyChanged(nameof(SectionTitle)); QueueSearch(false); } } }

        private void InitializeSonaraCommands()
        {
            CancelAdvanceCommand = new RelayCommand(() => CancelAutoAdvance(true));
            AdvanceNowCommand = new RelayCommand(AdvanceNow);
            EditStreamsCommand = new RelayCommand<RadioStation>(s => { _ = EditStreamsAsync(s); }, s => s != null);
            StartSleepCommand = new RelayCommand(StartSleepTimer);
            CancelSleepCommand = new RelayCommand(CancelSleepTimer);
            CancelShutdownCommand = new RelayCommand(() => {
                try { WindowsShutdownService.Cancel(); ShutdownScheduled = false; SleepStatus = "Выключение отменено"; }
                catch (Exception ex) { SleepStatus = "Не удалось отменить выключение: " + ex.Message; }
            });
            CopyStreamCommand = new RelayCommand(() => {
                var url = (_player as WebRadio.Infrastructure.Audio.ResilientRadioPlayer)?.ActiveUrl ?? DisplayStation?.GetStreamUrls().FirstOrDefault();
                if (url == null) return;
                try { Clipboard.SetText(url); CatalogStatus = "Адрес потока скопирован"; }
                catch (Exception) { CatalogStatus = "Буфер обмена сейчас недоступен"; }
            });
        }
        private IReadOnlyList<RadioStation> FilterStations(IReadOnlyList<RadioStation> input)
        {
            var country = (CountryFilter ?? "").Trim(); var genre = (GenreFilter ?? "").Trim();
            var result = input.Where(s => (country.Length == 0 || string.Equals(s.Country, country, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.CountryCode, country, StringComparison.OrdinalIgnoreCase)) &&
                (genre.Length == 0 || (string.IsNullOrWhiteSpace(s.Tags) ? s.Genre ?? "" : s.Tags).Split(',').Any(t => string.Equals(t.Trim(), genre, StringComparison.OrdinalIgnoreCase))) &&
                s.Bitrate >= MinimumBitrate);
            if (SortMode == 1) result = result.OrderByDescending(s => s.Votes);
            else if (SortMode == 2) result = result.OrderByDescending(s => s.ClickCount);
            return result.ToArray();
        }
        public async Task LoadSonaraBuiltinAsync()
        {
            if (_sonaraCatalog == null) return;
            IsRefreshing = true;
            try { CatalogStatus = "Загрузка встроенного каталога Sonara…"; CatalogStatus = await _sonaraCatalog.LoadBuiltinAsync(_catalogCancellation.Token); await ReloadFilterOptionsAsync(); await ReloadCurrentSectionAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { CatalogStatus = "Не удалось загрузить каталог Sonara: " + ex.Message; }
            finally { IsRefreshing = false; }
            if (!_catalogCancellation.IsCancellationRequested) _ = RefreshSonaraPeriodicallyAsync(_catalogCancellation.Token);
        }
        private async Task RefreshSonaraPeriodicallyAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (!IsRefreshing && await Task.Run(() => _sonaraCatalog.IsUpdateDue(_timing.UtcNow), token) && !IsRefreshing && !token.IsCancellationRequested)
                    {
                        IsRefreshing = true;
                        try
                        {
                            CatalogStatus = await _sonaraCatalog.UpdateAsync(token);
                            await ReloadFilterOptionsAsync();
                            await ReloadCurrentSectionAsync();
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { CatalogStatus = "Не удалось обновить Sonara: " + ex.Message; }
                        finally { IsRefreshing = false; }
                    }
                    await _timing.DelayAsync(TimeSpan.FromMinutes(5), token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { CatalogStatus = "Автообновление каталога остановлено: " + ex.Message; }
        }
        private void StartStation(RadioStation station)
        {
            if (!IsPlayableStation(station)) return;
            try { (_repository as ISonaraRepository)?.RecordHistory(station.Id); }
            catch (Exception) { CatalogStatus = "Не удалось сохранить историю"; }
            _playingSince = null;
            _counted = false;
            _player.Play(station);
        }
        private void HandleSonaraState(PlayerStateChangedEventArgs e)
        {
            if (e.State == PlayerState.Playing) { if (!_playingSince.HasValue) _playingSince = _timing.UtcNow; return; }
            if (e.State == PlayerState.Ended) { CancelAutoAdvance(true); return; }
            if (e.State != PlayerState.Error || !AutoNext || e.Station == null) return;
            if (_playingSince.HasValue && _timing.UtcNow - _playingSince.Value >= TimeSpan.FromSeconds(30)) _failedStations.Clear();
            _playingSince = null;
            _failedStations.Add(e.Station.Id);
            if (_failedStations.Count >= 5 || (!HasMultiplePages && NextUnfailed() == null)) { CancelAutoAdvance(false); return; }
            CancelAutoAdvance(false);
            _advanceCancellation = new CancellationTokenSource();
            AdvanceSeconds = 10;
            _ = AwaitAdvance(_advanceCancellation.Token);
        }
        private RadioStation NextUnfailed()
        {
            if (Stations.Count == 0) return null;
            var index = Stations.ToList().FindIndex(s => s.Id == _player.CurrentStation?.Id);
            for (var step = 1; step <= Stations.Count; step++)
            {
                var station = Stations[(index + step + Stations.Count) % Stations.Count];
                if (!_failedStations.Contains(station.Id) && IsPlayableStation(station)) return station;
            }
            return null;
        }
        private async Task AwaitAdvance(CancellationToken token)
        {
            try
            {
                var deadline = _timing.UtcNow.AddSeconds(10);
                while (_timing.UtcNow < deadline) {
                    await _timing.DelayAsync(TimeSpan.FromMilliseconds(200), token); token.ThrowIfCancellationRequested();
                    AdvanceSeconds = Math.Max(1, (int)Math.Ceiling((deadline - _timing.UtcNow).TotalSeconds));
                }
                token.ThrowIfCancellationRequested(); AdvanceNow();
            }
            catch (OperationCanceledException) { }
        }
        private void AdvanceNow()
        {
            var station = NextUnfailed(); CancelAutoAdvance(false);
            var current = Stations.ToList().FindIndex(s => s.Id == _player.CurrentStation?.Id);
            if (HasMultiplePages && current >= 0 && (station == null || Stations.IndexOf(station) <= current))
            { _ = MoveAcrossPageAsync(1, true); return; }
            if (station == null) return;
            _autoSelecting = true;
            try { SelectedStation = station; } finally { _autoSelecting = false; }
            StartStation(station);
        }
        private void CancelAutoAdvance(bool reset)
        {
            _advanceCancellation?.Cancel(); _advanceCancellation?.Dispose(); _advanceCancellation = null;
            AdvanceSeconds = 0;
            if (reset)
            {
                // A page may still be loading when Stop or another station is selected.
                _playbackRevision++;
                _failedStations.Clear();
            }
        }
        private async Task EditStreamsAsync(RadioStation station)
        {
            if (!(_repository is ISonaraRepository store) || station == null) return;
            var window = new StreamUrlsWindow(station) { Owner = Application.Current.MainWindow };
            if (window.ShowDialog() != true) return;
            try
            {
                CancelAutoAdvance(true);
                await Task.Run(() => store.SetStreamUrls(station.Id, window.Urls));
                station.StreamUrls = window.Urls.ToList();
                (_player as WebRadio.Infrastructure.Audio.ResilientRadioPlayer)?.ForgetAddress(station.Id);
                if (_player.CurrentStation?.Id == station.Id && IsPlaying) StartStation(station);
                await ReloadCurrentSectionAsync(); CatalogStatus = "Адреса сохранены";
            }
            catch (Exception ex) { CatalogStatus = "Не удалось сохранить адреса: " + ex.Message; }
        }
        public void StartSleepTimer()
        {
            if (SleepMinutes < 1 || SleepMinutes > 1440) { SleepStatus = "Укажите от 1 до 1440 минут"; return; }
            var minutes = SleepMinutes;
            var shutdown = ShutdownAfterSleep;
            if (shutdown)
            {
                var confirmation = new CancelEventArgs(true);
                ShutdownConfirmationRequested?.Invoke(this, confirmation);
                if (confirmation.Cancel) return;
            }
            CancelSleepTimer(); _sleepCancellation = new CancellationTokenSource();
            _sleepWillShutdown = shutdown;
            OnPropertyChanged(nameof(SleepActionLabel));
            _ = AwaitSleep(_timing.UtcNow.AddMinutes(minutes), shutdown, _sleepCancellation.Token);
        }
        private async Task AwaitSleep(DateTime deadline, bool shutdown, CancellationToken token)
        {
            try
            {
                while (_timing.UtcNow < deadline)
                {
                    var left = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((deadline - _timing.UtcNow).TotalSeconds)));
                    SleepStatus = $"Осталось {(int)left.TotalHours:00}:{left.Minutes:00}:{left.Seconds:00}";
                    await _timing.DelayAsync(TimeSpan.FromSeconds(1), token);
                }
                token.ThrowIfCancellationRequested(); Stop(); SleepStatus = "Таймер завершён";
                _sleepCancellation?.Dispose(); _sleepCancellation = null;
                _sleepWillShutdown = false; OnPropertyChanged(nameof(SleepActionLabel));
                if (shutdown) ShutdownRequested?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException) { }
        }
        public void CancelSleepTimer()
        {
            _sleepCancellation?.Cancel(); _sleepCancellation?.Dispose(); _sleepCancellation = null;
            _sleepWillShutdown = false; OnPropertyChanged(nameof(SleepActionLabel));
            SleepStatus = "Таймер выключен";
        }
    }
}
