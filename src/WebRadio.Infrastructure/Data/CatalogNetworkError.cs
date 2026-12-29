using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;

namespace WebRadio.Infrastructure.Data
{
    public sealed class CatalogHttpException : HttpRequestException
    {
        public CatalogHttpException(HttpStatusCode status, TimeSpan? retryAfter = null)
            : base("HTTP " + (int)status)
        { Status = status; RetryAfter = retryAfter; }
        public HttpStatusCode Status { get; }
        public TimeSpan? RetryAfter { get; }
    }

    public static class CatalogNetworkError
    {
        public static string Describe(Exception exception)
        {
            if (exception is HttpRequestException && exception.InnerException is CatalogHttpException)
                return Describe(exception.InnerException);
            if (exception is CatalogHttpException http)
            {
                var status = (int)http.Status;
                if (status == 429) return "HTTP 429: лимит запросов" +
                    (http.RetryAfter.HasValue ? ", повтор через " + Math.Ceiling(http.RetryAfter.Value.TotalSeconds) + " с" : "");
                return "HTTP " + status;
            }
            if (exception is TaskCanceledException || exception is TimeoutException) return "тайм-аут";
            if (exception is InvalidDataException || exception is InvalidOperationException) return "неверный JSON или формат";
            for (var inner = exception; inner != null; inner = inner.InnerException)
            {
                if (inner is CatalogHttpException catalogHttp) return Describe(catalogHttp);
                if (inner is AuthenticationException) return "TLS/сертификат";
                if (inner is SocketException socket && socket.SocketErrorCode == SocketError.HostNotFound) return "DNS";
                if (inner is WebException web)
                {
                    if (web.Status == WebExceptionStatus.NameResolutionFailure) return "DNS";
                    if (web.Status == WebExceptionStatus.TrustFailure || web.Status == WebExceptionStatus.SecureChannelFailure)
                        return "TLS/сертификат";
                    if (web.Status == WebExceptionStatus.Timeout) return "тайм-аут";
                }
            }
            return "сетевая ошибка";
        }
    }
}
