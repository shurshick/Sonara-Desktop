using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using WebRadio.App.ViewModels;

namespace WebRadio.App.Services
{
    public sealed class TrayIconService : IDisposable
    {
        private readonly MainViewModel _viewModel;
        private readonly Action _open;
        private readonly Action _exit;
        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _station;
        private readonly ToolStripMenuItem _play;
        private readonly ToolStripMenuItem _next;
        private readonly ToolStripMenuItem _previous;

        public TrayIconService(MainViewModel viewModel, Action open, Action exit)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _open = open ?? throw new ArgumentNullException(nameof(open));
            _exit = exit ?? throw new ArgumentNullException(nameof(exit));
            _menu = new ContextMenuStrip();
            _menu.Items.Add("Открыть Sonara", null, (s, e) => _open());
            _station = new ToolStripMenuItem("Станция не выбрана") { Enabled = false };
            _menu.Items.Add(_station);
            _menu.Items.Add(new ToolStripSeparator());
            _play = new ToolStripMenuItem("Воспроизвести", null, (s, e) => Execute(_viewModel.PlayCommand));
            _next = new ToolStripMenuItem("Следующая станция", null, (s, e) => Execute(_viewModel.NextStationCommand));
            _previous = new ToolStripMenuItem("Предыдущая станция", null, (s, e) => Execute(_viewModel.PreviousStationCommand));
            _menu.Items.Add(_play);
            _menu.Items.Add(_next);
            _menu.Items.Add(_previous);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Выход", null, (s, e) => _exit());
            _icon = new NotifyIcon
            {
                Icon = new Icon(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "sonara-0.6.2.ico")),
                Text = "Sonara",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _icon.DoubleClick += OnDoubleClick;
            _menu.Opening += OnMenuOpening;
            _viewModel.PropertyChanged += OnViewModelChanged;
            _viewModel.Stations.CollectionChanged += OnStationsChanged;
            UpdateMenu();
        }

        private void OnDoubleClick(object sender, EventArgs e) => _open();
        private void OnMenuOpening(object sender, CancelEventArgs e) => UpdateMenu();
        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) => UpdateMenu();
        private void OnStationsChanged(object sender, NotifyCollectionChangedEventArgs e) => UpdateMenu();

        private void UpdateMenu()
        {
            _station.Text = _viewModel.CurrentStationName.Length > 60
                ? _viewModel.CurrentStationName.Substring(0, 57) + "..." : _viewModel.CurrentStationName;
            _play.Text = _viewModel.IsPlaying ? "Остановить" : "Воспроизвести";
            _play.Enabled = _viewModel.PlayCommand.CanExecute(null);
            _next.Enabled = _viewModel.NextStationCommand.CanExecute(null);
            _previous.Enabled = _viewModel.PreviousStationCommand.CanExecute(null);
        }

        private static void Execute(System.Windows.Input.ICommand command)
        {
            if (command.CanExecute(null)) command.Execute(null);
        }

        public void Dispose()
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.Stations.CollectionChanged -= OnStationsChanged;
            _menu.Opening -= OnMenuOpening;
            _icon.DoubleClick -= OnDoubleClick;
            _icon.Visible = false;
            var icon = _icon.Icon;
            _icon.Dispose();
            icon?.Dispose();
            _menu.Dispose();
        }
    }
}
