using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace WebRadio.Infrastructure.Data
{
    public sealed class RadioBrowserServerSelector
    {
        private readonly Func<CancellationToken, Task<IReadOnlyList<Uri>>> _discover;
        private readonly IReadOnlyList<Uri> _fallback;

        public RadioBrowserServerSelector(Func<CancellationToken, Task<IReadOnlyList<Uri>>> discover = null,
            IReadOnlyList<Uri> fallback = null)
        {
            _discover = discover ?? DiscoverDnsAsync;
            _fallback = fallback ?? new[]
            {
                new Uri("https://de1.api.radio-browser.info/"),
                new Uri("https://nl1.api.radio-browser.info/")
            };
        }

        public async Task<IReadOnlyList<Uri>> GetCandidatesAsync(CancellationToken token)
        {
            IReadOnlyList<Uri> discovered;
            try { discovered = await _discover(token).ConfigureAwait(false); }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            { discovered = Array.Empty<Uri>(); }
            return (discovered ?? Array.Empty<Uri>()).Concat(_fallback)
                .Where(u => u != null && u.Scheme == Uri.UriSchemeHttps &&
                    u.Host.EndsWith(".api.radio-browser.info", StringComparison.OrdinalIgnoreCase))
                .GroupBy(u => u.Host, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(3).ToArray();
        }

        private static async Task<IReadOnlyList<Uri>> DiscoverDnsAsync(CancellationToken token)
        {
            var lookup = Dns.GetHostAddressesAsync("all.api.radio-browser.info");
            if (await Task.WhenAny(lookup, Task.Delay(1500, token)).ConfigureAwait(false) != lookup)
                return Array.Empty<Uri>();
            var names = new List<Uri>();
            foreach (var address in (await lookup.ConfigureAwait(false)).Take(4))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var reverse = Dns.GetHostEntryAsync(address);
                    if (await Task.WhenAny(reverse, Task.Delay(500, token)).ConfigureAwait(false) != reverse) continue;
                    var host = (await reverse.ConfigureAwait(false)).HostName.TrimEnd('.');
                    if (host.EndsWith(".api.radio-browser.info", StringComparison.OrdinalIgnoreCase))
                        names.Add(new Uri("https://" + host + "/"));
                }
                catch (System.Net.Sockets.SocketException) { }
            }
            return names;
        }
    }
}
