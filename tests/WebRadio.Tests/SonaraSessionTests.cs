using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using WebRadio.App.ViewModels;
using WebRadio.Core.Models;
using WebRadio.Core.Services;
using WebRadio.Infrastructure.Data;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class SonaraSessionTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "SonaraSession.Tests", Guid.NewGuid().ToString("N"));
        private readonly FakePlayer _player = new FakePlayer();
        private readonly Clock _clock = new Clock();
        private MainViewModel Create(bool filterFixture = false, int count = 7)
        {
            Directory.CreateDirectory(_dir); var seed = Path.Combine(_dir, "seed.json");
            File.WriteAllText(seed, JsonConvert.SerializeObject(Enumerable.Range(0, count).Select(i => new RadioStation { Id = "s" + i, Name = "Station " + i, StreamUrl = "https://example.com/" + i,
                Country = filterFixture ? (i % 2 == 0 ? "Россия" : "США") : null,
                Genre = filterFixture ? (i % 2 == 0 ? "rock, pop" : "post-rock") : null,
                Tags = filterFixture ? (i % 2 == 0 ? "rock, pop" : "post-rock") : null })));
            var repo = new SqliteStationRepository(Path.Combine(_dir, "data.db"), NullLogger<SqliteStationRepository>.Instance);
            var vm = new MainViewModel(_player, repo, new Update(), NullLogger<MainViewModel>.Instance, sessionTiming: _clock);
            vm.Initialize(seed); vm.PlayCommand.Execute(null); return vm;
        }
        [Fact]
        public void ExplicitPlayStartsStoppedStationAndDoesNotTogglePlayingStationOff()
        {
            using (var vm = Create())
            {
                vm.StopCommand.Execute(null); var calls = _player.PlayCalls;
                vm.PlayStation(vm.SelectedStation);
                Assert.Equal(calls + 1, _player.PlayCalls); Assert.Equal(PlayerState.Playing, vm.State);
                vm.PlayStation(vm.SelectedStation);
                Assert.Equal(calls + 1, _player.PlayCalls); Assert.Equal(PlayerState.Playing, vm.State);
                var next = vm.Stations[1]; vm.PlayStation(next);
                Assert.Equal(calls + 2, _player.PlayCalls); Assert.Equal(next.Id, _player.CurrentStation.Id);
            }
        }
        [Fact]
        public async Task ResetFiltersRestoresAllOptionsAndWholeCatalog()
        {
            using (var vm = Create(true))
            {
                await vm.ReloadFilterOptionsAsync(); vm.CountryFilter = "Россия"; vm.GenreFilter = "rock"; vm.MinimumBitrate = 128;
                await Wait(() => vm.Stations.Count == 0); Assert.True(vm.HasActiveFilters);
                vm.ResetFiltersCommand.Execute(null);
                await Wait(() => vm.Stations.Count == 7);
                Assert.False(vm.HasActiveFilters); Assert.Equal(0,vm.CountryFilterIndex); Assert.Equal(0,vm.GenreFilterIndex); Assert.Equal(0,vm.MinimumBitrate);
                Assert.Contains("В локальной базе: 7", vm.ResultSummary);
            }
        }
        [Fact]
        public async Task PlaybackMovesAcrossPageBoundaryAndBack()
        {
            using (var vm = Create(count: 701))
            {
                Assert.Equal(300, vm.Stations.Count); Assert.Equal(701, vm.ResultCount);
                var last = vm.Stations.Last(); vm.SelectedStation = last;
                vm.NextStationCommand.Execute(null);
                await Wait(() => vm.PageLabel == "Страница 2 из 3" && _player.CurrentStation?.Id != last.Id &&
                    _player.CompletedStation == _player.CurrentStation?.Id);
                Assert.Equal(vm.Stations.First().Id, _player.CurrentStation.Id);
                Assert.Equal(vm.Stations.First().Id, vm.Database.LoadPreferences().LastStationId);
                vm.PreviousStationCommand.Execute(null);
                await Wait(() => vm.PageLabel == "Страница 1 из 3" && _player.CurrentStation?.Id == last.Id && _player.CompletedStation == last.Id);
            }
        }
        [Fact]
        public async Task FilterChoicesComeFromCatalogAndGenreMatchesWholeTag()
        {
            using (var vm = Create(true))
            {
                await vm.ReloadFilterOptionsAsync();
                Assert.Equal("Все страны", vm.CountryOptions[0].Label);
                Assert.Equal("Все жанры", vm.GenreOptions[0].Label);
                Assert.Equal("Все страны", vm.SelectedCountryOption.Label);
                Assert.Equal("Все жанры", vm.SelectedGenreOption.Label);
                Assert.Contains(vm.CountryOptions, x => Equals(x.Value, "Россия"));
                Assert.Contains(vm.GenreOptions, x => Equals(x.Value, "rock"));
                Assert.Contains(vm.GenreOptions, x => Equals(x.Value, "pop"));
                Assert.Contains(vm.BitrateOptions, x => Equals(x.Value, 128));
                vm.SelectedGenreOption = vm.GenreOptions.Single(x => Equals(x.Value, "rock"));
                await Wait(() => vm.Stations.Count == 4);
                Assert.DoesNotContain(vm.Stations, x => x.Genre == "post-rock");
                vm.CountryFilter = "США";
                await Wait(() => vm.Stations.Count == 0);
                vm.GenreFilter = "";
                await Wait(() => vm.Stations.Count == 3);
            }
        }
        [Fact]
        public void ErrorOffersTenSecondsStopCancelsAndManualSelectionResetsChain()
        {
            using (var vm = Create())
            {
                _player.Emit(PlayerState.Error); Assert.Equal(10, vm.AdvanceSeconds);
                vm.StopCommand.Execute(null); Assert.False(vm.HasPendingAdvance);
                vm.PlayCommand.Execute(null); _player.Emit(PlayerState.Error);
                vm.SelectedStation = vm.Stations[2]; Assert.False(vm.HasPendingAdvance);
                vm.PlayCommand.Execute(null); _player.Emit(PlayerState.Error); Assert.True(vm.HasPendingAdvance);
            }
        }
        [Fact]
        public void AutoAdvanceSkipsFailedStationsAndStopsAfterFiveFailures()
        {
            using (var vm = Create())
            {
                for (var i = 0; i < 5; i++)
                {
                    Assert.Equal("s" + i, _player.CurrentStation.Id); _player.Emit(PlayerState.Error);
                    if (i < 4) { Assert.True(vm.HasPendingAdvance); vm.AdvanceNowCommand.Execute(null); }
                }
                Assert.False(vm.HasPendingAdvance); Assert.Equal(5, _player.PlayCalls);
            }
        }
        [Fact]
        public async Task CountdownUsesDeadlineAcrossSleepAndCanBeCancelled()
        {
            using (var vm = Create())
            {
                _player.Emit(PlayerState.Error); _clock.Advance(TimeSpan.FromSeconds(12));
                await Wait(() => _player.PlayCalls == 2); Assert.Equal("s1", _player.CurrentStation.Id);
                _player.Emit(PlayerState.Error); vm.CancelAdvanceCommand.Execute(null);
                _clock.Advance(TimeSpan.FromSeconds(12)); await Task.Delay(20); Assert.Equal(2, _player.PlayCalls);
            }
        }
        [Fact]
        public async Task SleepTimerConfirmsAtStartAndShutsDownWithoutAnotherConfirmation()
        {
            using (var vm = Create())
            {
                var requested = false; vm.ShutdownRequested += (s, e) => requested = true;
                var confirmations = 0; vm.ShutdownConfirmationRequested += (s, e) => { confirmations++; e.Cancel = false; };
                vm.SleepMinutes = 1; vm.ShutdownAfterSleep = true; vm.StartSleepTimer();
                Assert.Equal(1, confirmations); Assert.False(requested);
                Assert.Contains("выключить Windows", vm.SleepActionLabel);
                vm.ShutdownAfterSleep = false;
                _clock.Advance(TimeSpan.FromMinutes(2)); await Wait(() => requested);
                Assert.Equal(1, confirmations);
                Assert.Equal(PlayerState.Stopped, _player.State); Assert.False(vm.HasPendingAdvance);
            }
        }
        [Fact]
        public async Task ExitCancelsSleepWithoutRequestingShutdown()
        {
            using (var vm = Create())
            {
                var requested = false; vm.ShutdownRequested += (s, e) => requested = true;
                vm.ShutdownConfirmationRequested += (s, e) => e.Cancel = false;
                vm.SleepMinutes = 1; vm.ShutdownAfterSleep = true; vm.StartSleepTimer(); vm.Shutdown();
                _clock.Advance(TimeSpan.FromMinutes(2)); await Task.Delay(20); Assert.False(requested);
            }
        }
        [Fact]
        public async Task RadioOnlyTimerDoesNotConfirmOrBecomeShutdownTimerWhenCheckboxChanges()
        {
            using (var vm = Create())
            {
                var requested = false; var confirmations = 0;
                vm.ShutdownRequested += (s, e) => requested = true;
                vm.ShutdownConfirmationRequested += (s, e) => confirmations++;
                vm.SleepMinutes = 1; vm.StartSleepTimer(); vm.ShutdownAfterSleep = true;
                Assert.Contains("остановить радио", vm.SleepActionLabel);
                _clock.Advance(TimeSpan.FromMinutes(2)); await Wait(() => vm.SleepStatus == "Таймер завершён" && _player.State == PlayerState.Stopped);
                Assert.False(requested); Assert.Equal(0, confirmations);
            }
        }
        [Fact]
        public async Task DeclinedShutdownRestartKeepsExistingRadioTimer()
        {
            using (var vm = Create())
            {
                var requested = false; vm.ShutdownRequested += (s, e) => requested = true;
                vm.SleepMinutes = 1; vm.StartSleepTimer();
                vm.ShutdownAfterSleep = true; vm.SleepMinutes = 10;
                vm.ShutdownConfirmationRequested += (s, e) => e.Cancel = true;
                vm.StartSleepTimer();
                Assert.Contains("остановить радио", vm.SleepActionLabel);
                _clock.Advance(TimeSpan.FromMinutes(2)); await Wait(() => vm.SleepStatus == "Таймер завершён" && _player.State == PlayerState.Stopped);
                Assert.False(requested);
            }
        }
        [Fact]
        public async Task CancelConfirmedTimerPreventsShutdown()
        {
            using (var vm = Create())
            {
                var requested = false; vm.ShutdownRequested += (s, e) => requested = true;
                vm.ShutdownConfirmationRequested += (s, e) => e.Cancel = false;
                vm.SleepMinutes = 1; vm.ShutdownAfterSleep = true; vm.StartSleepTimer(); vm.CancelSleepTimer();
                _clock.Advance(TimeSpan.FromMinutes(2)); await Task.Delay(20);
                Assert.False(requested); Assert.Equal(PlayerState.Playing, _player.State); Assert.Equal("", vm.SleepActionLabel);
            }
        }
        [Fact]
        public async Task ShutdownTimerCannotStartWithoutConfirmationHandler()
        {
            using (var vm = Create())
            {
                var requested = false; vm.ShutdownRequested += (s, e) => requested = true;
                vm.SleepMinutes = 1; vm.ShutdownAfterSleep = true; vm.StartSleepTimer();
                _clock.Advance(TimeSpan.FromMinutes(2)); await Task.Delay(20);
                Assert.False(requested); Assert.Equal(PlayerState.Playing, _player.State); Assert.Equal("", vm.SleepActionLabel);
            }
        }
        [Fact]
        public void DisabledAutoNextAndFiniteMediaDoNotScheduleTransition()
        {
            using (var vm = Create())
            {
                vm.AutoNext = false; _player.Emit(PlayerState.Error); Assert.False(vm.HasPendingAdvance);
                vm.AutoNext = true; vm.PlayCommand.Execute(null); _player.Emit(PlayerState.Ended); Assert.False(vm.HasPendingAdvance);
            }
        }
        [Fact]
        public void CustomFavoriteLosesOldGroupsAndPreferredUrlWhenEdited()
        {
            using (var vm = Create())
            {
                var db = vm.Database;
                var draft = new StationDraft { Name="Test", StreamUrl="https://example.org/main", AddToFavorites=true };
                draft.AlternateUrls.Add("https://example.org/alt");
                var station = db.AddCustomStation(draft);
                var favorites = db.Search("", StationSection.Favorites);
                Assert.Equal(2, Assert.Single(favorites).GetStreamUrls().Count);
                var groups = db.ReadGroups();
                groups["Night"] = new System.Collections.Generic.List<string> { StationTransferService.LibraryId(station) };
                db.SaveGroups(groups);
                db.RememberStream(station.Id,draft.AlternateUrls[0]);
                draft.AlternateUrls.Clear();
                db.UpdateCustomStation(station.Id,draft);
                Assert.True(string.IsNullOrEmpty(db.PreferredStream(station.Id)));
                db.SetFavorite(station.Id,false);
                Assert.Empty(db.ReadGroups()["Night"]);
            }
        }

        [Fact]
        public void ReimportRestoresLocalFavoriteWithoutDuplicatingStation()
        {
            using (var vm = Create(true))
            {
                var db = vm.Database;
                var row = db.AddCustomStation(new StationDraft {Name="Private FM", StreamUrl="https://example.org/live"});
                row.IsFavorite = true;
                var copy = StationTransferService.ParseJson(db.ExportSonaraBackup(new[]{row}));
                Assert.Equal(1,db.CountDuplicates(copy));
                Assert.Equal(0,db.ImportSonara(copy).Added);
                Assert.Contains(db.Search("",StationSection.Favorites), s=>s.Id==row.Id);
                Assert.Empty(db.UnresolvedFavorites());
                db.RememberStream(row.Id,row.StreamUrl);
                Assert.Equal(row.StreamUrl,db.PreferredStream(row.Id));
            }
        }

        [Fact]
        public void LibraryAndListeningRoundTrip()
        {
            using (var vm = Create(true))
            {
                var db = vm.Database;
                Assert.Equal(4, db.Browse("ROCK, POP", StationSection.All, "", "", 0, 0, 0).Total);
                var preview = StationTransferService.ParseJson(@"{""version"":3,""favorites"":[""b"",""a""],""customStations"":[],""savedStations"":[],""streamOverrides"":[],""groups"":[{""name"":""Jazz"",""ids"":[""a"",""b"",""bad""]}]}");
                db.ImportSonara(preview);
                var restored = StationTransferService.ParseJson(db.ExportSonaraBackup(Array.Empty<RadioStation>()));
                Assert.Equal(new[]{"a","b"},restored.Groups["Jazz"]);
                Assert.Equal(new[]{"b","a"},restored.FavoriteUuids);
                db.Listen(vm.SelectedStation,65,false);
                Assert.Contains("1 мин 5 с",db.Statistics());
                Assert.Contains("запусков 1",db.Statistics());
                Assert.DoesNotContain("запусков",db.Statistics(true));
            }
        }
        [Fact]
        public void PlsPairsTitlesByNumberAndRejectsHlsSegments()
        {
            var rows = StationTransferService.ParsePls("[playlist]\nFile2=https://x.org/b\nTitle1=First\nFile1=https://x.org/a?q=1").Stations;
            Assert.Equal("First",rows[0].Name);
            Assert.Equal(rows.Select(s=>s.StreamUrl), StationTransferService.ParsePls(StationTransferService.ExportPls(rows)).Stations.Select(s=>s.StreamUrl));
            Assert.Equal("https://x.org/a?q=1",rows[0].StreamUrl);
            Assert.Throws<InvalidDataException>(() => StationTransferService.ParseM3u("#EXTM3U\n#EXT-X-TARGETDURATION:3"));
        }
        [Fact]
        public async Task SearchRestoresPlayingSelectionWithoutRestart()
        {
            using (var vm = Create())
            {
                var station = _player.CurrentStation;
                var calls = _player.PlayCalls;
                vm.SearchText = "nothing-matches";
                await Wait(() => vm.Stations.Count == 0);
                vm.SearchText = "";
                await Wait(() => vm.SelectedStation?.Id == station.Id);
                Assert.Equal(calls, _player.PlayCalls);
            }
        }

        [Fact]
        public void InvalidStreamCannotInterruptPlayback()
        {
            using (var vm = Create())
            {
                var calls = _player.PlayCalls;
                vm.PlayStation(new RadioStation { StreamUrl = "https://user:pass@example.org/a" });
                Assert.Equal(calls, _player.PlayCalls);
                vm.PlayStation(new RadioStation { Id = "alternate", StreamUrl = "invalid", StreamUrls = { "https://example.org/ok" } });
                Assert.Equal(calls + 1, _player.PlayCalls);
            }
        }

        private static async Task Wait(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++) await Task.Delay(10);
            Assert.True(done());
        }
        private sealed class Update : ICatalogUpdateService
        { public Task<CatalogUpdateResult> UpdateAsync(CancellationToken token) => Task.FromResult(new CatalogUpdateResult()); }
        private sealed class Clock : ISessionTiming
        {
            public DateTime UtcNow { get; private set; } = new DateTime(2026, 10, 3, 0, 0, 0, DateTimeKind.Utc);
            private TaskCompletionSource<bool> _pending;
            public Task DelayAsync(TimeSpan duration, CancellationToken token)
            {
                _pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var pending = _pending; token.Register(() => pending.TrySetCanceled()); return pending.Task;
            }
            public void Advance(TimeSpan duration) { UtcNow += duration; _pending?.TrySetResult(true); }
        }
        private sealed class FakePlayer : IRadioPlayer
        {
            public event EventHandler<PlayerStateChangedEventArgs> StateChanged;
            public PlayerState State { get; private set; }
            public RadioStation CurrentStation { get; private set; }
            public int Volume => 70;
            public string CompletedStation { get; private set; }
            public int PlayCalls { get; private set; }
            public void Play(RadioStation station) { CurrentStation = station; PlayCalls++; Emit(PlayerState.Playing); CompletedStation = station.Id; }
            public void Stop() => Emit(PlayerState.Stopped);
            public void Emit(PlayerState state) { State = state; StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(state, CurrentStation, null)); }
            public void SetVolume(int value) { }
            public void Dispose() { }
        }
        public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    }
}
