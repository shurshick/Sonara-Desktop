using System;
using System.Linq;
using System.Collections.Generic;
using WebRadio.Infrastructure.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Audio
{
    // Owns the retry policy; the LibVLC adapter remains the single native player.
    public sealed class ResilientRadioPlayer : IRadioPlayer, IReconnectSettings
    {
        private static readonly TimeSpan[] RetryDelays =
        { TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(3) };
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan BufferTimeout = TimeSpan.FromSeconds(15);
        private readonly IRadioPlayer _inner;
        private readonly IReconnectDelay _delay;
        private readonly IUiDispatcher _dispatcher;
        private readonly ILogger<ResilientRadioPlayer> _logger;
        private CancellationTokenSource _pending;
        private long _generation;
        private bool _active;
        private bool _everPlayed;
        private CancellationTokenSource _stable;
        private System.Collections.Generic.IReadOnlyList<string> _urls;
        private int _address;
        private RadioStation _attemptStation;
        private bool _stopping;
        private bool _retryWaiting;
        private bool _disposed;
        private bool _autoReconnect = true;
        private int _attempt;

        public ResilientRadioPlayer(IRadioPlayer inner, IReconnectDelay delay, IUiDispatcher dispatcher,
            ILogger<ResilientRadioPlayer> logger, SqliteStationRepository library = null)
        {
            _library = library;
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _delay = delay ?? throw new ArgumentNullException(nameof(delay));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _inner.StateChanged += OnInnerStateChanged;
        }

        public event EventHandler<PlayerStateChangedEventArgs> StateChanged;
        public bool AutoReconnect
        {
            get => _autoReconnect;
            set
            {
                _autoReconnect = value;
                if (!value && State == PlayerState.Reconnecting)
                {
                    CancelPending();
                    _active = false;
                    StopInner();
                    Publish(PlayerState.Error, "Автоматическое переподключение выключено.");
                }
            }
        }
        public PlayerState State { get; private set; } = PlayerState.Stopped;
        public RadioStation CurrentStation { get; private set; }
        public string ActiveUrl => _active ? _attemptStation?.StreamUrl : null;
        public string Track => (_inner as LibVlcRadioPlayer)?.Track;
        private readonly SqliteStationRepository _library;
        private string _preferred;

        public void ForgetAddress(string id)
        {
            if (CurrentStation?.Id == id) _preferred = null;
            Remember(id, "");
        }

        private void Remember(string id, string url)
        {
            try { _library?.RememberStream(id, url); }
            catch (System.Data.SQLite.SQLiteException ex) { _logger.LogWarning(ex, "Не удалось сохранить выбор потока"); }
        }

        public int Volume => _inner.Volume;

        public void Play(RadioStation station)
        {
            if (station == null) throw new ArgumentNullException(nameof(station));
            ThrowIfDisposed();
            if (_active && CurrentStation?.Id != station.Id)
                _logger.LogInformation("Переключение станции {PreviousId} → {NextId}", CurrentStation?.Id, station.Id);
            CancelPending();
            _generation++;
            _active = true;
            _everPlayed = false;
            _attempt = 0;
            _address = 0;
            _urls = station.GetStreamUrls();
            _preferred = null;
            if (_urls.Count > 1)
            {
                try { _preferred = _library?.PreferredStream(station.Id); }
                catch (System.Data.SQLite.SQLiteException ex) { _logger.LogWarning(ex, "Не удалось прочитать выбор потока"); }
                if (_urls.Contains(_preferred))
                    _urls = _urls.OrderByDescending(url => url == _preferred).ToArray();
            }
            if (_urls.Count == 0) throw new ArgumentException("Нет допустимых адресов потока.");
            CurrentStation = station;
            Publish(PlayerState.Connecting, null);
            _logger.LogInformation("Начало подключения к станции {StationId}", station.Id);
            StartInner(_generation);
        }

        public void Stop()
        {
            ThrowIfDisposed();
            CancelPending();
            _generation++;
            _active = false;
            StopInner();
            Publish(PlayerState.Stopped, null);
            _logger.LogInformation("Ручная остановка станции {StationId}", CurrentStation?.Id);
        }

        public void SetVolume(int volume) => _inner.SetVolume(volume);

        private void StartInner(long generation)
        {
            if (!_active || generation != _generation) return;
            try
            {
                _attemptStation = CurrentStation.WithStreamUrl(_urls[_address]);
                _inner.Play(_attemptStation);
                if (_active && generation == _generation && _pending == null &&
                    State != PlayerState.Playing && State != PlayerState.Error)
                    ArmTimeout(generation, ConnectTimeout);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ошибка запуска станции {StationId}", CurrentStation?.Id);
                FailOrRetry(generation, "Не удалось открыть поток.");
            }
        }

        private void ArmTimeout(long generation, TimeSpan timeout)
        {
            CancelPending();
            var pending = _pending = new CancellationTokenSource();
            _ = AwaitTimeout(generation, timeout, pending.Token);
        }

        private async Task AwaitTimeout(long generation, TimeSpan timeout, CancellationToken token)
        {
            try
            {
                await _delay.WaitAsync(timeout, token).ConfigureAwait(false);
                _dispatcher.Post(() =>
                {
                    if (token.IsCancellationRequested || !_active || generation != _generation || State == PlayerState.Playing) return;
                    _logger.LogWarning("Тайм-аут подключения станции {StationId}", CurrentStation?.Id);
                    FailOrRetry(generation, $"Поток не ответил за {timeout.TotalSeconds:0} секунд.");
                });
            }
            catch (OperationCanceledException) { }
        }

        private void OnInnerStateChanged(object sender, PlayerStateChangedEventArgs e)
        {
            if (_stopping || _retryWaiting || !_active || !ReferenceEquals(e.Station, _attemptStation)) return;
            var generation = _generation;
            switch (e.State)
            {
                case PlayerState.Connecting:
                    if (State == PlayerState.Playing)
                    {
                        ArmTimeout(generation, BufferTimeout);
                        Publish(PlayerState.Connecting, null);
                    }
                    else if (_attempt == 0) Publish(PlayerState.Connecting, null);
                    break;
                case PlayerState.Playing:
                    CancelPending();
                    if (_urls.Count > 1 && _preferred != _urls[_address])
                    {
                        _preferred = _urls[_address];
                        Remember(CurrentStation.Id, _preferred);
                    }
                    _everPlayed = true;
                    ArmStable(generation);
                    Publish(PlayerState.Playing, null);
                    _logger.LogInformation("Успешное подключение станции {StationId}", CurrentStation?.Id);
                    break;
                case PlayerState.Error:
                    _logger.LogWarning("Потеря потока станции {StationId}", CurrentStation?.Id);
                    FailOrRetry(generation, "Поток недоступен.");
                    break;
                case PlayerState.Ended:
                    CancelPending();
                    _active = false;
                    Publish(PlayerState.Ended, null);
                    break;
                case PlayerState.Stopped:
                    if (_everPlayed && State == PlayerState.Playing)
                    {
                        _logger.LogWarning("Поток станции {StationId} неожиданно завершился", CurrentStation?.Id);
                        FailOrRetry(generation, "Соединение прервано.");
                    }
                    break;
            }
        }

        private void FailOrRetry(long generation, string message)
        {
            if (!_active || generation != _generation) return;
            CancelPending();
            StopInner();
            if (AutoReconnect && (_attempt < RetryDelays.Length || _address + 1 < _urls.Count))
            {
                if (_attempt >= RetryDelays.Length) { _address++; _attempt = 0; }
                else _attempt++;
                var attempt = _attempt;
                var pending = _pending = new CancellationTokenSource();
                _retryWaiting = true;
                Publish(PlayerState.Reconnecting, null);
                _logger.LogInformation("Попытка переподключения {Attempt} из 2 к станции {StationId}", attempt, CurrentStation?.Id);
                _ = AwaitRetry(generation, attempt, pending.Token);
            }
            else
            {
                _active = false;
                Publish(PlayerState.Error, message);
                if (_attempt > 0)
                    _logger.LogWarning("Исчерпаны попытки переподключения станции {StationId}", CurrentStation?.Id);
            }
        }

        private async Task AwaitRetry(long generation, int attempt, CancellationToken token)
        {
            try
            {
                await _delay.WaitAsync(attempt == 0 ? RetryDelays[0] : RetryDelays[attempt - 1], token).ConfigureAwait(false);
                _dispatcher.Post(() =>
                {
                    if (token.IsCancellationRequested || !_active || generation != _generation || _attempt != attempt) return;
                    CancelPending();
                    StartInner(generation);
                });
            }
            catch (OperationCanceledException) { }
        }

        private void StopInner()
        {
            _stopping = true;
            try { _inner.Stop(); } finally { _stopping = false; }
        }

        private void ArmStable(long generation)
        {
            _stable?.Cancel(); _stable?.Dispose();
            _stable = new CancellationTokenSource();
            _ = AwaitStable(generation, _stable.Token);
        }
        private async Task AwaitStable(long generation, CancellationToken token)
        {
            try
            {
                await _delay.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                _dispatcher.Post(() => { if (!token.IsCancellationRequested && _active && generation == _generation && State == PlayerState.Playing) _attempt = 0; });
            }
            catch (OperationCanceledException) { }
        }

        private void Publish(PlayerState state, string message)
        {
            State = state;
            StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(state, CurrentStation, message, _attempt));
        }

        private void CancelPending()
        {
            _retryWaiting = false;
            _stable?.Cancel();
            _stable?.Dispose();
            _stable = null;
            _pending?.Cancel();
            _pending?.Dispose();
            _pending = null;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ResilientRadioPlayer));
        }

        public void Dispose()
        {
            if (_disposed) return;
            CancelPending();
            _generation++;
            _active = false;
            _inner.StateChanged -= OnInnerStateChanged;
            _inner.Dispose();
            _disposed = true;
        }
    }
}
