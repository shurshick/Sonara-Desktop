using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WebRadio.Core.Models;

namespace WebRadio.Infrastructure.Data
{
    public sealed class SonaraCatalogService
    {
        private readonly SqliteStationRepository _repository;
        private readonly string _builtin;
        private readonly HttpClient _http;
        private readonly string[] _sources = {
            "https://raw.githubusercontent.com/shurshick/WebRadio/catalog/data/stations.json",
            "https://cdn.jsdelivr.net/gh/shurshick/WebRadio@catalog/data/stations.json" };
        public SonaraCatalogService(SqliteStationRepository repository, string builtin, HttpClient http)
        { _repository = repository; _builtin = builtin; _http = http; _http.Timeout = TimeSpan.FromSeconds(20); _http.MaxResponseContentBufferSize = 64 * 1024 * 1024; }

        public bool IsUpdateDue(DateTime now)
        {
            var last = _repository.GetLastSonaraUpdateUtc();
            return !last.HasValue || now - last.Value >= TimeSpan.FromHours(6);
        }

        public Task<string> LoadBuiltinAsync(CancellationToken token) => Task.Run(() => {
            if (_repository.GetLastSonaraUpdateUtc().HasValue) return "Каталог Sonara сохранён локально";
            token.ThrowIfCancellationRequested();
            IReadOnlyList<RadioStation> stations;
            if (new FileInfo(_builtin).Length > 64 * 1024 * 1024) throw new InvalidDataException("Каталог слишком большой.");
            using (var input = File.OpenText(_builtin)) stations = Parse(input);
            var ranks = Path.Combine(Path.GetDirectoryName(_builtin), "sonara-rankings.json");
            if (File.Exists(ranks)) MergeRankings(stations, JObject.Parse(File.ReadAllText(ranks)));
            return SaveStations(stations, "встроенный каталог", token);
        }, token);

        public async Task<string> UpdateAsync(CancellationToken token)
        {
            foreach (var source in _sources)
            {
                try
                {
                    var json = await GetJsonAsync(source, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var stations = Parse(json);
                    try
                    {
                        MergeRankings(stations, JObject.Parse(await GetJsonAsync(source.Replace("stations.json", "rankings.json"), token).ConfigureAwait(false)));
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is Newtonsoft.Json.JsonException || ex is TaskCanceledException) { token.ThrowIfCancellationRequested(); }
                    return await Task.Run(() => SaveStations(stations, "сетевой каталог", token), token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is Newtonsoft.Json.JsonException || ex is InvalidDataException || ex is TaskCanceledException)
                { token.ThrowIfCancellationRequested(); }
            }
            if (_repository.GetLastSonaraUpdateUtc().HasValue) return "Сеть недоступна — сохранённый каталог Sonara";
            return await LoadBuiltinAsync(token).ConfigureAwait(false);
        }

        private static long? SafeNumber(JToken value) => long.TryParse(value?.ToString(), out var n) && n >= 0 ? n : (long?)null;
        private async Task<string> GetJsonAsync(string url, CancellationToken token)
        {
            using (var response = await _http.GetAsync(url, token).ConfigureAwait(false))
            { response.EnsureSuccessStatusCode(); return await response.Content.ReadAsStringAsync().ConfigureAwait(false); }
        }
        private static void MergeRankings(IReadOnlyList<RadioStation> stations, JObject ranks)
        {
            var scores = (ranks["stations"] as JArray)?.OfType<JObject>()
                .GroupBy(x => StationTransferService.Text(x, "stationuuid", 128)).Where(x => x.Key.Length > 0).ToDictionary(x => x.Key, x => x.First());
            if (scores != null) foreach (var s in stations) if (scores.TryGetValue(s.StationUuid, out var score))
            { s.Votes = SafeNumber(score["votes"]); s.ClickCount = SafeNumber(score["clickcount"]); }
        }
        public static IReadOnlyList<RadioStation> Parse(string json)
        {
            if (json == null || json.Length > 64 * 1024 * 1024) throw new InvalidDataException("Каталог слишком большой.");
            using (var input = new StringReader(json)) return Parse(input);
        }
        private static IReadOnlyList<RadioStation> Parse(TextReader input)
        {
            var stations = new List<RadioStation>(); var seen = new HashSet<string>(); var found = false; var count = 0;
            using (var reader = new JsonTextReader(input) { MaxDepth = 64 })
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject) throw new InvalidDataException("Неверный каталог Sonara.");
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.EndObject && reader.Depth == 0) break;
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1) continue;
                    var name = (string)reader.Value;
                    if (!reader.Read()) throw new InvalidDataException("Неверный каталог Sonara.");
                    if (name != "stations") { reader.Skip(); continue; }
                    if (found || reader.TokenType != JsonToken.StartArray) throw new InvalidDataException("Неверный каталог Sonara.");
                    found = true;
                    while (reader.Read() && reader.TokenType != JsonToken.EndArray)
                    {
                        if (++count > 200000) throw new InvalidDataException("Неверный каталог Sonara.");
                        if (reader.TokenType != JsonToken.StartObject) { reader.Skip(); continue; }
                        var station = StationTransferService.ParseSonaraStation(JObject.Load(reader));
                        if (station == null || !seen.Add(station.StationUuid)) continue;
                        if (station.Votes == 0) station.Votes = null;
                        if (station.ClickCount == 0) station.ClickCount = null;
                        stations.Add(station);
                    }
                    if (reader.TokenType != JsonToken.EndArray) throw new InvalidDataException("Неверный каталог Sonara.");
                }
                if (reader.TokenType != JsonToken.EndObject) throw new InvalidDataException("Неверный каталог Sonara.");
                if (reader.Read()) throw new InvalidDataException("Неверный каталог Sonara.");
            }
            if (!found || stations.Count == 0) throw new InvalidDataException("В каталоге нет пригодных станций.");
            return stations;
        }
        private string SaveStations(IReadOnlyList<RadioStation> stations, string source, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var result = _repository.UpsertRadioBrowserStations(stations, 0, DateTime.UtcNow);
            _repository.MarkSonaraUpdate();
            return $"Sonara ({source}): +{result.Added}, обновлено {result.Updated}";
        }
    }
}
