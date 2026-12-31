using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Data
{
    public sealed partial class SqliteStationRepository : IStationRepository, ISonaraRepository
    {
        private readonly string _path;
        private readonly ILogger<SqliteStationRepository> _logger;
        public SqliteStationRepository(string path, ILogger<SqliteStationRepository> logger)
        {
            _path = path ?? throw new ArgumentNullException(nameof(path));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }
        public string LastRecoveryBackupPath { get; private set; }

        public IReadOnlyList<RadioStation> InitializeAndLoad(string catalogPath) => InitializeCatalog(catalogPath, null);

        public void InitializeForBrowsing(string catalogPath) { InitializeCatalog(catalogPath, 0); }

        private IReadOnlyList<RadioStation> InitializeCatalog(string catalogPath, int? limit)
        {
            if (!File.Exists(catalogPath)) throw new FileNotFoundException("Не найден стартовый каталог.", catalogPath);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            try { return InitializeCore(catalogPath, limit); }
            catch (SQLiteException ex) when (ex.ResultCode == SQLiteErrorCode.Corrupt || ex.ResultCode == SQLiteErrorCode.NotADb)
            {
                _logger.LogError(ex, "База повреждена; восстановление из стартового каталога");
                Recover();
                return InitializeCore(catalogPath, limit);
            }
        }

        private IReadOnlyList<RadioStation> InitializeCore(string catalogPath, int? limit)
        {
            using (var db = Open())
            {
                Migrate(db);
                using (var count = new SQLiteCommand("SELECT COUNT(*) FROM stations;", db))
                    if ((long)count.ExecuteScalar() == 0) Seed(db, catalogPath);
                return Query(db, null, StationSection.All, null, limit);
            }
        }

        public IReadOnlyList<RadioStation> Search(string query)
        {
            return Search(query, StationSection.All);
        }

        public IReadOnlyList<RadioStation> Search(string query, StationSection section)
        {
            using (var db = Open()) return section == StationSection.History ? SearchHistory(query) : Query(db, (query ?? "").Trim().ToUpperInvariant(), section);
        }

        public void SetFavorite(string stationId, bool favorite)
        {
            if (string.IsNullOrWhiteSpace(stationId)) throw new ArgumentException("Не указан ID станции.", nameof(stationId));
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            using (var command = new SQLiteCommand("UPDATE stations SET is_favorite=@favorite WHERE id=@id;", db, tx))
            {
                command.Parameters.AddWithValue("@favorite", favorite ? 1 : 0);
                Add(command, "@id", stationId);
                if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Станция не найдена.");
                if (!favorite) RemoveMembership(db, tx, stationId);
                tx.Commit();
            }
        }

        public RadioStation AddCustomStation(StationDraft draft)
        {
            var error = StationDraftValidator.Validate(draft);
            if (error != null) throw new ArgumentException(error, nameof(draft));
            var id = "custom:" + Guid.NewGuid().ToString("D");
            var now = DateTime.UtcNow;
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                using (var command = new SQLiteCommand(@"INSERT INTO stations
(id,name,search_name,country,genre,stream_url,logo_url,favicon,homepage_url,source_note,verified_at_utc,source,last_updated,is_favorite)
VALUES(@id,@name,@search,@country,@genre,@url,@logo,@logo,'','',@verified,'custom',@updated,@favorite);", db, tx))
            {
                    AddCustomParameters(command, id, draft, now);
                    command.Parameters.AddWithValue("@favorite", draft.AddToFavorites ? 1 : 0);
                    command.ExecuteNonQuery();
                }
                var station = CustomStation(id, draft, now, draft.AddToFavorites);
                SaveExtension(db, tx, id, station, true);
                tx.Commit();
                return station;
            }
        }

        public RadioStation UpdateCustomStation(string stationId, StationDraft draft)
        {
            var error = StationDraftValidator.Validate(draft);
            if (error != null) throw new ArgumentException(error, nameof(draft));
            if (string.IsNullOrWhiteSpace(stationId)) throw new ArgumentException("Не указан ID станции.", nameof(stationId));
            var now = DateTime.UtcNow;
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                bool favorite;
                using (var check = new SQLiteCommand("SELECT is_favorite FROM stations WHERE id=@id AND source='custom';", db, tx))
                {
                    Add(check, "@id", stationId);
                    var found = check.ExecuteScalar();
                    if (found == null) throw new InvalidOperationException("Редактировать можно только свои станции.");
                    favorite = Convert.ToInt32(found, CultureInfo.InvariantCulture) != 0;
                }
                using (var command = new SQLiteCommand(@"UPDATE stations SET
name=@name,search_name=@search,country=@country,genre=@genre,stream_url=@url,
resolved_url=NULL,logo_url=@logo,favicon=@logo,last_updated=@updated
WHERE id=@id AND source='custom';", db, tx))
                {
                    AddCustomParameters(command, stationId, draft, now);
                    command.ExecuteNonQuery();
                }
                var station = CustomStation(stationId, draft, now, favorite);
                SaveExtension(db, tx, stationId, station, true);
                Setting(db, tx, "stream:" + stationId, "");
                tx.Commit();
                return station;
            }
        }

        private static void RemoveMembership(SQLiteConnection db, SQLiteTransaction tx, string id)
        {
            var groups = ReadGroups(db);
            if (groups.Count == 0) return;
            using (var cmd = new SQLiteCommand("SELECT station_uuid,source FROM stations WHERE id=@id", db, tx))
            {
                Add(cmd, "@id", id);
                string key;
                using (var row = cmd.ExecuteReader())
                {
                    if (!row.Read()) return;
                    key = StationTransferService.LibraryId(new RadioStation { Id=id, StationUuid=Optional(row,0), Source=row.GetString(1) });
                }
                foreach (var list in groups.Values) list.RemoveAll(value => value == key);
                Setting(db, tx, "library", JsonConvert.SerializeObject(groups));
            }
        }

        public void DeleteCustomStation(string stationId)
        {
            if (string.IsNullOrWhiteSpace(stationId)) throw new ArgumentException("Не указан ID станции.", nameof(stationId));
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                RemoveMembership(db, tx, stationId);
                using (var cleanup = new SQLiteCommand(@"DELETE FROM station_extensions WHERE station_id=@id;
DELETE FROM play_history WHERE station_id=@id;", db, tx))
                {
                    Add(cleanup, "@id", stationId);
                    cleanup.ExecuteNonQuery();
                }
                using (var command = new SQLiteCommand("DELETE FROM settings WHERE key=@key", db, tx))
                {
                    Add(command, "@key", "stream:" + stationId);
                    command.ExecuteNonQuery();
                }
                using (var command = new SQLiteCommand("DELETE FROM stations WHERE id=@id AND source='custom';", db, tx))
                {
                    Add(command, "@id", stationId);
                    if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Удалить можно только свою станцию.");
                }
                using (var command = new SQLiteCommand(
                    "UPDATE settings SET value='' WHERE key='last_station_id' AND value=@id;", db, tx))
                {
                    Add(command, "@id", stationId);
                    command.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        public CatalogUpdateResult UpsertRadioBrowserStations(IReadOnlyList<RadioStation> stations, int skipped, DateTime updatedAtUtc)
        {
            if (stations == null) throw new ArgumentNullException(nameof(stations));
            var result = new CatalogUpdateResult { Skipped = skipped, UpdatedAtUtc = updatedAtUtc };
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                foreach (var s in stations)
                {
                    if (string.IsNullOrWhiteSpace(s.StationUuid) || string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.StreamUrl))
                    { result.Skipped++; continue; }
                    var id = "rb:" + s.StationUuid;
                    using (var ownership = new SQLiteCommand("SELECT source FROM stations WHERE station_uuid=@uuid;", db, tx))
                    {
                        Add(ownership, "@uuid", s.StationUuid);
                        var owner = ownership.ExecuteScalar() as string;
                        if (owner != null && owner != "radio_browser") { result.Skipped++; continue; }
                    }
                    using (var check = new SQLiteCommand("SELECT COUNT(*) FROM stations WHERE id=@id;", db, tx))
                    {
                        check.Parameters.AddWithValue("@id", id);
                        if ((long)check.ExecuteScalar() == 0) result.Added++; else result.Updated++;
                    }
                    using (var cmd = new SQLiteCommand(@"INSERT OR REPLACE INTO stations
(id,station_uuid,name,search_name,country,genre,stream_url,resolved_url,language,tags,
 logo_url,favicon,homepage_url,source_note,verified_at_utc,source,last_updated,is_favorite)
VALUES (@id,@uuid,@name,@search,@country,@genre,@url,@resolved,@language,@tags,
 @favicon,@favicon,@homepage,@note,@verified,'radio_browser',@updated,
 COALESCE((SELECT is_favorite FROM stations WHERE id=@id),0));", db, tx))
                    {
                        Add(cmd, "@id", id); Add(cmd, "@uuid", s.StationUuid); Add(cmd, "@name", s.Name);
                        Add(cmd, "@search", s.Name.ToUpperInvariant()); Add(cmd, "@country", s.Country ?? "");
                        Add(cmd, "@genre", s.Genre ?? ""); Add(cmd, "@url", s.StreamUrl);
                        Add(cmd, "@resolved", s.ResolvedUrl); Add(cmd, "@language", s.Language);
                        Add(cmd, "@tags", s.Tags); Add(cmd, "@favicon", s.LogoUrl);
                        Add(cmd, "@homepage", s.HomepageUrl ?? ""); Add(cmd, "@note", s.SourceNote ?? "");
                        Add(cmd, "@verified", s.VerifiedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                        Add(cmd, "@updated", updatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                        cmd.ExecuteNonQuery();
                    }
                    SaveExtension(db, tx, id, s, false);
                }
                ApplyPendingFavorites(db, tx);
                Setting(db, tx, "last_catalog_update_utc", updatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                tx.Commit();
            }
            return result;
        }

        public DateTime? GetLastCatalogUpdateUtc()
        {
            using (var db = Open())
                return DateTime.TryParse(GetSetting(db, "last_catalog_update_utc"), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var value) ? value : (DateTime?)null;
        }

        public CatalogUpdateResult UpsertWebRadioStations(IReadOnlyList<RadioStation> stations, int skipped, DateTime updatedAtUtc)
        {
            if (stations == null) throw new ArgumentNullException(nameof(stations));
            var result = new CatalogUpdateResult { Skipped = skipped, UpdatedAtUtc = updatedAtUtc };
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                foreach (var station in stations)
                {
                    if (string.IsNullOrWhiteSpace(station.Id) || string.IsNullOrWhiteSpace(station.Name) ||
                        string.IsNullOrWhiteSpace(station.StreamUrl)) { result.Skipped++; continue; }
                    string existingSource;
                    using (var check = new SQLiteCommand("SELECT source FROM stations WHERE id=@id;", db, tx))
                    {
                        Add(check, "@id", station.Id);
                        existingSource = check.ExecuteScalar() as string;
                    }
                    if (existingSource != null && existingSource != "builtin" && existingSource != "web_radio")
                    { result.Skipped++; continue; }
                    if (existingSource == null) result.Added++; else result.Updated++;
                    using (var cmd = new SQLiteCommand(@"INSERT OR REPLACE INTO stations
(id,station_uuid,name,search_name,country,genre,stream_url,resolved_url,language,tags,
 logo_url,favicon,homepage_url,source_note,verified_at_utc,source,last_updated,is_favorite)
VALUES(@id,NULL,@name,@search,@country,@genre,@url,NULL,NULL,NULL,
 @favicon,@favicon,'','Web Radio catalog',@verified,@source,@updated,
 COALESCE((SELECT is_favorite FROM stations WHERE id=@id),0));", db, tx))
                    {
                        Add(cmd, "@id", station.Id); Add(cmd, "@name", station.Name);
                        Add(cmd, "@search", station.Name.ToUpperInvariant()); Add(cmd, "@country", station.Country ?? "");
                        Add(cmd, "@genre", station.Genre ?? ""); Add(cmd, "@url", station.StreamUrl);
                        Add(cmd, "@favicon", station.LogoUrl); Add(cmd, "@source", existingSource ?? station.Source ?? "web_radio");
                        Add(cmd, "@verified", station.VerifiedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                        Add(cmd, "@updated", updatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                        cmd.ExecuteNonQuery();
                    }
                }
                ApplyPendingFavorites(db, tx);
                Setting(db, tx, "last_web_catalog_update_utc", updatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                tx.Commit();
            }
            return result;
        }

        public DateTime? GetLastWebRadioUpdateUtc()
        {
            using (var db = Open())
                return DateTime.TryParse(GetSetting(db, "last_web_catalog_update_utc"), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var value) ? value : (DateTime?)null;
        }

        public string CreateImportBackup()
        {
            var path = _path + ".pre-import-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + ".db";
            using (var db = Open())
            using (var backup = new SQLiteConnection(new SQLiteConnectionStringBuilder { DataSource = path }.ConnectionString))
            {
                backup.Open();
                db.BackupDatabase(backup, "main", "main", -1, null, 0);
            }
            return path;
        }

        public TransferImportResult ImportStations(IReadOnlyList<RadioStation> stations, int rejected) => ImportStations(stations,rejected,null);

        public TransferImportResult ImportStations(IReadOnlyList<RadioStation> stations, int rejected, string playlistGroup)
        {
            if (stations == null || stations.Count > 2000) throw new ArgumentException("Слишком много станций.");
            var result = new TransferImportResult { Found = stations.Count + rejected, Rejected = rejected };
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                var members = new List<string>();
                var addresses = new Dictionary<string, string>();
                var uuids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                MatchImport(db, tx, stations, addresses, uuids);
                foreach (var station in stations)
                {
                    var draft = new StationDraft { Name = station.Name, StreamUrl = station.StreamUrl,
                        Country = station.Country, Genre = station.Genre, LogoUrl = station.LogoUrl };
                    if (StationDraftValidator.Validate(draft) != null) { result.Rejected++; continue; }
                    var normalized = NormalizeStreamUrl(station.StreamUrl);
                    if (!addresses.TryGetValue(normalized, out var existingId) && station.StationUuid != null)
                        uuids.TryGetValue(station.StationUuid, out existingId);
                    if (existingId != null)
                    {
                        members.Add(existingId);
                        if (station.IsFavorite)
                        using (var favorite = new SQLiteCommand("UPDATE stations SET is_favorite=1 WHERE id=@id;", db, tx))
                        { Add(favorite, "@id", existingId); favorite.ExecuteNonQuery(); }
                        result.Duplicates++;
                        continue;
                    }
                    var id = "custom:" + Guid.NewGuid().ToString("D");
                    using (var cmd = new SQLiteCommand(@"INSERT INTO stations
(id,station_uuid,name,search_name,country,genre,stream_url,logo_url,favicon,homepage_url,source_note,verified_at_utc,source,last_updated,is_favorite)
VALUES(@id,@uuid,@name,@search,@country,@genre,@url,@logo,@logo,'','Импорт',@now,'custom',@now,@favorite);", db, tx))
                    {
                        Add(cmd, "@id", id); Add(cmd, "@uuid", station.StationUuid);
                        Add(cmd, "@name", station.Name.Trim()); Add(cmd, "@search", station.Name.Trim().ToUpperInvariant());
                        Add(cmd, "@country", station.Country ?? ""); Add(cmd, "@genre", station.Genre ?? "");
                        Add(cmd, "@url", station.StreamUrl); Add(cmd, "@logo", station.LogoUrl);
                        Add(cmd, "@now", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                        cmd.Parameters.AddWithValue("@favorite", station.IsFavorite ? 1 : 0);
                        cmd.ExecuteNonQuery();
                    }
                    members.Add(id);
                    addresses[normalized] = id;
                    if (station.StationUuid != null) uuids[station.StationUuid] = id;
                    result.Added++;
                }
                if (playlistGroup != null)
                {
                    var library = ReadGroups(db);
                    var keys = new List<string>();
                    using (var lookup = new SQLiteCommand("SELECT station_uuid,source FROM stations WHERE id=@id",db,tx))
                    {
                        foreach (var id in members.Distinct())
                        {
                            lookup.Parameters.Clear(); Add(lookup,"@id",id);
                            using (var row = lookup.ExecuteReader())
                                if (row.Read()) keys.Add(StationTransferService.LibraryId(new RadioStation { Id=id, StationUuid=Optional(row,0), Source=row.GetString(1) }));
                        }
                    }
                    library[playlistGroup] = (library.TryGetValue(playlistGroup,out var old) ? old : new List<string>()).Concat(keys).Distinct().ToList();
                    Setting(db,tx,"library",JsonConvert.SerializeObject(library));
                }
                tx.Commit();
            }
            return result;
        }

        public static string NormalizeStreamUrl(string value)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return value?.Trim() ?? "";
            var builder = new UriBuilder(uri) { Host = uri.Host.ToLowerInvariant() };
            if ((uri.Scheme == "http" && uri.Port == 80) || (uri.Scheme == "https" && uri.Port == 443)) builder.Port = -1;
            return builder.Uri.AbsoluteUri.TrimEnd('/');
        }

        public UserPreferences LoadPreferences()
        {
            using (var db = Open())
            {
                var value = new UserPreferences { LastStationId = GetSetting(db, "last_station_id") };
                if (int.TryParse(GetSetting(db, "volume"), out var volume))
                    value.Volume = Math.Max(0, Math.Min(100, volume));
                value.CloseToTray = ReadBool(db, "close_to_tray", true);
                value.AutoReconnect = ReadBool(db, "auto_reconnect", true);
                value.AutoNext = ReadBool(db, "auto_next", true);
                value.LightTheme = ReadBool(db, "light_theme", false);
                value.UpdateRadioBrowser = ReadBool(db, "update_radio_browser", true);
                value.RememberWindowPlacement = ReadBool(db, "remember_window_placement", true);
                value.WindowLeft = ReadDouble(db, "window_left", double.NaN);
                value.WindowTop = ReadDouble(db, "window_top", double.NaN);
                value.WindowWidth = ReadDouble(db, "window_width", 1120);
                value.WindowHeight = ReadDouble(db, "window_height", 720);
                value.WindowMaximized = ReadBool(db, "window_maximized", false);
                if (int.TryParse(GetSetting(db, "selected_section"), out var section) && section >= 0 && section <= 3)
                    value.SelectedSection = (StationSection)section;
                return value;
            }
        }

        public void SavePreferences(UserPreferences preferences)
        {
            if (preferences == null) throw new ArgumentNullException(nameof(preferences));
            using (var db = Open())
            using (var tx = db.BeginTransaction())
            {
                Setting(db, tx, "last_station_id", preferences.LastStationId ?? "");
                Setting(db, tx, "volume", Math.Max(0, Math.Min(100, preferences.Volume)).ToString(CultureInfo.InvariantCulture));
                Setting(db, tx, "close_to_tray", preferences.CloseToTray ? "1" : "0");
                Setting(db, tx, "auto_reconnect", preferences.AutoReconnect ? "1" : "0");
                Setting(db, tx, "auto_next", preferences.AutoNext ? "1" : "0");
                Setting(db, tx, "light_theme", preferences.LightTheme ? "1" : "0");
                Setting(db, tx, "update_radio_browser", preferences.UpdateRadioBrowser ? "1" : "0");
                Setting(db, tx, "remember_window_placement", preferences.RememberWindowPlacement ? "1" : "0");
                Setting(db, tx, "window_left", preferences.WindowLeft.ToString("R", CultureInfo.InvariantCulture));
                Setting(db, tx, "window_top", preferences.WindowTop.ToString("R", CultureInfo.InvariantCulture));
                Setting(db, tx, "window_width", preferences.WindowWidth.ToString("R", CultureInfo.InvariantCulture));
                Setting(db, tx, "window_height", preferences.WindowHeight.ToString("R", CultureInfo.InvariantCulture));
                Setting(db, tx, "window_maximized", preferences.WindowMaximized ? "1" : "0");
                Setting(db, tx, "selected_section", ((int)preferences.SelectedSection).ToString(CultureInfo.InvariantCulture));
                tx.Commit();
            }
        }

        private static bool ReadBool(SQLiteConnection db, string key, bool fallback)
        {
            var raw = GetSetting(db, key);
            return raw == "1" ? true : raw == "0" ? false : fallback;
        }

        private static double ReadDouble(SQLiteConnection db, string key, double fallback)
        {
            return double.TryParse(GetSetting(db, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && !double.IsInfinity(value) ? value : fallback;
        }

        private SQLiteConnection Open()
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = _path, ForeignKeys = true,
                JournalMode = SQLiteJournalModeEnum.Wal, SyncMode = SynchronizationModes.Normal };
            var db = new SQLiteConnection(builder.ConnectionString);
            db.Open();
            return db;
        }

        private void Migrate(SQLiteConnection db)
        {
            using (var check = new SQLiteCommand("PRAGMA user_version;", db))
            {
                var version = Convert.ToInt32(check.ExecuteScalar());
                if (version > 4) throw new InvalidDataException("База данных создана более новой версией Sonara. Обновите приложение.");
                if (version > 0 && version < 4) CreateImportBackup();
            }
            using (var tx = db.BeginTransaction())
            {
                using (var cmd = new SQLiteCommand(@"CREATE TABLE IF NOT EXISTS stations (
id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, country TEXT NOT NULL, genre TEXT NOT NULL,
stream_url TEXT NOT NULL, logo_url TEXT, homepage_url TEXT NOT NULL, source_note TEXT NOT NULL,
verified_at_utc TEXT NOT NULL);", db, tx)) cmd.ExecuteNonQuery();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = new SQLiteCommand("PRAGMA table_info(stations);", db, tx))
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read()) columns.Add(reader.GetString(1));
                Column(db, tx, columns, "station_uuid", "TEXT");
                Column(db, tx, columns, "resolved_url", "TEXT");
                Column(db, tx, columns, "favicon", "TEXT");
                Column(db, tx, columns, "language", "TEXT");
                Column(db, tx, columns, "tags", "TEXT");
                Column(db, tx, columns, "source", "TEXT NOT NULL DEFAULT 'builtin'");
                Column(db, tx, columns, "last_updated", "TEXT");
                Column(db, tx, columns, "is_favorite", "INTEGER NOT NULL DEFAULT 0");
                Column(db, tx, columns, "search_name", "TEXT NOT NULL DEFAULT ''");
                using (var cmd = new SQLiteCommand(@"CREATE UNIQUE INDEX IF NOT EXISTS ux_stations_uuid ON stations(station_uuid);
CREATE INDEX IF NOT EXISTS ix_stations_browse ON stations(CASE source WHEN 'builtin' THEN 0 ELSE 1 END,country,name,id);
CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL);
UPDATE stations SET source='radio_browser' WHERE source='radio-browser';
UPDATE stations SET source='custom' WHERE source='user';
CREATE TABLE IF NOT EXISTS station_extensions (station_id TEXT PRIMARY KEY, urls TEXT, codec TEXT, bitrate INTEGER NOT NULL DEFAULT 0, votes INTEGER, clicks INTEGER, countrycode TEXT);
CREATE TABLE IF NOT EXISTS play_history (station_id TEXT PRIMARY KEY, selected_at TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS listening (id TEXT PRIMARY KEY, name TEXT, seconds REAL DEFAULT 0, starts INTEGER DEFAULT 0);
CREATE TABLE IF NOT EXISTS pending_favorites (uuid TEXT PRIMARY KEY);
CREATE TABLE IF NOT EXISTS pending_streams (uuid TEXT PRIMARY KEY, urls TEXT NOT NULL);
PRAGMA user_version=4;", db, tx)) cmd.ExecuteNonQuery();
                var missing = new List<KeyValuePair<string, string>>();
                using (var cmd = new SQLiteCommand("SELECT id,name FROM stations WHERE search_name='';", db, tx))
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read()) missing.Add(new KeyValuePair<string, string>(reader.GetString(0), reader.GetString(1)));
                foreach (var item in missing)
                using (var cmd = new SQLiteCommand("UPDATE stations SET search_name=@name WHERE id=@id;", db, tx))
                {
                    Add(cmd, "@name", item.Value.ToUpperInvariant()); Add(cmd, "@id", item.Key);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        private static void Column(SQLiteConnection db, SQLiteTransaction tx, HashSet<string> columns, string name, string definition)
        {
            if (columns.Contains(name)) return;
            using (var cmd = new SQLiteCommand("ALTER TABLE stations ADD COLUMN " + name + " " + definition + ";", db, tx))
                cmd.ExecuteNonQuery();
        }

        private static void Seed(SQLiteConnection db, string path)
        {
            var stations = JsonConvert.DeserializeObject<List<RadioStation>>(File.ReadAllText(path));
            if (stations == null || stations.Count == 0 || stations.Any(s =>
                string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.StreamUrl)))
                throw new InvalidDataException("Стартовый каталог пуст или повреждён.");
            using (var tx = db.BeginTransaction())
            {
                foreach (var s in stations)
                using (var cmd = new SQLiteCommand(@"INSERT INTO stations
(id,name,search_name,country,genre,stream_url,logo_url,homepage_url,source_note,verified_at_utc,source)
VALUES (@id,@name,@search,@country,@genre,@url,@logo,@homepage,@note,@verified,'builtin');", db, tx))
                {
                    Add(cmd, "@id", s.Id); Add(cmd, "@name", s.Name);
                    Add(cmd, "@search", s.Name.ToUpperInvariant()); Add(cmd, "@country", s.Country ?? "");
                    Add(cmd, "@genre", s.Genre ?? ""); Add(cmd, "@url", s.StreamUrl);
                    Add(cmd, "@logo", s.LogoUrl); Add(cmd, "@homepage", s.HomepageUrl ?? "");
                    Add(cmd, "@note", s.SourceNote ?? "");
                    Add(cmd, "@verified", s.VerifiedAtUtc.ToString("O", CultureInfo.InvariantCulture));
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        private static IReadOnlyList<RadioStation> Query(SQLiteConnection db, string term, StationSection section, IReadOnlyList<string> ids = null, int? limit = null)
        {
            using (var cmd = new SQLiteCommand(@"SELECT id,station_uuid,name,country,genre,stream_url,resolved_url,
language,tags,COALESCE(NULLIF(TRIM(favicon),''),logo_url),homepage_url,source_note,verified_at_utc,source,last_updated,is_favorite
FROM stations WHERE (@term IS NULL OR instr(search_name,@term)>0)
AND (@section=0 OR (@section=1 AND is_favorite=1) OR (@section=2 AND source='custom'))
" + (ids == null ? "" : " AND id IN (" + string.Join(",", ids.Select((id, i) => "@id" + i)) + ")") +
" ORDER BY CASE source WHEN 'builtin' THEN 0 ELSE 1 END,country,name,id" + (limit.HasValue ? " LIMIT " + limit.Value : "") + ";", db))
            {
                if (ids != null) for (var i = 0; i < ids.Count; i++) Add(cmd, "@id" + i, ids[i]);
                Add(cmd, "@term", term);
                cmd.Parameters.AddWithValue("@section", (int)section);
                var result = new List<RadioStation>();
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read())
                        result.Add(new RadioStation
                        {
                            Id = reader.GetString(0), StationUuid = Optional(reader, 1), Name = reader.GetString(2),
                            Country = reader.GetString(3), Genre = reader.GetString(4), StreamUrl = reader.GetString(5),
                            ResolvedUrl = Optional(reader, 6), Language = Optional(reader, 7), Tags = Optional(reader, 8),
                            LogoUrl = Optional(reader, 9), HomepageUrl = reader.GetString(10),
                            SourceNote = reader.GetString(11),
                            VerifiedAtUtc = DateTime.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                            Source = reader.GetString(13),
                            LastUpdatedUtc = DateTime.TryParse(Optional(reader, 14), CultureInfo.InvariantCulture,
                                DateTimeStyles.RoundtripKind, out var date) ? date : (DateTime?)null,
                            IsFavorite = reader.GetInt32(15) != 0
                        });
                LoadExtensions(db, result);
                return result;
            }
        }

        private static string Optional(SQLiteDataReader reader, int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
        private static void Add(SQLiteCommand cmd, string key, string value) => cmd.Parameters.AddWithValue(key, (object)value ?? DBNull.Value);
        private static void AddCustomParameters(SQLiteCommand command, string id, StationDraft draft, DateTime now)
        {
            Add(command, "@id", id);
            Add(command, "@name", draft.Name.Trim());
            Add(command, "@search", draft.Name.Trim().ToUpperInvariant());
            Add(command, "@country", (draft.Country ?? "").Trim());
            Add(command, "@genre", (draft.Genre ?? "").Trim());
            Add(command, "@url", draft.StreamUrl);
            Add(command, "@logo", string.IsNullOrWhiteSpace(draft.LogoUrl) ? null : draft.LogoUrl);
            Add(command, "@verified", now.ToString("O", CultureInfo.InvariantCulture));
            Add(command, "@updated", now.ToString("O", CultureInfo.InvariantCulture));
        }
        private static RadioStation CustomStation(string id, StationDraft draft, DateTime now, bool favorite)
        {
            return new RadioStation
            {
                Id = id, Name = draft.Name.Trim(), StreamUrl = draft.StreamUrl,
                StreamUrls = StreamUrlValidator.Normalize(new[] { draft.StreamUrl }.Concat(draft.AlternateUrls)),
                Country = (draft.Country ?? "").Trim(), Genre = (draft.Genre ?? "").Trim(),
                LogoUrl = string.IsNullOrWhiteSpace(draft.LogoUrl) ? null : draft.LogoUrl,
                Source = "custom", IsFavorite = favorite, LastUpdatedUtc = now,
                VerifiedAtUtc = now, HomepageUrl = "", SourceNote = ""
            };
        }
        private static string GetSetting(SQLiteConnection db, string key)
        {
            using (var cmd = new SQLiteCommand("SELECT value FROM settings WHERE key=@key;", db))
            { Add(cmd, "@key", key); return cmd.ExecuteScalar() as string; }
        }
        private static void Setting(SQLiteConnection db, SQLiteTransaction tx, string key, string value)
        {
            using (var cmd = new SQLiteCommand("INSERT OR REPLACE INTO settings(key,value) VALUES(@key,@value);", db, tx))
            { Add(cmd, "@key", key); Add(cmd, "@value", value); cmd.ExecuteNonQuery(); }
        }
        private void Recover()
        {
            if (!File.Exists(_path)) return;
            LastRecoveryBackupPath = _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            File.Move(_path, LastRecoveryBackupPath);
            MoveSidecar(_path + "-wal", LastRecoveryBackupPath + "-wal");
            MoveSidecar(_path + "-shm", LastRecoveryBackupPath + "-shm");
        }
        private static void MoveSidecar(string source, string target)
        { if (File.Exists(source)) File.Move(source, target); }
    }

    public sealed class TransferImportResult
    {
        public int Found { get; set; }
        public int Added { get; set; }
        public int Duplicates { get; set; }
        public int Rejected { get; set; }
    }
}

