using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WebRadio.Core.Models;
using System.Windows.Input;
using WebRadio.App.Commands;

namespace WebRadio.App.ViewModels
{
    public sealed class CatalogFilterOption
    {
        public string Label { get; set; }
        public object Value { get; set; }
        public override string ToString() => Label;
    }

    public sealed partial class MainViewModel
    {
        public ICommand ResetFiltersCommand { get; private set; }
        private int _catalogTotal;
        public string ResultSummary => "Найдено: " + ResultCount + " · В локальной базе: " + _catalogTotal;
        public bool HasActiveFilters => !string.IsNullOrWhiteSpace(CountryFilter) || !string.IsNullOrWhiteSpace(GenreFilter) || MinimumBitrate > 0;
        public string ActiveFiltersLabel => "Фильтры: " + string.Join(" · ", new[] {
            string.IsNullOrWhiteSpace(CountryFilter) ? null : CountryFilter,
            string.IsNullOrWhiteSpace(GenreFilter) ? null : GenreFilter,
            MinimumBitrate > 0 ? MinimumBitrate + "+ кбит/с" : null }.Where(s => s != null));
        private void NotifyFiltersChanged()
        {
            OnPropertyChanged(nameof(EmptyMessage));
            OnPropertyChanged(nameof(HasActiveFilters)); OnPropertyChanged(nameof(ActiveFiltersLabel));
            OnPropertyChanged(nameof(SelectedCountryOption)); OnPropertyChanged(nameof(CountryFilterIndex));
            OnPropertyChanged(nameof(SelectedGenreOption)); OnPropertyChanged(nameof(GenreFilterIndex));
        }
        private void InitializeFilterCommands()
        {
            ResetFiltersCommand = new RelayCommand(() => { CountryFilter = ""; GenreFilter = ""; MinimumBitrate = 0; });
        }
        public IReadOnlyList<CatalogFilterOption> CountryOptions { get; private set; } = TextOptions("Все страны", new string[0]);
        public IReadOnlyList<CatalogFilterOption> GenreOptions { get; private set; } = TextOptions("Все жанры", new string[0]);
        public CatalogFilterOption SelectedCountryOption
        {
            get => CountryOptions.FirstOrDefault(x => Equals(x.Value, CountryFilter)) ?? CountryOptions[0];
            set { if (value != null) CountryFilter = value.Value as string ?? ""; }
        }
        public CatalogFilterOption SelectedGenreOption
        {
            get => GenreOptions.FirstOrDefault(x => Equals(x.Value, GenreFilter)) ?? GenreOptions[0];
            set { if (value != null) GenreFilter = value.Value as string ?? ""; }
        }
        public int CountryFilterIndex
        {
            get => Math.Max(0, CountryOptions.ToList().IndexOf(SelectedCountryOption));
            set { if (value >= 0 && value < CountryOptions.Count) SelectedCountryOption = CountryOptions[value]; }
        }
        public int GenreFilterIndex
        {
            get => Math.Max(0, GenreOptions.ToList().IndexOf(SelectedGenreOption));
            set { if (value >= 0 && value < GenreOptions.Count) SelectedGenreOption = GenreOptions[value]; }
        }
        public IReadOnlyList<CatalogFilterOption> BitrateOptions { get; } = new[] { 0, 64, 96, 128, 192, 256, 320 }
            .Select(n => new CatalogFilterOption { Label = n == 0 ? "Битрейт" : n + "+ кбит/с", Value = n }).ToArray();

        private static IReadOnlyList<CatalogFilterOption> TextOptions(string all, IEnumerable<string> values) =>
            new[] { new CatalogFilterOption { Label = all, Value = "" } }.Concat(values
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase)
                .Select(s => new CatalogFilterOption { Label = s, Value = s })).ToArray();

        private static string CanonicalFilter(IReadOnlyList<CatalogFilterOption> options, string value) =>
            options.FirstOrDefault(option => string.Equals((string)option.Value, value, StringComparison.OrdinalIgnoreCase))?.Value as string ?? "";

        private int _filterRevision;
        public async Task ReloadFilterOptionsAsync()
        {
            var revision = System.Threading.Interlocked.Increment(ref _filterRevision);
            var total = 0;
            var options = await Task.Run(() => {
                var db = _repository as WebRadio.Infrastructure.Data.SqliteStationRepository;
                if (db != null) { total = db.CountStations(); var choices = db.ReadFilterChoices(); return new[] { TextOptions("Все страны", choices[0]), TextOptions("Все жанры", choices[1]) }; }
                var stations = _repository.Search("");
                total = stations.Count;
                return new[] {
                    TextOptions("Все страны", stations.Select(s => s.Country)),
                    TextOptions("Все жанры", stations.SelectMany(s => (s.Tags ?? s.Genre ?? "").Split(','))) };
            });
            if (revision != _filterRevision || _catalogCancellation.IsCancellationRequested) return;
            CountryOptions = options[0]; GenreOptions = options[1];
            // Keep the filter and its visible selection consistent after edits or deletions.
            CountryFilter = CanonicalFilter(CountryOptions, CountryFilter);
            GenreFilter = CanonicalFilter(GenreOptions, GenreFilter);
            _catalogTotal = total; OnPropertyChanged(nameof(ResultSummary));
            OnPropertyChanged(nameof(CountryOptions)); OnPropertyChanged(nameof(GenreOptions));

            OnPropertyChanged(nameof(CountryFilter)); OnPropertyChanged(nameof(GenreFilter));
            OnPropertyChanged(nameof(SelectedCountryOption)); OnPropertyChanged(nameof(SelectedGenreOption));
            OnPropertyChanged(nameof(CountryFilterIndex)); OnPropertyChanged(nameof(GenreFilterIndex));
        }
    }
}
