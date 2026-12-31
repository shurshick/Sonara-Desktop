using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using WebRadio.Core.Models;

namespace WebRadio.Infrastructure.Data
{
    public sealed class CatalogPage : List<RadioStation>
    {
        public int Total { get; }
        public int Offset { get; }
        public CatalogPage(IEnumerable<RadioStation> rows, int total, int offset) : base(rows) { Total = total; Offset = offset; }
    }

    [SQLiteFunction(Name = "radio_match", Arguments = 3, FuncType = FunctionType.Scalar)]
    public sealed class CatalogTextMatch : SQLiteFunction
    {
        public override object Invoke(object[] args)
        {
            var value = Convert.ToString(args[0]); var filter = Convert.ToString(args[1]);
            if (filter.Length == 0) return 1;
            if (Convert.ToInt32(args[2]) == 2) return value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
            return (Convert.ToInt32(args[2]) == 1 ? value.Split(',').Any(t => string.Equals(t.Trim(), filter, StringComparison.OrdinalIgnoreCase)) :
                string.Equals(value, filter, StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
        }
    }

    public sealed partial class SqliteStationRepository
    {
        static SqliteStationRepository() { SQLiteFunction.RegisterFunction(typeof(CatalogTextMatch)); }

        public RadioStation FindStation(string id)
        {
            using (var db = Open()) return Query(db, null, StationSection.All, new[] { id }).FirstOrDefault();
        }
        public int CountStations()
        {
            using (var db = Open()) using (var cmd = new SQLiteCommand("SELECT COUNT(*) FROM stations;", db)) return Convert.ToInt32(cmd.ExecuteScalar());
        }

        public CatalogPage Browse(string text, StationSection section, string country, string genre, int bitrate, int sort, int offset, int size = 300, string selectedId = null)
        {
            size = Math.Max(1, Math.Min(300, size)); offset = Math.Max(0, offset);
            // Keep unfiltered paging on the catalog index. Join metadata only when it is used.
            var term = (text ?? "").Trim().ToUpperInvariant();
            country = (country ?? "").Trim();
            genre = (genre ?? "").Trim();
            var history = section == StationSection.History;
            var ranked = !history && (sort == 1 || sort == 2);
            var metadata = country.Length > 0 || bitrate > 0;
            var source = " FROM stations s" + (history ? " JOIN play_history h ON h.station_id=s.id" : "");
            const string extensions = " LEFT JOIN station_extensions e ON e.station_id=s.id";
            var conditions = new List<string>();
            if (section == StationSection.Favorites) conditions.Add("s.is_favorite=1");
            if (section == StationSection.Custom) conditions.Add("s.source='custom'");
            if (term.Length > 0) conditions.Add("(instr(s.search_name,@term)>0 OR radio_match(COALESCE(NULLIF(s.tags,''),s.genre),@term,2)=1)");
            if (country.Length > 0) conditions.Add("(radio_match(s.country,@country,0)=1 OR radio_match(e.countrycode,@country,0)=1)");
            if (genre.Length > 0) conditions.Add("radio_match(COALESCE(NULLIF(s.tags,''),s.genre,''),@genre,1)=1");
            if (bitrate > 0) conditions.Add("e.bitrate>=@bitrate");
            var where = conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);
            var countFrom = source + (metadata ? extensions : "") + where;
            var from = source + (metadata || ranked ? extensions : "") + where;
            using (var db = Open())
            using (var tx = db.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
            using (var cmd = new SQLiteCommand("SELECT COUNT(*)" + countFrom, db, tx))
            {
                if (term.Length > 0) Add(cmd, "@term", term);
                if (country.Length > 0) Add(cmd, "@country", country);
                if (genre.Length > 0) Add(cmd, "@genre", genre);
                if (bitrate > 0) cmd.Parameters.AddWithValue("@bitrate", bitrate);
                var total = Convert.ToInt32(cmd.ExecuteScalar());
                offset = total == 0 ? 0 : Math.Min(offset, ((total - 1) / size) * size);
                var order = section == StationSection.History ? "h.selected_at DESC,s.id" :
                    (sort == 1 ? "e.votes DESC," : sort == 2 ? "e.clicks DESC," : "") + "CASE s.source WHEN 'builtin' THEN 0 ELSE 1 END,s.country,s.name,s.id";
                if (!string.IsNullOrEmpty(selectedId))
                {
                    cmd.CommandText = "SELECT position FROM (SELECT s.id,ROW_NUMBER() OVER (ORDER BY " + order + ")-1 AS position" + from + ") WHERE id=@selected;";
                    Add(cmd, "@selected", selectedId);
                    var position = cmd.ExecuteScalar();
                    if (position != null && position != DBNull.Value) offset = (Convert.ToInt32(position) / size) * size;
                }
                cmd.CommandText = "SELECT s.id" + from + " ORDER BY " + order + " LIMIT @size OFFSET @offset;";
                cmd.Parameters.AddWithValue("@size", size); cmd.Parameters.AddWithValue("@offset", offset);
                var ids = new List<string>();
                using (var reader = cmd.ExecuteReader()) while (reader.Read()) ids.Add(reader.GetString(0));
                // Keep the ranked/history ordering when hydrating only this page.
                var rows = ids.Count == 0 ? new Dictionary<string, RadioStation>() : Query(db, null, StationSection.All, ids).ToDictionary(s => s.Id);
                tx.Commit();
                return new CatalogPage(ids.Select(id => rows[id]), total, offset);
            }
        }

        public IReadOnlyList<string>[] ReadFilterChoices()
        {
            var countries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var genres = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var db = Open())
            using (var cmd = new SQLiteCommand("SELECT DISTINCT country,COALESCE(NULLIF(tags,''),genre,'') FROM stations;", db))
            using (var reader = cmd.ExecuteReader())
                while (reader.Read())
                {
                    countries.Add(reader.GetString(0));
                    foreach (var genre in reader.GetString(1).Split(',')) genres.Add(genre.Trim());
                }
            return new IReadOnlyList<string>[] { countries.ToArray(), genres.ToArray() };
        }
    }
}
