using System;
using System.IO;
using WebRadio.App.Services;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class AppPathsTests
    {
        [Fact]
        public void InstalledModeKeepsUserDataOutsideExecutableDirectory()
        {
            var root = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            var executable = Path.Combine(root, "app");
            var local = Path.Combine(root, "local");
            Directory.CreateDirectory(executable);
            try
            {
                var paths = AppPaths.Create(executable, local);
                Assert.False(paths.IsPortable);
                Assert.StartsWith(local, paths.Data);
                Assert.True(Directory.Exists(paths.Logs));
                Assert.True(Directory.Exists(paths.Cache));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void PortableModeUsesAdjacentDataWithoutMovingInstalledDatabase()
        {
            var root = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            var executable = Path.Combine(root, "app");
            var local = Path.Combine(root, "local");
            Directory.CreateDirectory(executable);
            Directory.CreateDirectory(Path.Combine(local, "WebRadio", "data"));
            var existing = Path.Combine(local, "WebRadio", "data", "web-radio.db");
            File.WriteAllText(existing, "existing-data");
            File.WriteAllText(Path.Combine(executable, "portable.flag"), "");
            try
            {
                var paths = AppPaths.Create(executable, local);
                Assert.True(paths.IsPortable);
                Assert.Equal(Path.Combine(executable, "Data", "data"), paths.Data);
                Assert.Equal("existing-data", File.ReadAllText(existing));
                Assert.False(File.Exists(Path.Combine(paths.Data, "web-radio.db")));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void PortableModeFailsClearlyWhenDataDirectoryCannotBeCreated()
        {
            var root = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "portable.flag"), "");
            File.WriteAllText(Path.Combine(root, "Data"), "not a directory");
            try
            {
                var error = Assert.Throws<IOException>(() => AppPaths.Create(root, Path.Combine(root, "local")));
                Assert.Contains("Portable-каталог", error.Message);
                Assert.False(Directory.Exists(Path.Combine(root, "local")));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
