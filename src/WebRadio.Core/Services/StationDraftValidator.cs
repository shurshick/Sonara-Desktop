using System;
using System.Net;
using System.Linq;
using WebRadio.Core.Models;

namespace WebRadio.Core.Services
{
    public static class StationDraftValidator
    {
        public static string Validate(StationDraft draft)
        {
            if (draft == null) return "Данные станции отсутствуют.";
            if (string.IsNullOrWhiteSpace(draft.Name)) return "Укажите название станции.";
            if (draft.Name.Trim().Length > 120) return "Название слишком длинное (максимум 120 символов).";
            if (draft.AlternateUrls == null || draft.AlternateUrls.Count > 5 || draft.AlternateUrls.Any(u => !StreamUrlValidator.IsValid(u)))
                return "Допустимо не более пяти запасных HTTP/HTTPS адресов.";
            if (string.IsNullOrWhiteSpace(draft.StreamUrl)) return "Укажите URL аудиопотока.";
            if (!ValidHttpUrl(draft.StreamUrl, 2048)) return "Укажите корректный HTTP/HTTPS URL потока длиной до 2048 символов.";
            if (!string.IsNullOrWhiteSpace(draft.LogoUrl) && !ValidHttpUrl(draft.LogoUrl, 2048))
                return "URL логотипа должен быть корректным HTTP/HTTPS адресом длиной до 2048 символов.";
            if ((draft.Country ?? "").Trim().Length > 80) return "Страна слишком длинная (максимум 80 символов).";
            if ((draft.Genre ?? "").Trim().Length > 80) return "Жанр слишком длинный (максимум 80 символов).";
            return null;
        }

        private static bool ValidHttpUrl(string value, int maxLength)
        {
            if (value.Length > maxLength || value != value.Trim() || value.IndexOfAny(new[] { '\r', '\n', '\t' }) >= 0)
                return false;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host)) return false;
            if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;
            if (IPAddress.TryParse(uri.Host, out var address) && IPAddress.IsLoopback(address)) return false;
            return true;
        }
    }
}
