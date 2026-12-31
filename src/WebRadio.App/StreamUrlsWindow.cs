using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WebRadio.Core.Models;
using WebRadio.Core.Services;

namespace WebRadio.App
{
    public sealed class StreamUrlsWindow : Window
    {
        public IReadOnlyList<string> Urls { get; private set; }
        public StreamUrlsWindow(RadioStation station)
        {
            Title = "Адреса потоков — " + station.Name; Width = 620; Height = 350; MinWidth = 420; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "PanelBrush");
            var panel = new DockPanel { Margin = new Thickness(18) };
            var hint = new TextBlock { Text = "До шести HTTP/HTTPS адресов, по одному на строку. Первый — основной.", TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(hint, Dock.Top);
            panel.Children.Add(hint);
            var input = new TextBox { Text = string.Join(Environment.NewLine, station.GetStreamUrls()), AcceptsReturn = true,
                Margin = new Thickness(0, 10, 0, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
            input.SetResourceReference(BackgroundProperty, "CardBrush"); input.SetResourceReference(ForegroundProperty, "TextBrush");
            System.Windows.Automation.AutomationProperties.SetName(input, "Адреса потоков");
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            var save = new Button { Content = "Сохранить", HorizontalAlignment = HorizontalAlignment.Right };
            save.Click += (sender, args) => {
                var raw = input.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
                if (raw.Length < 1 || raw.Length > 6 || raw.Any(s => !StreamUrlValidator.IsValid(s))) { error.Text = "Нужны от 1 до 6 корректных HTTP/HTTPS адресов без учётных данных."; return; }
                Urls = StreamUrlValidator.Normalize(raw); DialogResult = true;
            };
            DockPanel.SetDock(save, Dock.Bottom);
            DockPanel.SetDock(error, Dock.Bottom);
            panel.Children.Add(save);
            panel.Children.Add(error);
            panel.Children.Add(input);
            Content = panel;
        }
    }
}
