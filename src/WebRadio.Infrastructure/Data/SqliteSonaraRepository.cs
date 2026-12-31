using System;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Data
{
    public sealed partial class SqliteStationRepository
    {
        public DateTime? GetLastSonaraUpdateUtc()
        {
            using (var db = Open()) return DateTime.TryParse(GetSetting(db, "last_sonara_update"), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var date) ? date : (DateTime?)null;
        }
        public void MarkSonaraUpdate()
        {
            using (var db = Open()) using (var tx = db.BeginTransaction())
            { Setting(db, tx, "last_sonara_update", DateTime.UtcNow.ToString("O")); tx.Commit(); }
        }
        public void SetStreamUrls(string stationId, IReadOnlyList<string> urls)
        {
            if (urls == null || urls.Count < 1 || urls.Count > 6 || urls.Any(u => !StreamUrlValidator.IsValid(u)))
                throw new ArgumentException("Укажите от одного до шести HTTP/HTTPS адресов.");
            using (var db = Open())
            using (var cmd = new SQLiteCommand(@"INSERT INTO station_extensions(station_id,urls)
VALUES(@id,@urls) ON CONFLICT(station_id) DO UPDATE SET urls=excluded.urls;", db))
            {
                Add(cmd, "@id", stationId); Add(cmd, "@urls", JsonConvert.SerializeObject(StreamUrlValidator.Normalize(urls)));
                cmd.ExecuteNonQuery();
            }
        }

        public void RecordHistory(string stationId)
        {
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                using (var cmd = new SQLiteCommand(@"INSERT OR REPLACE INTO play_history VALUES(@id,@now);
DELETE FROM play_history WHERE station_id NOT IN
(SELECT station_id FROM play_history ORDER BY selected_at DESC LIMIT 20);", db, tx))
                { Add(cmd, "@id", stationId); Add(cmd, "@now", DateTime.UtcNow.ToString("O")); cmd.ExecuteNonQuery(); }
                tx.Commit();
            }
        }

        public IReadOnlyList<RadioStation> SearchHistory(string query)
        {
            using (var db = Open())
            {
                var ids = new List<string>();
                using (var cmd = new SQLiteCommand("SELECT station_id FROM play_history ORDER BY selected_at DESC;", db))
                using (var reader = cmd.ExecuteReader()) while (reader.Read()) ids.Add(reader.GetString(0));
                if (ids.Count == 0) return new RadioStation[0];
                var stations = Query(db, (query ?? "").ToUpperInvariant(), StationSection.All, ids).ToDictionary(s => s.Id);
                return ids.Where(stations.ContainsKey).Select(id => stations[id]).ToArray();
            }
        }

        private static void LoadExtensions(SQLiteConnection db, IReadOnlyList<RadioStation> stations)
        {
            if (stations.Count == 0) return;
            var byId = stations.ToDictionary(s => s.Id);
            using (var cmd = new SQLiteCommand("SELECT station_id,urls,codec,bitrate,votes,clicks,countrycode FROM station_extensions" +
                (stations.Count <= 500 ? " WHERE station_id IN (" + string.Join(",", stations.Select((s, i) => "@id" + i)) + ")" : "") + ";", db))
            {
            if (stations.Count <= 500) for (var i = 0; i < stations.Count; i++) Add(cmd, "@id" + i, stations[i].Id);
            using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                if (!byId.TryGetValue(reader.GetString(0), out var s)) continue;
                try { s.StreamUrls = StreamUrlValidator.Normalize(JsonConvert.DeserializeObject<List<string>>(Optional(reader, 1) ?? "[]")); }
                catch (JsonException) { s.StreamUrls = new List<string>(); }
                s.Codec = Optional(reader, 2); s.Bitrate = reader.GetInt32(3);
                s.Votes = reader.IsDBNull(4) ? (long?)null : reader.GetInt64(4);
                s.ClickCount = reader.IsDBNull(5) ? (long?)null : reader.GetInt64(5);
                s.CountryCode = Optional(reader, 6);
            }
        }

            }

        private static void ApplyPendingFavorites(SQLiteConnection db, SQLiteTransaction tx)
        {
            // Resolve web identifiers against catalog UUIDs and older desktop-only IDs.
            using (var cmd = new SQLiteCommand(@"CREATE TEMP TABLE resolved(uuid TEXT PRIMARY KEY,id TEXT);
INSERT INTO resolved
SELECT p.uuid, s.id FROM (SELECT uuid FROM pending_favorites UNION SELECT uuid FROM pending_streams) p
JOIN stations s ON s.station_uuid=p.uuid OR
 (substr(p.uuid,1,7)='custom_' AND s.source='custom' AND s.station_uuid=substr(p.uuid,8)) OR
 (s.station_uuid IS NULL AND s.id=CASE
 WHEN substr(p.uuid,1,7)='custom_' THEN 'custom:'||substr(p.uuid,8) ELSE p.uuid END)
ON CONFLICT(uuid) DO NOTHING;
UPDATE stations SET is_favorite=1 WHERE id IN (SELECT id FROM resolved JOIN pending_favorites USING(uuid));
DELETE FROM pending_favorites WHERE uuid IN (SELECT uuid FROM resolved);
INSERT INTO station_extensions(station_id,urls)
SELECT id,urls FROM resolved JOIN pending_streams USING(uuid) WHERE 1
ON CONFLICT(station_id) DO UPDATE SET urls=excluded.urls;
DELETE FROM pending_streams WHERE uuid IN (SELECT uuid FROM resolved);
DROP TABLE resolved;", db, tx)) cmd.ExecuteNonQuery();
        }

        public IReadOnlyList<string> UnresolvedFavorites()
        {
            var result = new List<string>();
            using (var db = Open())
            using (var cmd = new SQLiteCommand("SELECT uuid FROM pending_favorites;", db))
            using (var reader = cmd.ExecuteReader()) while (reader.Read()) result.Add(reader.GetString(0));
            return result;
        }
        public string ExportSonaraBackup(IEnumerable<RadioStation> stations)
        {
            var json = Newtonsoft.Json.Linq.JObject.Parse(StationTransferService.ExportSonara(stations, UnresolvedFavorites()));
            var overrides = (Newtonsoft.Json.Linq.JArray)json["streamOverrides"];
            using (var db = Open()) using (var cmd = new SQLiteCommand("SELECT uuid,urls FROM pending_streams;", db))
            using (var reader = cmd.ExecuteReader()) while (reader.Read())
            {
                var urls = JArray.Parse(reader.GetString(1));
                if (!urls.Values<string>().Any(StationTransferService.HasCredentials))
                    overrides.Add(new JObject { ["stationuuid"] = reader.GetString(0), ["urls"] = urls });
            }
            var groups = ReadGroups();
            var ids = json["favorites"].Values<string>().ToList();
            var allowed = new HashSet<string>(ids);
            if (groups.TryGetValue("", out var order))
                json["favorites"] = new JArray(order.Where(allowed.Contains).Concat(ids).Distinct());
            json["groups"] = JArray.FromObject(groups.Where(g => g.Key != "").Select(g => new {name=g.Key, ids=g.Value.Where(allowed.Contains)}));
            return json.ToString();
        }

        public TransferImportResult ImportSonara(TransferPreview preview)
        {
            var result = new TransferImportResult { Found = preview.Stations.Count + preview.Rejected, Rejected = preview.Rejected };
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                foreach (var s in preview.Stations)
                {
                    string id = null;
                    using (var find = new SQLiteCommand("SELECT id FROM stations WHERE station_uuid=@uuid OR (substr(@uuid,1,7)='custom_' AND source='custom' AND station_uuid=substr(@uuid,8)) OR (station_uuid IS NULL AND id=CASE WHEN substr(@uuid,1,7)='custom_' THEN 'custom:'||substr(@uuid,8) ELSE @uuid END);", db, tx))
                    { Add(find, "@uuid", s.StationUuid); id = find.ExecuteScalar() as string; }
                    if (id == null)
                    {
                        id = s.Source == "custom" ? "custom:" + s.StationUuid : "rb:" + s.StationUuid;
                        using (var cmd = new SQLiteCommand(@"INSERT INTO stations
(id,station_uuid,name,search_name,country,genre,stream_url,logo_url,favicon,homepage_url,source_note,verified_at_utc,source,is_favorite)
VALUES(@id,@uuid,@name,@search,@country,@genre,@url,@logo,@logo,'','Импорт Sonara',@now,@source,@favorite);", db, tx))
                        {
                            Add(cmd, "@id", id); Add(cmd, "@uuid", s.StationUuid); Add(cmd, "@name", s.Name);
                            Add(cmd, "@search", s.Name.ToUpperInvariant()); Add(cmd, "@country", s.Country ?? "");
                            Add(cmd, "@genre", s.Genre ?? ""); Add(cmd, "@url", s.StreamUrl); Add(cmd, "@logo", s.LogoUrl);
                            Add(cmd, "@now", DateTime.UtcNow.ToString("O")); Add(cmd, "@source", s.Source ?? "radio_browser");
                            cmd.Parameters.AddWithValue("@favorite", s.IsFavorite ? 1 : 0); cmd.ExecuteNonQuery();
                        }
                        SaveExtension(db, tx, id, s, true);
                        result.Added++;
                    }
                    else result.Duplicates++;
                }
                foreach (var uuid in preview.FavoriteUuids)
                using (var cmd = new SQLiteCommand("INSERT OR IGNORE INTO pending_favorites VALUES(@uuid);", db, tx))
                { Add(cmd, "@uuid", uuid); cmd.ExecuteNonQuery(); }
                foreach (var pair in preview.StreamOverrides)
                {
                    using (var cmd = new SQLiteCommand("INSERT OR REPLACE INTO pending_streams VALUES(@uuid,@urls);", db, tx))
                    { Add(cmd, "@uuid", pair.Key); Add(cmd, "@urls", JsonConvert.SerializeObject(pair.Value)); cmd.ExecuteNonQuery(); }
                }
                ApplyPendingFavorites(db, tx);
                var groups = ReadGroups(db);
                foreach (var pair in preview.Groups)
                    groups[pair.Key] = (groups.TryGetValue(pair.Key, out var old) ? old : new List<string>()).Concat(pair.Value).Distinct().ToList();
                Setting(db, tx, "library", JsonConvert.SerializeObject(groups));
                tx.Commit();
            }
            return result;
        }

        private static void SaveExtension(SQLiteConnection db, SQLiteTransaction tx, string id, RadioStation s, bool overrideUrls)
        {
            using (var cmd = new SQLiteCommand(@"INSERT INTO station_extensions(station_id,urls,codec,bitrate,votes,clicks,countrycode)
VALUES(@id,@urls,@codec,@bitrate,@votes,@clicks,@countrycode)
ON CONFLICT(station_id) DO UPDATE SET
urls=CASE WHEN @replace=1 THEN excluded.urls ELSE station_extensions.urls END,
codec=COALESCE(excluded.codec,station_extensions.codec),
bitrate=CASE WHEN excluded.bitrate>0 THEN excluded.bitrate ELSE station_extensions.bitrate END,
votes=COALESCE(excluded.votes,station_extensions.votes),clicks=COALESCE(excluded.clicks,station_extensions.clicks),
countrycode=COALESCE(excluded.countrycode,station_extensions.countrycode);", db, tx))
            {
                Add(cmd, "@id", id); Add(cmd, "@urls", overrideUrls ? JsonConvert.SerializeObject(s.GetStreamUrls()) : "[]");
                Add(cmd, "@codec", s.Codec); cmd.Parameters.AddWithValue("@bitrate", Math.Max(0, s.Bitrate));
                cmd.Parameters.AddWithValue("@votes", (object)s.Votes ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@clicks", (object)s.ClickCount ?? DBNull.Value);
                Add(cmd, "@countrycode", s.CountryCode); cmd.Parameters.AddWithValue("@replace", overrideUrls ? 1 : 0);
                cmd.ExecuteNonQuery();
            }
        }

        public void SaveCatalogMetadata(IReadOnlyList<RadioStation> stations)
        {
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            { foreach (var s in stations) SaveExtension(db, tx, "rb:" + s.StationUuid, s, false); tx.Commit(); }
        }
    }
}
