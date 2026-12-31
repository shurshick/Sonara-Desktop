using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WebRadio.App.ViewModels;
using WebRadio.Core.Models;
using WebRadio.Infrastructure.Data;

namespace WebRadio.App
{
    public partial class LibraryWindow : Window
    {
        private readonly MainViewModel _vm;
        private readonly Dictionary<string,List<string>> _groups;
        private readonly Dictionary<string,RadioStation> _stations;
        private string _selected;
        private List<Entry> _rows;
        private sealed class Entry
        {
            public RadioStation Station { get; set; }
            public bool Included { get; set; }
            public bool Editable { get; set; }
        }
        public LibraryWindow(MainViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            _groups = vm.Database.ReadGroups();
            _stations = vm.Database.Search("",StationSection.Favorites).GroupBy(StationTransferService.LibraryId).ToDictionary(g=>g.Key,g=>g.First());
            EmptyLibrary.Visibility = _stations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshGroups(vm.ActiveGroup);
        }

        private void RefreshGroups(string selected)
        {
            Groups.ItemsSource = new[]{"Все избранные"}.Concat(_groups.Keys.Where(k=>k.Length>0)).ToArray();
            Groups.SelectedIndex = string.IsNullOrEmpty(selected) ? 0 : Math.Max(0, Groups.Items.IndexOf(selected));
        }

        private void Capture()
        {
            if (_selected == null) return;
            var missing = _groups.TryGetValue(_selected,out var old) ? old.Where(id=>!_stations.ContainsKey(id)) : Enumerable.Empty<string>();
            _groups[_selected] = _rows.Where(r=>r.Included).Select(r=>StationTransferService.LibraryId(r.Station)).Concat(missing).ToList();
        }

        private void Choose(object sender, SelectionChangedEventArgs e)
        {
            if (Groups.SelectedIndex < 0) return;
            Capture();
            _selected = Groups.SelectedIndex == 0 ? "" : (string)Groups.SelectedItem;
            var order = _groups.TryGetValue(_selected,out var ids) ? ids : new List<string>();
            var members = new HashSet<string>(order);
            _rows = order.Concat(_stations.Keys).Distinct().Where(_stations.ContainsKey).Select(id =>
                new Entry {Station=_stations[id], Included=_selected=="" || members.Contains(id), Editable=_selected!=""}).ToList();
            DeleteGroup.IsEnabled = _selected != "";
            Rows.ItemsSource = _rows;
        }

        private void SelectRow(object sender, SelectionChangedEventArgs e)
        {
            Up.IsEnabled = Rows.SelectedIndex > 0;
            Down.IsEnabled = Rows.SelectedIndex >= 0 && Rows.SelectedIndex < Rows.Items.Count - 1;
        }

        private void CreateGroup(object sender, RoutedEventArgs e)
        {
            var name = NewName.Text.Trim();
            if (name.Length==0 || Groups.Items.Contains(name)) { NewName.Focus(); return; }
            _groups[name] = new List<string>();
            NewName.Clear();
            RefreshGroups(name);
        }
        private void RemoveGroup(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_selected)) return;
            _groups.Remove(_selected);
            _selected = null;
            RefreshGroups("");
        }
        private void MoveRow(object sender, RoutedEventArgs e)
        {
            int from = Rows.SelectedIndex, to = from + int.Parse((string)((Button)sender).Tag);
            if (from<0 || to<0 || to>=_rows.Count) return;
            var row = _rows[from];
            _rows.RemoveAt(from); _rows.Insert(to,row);
            Rows.Items.Refresh(); Rows.SelectedIndex=to; Rows.ScrollIntoView(row);
        }
        private void ApplyGroup(object sender, RoutedEventArgs e)
        {
            Capture();
            try { _vm.Database.SaveGroups(_groups); }
            catch (Exception ex) { MessageBox.Show(this,ex.Message); return; }
            _vm.CurrentSection = StationSection.Favorites;
            _vm.SortMode = 0;
            _vm.ActiveGroup = _selected;
            DialogResult = true;
        }
    }
}