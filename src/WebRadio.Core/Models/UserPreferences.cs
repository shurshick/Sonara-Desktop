namespace WebRadio.Core.Models
{
    public sealed class UserPreferences
    {
        public string LastStationId { get; set; }
        public int Volume { get; set; } = 70;
        public bool CloseToTray { get; set; } = true;
        public bool AutoReconnect { get; set; } = true;
        public bool AutoNext { get; set; } = true;
        public bool LightTheme { get; set; }
        public bool UpdateRadioBrowser { get; set; } = true;
        public bool RememberWindowPlacement { get; set; } = true;
        public double WindowLeft { get; set; } = double.NaN;
        public double WindowTop { get; set; } = double.NaN;
        public double WindowWidth { get; set; } = 1120;
        public double WindowHeight { get; set; } = 720;
        public bool WindowMaximized { get; set; }
        public StationSection SelectedSection { get; set; }
    }
}
