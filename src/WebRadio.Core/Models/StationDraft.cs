namespace WebRadio.Core.Models
{
    public sealed class StationDraft
    {
        public bool AddToFavorites { get; set; }
        public string Name { get; set; }
        public string StreamUrl { get; set; }
        public string Country { get; set; }
        public string Genre { get; set; }
        public string LogoUrl { get; set; }
        public System.Collections.Generic.List<string> AlternateUrls { get; set; } = new System.Collections.Generic.List<string>();
    }
}
