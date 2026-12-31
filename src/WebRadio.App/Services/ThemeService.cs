using System.Windows;
using System.Windows.Media;

namespace WebRadio.App.Services
{
    public static class ThemeService
    {
        public static void Apply(bool light)
        {
            Set("ErrorBrush", light ? "#AF1742" : "#FF9EB0");
            Set("AccentBrush", light ? "#4937D7" : "#5C42F5");
            Set("MarkBrush", light ? "#4531DA" : "#59E6FF");
            Set("SkyBrush", light ? "#CFEBF3" : "#183B51");
            Set("WindowBrush", light ? "#FFFFFF" : "#0B0D1C");
            Set("PanelBrush", light ? "#F2F4FF" : "#14172D");
            Set("CardBrush", light ? "#F3F5FD" : "#1C203C");
            Set("HoverBrush", light ? "#E8EBFF" : "#222747");
            Set("SelectedBrush", light ? "#DDE5FF" : "#302B72");
            Set("TextBrush", light ? "#11162C" : "#F7F8FF");
            Set("MutedBrush", light ? "#495771" : "#B9C3E4");
            Set("BorderBrush", light ? "#D3D9ED" : "#303755");
        }
        private static void Set(string key, string color) => Application.Current.Resources[key] =
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }
}
