using System;
using System.Threading;
using System.Threading.Tasks;
using WebRadio.Core.Services;
namespace WebRadio.Infrastructure.Audio
{
    public sealed class SessionTiming : ISessionTiming
    {
        public DateTime UtcNow => DateTime.UtcNow;
        public Task DelayAsync(TimeSpan duration, CancellationToken token) => Task.Delay(duration, token);
    }
}
