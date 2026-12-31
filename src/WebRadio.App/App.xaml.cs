using System;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WebRadio.App.Services;
using WebRadio.App.ViewModels;
using WebRadio.Core.Services;
using WebRadio.Infrastructure.Audio;
using WebRadio.Infrastructure.Data;
using WebRadio.Infrastructure.Logging;

namespace WebRadio.App
{
    public partial class App : Application
    {
        private ServiceProvider _services;
        private FileLoggerProvider _fileLoggerProvider;
        private TrayIconService _tray;
        private MainViewModel _viewModel;
        private ILogger<App> _logger;
        private bool _isExiting;
        private bool _shutdownSaved;
        private SingleInstanceCoordinator _instance;
        private bool _pendingShow;
        public bool IsExiting => _isExiting;

        protected override void OnStartup(StartupEventArgs e)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var executableDirectory = AppDomain.CurrentDomain.BaseDirectory;
            _instance = new SingleInstanceCoordinator(executableDirectory,
                File.Exists(Path.Combine(executableDirectory, "portable.flag")), () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (MainWindow == null) _pendingShow = true;
                    else OpenMainWindow();
                })));
            if (!_instance.TryBecomePrimary())
            {
                if (!_instance.RequestShowWindow())
                    MessageBox.Show("Sonara уже запущен, но не отвечает. Подождите и попробуйте ещё раз.",
                        "Sonara", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
            _instance.StartListener();
            base.OnStartup(e);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            AppPaths paths;
            try
            {
                paths = AppPaths.Create(AppDomain.CurrentDomain.BaseDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            }
            catch (IOException ex)
            {
                MessageBox.Show(ex.Message, "Sonara — ошибка хранения данных", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }
            _fileLoggerProvider = new FileLoggerProvider(Path.Combine(paths.Logs, "web-radio.log"));

            var serviceCollection = new ServiceCollection();
            serviceCollection.AddLogging(builder => builder
                .SetMinimumLevel(LogLevel.Information)
                .AddProvider(_fileLoggerProvider));
            serviceCollection.AddSingleton<IUiDispatcher>(new WpfUiDispatcher(Dispatcher));
            serviceCollection.AddSingleton(ReadPlayerOptions());
            serviceCollection.AddSingleton<IStationRepository>(provider =>
                new SqliteStationRepository(
                    Path.Combine(paths.Data, "web-radio.db"),
                    provider.GetRequiredService<ILogger<SqliteStationRepository>>()));
            serviceCollection.AddSingleton<LibVlcRadioPlayer>();
            serviceCollection.AddSingleton<IReconnectDelay, ReconnectDelay>();
            serviceCollection.AddSingleton<IRadioPlayer>(provider => new ResilientRadioPlayer(
                provider.GetRequiredService<LibVlcRadioPlayer>(), provider.GetRequiredService<IReconnectDelay>(),
                provider.GetRequiredService<IUiDispatcher>(), provider.GetRequiredService<ILogger<ResilientRadioPlayer>>(),
                (SqliteStationRepository)provider.GetRequiredService<IStationRepository>()));
            serviceCollection.AddSingleton(new RadioBrowserServerSelector());
            serviceCollection.AddSingleton(provider => new RadioBrowserClient(
                new HttpClient(), provider.GetRequiredService<RadioBrowserServerSelector>()));
            serviceCollection.AddSingleton(provider => new WebRadioCatalogService(new HttpClient(),
                provider.GetRequiredService<IStationRepository>(),
                Path.Combine(executableDirectory, "assets", "web-radio-catalog.json"),
                ConfigurationManager.AppSettings["WebRadioCatalogUrl"],
                provider.GetRequiredService<ILogger<WebRadioCatalogService>>()));
            serviceCollection.AddSingleton(provider => new SonaraCatalogService(
                (SqliteStationRepository)provider.GetRequiredService<IStationRepository>(),
                Path.Combine(executableDirectory, "assets", "sonara-catalog.json"), new HttpClient()));
            serviceCollection.AddSingleton<ICatalogUpdateService, CatalogUpdateService>();
            serviceCollection.AddSingleton<StreamAvailabilityProbe>();
            serviceCollection.AddSingleton<IStationDialogs, StationDialogs>();
            serviceCollection.AddSingleton(provider => new MainViewModel(
                provider.GetRequiredService<IRadioPlayer>(), provider.GetRequiredService<IStationRepository>(),
                provider.GetRequiredService<ICatalogUpdateService>(), provider.GetRequiredService<ILogger<MainViewModel>>(),
                provider.GetRequiredService<IStationDialogs>(),
                webCatalog: string.IsNullOrWhiteSpace(ConfigurationManager.AppSettings["WebRadioCatalogUrl"]) ? null : provider.GetRequiredService<WebRadioCatalogService>(),
                sonaraCatalog: provider.GetRequiredService<SonaraCatalogService>()));
            serviceCollection.AddSingleton<MainWindow>();

            _services = serviceCollection.BuildServiceProvider();
            _logger = _services.GetRequiredService<ILogger<App>>();
            _logger.LogInformation("Запуск Sonara 0.8.2, режим {Mode}", paths.IsPortable ? "portable" : "installed");
            _viewModel = _services.GetRequiredService<MainViewModel>();
            _viewModel.Initialize(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "stations.json"));
            if (_viewModel.HasError)
            {
                MessageBox.Show(_viewModel.ErrorMessage, "Sonara — ошибка каталога", MessageBoxButton.OK, MessageBoxImage.Error);
                _shutdownSaved = true;
                Shutdown();
                return;
            }
            _viewModel.ExitRequested += OnExitRequested;
            _viewModel.ShutdownRequested += OnShutdownRequested;
            _viewModel.ShutdownConfirmationRequested += OnShutdownConfirmationRequested;
            ThemeService.Apply(_viewModel.LightTheme);
            _viewModel.PropertyChanged += OnPreferencesChanged;
            _ = _viewModel.LoadSonaraBuiltinAsync();

            var window = _services.GetRequiredService<MainWindow>();
            window.DataContext = _viewModel;
            MainWindow = window;
            window.Show();
            _tray = new TrayIconService(_viewModel, OpenMainWindow, RequestExit);
            if (_pendingShow) OpenMainWindow();
        }

        private void OnExitRequested(object sender, EventArgs e) => RequestExit();
        private void OnPreferencesChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        { if (e.PropertyName == nameof(MainViewModel.LightTheme)) ThemeService.Apply(_viewModel.LightTheme); }
        private void OnShutdownConfirmationRequested(object sender, System.ComponentModel.CancelEventArgs e)
        {
            OpenMainWindow();
            e.Cancel = new ShutdownConfirmationWindow(_viewModel.SleepMinutes) { Owner = MainWindow }.ShowDialog() != true;
        }

        private void OnShutdownRequested(object sender, EventArgs e)
        {
            try { WindowsShutdownService.Schedule(); _viewModel.ShutdownScheduled = true; }
            catch (Exception ex) { MessageBox.Show(MainWindow, "Не удалось запланировать выключение: " + ex.Message); }
        }

        public void HideToTray()
        {
            if (_isExiting || MainWindow == null) return;
            MainWindow.Hide();
            _logger?.LogInformation("Окно свёрнуто в трей");
        }

        public void OpenMainWindow()
        {
            if (_isExiting || MainWindow == null) return;
            ((MainWindow)MainWindow).RestoreFromTray();
        }

        public void OpenTransferWindow()
        {
            if (_isExiting || _services == null) return;
            try
            {
                new TransferWindow((SqliteStationRepository)_services.GetRequiredService<IStationRepository>(), _viewModel)
                { Owner = MainWindow }.ShowDialog();
            }
            catch (Exception ex) { MessageBox.Show(MainWindow, ex.Message, "Не удалось открыть перенос станций"); }
        }

        public void RequestExit()
        {
            if (_isExiting) return;
            _isExiting = true;
            _logger?.LogInformation("Полный выход из приложения");
            _viewModel?.Shutdown();
            _shutdownSaved = true;
            MainWindow?.Close();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (!_shutdownSaved) _viewModel?.Shutdown();
                if (_viewModel != null) { _viewModel.ExitRequested -= OnExitRequested; _viewModel.ShutdownRequested -= OnShutdownRequested; _viewModel.ShutdownConfirmationRequested -= OnShutdownConfirmationRequested; _viewModel.PropertyChanged -= OnPreferencesChanged; }
                _services?.Dispose();
            }
            finally
            {
                _tray?.Dispose();
                _fileLoggerProvider?.Dispose();
                _instance?.Dispose();
                base.OnExit(e);
            }
        }

        private static RadioPlayerOptions ReadPlayerOptions()
        {
            return new RadioPlayerOptions
            {
                InitialVolume = ReadInt("InitialVolume", 70),
                NetworkCachingMilliseconds = ReadInt("NetworkCachingMilliseconds", 1500)
            };
        }

        private static int ReadInt(string key, int fallback)
        {
            return int.TryParse(ConfigurationManager.AppSettings[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;
        }
    }
}
