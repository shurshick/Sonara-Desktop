using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace WebRadio.App.Services
{
    public sealed class SingleInstanceCoordinator : IDisposable
    {
        public const string InstallerMutexName = @"Local\WebRadio-5E0C7F7B-58D4-40C7-889A-199E64EB2DB8";
        private readonly string _mutexName;
        private readonly string _pipeName;
        private readonly bool _portable;
        private readonly string _installerMutexName;
        private readonly Action _showWindow;
        private Mutex _instanceMutex;
        private Mutex _installerMutex;
        private volatile NamedPipeServerStream _server;
        private volatile bool _disposed;
        private Thread _listener;
        private bool _isPrimary;

        public SingleInstanceCoordinator(string executableDirectory, bool portable, Action showWindow)
            : this(executableDirectory, portable, showWindow, null) { }

        internal SingleInstanceCoordinator(string executableDirectory, bool portable, Action showWindow, string testScope)
        {
            if (string.IsNullOrWhiteSpace(executableDirectory)) throw new ArgumentException("Нет каталога приложения.", nameof(executableDirectory));
            _showWindow = showWindow ?? throw new ArgumentNullException(nameof(showWindow));
            _portable = portable;
            var user = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            // Installed/portable and x86/x64 share one instance in this user's Windows session.
            var key = Hash(user + (testScope == null ? "" : ":test:" + testScope));
            _installerMutexName = testScope == null ? InstallerMutexName : InstallerMutexName + "-test-" + key;
            _mutexName = @"Local\WebRadio-Instance-" + key;
            _pipeName = "WebRadio-Show-" + key;
        }

        public bool TryBecomePrimary()
        {
            ThrowIfDisposed();
            if (_instanceMutex != null) throw new InvalidOperationException("Проверка экземпляра уже выполнена.");
            _instanceMutex = new Mutex(false, _mutexName, out var createdNew);
            _isPrimary = createdNew;
            if (createdNew && !_portable)
                _installerMutex = new Mutex(false, _installerMutexName);
            return createdNew;
        }

        public void StartListener()
        {
            ThrowIfDisposed();
            if (!_isPrimary) throw new InvalidOperationException("Прослушивание доступно только основному экземпляру.");
            if (_listener != null) throw new InvalidOperationException("Прослушивание уже запущено.");
            // WaitForConnection blocks: keep it off the shared ThreadPool so startup IPC stays responsive.
            _listener = new Thread(Listen) { IsBackground = true, Name = "WebRadio IPC" };
            _listener.Start();
        }

        public bool RequestShowWindow()
        {
            ThrowIfDisposed();
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    using (var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out))
                    {
                        client.Connect(350);
                        using (var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true })
                            writer.WriteLine("SHOW_WINDOW");
                        return true;
                    }
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException)
                {
                    Thread.Sleep(120);
                }
            }
            return false;
        }

        private void Listen()
        {
            while (!_disposed)
            {
                try
                {
                    var security = new PipeSecurity();
                    security.SetAccessRuleProtection(true, false);
                    var user = WindowsIdentity.GetCurrent().User;
                    // The same user needs CreateNewInstance to reopen the pipe while the previous client closes.
                    security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
                    using (var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security))
                    {
                        _server = server;
                        if (_disposed) break;
                        server.WaitForConnection();
                        using (var reader = new StreamReader(server, Encoding.UTF8))
                            if (reader.ReadLine() == "SHOW_WINDOW") _showWindow();
                    }
                }
                catch (Exception ex) when (_disposed && (ex is ObjectDisposedException || ex is IOException)) { break; }
                catch (IOException) { Thread.Sleep(20); }
                finally { _server = null; }
            }
        }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                return BitConverter.ToString(bytes, 0, 16).Replace("-", "");
            }
        }

        private void ThrowIfDisposed()
        { if (_disposed) throw new ObjectDisposedException(nameof(SingleInstanceCoordinator)); }

        public void Dispose()
        {
            _disposed = true;
            _server?.Dispose();
            if (_listener != null && _listener != Thread.CurrentThread) _listener.Join(1000);
            _installerMutex?.Dispose();
            _instanceMutex?.Dispose();
        }
    }
}
