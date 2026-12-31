using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using WebRadio.App.Services;
using WebRadio.App.ViewModels;

namespace WebRadio.App
{
    public partial class MainWindow : Window
    {
        private bool _wasMaximized;
        private void OnFilterOptionsUpdated(object sender, System.Windows.Data.DataTransferEventArgs e)
        {
            var box = (System.Windows.Controls.ComboBox)sender;
            var vm = DataContext as MainViewModel;
            if (vm == null || e.Property != System.Windows.Controls.ItemsControl.ItemsSourceProperty) return;
            // Replacing ItemsSource can leave SelectedIndex unchanged but clear SelectedItem.
            // Restore the selected object after the new source has reached the control.
            var option = (string)box.Tag == "country" ? vm.SelectedCountryOption : vm.SelectedGenreOption;
            box.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty, -1);
            box.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, option);
        }
        public MainWindow()
        {
            InitializeComponent();
            SizeChanged += (sender, args) =>
            {
                var width = args.NewSize.Width;
                bool compact = width < 820;
                Rail.Width = compact ? 68 : 196;
                Body.Margin = new Thickness(compact ? 10 : 22, 14, compact ? 10 : 22, 6);
                Hero.Height = args.NewSize.Height < 690 ? 74 : 94;
                bool split = width < 880;
                System.Windows.Controls.Grid.SetColumnSpan(Now, split ? 3 : 1);
                System.Windows.Controls.Grid.SetRow(Transport, split ? 1 : 0);
                System.Windows.Controls.Grid.SetColumn(Transport, split ? 0 : 1);
                System.Windows.Controls.Grid.SetColumnSpan(Transport, split ? 2 : 1);
                Transport.HorizontalAlignment = split ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Center;
                System.Windows.Controls.Grid.SetRow(Sound, split ? 1 : 0);
                System.Windows.Controls.Grid.SetColumn(Sound, split ? 0 : 2);
                System.Windows.Controls.Grid.SetColumnSpan(Sound, split ? 3 : 1);
                Level.Width = width < 660 || (width >= 880 && width < 950) ? 62 : 98;
            };
            Loaded += OnLoaded;
            PreviewKeyDown += OnKey;
            var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            int seconds = 0;
            MediaSession session = null;
            bool available = Environment.OSVersion.Version >= new Version(10, 0, 14393);
            tick.Tick += (s,e) => {
                if (Model == null) return;
                if (++seconds % 15 == 0) Model.FlushListening();
                Track.Text = Model.TrackName;
                if (!available) return;
                try
                {
                    if (session == null && Model.IsPlaying) session = new MediaSession(Model, Dispatcher);
                    session?.Update(Model.CurrentStationName, Track.Text, Model.IsPlaying);
                }
                catch (Exception ex)
                {
                    available = false;
                    System.Diagnostics.Trace.TraceWarning("Windows media controls: " + ex.Message);
                    ReleaseSession();
                }
            };
            Loaded += (s,e) => tick.Start();
            void ReleaseSession()
            {
                try { session?.Dispose(); }
                catch (System.Runtime.InteropServices.COMException) { }
                session = null;
            }
            Closed += (s,e) => { tick.Stop(); ReleaseSession(); };
            Closing += OnClosing;
            StateChanged += OnWindowStateChanged;
        }

        private void ExpandTrack(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(Track.Text))
                System.Windows.MessageBox.Show(this, Track.Text, Model.CurrentStationName, MessageBoxButton.OK);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var viewModel = DataContext as MainViewModel;
            if (viewModel == null) return;
            var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            var workAreas = Screen.AllScreens.OrderByDescending(screen => screen.Primary).Select(screen =>
            {
                var bounds = screen.WorkingArea;
                var topLeft = transform.Transform(new Point(bounds.Left, bounds.Top));
                var bottomRight = transform.Transform(new Point(bounds.Right, bounds.Bottom));
                return new Rect(topLeft, bottomRight);
            }).ToArray();
            if (workAreas.Length == 0) return;
            MinWidth = Math.Min(560, workAreas[0].Width);
            MinHeight = Math.Min(600, workAreas[0].Height);
            var boundsToRestore = WindowPlacementPolicy.Restore(viewModel.WindowPreferences, workAreas);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = boundsToRestore.Left;
            Top = boundsToRestore.Top;
            Width = boundsToRestore.Width;
            Height = boundsToRestore.Height;
            if (viewModel.WindowPreferences.RememberWindowPlacement && viewModel.WindowPreferences.WindowMaximized)
            {
                _wasMaximized = true;
                WindowState = WindowState.Maximized;
            }
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            var app = (App)System.Windows.Application.Current;
            SavePlacement();
            if (app.IsExiting) return;
            e.Cancel = true;
            if ((DataContext as MainViewModel)?.CloseToTray == true)
                app.HideToTray();
            else
                Dispatcher.BeginInvoke(new Action(app.RequestExit));
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Maximized) { _wasMaximized = true; return; }
            if (WindowState == WindowState.Normal) { _wasMaximized = false; return; }
            if (WindowState != WindowState.Minimized) return;
            SavePlacement();
            ((App)System.Windows.Application.Current).HideToTray();
        }

        public void RestoreFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = _wasMaximized ? WindowState.Maximized : WindowState.Normal;
            Activate();
        }

        private void OnStationDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
            var list = sender as System.Windows.Controls.ListBox;
            var origin = e.OriginalSource as DependencyObject;
            for (var node = origin; node != null; node = node is Visual || node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            {
                if (node is System.Windows.Controls.Primitives.ButtonBase) return;
                if (node is System.Windows.Controls.ListBoxItem) break;
                if (node == list) return;
            }
            var item = System.Windows.Controls.ItemsControl.ContainerFromElement(list, origin) as System.Windows.Controls.ListBoxItem;
            var station = item?.DataContext as WebRadio.Core.Models.RadioStation;
            var vm = DataContext as MainViewModel;
            if (station == null || vm == null) return;
            vm.PlayStation(station);
            e.Handled = true;
        }

        private MainViewModel Model => DataContext as MainViewModel;
        private void ToggleCurrent(object sender, RoutedEventArgs e) => Model.ToggleFavoriteCommand.Execute(Model.DisplayStation);
        private void EditCurrent(object sender, RoutedEventArgs e) => Model.EditStreamsCommand.Execute(Model.DisplayStation);
        private int _audibleVolume = 50;
        private void Mute(object sender, RoutedEventArgs e)
        {
            if (Model.Volume == 0) Model.Volume = _audibleVolume;
            else { _audibleVolume = Model.Volume; Model.Volume = 0; }
        }
        private void PlayRow(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var station = ((FrameworkElement)sender).DataContext as WebRadio.Core.Models.RadioStation;
            if (station != null) Model.PlayStation(station);
        }
        private void OnKey(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            { Model.IsSettingsOpen = false; SearchBox.Focus(); SearchBox.SelectAll(); }
            else if (e.Key == System.Windows.Input.Key.Escape && Model.IsSettingsOpen) Model.IsSettingsOpen = false;
            else if (e.Key == System.Windows.Input.Key.Enter && StationList.IsKeyboardFocusWithin &&
                !(e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase)) Model.PlayStation(Model.SelectedStation);
            else if (e.Key == System.Windows.Input.Key.MediaPlayPause && Model.PlayCommand.CanExecute(null)) Model.PlayCommand.Execute(null);
            else if (e.Key == System.Windows.Input.Key.MediaNextTrack) Model.NextStationCommand.Execute(null);
            else if (e.Key == System.Windows.Input.Key.MediaPreviousTrack) Model.PreviousStationCommand.Execute(null);
            else if (e.Key == System.Windows.Input.Key.MediaStop) Model.StopCommand.Execute(null);
            else if (e.OriginalSource is System.Windows.Controls.TextBox || e.OriginalSource is System.Windows.Controls.ComboBox ||
                     e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase || e.OriginalSource is System.Windows.Controls.Slider ||
                     System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
            else if (e.Key == System.Windows.Input.Key.M) Mute(sender,e);
            else if (e.Key == System.Windows.Input.Key.Space && Model.PlayCommand.CanExecute(null)) Model.PlayCommand.Execute(null);
            else if (e.Key == System.Windows.Input.Key.Right) Model.NextStationCommand.Execute(null);
            else if (e.Key == System.Windows.Input.Key.Left) Model.PreviousStationCommand.Execute(null);
            else if (e.Key == System.Windows.Input.Key.Up && !StationList.IsKeyboardFocusWithin) Model.Volume += 10;
            else if (e.Key == System.Windows.Input.Key.Down && !StationList.IsKeyboardFocusWithin) Model.Volume -= 10;
            else return;
            e.Handled = true;
        }
        private void ValidateMinutes(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(Minutes.Text, out var minutes) || minutes < 1 || minutes > 1440)
            { System.Windows.MessageBox.Show(this,"Укажите от 1 до 1440 минут."); return; }
            Model.SleepMinutes = minutes;
            Model.StartSleepTimer();
        }
        private void ToggleTheme(object sender, RoutedEventArgs e) => Model.LightTheme = !Model.LightTheme;
        private void OpenGroups(object sender, RoutedEventArgs e)
        {
            try { new LibraryWindow(Model) { Owner=this }.ShowDialog(); }
            catch (Exception ex) { System.Windows.MessageBox.Show(this,ex.Message); }
        }
        private void OpenStats(object sender, RoutedEventArgs e)
        {
            try
            {
                Model.FlushListening();
                var panel = new System.Windows.Controls.DockPanel { Margin=new Thickness(18) };
                var dialog = new Window { Owner=this, Title="Статистика прослушивания · Sonara",Width=540,Height=420,
                    WindowStartupLocation=WindowStartupLocation.CenterOwner, Background=Background,Content=panel };
                var reset = new System.Windows.Controls.Button { Content="Сбросить статистику", Margin=new Thickness(0,12,0,0) };
                System.Windows.Controls.DockPanel.SetDock(reset,System.Windows.Controls.Dock.Bottom);
                panel.Children.Add(reset);
                var text = new System.Windows.Controls.TextBox { Text=Model.Database.Statistics(),IsReadOnly=true,
                    TextWrapping=TextWrapping.Wrap, VerticalScrollBarVisibility=System.Windows.Controls.ScrollBarVisibility.Auto };
                panel.Children.Add(text);
                reset.Click += (s,args) => {
                    if (System.Windows.MessageBox.Show(dialog,"Удалить всю статистику прослушивания?","Sonara",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    {
                        try { Model.FlushListening(); text.Text=Model.Database.Statistics(true); }
                        catch (Exception ex) { System.Windows.MessageBox.Show(dialog,ex.Message); }
                    }
                };
                dialog.ShowDialog();
            }
            catch (Exception ex) { System.Windows.MessageBox.Show(this,ex.Message); }
        }
        private void OnAbout(object sender, RoutedEventArgs e)
        {
            var about = new AboutWindow { Owner = this };
            about.ShowDialog();
        }

        private void OnTransfer(object sender, RoutedEventArgs e)
        {
            ((App)System.Windows.Application.Current).OpenTransferWindow();
        }

        private void SavePlacement()
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0)
                (DataContext as MainViewModel)?.SaveWindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                    WindowState == WindowState.Maximized || (WindowState == WindowState.Minimized && _wasMaximized));
        }
    }
}

