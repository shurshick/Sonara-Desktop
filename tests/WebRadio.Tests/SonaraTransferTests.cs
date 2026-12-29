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
        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    }
}
