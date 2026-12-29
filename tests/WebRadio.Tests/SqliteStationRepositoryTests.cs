using System;
using System.IO;
using System.Linq;
using System.Data.SQLite;
using Microsoft.Extensions.Logging.Abstractions;
using WebRadio.Core.Models;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class SqliteStationRepositoryTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));

        [Fact]
        public void InitializeAndLoad_SeedsOnlyOnFirstRun()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("station-one", "Первая");
            var repository = CreateRepository();

            var first = repository.InitializeAndLoad(catalog);
            WriteCatalog("station-two", "Вторая");
            var second = repository.InitializeAndLoad(catalog);

            Assert.Single(first);
            Assert.Single(second);
            Assert.Equal("station-one", second[0].Id);
        }

        [Fact]
        public void InitializeAndLoad_BacksUpAndRecreatesCorruptDatabase()
        {
            Directory.CreateDirectory(_directory);
            var database = Path.Combine(_directory, "stations.db");
            File.WriteAllText(database, "this is not sqlite");
            var catalog = WriteCatalog("recovered", "Восстановленная");
            var repository = CreateRepository();

            var stations = repository.InitializeAndLoad(catalog);

            Assert.Single(stations);
            Assert.Equal("recovered", stations[0].Id);
            Assert.NotNull(repository.LastRecoveryBackupPath);
            Assert.True(File.Exists(repository.LastRecoveryBackupPath));
        }

        [Fact]
        public void Import_IsIdempotent_AndPersistsAcrossRestart()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("built-in", "Встроенная");
            var first = CreateRepository();
            first.InitializeAndLoad(catalog);
            var now = DateTime.UtcNow;
            var imported = new RadioStation
            {
                StationUuid = "11111111-1111-1111-1111-111111111111",
                Name = "Русский Jazz", StreamUrl = "https://example.com/live.mp3",
                ResolvedUrl = "https://cdn.example.com/live.mp3", Country = "Россия",
                Genre = "jazz", Source = "radio-browser", VerifiedAtUtc = now
            };
            var a = first.UpsertRadioBrowserStations(new[] { imported }, 0, now);
            var b = first.UpsertRadioBrowserStations(new[] { imported }, 0, now);
            var reopened = CreateRepository();
            var stations = reopened.InitializeAndLoad(catalog);
            Assert.Equal(1, a.Added);
            Assert.Equal(1, b.Updated);
            Assert.Equal(2, stations.Count);
            Assert.Equal("https://cdn.example.com/live.mp3", stations[1].ResolvedUrl);
            Assert.NotNull(reopened.GetLastCatalogUpdateUtc());
        }

        [Fact]
        public void Search_IsCaseInsensitiveForCyrillicAndLatin()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("rock", "Русский Jazz Radio");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            Assert.Single(repository.Search("русский"));
            Assert.Single(repository.Search("JAZZ"));
            Assert.Empty(repository.Search("ambient"));
        }

        [Fact]
        public void Preferences_SurviveRestart()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("station-one", "Первая");
            var first = CreateRepository();
            first.InitializeAndLoad(catalog);
            first.SavePreferences(new UserPreferences { LastStationId = "station-one", Volume = 36 });
            var reopened = CreateRepository();
            reopened.InitializeAndLoad(catalog);
            var settings = reopened.LoadPreferences();
            Assert.Equal("station-one", settings.LastStationId);
            Assert.Equal(36, settings.Volume);
        }

        [Fact]
        public void DesktopSettings_SurviveRestart_AndDefaultToTrayAndReconnect()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("station-one", "Первая");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            var defaults = repository.LoadPreferences();
            Assert.True(defaults.CloseToTray);
            Assert.True(defaults.AutoReconnect);
            Assert.True(defaults.RememberWindowPlacement);
            defaults.CloseToTray = false;
            defaults.AutoReconnect = false;
            defaults.RememberWindowPlacement = true;
            defaults.WindowLeft = 215;
            defaults.WindowTop = 140;
            defaults.WindowWidth = 1024;
            defaults.WindowHeight = 680;
            defaults.WindowMaximized = true;
            defaults.SelectedSection = StationSection.Favorites;
            repository.SavePreferences(defaults);
            var reopened = CreateRepository();
            reopened.InitializeAndLoad(catalog);
            var saved = reopened.LoadPreferences();
            Assert.False(saved.CloseToTray);
            Assert.False(saved.AutoReconnect);
            Assert.Equal(StationSection.Favorites, saved.SelectedSection);
            Assert.Equal(215, saved.WindowLeft);
            Assert.Equal(680, saved.WindowHeight);
            Assert.True(saved.WindowMaximized);
        }

        [Fact]
        public void ExistingVersionOneDatabase_IsMigratedWithoutLosingStation()
        {
            Directory.CreateDirectory(_directory);
            var database = Path.Combine(_directory, "stations.db");
            using (var db = new SQLiteConnection("Data Source=" + database))
            {
                db.Open();
                using (var cmd = new SQLiteCommand(@"CREATE TABLE stations (
id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, country TEXT NOT NULL,
genre TEXT NOT NULL, stream_url TEXT NOT NULL, logo_url TEXT,
homepage_url TEXT NOT NULL, source_note TEXT NOT NULL, verified_at_utc TEXT NOT NULL);
INSERT INTO stations VALUES
('old','Маяк','Россия','talk','https://example.com/live.mp3',NULL,'','','2026-09-23T00:00:00Z');
PRAGMA user_version=1;", db)) cmd.ExecuteNonQuery();
            }
            var catalog = WriteCatalog("new", "Новая");
            var repository = CreateRepository();
            var stations = repository.InitializeAndLoad(catalog);
            Assert.Single(stations);
            Assert.Equal("old", stations[0].Id);
            Assert.Single(repository.Search("маяк"));
        }

        [Fact]
        public void Refresh_PreservesFavoriteAndFutureUserStation()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("builtin", "Встроенная");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            var station = new RadioStation
            {
                StationUuid = "33333333-3333-3333-3333-333333333333",
                Name = "External", StreamUrl = "https://example.com/live",
                VerifiedAtUtc = DateTime.UtcNow
            };
            repository.UpsertRadioBrowserStations(new[] { station }, 0, DateTime.UtcNow);
            using (var db = new SQLiteConnection("Data Source=" + Path.Combine(_directory, "stations.db")))
            {
                db.Open();
                using (var cmd = new SQLiteCommand(@"UPDATE stations SET is_favorite=1 WHERE id='rb:33333333-3333-3333-3333-333333333333';
INSERT INTO stations(id,name,search_name,country,genre,stream_url,homepage_url,source_note,verified_at_utc,source)
VALUES('user:one','My Radio','MY RADIO','','','https://example.com/my','','','2026-09-23T00:00:00Z','user');", db))
                    cmd.ExecuteNonQuery();
            }
            station.Name = "External Updated";
            repository.UpsertRadioBrowserStations(new[] { station }, 0, DateTime.UtcNow);
            var stations = repository.InitializeAndLoad(catalog);
            Assert.Equal(3, stations.Count);
            Assert.True(stations.Single(s => s.StationUuid == station.StationUuid).IsFavorite);
            Assert.Contains(stations, s => s.Id == "user:one");
        }

        [Fact]
        public void Favorite_TogglesAndSurvivesRestartAndCatalogRefresh()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("builtin", "Встроенная");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            repository.SetFavorite("builtin", true);
            var external = new RadioStation
            {
                StationUuid = "44444444-4444-4444-4444-444444444444",
                Name = "Внешняя", StreamUrl = "https://example.com/live",
                VerifiedAtUtc = DateTime.UtcNow
            };
            repository.UpsertRadioBrowserStations(new[] { external }, 0, DateTime.UtcNow);
            repository.SetFavorite("rb:" + external.StationUuid, true);
            external.Name = "Внешняя новая";
            repository.UpsertRadioBrowserStations(new[] { external }, 0, DateTime.UtcNow);
            var reopened = CreateRepository();
            reopened.InitializeAndLoad(catalog);
            Assert.Equal(2, reopened.Search("", StationSection.Favorites).Count);
            reopened.SetFavorite("builtin", false);
            Assert.Single(reopened.Search("", StationSection.Favorites));
            Assert.Equal("Внешняя новая", reopened.Search("", StationSection.Favorites)[0].Name);
        }

        [Fact]
        public void CustomStation_Crud_PreservesIdAndClearsLastSelectionOnDelete()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("builtin", "Встроенная");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            var added = repository.AddCustomStation(new StationDraft
            {
                Name = "Мой эфир", StreamUrl = "https://example.com/playlist.m3u8",
                Country = "Россия", Genre = "джаз"
            });
            Assert.StartsWith("custom:", added.Id);
            Assert.True(Guid.TryParse(added.Id.Substring(7), out _));
            Assert.Equal("custom", added.Source);
            repository.SetFavorite(added.Id, true);
            repository.SavePreferences(new UserPreferences { LastStationId = added.Id, Volume = 44 });
            var updated = repository.UpdateCustomStation(added.Id, new StationDraft
            {
                Name = "Мой новый эфир", StreamUrl = "https://example.com/stream.pls"
            });
            Assert.Equal(added.Id, updated.Id);
            Assert.True(updated.IsFavorite);
            Assert.Equal("Мой новый эфир", repository.Search("", StationSection.Custom).Single().Name);
            repository.DeleteCustomStation(added.Id);
            Assert.Empty(repository.Search("", StationSection.Custom));
            Assert.Empty(repository.Search("", StationSection.Favorites));
            Assert.Equal("", repository.LoadPreferences().LastStationId);
            Assert.Equal(44, repository.LoadPreferences().Volume);
        }

        [Fact]
        public void SameName_DoesNotMergeCustomAndExternalStations()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("builtin", "Одинаковое радио");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            repository.AddCustomStation(new StationDraft { Name = "Одинаковое радио", StreamUrl = "https://example.com/custom" });
            repository.UpsertRadioBrowserStations(new[] { new RadioStation
            {
                StationUuid = "55555555-5555-5555-5555-555555555555",
                Name = "Одинаковое радио", StreamUrl = "https://example.com/external",
                VerifiedAtUtc = DateTime.UtcNow
            } }, 0, DateTime.UtcNow);
            Assert.Equal(3, repository.Search("одинаковое", StationSection.All).Count);
            Assert.Single(repository.Search("одинаковое", StationSection.Custom));
        }

        [Fact]
        public void Search_FiltersWithinEverySection()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("builtin", "Русский Jazz");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            var custom = repository.AddCustomStation(new StationDraft
            { Name = "Русский Rock", StreamUrl = "https://example.com/rock" });
            repository.SetFavorite(custom.Id, true);
            Assert.Equal(2, repository.Search("русский", StationSection.All).Count);
            Assert.Single(repository.Search("РУССКИЙ", StationSection.Custom));
            Assert.Single(repository.Search("русский", StationSection.Favorites));
            Assert.Empty(repository.Search("jazz", StationSection.Favorites));
            Assert.Single(repository.Search("JAZZ", StationSection.All));
        }

        [Fact]
        public void Migration_CanBeAppliedRepeatedly()
        {
            Directory.CreateDirectory(_directory);
            var catalog = WriteCatalog("builtin", "Встроенная");
            var repository = CreateRepository();
            repository.InitializeAndLoad(catalog);
            repository.InitializeAndLoad(catalog);
            Assert.Single(repository.Search(""));
            using (var db = new SQLiteConnection("Data Source=" + Path.Combine(_directory, "stations.db")))
            {
                db.Open();
                using (var command = new SQLiteCommand("PRAGMA user_version;", db))
                    Assert.Equal(4L, Convert.ToInt64(command.ExecuteScalar()));
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, true);
            }
        }

        private SqliteStationRepository CreateRepository()
        {
            return new SqliteStationRepository(
                Path.Combine(_directory, "stations.db"),
                NullLogger<SqliteStationRepository>.Instance);
        }

        private string WriteCatalog(string id, string name)
        {
            var path = Path.Combine(_directory, "stations.json");
            File.WriteAllText(path, "[{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"country\":\"RU\",\"genre\":\"test\",\"streamUrl\":\"https://example.com/live.mp3\",\"homepageUrl\":\"https://example.com\",\"sourceNote\":\"test\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]");
            return path;
        }
    }
}
