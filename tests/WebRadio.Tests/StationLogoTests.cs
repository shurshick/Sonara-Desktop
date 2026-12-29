using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using WebRadio.App.ViewModels;
using WebRadio.Core.Models;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class StationLogoTests
    {
        [Fact]
        public void EveryStarterStationHasAnEmbeddedLogoAndWebAddress()
        {
            var app = typeof(MainViewModel).Assembly;
            var files = app.GetManifestResourceNames();
            var seed = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "stations.json");
            var stations = JsonConvert.DeserializeObject<RadioStation[]>(File.ReadAllText(seed));
            Assert.NotEmpty(stations);
            foreach (var station in stations)
            {
                Assert.StartsWith("https://", station.LogoUrl);
                var name = Assert.Single(files.Where(f => f == "StationLogos." + station.Id + ".png" ||
                                                           f == "StationLogos." + station.Id + ".jpg"));
                using (var stream = app.GetManifestResourceStream(name))
                    Assert.True(stream.Length > 0);
            }
        }
    }
}
