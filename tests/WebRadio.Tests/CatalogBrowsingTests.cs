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
    public sealed class CatalogBrowsingTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "CatalogBrowsing", Guid.NewGuid().ToString("N"));
        private readonly SqliteStationRepository _repo;
        public CatalogBrowsingTests()
        {
            Directory.CreateDirectory(_dir);
            var seed = Path.Combine(_dir, "seed.json");
            File.WriteAllText(seed, JsonConvert.SerializeObject(new[] { new RadioStation { Id = "seed", Name = "Seed", StreamUrl = "https://example.com/seed" } }));
            _repo = new SqliteStationRepository(Path.Combine(_dir, "data.db"), NullLogger<SqliteStationRepository>.Instance);
            _repo.InitializeForBrowsing(seed);
            _repo.UpsertRadioBrowserStations(Enumerable.Range(0, 700).Select(i => new RadioStation {
                Id = "rb-" + i, StationUuid = "uuid-" + i, Name = "Station " + i.ToString("D4"), StreamUrl = "https://example.com/" + i,
                Country = i % 2 == 0 ? "Россия" : "USA", CountryCode = i % 2 == 0 ? "RU" : "US",
                Tags = i % 2 == 0 ? "ПОП, rock" : "post-rock", Bitrate = i % 2 == 0 ? 128 : 64,
                Votes = i, ClickCount = 700-i
            }).ToArray(), 0, DateTime.UtcNow);
        }
        [Fact]
        public void PagesAreBoundedDisjointAndSearchesReachBeyondFirstPage()
        {
            var a = _repo.Browse("", StationSection.All, "", "", 0, 0, 0);
            var b = _repo.Browse("", StationSection.All, "", "", 0, 0, 300);
            var c = _repo.Browse("", StationSection.All, "", "", 0, 0, 600);
            Assert.Equal(701, a.Total); Assert.Equal(300, a.Count); Assert.Equal(300,b.Count); Assert.Equal(101,c.Count);
            Assert.Equal(701, a.Concat(b).Concat(c).Select(s => s.Id).Distinct().Count());
            Assert.Single(_repo.Browse("0699", StationSection.All, "", "", 0, 0, 0));
            Assert.Equal(600, _repo.Browse("", StationSection.All, "", "", 0, 0, 99999).Offset);
            var restored = _repo.Browse("", StationSection.All, "", "", 0, 0, 0, selectedId: c.Last().Id);
            Assert.Contains(restored, s => s.Id == c.Last().Id); Assert.Equal(600, restored.Offset);
        }
        [Fact]
        public void FiltersUseWholeUnicodeTagsBitrateCountryCodeAndGlobalRanking()
        {
            var page = _repo.Browse("", StationSection.All, "ru", "поп", 128, 1, 0);
            Assert.Equal(350, page.Total); Assert.Equal(300,page.Count);
            Assert.Equal(698, page[0].Votes); Assert.Equal(128, page[0].Bitrate);
            Assert.Equal(350, _repo.Browse("", StationSection.All, "", "rock", 0, 0, 0).Total);
            Assert.Empty(_repo.Browse("", StationSection.All, "USA", "rock", 0, 0, 0));
            var choices = _repo.ReadFilterChoices(); Assert.Contains("Россия",choices[0]); Assert.Contains("ПОП",choices[1]);
        }
        [Fact]
        public void RankedAndFilteredPagesCountRowsWithoutMetadataCorrectly()
        {
            var page = _repo.Browse("", StationSection.All, "", "", 0, 2, 0);
            Assert.Equal(701, page.Total);
            Assert.Equal(700, page.First().ClickCount);
            Assert.Equal(700, _repo.Browse("", StationSection.All, "", "", 64, 0, 0).Total);
            Assert.Equal(350, _repo.Browse("", StationSection.All, "US", "", 0, 1, 0).Total);
            Assert.Empty(_repo.Browse("", StationSection.Custom, "", "", 0, 0, 0));
        }

        [Fact]
        public void HistoryAndFavoritesHydrateOnlyTheirOwnRows()
        {
            var station = _repo.Browse("0699", StationSection.All,"","",0,0,0).Single();
            _repo.SetFavorite(station.Id,true); _repo.RecordHistory(station.Id);
            Assert.Equal(station.Id,_repo.Browse("",StationSection.History,"","",0,0,0).Single().Id);
            Assert.Equal(station.Id,_repo.SearchHistory("").Single().Id);
            Assert.Equal(station.Id,_repo.Browse("",StationSection.Favorites,"","",0,0,0).Single().Id);
            Assert.Equal(station.Id,_repo.FindStation(station.Id).Id);
        }
        [Theory]
        [InlineData("{}")] [InlineData("{\"stations\":[]}")] [InlineData("{\"stations\":[]")]
        [InlineData("{\"stations\":{},\"other\":[]}")]
        public void StreamingParserRejectsInvalidCatalog(string json) => Assert.ThrowsAny<Exception>(() => SonaraCatalogService.Parse(json));
        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    }
}
