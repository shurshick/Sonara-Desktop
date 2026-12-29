using System;
using System.Collections.Generic;
using System.Linq;

namespace WebRadio.Core.Models
{
    public sealed class RadioStation
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Country { get; set; }
        public string Genre { get; set; }
        public string StreamUrl { get; set; }
        public string StationUuid { get; set; }
        public string ResolvedUrl { get; set; }
        public string Language { get; set; }
        public string Tags { get; set; }
        public string Source { get; set; }
        public DateTime? LastUpdatedUtc { get; set; }
        public bool IsFavorite { get; set; }
        public List<string> StreamUrls { get; set; } = new List<string>();
        public string Codec { get; set; }
        public int Bitrate { get; set; }
        public long? Votes { get; set; }
        public long? ClickCount { get; set; }
        public string CountryCode { get; set; }
        public IReadOnlyList<string> GetStreamUrls() => StreamUrls.Count > 0
            ? (IReadOnlyList<string>)StreamUrls : new[] { ResolvedUrl, StreamUrl }.Where(Services.StreamUrlValidator.IsValid).Distinct().Take(6).ToArray();
        public RadioStation WithStreamUrl(string url)
        {
            var copy = (RadioStation)MemberwiseClone();
            copy.StreamUrl = url;
            copy.ResolvedUrl = url;
            return copy;
        }
        private static readonly string[] Covers = { "#5948ED", "#BE256F", "#1466DE", "#007F79", "#B53F16", "#7634CA", "#AC2844", "#1259AF" };
        public string CoverBrush
        {
            get
            {
                uint hash = 0;
                foreach (var c in Name ?? "") hash = unchecked(hash * 31 + c);
                return Covers[(hash ^ (hash >> 11) ^ (hash >> 20)) % Covers.Length];
            }
        }

        public string DisplayDetails
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Country)) return Genre ?? "";
                if (string.IsNullOrWhiteSpace(Genre)) return Country;
                return Country + "  ·  " + Genre;
            }
        }
        public string Collection { get; set; }
        public string Initial => string.IsNullOrWhiteSpace(Name) ? "♪" : System.Globalization.StringInfo.GetNextTextElement(Name.Trim()).ToUpperInvariant();
        public string AudioDetails => string.Join(" · ", new[] { Collection, Codec, Bitrate > 0 ? Bitrate + " кбит/с" : null }.Where(x=>!string.IsNullOrEmpty(x)));
        public string LogoUrl { get; set; }
        public string HomepageUrl { get; set; }
        public string SourceNote { get; set; }
        public DateTime VerifiedAtUtc { get; set; }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }
}
