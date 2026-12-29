using System;
using System.Threading;
using System.Threading.Tasks;

namespace WebRadio.Infrastructure.Audio
{
    public interface IReconnectDelay
    {
        Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken);
    }

    public sealed class ReconnectDelay : IReconnectDelay
    {
        public Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
    }
}
