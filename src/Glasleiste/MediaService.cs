using System;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace Glasleiste
{
    /// <summary>Liest und steuert die Musik, die gerade auf dem PC läuft (Spotify, Browser, usw.).</summary>
    public sealed class MediaService
    {
        private GlobalSystemMediaTransportControlsSessionManager? _manager;
        private GlobalSystemMediaTransportControlsSession? _session;

        public string Title { get; private set; } = "";
        public string Artist { get; private set; } = "";
        public bool IsPlaying { get; private set; }
        public bool HasSession => _session != null;
        /// <summary>Welche App spielt gerade (z. B. "Spotify.exe")?</summary>
        public string SourceApp => _session?.SourceAppUserModelId ?? "";
        public double Progress { get; private set; } // 0..1
        public System.Windows.Media.Imaging.BitmapSource? Cover { get; private set; }
        public System.Windows.Media.Color? CoverColor { get; private set; }
        private string _coverKey = "";

        public event Action? Changed;

        public async Task StartAsync()
        {
            try
            {
                _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                _manager.CurrentSessionChanged += (_, _) => Hook();
                Hook();
            }
            catch (Exception ex) { App.Log("Medien: " + ex.Message); }
        }

        private void Hook()
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnProps;
                _session.PlaybackInfoChanged -= OnPlayback;
            }
            _session = _manager?.GetCurrentSession();
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnProps;
                _session.PlaybackInfoChanged += OnPlayback;
            }
            _ = RefreshAsync();
        }

        private void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => _ = RefreshAsync();
        private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => _ = RefreshAsync();

        public async Task RefreshAsync()
        {
            try
            {
                var s = _session;
                if (s == null)
                {
                    Title = ""; Artist = ""; IsPlaying = false; Progress = 0;
                }
                else
                {
                    var props = await s.TryGetMediaPropertiesAsync();
                    Title = props?.Title ?? "";
                    Artist = props?.Artist ?? "";
                    string key = Title + "|" + Artist;
                    if (key != _coverKey)
                    {
                        _coverKey = key;
                        Cover = null; CoverColor = null;
                        if (props?.Thumbnail != null) await LoadCoverAsync(props.Thumbnail);
                    }
                    var pb = s.GetPlaybackInfo();
                    IsPlaying = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    UpdateProgress();
                }
            }
            catch (Exception ex) { App.Log("Medien lesen: " + ex.Message); }
            Changed?.Invoke();
        }

        /// <summary>Albumcover laden und seine Hauptfarbe bestimmen.</summary>
        private async Task LoadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
        {
            try
            {
                using var ras = await reference.OpenReadAsync();
                using var stream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(ras);
                var ms = new System.IO.MemoryStream();
                await stream.CopyToAsync(ms);
                ms.Position = 0;
                var img = new System.Windows.Media.Imaging.BitmapImage();
                img.BeginInit();
                img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                img.DecodePixelWidth = 96;
                img.StreamSource = ms;
                img.EndInit();
                img.Freeze();
                Cover = img;
                CoverColor = AverageColor(img);
            }
            catch (Exception ex) { App.Log("Cover: " + ex.Message); }
        }

        private static System.Windows.Media.Color AverageColor(System.Windows.Media.Imaging.BitmapSource src)
        {
            var small = new System.Windows.Media.Imaging.FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int w = small.PixelWidth, h = small.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            small.CopyPixels(px, stride, 0);
            double r = 0, g = 0, b = 0, n = 0;
            for (int i = 0; i < px.Length; i += 16) // jedes 4. Pixel reicht
            {
                double pb = px[i], pg = px[i + 1], pr = px[i + 2];
                double max = Math.Max(pr, Math.Max(pg, pb)), min = Math.Min(pr, Math.Min(pg, pb));
                double weight = 0.2 + (max - min) / 255.0; // bunte Pixel zählen mehr
                r += pr * weight; g += pg * weight; b += pb * weight; n += weight;
            }
            if (n <= 0) return System.Windows.Media.Color.FromRgb(0x7C, 0xF0, 0xB4);
            r /= n; g /= n; b /= n;
            // etwas aufhellen, damit es leuchtet
            double m = Math.Max(r, Math.Max(g, b));
            double k = m > 0 ? Math.Min(2.2, 235 / m) : 1;
            return System.Windows.Media.Color.FromRgb((byte)Math.Min(255, r * k), (byte)Math.Min(255, g * k), (byte)Math.Min(255, b * k));
        }

        public void UpdateProgress()
        {
            try
            {
                var s = _session;
                if (s == null) { Progress = 0; return; }
                var t = s.GetTimelineProperties();
                double total = (t.EndTime - t.StartTime).TotalSeconds;
                if (total <= 0) { Progress = 0; return; }
                var pos = t.Position;
                if (IsPlaying) pos += DateTimeOffset.Now - t.LastUpdatedTime;
                Progress = Math.Clamp(pos.TotalSeconds / total, 0, 1);
            }
            catch { Progress = 0; }
        }

        public async void PlayPause()
        {
            try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { }
        }

        public async void Next()
        {
            try { if (_session != null) await _session.TrySkipNextAsync(); } catch { }
        }

        public async void Previous()
        {
            try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { }
        }
    }
}
