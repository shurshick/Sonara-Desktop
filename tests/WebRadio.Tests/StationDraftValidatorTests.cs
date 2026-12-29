using WebRadio.Core.Models;
using WebRadio.Core.Services;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class StationDraftValidatorTests
    {
        [Theory]
        [InlineData("", "https://example.com/live")]
        [InlineData("Radio", "")]
        [InlineData("Radio", "file:///C:/music/song.mp3")]
        [InlineData("Radio", "javascript:alert(1)")]
        [InlineData("Radio", "http://localhost:8000/live")]
        [InlineData("Radio", "https://user:secret@example.com/live")]
        public void RejectsMissingAndUnsafeFields(string name, string streamUrl)
        {
            Assert.NotNull(StationDraftValidator.Validate(new StationDraft { Name = name, StreamUrl = streamUrl }));
        }

        [Fact]
        public void AcceptsPlaylistWithoutRequiringNetworkAvailability()
        {
            Assert.Null(StationDraftValidator.Validate(new StationDraft
            { Name = "Test", StreamUrl = "https://example.com/live.m3u8" }));
        }

        [Fact]
        public void RejectsOverlongUrlAndBadLogo()
        {
            Assert.NotNull(StationDraftValidator.Validate(new StationDraft
            { Name = "Test", StreamUrl = "https://example.com/" + new string('x', 2048) }));
            Assert.NotNull(StationDraftValidator.Validate(new StationDraft
            { Name = "Test", StreamUrl = "https://example.com/live", LogoUrl = "file:///C:/image.png" }));
        }
    }
}
