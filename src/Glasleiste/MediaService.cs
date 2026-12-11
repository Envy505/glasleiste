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
        public double Progress { get; private set; } // 0..1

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
                    var pb = s.GetPlaybackInfo();
                    IsPlaying = pb?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    UpdateProgress();
                }
            }
            catch (Exception ex) { App.Log("Medien lesen: " + ex.Message); }
            Changed?.Invoke();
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
