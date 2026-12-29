using System;
using System.IO;

namespace WebRadio.App.Services
{
    public sealed class AppPaths
    {
        public string Data { get; private set; }
        public string Logs { get; private set; }
        public string Cache { get; private set; }
        public bool IsPortable { get; private set; }

        public static AppPaths Create(string executableDirectory, string localAppDataDirectory)
        {
            var portable = File.Exists(Path.Combine(executableDirectory, "portable.flag"));
            var root = portable ? Path.Combine(executableDirectory, "Data") : Path.Combine(localAppDataDirectory, "WebRadio");
            var paths = new AppPaths
            {
                Data = Path.Combine(root, "data"), Logs = Path.Combine(root, "logs"),
                Cache = Path.Combine(root, "cache"), IsPortable = portable
            };
            try
            {
                Directory.CreateDirectory(paths.Data);
                Directory.CreateDirectory(paths.Logs);
                Directory.CreateDirectory(paths.Cache);
                if (portable)
                {
                    var probe = Path.Combine(paths.Data, ".write-check-" + Guid.NewGuid().ToString("N"));
                    using (File.Create(probe)) { }
                    File.Delete(probe);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                var message = portable
                    ? "Portable-каталог недоступен для записи. Распакуйте Web Radio в папку с правом записи: " + root
                    : "Не удалось открыть каталог данных Web Radio: " + root;
                throw new IOException(message, ex);
            }
            return paths;
        }
    }
}
