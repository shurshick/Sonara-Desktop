using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using WebRadio.Core.Models;

namespace WebRadio.App.Services
{
    public static class WindowPlacementPolicy
    {
        public static Rect Restore(UserPreferences preferences, IReadOnlyList<Rect> workAreas)
        {
            if (workAreas == null || workAreas.Count == 0) throw new ArgumentException("Нет доступных мониторов.", nameof(workAreas));
            var primary = workAreas[0];
            var width = Clamp(preferences.WindowWidth, 560, primary.Width);
            var height = Clamp(preferences.WindowHeight, 600, primary.Height);
            if (!preferences.RememberWindowPlacement || double.IsNaN(preferences.WindowLeft) ||
                double.IsNaN(preferences.WindowTop) || double.IsInfinity(preferences.WindowLeft) ||
                double.IsInfinity(preferences.WindowTop))
                return Center(primary, width, height);

            var candidate = new Rect(preferences.WindowLeft, preferences.WindowTop, width, height);
            var screen = workAreas.FirstOrDefault(area => Rect.Intersect(candidate, area).Width >= 100 &&
                Rect.Intersect(candidate, area).Height >= 100);
            if (screen.IsEmpty || screen.Width <= 0 || screen.Height <= 0)
                return Center(primary, width, height);
            width = Math.Min(width, screen.Width);
            height = Math.Min(height, screen.Height);
            return new Rect(Math.Max(screen.Left, Math.Min(candidate.Left, screen.Right - width)),
                Math.Max(screen.Top, Math.Min(candidate.Top, screen.Bottom - height)), width, height);
        }

        private static Rect Center(Rect area, double width, double height) =>
            new Rect(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);

        private static double Clamp(double value, double minimum, double maximum)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) value = minimum;
            return Math.Max(Math.Min(minimum, maximum), Math.Min(value, maximum));
        }
    }
}
