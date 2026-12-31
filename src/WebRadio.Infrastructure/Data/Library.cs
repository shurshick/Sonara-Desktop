using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Newtonsoft.Json;
using WebRadio.Core.Models;

namespace WebRadio.Infrastructure.Data
{
    public sealed partial class SqliteStationRepository
    {
        private static Dictionary<string,List<string>> ReadGroups(SQLiteConnection db) =>
            JsonConvert.DeserializeObject<Dictionary<string,List<string>>>(GetSetting(db,"library") ?? "{}")
            ?? new Dictionary<string,List<string>>();

        public Dictionary<string,List<string>> ReadGroups()
        {
            using (var db = Open()) return ReadGroups(db);
        }

        public void SaveGroups(Dictionary<string,List<string>> groups)
        {
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                Setting(db,tx,"library",JsonConvert.SerializeObject(groups));
                tx.Commit();
            }
        }

        public string PreferredStream(string id)
        {
            using (var db = Open()) return GetSetting(db, "stream:" + id);
        }

        public void RememberStream(string id, string url)
        {
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                Setting(db, tx, "stream:" + id, url ?? "");
                tx.Commit();
            }
        }

        public int CountDuplicates(TransferPreview preview)
        {
            var addresses = new Dictionary<string,string>();
            var uuids = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            using (var db = Open()) MatchImport(db, null, preview.Stations, addresses, uuids);
            return preview.Stations.Count(s => (s.StationUuid != null && uuids.ContainsKey(s.StationUuid)) ||
                (!preview.IsSonara && addresses.ContainsKey(NormalizeStreamUrl(s.StreamUrl))));
        }

        // Retain matching keys only, even when the local catalog contains tens of thousands of rows.
        private static void MatchImport(SQLiteConnection db, SQLiteTransaction tx, IReadOnlyList<RadioStation> stations,
            Dictionary<string,string> addresses, Dictionary<string,string> uuids)
        {
            if (stations.Count == 0) return;
            var urls = new HashSet<string>(stations.Select(s => NormalizeStreamUrl(s.StreamUrl)));
            var ids = new HashSet<string>(stations.Select(s => s.StationUuid), StringComparer.OrdinalIgnoreCase);
            using (var scan = new SQLiteCommand(@"SELECT s.id,s.stream_url,s.station_uuid,s.resolved_url,e.urls
FROM stations s LEFT JOIN station_extensions e ON e.station_id=s.id ORDER BY s.is_favorite DESC,s.id", db, tx))
            using (var rows = scan.ExecuteReader())
                while (rows.Read())
                {
                    var id = rows.GetString(0);
                    var uuid = Optional(rows,2) ?? (id.StartsWith("custom:",StringComparison.Ordinal) ? "custom_"+id.Substring(7) : id);
                    if (ids.Contains(uuid)) uuids[uuid] = id;
                    if (id.StartsWith("custom:", StringComparison.Ordinal) && ids.Contains("custom_" + uuid))
                        uuids["custom_" + uuid] = id;
                    void Match(string value)
                    {
                        if (string.IsNullOrEmpty(value)) return;
                        var key = NormalizeStreamUrl(value);
                        if (urls.Contains(key) && !addresses.ContainsKey(key)) addresses[key] = id;
                    }
                    Match(rows.GetString(1));
                    Match(Optional(rows,3));
                    var extra = Optional(rows,4);
                    if (!string.IsNullOrEmpty(extra) && extra != "[]")
                        foreach (var url in JsonConvert.DeserializeObject<string[]>(extra) ?? Array.Empty<string>()) Match(url);
                }
        }

        public void Listen(RadioStation station, double seconds, bool start)
        {
            using (var db = Open())
            using (var cmd = new SQLiteCommand(@"INSERT INTO listening(id,name,seconds,starts) VALUES(@id,@name,@seconds,@starts)
ON CONFLICT(id) DO UPDATE SET seconds=seconds+excluded.seconds, starts=starts+excluded.starts,name=excluded.name",db))
            {
                Add(cmd,"@id",station.Id); Add(cmd,"@name",station.Name);
                cmd.Parameters.AddWithValue("@seconds",seconds);
                cmd.Parameters.AddWithValue("@starts",start ? 1 : 0);
                cmd.ExecuteNonQuery();
            }
        }

        public string Statistics(bool reset = false)
        {
            using (var db = Open())
            using (var cmd = new SQLiteCommand("DELETE FROM listening",db))
            {
                if (reset) cmd.ExecuteNonQuery();
                cmd.CommandText = @"SELECT l.name,l.seconds,l.starts,s.is_favorite FROM listening l
LEFT JOIN stations s ON s.id=l.id ORDER BY l.seconds DESC";
                double total=0, favorites=0;
                var lines = new List<string>();
                using (var rows = cmd.ExecuteReader())
                    while (rows.Read())
                    {
                        var seconds = rows.GetDouble(1);
                        total += seconds;
                        if (Convert.ToString(rows[3]) == "1") favorites += seconds;
                        lines.Add($"{Duration(seconds)}   ·   запусков {rows[2]}   ·   {rows[0]}");
                    }
                return $"Всего {Duration(total)}   ·   В избранном {Duration(favorites)}\n\n" + string.Join(Environment.NewLine,lines);
            }
        }
        private static string Duration(double value) => $"{(int)value/3600} ч {(int)value/60%60} мин {(int)value%60} с";
    }
}
