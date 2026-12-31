using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Data
{
    public sealed class TransferPreview
    {
        public IReadOnlyList<RadioStation> Stations { get; set; }
        public int Rejected { get; set; }
        public bool IsSonara { get; set; }
        public List<string> FavoriteUuids { get; set; } = new List<string>();
        public Dictionary<string, List<string>> StreamOverrides { get; set; } = new Dictionary<string, List<string>>();
        public Dictionary<string, List<string>> Groups { get; } = new Dictionary<string, List<string>>();
        public int CredentialUrls { get; set; }
    }

    public static partial class StationTransferService
    {
        private const int MaxBytes = 5 * 1024 * 1024;
        private const int MaxRows = 2000;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static TransferPreview Read(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes) throw new InvalidDataException("Файл отсутствует или превышает 5 МБ.");
            var text = Utf8.GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension == ".pls") return ParsePls(text);
            if (extension == ".json") return ParseJson(text);
            if (extension == ".m3u" || extension == ".m3u8") return ParseM3u(text);
            throw new InvalidDataException("Поддерживаются JSON, M3U, M3U8 и PLS.");
        }

        public static TransferPreview ParseJson(string text)
        {
            JObject root;
            try { var token = JToken.Parse(text); if (token is JArray || (token is JObject && token["version"] != null)) return ParseSonara(token); root = token as JObject; if (root == null) throw new JsonException(); }
            catch (JsonException ex) { throw new InvalidDataException("Повреждённый JSON.", ex); }
            if (root["format_version"]?.Type != JTokenType.Integer || root["format_version"].ToString() != "1") throw new InvalidDataException("Неизвестная версия JSON-каталога.");
            if (!(root["stations"] is JArray rows) || rows.Count > MaxRows)
                throw new InvalidDataException("Неверный список станций или превышен лимит 2000.");
            var result = new List<RadioStation>();
            var rejected = 0;
            var credentials = 0;
            foreach (var row in rows)
            {
                if (!(row is JObject item) || item.Properties().Any(p =>
                    (p.Name == "name" || p.Name == "stream_url" || p.Name == "country" || p.Name == "genre" ||
                     p.Name == "favicon" || p.Name == "station_id") && p.Value.Type != JTokenType.String && p.Value.Type != JTokenType.Null) ||
                    (item["is_favorite"] != null && item["is_favorite"].Type != JTokenType.Boolean && item["is_favorite"].Type != JTokenType.Null))
                { rejected++; continue; }
                var url = ((string)item["stream_url"])?.Trim();
                if (HasUserInfo(url)) { credentials++; rejected++; continue; }
                var station = new RadioStation
                {
                    Name = ((string)item["name"])?.Trim(), StreamUrl = url,
                    Country = ((string)item["country"])?.Trim(), Genre = ((string)item["genre"])?.Trim(),
                    LogoUrl = ((string)item["favicon"])?.Trim(), IsFavorite = (bool?)item["is_favorite"] ?? false,
                    StationUuid = ExternalUuid((string)item["station_id"])
                };
                if (!Valid(station)) { rejected++; continue; }
                result.Add(station);
            }
            return new TransferPreview { Stations = result, Rejected = rejected, CredentialUrls = credentials };
        }

        public static TransferPreview ParsePls(string text)
        {
            var files = new SortedDictionary<int,string>();
            var titles = new Dictionary<int,string>();
            foreach (var raw in text.Split('\n'))
            {
                var parts = raw.Trim().Split(new[] {'='}, 2);
                if (parts.Length != 2) continue;
                var key = parts[0].Trim();
                bool file = key.StartsWith("File", StringComparison.OrdinalIgnoreCase);
                if (!file && !key.StartsWith("Title", StringComparison.OrdinalIgnoreCase)) continue;
                if (int.TryParse(key.Substring(file ? 4 : 5), out var index) && index > 0)
                    (file ? (IDictionary<int,string>)files : titles)[index] = parts[1].Trim();
            }
            return ParseM3u(string.Join("\n", files.Select(f => "#EXTINF:-1," +
                (titles.TryGetValue(f.Key, out var title) ? title.Replace("\r"," ") : "") + "\n" + f.Value.Replace("\r"," "))));
        }

        public static TransferPreview ParseM3u(string text)
        {
            var result = new List<RadioStation>();
            var rejected = 0;
            var credentials = 0;
            string nextName = null;
            if (text.IndexOf("#EXT-X-", StringComparison.OrdinalIgnoreCase) >= 0) throw new InvalidDataException("Для HLS добавьте адрес потока через «Добавить».");
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length > MaxRows * 4) throw new InvalidDataException("Плейлист слишком велик.");
            foreach (var original in lines)
            {
                var line = original.Trim().TrimStart('\uFEFF');
                if (line.Length == 0) continue;
                if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                { var comma = line.IndexOf(','); nextName = comma >= 0 ? line.Substring(comma + 1).Trim() : null; continue; }
                if (line.StartsWith("#")) continue;
                if (result.Count + rejected >= MaxRows) throw new InvalidDataException("Превышен лимит 2000 станций.");
                if (HasUserInfo(line)) { credentials++; rejected++; nextName = null; continue; }
                var station = new RadioStation { Name = string.IsNullOrWhiteSpace(nextName) ? "Радиостанция " + (result.Count + 1) : nextName, StreamUrl = line };
                nextName = null;
                if (!Valid(station)) { rejected++; continue; }
                result.Add(station);
            }
            return new TransferPreview { Stations = result, Rejected = rejected, CredentialUrls = credentials };
        }

        public static string ExportJson(IEnumerable<RadioStation> stations)
        {
            var rows = SelectSafe(stations).Select(s => new
            {
                station_id = s.StationUuid, name = s.Name, stream_url = s.GetStreamUrls().FirstOrDefault() ?? s.StreamUrl,
                country = s.Country, genre = s.Genre, favicon = HasCredentials(s.LogoUrl) ? null : s.LogoUrl,
                source = s.Source, is_favorite = s.IsFavorite
            });
            return JsonConvert.SerializeObject(new
            {
                format_version = 1, application_version = "0.8.2", exported_at = DateTime.UtcNow.ToString("O"), stations = rows
            }, Formatting.Indented);
        }

        public static string ExportPls(IEnumerable<RadioStation> stations)
        {
            var output = new StringBuilder("[playlist]\r\n");
            int index=0;
            foreach (var station in SelectSafe(stations))
            {
                index++;
                output.AppendLine($"File{index}={station.StreamUrl}");
                output.AppendLine($"Title{index}={station.Name.Replace('\r',' ').Replace('\n',' ')}");
                output.AppendLine($"Length{index}=-1");
            }
            return output.AppendLine($"NumberOfEntries={index}").AppendLine("Version=2").ToString();
        }

        public static string ExportM3u8(IEnumerable<RadioStation> stations)
        {
            var builder = new StringBuilder("#EXTM3U\n");
            foreach (var station in SelectSafe(stations))
                builder.Append("#EXTINF:-1,").Append(station.Name.Replace('\r', ' ').Replace('\n', ' '))
                    .Append('\n').Append(station.StreamUrl).Append('\n');
            return builder.ToString();
        }

        public static int CountCredentialUrls(IEnumerable<RadioStation> stations) => stations.Count(s => HasCredentials(s.StreamUrl) || s.GetStreamUrls().Any(HasCredentials));

        public static void Write(string path, string content)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, content, Utf8);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static IEnumerable<RadioStation> SelectSafe(IEnumerable<RadioStation> stations, bool sonara = false) =>
            stations.Where(s => (sonara ? (s.Source == "custom" || s.IsFavorite) && s.GetStreamUrls().Count > 0 : Valid(s)) && !HasCredentials(s.StreamUrl) && !s.GetStreamUrls().Any(HasCredentials));

        private static bool Valid(RadioStation station) => StationDraftValidator.Validate(new StationDraft
        {
            Name = station.Name, StreamUrl = station.StreamUrl, Country = station.Country,
            Genre = station.Genre, LogoUrl = station.LogoUrl
        }) == null;

        internal static bool HasCredentials(string value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return true;
            var query = uri.Query.TrimStart('?');
            return query.Split('&').Any(part =>
            {
                var key = Uri.UnescapeDataString(part.Split('=')[0]).ToLowerInvariant();
                return key == "token" || key == "access_token" || key == "password" ||
                    key == "pass" || key == "api_key" || key == "apikey" || key == "auth";
            });
        }

        private static bool HasUserInfo(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            !string.IsNullOrEmpty(uri.UserInfo);

        private static string ExternalUuid(string value) => Guid.TryParse(value, out var uuid) ? uuid.ToString("D") : null;
    }
}
