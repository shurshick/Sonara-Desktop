using System.Collections.Generic;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WebRadio.App.Commands;
using WebRadio.Core.Models;
using WebRadio.Infrastructure.Data;

namespace WebRadio.App.ViewModels
{
    public sealed partial class MainViewModel
    {
        public SqliteStationRepository Database => _repository as SqliteStationRepository;
        private string _activeGroup = "";
        public string ActiveGroup
        {
            get => _activeGroup;
            set { _activeGroup = value ?? ""; OnPropertyChanged(nameof(SectionTitle)); QueueSearch(false); }
        }
        public List<RadioStation> OrderedFavorites(IEnumerable<RadioStation> favorites, string group)
        {
            var groups = Database.ReadGroups();
            var map = favorites.GroupBy(StationTransferService.LibraryId).ToDictionary(g => g.Key,g => g.First());
            var ids = groups.TryGetValue(group, out var list) ? list : new List<string>();
            return ids.Concat(group == "" ? (IEnumerable<string>)map.Keys : Array.Empty<string>())
                .Distinct().Where(map.ContainsKey).Select(id => map[id]).ToList();
        }
        private const int PageSize = 300;
        private int _pageIndex;
        private int _playbackRevision;
        private int _totalResults;
        private RelayCommand _nextPageCommand;
        private RelayCommand _previousPageCommand;
        public ICommand NextPageCommand => _nextPageCommand;
        public ICommand PreviousPageCommand => _previousPageCommand;
        public bool HasMultiplePages => ResultCount > PageSize;
        public string PageLabel => "Страница " + (_pageIndex + 1) + " из " + System.Math.Max(1, (ResultCount + PageSize - 1) / PageSize);
        private void InitializePagingCommands()
        {
            _nextPageCommand = new RelayCommand(() => { _pageIndex++; QueueSearch(false, false); }, () => (_pageIndex + 1) * PageSize < ResultCount);
            _previousPageCommand = new RelayCommand(() => { _pageIndex--; QueueSearch(false, false); }, () => _pageIndex > 0);
        }
        private IReadOnlyList<RadioStation> BrowseStations(string query, StationSection section, string selectedId = null, CancellationToken token = default, int? page = null)
        {
            var db = _repository as SqliteStationRepository;
            var index = page ?? _pageIndex;
            if (db != null && section == StationSection.All && SortMode >= 3)
            {
                var country = CountryFilter;
                var bitrate = MinimumBitrate;
                var tag = GenreFilter;
                if (SortMode == 3)
                {
                    var popular = db.Browse(query,section,country,tag,bitrate,2,0,100);
                    return new CatalogPage(popular,popular.Count,0);
                }
                var genres = string.IsNullOrEmpty(tag) ? new[]{"pop","rock","electronic","jazz","classical","ambient","metal","news"} : new[]{tag};
                var mix = new List<RadioStation>();
                foreach (var genre in genres)
                {
                    token.ThrowIfCancellationRequested();
                    var matches = db.Browse(query,section,country,genre,bitrate,2,0,16);
                    foreach (var station in matches)
                        if (!mix.Any(x=>x.Id==station.Id)) { station.Collection = genre; mix.Add(station); }
                }
                return new CatalogPage(mix,mix.Count,0);
            }
            if (db != null && section == StationSection.Favorites)
            {
                var favorites = db.Search("", section);
                var ordered = OrderedFavorites(favorites, ActiveGroup);
                var filtered = FilterStations(ordered).Where(row => string.IsNullOrWhiteSpace(query) ||
                    (row.Name + " " + row.Tags + " " + row.Genre).IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                var selected = selectedId == null ? -1 : filtered.FindIndex(s => s.Id == selectedId);
                var offset = (selected >= 0 ? selected / PageSize : Math.Min(index, Math.Max(0,filtered.Count-1)/PageSize))*PageSize;
                return new CatalogPage(filtered.Skip(offset).Take(PageSize),filtered.Count,offset);
            }
            return db == null ? FilterStations(_repository.Search(query, section)) :
                db.Browse(query, section, CountryFilter, GenreFilter, MinimumBitrate, SortMode, index * PageSize, selectedId: selectedId);
        }
        private async Task MoveAcrossPageAsync(int direction, bool automatic)
        {
            _searchCancellation?.Cancel(); _searchCancellation?.Dispose();
            _searchCancellation = new CancellationTokenSource(); var token = _searchCancellation.Token;
            var pages = Math.Max(1, (ResultCount + PageSize - 1) / PageSize);
            var nextPage = (_pageIndex + direction + pages) % pages;
            var revision = _playbackRevision;
            try
            {
                var rows = await Task.Run(() => BrowseStations(SearchText, CurrentSection, token: token, page: nextPage), token);
                token.ThrowIfCancellationRequested();
                if (revision != _playbackRevision) return;
                ReplaceStations(rows, null);
                var candidates = direction > 0 ? Stations.AsEnumerable() : Stations.Reverse();
                var station = candidates.FirstOrDefault(s => IsPlayableStation(s) && (!automatic || !_failedStations.Contains(s.Id)));
                if (station == null) return;
                _autoSelecting = automatic;
                try { _suppressSelectionEffects = true; SelectedStation = station; }
                finally { _suppressSelectionEffects = false; _autoSelecting = false; }
                SavePreferences();
                StartStation(station);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { CatalogStatus = "Не удалось открыть следующую страницу: " + ex.Message; }
        }
    }
}
