using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.App.Services
{
    public sealed class StreamAvailabilityProbe : IDisposable
    {
        private readonly HttpClient _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(6) };

        public async Task<string> CheckAsync(string url, CancellationToken token)
        {
            var error = StationDraftValidator.Validate(new StationDraft { Name = "Проверка", StreamUrl = url });
            if (error != null) return error;
            var current = new Uri(url);
            for (var redirect = 0; redirect < 4; redirect++)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token))
                {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        if (response.Headers.Location == null) return "Сервер вернул перенаправление без адреса.";
                        current = new Uri(current, response.Headers.Location);
                        error = StationDraftValidator.Validate(new StationDraft { Name = "Проверка", StreamUrl = current.AbsoluteUri });
                        if (error != null) return "Сервер перенаправил на недопустимый адрес.";
                        continue;
                    }
                    if (response.IsSuccessStatusCode)
                        return "Сервер отвечает. Это ещё не гарантирует воспроизведение.";
                    return "Сервер сейчас не отвечает потоком (HTTP " + (int)response.StatusCode + ").";
                }
            }
            return "Слишком много перенаправлений.";
        }

        public void Dispose() => _http.Dispose();
    }
}
