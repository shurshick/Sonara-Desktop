using System;

namespace WebRadio.Core.Models
{
    public sealed class PlayerStateChangedEventArgs : EventArgs
    {
        public PlayerStateChangedEventArgs(PlayerState state, RadioStation station, string errorMessage, int reconnectAttempt = 0)
        {
            State = state;
            Station = station;
            ErrorMessage = errorMessage;
            ReconnectAttempt = reconnectAttempt;
        }

        public PlayerState State { get; }
        public RadioStation Station { get; }
        public string ErrorMessage { get; }
        public int ReconnectAttempt { get; }
    }
}
