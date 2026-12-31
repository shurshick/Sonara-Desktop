using System;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using WebRadio.App.Services;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.App.ViewModels
{
    public sealed class StationEditorViewModel : INotifyPropertyChanged
    {
        private readonly StreamAvailabilityProbe _probe;
        private string _name;
        private string _streamUrl;
        private string _alternateUrls;
        private string _country;
        private string _genre;
        private string _logoUrl;
        private string _validationError;
        private string _probeStatus;
        private bool _isChecking;

        public StationEditorViewModel(StationDraft initial, StreamAvailabilityProbe probe)
        {
            _probe = probe;
            _name = initial?.Name ?? "";
            _streamUrl = initial?.StreamUrl ?? "";
            _alternateUrls = string.Join("\n", initial?.AlternateUrls ?? new System.Collections.Generic.List<string>());
            _country = initial?.Country ?? "";
            _genre = initial?.Genre ?? "";
            _logoUrl = initial?.LogoUrl ?? "";
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public string Name { get => _name; set => Set(ref _name, value); }
        public string StreamUrl { get => _streamUrl; set { if (_streamUrl != value) ProbeStatus = ""; Set(ref _streamUrl, value); } }
        public string AlternateUrls { get => _alternateUrls; set => Set(ref _alternateUrls, value); }
        public string Country { get => _country; set => Set(ref _country, value); }
        public string Genre { get => _genre; set => Set(ref _genre, value); }
        public string LogoUrl { get => _logoUrl; set => Set(ref _logoUrl, value); }
        public string ValidationError { get => _validationError; private set => Set(ref _validationError, value); }
        public string ProbeStatus { get => _probeStatus; private set => Set(ref _probeStatus, value); }
        public bool IsChecking { get => _isChecking; private set => Set(ref _isChecking, value); }

        public StationDraft TryBuildDraft()
        {
            var draft = new StationDraft
            {
                Name = Name, StreamUrl = StreamUrl, Country = Country, Genre = Genre, LogoUrl = LogoUrl,
                AlternateUrls = (AlternateUrls ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList()
            };
            ValidationError = StationDraftValidator.Validate(draft);
            return ValidationError == null ? draft : null;
        }

        public async Task CheckStreamAsync()
        {
            if (IsChecking) return;
            IsChecking = true;
            ProbeStatus = "Проверка соединения…";
            var url = StreamUrl;
            try { ProbeStatus = await _probe.CheckAsync(url, CancellationToken.None); }
            catch (OperationCanceledException) { ProbeStatus = "Проверка заняла слишком много времени."; }
            catch (Exception) { ProbeStatus = "Сейчас не удалось проверить поток. Сохранить ссылку всё равно можно."; }
            finally { if (StreamUrl != url) ProbeStatus = ""; IsChecking = false; }
        }

        private void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
