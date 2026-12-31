using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using WebRadio.App.ViewModels;
using WebRadio.Core.Models;
using WebRadio.Core.Services;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class MainViewModelTests
    {
        [Fact]
        public async Task ImportedStation_CanPlayAfterCatalogRefresh()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var catalog = Path.Combine(directory, "stations.json");
                File.WriteAllText(catalog, "[{\"id\":\"builtin\",\"name\":\"Встроенная\",\"country\":\"Россия\",\"genre\":\"test\",\"streamUrl\":\"https://example.com/live\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]");
                var repository = new SqliteStationRepository(Path.Combine(directory, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
                var player = new FakePlayer();
                using (var viewModel = new MainViewModel(player, repository, new FakeUpdate(repository), NullLogger<MainViewModel>.Instance))
                {
                    viewModel.Initialize(catalog);
                    await viewModel.RefreshAsync();
                    viewModel.SelectedStation = viewModel.Stations.Single(s => s.StationUuid != null);
                    viewModel.PlayCommand.Execute(null);
                    Assert.Equal("Imported", player.CurrentStation.Name);
                    Assert.Equal("https://cdn.example.com/stream", player.CurrentStation.ResolvedUrl);
                }
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public async Task CustomStation_PlaybackSurvivesFavoriteAndEdit_StopsOnDelete()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var catalog = Path.Combine(directory, "stations.json");
                File.WriteAllText(catalog, "[{\"id\":\"builtin\",\"name\":\"Встроенная\",\"country\":\"Россия\",\"genre\":\"test\",\"streamUrl\":\"https://example.com/live\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]");
                var repository = new SqliteStationRepository(Path.Combine(directory, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
                var player = new FakePlayer();
                var dialogs = new FakeDialogs();
                using (var viewModel = new MainViewModel(player, repository, new FakeUpdate(repository),
                    NullLogger<MainViewModel>.Instance, dialogs))
                {
                    viewModel.Initialize(catalog);
                    await viewModel.AddCustomAsync();
                    Assert.Contains("В локальной базе: 2", viewModel.ResultSummary);
                    Assert.Contains(viewModel.GenreOptions, option => option.Label == "джаз");
                    var custom = viewModel.Stations.Single(s => s.Source == "custom");
                    viewModel.SelectedStation = custom;
                    viewModel.PlayCommand.Execute(null);
                    Assert.Equal(custom.Id, player.CurrentStation.Id);
                    Assert.Equal(1, player.PlayCalls);
                    Assert.True(custom.IsFavorite);
                    await viewModel.ToggleFavoriteAsync(custom);
                    Assert.False(repository.Search("", StationSection.Custom).Single().IsFavorite);
                    Assert.Equal(1, player.PlayCalls);
                    await viewModel.ToggleFavoriteAsync(custom);
                    Assert.Equal(1, player.PlayCalls);
                    Assert.True(repository.Search("", StationSection.Custom).Single().IsFavorite);
                    dialogs.NextName = "Изменённая";
                    await viewModel.EditCustomAsync(custom);
                    Assert.Equal(2, player.PlayCalls);
                    Assert.Equal("Изменённая", player.CurrentStation.Name);
                    viewModel.CurrentSection = StationSection.Favorites;
                    await Task.Delay(100);
                    Assert.Equal(2, player.PlayCalls);
                    Assert.Single(viewModel.Stations);
                    await viewModel.DeleteCustomAsync(repository.Search("", StationSection.Custom).Single());
                    Assert.Equal(PlayerState.Stopped, player.State);
                    Assert.Null(viewModel.SelectedStation);
                    Assert.Empty(repository.Search("", StationSection.Custom));
                    Assert.Contains("В локальной базе: 1", viewModel.ResultSummary);
                    Assert.DoesNotContain(viewModel.GenreOptions, option => option.Label == "джаз");
                }
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public void PlayingInitiallySelectedStation_PersistsForNextLaunchWithoutAutoplay()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var catalog = Path.Combine(directory, "stations.json");
                File.WriteAllText(catalog, "[{\"id\":\"builtin\",\"name\":\"Встроенная\",\"country\":\"Россия\",\"genre\":\"test\",\"streamUrl\":\"https://example.com/live\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]");
                var repository = new SqliteStationRepository(Path.Combine(directory, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
                var player = new FakePlayer();
                using (var viewModel = new MainViewModel(player, repository, new FakeUpdate(repository), NullLogger<MainViewModel>.Instance))
                {
                    viewModel.Initialize(catalog);
                    Assert.True(viewModel.CloseToTray);
                    Assert.NotNull(viewModel.SelectedStation);
                    viewModel.PlayCommand.Execute(null);
                    Assert.Equal(viewModel.SelectedStation.Id, repository.LoadPreferences().LastStationId);
                    viewModel.SelectedStation = null;
                    viewModel.Shutdown();
                    Assert.Equal("builtin", repository.LoadPreferences().LastStationId);
                }

                var restartedPlayer = new FakePlayer();
                using (var restarted = new MainViewModel(restartedPlayer, repository, new FakeUpdate(repository), NullLogger<MainViewModel>.Instance))
                {
                    restarted.Initialize(catalog);
                    Assert.Equal("builtin", restarted.SelectedStation.Id);
                    Assert.Equal(0, restartedPlayer.PlayCalls);
                }
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public void ExitCommandRequestsExit_AndShutdownStopsAndSaves()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var catalog = Path.Combine(directory, "stations.json");
                File.WriteAllText(catalog, "[{\"id\":\"builtin\",\"name\":\"Встроенная\",\"country\":\"Россия\",\"genre\":\"test\",\"streamUrl\":\"https://example.com/live\",\"verifiedAtUtc\":\"2026-09-23T00:00:00Z\"}]");
                var repository = new SqliteStationRepository(Path.Combine(directory, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
                var player = new FakePlayer();
                using (var viewModel = new MainViewModel(player, repository, new FakeUpdate(repository), NullLogger<MainViewModel>.Instance))
                {
                    viewModel.Initialize(catalog);
                    viewModel.PlayCommand.Execute(null);
                    viewModel.Volume = 41;
                    viewModel.ExitOnClose = true;
                    var requested = false;
                    viewModel.ExitRequested += (sender, args) => requested = true;
                    viewModel.ExitCommand.Execute(null);
                    Assert.True(requested);
                    viewModel.Shutdown();
                    Assert.Equal(PlayerState.Stopped, player.State);
                    Assert.Equal(1, player.StopCalls);
                    Assert.Equal(41, repository.LoadPreferences().Volume);
                    Assert.False(repository.LoadPreferences().CloseToTray);
                }
            }
            finally { Directory.Delete(directory, true); }
        }

        [Fact]
        public void TrayNavigationUsesDisplayedOrderAndSkipsInvalidStreams()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var catalog = Path.Combine(directory, "stations.json");
                File.WriteAllText(catalog, "[" +
                    "{\"id\":\"a\",\"name\":\"A\",\"streamUrl\":\"https://example.com/a\"}," +
                    "{\"id\":\"b\",\"name\":\"B\",\"streamUrl\":\"file:///bad\"}," +
                    "{\"id\":\"c\",\"name\":\"C\",\"streamUrl\":\"https://example.com/c\"}]");
                var repository = new SqliteStationRepository(Path.Combine(directory, "stations.db"), NullLogger<SqliteStationRepository>.Instance);
                var player = new FakePlayer();
                using (var viewModel = new MainViewModel(player, repository, new FakeUpdate(repository), NullLogger<MainViewModel>.Instance))
                {
                    viewModel.Initialize(catalog);
                    viewModel.NextStationCommand.Execute(null);
                    Assert.Equal("c", player.CurrentStation.Id);
                    viewModel.PreviousStationCommand.Execute(null);
                    Assert.Equal("a", player.CurrentStation.Id);
                    viewModel.Stations.Clear();
                    Assert.False(viewModel.NextStationCommand.CanExecute(null));
                }
            }
            finally { Directory.Delete(directory, true); }
        }

        private sealed class FakeUpdate : ICatalogUpdateService
        {
            private readonly IStationRepository _repository;
            public FakeUpdate(IStationRepository repository) { _repository = repository; }
            public Task<CatalogUpdateResult> UpdateAsync(CancellationToken token)
            {
                var station = new RadioStation
                {
                    StationUuid = "22222222-2222-2222-2222-222222222222",
                    Name = "Imported", Country = "US", Genre = "jazz",
                    StreamUrl = "https://example.com/stream",
                    ResolvedUrl = "https://cdn.example.com/stream",
                    VerifiedAtUtc = DateTime.UtcNow
                };
                return Task.FromResult(_repository.UpsertRadioBrowserStations(new[] { station }, 0, DateTime.UtcNow));
            }
        }

        private sealed class FakePlayer : IRadioPlayer
        {
            public event EventHandler<PlayerStateChangedEventArgs> StateChanged;
            public PlayerState State { get; private set; }
            public RadioStation CurrentStation { get; private set; }
            public int Volume { get; private set; } = 70;
            public int PlayCalls { get; private set; }
            public int StopCalls { get; private set; }
            public void Play(RadioStation station)
            {
                PlayCalls++;
                CurrentStation = station;
                State = PlayerState.Playing;
                StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(State, station, null));
            }
            public void Stop()
            {
                StopCalls++;
                State = PlayerState.Stopped;
                StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(State, CurrentStation, null));
            }
            public void SetVolume(int volume) { Volume = volume; }
            public void Dispose() { }
        }

        private sealed class FakeDialogs : IStationDialogs
        {
            public string NextName { get; set; } = "Свой поток";
            public StationDraft Edit(StationDraft initial, bool isNew)
            {
                return new StationDraft
                {
                    Name = NextName,
                    StreamUrl = "https://example.com/live.m3u8",
                    Country = "Россия",
                    Genre = "джаз"
                };
            }
            public bool ConfirmDelete(RadioStation station) => true;
        }
    }
}
