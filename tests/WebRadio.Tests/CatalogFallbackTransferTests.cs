using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Data.SQLite;
using Microsoft.Extensions.Logging.Abstractions;
using WebRadio.App.Services;
using WebRadio.Core.Models;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class CatalogFallbackTransferTests
    {
        private const string Seed = "[{\"id\":\"builtin\",\"name\":\"Встроенная\",\"country\":\"Россия\",\"genre\":\"test\",\"streamUrl\":\"https://seed.example/live\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]";
        private const string Row = "[{\"stationuuid\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"Радио\",\"url\":\"https://station.example/live\"}]";

        [Fact]
        public async Task RadioBrowser_FailsOverAfterServerError()
        {
            var hosts = new[] { new Uri("https://de1.api.radio-browser.info/"), new Uri("https://nl1.api.radio-browser.info/") };
            var selector = new RadioBrowserServerSelector(_ => Task.FromResult<IReadOnlyList<Uri>>(hosts));
            var handler = new ReplyHandler(req => new HttpResponseMessage(req.RequestUri.Host.StartsWith("de1") ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            { Content = new StringContent(Row) });
            var result = await new RadioBrowserClient(new HttpClient(handler), selector).FetchAsync(CancellationToken.None);
            Assert.Single(result.Stations);
            Assert.Contains(handler.Hosts, h => h.StartsWith("nl1"));
        }

        [Fact]
        public async Task RadioBrowser_RateLimitDoesNotFanOut()
        {
            var hosts = new[] { new Uri("https://de1.api.radio-browser.info/"), new Uri("https://nl1.api.radio-browser.info/") };
            var selector = new RadioBrowserServerSelector(_ => Task.FromResult<IReadOnlyList<Uri>>(hosts));
            var handler = new ReplyHandler(_ => new HttpResponseMessage((HttpStatusCode)429));
            await Assert.ThrowsAsync<CatalogHttpException>(() =>
                new RadioBrowserClient(new HttpClient(handler), selector).FetchAsync(CancellationToken.None));
            Assert.Single(handler.Hosts);
        }

        [Fact]
        public async Task RadioBrowser_AllServersUnavailable()
        {
            var hosts = new[] { new Uri("https://de1.api.radio-browser.info/"), new Uri("https://nl1.api.radio-browser.info/") };
            var selector = new RadioBrowserServerSelector(_ => Task.FromResult<IReadOnlyList<Uri>>(hosts));
            var handler = new ReplyHandler(_ => throw new HttpRequestException("offline"));
            var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
                new RadioBrowserClient(new HttpClient(handler), selector).FetchAsync(CancellationToken.None));
            Assert.Contains("Все серверы", error.Message);
        }

        [Fact]
        public async Task WebCatalog_UsesEmbeddedWhenHttpsFails_AndPreservesData()
        {
            var directory = NewDirectory();
            try
            {
                var repo = Repository(directory);
                var seed = Path.Combine(directory, "stations.json");
                File.WriteAllText(seed, Seed);
                repo.InitializeAndLoad(seed);
                repo.SetFavorite("builtin", true);
                var custom = repo.AddCustomStation(new StationDraft { Name = "Моя", StreamUrl = "https://mine.example/live" });
                var own = Path.Combine(directory, "own.json");
                File.WriteAllText(own, "{\"format_version\":1,\"updated_at\":\"2026-09-23\",\"stations\":[{\"station_id\":\"own-one\",\"name\":\"Новое\",\"stream_url\":\"https://own.example/live\"}]}");
                var handler = new ReplyHandler(_ => throw new HttpRequestException("offline"));
                var service = new WebRadioCatalogService(new HttpClient(handler), repo, own,
                    "https://catalog.example/stations.json", NullLogger<WebRadioCatalogService>.Instance);
                var outcome = await service.UpdateAsync(CancellationToken.None);
                Assert.Equal("встроенный", outcome.Source);
                Assert.NotNull(outcome.Warning);
                Assert.True(repo.Search("").Single(s => s.Id == "builtin").IsFavorite);
                Assert.Contains(repo.Search(""), s => s.Id == custom.Id);
                Assert.Contains(repo.Search(""), s => s.Name == "Новое");
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public void Transfer_RoundTripsCyrillicAndFavorites()
        {
            var stations = new[] { new RadioStation { Name = "Русский джаз", StreamUrl = "https://music.example/live", IsFavorite = true } };
            var json = StationTransferService.ParseJson(StationTransferService.ExportJson(stations));
            var m3u = StationTransferService.ParseM3u(StationTransferService.ExportM3u8(stations));
            Assert.Equal("Русский джаз", json.Stations.Single().Name);
            Assert.True(json.Stations.Single().IsFavorite);
            Assert.Equal("Русский джаз", m3u.Stations.Single().Name);
        }

        [Fact]
        public void Transfer_RejectsUnknownVersionAndUnsafeUrls()
        {
            Assert.Throws<InvalidDataException>(() => StationTransferService.ParseJson("{\"format_version\":2,\"stations\":[]}"));
            var preview = StationTransferService.ParseM3u("#EXTM3U\n#EXTINF:-1,Bad\nfile:///C:/secret.mp3\n#EXTINF:-1,Good\nhttps://ok.example/live");
            Assert.Equal(1, preview.Rejected);
            Assert.Single(preview.Stations);
        }

        [Fact]
        public void Import_IsIdempotent_AndKeepsSameNamesWithDifferentUrls()
        {
            var directory = NewDirectory();
            try
            {
                var repo = Repository(directory);
                var seed = Path.Combine(directory, "stations.json");
                File.WriteAllText(seed, Seed);
                repo.InitializeAndLoad(seed);
                var entries = StationTransferService.ParseM3u("#EXTM3U\n#EXTINF:-1,Одинаковое\nhttps://a.example/live\n#EXTINF:-1,Одинаковое\nhttps://b.example/live").Stations;
                var backup = repo.CreateImportBackup();
                Assert.True(File.Exists(backup));
                Assert.Equal(2, repo.ImportStations(entries, 0).Added);
                Assert.Equal(2, repo.ImportStations(entries, 0).Duplicates);
                Assert.Equal(2, Repository(directory).Search("Одинаковое").Count);
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public void Import_RollsBackWholeBatchOnDatabaseError()
        {
            var directory = NewDirectory();
            try
            {
                var repo = Repository(directory);
                var seed = Path.Combine(directory, "stations.json");
                File.WriteAllText(seed, Seed);
                repo.InitializeAndLoad(seed);
                using (var db = new SQLiteConnection("Data Source=" + Path.Combine(directory, "stations.db")))
                {
                    db.Open();
                    using (var cmd = new SQLiteCommand("CREATE TRIGGER reject_bad BEFORE INSERT ON stations WHEN NEW.name='Ошибка' BEGIN SELECT RAISE(ABORT,'test failure'); END;", db))
                        cmd.ExecuteNonQuery();
                }
                var entries = new[]
                {
                    new RadioStation { Name = "Первая", StreamUrl = "https://first.example/live" },
                    new RadioStation { Name = "Ошибка", StreamUrl = "https://second.example/live" }
                };
                Assert.Throws<SQLiteException>(() => repo.ImportStations(entries, 0));
                Assert.Empty(repo.Search("Первая"));
            }
            finally { Directory.Delete(directory, true); }
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task SingleInstance_DifferentDirectoriesAndModesShareOneInstance(bool firstPortable, bool secondPortable)
        {
            var firstDirectory = NewDirectory();
            var secondDirectory = NewDirectory();
            try
            {
                var shown = new TaskCompletionSource<bool>();
                using (var first = new SingleInstanceCoordinator(firstDirectory, firstPortable, () => shown.TrySetResult(true), firstDirectory))
                using (var second = new SingleInstanceCoordinator(secondDirectory, secondPortable, () => { }, firstDirectory))
                {
                    Assert.True(first.TryBecomePrimary());
                    first.StartListener();
                    Assert.False(second.TryBecomePrimary());
                    Assert.True(second.RequestShowWindow());
                    Assert.True(second.RequestShowWindow());
                    Assert.True(second.RequestShowWindow());
                    Assert.Same(shown.Task, await Task.WhenAny(shown.Task, Task.Delay(4000)));
                }
            }
            finally { Directory.Delete(firstDirectory, true); Directory.Delete(secondDirectory, true); }
        }

        [Fact]
        public async Task SingleInstance_SecondNotPrimaryAndSignalsFirst()
        {
            var directory = NewDirectory();
            try
            {
                var shown = new TaskCompletionSource<bool>();
                using (var first = new SingleInstanceCoordinator(directory, true, () => shown.TrySetResult(true), directory))
                using (var second = new SingleInstanceCoordinator(directory, true, () => { }, directory))
                {
                    Assert.True(first.TryBecomePrimary());
                    first.StartListener();
                    Assert.False(second.TryBecomePrimary());
                    Assert.True(second.RequestShowWindow());
                    Assert.Same(shown.Task, await Task.WhenAny(shown.Task, Task.Delay(4000)));
                }
                using (var afterExit = new SingleInstanceCoordinator(directory, true, () => { }, directory))
                    Assert.True(afterExit.TryBecomePrimary());
            }
            finally { Directory.Delete(directory, true); }
        }

        private static SqliteStationRepository Repository(string dir) =>
            new SqliteStationRepository(Path.Combine(dir, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
        private static string NewDirectory()
        {
            var path = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private sealed class ReplyHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _reply;
            public List<string> Hosts { get; } = new List<string>();
            public ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) { _reply = reply; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Hosts.Add(request.RequestUri.Host);
                try { return Task.FromResult(_reply(request)); }
                catch (Exception ex) { return Task.FromException<HttpResponseMessage>(ex); }
            }
        }
    }
}
