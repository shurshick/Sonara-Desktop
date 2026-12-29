using System;
using System.Threading;
using System.Threading.Tasks;
namespace WebRadio.Core.Services
{
    public interface ISessionTiming
    {
        DateTime UtcNow { get; }
        Task DelayAsync(TimeSpan duration, CancellationToken token);
    }
}
