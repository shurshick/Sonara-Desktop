using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using WebRadio.App.Commands;
using WebRadio.Core.Models;
using WebRadio.Core.Services;
using WebRadio.Infrastructure.Data;

namespace WebRadio.App.ViewModels
{
    public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly IRadioPlayer _player;
        private readonly IStationRepository _repository;
        private readonly ICatalogUpdateService _catalogUpdate;
        private readonly WebRadioCatalogService _webCatalog;
        private readonly IStationDialogs _dialogs;
        private readonly ILogger<MainViewModel> _logger;
        private readonly RelayCommand _playCommand;
        private readonly RelayCommand _stopCommand;
        private readonly RelayCommand _refreshCommand;
        private readonly RelayCommand _nextStationCommand;
        private readonly RelayCommand _previousStationCommand;
        private UserPreferences _preferences = new UserPreferences();
        private bool _isSettingsOpen;
        private CancellationTokenSource _searchCancellation;
        private bool _suppressSelectionEffects;
        private bool _isRefreshing;
        private StationSection _currentSection;
        private string _searchText = "";
        private string _catalogStatus = "Каталог хранится локально";
        private RadioStation _selectedStation;
        private PlayerState _state;
        private int _volume;
        private string _statusText;
        private string _errorMessage;

        public MainViewModel(IRadioPlayer player, IStationRepository repository, ICatalogUpdateService catalogUpdate, ILogger<MainViewModel> logger, IStationDialogs dialogs = null, WebRadioCatalogService webCatalog = null, SonaraCatalogService sonaraCatalog = null, ISessionTiming sessionTiming = null)
        {
            _player = player ?? throw new ArgumentNullException(nameof(player));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _catalogUpdate = catalogUpdate ?? throw new ArgumentNullException(nameof(catalogUpdate));
            _webCatalog = webCatalog;
            _sonaraCatalog = sonaraCatalog;
            _timing = sessionTiming ?? new WebRadio.Infrastructure.Audio.SessionTiming();
            InitializePagingCommands();
            InitializeFilterCommands();
            InitializeSonaraCommands();
            _dialogs = dialogs;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            Stations = new ObservableCollection<RadioStation>();
            _volume = player.Volume;
            _statusText = "Готово к воспроизведению";
            _playCommand = new RelayCommand(TogglePlayback, () => IsPlaying || IsPlayableStation(SelectedStation));
            PlayCommand = _playCommand;
            _stopCommand = new RelayCommand(Stop, () => State != PlayerState.Stopped);
            StopCommand = _stopCommand;
            _refreshCommand = new RelayCommand(() => { _ = RefreshAsync(); }, () => !IsRefreshing);
            RefreshCommand = _refreshCommand;
            ClearSearchCommand = new RelayCommand(() => SearchText = "");
            AllStationsCommand = new RelayCommand(() => CurrentSection = StationSection.All);
            FavoritesSectionCommand = new RelayCommand(() => CurrentSection = StationSection.Favorites);
            CustomSectionCommand = new RelayCommand(() => CurrentSection = StationSection.Custom);
            HistorySectionCommand = new RelayCommand(() => CurrentSection = StationSection.History);
            AddCustomCommand = new RelayCommand(() => { _ = AddCustomAsync(); });
            ToggleFavoriteCommand = new RelayCommand<RadioStation>(s => { _ = ToggleFavoriteAsync(s); }, s => s != null);
            EditCustomCommand = new RelayCommand<RadioStation>(s => { _ = EditCustomAsync(s); }, s => s != null && s.Source == "custom");
            DeleteCustomCommand = new RelayCommand<RadioStation>(s => { _ = DeleteCustomAsync(s); }, s => s != null && s.Source == "custom");
            _nextStationCommand = new RelayCommand(() => MoveStation(1), () => Stations.Any(IsPlayableStation));
            _previousStationCommand = new RelayCommand(() => MoveStation(-1), () => Stations.Any(IsPlayableStation));
            NextStationCommand = _nextStationCommand;
            PreviousStationCommand = _previousStationCommand;
            SettingsCommand = new RelayCommand(() => IsSettingsOpen = !IsSettingsOpen);
            ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));
            _player.StateChanged += OnPlayerStateChanged;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public event EventHandler ExitRequested;

        public ObservableCollection<RadioStation> Stations { get; }
        public ICommand PlayCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand ClearSearchCommand { get; }
        public ICommand AllStationsCommand { get; }
        public ICommand FavoritesSectionCommand { get; }
        public ICommand CustomSectionCommand { get; }
        public ICommand HistorySectionCommand { get; }
        public ICommand AddCustomCommand { get; }
        public ICommand ToggleFavoriteCommand { get; }
        public ICommand EditCustomCommand { get; }
        public ICommand DeleteCustomCommand { get; }
        public ICommand NextStationCommand { get; }
        public ICommand PreviousStationCommand { get; }
        public ICommand SettingsCommand { get; }
        public ICommand ExitCommand { get; }
        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            set { if (SetField(ref _isSettingsOpen, value)) OnPropertyChanged(nameof(SectionTitle)); }
        }
        public bool CloseToTray
        {
            get => _preferences.CloseToTray;
            set
            {
                if (_preferences.CloseToTray == value) return;
                _preferences.CloseToTray = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ExitOnClose));
                SavePreferences();
            }
        }
        public bool ExitOnClose
        {
            get => !CloseToTray;
            set { if (value) CloseToTray = false; }
        }
        public bool AutoReconnect
        {
            get => _preferences.AutoReconnect;
            set
            {
                if (_preferences.AutoReconnect == value) return;
                _preferences.AutoReconnect = value;
                if (_player is IReconnectSettings settings) settings.AutoReconnect = value;
                OnPropertyChanged();
                SavePreferences();
            }
        }
        public bool UpdateRadioBrowser
        {
            get => _preferences.UpdateRadioBrowser;
            set
            {
                if (_preferences.UpdateRadioBrowser == value) return;
                _preferences.UpdateRadioBrowser = value;
                OnPropertyChanged();
                SavePreferences();
            }
        }
        public bool RememberWindowPlacement
        {
            get => _preferences.RememberWindowPlacement;
            set
            {
                if (_preferences.RememberWindowPlacement == value) return;
                _preferences.RememberWindowPlacement = value;
                OnPropertyChanged();
                SavePreferences();
            }
        }
        public UserPreferences WindowPreferences => _preferences;
        public int ResultCount => _repository is SqliteStationRepository ? _totalResults : Stations.Count;
        public string SectionTitle => IsSettingsOpen ? "Настройки" : CurrentSection == StationSection.Favorites ? (ActiveGroup == "" ? "Избранное" : "Избранное · " + ActiveGroup)
            : CurrentSection == StationSection.Custom ? "Мои станции" : CurrentSection == StationSection.History ? "История" : SortMode == 3 ? "Популярные" : SortMode == 4 ? "Подборки по жанрам" : "Все станции";
        public bool HasNoResults => Stations.Count == 0;
        public string EmptyMessage
        {
            get
            {
                if (MinimumBitrate > 0) return "Нет совпадений. Станции без данных о битрейте скрыты. Попробуйте сбросить фильтры.";
                if (HasActiveFilters) return "Нет совпадений. Измените или сбросьте фильтры.";
                if (!string.IsNullOrWhiteSpace(SearchText)) return "По вашему запросу ничего не найдено";
                if (CurrentSection == StationSection.Favorites) return "В избранном пока нет радиостанций";
                if (CurrentSection == StationSection.Custom) return "Вы ещё не добавили свои станции";
                if (CurrentSection == StationSection.History) return "Вы ещё не выбирали станции для запуска";
                return "Станций пока нет";
            }
        }
        public StationSection CurrentSection
        {
            get => _currentSection;
            set
            {
                IsSettingsOpen = false;
                if (value != StationSection.All && SortMode > 2) SortMode = 0;
                if (SetField(ref _currentSection, value))
                {
                    OnPropertyChanged(nameof(SectionTitle));
                    OnPropertyChanged(nameof(EmptyMessage));
                    _preferences.SelectedSection = value;
                    SavePreferences();
                    QueueSearch(false);
                }
            }
        }
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetField(ref _searchText, value))
                {
                    OnPropertyChanged(nameof(EmptyMessage));
                    QueueSearch(true);
                }
            }
        }
        public bool IsRefreshing
        {
            get => _isRefreshing;
            private set
            {
                if (SetField(ref _isRefreshing, value)) _refreshCommand.RaiseCanExecuteChanged();
            }
        }
        public string CatalogStatus
        {
            get => _catalogStatus;
            private set => SetField(ref _catalogStatus, value);
        }

        public RadioStation SelectedStation
        {
            get => _selectedStation;
            set
            {
                if (SetField(ref _selectedStation, value))
                {
                    ErrorMessage = null;
                    OnPropertyChanged(nameof(HasSelection));
                    OnPropertyChanged(nameof(DisplayStation)); OnPropertyChanged(nameof(HasDisplayStation)); OnPropertyChanged(nameof(FavoriteLabel));
                    OnPropertyChanged(nameof(CurrentStationName));
                    _playCommand.RaiseCanExecuteChanged();
                    _stopCommand.RaiseCanExecuteChanged();
                    if (!_suppressSelectionEffects)
                    {
                        SavePreferences();
                        if (!_autoSelecting) CancelAutoAdvance(true);
                        if (IsPlaying && IsPlayableStation(value)) StartStation(value);
                    }
                }
            }
        }

        public bool HasSelection => SelectedStation != null;
        public RadioStation DisplayStation => IsPlaying && _player.CurrentStation != null
            ? _player.CurrentStation : SelectedStation;
        public string CurrentStationName => DisplayStation?.Name ?? "Станция не выбрана";

        public PlayerState State
        {
            get => _state;
            private set
            {
                if (SetField(ref _state, value))
                {
                    OnPropertyChanged(nameof(IsPlaying));
                    OnPropertyChanged(nameof(PlayButtonText));
                    OnPropertyChanged(nameof(DisplayStation)); OnPropertyChanged(nameof(HasDisplayStation)); OnPropertyChanged(nameof(FavoriteLabel));
                    _playCommand.RaiseCanExecuteChanged();
                    _stopCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool IsPlaying => State == PlayerState.Playing || State == PlayerState.Connecting || State == PlayerState.Reconnecting;
        public bool HasDisplayStation => DisplayStation != null;
        public string VolumeLabel => Volume == 0 ? "Вкл. звук" : "Без звука";
        public string TrackName => State == PlayerState.Playing ? (_player as WebRadio.Infrastructure.Audio.ResilientRadioPlayer)?.Track : "";
        public string FavoriteLabel => DisplayStation?.IsFavorite == true ? "Убрать из избранного" : "В избранное";
        public string PlayButtonText => IsPlaying ? "Стоп" : State == PlayerState.Error ? "Повторить" : "Слушать";

        public int Volume
        {
            get => _volume;
            set
            {
                var normalized = Math.Max(0, Math.Min(100, value));
                if (SetField(ref _volume, normalized))
                {
                    _player.SetVolume(normalized);
                    OnPropertyChanged(nameof(VolumeLabel));
                    if (!_suppressSelectionEffects) SavePreferences();
                }
            }
        }

        public string StatusText
        {
            get => _statusText;
            private set => SetField(ref _statusText, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetField(ref _errorMessage, value))
                {
                    OnPropertyChanged(nameof(HasError));
                }
            }
        }

        public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

        public void Initialize(string catalogPath)
        {
            try
            {
                var browse = _repository as SqliteStationRepository;
                if (browse != null) browse.InitializeForBrowsing(catalogPath);
                if (browse != null) _catalogTotal = browse.CountStations();
                var stations = browse == null ? _repository.InitializeAndLoad(catalogPath) : new RadioStation[0];
                var preferences = _repository.LoadPreferences();
                _preferences = preferences;
                if (_player is IReconnectSettings settings) settings.AutoReconnect = preferences.AutoReconnect;
                _suppressSelectionEffects = true;
                _currentSection = preferences.SelectedSection;
                ReplaceStations(browse != null ? BrowseStations("", _currentSection, preferences.LastStationId) : (_currentSection == StationSection.All ? stations : _repository.Search("", _currentSection)), preferences.LastStationId);
                Volume = preferences.Volume;
                _suppressSelectionEffects = false;
                OnPropertyChanged(nameof(SectionTitle));
                OnPropertyChanged(nameof(CloseToTray));
                OnPropertyChanged(nameof(ExitOnClose));
                OnPropertyChanged(nameof(AutoReconnect));
                OnPropertyChanged(nameof(UpdateRadioBrowser));
                OnPropertyChanged(nameof(RememberWindowPlacement));
                OnPropertyChanged(nameof(AutoNext));
                OnPropertyChanged(nameof(LightTheme));
                var lastUpdate = _repository.GetLastCatalogUpdateUtc();
                var webUpdate = _repository.GetLastWebRadioUpdateUtc();
                if (lastUpdate.HasValue || webUpdate.HasValue)
                {
                    var last = lastUpdate.HasValue && (!webUpdate.HasValue || lastUpdate.Value >= webUpdate.Value) ? lastUpdate.Value : webUpdate.Value;
                    CatalogStatus = "Последнее обновление: " + last.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
                }
                if (!string.IsNullOrEmpty(_repository.LastRecoveryBackupPath))
                {
                    StatusText = "Повреждённая база заменена стартовым каталогом";
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось загрузить каталог станций");
                ErrorMessage = "Не удалось загрузить каталог: " + ex.Message;
                StatusText = "Ошибка каталога";
            }
        }

        public void Dispose()
        {
            CancelAutoAdvance(true);
            CancelSleepTimer();
            _catalogCancellation.Cancel();
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _searchCancellation = null;
            FlushListening(); _listening = null;
            _player.StateChanged -= OnPlayerStateChanged;
        }

        private void QueueSearch(bool debounce, bool resetPage = true)
        {
            if (_catalogCancellation.IsCancellationRequested) return;
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            if (resetPage) _pageIndex = 0;
            _searchCancellation = new CancellationTokenSource();
            _ = SearchAsync(SearchText, CurrentSection, debounce, _searchCancellation.Token);
        }

        private async Task SearchAsync(string query, StationSection section, bool debounce, CancellationToken token)
        {
            try
            {
                if (debounce) await Task.Delay(250, token);
                var result = await Task.Run(() => BrowseStations(query, section, token:token), token);
                token.ThrowIfCancellationRequested();
                ReplaceStations(result, IsPlaying ? _player.CurrentStation?.Id : SelectedStation?.Id);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка локального поиска");
                CatalogStatus = "Ошибка поиска по локальному каталогу";
            }
        }

        public async Task RefreshAsync()
        {
            if (IsRefreshing || _catalogCancellation.IsCancellationRequested) return;
            IsRefreshing = true;
            CatalogStatus = "Загрузка каталога…";
            var messages = new System.Collections.Generic.List<string>();
            try
            {
                if (_sonaraCatalog != null) messages.Add(await _sonaraCatalog.UpdateAsync(_catalogCancellation.Token));
                if (_webCatalog != null)
                {
                    try
                    {
                        var web = await _webCatalog.UpdateAsync(_catalogCancellation.Token);
                        messages.Add($"Web Radio ({web.Source}): +{web.Result.Added}, обновлено {web.Result.Updated}, пропущено {web.Result.Skipped}, {web.Result.UpdatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}");
                        if (web.Warning != null) messages.Add(web.Warning);
                    }
                    catch (OperationCanceledException) when (_catalogCancellation.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Недоступен каталог Web Radio");
                        messages.Add("Web Radio: недоступен (" + CatalogNetworkError.Describe(ex) + "). Сохранённые станции доступны.");
                    }
                }
                if (UpdateRadioBrowser)
                {
                    try
                    {
                        var result = await _catalogUpdate.UpdateAsync(_catalogCancellation.Token);
                        messages.Add($"Radio Browser: +{result.Added}, обновлено {result.Updated}, пропущено {result.Skipped}, {result.UpdatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}");
                    }
                    catch (OperationCanceledException) when (_catalogCancellation.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Не удалось обновить Radio Browser");
                        messages.Add("Radio Browser: " + (ex.Message == "Все серверы Radio Browser недоступны."
                            ? "все серверы недоступны (" + CatalogNetworkError.Describe(ex) + ")"
                            : CatalogNetworkError.Describe(ex)) + ". Сохранённые станции доступны.");
                    }
                }
                else messages.Add("Radio Browser: обновление отключено.");
                await ReloadFilterOptionsAsync();
                await ReloadCurrentSectionAsync();
                CatalogStatus = string.Join(" | ", messages);
            }
            catch (OperationCanceledException) when (_catalogCancellation.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка обновления каталога");
                CatalogStatus = "Не удалось обновить каталог. Локальные станции сохранены.";
            }
            finally { IsRefreshing = false; }
        }

        private void ReplaceStations(System.Collections.Generic.IReadOnlyList<RadioStation> stations, string selectedId)
        {
            var page = stations as CatalogPage;
            if (page != null) { _totalResults = page.Total; _pageIndex = page.Offset / PageSize; }
            var previousSuppression = _suppressSelectionEffects;
            _suppressSelectionEffects = true;
            Stations.Clear();
            foreach (var station in stations) Stations.Add(station);
            SelectedStation = Stations.FirstOrDefault(s => s.Id == selectedId)
                ?? (IsPlaying ? null : Stations.FirstOrDefault());
            _suppressSelectionEffects = previousSuppression;
            OnPropertyChanged(nameof(ResultCount));
            OnPropertyChanged(nameof(ResultSummary));
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(HasMultiplePages));
            _nextPageCommand.RaiseCanExecuteChanged();
            _previousPageCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(HasNoResults));
            OnPropertyChanged(nameof(EmptyMessage));
            _nextStationCommand.RaiseCanExecuteChanged();
            _previousStationCommand.RaiseCanExecuteChanged();
        }

        public async Task ToggleFavoriteAsync(RadioStation station)
        {
            if (station == null) return;
            try
            {
                var favorite = !station.IsFavorite;
                await Task.Run(() => _repository.SetFavorite(station.Id, favorite));
                station.IsFavorite = favorite;
                if (_player.CurrentStation?.Id == station.Id) _player.CurrentStation.IsFavorite = favorite;
                OnPropertyChanged(nameof(FavoriteLabel));
                await ReloadCurrentSectionAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось изменить избранное станции {StationId}", station.Id);
                CatalogStatus = "Не удалось изменить избранное.";
            }
        }

        public async Task AddCustomAsync()
        {
            if (_dialogs == null) return;
            var draft = _dialogs.Edit(null, true);
            if (draft == null) return;
            try
            {
                draft.AddToFavorites = true;
                var station = await Task.Run(() => _repository.AddCustomStation(draft));
                if (CurrentSection != StationSection.All && CurrentSection != StationSection.Custom)
                    CurrentSection = StationSection.Custom;
                await ReloadAfterTransferAsync();
                CatalogStatus = "Станция «" + station.Name + "» сохранена.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось добавить собственную станцию");
                CatalogStatus = "Не удалось сохранить станцию.";
            }
        }

        public async Task EditCustomAsync(RadioStation station)
        {
            if (station?.Source != "custom" || _dialogs == null) return;
            var draft = _dialogs.Edit(new StationDraft
            {
                Name = station.Name, StreamUrl = station.GetStreamUrls().FirstOrDefault() ?? station.StreamUrl,
                AlternateUrls = station.GetStreamUrls().Skip(1).ToList(),
                Country = station.Country, Genre = station.Genre, LogoUrl = station.LogoUrl
            }, false);
            if (draft == null) return;
            try
            {
                var updated = await Task.Run(() => _repository.UpdateCustomStation(station.Id, draft));
                if (_player.CurrentStation?.Id == station.Id)
                {
                    var playing = _player.CurrentStation;
                    playing.Name = updated.Name;
                    playing.Country = updated.Country;
                    playing.Genre = updated.Genre;
                    playing.LogoUrl = updated.LogoUrl;
                    playing.StreamUrl = updated.StreamUrl;
                    playing.StreamUrls = updated.StreamUrls;
                    CancelAutoAdvance(true);
                    if (IsPlaying) StartStation(updated);
                    OnPropertyChanged(nameof(DisplayStation)); OnPropertyChanged(nameof(HasDisplayStation)); OnPropertyChanged(nameof(FavoriteLabel));
                }
                await ReloadAfterTransferAsync();
                CatalogStatus = "Станция «" + updated.Name + "» изменена.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось изменить собственную станцию");
                CatalogStatus = "Не удалось изменить станцию.";
            }
        }

        public async Task DeleteCustomAsync(RadioStation station)
        {
            if (station?.Source != "custom" || _dialogs == null || !_dialogs.ConfirmDelete(station)) return;
            try
            {
                if (_player.CurrentStation?.Id == station.Id) Stop();
                await Task.Run(() => _repository.DeleteCustomStation(station.Id));
                if (SelectedStation?.Id == station.Id)
                {
                    _suppressSelectionEffects = true;
                    SelectedStation = null;
                    _suppressSelectionEffects = false;
                }
                if (_preferences.LastStationId == station.Id) _preferences.LastStationId = null;
                await ReloadAfterTransferAsync();
                CatalogStatus = "Станция удалена.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Не удалось удалить собственную станцию");
                CatalogStatus = "Не удалось удалить станцию.";
            }
        }

        private async Task ReloadCurrentSectionAsync()
        {
            if (_catalogCancellation.IsCancellationRequested) return;
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _searchCancellation = new CancellationTokenSource();
            await SearchAsync(SearchText, CurrentSection, false, _searchCancellation.Token);
        }

        public async Task ReloadAfterTransferAsync() { await ReloadFilterOptionsAsync(); await ReloadCurrentSectionAsync(); }

        private void SavePreferences()
        {
            try
            {
                _preferences.LastStationId = SelectedStation?.Id ?? _preferences.LastStationId;
                _preferences.Volume = Volume;
                _repository.SavePreferences(_preferences);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Не удалось сохранить настройки"); }
        }

        public void PlayStation(RadioStation station)
        {
            if (!IsPlayableStation(station)) return;
            var alreadyPlaying = IsPlaying && _player.CurrentStation?.Id == station.Id;
            _suppressSelectionEffects = true;
            try { SelectedStation = station; } finally { _suppressSelectionEffects = false; }
            ErrorMessage = null;
            SavePreferences(); CancelAutoAdvance(true);
            if (!alreadyPlaying) StartStation(station);
        }

        private void TogglePlayback()
        {
            ErrorMessage = null;
            if (IsPlaying)
            {
                Stop();
            }
            else
            {
                SavePreferences();
                CancelAutoAdvance(true);
                StartStation(SelectedStation);
            }
        }

        private void MoveStation(int direction)
        {
            CancelAutoAdvance(true);
            if (Stations.Count == 0) return;
            var currentIndex = SelectedStation == null ? -1 : Stations.IndexOf(SelectedStation);
            if (HasMultiplePages && ((direction > 0 && currentIndex == Stations.Count - 1) || (direction < 0 && currentIndex == 0)))
            { _ = MoveAcrossPageAsync(direction, false); return; }
            var nextIndex = currentIndex;
            for (var offset = 0; offset < Stations.Count; offset++)
            {
                nextIndex = nextIndex < 0 ? (direction > 0 ? 0 : Stations.Count - 1)
                    : (nextIndex + direction + Stations.Count) % Stations.Count;
                if (IsPlayableStation(Stations[nextIndex])) break;
            }
            if (!IsPlayableStation(Stations[nextIndex])) return;
            var wasPlaying = IsPlaying;
            SelectedStation = Stations[nextIndex];
            if (!wasPlaying) TogglePlayback();
        }

        private static bool IsPlayableStation(RadioStation station)
        {
            return station != null && station.GetStreamUrls().Any(StreamUrlValidator.IsValid);
        }

        public void SaveWindowPlacement(double left, double top, double width, double height, bool maximized)
        {
            if (!_preferences.RememberWindowPlacement) return;
            _preferences.WindowLeft = left;
            _preferences.WindowTop = top;
            _preferences.WindowWidth = width;
            _preferences.WindowHeight = height;
            _preferences.WindowMaximized = maximized;
            SavePreferences();
        }

        public void Shutdown()
        {
            CancelAutoAdvance(true);
            CancelSleepTimer();
            _catalogCancellation.Cancel();
            _searchCancellation?.Cancel();
            try { _player.Stop(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Ошибка остановки при выходе"); }
            SavePreferences();
        }

        private void Stop()
        {
            CancelAutoAdvance(true);
            _player.Stop();
        }

        private RadioStation _listening;
        private bool _counted;
        private readonly System.Diagnostics.Stopwatch _listenClock = new System.Diagnostics.Stopwatch();
        private void SaveListening(double seconds, bool start)
        {
            try { Database?.Listen(_listening,seconds,start); }
            catch (Exception ex) { _logger.LogWarning(ex,"Не удалось обновить статистику"); }
        }
        public void FlushListening()
        {
            if (_listening == null) return;
            var elapsed = _listenClock.Elapsed.TotalSeconds;
            _listenClock.Restart();
            SaveListening(elapsed,false);
        }

        private void OnPlayerStateChanged(object sender, PlayerStateChangedEventArgs e)
        {
            FlushListening();
            State = e.State;
            if (State == PlayerState.Playing && e.Station != null)
            {
                _listening = e.Station;
                _listenClock.Restart();
                if (!_counted) { SaveListening(0,true); _counted = true; }
            }
            else _listening = null;
            OnPropertyChanged(nameof(DisplayStation)); OnPropertyChanged(nameof(HasDisplayStation)); OnPropertyChanged(nameof(FavoriteLabel));
            HandleSonaraState(e);
            ErrorMessage = e.State == PlayerState.Error ? e.ErrorMessage ?? "Ошибка воспроизведения." : null;
            OnPropertyChanged(nameof(CurrentStationName));
            switch (e.State)
            {
                case PlayerState.Ended:
                    StatusText = "Воспроизведение завершено";
                    break;
                case PlayerState.Connecting:
                    StatusText = "Подключение…";
                    break;
                case PlayerState.Playing:
                    StatusText = "В эфире";
                    break;
                case PlayerState.Reconnecting:
                    StatusText = e.ReconnectAttempt == 0 ? "Запасной поток…" : $"Переподключение: попытка {e.ReconnectAttempt} из 2";
                    break;
                case PlayerState.Error:
                    StatusText = "Поток недоступен";
                    break;
                default:
                    StatusText = "Остановлено";
                    break;
            }
        }

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
