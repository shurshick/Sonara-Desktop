using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class RadioBrowserClientTests
    {
        private const string ValidJson = "[{\"stationuuid\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"Русский Jazz\",\"url\":\"https://stream.example/radio.mp3\",\"url_resolved\":\"https://cdn.example/live.mp3\",\"country\":\"Russia\",\"tags\":\"jazz,live\",\"lastcheckok\":1}]";

        [Fact]
        public async Task Fetch_UsesBoundedHttpsPages_AndNormalizes()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ValidJson) });
            var batch = await Client(handler).FetchAsync(CancellationToken.None);
            Assert.Equal(2, handler.RequestCount);
            Assert.All(handler.Urls, url =>
            {
                Assert.StartsWith("https://", url);
                Assert.Contains("limit=100", url);
                Assert.Contains("hidebroken=true", url);
            });
            Assert.Equal("Русский Jazz", batch.Stations[0].Name);
            Assert.Equal("https://cdn.example/live.mp3", batch.Stations[0].ResolvedUrl);
        }

        [Fact]
        public async Task Fetch_SkipsRowsWithoutRequiredFields()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("[{\"name\":\"No UUID\",\"url\":\"https://example.com/live\"}]") });
            var batch = await Client(handler).FetchAsync(CancellationToken.None);
            Assert.Empty(batch.Stations);
            Assert.Equal(2, batch.Skipped);
        }

        [Fact]
        public async Task Fetch_SkipsMalformedFieldsWithoutDroppingValidStations()
        {
            var json = "[{\"stationuuid\":{}},{\"stationuuid\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"bad\",\"url\":\"https://user:pass@example.org/\"}," + ValidJson.Substring(1);
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            var batch = await Client(handler).FetchAsync(CancellationToken.None);
            Assert.Equal("Русский Jazz", Assert.Single(batch.Stations).Name);
        }

        [Fact]
        public async Task Fetch_RejectsMalformedJson()
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{oops") });
            await Assert.ThrowsAsync<InvalidOperationException>(() => Client(handler).FetchAsync(CancellationToken.None));
        }

        [Theory]
        [InlineData((HttpStatusCode)429)]
        [InlineData(HttpStatusCode.InternalServerError)]
        public async Task Fetch_ReportsHttpErrors(HttpStatusCode status)
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(status));
            await Assert.ThrowsAsync<HttpRequestException>(() => Client(handler).FetchAsync(CancellationToken.None));
        }

        [Fact]
        public async Task Fetch_ReportsTimeout()
        {
            var handler = new StubHandler(_ => throw new TaskCanceledException("timeout"));
            await Assert.ThrowsAsync<TaskCanceledException>(() => Client(handler).FetchAsync(CancellationToken.None));
        }

        [Fact]
        public async Task Fetch_ReportsOffline()
        {
            var handler = new StubHandler(_ => throw new HttpRequestException("offline"));
            await Assert.ThrowsAsync<HttpRequestException>(() => Client(handler).FetchAsync(CancellationToken.None));
        }

        private static RadioBrowserClient Client(HttpMessageHandler handler)
        { return new RadioBrowserClient(new HttpClient(handler), new Uri("https://de1.api.radio-browser.info/")); }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _reply;
            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) { _reply = reply; }
            public int RequestCount { get; private set; }
            public System.Collections.Generic.List<string> Urls { get; } = new System.Collections.Generic.List<string>();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestCount++;
                Urls.Add(request.RequestUri.ToString());
                try { return Task.FromResult(_reply(request)); }
                catch (Exception ex) { return Task.FromException<HttpResponseMessage>(ex); }
            }
        }
    }
}
