using System;
using System.Collections.Generic;
using System.Linq;

namespace WebRadio.Core.Services
{
    public static class StreamUrlValidator
    {
        public static bool IsValid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 2048 &&
            value == value.Trim() && value.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0 &&
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            (uri.Scheme == "http" || uri.Scheme == "https") && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);

        public static List<string> Normalize(IEnumerable<string> values) => (values ?? Enumerable.Empty<string>())
            .Where(IsValid).Select(v => new Uri(v).AbsoluteUri).Distinct(StringComparer.Ordinal).Take(6).ToList();
    }
}
