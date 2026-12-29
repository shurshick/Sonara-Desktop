using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Data
{
    public static partial class StationTransferService
    {
        public static TransferPreview ParseSonara(JToken data)
        {
            var legacy = data as JArray;
            var root = data as JObject;
            var version = root?["version"]?.Type == JTokenType.Integer ? (int?)root["version"] : null;
            if (legacy == null && (root == null || !new[] { 1, 2, 3 }.Contains(version ?? 0) ||
                !(root["favorites"] is JArray) || !(root["customStations"] is JArray) ||
                (version >= 2 && !(root["savedStations"] is JArray)) || (version == 3 && !(root["streamOverrides"] is JArray))))
                throw new InvalidDataException("Неверный формат резервной копии Sonara.");
            var favorites = (legacy ?? (JArray)root["favorites"]).Where(t => t.Type == JTokenType.String)
                .Select(t => ((string)t).Trim()).Where(ValidUuid).Distinct().Take(100000).ToList();
            var preview = new TransferPreview { IsSonara = true, FavoriteUuids = favorites, Stations = new List<RadioStation>() };
            var allowed = new HashSet<string>(favorites);
            preview.Groups[""] = favorites;
            foreach (var group in (root?["groups"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var name = Text(group, "name", 60);
                if (name.Length == 0 || !(group["ids"] is JArray ids)) continue;
                if (!preview.Groups.TryGetValue(name, out var list)) preview.Groups[name] = list = new List<string>();
                preview.Groups[name] = list.Concat(ids.Where(t => t.Type == JTokenType.String).Select(t => (string)t).Where(allowed.Contains)).Distinct().ToList();
            }
            var stations = new Dictionary<string, RadioStation>();
            if (root != null)
            {
                foreach (var item in ((JArray)root["customStations"]).Concat((root["savedStations"] as JArray) ?? new JArray()))
                {
                    var station = ParseSonaraStation(item as JObject);
                    if (station == null) { preview.Rejected++; continue; }
                    station.IsFavorite = allowed.Contains(station.StationUuid);
                    // A saved favorite may be an older snapshot of a custom station.
                    if ((station.Source == "custom" || station.IsFavorite) && !stations.ContainsKey(station.StationUuid))
                        stations[station.StationUuid] = station;
                }
                foreach (var item in ((root["streamOverrides"] as JArray) ?? new JArray()).OfType<JObject>())
                {
                    var uuid = Text(item as JObject, "stationuuid", 128);
                    var urls = StreamUrlValidator.Normalize((item["urls"] as JArray)?.Where(t => t.Type == JTokenType.String).Select(t => (string)t));
                    if (ValidUuid(uuid) && urls.Count > 0 && (allowed.Contains(uuid) || stations.ContainsKey(uuid)))
                    { preview.StreamOverrides[uuid] = urls; if (stations.TryGetValue(uuid, out var s)) s.StreamUrls = urls; }
                }
            }
            preview.Stations = stations.Values.ToArray();
            return preview;
        }

        internal static bool ValidUuid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
        internal static string Text(JObject item, string key, int limit = 512) => item?[key]?.Type == JTokenType.String
            ? ((string)item[key]).Trim().Substring(0, Math.Min(((string)item[key]).Trim().Length, limit)) : "";
        internal static RadioStation ParseSonaraStation(JObject item)
        {
            var uuid = Text(item, "stationuuid", 128);
            var name = Text(item, "name", 256);
            var url = Text(item, "url_resolved", 2049);
            if (!StreamUrlValidator.IsValid(url)) url = Text(item, "url", 2049);
            if (!ValidUuid(uuid) || name.Length == 0 || !StreamUrlValidator.IsValid(url)) return null;
            var urls = StreamUrlValidator.Normalize(new[] { url }.Concat(
                (item["alternate_urls"] as JArray)?.Where(t => t.Type == JTokenType.String).Select(t => (string)t) ?? Enumerable.Empty<string>()));
            var custom = uuid.StartsWith("custom_", StringComparison.Ordinal);
            return new RadioStation { Id = (custom ? "custom:" : "rb:") + uuid, StationUuid = uuid, Name = name,
                StreamUrl = url, StreamUrls = urls, Country = Text(item, "country", 128), CountryCode = Text(item, "countrycode", 8),
                Genre = Text(item, "tags"), Tags = Text(item, "tags"), LogoUrl = StreamUrlValidator.IsValid(Text(item, "favicon", 2049)) ? Text(item, "favicon", 2049) : null,
                Codec = Text(item, "codec", 32), Bitrate = (int)Math.Min(int.MaxValue, Number(item, "bitrate") ?? 0),
                Votes = Number(item, "votes"), ClickCount = Number(item, "clickcount"), Source = custom ? "custom" : "radio_browser" };
        }
        private static long? Number(JObject item, string key) => item?[key]?.Type == JTokenType.Integer &&
            long.TryParse(item[key].ToString(), out var number) && number >= 0 ? number : (long?)null;

        public static string LibraryId(RadioStation s) => s.Source == "custom" ? (s.StationUuid?.StartsWith("custom_", StringComparison.Ordinal) == true ? s.StationUuid : "custom_" + (s.StationUuid ?? s.Id.Replace("custom:", ""))) : (s.StationUuid ?? s.Id);

        public static string ExportSonara(IEnumerable<RadioStation> input, IEnumerable<string> unresolvedFavorites = null)
        {
            var stations = input.Where(s => s.Source == "custom" || s.IsFavorite).Where(s => s.GetStreamUrls().Count > 0 && !HasCredentials(s.StreamUrl) && !s.GetStreamUrls().Any(HasCredentials)).ToArray();
            Func<RadioStation, string> uuid = LibraryId;
            Func<RadioStation, object> row = s => new { stationuuid = uuid(s), name = s.Name,
                url_resolved = s.GetStreamUrls()[0], alternate_urls = s.GetStreamUrls().Skip(1), favicon = HasCredentials(s.LogoUrl) ? "" : s.LogoUrl ?? "",
                country = s.Country ?? "", countrycode = s.CountryCode ?? "", tags = s.Tags ?? s.Genre ?? "",
                codec = s.Codec ?? "", bitrate = s.Bitrate, votes = s.Votes, clickcount = s.ClickCount };
            return JsonConvert.SerializeObject(new { version = 3,
                favorites = stations.Where(s => s.IsFavorite).Select(uuid).Concat(unresolvedFavorites ?? Enumerable.Empty<string>()).Distinct(),
                customStations = stations.Where(s => s.Source == "custom").Select(row),
                savedStations = stations.Where(s => s.IsFavorite).Select(row),
                streamOverrides = stations.Select(s => new { stationuuid = uuid(s), urls = s.GetStreamUrls() }) }, Formatting.Indented);
        }
    }
}
