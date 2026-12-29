using WebRadio.Core.Models;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class RadioStationTests
    {
        [Fact]
        public void ToString_ReturnsDisplayName()
        {
            var station = new RadioStation { Name = "Radio Test" };
            Assert.Equal("Radio Test", station.ToString());
        }
    }
}
