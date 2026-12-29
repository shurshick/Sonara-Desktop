using System;
using System.Windows;
using WebRadio.App.Services;
using WebRadio.Core.Models;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class WindowPlacementPolicyTests
    {
        [Fact]
        public void DisconnectedMonitorMovesWindowToPrimaryWorkArea()
        {
            var preferences = new UserPreferences
            { WindowLeft = 3500, WindowTop = 200, WindowWidth = 1120, WindowHeight = 720 };
            var restored = WindowPlacementPolicy.Restore(preferences, new[] { new Rect(0, 0, 1920, 1040) });
            Assert.True(restored.Left >= 0 && restored.Right <= 1920);
            Assert.True(restored.Top >= 0 && restored.Bottom <= 1040);
        }

        [Fact]
        public void PartiallyVisibleWindowIsClampedWithinMonitor()
        {
            var preferences = new UserPreferences
            { WindowLeft = 1800, WindowTop = 800, WindowWidth = 1120, WindowHeight = 720 };
            var restored = WindowPlacementPolicy.Restore(preferences, new[] { new Rect(0, 0, 1920, 1040) });
            Assert.Equal(800, restored.Left);
            Assert.Equal(320, restored.Top);
        }

        [Fact]
        public void DisabledWindowMemoryUsesSafeCenter()
        {
            var preferences = new UserPreferences { RememberWindowPlacement = false,
                WindowLeft = 5000, WindowTop = 5000 };
            var restored = WindowPlacementPolicy.Restore(preferences, new[] { new Rect(0, 0, 1920, 1040) });
            Assert.Equal(400, restored.Left);
            Assert.Equal(160, restored.Top);
        }
    }
}
