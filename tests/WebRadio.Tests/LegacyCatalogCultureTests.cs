using System;
using System.Globalization;
using System.Threading;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class LegacyCatalogCultureTests
    {
        [Theory]
        [InlineData("ru-RU")]
        [InlineData("en-US")]
        public void IsoTimestampParsesRegardlessOfWindowsCulture(string culture)
        {
            var old = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                var batch = WebRadioCatalogService.Parse("{\"format_version\":1,\"updated_at\":\"2026-09-23T00:00:00Z\",\"stations\":[{\"station_id\":\"test\",\"name\":\"Test\",\"stream_url\":\"https://example.com/live\"}]}");
                Assert.Single(batch.Stations);
            }
            finally { Thread.CurrentThread.CurrentCulture = old; }
        }
    }
}
