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

            var candidate = new Rect(preferences.WindowLeft, preferences.WindowTop,
                Clamp(preferences.WindowWidth, 560, double.MaxValue), Clamp(preferences.WindowHeight, 600, double.MaxValue));
            var screen = workAreas.OrderByDescending(area =>
            {
                var overlap = Rect.Intersect(candidate, area);
                return overlap.Width >= 100 && overlap.Height >= 100 ? overlap.Width * overlap.Height : 0;
            }).First();
            var visible = Rect.Intersect(candidate, screen);
            if (visible.Width < 100 || visible.Height < 100) return Center(primary, width, height);
            width = Math.Min(candidate.Width, screen.Width);
            height = Math.Min(candidate.Height, screen.Height);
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
