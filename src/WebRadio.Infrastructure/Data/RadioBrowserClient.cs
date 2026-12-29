using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WebRadio.Core.Models;

namespace WebRadio.Infrastructure.Data
{
    public sealed class RadioBrowserClient
    {
        private readonly HttpClient _http;
        private readonly RadioBrowserServerSelector _selector;
        private readonly Uri _singleServer;

        public RadioBrowserClient(HttpClient http, Uri baseUri)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            if (baseUri == null || baseUri.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("Radio Browser API требует HTTPS.", nameof(baseUri));
            _singleServer = baseUri;
            ConfigureHttp();
        }

        public RadioBrowserClient(HttpClient http, RadioBrowserServerSelector selector)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _selector = selector ?? throw new ArgumentNullException(nameof(selector));
            ConfigureHttp();
        }

        private void ConfigureHttp()
        {
            _http.Timeout = TimeSpan.FromSeconds(12);
            if (!_http.DefaultRequestHeaders.UserAgent.TryParseAdd("WebRadio/0.8.1"))
                throw new InvalidOperationException("Не удалось настроить User-Agent.");
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        public async Task<RadioBrowserBatch> FetchAsync(CancellationToken cancellationToken)
        {
            Exception lastError = null;
            var servers = _singleServer != null ? (IReadOnlyList<Uri>)new[] { _singleServer }
                : await _selector.GetCandidatesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var server in servers)
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(25));
                    try { return await FetchFromServerAsync(server, deadline.Token).ConfigureAwait(false); }
                    catch (CatalogHttpException ex) when ((int)ex.Status >= 500)
                    { lastError = ex; }
                    catch (CatalogHttpException ex)
                    {
                        if (_singleServer != null) throw new HttpRequestException(ex.Message, ex);
                        throw;
                    }
                    catch (HttpRequestException ex) { lastError = ex; }
                    catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                    { lastError = ex; }
                }
            }
            if (servers.Count == 1 && lastError is CatalogHttpException httpError)
                throw new HttpRequestException(httpError.Message, httpError);
            if (servers.Count == 1 && lastError != null) throw lastError;
            throw new HttpRequestException("Все серверы Radio Browser недоступны.", lastError);
        }

        private async Task<RadioBrowserBatch> FetchFromServerAsync(Uri server, CancellationToken cancellationToken)
        {
            var stations = new List<RadioStation>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skipped = 0;
            // 200 RU + 300 worldwide, по 100 записей. API никогда не получает запрос на весь каталог.
            for (var page = 0; page < 5; page++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ru = page < 2;
                var offset = (ru ? page : page - 2) * 100;
                var relative = "json/stations/search?hidebroken=true&order=clickcount&reverse=true&limit=100&offset="
                    + offset + (ru ? "&countrycode=RU" : "");
                using (var response = await _http.GetAsync(new Uri(server, relative), cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new CatalogHttpException(response.StatusCode, response.Headers.RetryAfter?.Delta);
                    var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    JArray rows;
                    try { rows = JArray.Parse(json); }
                    catch (JsonException ex) { throw new InvalidOperationException("Radio Browser вернул некорректный JSON.", ex); }
                    foreach (var row in rows)
                    {
                        var item = Normalize(row);
                        if (item == null || !seen.Add(item.StationUuid)) skipped++;
                        else stations.Add(item);
                    }
                    if (rows.Count < 100 && ru) page = 1;
                    else if (rows.Count < 100) break;
                }
            }
            return new RadioBrowserBatch(stations, skipped);
        }

        private static RadioStation Normalize(JToken row)
        {
            if (!(row is JObject obj)) return null;
            var uuid = (string)obj["stationuuid"];
            var name = ((string)obj["name"])?.Trim();
            var url = ((string)obj["url"])?.Trim();
            if (!Guid.TryParse(uuid, out _) || string.IsNullOrWhiteSpace(name) || !IsHttpUrl(url))
                return null;
            var resolved = ((string)obj["url_resolved"])?.Trim();
            var favicon = ((string)obj["favicon"])?.Trim();
            var tags = ((string)obj["tags"])?.Trim();
            return new RadioStation
            {
                Id = "rb:" + uuid.ToLowerInvariant(),
                StationUuid = uuid.ToLowerInvariant(),
                Name = name,
                Codec = ((string)obj["codec"])?.Trim(), CountryCode = ((string)obj["countrycode"])?.Trim(),
                Bitrate = int.TryParse(obj["bitrate"]?.ToString(), out var bitrate) && bitrate >= 0 ? bitrate : 0,
                Votes = long.TryParse(obj["votes"]?.ToString(), out var votes) && votes >= 0 ? votes : (long?)null,
                ClickCount = long.TryParse(obj["clickcount"]?.ToString(), out var clicks) && clicks >= 0 ? clicks : (long?)null,
                StreamUrl = url,
                ResolvedUrl = IsHttpUrl(resolved) ? resolved : null,
                Country = ((string)obj["country"])?.Trim() ?? "",
                Language = ((string)obj["language"])?.Trim(),
                Tags = tags,
                Genre = string.IsNullOrEmpty(tags) ? "" : tags.Split(',')[0].Trim(),
                LogoUrl = IsHttpUrl(favicon) ? favicon : null,
                HomepageUrl = IsHttpUrl((string)obj["homepage"]) ? (string)obj["homepage"] : "",
                Source = "radio-browser",
                SourceNote = "Radio Browser API",
                VerifiedAtUtc = DateTime.UtcNow
            };
        }

        private static bool IsHttpUrl(string value)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }
    }

    public sealed class RadioBrowserBatch
    {
        public RadioBrowserBatch(IReadOnlyList<RadioStation> stations, int skipped)
        { Stations = stations; Skipped = skipped; }
        public IReadOnlyList<RadioStation> Stations { get; }
        public int Skipped { get; }
    }
}
