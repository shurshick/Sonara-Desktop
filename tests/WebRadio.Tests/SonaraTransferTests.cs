using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using WebRadio.Core.Models;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class SonaraTransferTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "Sonara.Tests", Guid.NewGuid().ToString("N"));
        private SqliteStationRepository Create()
        {
            Directory.CreateDirectory(_dir);
            var seed = Path.Combine(_dir, "seed.json");
            File.WriteAllText(seed, JsonConvert.SerializeObject(new[] { new RadioStation { Id = "seed", Name = "Seed", StreamUrl = "https://example.com/seed" } }));
            var repo = new SqliteStationRepository(Path.Combine(_dir, "data.db"), NullLogger<SqliteStationRepository>.Instance);
            repo.InitializeAndLoad(seed); return repo;
        }
        private static string Backup => @"{""version"":3,""favorites"": [""one"",""custom_test"",""unresolved""],
""savedStations"": [{""stationuuid"":""one"",""name"":""One"",""url_resolved"":""https://example.com/a""}],
""customStations"": [{""stationuuid"":""custom_test"",""name"":""Mine"",""url_resolved"":""https://example.com/mine"",""alternate_urls"":[""https://example.com/mine2""]}],
""streamOverrides"": [{""stationuuid"":""one"",""urls"":[""https://example.com/a"",""https://example.com/b""]},
{""stationuuid"":""unresolved"",""urls"":[""https://example.com/user-override""]}]}";

        [Fact]
        public void BackupRoundTripPreservesFavoritesCustomAndAlternateUrls()
        {
            var repo = Create(); var preview = StationTransferService.ParseJson(Backup);
            repo.ImportSonara(preview); repo.ImportSonara(preview);
            var rows = repo.Search(""); Assert.Equal(3, rows.Count);
            Assert.Equal(2, rows.Count(s => s.IsFavorite));
            var custom = Assert.Single(rows.Where(s => s.Source == "custom"));
            Assert.Equal(2, custom.GetStreamUrls().Count);
            var roundtrip = StationTransferService.ParseJson(repo.ExportSonaraBackup(rows));
            Assert.Equal(3, roundtrip.FavoriteUuids.Count);
            Assert.Equal(2, roundtrip.StreamOverrides["one"].Count);
            Assert.Equal("https://example.com/user-override", Assert.Single(roundtrip.StreamOverrides["unresolved"]));
            Assert.Contains(roundtrip.Stations, s => s.Source == "custom" && s.StationUuid == "custom_test");
            Assert.Equal(2, Create().Search("").Count(s => s.IsFavorite));
        }
        [Fact]
        public void CatalogRefreshIsDueOnlyAfterSixHours()
        {
            var repo = Create();
            using (var http = new System.Net.Http.HttpClient())
            {
                var service = new SonaraCatalogService(repo, "unused", http);
                Assert.True(service.IsUpdateDue(DateTime.UtcNow));
                repo.MarkSonaraUpdate();
                var saved = repo.GetLastSonaraUpdateUtc().Value;
                Assert.False(service.IsUpdateDue(saved.AddHours(6).AddTicks(-1)));
                Assert.True(service.IsUpdateDue(saved.AddHours(6)));
            }
        }
        [Fact]
        public void CatalogRefreshPreservesOverridesAndResolvesLegacyFavorites()
        {
            var repo = Create(); repo.ImportSonara(StationTransferService.ParseJson(Backup));
            repo.UpsertRadioBrowserStations(new[] { new RadioStation { StationUuid = "one", Name = "Changed", StreamUrl = "https://example.com/server-change" },
                new RadioStation { StationUuid = "unresolved", Name = "Recovered", StreamUrl = "https://example.com/remote" } }, 0, DateTime.UtcNow);
            var one = repo.Search("").Single(s => s.StationUuid == "one");
            Assert.True(one.IsFavorite); Assert.Equal("https://example.com/a", one.GetStreamUrls()[0]);
            var recovered = repo.Search("").Single(s => s.StationUuid == "unresolved");
            Assert.True(recovered.IsFavorite); Assert.Equal("https://example.com/user-override", recovered.GetStreamUrls()[0]);
            Assert.Empty(repo.UnresolvedFavorites());
        }
        [Theory]
        [InlineData("[\"uuid\"]")]
        [InlineData("{\"version\":1,\"favorites\":[\"uuid\"],\"customStations\":[]}")]
        [InlineData("{\"version\":2,\"favorites\":[\"uuid\"],\"customStations\":[],\"savedStations\":[]}")]
        public void LegacyUuidImportsRemainUnresolvedUntilCatalogArrives(string json)
        {
            var repo = Create(); repo.ImportSonara(StationTransferService.ParseJson(json));
            Assert.Single(repo.Search("")); Assert.Equal("uuid", Assert.Single(repo.UnresolvedFavorites()));
        }
        [Theory]
        [InlineData("{\"version\":3,\"favorites\":[],\"customStations\":[],\"savedStations\":[]}")]
        [InlineData("{\"version\":99}")]
        public void InvalidBackupIsRejected(string json) => Assert.Throws<InvalidDataException>(() => StationTransferService.ParseJson(json));

        [Fact]
        public void InvalidRecordsAndUnsafeStreamsAreExcluded()
        {
            var preview = StationTransferService.ParseJson(@"{""version"":3,""favorites"":[],""customStations"":[null,{""stationuuid"":""custom_bad"",""name"":""Bad"",""url_resolved"":""file:///bad""}],""savedStations"":[],""streamOverrides"":[null,5,{}]}");
            Assert.Empty(preview.Stations); Assert.Equal(2, preview.Rejected);
        }
        [Fact]
        public void HistoryIsLimitedToTwentyAndSurvivesRestart()
        {
            var repo = Create(); var stations = Enumerable.Range(0, 25).Select(i => new RadioStation { StationUuid = "s" + i, Name = "Station " + i, StreamUrl = "https://example.com/" + i }).ToArray();
            repo.UpsertRadioBrowserStations(stations, 0, DateTime.UtcNow);
            foreach (var s in stations) repo.RecordHistory("rb:" + s.StationUuid);
            var history = Create().SearchHistory(""); Assert.Equal(20, history.Count); Assert.Equal("rb:s24", history[0].Id);
            Assert.DoesNotContain(history, s => s.Id == "rb:s0");
        }
        [Fact]
        public void SonaraPreferencesSurviveRestart()
        {
            var repo = Create(); repo.SavePreferences(new UserPreferences { AutoNext = false, LightTheme = true, SelectedSection = StationSection.History });
            var prefs = Create().LoadPreferences(); Assert.False(prefs.AutoNext); Assert.True(prefs.LightTheme); Assert.Equal(StationSection.History, prefs.SelectedSection);
        }
        [Fact]
        public void FullCatalogParserAcceptsMoreThanFiveHundredStations()
        {
            var rows = Enumerable.Range(0, 1001).Select(i => new { stationuuid = "station" + i, name = "Station " + i, url_resolved = "https://example.com/" + i });
            Assert.Equal(1001, SonaraCatalogService.Parse(JsonConvert.SerializeObject(new { stations = rows })).Count);
        }
        [Fact]
        public void NativeCustomStationsExportWithSonaraCustomUuid()
        {
            var repo = Create(); repo.AddCustomStation(new StationDraft { Name = "Mine", StreamUrl = "https://example.com/mine" });
            var parsed = StationTransferService.ParseJson(StationTransferService.ExportSonara(repo.Search("")));
            Assert.Equal("custom", Assert.Single(parsed.Stations).Source);
        }
        [Fact]
        public void WebRadioImportThenSonaraRestoreKeepsOneStationAndFavorite()
        {
            var repo = Create();
            var item = new RadioStation { StationUuid = Guid.NewGuid().ToString("D"), Name = "Mine",
                StreamUrl = "https://example.org/live", IsFavorite = true };
            repo.ImportStations(new[] {item}, 0);
            var local = Assert.Single(repo.Search("", StationSection.Custom));
            var preview = StationTransferService.ParseJson(repo.ExportSonaraBackup(new[] {local}));
            repo.SetFavorite(local.Id, false);
            Assert.Equal(1, repo.CountDuplicates(preview));
            Assert.Equal(0, repo.ImportSonara(preview).Added);
            Assert.Equal(local.Id, Assert.Single(repo.Search("", StationSection.Favorites)).Id);
            Assert.Empty(repo.UnresolvedFavorites());
        }

        [Fact]
        public void OlderSnapshotDoesNotReplaceEditedAddressesWithoutExplicitOverride()
        {
            var repo = Create();
            repo.ImportSonara(StationTransferService.ParseJson(Backup));
            repo.SetStreamUrls("rb:one", new[] {"https://example.org/edited"});
            var old = StationTransferService.ParseJson(Backup);
            old.StreamOverrides.Clear();
            repo.ImportSonara(old);
            Assert.Equal("https://example.org/edited", Assert.Single(repo.FindStation("rb:one").GetStreamUrls()));
        }

        [Fact]
        public void JsonWithBomSkipsMalformedRowsAndExportsEffectiveUrl()
        {
            Directory.CreateDirectory(_dir);
            var file = Path.Combine(_dir, "input.json");
            File.WriteAllText(file, @"{""format_version"":1,""stations"":[{""name"":{}},{""name"":""OK"",""stream_url"":""https://example.org/old""}]}", new System.Text.UTF8Encoding(true));
            var preview = StationTransferService.Read(file);
            Assert.Equal(1, preview.Rejected);
            var row = Assert.Single(preview.Stations);
            row.StreamUrls.Add("https://example.org/new");
            var copy = StationTransferService.ParseJson(StationTransferService.ExportJson(preview.Stations));
            Assert.Equal("https://example.org/new", Assert.Single(copy.Stations).StreamUrl);
            row.StreamUrls[0] += "?%74oken=private";
            Assert.DoesNotContain("private", StationTransferService.ExportJson(preview.Stations));
        }

        [Fact]
        public void NewerDatabaseIsNotDowngraded()
        {
            Create();
            using (var db = new System.Data.SQLite.SQLiteConnection("Data Source=" + Path.Combine(_dir, "data.db")))
            {
                db.Open();
                using (var command = db.CreateCommand())
                {
                    command.CommandText = "PRAGMA user_version=5;";
                    command.ExecuteNonQuery();
                }
            }
            Assert.Throws<InvalidDataException>(() => Create());
        }

        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    }
}
