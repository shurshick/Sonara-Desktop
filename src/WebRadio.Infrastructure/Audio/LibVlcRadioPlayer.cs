using System;
using LibVLCSharp.Shared;
using Microsoft.Extensions.Logging;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.Infrastructure.Audio
{
    public sealed class LibVlcRadioPlayer : IRadioPlayer
    {
        private readonly object _sync = new object();
        private readonly IUiDispatcher _dispatcher;
        private readonly ILogger<LibVlcRadioPlayer> _logger;
        private readonly LibVLC _libVlc;
        private readonly MediaPlayer _mediaPlayer;
        private Media _currentMedia;
        private bool _disposed;
        private bool _manualStop;
        private bool _ignoreStoppedUntilPlaying;
        private bool _buffering;

        private readonly int _networkCachingMilliseconds;

        public LibVlcRadioPlayer(IUiDispatcher dispatcher, ILogger<LibVlcRadioPlayer> logger, RadioPlayerOptions options)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            _networkCachingMilliseconds = Math.Max(300, Math.Min(10000, options.NetworkCachingMilliseconds));

            LibVLCSharp.Shared.Core.Initialize();
            _libVlc = new LibVLC(false, "--no-video", "--network-caching=" + _networkCachingMilliseconds);
            _mediaPlayer = new MediaPlayer(_libVlc);
            _mediaPlayer.Opening += OnOpening;
            _mediaPlayer.Buffering += OnBuffering;
            _mediaPlayer.Playing += OnPlaying;
            _mediaPlayer.Stopped += OnStopped;
            _mediaPlayer.EndReached += OnEndReached;
            _mediaPlayer.EncounteredError += OnEncounteredError;
            SetVolume(options.InitialVolume);
        }

        public event EventHandler<PlayerStateChangedEventArgs> StateChanged;

        public PlayerState State { get; private set; } = PlayerState.Stopped;
        public RadioStation CurrentStation { get; private set; }
        public string Track => _currentMedia?.Meta(MetadataType.NowPlaying);
        public int Volume { get; private set; }

        public void Play(RadioStation station)
        {
            if (station == null)
            {
                throw new ArgumentNullException(nameof(station));
            }

            var playableUrl = string.IsNullOrWhiteSpace(station.ResolvedUrl) ? station.StreamUrl : station.ResolvedUrl;
            if (!Uri.TryCreate(playableUrl, UriKind.Absolute, out var streamUri) ||
                (streamUri.Scheme != Uri.UriSchemeHttp && streamUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("У станции указан некорректный URL потока.", nameof(station));
            }

            lock (_sync)
            {
                ThrowIfDisposed();
                ReleaseCurrentMedia(stopPlayer: true);

                CurrentStation = station;
                _manualStop = false;
                _ignoreStoppedUntilPlaying = true;
                _buffering = false;
                State = PlayerState.Connecting;
                RaiseStateChanged(null);

                try
                {
                    _currentMedia = new Media(_libVlc, streamUri);
                    _currentMedia.AddOption(":network-caching=" + _networkCachingMilliseconds);
                    _mediaPlayer.Media = _currentMedia;
                    if (!_mediaPlayer.Play())
                    {
                        ReleaseCurrentMedia(stopPlayer: false);
                        State = PlayerState.Error;
                        RaiseStateChanged("LibVLC не смог запустить поток.");
                    }
                }
                catch (Exception ex)
                {
                    ReleaseCurrentMedia(stopPlayer: false);
                    State = PlayerState.Error;
                    _logger.LogError("Не удалось запустить станцию {StationId}: {ErrorType}", station.Id, ex.GetType().Name);
                    RaiseStateChanged("Не удалось открыть аудиопоток.");
                }
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                ThrowIfDisposed();
                ReleaseCurrentMedia(stopPlayer: true);
                State = PlayerState.Stopped;
                RaiseStateChanged(null);
            }
        }

        public void SetVolume(int volume)
        {
            lock (_sync)
            {
                ThrowIfDisposed();
                Volume = Math.Max(0, Math.Min(100, volume));
                _mediaPlayer.Volume = Volume;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _mediaPlayer.Opening -= OnOpening;
                _mediaPlayer.Buffering -= OnBuffering;
                _mediaPlayer.Playing -= OnPlaying;
                _mediaPlayer.Stopped -= OnStopped;
                _mediaPlayer.EndReached -= OnEndReached;
                _mediaPlayer.EncounteredError -= OnEncounteredError;
                ReleaseCurrentMedia(stopPlayer: true);
                _mediaPlayer.Dispose();
                _libVlc.Dispose();
                _disposed = true;
            }
        }

        private void OnOpening(object sender, EventArgs eventArgs)
        {
            QueueNativeEvent(() =>
            {
            lock (_sync) if (!_manualStop && _currentMedia != null &&
                (_currentMedia.State == VLCState.Opening || _currentMedia.State == VLCState.Buffering))
                PublishState(PlayerState.Connecting, null);
            });
        }

        private void OnPlaying(object sender, EventArgs eventArgs)
        {
            QueueNativeEvent(() =>
            {
            lock (_sync)
            {
                if (_manualStop || _currentMedia == null || _currentMedia.State != VLCState.Playing) return;
                _ignoreStoppedUntilPlaying = false;
                _buffering = false;
                PublishState(PlayerState.Playing, null);
            }
            });
        }

        private void OnStopped(object sender, EventArgs eventArgs)
        {
            QueueNativeEvent(() =>
            {
            lock (_sync) if (!_manualStop && !_ignoreStoppedUntilPlaying && _currentMedia != null &&
                (_currentMedia.State == VLCState.Stopped || _currentMedia.State == VLCState.Ended))
                PublishState(_currentMedia.State == VLCState.Ended && _currentMedia.Duration > 0 ? PlayerState.Ended : PlayerState.Stopped, null);
            });
        }

        private void OnBuffering(object sender, MediaPlayerBufferingEventArgs args)
        {
            QueueNativeEvent(() =>
            {
            lock (_sync)
            {
                if (_manualStop || _currentMedia == null) return;
                if (args.Cache < 100 && !_buffering) { _buffering = true; PublishState(PlayerState.Connecting, null); }
                else if (args.Cache >= 100 && _buffering) { _buffering = false; if (_mediaPlayer.IsPlaying) PublishState(PlayerState.Playing, null); }
            }
            });
        }

        private void OnEndReached(object sender, EventArgs eventArgs)
        {
            QueueNativeEvent(() =>
            {
            lock (_sync) if (!_manualStop && _currentMedia != null)
                PublishState(_currentMedia.Duration > 0 ? PlayerState.Ended : PlayerState.Stopped, null);
            });
        }

        private void OnEncounteredError(object sender, EventArgs eventArgs)
        {
            QueueNativeEvent(() =>
            {
            lock (_sync)
            {
                if (_manualStop || _currentMedia == null || _currentMedia.State != VLCState.Error) return;
                _logger.LogWarning("LibVLC сообщил об ошибке потока станции {StationId}", CurrentStation?.Id);
                PublishState(PlayerState.Error, "Поток недоступен или соединение было прервано.");
            }
            });
        }

        // VLC Stop waits for native callbacks. Never take _sync or call VLC from those callbacks.
        // Capture the media so queued events from an old attempt cannot update a new one.
        private void QueueNativeEvent(Action action)
        {
            var media = _currentMedia;
            _dispatcher.Post(() =>
            {
                lock (_sync)
                {
                    if (_disposed || _manualStop || media == null || !ReferenceEquals(media, _currentMedia)) return;
                    action();
                }
            });
        }

        private void PublishState(PlayerState state, string errorMessage)
        {
            State = state;
            var station = CurrentStation;
            _dispatcher.Post(() => StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(state, station, errorMessage)));
        }

        private void RaiseStateChanged(string errorMessage)
        {
            StateChanged?.Invoke(this, new PlayerStateChangedEventArgs(State, CurrentStation, errorMessage));
        }

        private void ReleaseCurrentMedia(bool stopPlayer)
        {
            _manualStop = true;
            if (stopPlayer && _mediaPlayer.IsPlaying)
            {
                _mediaPlayer.Stop();
            }

            _mediaPlayer.Media = null;
            _currentMedia?.Dispose();
            _currentMedia = null;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(LibVlcRadioPlayer));
            }
        }
    }
}
