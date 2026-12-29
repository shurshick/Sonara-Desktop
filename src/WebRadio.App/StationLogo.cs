using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using WebRadio.Core.Models;

namespace WebRadio.App
{
    // Only realized rows request images. The UI thread owns the bounded thumbnail cache.
    public sealed class StationLogo : Border
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
            { UseCookies = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 1024 * 1024 };
        private static readonly SemaphoreSlim Slots = new SemaphoreSlim(3);
        private static readonly Dictionary<string,BitmapImage> Cache = new Dictionary<string,BitmapImage>();
        private static readonly Dictionary<string,Task<BitmapImage>> Pending = new Dictionary<string,Task<BitmapImage>>();
        private static readonly Dictionary<string,string> Bundled = FindLogos();
        private int _revision;

        private static Dictionary<string,string> FindLogos()
        {
            var result = new Dictionary<string,string>();
            const string prefix = "StationLogos.";
            foreach (var name in typeof(StationLogo).Assembly.GetManifestResourceNames())
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                    result[Path.GetFileNameWithoutExtension(name.Substring(prefix.Length))] = name;
            return result;
        }

        public StationLogo()
        {
            CornerRadius = new CornerRadius(10);
            Loaded += (s,e) => Refresh();
            Unloaded += (s,e) => { _revision++; Child = null; };
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == TagProperty && IsLoaded) Refresh();
        }

        private async void Refresh()
        {
            int revision = ++_revision;
            Child = null;
            Background = Brushes.Transparent;
            if (!(Tag is RadioStation station)) return;
            Bundled.TryGetValue(station.Id ?? "", out var resource);
            var key = resource ?? station.LogoUrl?.Trim();
            BitmapImage logo = null;
            if (!string.IsNullOrEmpty(key))
            {
                if (resource == null && !Cache.ContainsKey(key))
                {
                    await Task.Delay(150);
                    if (revision != _revision) return;
                    await Slots.WaitAsync();
                    try
                    {
                        if (revision != _revision) return;
                        logo = await GetLogoAsync(null, key);
                    }
                    finally { Slots.Release(); }
                }
                else logo = await GetLogoAsync(resource, key);
                if (revision != _revision) return;
            }

            if (logo != null)
            {
                Background = Brushes.White;
                Child = new Border { CornerRadius = CornerRadius,
                    Background = new ImageBrush(logo) { Stretch = Stretch.Uniform } };
                return;
            }
            Background = (Brush)new BrushConverter().ConvertFromString(station.CoverBrush);
            Child = new TextBlock { Text = station.Initial, Foreground = Brushes.White, FontSize = 18,
                FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center };
        }

        private static async Task<BitmapImage> GetLogoAsync(string resource, string key)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            if (Pending.TryGetValue(key, out var existing)) return await existing;
            var task = LoadAsync(resource, key);
            Pending[key] = task;
            try
            {
                var image = await task;
                if (image != null)
                {
                    if (Cache.Count >= 96) Cache.Clear();
                    Cache[key] = image;
                }
                return image;
            }
            finally { Pending.Remove(key); }
        }

        private static async Task<BitmapImage> LoadAsync(string resource, string key)
        {
            try
            {
                if (resource != null)
                    return await Task.Run(() => Decode(typeof(StationLogo).Assembly.GetManifestResourceStream(resource)));
                if (!Uri.TryCreate(key, UriKind.Absolute, out var uri)) return null;
                for (int step = 0; step <= 3; step++)
                {
                    if ((uri.Scheme != "https" && uri.Scheme != "http") || uri.IsLoopback ||
                        uri.UserInfo.Length != 0 || !uri.IsDefaultPort) return null;
                    using (var response = await Client.GetAsync(uri))
                    {
                        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                        {
                            var target = response.Headers.Location;
                            if (target == null || !Uri.TryCreate(uri, target, out var next) ||
                                (uri.Scheme == "https" && next.Scheme != "https")) return null;
                            uri = next;
                            continue;
                        }
                        if (!response.IsSuccessStatusCode) return null;
                        var bytes = await response.Content.ReadAsByteArrayAsync();
                        return await Task.Run(() => Decode(new MemoryStream(bytes)));
                    }
                }
                return null;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }

        private static BitmapImage Decode(Stream stream)
        {
            using (stream)
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 96;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
    }
}
