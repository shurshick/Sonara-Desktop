using System;
using System.Diagnostics;
using System.IO;

namespace WebRadio.App.Services
{
    public static class WindowsShutdownService
    {
        public static void Schedule() => Run("/s /t 30");
        public static void Cancel() => Run("/a");
        private static void Run(string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (!process.WaitForExit(5000)) throw new InvalidOperationException("Команда Windows не ответила.");
                if (process.ExitCode != 0) throw new InvalidOperationException("Windows отклонила команду (" + process.ExitCode + ").");
            }
        }
    }
}
