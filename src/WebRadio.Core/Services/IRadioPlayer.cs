using System;
using WebRadio.Core.Models;

namespace WebRadio.Core.Services
{
    public interface IRadioPlayer : IDisposable
    {
        event EventHandler<PlayerStateChangedEventArgs> StateChanged;

        PlayerState State { get; }
        RadioStation CurrentStation { get; }
        int Volume { get; }

        void Play(RadioStation station);
        void Stop();
        void SetVolume(int volume);
    }
}
