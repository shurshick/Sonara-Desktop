using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using WebRadio.Core.Models;
using WebRadio.Core.Services;
using WebRadio.Infrastructure.Audio;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class ResilientRadioPlayerTests
    {
        private static readonly RadioStation First = new RadioStation { Id = "first", Name = "First", StreamUrl = "https://example.com/a" };
        private static readonly RadioStation Second = new RadioStation { Id = "second", Name = "Second", StreamUrl = "https://example.com/b" };

        [Fact]
        public void BufferingAfterRetryUsesFifteenSecondsAndRecovers()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                inner.Emit(PlayerState.Error);
                delays.Advance(TimeSpan.FromMilliseconds(1500));
                WaitUntil(() => inner.PlayCalls == 2 && delays.HasActive(TimeSpan.FromSeconds(12)));
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Connecting);
                Assert.Equal(PlayerState.Connecting, player.State);
                Assert.True(delays.HasActive(TimeSpan.FromSeconds(15)));
                delays.Advance(TimeSpan.FromSeconds(15));
                WaitUntil(() => player.State == PlayerState.Reconnecting);
            }
        }

        [Fact]
        public void InitialConnectionTimeoutUsesBoundedRetries()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                delays.Advance(TimeSpan.FromSeconds(12));
                WaitUntil(() => player.State == PlayerState.Reconnecting);
                Assert.Equal(1, inner.PlayCalls);
                Assert.Equal(1, inner.StopCalls);
            }
        }

        [Fact]
        public void LostStreamReconnectsSuccessfully()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Error);
                Assert.Equal(PlayerState.Reconnecting, player.State);
                delays.Advance(TimeSpan.FromMilliseconds(1500));
                WaitUntil(() => inner.PlayCalls == 2);
                inner.Emit(PlayerState.Playing);
                Assert.Equal(PlayerState.Playing, player.State);
            }
        }

        [Fact]
        public void TwoFailedRetriesEndInError()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Error);
                foreach (var seconds in new[] { 1.5, 3.0 })
                {
                    var expected = inner.PlayCalls + 1;
                    delays.Advance(TimeSpan.FromSeconds(seconds));
                    WaitUntil(() => inner.PlayCalls == expected);
                    inner.Emit(PlayerState.Error);
                }
                Assert.Equal(PlayerState.Error, player.State);
                Assert.Equal(3, inner.PlayCalls);
            }
        }

        [Fact]
        public void StopCancelsPendingReconnect()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Stopped);
                player.Stop();
                Assert.False(delays.HasActive(TimeSpan.FromMilliseconds(1500)));
                Assert.Equal(PlayerState.Stopped, player.State);
                Assert.Equal(1, inner.PlayCalls);
            }
        }

        [Fact]
        public void SwitchingStationCancelsOldRetry()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Error);
                player.Play(Second);
                Assert.False(delays.HasActive(TimeSpan.FromMilliseconds(1500)));
                Assert.Equal("second", inner.CurrentStation.Id);
                Assert.Equal(2, inner.PlayCalls);
            }
        }

        [Fact]
        public void DisablingReconnectReportsErrorImmediately()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.AutoReconnect = false;
                player.Play(First);
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Error);
                Assert.Equal(PlayerState.Error, player.State);
                Assert.False(delays.HasActive(TimeSpan.FromMilliseconds(1500)));
            }
        }

        [Fact]
        public void TurningOffReconnectCancelsAlreadyScheduledAttempt()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                inner.Emit(PlayerState.Playing);
                inner.Emit(PlayerState.Error);
                Assert.True(delays.HasActive(TimeSpan.FromMilliseconds(1500)));
                player.AutoReconnect = false;
                Assert.False(delays.HasActive(TimeSpan.FromMilliseconds(1500)));
                Assert.Equal(PlayerState.Error, player.State);
                Assert.Equal(1, inner.PlayCalls);
            }
        }

        private static ResilientRadioPlayer Create(FakePlayer player, ManualDelay delays) =>
            new ResilientRadioPlayer(player, delays, new ImmediateDispatcher(), NullLogger<ResilientRadioPlayer>.Instance);

        [Fact]
        public void SixUrlsEachGetAnInitialAttemptAndTwoRetries()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(new RadioStation { Id = "multi", Name = "Multi", StreamUrls = Enumerable.Range(0, 6).Select(i => "https://example.com/" + i).ToList() });
                for (var i = 0; i < 18; i++)
                {
                    Assert.Equal("https://example.com/" + (i / 3), inner.CurrentStation.StreamUrl);
                    inner.Emit(PlayerState.Error);
                    if (i == 17) break;
                    var count = inner.PlayCalls;
                    delays.Advance(TimeSpan.FromSeconds(i % 3 == 1 ? 3 : 1.5));
                    WaitUntil(() => inner.PlayCalls == count + 1 && delays.HasActive(TimeSpan.FromSeconds(12)));
                }
                Assert.Equal(18, inner.PlayCalls); Assert.Equal(PlayerState.Error, player.State);
            }
        }
        [Fact]
        public void BriefSuccessfulPlaybackDoesNotResetRetryBudget()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First);
                for (var i = 0; i < 3; i++)
                {
                    inner.Emit(PlayerState.Playing); inner.Emit(PlayerState.Error);
                    if (i == 2) break;
                    var count = inner.PlayCalls; delays.Advance(TimeSpan.FromSeconds(i == 0 ? 1.5 : 3));
                    WaitUntil(() => inner.PlayCalls == count + 1 && delays.HasActive(TimeSpan.FromSeconds(12)));
                }
                Assert.Equal(PlayerState.Error, player.State); Assert.Equal(3, inner.PlayCalls);
            }
        }
        [Fact]
        public void FiniteMediaEndDoesNotReconnect()
        {
            var inner = new FakePlayer(); var delays = new ManualDelay();
            using (var player = Create(inner, delays))
            {
                player.Play(First); inner.Emit(PlayerState.Playing); inner.Emit(PlayerState.Ended);
                Assert.Equal(PlayerState.Ended, player.State); Assert.False(delays.HasActive(TimeSpan.FromSeconds(1.5)));
            }
        }

        private static void WaitUntil(Func<bool> predicate) => Assert.True(SpinWait.SpinUntil(predicate, 1000));

        private sealed class ImmediateDispatcher : IUiDispatcher
        {
            public void Post(Action action) => action();
        }

        private sealed class ManualDelay : IReconnectDelay
        {
            private readonly List<Item> _items = new List<Item>();
            private readonly object _sync = new object();
            public Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
            {
                var item = new Item { Delay = delay, Token = cancellationToken,
                    Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) };
                cancellationToken.Register(() => item.Completion.TrySetCanceled());
                lock (_sync) _items.Add(item);
                return item.Completion.Task;
            }
            public bool HasActive(TimeSpan delay)
            {
                lock (_sync) return _items.Any(i => i.Delay == delay && !i.Token.IsCancellationRequested && !i.Completion.Task.IsCompleted);
            }
            public void Advance(TimeSpan delay)
            {
                Item item;
                lock (_sync) item = _items.FirstOrDefault(i => i.Delay == delay && !i.Token.IsCancellationRequested && !i.Completion.Task.IsCompleted);
                Assert.NotNull(item);
                item.Completion.TrySetResult(true);
            }
            private sealed class Item
            {
                public TimeSpan Delay;
                public CancellationToken Token;
                public TaskCompletionSource<bool> Completion;
            }
        }

        private sealed class FakePlayer : IRadioPlayer
        {
            public event EventHandler<PlayerStateChangedEventArgs> StateChanged;
            public PlayerState State { get; private set; } = PlayerState.Stopped;
            public RadioStation CurrentStation { get; private set; }
            public int Volume { get; private set; } = 70;
            public int PlayCalls { get; private set; }
            public int StopCalls { get; private set; }
            public void Play(RadioStation station)
            {
                CurrentStation = station;
                PlayCalls++;
                Emit(PlayerState.Connecting);
            }
            public void Emit(PlayerState state)
            {
                State = state;
                StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(state, CurrentStation, null));
            }
            public void Stop() { StopCalls++; Emit(PlayerState.Stopped); }
            public void SetVolume(int volume) { Volume = volume; }
            public void Dispose() { }
        }
    }
}
