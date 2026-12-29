using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Data
{
    public sealed class WebRadioCatalogService
    {
        private static readonly HashSet<string> BuiltinIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "ru-radio-record", "ru-dfm", "ru-europa-plus", "ru-nashe-radio", "ru-mayak", "ru-vesti-fm",
          "us-somafm-groove-salad", "us-radio-paradise-main", "ch-swiss-jazz" };
        private const int MaxBytes = 1024 * 1024;
        private readonly HttpClient _http;
        private readonly IStationRepository _repository;
        private readonly string _builtinPath;
        private readonly string _remoteUrl;
        private readonly ILogger<WebRadioCatalogService> _logger;

        public WebRadioCatalogService(HttpClient http, IStationRepository repository, string builtinPath,
            string remoteUrl, ILogger<WebRadioCatalogService> logger)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _builtinPath = builtinPath ?? throw new ArgumentNullException(nameof(builtinPath));
            _remoteUrl = remoteUrl?.Trim();
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _http.Timeout = TimeSpan.FromSeconds(8);
            _http.MaxResponseContentBufferSize = MaxBytes;
        }

        public async Task<WebRadioCatalogUpdate> UpdateAsync(CancellationToken token)
        {
            WebRadioCatalogBatch batch = null;
            string warning = null;
            if (!string.IsNullOrWhiteSpace(_remoteUrl))
            {
                try
                {
                    if (!Uri.TryCreate(_remoteUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                        !string.IsNullOrEmpty(uri.UserInfo))
                        throw new InvalidOperationException("Адрес каталога должен быть HTTPS без учётных данных.");
                    using (var response = await _http.GetAsync(uri, token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        batch = Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                }
                catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
                {
                    _logger.LogWarning("Внешний каталог Web Radio недоступен: {ErrorType}", ex.GetType().Name);
                    warning = "Внешний каталог недоступен (" + CatalogNetworkError.Describe(ex) + "); использована встроенная копия.";
                }
            }
            if (batch == null)
            {
                var info = new FileInfo(_builtinPath);
                if (!info.Exists || info.Length > MaxBytes) throw new InvalidDataException("Встроенный каталог отсутствует или слишком велик.");
                batch = Parse(File.ReadAllText(_builtinPath));
            }
            token.ThrowIfCancellationRequested();
            var imported = await Task.Run(() => _repository.UpsertWebRadioStations(batch.Stations,
                batch.Skipped, DateTime.UtcNow), token).ConfigureAwait(false);
            return new WebRadioCatalogUpdate(imported,
                string.IsNullOrWhiteSpace(_remoteUrl) || warning != null ? "встроенный" : "HTTPS", warning);
        }

        public static WebRadioCatalogBatch Parse(string json)
        {
            if (json == null || json.Length > MaxBytes) throw new InvalidDataException("Каталог слишком велик.");
            JObject root;
            try { using (var input = new StringReader(json)) using (var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None }) root = JObject.Load(reader); }
            catch (JsonException ex) { throw new InvalidDataException("Каталог Web Radio содержит неверный JSON.", ex); }
            if ((int?)root["format_version"] != 1) throw new InvalidDataException("Неизвестная версия каталога Web Radio.");
            if (!DateTime.TryParse((string)root["updated_at"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _)) throw new InvalidDataException("Нет даты каталога.");
            if (!(root["stations"] is JArray rows) || rows.Count > 500) throw new InvalidDataException("Неверный размер каталога.");
            var stations = new List<RadioStation>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skipped = 0;
            foreach (var row in rows.OfType<JObject>())
            {
                var id = ((string)row["station_id"])?.Trim();
                var draft = new StationDraft
                {
                    Name = ((string)row["name"])?.Trim(), StreamUrl = ((string)row["stream_url"])?.Trim(),
                    Country = ((string)row["country"])?.Trim(), Genre = ((string)row["genre"])?.Trim(),
                    LogoUrl = ((string)row["favicon"])?.Trim()
                };
                if (string.IsNullOrWhiteSpace(id) || id.Length > 120 ||
                    !Regex.IsMatch(id, "^[a-zA-Z0-9:_-]+$") || StationDraftValidator.Validate(draft) != null)
                { skipped++; continue; }
                var key = BuiltinIds.Contains(id) ? id : (id.StartsWith("web:", StringComparison.OrdinalIgnoreCase) ? id : "web:" + id);
                if (!seen.Add(key)) { skipped++; continue; }
                stations.Add(new RadioStation
                {
                    Id = key, Name = draft.Name, StreamUrl = draft.StreamUrl,
                    Country = draft.Country ?? "", Genre = draft.Genre ?? "", LogoUrl = draft.LogoUrl,
                    Source = BuiltinIds.Contains(id) ? "builtin" : "web_radio", VerifiedAtUtc = DateTime.UtcNow
                });
            }
            skipped += rows.Count - rows.OfType<JObject>().Count();
            if (stations.Count == 0) throw new InvalidDataException("Каталог Web Radio не содержит пригодных станций.");
            return new WebRadioCatalogBatch(stations, skipped);
        }
    }

    public sealed class WebRadioCatalogBatch
    {
        public WebRadioCatalogBatch(IReadOnlyList<RadioStation> stations, int skipped)
        { Stations = stations; Skipped = skipped; }
        public IReadOnlyList<RadioStation> Stations { get; }
        public int Skipped { get; }
    }

    public sealed class WebRadioCatalogUpdate
    {
        public WebRadioCatalogUpdate(CatalogUpdateResult result, string source, string warning)
        { Result = result; Source = source; Warning = warning; }
        public CatalogUpdateResult Result { get; }
        public string Source { get; }
        public string Warning { get; }
    }
}
