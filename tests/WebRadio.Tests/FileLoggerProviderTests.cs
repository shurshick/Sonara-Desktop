using System;
using System.IO;
using Microsoft.Extensions.Logging;
using WebRadio.Infrastructure.Logging;
using Xunit;

namespace WebRadio.Tests
{
    public sealed class FileLoggerProviderTests
    {
        [Fact]
        public void RedactsStreamUrlAndRotatesOversizedLog()
        {
            var directory = Path.Combine(Path.GetTempPath(), "WebRadio.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, "web-radio.log");
                using (var provider = new FileLoggerProvider(path))
                {
                    var logger = provider.CreateLogger("test");
                    logger.LogInformation("Failure https://user:password@example.com/live?token=secret");
                    var line = File.ReadAllText(path);
                    Assert.Contains("[URL скрыт]", line);
                    Assert.DoesNotContain("password", line);
                    Assert.DoesNotContain("secret", line);
                    File.WriteAllText(path, new string('x', 5 * 1024 * 1024));
                    logger.LogInformation("Next event");
                    Assert.True(File.Exists(path + ".1"));
                    Assert.Contains("Next event", File.ReadAllText(path));
                }
            }
            finally { Directory.Delete(directory, true); }
        }
    }
}
