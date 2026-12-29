using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class CatalogUpdateServiceTests
    {
        [Fact]
        public async Task OfflineRefresh_LeavesSavedCatalogAndUpdateDateUntouched()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var catalog = Path.Combine(directory, "stations.json");
                File.WriteAllText(catalog, "[{\"id\":\"saved\",\"name\":\"Сохранённая\",\"country\":\"Россия\",\"genre\":\"test\",\"streamUrl\":\"https://example.com/live\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]");
                var repository = new SqliteStationRepository(Path.Combine(directory, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
                repository.InitializeAndLoad(catalog);
                var client = new RadioBrowserClient(new HttpClient(new OfflineHandler()),
                    new Uri("https://de1.api.radio-browser.info/"));
                var service = new CatalogUpdateService(client, repository);
                await Assert.ThrowsAsync<HttpRequestException>(() => service.UpdateAsync(CancellationToken.None));
                Assert.Single(repository.InitializeAndLoad(catalog));
                Assert.Null(repository.GetLastCatalogUpdateUtc());
            }
            finally { Directory.Delete(directory, true); }
        }

        private sealed class OfflineHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            { return Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")); }
        }
    }
}
