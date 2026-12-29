using System;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Playback;
using WebRadio.App.ViewModels;

namespace WebRadio.App.Services
{
    // LibVLC owns audio. This player only exposes the session to Windows.
    internal sealed class MediaSession : IDisposable
    {
        private readonly MediaPlayer _host;
        private readonly SystemMediaTransportControls _controls;
        private readonly MainViewModel _model;
        private readonly Dispatcher _dispatcher;
        private string _station, _track;
        private bool _disposed;

        public MediaSession(MainViewModel model, Dispatcher dispatcher)
        {
            _model = model;
            _dispatcher = dispatcher;
            _host = new MediaPlayer();
            try
            {
                _host.CommandManager.IsEnabled = false;
                _controls = _host.SystemMediaTransportControls;
                _controls.IsPlayEnabled = _controls.IsStopEnabled = _controls.IsPauseEnabled = true;
                _controls.IsNextEnabled = _controls.IsPreviousEnabled = true;
                _controls.ButtonPressed += Pressed;
                _controls.IsEnabled = true;
            }
            catch { _host.Dispose(); throw; }
        }

        private void Pressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            var button = args.Button;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                var command = button == SystemMediaTransportControlsButton.Next ? _model.NextStationCommand :
                    button == SystemMediaTransportControlsButton.Previous ? _model.PreviousStationCommand :
                    button == SystemMediaTransportControlsButton.Play && !_model.IsPlaying ? _model.PlayCommand :
                    button == SystemMediaTransportControlsButton.Stop || button == SystemMediaTransportControlsButton.Pause ? _model.StopCommand : null;
                if (command?.CanExecute(null) == true) command.Execute(null);
            }));
        }

        public void Update(string station, string track, bool playing)
        {
            var state = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Stopped;
            if (_station != station || _track != track)
            {
                var info = _controls.DisplayUpdater;
                info.Type = MediaPlaybackType.Music;
                info.MusicProperties.Title = string.IsNullOrEmpty(track) ? station : track;
                info.MusicProperties.Artist = string.IsNullOrEmpty(track) ? "Sonara" : station;
                info.Update();
                _station = station;
                _track = track;
            }
            if (_controls.PlaybackStatus != state) _controls.PlaybackStatus = state;
        }

        public void Dispose()
        {
            _disposed = true;
            try { _controls.ButtonPressed -= Pressed; _controls.IsEnabled = false; }
            finally { _host.Dispose(); }
        }
    }
}
