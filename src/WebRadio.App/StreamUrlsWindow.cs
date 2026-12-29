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
            var panel = new StackPanel { Margin = new Thickness(22) };
            panel.Children.Add(new TextBlock { Text = "До шести HTTP/HTTPS адресов, по одному на строку. Первый — основной.", TextWrapping = TextWrapping.Wrap });
            var input = new TextBox { Text = string.Join(Environment.NewLine, station.GetStreamUrls()), AcceptsReturn = true,
                Height = 150, Margin = new Thickness(0, 14, 0, 10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
            input.SetResourceReference(BackgroundProperty, "CardBrush"); input.SetResourceReference(ForegroundProperty, "TextBrush");
            panel.Children.Add(input);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap }; panel.Children.Add(error);
            var save = new Button { Content = "Сохранить", HorizontalAlignment = HorizontalAlignment.Right };
            save.Click += (sender, args) => {
                var raw = input.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
                if (raw.Length < 1 || raw.Length > 6 || raw.Any(s => !StreamUrlValidator.IsValid(s))) { error.Text = "Нужны от 1 до 6 корректных HTTP/HTTPS адресов без учётных данных."; return; }
                Urls = StreamUrlValidator.Normalize(raw); DialogResult = true;
            };
            panel.Children.Add(save); Content = panel;
        }
    }
}
