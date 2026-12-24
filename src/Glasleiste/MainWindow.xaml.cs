using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Glasleiste
{
    public partial class MainWindow : Window
    {
        private const double FullTileSize = 44, MinTileSize = 26;
        private double TileSize = FullTileSize; // wird nur kleiner, wenn sonst nicht alle Apps auf den Bildschirm passen
        private const double TileGap = 3;
        private const double MagnifyRange = 110; // wie weit die Vergrößerung zu den Nachbarn reicht (Pixel)

        private readonly GlassWindow _glass = new();
        private readonly MediaService _media = new();
        private readonly List<Tile> _tiles = new();
        // Maus-Abfrage: schnell nur, wenn die Maus in der Nähe ist, sonst ganz gemütlich
        private readonly DispatcherTimer _glowTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(200) };
        private bool _animating;
        private bool _barShown;
        public bool HiddenForFullscreen => IsFullscreen(Native.MainMonitor);
        private readonly DispatcherTimer _slowTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly List<Storyboard> _waveAnims = new();
        private IntPtr _hwnd;
        private Color _accent;
        private int _tick;
        private bool _hiddenForFullscreen;
        private double _rimOpacity, _rimTarget;
        private bool _wasExtra;
        private double _totalExtra;             // wie viel breiter die Symbole gerade durch Vergrößern sind
        private const double SideReserve = 200; // Platz links und rechts im Fenster zum Wachsen
        private int _openMenus;

        // Ziehen zum Sortieren
        private Tile? _pressTile;
        private double _pressX;
        private bool _dragging;
        private int _dragSlot;

        // Offene Fenster und Vorschau
        private PreviewWindow? _preview;
        private Tile? _previewTile;
        private Tile? _hoverTile;
        private DateTime _previewAwaySince = DateTime.MaxValue;
        private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

        // Ausblenden und Aufploppen am unteren Rand
        private Native.RECT _screen = Native.MainMonitor; // hier ist die Leiste gerade, zuhause ist sie auf dem Hauptmonitor
        private bool _revealed = true;
        private bool _sliding;
        private int _slide; // zählt mit, damit das Ende einer überholten Bewegung nichts mehr ändert
        private int _edgeLooks; // wie oft hintereinander die Maus schon ganz unten war
        private DateTime _awaySince = DateTime.MaxValue;

        private sealed class Tile
        {
            public PinnedApp? App; // null = Start-Knopf
            public bool IsStart => App == null;
            public string? RunningKey; // gesetzt = geöffnete App, die nicht angeheftet ist
            public DateTime MissingSince = DateTime.MaxValue;
            public Button Button = null!;
            public double ShiftTarget;
            public Grid Root = null!;
            public ScaleTransform Scale = null!;
            public TranslateTransform Shift = null!;
            public int Index;
            public TranslateTransform Hop = null!;
            public Ellipse Dot = null!;
            public double Current = 1, Target = 1;
        }

        public MainWindow()
        {
            InitializeComponent();

            // Das Fenster ist nur so groß wie die Leiste (plus etwas Rand) und sitzt unten in der Mitte
            SizeChanged += (_, _) => Reposition();

            _accent = ParseColor(App.Settings.Accent);
            ApplyAccent();
            ApplyTint();
            ApplyGlassStyle();
            BuildSettings();
            BuildCalendarHead();
            WatchPopupClosing(VolumePopup, CalendarPopup, SettingsPopup);

            _glass.Show();
            Owner = _glass; // so liegt die Leiste immer über dem Glas

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, false);
                Native.MakeDwmTransparent(_hwnd);
                HwndSource.FromHwnd(_hwnd)?.AddHook(OnWindowMessage);
            };

            ReloadApps();
            UpdateClock();
            UpdateVolumeIcon();
            BarBase.Visibility = App.Settings.Blur ? Visibility.Collapsed : Visibility.Visible;
            SetupWaves();

            _media.Changed += () => Dispatcher.BeginInvoke(new Action(UpdateMedia));
            _ = _media.StartAsync();

            WindowTracker.StartWatchingForeground();
            WindowTracker.ForegroundChanged += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdateRunningDots));
            WindowTracker.ForegroundChanged += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdateDesktopState));
            UpdateDesktopState();
            _hoverTimer.Tick += (_, _) => OnHoverTimer();

            _glowTimer.Tick += (_, _) => UpdateGlow();
            _glowTimer.Start();
            _slowTimer.Tick += (_, _) => OnSlowTick();
            _slowTimer.Start();
        }

        // ================= Farben =================

        private static Color ParseColor(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch { return Color.FromRgb(0x7C, 0xF0, 0xB4); }
        }

        private void ApplyAccent()
        {
            var a = _accent;
            HaloStop.Color = Color.FromArgb(0x99, a.R, a.G, a.B);
            HaloMid.Color = Color.FromArgb(0x33, a.R, a.G, a.B);
            HaloEnd.Color = Color.FromArgb(0, a.R, a.G, a.B);
            MediaGlowStop.Color = Color.FromArgb(0x80, a.R, a.G, a.B);
            MediaGlowEnd.Color = Color.FromArgb(0, a.R, a.G, a.B);
            foreach (var t in _tiles) t.Dot.Fill = new SolidColorBrush(a);
            ((GradientStop)RimBrush.GradientStops[0]).Color = a; // Mitte in der Leuchtfarbe statt weiß
            RimAccent.Color = Color.FromArgb(0xCC, a.R, a.G, a.B);
            ((GradientStop)RimBrush.GradientStops[2]).Color = Color.FromArgb(0, a.R, a.G, a.B);
            var brush = new SolidColorBrush(a);
            brush.Freeze();
            foreach (var r in new[] { W1, W2, W3, W4 }) r.Fill = brush;
            MediaProgress.Fill = brush;
        }

        // ================= Angeheftete Programme =================

        public void ReloadApps()
        {
            AppsPanel.Children.Clear();
            _tiles.Clear();
            _totalExtra = 0;
            var start = CreateTile(null);
            _tiles.Add(start);
            AppsPanel.Children.Add(start.Root);
            foreach (var app in PinnedApps.Load())
            {
                var tile = CreateTile(app);
                tile.Index = _tiles.Count;
                _tiles.Add(tile);
                AppsPanel.Children.Add(tile.Root);
            }
            UpdateRunningDots();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FitWindow));
        }

        // ================= Geöffnete Apps, die nicht angeheftet sind =================

        private readonly List<string> _runningKeys = new(); // Reihenfolge, in der die Apps geöffnet wurden
        private DispatcherTimer? _goneTimer;

        private static List<AppWindow> WindowsOf(Tile tile, List<AppWindow> all) =>
            tile.App == null ? new List<AppWindow>()
            : tile.RunningKey != null ? all.FindAll(w => WindowTracker.GroupKey(w) == tile.RunningKey)
            : WindowTracker.For(tile.App, all);

        /// <summary>Hinter den angehefteten Programmen stehen alle anderen offenen Apps, wie in der Windows-Taskleiste.</summary>
        private void SyncRunningApps(List<AppWindow> all)
        {
            if (_dragging) return;
            var covered = new HashSet<IntPtr>();
            foreach (var t in _tiles)
                if (t.App != null && t.RunningKey == null)
                    foreach (var w in WindowTracker.For(t.App, all)) covered.Add(w.Hwnd);

            var open = new Dictionary<string, AppWindow>();
            foreach (var w in all)
                if (!covered.Contains(w.Hwnd) && WindowTracker.GroupKey(w) is { } key) open.TryAdd(key, w);

            bool changed = false;
            foreach (var t in _tiles.Where(t => t.RunningKey != null).ToList())
            {
                if (open.ContainsKey(t.RunningKey!)) { t.MissingSince = DateTime.MaxValue; continue; }
                // Kurz warten: beim Starten wechseln viele Apps vom Ladebild zum richtigen Fenster
                if (t.MissingSince == DateTime.MaxValue) { t.MissingSince = DateTime.Now; CheckAgainSoon(); continue; }
                if ((DateTime.Now - t.MissingSince).TotalMilliseconds < 500) continue;
                if (_previewTile == t) ClosePreview();
                if (_hoverTile == t) { _hoverTile = null; _hoverTimer.Stop(); }
                _tiles.Remove(t);
                AppsPanel.Children.Remove(t.Root);
                _runningKeys.Remove(t.RunningKey!);
                changed = true;
            }
            _runningKeys.RemoveAll(k => !open.ContainsKey(k) && !_tiles.Exists(t => t.RunningKey == k));
            foreach (var key in open.Keys) if (!_runningKeys.Contains(key)) _runningKeys.Add(key);

            foreach (var key in _runningKeys)
            {
                if (_tiles.Exists(t => t.RunningKey == key)) continue;
                try
                {
                    var tile = CreateTile(PinnedApps.FromWindow(open[key]), key);
                    _tiles.Add(tile);
                    AppsPanel.Children.Add(tile.Root);
                    tile.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                    changed = true;
                }
                catch (Exception ex) { App.Log("Offene App anzeigen: " + ex.Message); }
            }
            if (!changed) return;
            for (int i = 0; i < _tiles.Count; i++) _tiles[i].Index = i;
            StartAnimating();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(FitWindow));
        }

        private void CheckAgainSoon()
        {
            if (_goneTimer == null)
            {
                _goneTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _goneTimer.Tick += (_, _) => { _goneTimer.Stop(); UpdateRunningDots(); };
            }
            _goneTimer.Stop();
            _goneTimer.Start();
        }

        // ================= Platz auf dem Bildschirm =================

        private const double EdgeSpace = 60; // bleibt links und rechts frei, auch damit Symbole beim Vergrößern Platz haben
        private const double MediaFull = 250, MediaNarrow = 200, MediaButtons = 146, MediaMini = 90;
        private double _fittedScreen;

        private double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX; // Skalierung vom Monitor, auf dem die Leiste ist
        private double ScreenWidth => (_screen.Right - _screen.Left) / Dpi;

        /// <summary>
        /// Passen nicht alle Apps auf den Bildschirm, wird zuerst die Musikleiste schmaler:
        /// kürzerer Titel, dann nur noch Cover und Knöpfe, dann nur Cover und Pause.
        /// Erst wenn das nicht reicht, werden die Symbole kleiner.
        /// </summary>
        private void FitContent()
        {
            Bar.UpdateLayout();
            if (Bar.ActualWidth <= 0) return; // noch nie gezeigt: OnSlowTick versucht es wieder
            _fittedScreen = ScreenWidth;
            double other = NaturalWidth() - MediaPill.ActualWidth - _tiles.Count * (TileSize + 2 * TileGap);
            double free = _fittedScreen - 2 * EdgeSpace - other - _tiles.Count * (FullTileSize + 2 * TileGap);

            double media = free >= MediaNarrow ? Math.Min(Math.Floor(free), MediaFull) : free >= MediaButtons ? MediaButtons : MediaMini;
            double size = free >= MediaMini ? FullTileSize
                : Math.Clamp(Math.Floor(FullTileSize - (MediaMini - free) / _tiles.Count), MinTileSize, FullTileSize);
            if (media == MediaPill.Width && size == TileSize) return;

            MediaPill.Width = media;
            MediaText.Visibility = media >= MediaNarrow ? Visibility.Visible : Visibility.Collapsed;
            PrevButton.Visibility = NextButton.Visibility = media >= MediaButtons ? Visibility.Visible : Visibility.Collapsed;
            if (size != TileSize)
            {
                TileSize = size;
                AppsPanel.VerticalAlignment = size < FullTileSize ? VerticalAlignment.Center : VerticalAlignment.Bottom;
                foreach (var t in _tiles) ApplyTileSize(t);
            }
            Bar.UpdateLayout();
            UpdateMediaProgress();
        }

        private void ApplyTileSize(Tile t)
        {
            t.Root.Width = t.Root.Height = TileSize;
            t.Button.LayoutTransform = TileSize < FullTileSize ? new ScaleTransform(TileSize / FullTileSize, TileSize / FullTileSize) : Transform.Identity;
        }

        /// <summary>Wie viel breiter die Symbole im Moment durch das Vergrößern sind.</summary>
        private double ExtraWidth() => _tiles.Sum(t => t.Root.Margin.Left + t.Root.Margin.Right - 2 * TileGap);

        /// <summary>
        /// So breit will die Leiste ohne Vergrößerung sein. Bar.ActualWidth taugt dafür nicht:
        /// das hört an der Fensterbreite auf, auch wenn der Inhalt breiter ist.
        /// </summary>
        private double NaturalWidth() =>
            BarContent.Children.OfType<UIElement>().Sum(e => e.DesiredSize.Width) - ExtraWidth()
            + Bar.Padding.Left + Bar.Padding.Right + Bar.BorderThickness.Left + Bar.BorderThickness.Right;

        /// <summary>Fensterbreite = Leiste ohne Vergrößerung + Platz zum Wachsen.</summary>
        private void FitWindow()
        {
            FitContent();
            if (Bar.ActualWidth <= 0) return;
            double natural = NaturalWidth();
            double w = Math.Ceiling(Math.Max(natural, Math.Min(natural + 2 * SideReserve, ScreenWidth)));
            if (Math.Abs(Width - w) > 0.5) Width = w;
            Reposition();
        }

        /// <summary>Neues, schlichtes Start-Symbol: vier weiche Kacheln.</summary>
        private static UIElement CreateStartIcon()
        {
            var fill = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xC8, 0xDC, 0xFF), 45);
            fill.Freeze();
            var g = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2, Width = 20, Height = 20 };
            for (int i = 0; i < 4; i++)
                g.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = fill, Margin = new Thickness(1.3), Opacity = 0.92 });
            return g;
        }

        private Tile CreateTile(PinnedApp? app, string? runningKey = null)
        {
            var tile = new Tile { App = app, RunningKey = runningKey };
            tile.Scale = new ScaleTransform(1, 1);
            tile.Shift = new TranslateTransform();
            tile.Hop = new TranslateTransform();

            FrameworkElement img;
            if (app == null)
            {
                img = (FrameworkElement)CreateStartIcon();
                img.RenderTransform = tile.Hop;
            }
            else
            {
                var image = new Image { Source = app.Icon, Width = 28, Height = 28, RenderTransform = tile.Hop };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                img = image;
            }

            var button = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Background = (Brush)FindResource("TileFill"),
                Width = FullTileSize,
                Height = FullTileSize,
                Content = img
            };
            tile.Button = button;
            System.Windows.Automation.AutomationProperties.SetName(button, app?.Name ?? "Start"); // für Vorleseprogramme
            if (app == null)
            {
                button.Click += (_, _) => ToggleStartMenu();
            }
            else
            {
                button.Click += (_, _) => LaunchTile(tile);
                button.MouseRightButtonUp += (_, e) => { ShowTileMenu(tile); e.Handled = true; };
                if (runningKey == null) // sortieren lassen sich nur angeheftete Programme
                    button.PreviewMouseLeftButtonDown += (_, e) => { _pressTile = tile; _pressX = e.GetPosition(AppsPanel).X; };
                button.MouseEnter += (_, _) => { _hoverTile = tile; _hoverTimer.Stop(); _hoverTimer.Start(); };
                // Testmodus: mittlere Maustaste = neues Fenster, Mausrad = Fenster durchblättern
                // Mittlere Maustaste = neues Fenster, Mausrad = durch die Fenster blättern
                button.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { StartApp(tile); e.Handled = true; } };
                button.MouseWheel += (_, e) => { CycleWindows(tile, e.Delta < 0 ? 1 : -1); e.Handled = true; };
                button.MouseLeave += (_, _) => { if (_hoverTile == tile) { _hoverTile = null; _hoverTimer.Stop(); } };
            }

            tile.Dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = new SolidColorBrush(_accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };

            tile.Root = new Grid
            {
                Width = TileSize,
                Height = TileSize,
                Margin = new Thickness(TileGap, 0, TileGap, 0),
                RenderTransform = new TransformGroup { Children = { tile.Scale, tile.Shift } },
                RenderTransformOrigin = new Point(0.5, 1)
            };
            tile.Root.Children.Add(button);
            tile.Root.Children.Add(tile.Dot);
            ApplyTileSize(tile);
            return tile;
        }

        /// <summary>Klick auf eine App: wie bei der Windows-Taskleiste.</summary>
        private void LaunchTile(Tile tile)
        {
            if (tile.App == null) return;
            var wins = WindowsOf(tile, WindowTracker.Snapshot());
            if (wins.Count == 1)
            {
                var w = wins[0];
                // Ist es schon vorne? Dann verkleinern, sonst nach vorne holen
                if (w.Hwnd == WindowTracker.LastForeground && !WindowTracker.IsMinimized(w.Hwnd)) WindowTracker.Minimize(w.Hwnd);
                else WindowTracker.Activate(w.Hwnd);
                ClosePreview();
                return;
            }
            if (wins.Count > 1)
            {
                ShowPreview(tile, wins);
                return;
            }
            StartApp(tile);
        }

        private void CycleWindows(Tile tile, int dir)
        {
            if (tile.App == null) return;
            var wins = WindowsOf(tile, WindowTracker.Snapshot());
            if (wins.Count == 0) return;
            int i = wins.FindIndex(w => w.Hwnd == WindowTracker.LastForeground);
            int next = i < 0 ? 0 : (i + dir + wins.Count) % wins.Count;
            WindowTracker.Activate(wins[next].Hwnd);
            ClosePreview();
        }

        // Testmodus: Doppelklick auf eine freie Stelle der Leiste zeigt den Desktop
        private void Bar_LeftDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;
            if (e.OriginalSource == Bar || e.OriginalSource == BarContent || e.OriginalSource == AppsPanel)
            {
                Native.ShowDesktop();
                e.Handled = true;
            }
        }

        // Mausrad auf dem Musik-Player: Lautstärke nur der App, aus der die Musik kommt
        private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromMilliseconds(1300) };
        private void Media_Wheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            float step = e.Delta > 0 ? 0.05f : -0.05f;
            float? v = _media.HasSession ? AppVolume.Change(_media.SourceApp, step) : null;
            if (v is float level)
            {
                MediaArtist.Text = $"Lautstärke {Math.Round(level * 100)} %";
                MediaProgress.Width = Math.Max(0, MediaPill.ActualWidth - 22) * level;
            }
            else
            {
                // App nicht gefunden: dann eben die PC-Lautstärke
                Native.PressKey(e.Delta > 0 ? (byte)0xAF : (byte)0xAE);
                MediaArtist.Text = "Lautstärke (ganzer PC)";
            }
            _volumeTimer.Stop();
            _volumeTimer.Tick -= VolumeTimer_Tick;
            _volumeTimer.Tick += VolumeTimer_Tick;
            _volumeTimer.Start();
        }

        // ---------- Lautstärke-Knopf und Mixer ----------
        private readonly DispatcherTimer _mixerTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private bool _mixerSync;
        private string _mixerKey = "";

        private static Geometry VolumeGeometry(float level, bool muted)
        {
            var d = "M3.5,9.5 h3 l5,-4 v13 l-5,-4 h-3 z";
            if (muted || level <= 0.001f) d += " M15.5,9.5 l5,5 M20.5,9.5 l-5,5";
            else
            {
                d += " M15,9.8 a3,3 0 0 1 0,4.4";
                if (level > 0.33f) d += " M17.4,7.6 a6,6 0 0 1 0,8.8";
                if (level > 0.66f) d += " M19.8,5.4 a9,9 0 0 1 0,13.2";
            }
            return Geometry.Parse(d);
        }

        private void UpdateVolumeIcon()
        {
            try { VolIcon.Data = VolumeGeometry(AppVolume.GetMaster(), AppVolume.GetMasterMute()); }
            catch { }
        }

        // ---------- Fenster der Leiste per zweitem Klick schließen ----------
        private System.Windows.Controls.Primitives.Popup? _closedByPress;
        private DateTime _closedByPressAt;

        /// <summary>
        /// Beim Drücken auf den eigenen Knopf schließt sich ein offenes Fenster von selbst.
        /// Das merken wir uns, damit das Loslassen es nicht gleich wieder öffnet.
        /// </summary>
        private void WatchPopupClosing(params System.Windows.Controls.Primitives.Popup[] popups)
        {
            var isOpen = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(
                System.Windows.Controls.Primitives.Popup.IsOpenProperty, typeof(System.Windows.Controls.Primitives.Popup));
            foreach (var popup in popups)
                isOpen.AddValueChanged(popup, (_, _) =>
                {
                    if (popup.IsOpen || Mouse.LeftButton != MouseButtonState.Pressed) return;
                    if (popup.PlacementTarget is not FrameworkElement button) return;
                    if (!new Rect(button.RenderSize).Contains(Mouse.GetPosition(button))) return;
                    _closedByPress = popup;
                    _closedByPressAt = DateTime.Now;
                });
        }

        private bool ClosedByThisClick(System.Windows.Controls.Primitives.Popup popup)
        {
            bool yes = _closedByPress == popup && (DateTime.Now - _closedByPressAt).TotalSeconds < 1;
            _closedByPress = null;
            return yes;
        }

        private void Volume_Click(object sender, MouseButtonEventArgs e)
        {
            if (ClosedByThisClick(VolumePopup)) return;
            if (VolumePopup.IsOpen) { VolumePopup.IsOpen = false; return; }
            VolumePopup.IsOpen = true;
        }

        private void Volume_Wheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            float v = AppVolume.GetMaster() + (e.Delta > 0 ? 0.02f : -0.02f);
            AppVolume.SetMaster(v);
            if (e.Delta > 0 && AppVolume.GetMasterMute()) AppVolume.SetMasterMute(false);
            UpdateVolumeIcon();
            if (VolumePopup.IsOpen) RefreshMixer(false);
        }

        private void VolumePopup_Opened(object? sender, EventArgs e)
        {
            _mixerKey = "";
            RefreshMixer(true);
            Theme.Rise(VolumeCard, new Point(0.5, 1));
            _mixerTimer.Tick -= MixerTimer_Tick;
            _mixerTimer.Tick += MixerTimer_Tick;
            _mixerTimer.Start();
        }

        private void VolumePopup_Closed(object? sender, EventArgs e)
        {
            _mixerTimer.Stop();
            VolumeApps.Children.Clear();
            _mixerKey = "";
        }

        private void MixerTimer_Tick(object? sender, EventArgs e) => RefreshMixer(false);

        /// <summary>Werte neu einlesen; die App-Liste nur neu bauen, wenn Apps dazukommen oder weggehen.</summary>
        private void RefreshMixer(bool force)
        {
            _mixerSync = true;
            try
            {
                var accent = new SolidColorBrush(_accent);
                MasterSlider.Foreground = accent;
                float master = AppVolume.GetMaster();
                bool muted = AppVolume.GetMasterMute();
                if (!MasterSlider.IsMouseCaptureWithin) MasterSlider.Value = master;
                MasterPct.Text = $"{Math.Round(master * 100)}";
                MasterIcon.Data = VolumeGeometry(master, muted);
                MasterSlider.Opacity = muted ? 0.45 : 1;
                VolIcon.Data = MasterIcon.Data;

                var apps = AppVolume.ListApps();
                string key = string.Join("|", apps.Select(a => a.Name + "#" + a.Parts.Count));
                if (force || key != _mixerKey)
                {
                    _mixerKey = key;
                    VolumeApps.Children.Clear();
                    foreach (var app in apps) VolumeApps.Children.Add(BuildMixerRow(app, accent));
                }
                else
                {
                    // nur Werte auffrischen (z. B. wenn die App selbst leiser gestellt wurde)
                    for (int i = 0; i < apps.Count && i < VolumeApps.Children.Count; i++)
                        if (VolumeApps.Children[i] is Grid row && row.Tag is Action<AppVolume.AppAudio> update) update(apps[i]);
                }
                VolumeEmpty.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { App.Log("Mixer: " + ex.Message); }
            finally { _mixerSync = false; }
        }

        private Grid BuildMixerRow(AppVolume.AppAudio app, Brush accent)
        {
            var current = app;
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

            // Symbol der App; Klick darauf = stumm schalten
            var iconHost = new Grid { Width = 30, Height = 30 };
            if (BitmapSourceOrNull(app.ExePath) is { } bmp)
                iconHost.Children.Add(new Image { Source = bmp, Width = 22, Height = 22 });
            else
                iconHost.Children.Add(new Viewbox { Width = 18, Height = 18, Child = new System.Windows.Shapes.Path { Width = 24, Height = 24, Stroke = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8)), StrokeThickness = 1.7, StrokeLineJoin = PenLineJoin.Round, Data = VolumeGeometry(1, false) } });
            var muteMark = new Border
            {
                Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1F, 0x2B)),
                Child = new System.Windows.Shapes.Path { Data = Geometry.Parse("M3.5,3.5 l6,6 M9.5,3.5 l-6,6"), Stroke = Brushes.White, StrokeThickness = 1.4, Width = 13, Height = 13 },
            };
            iconHost.Children.Add(muteMark);
            var muteButton = new Button { Style = (Style)FindResource("IconButton"), Width = 30, Height = 30, Content = iconHost, HorizontalAlignment = HorizontalAlignment.Left };
            row.Children.Add(muteButton);

            var middle = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
            middle.Children.Add(new TextBlock { Text = app.Name, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDE)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0, 0, -2) });
            var slider = new Slider { Minimum = 0, Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, Foreground = accent };
            middle.Children.Add(slider);
            Grid.SetColumn(middle, 1);
            row.Children.Add(middle);

            var pct = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            Grid.SetColumn(pct, 2);
            row.Children.Add(pct);

            void Show(AppVolume.AppAudio a)
            {
                current = a;
                float v = a.Volume;
                bool m = a.Muted;
                if (!slider.IsMouseCaptureWithin) slider.Value = v;
                pct.Text = $"{Math.Round(v * 100)}";
                muteMark.Visibility = m ? Visibility.Visible : Visibility.Collapsed;
                slider.Opacity = m ? 0.45 : 1;
                iconHost.Opacity = m ? 0.6 : 1;
            }
            Show(app);
            row.Tag = (Action<AppVolume.AppAudio>)Show;

            slider.ValueChanged += (_, e) =>
            {
                if (_mixerSync) return;
                try
                {
                    current.SetVolume((float)e.NewValue);
                    if (current.Muted && e.NewValue > e.OldValue) current.SetMuted(false);
                    _mixerSync = true; Show(current); _mixerSync = false;
                }
                catch (Exception ex) { App.Log("Mixer: " + ex.Message); }
            };
            muteButton.Click += (_, _) =>
            {
                try { current.SetMuted(!current.Muted); _mixerSync = true; Show(current); _mixerSync = false; }
                catch (Exception ex) { App.Log("Mixer: " + ex.Message); }
            };
            return row;
        }

        private static System.Windows.Media.Imaging.BitmapSource? BitmapSourceOrNull(string exe)
        {
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
            try { return Native.GetShellIcon(exe, 32); } catch { return null; }
        }

        private void MasterSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_mixerSync || !IsLoaded) return;
            AppVolume.SetMaster((float)e.NewValue);
            if (e.NewValue > e.OldValue && AppVolume.GetMasterMute()) AppVolume.SetMasterMute(false);
            float v = (float)e.NewValue;
            bool muted = AppVolume.GetMasterMute();
            MasterPct.Text = $"{Math.Round(v * 100)}";
            MasterIcon.Data = VolumeGeometry(v, muted);
            MasterSlider.Opacity = muted ? 0.45 : 1;
            VolIcon.Data = MasterIcon.Data;
        }

        private void MasterMute_Click(object sender, RoutedEventArgs e)
        {
            AppVolume.SetMasterMute(!AppVolume.GetMasterMute());
            RefreshMixer(false);
        }

        private void VolumeMore_Click(object sender, RoutedEventArgs e)
        {
            VolumePopup.IsOpen = false;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("Mixer öffnen: " + ex.Message); }
        }

        private void VolumeTimer_Tick(object? sender, EventArgs e)
        {
            _volumeTimer.Stop();
            UpdateMedia();
        }

        private void TestMode_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.TestMode = TestModeToggle.IsChecked == true;
            App.Settings.Save();
            TestModeToggle.Content = App.Settings.TestMode ? "An" : "Aus";
            UpdateMedia();
        }

        private void StartApp(Tile tile)
        {
            if (tile.App is { CanStart: false }) return;
            // Hüpfen: zweimal hoch und runter
            var hop = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100) };
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(-16, KeyTime.FromPercent(0.2), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.45), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(-10, KeyTime.FromPercent(0.65), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.9), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            tile.Hop.BeginAnimation(TranslateTransform.YProperty, hop);

            if (tile.App == null) return;
            tile.App.Launch();
            if (tile.App.TargetExe != null || tile.App.IsStoreApp)
            {
                tile.Dot.Visibility = Visibility.Visible;
                var pop = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300));
                tile.Dot.BeginAnimation(OpacityProperty, pop);
            }
        }

        private void ShowTileMenu(Tile tile)
        {
            if (tile.App == null) return;
            var items = App.Settings.PinnedItems!;
            int i = items.IndexOf(tile.App.Item);
            var menu = new ContextMenu();
            var left = new MenuItem { Header = "Nach links", IsEnabled = i > 0 };
            left.Click += (_, _) => MoveItem(i, i - 1);
            var right = new MenuItem { Header = "Nach rechts", IsEnabled = i >= 0 && i < items.Count - 1 };
            right.Click += (_, _) => MoveItem(i, i + 1);
            var remove = new MenuItem { Header = "Aus der Leiste entfernen" };
            remove.Click += (_, _) => { items.Remove(tile.App.Item); App.Settings.Save(); ReloadApps(); };
            menu.Items.Add(new MenuItem { Header = tile.App.Name, IsEnabled = false });
            TrackMenu(menu);
            menu.Items.Add(new Separator());
            var newWin = new MenuItem { Header = "Neues Fenster" };
            newWin.Click += (_, _) => StartApp(tile);
            if (tile.App.CanStart) menu.Items.Add(newWin);
            var wins = WindowsOf(tile, WindowTracker.Snapshot());
            foreach (var w in wins)
            {
                string t = w.Title.Length > 50 ? w.Title[..50] + " …" : w.Title;
                var mi = new MenuItem { Header = t };
                var h = w.Hwnd;
                mi.Click += (_, _) => WindowTracker.Activate(h);
                menu.Items.Add(mi);
            }
            if (wins.Count > 0)
            {
                var closeAll = new MenuItem { Header = wins.Count == 1 ? "Fenster schließen" : "Alle Fenster schließen" };
                closeAll.Click += (_, _) => { foreach (var w in wins) WindowTracker.Close(w.Hwnd); };
                menu.Items.Add(closeAll);
            }
            if (TaskEnder.CanEnd(tile.App, wins))
            {
                // Viele Apps (Discord, Steam …) laufen nach dem Schließen unsichtbar weiter: dann ist das hier der einzige Weg
                var end = new MenuItem
                {
                    Header = wins.Count > 0 ? "Task beenden" : "Task beenden (läuft im Hintergrund)",
                    ToolTip = "Beendet die App komplett, auch im Hintergrund. Nicht Gespeichertes kann verloren gehen."
                };
                end.Click += (_, _) => EndTask(tile);
                menu.Items.Add(end);
            }
            if (tile.RunningKey == null)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(left);
                menu.Items.Add(right);
                menu.Items.Add(remove);
            }
            else if (tile.App.CanStart)
            {
                var pin = new MenuItem { Header = "An die Leiste anheften" };
                pin.Click += (_, _) => AddItem(tile.App.Item);
                menu.Items.Add(new Separator());
                menu.Items.Add(pin);
            }
            menu.IsOpen = true;
        }

        /// <summary>Beendet eine App komplett. Solange das dauert, ist ihr Symbol blass und nicht anklickbar.</summary>
        private async void EndTask(Tile tile)
        {
            var app = tile.App!;
            var wins = WindowsOf(tile, WindowTracker.Snapshot()); // neu nachsehen, das Menü kann lange offen gewesen sein
            void Busy(bool on)
            {
                tile.Root.IsHitTestVisible = !on;
                tile.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 0.35 : 1, TimeSpan.FromMilliseconds(180)));
            }

            ClosePreview();
            Busy(true);
            var result = TaskEnder.Result.Cancelled;
            // Fragt die App erst noch etwas, wird das Symbol wieder frei: Ein zweites „Task beenden“ wartet dann nicht mehr
            Action onQuestion = () => Dispatcher.BeginInvoke(new Action(() => Busy(false)));
            try { result = await System.Threading.Tasks.Task.Run(() => TaskEnder.End(app, wins, onQuestion)); }
            catch (Exception ex) { App.Log("Task beenden: " + ex.Message); }
            Busy(false);
            UpdateRunningDots();
            if (result != TaskEnder.Result.NoRights) return;

            var answer = MessageBox.Show(
                $"„{app.Name}“ läuft mit besonderen Rechten, zum Beispiel als Administrator. Deshalb darf die Glasleiste es nicht beenden.\n\n" +
                "Soll sich der Task-Manager öffnen? Dort klappt es meistens.",
                "Task beenden", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer != MessageBoxResult.Yes) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe") { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("Task-Manager öffnen: " + ex.Message); }
        }

        private void MoveItem(int from, int to)
        {
            var items = App.Settings.PinnedItems!;
            if (from < 0 || to < 0 || from >= items.Count || to >= items.Count) return;
            var it = items[from];
            items.RemoveAt(from);
            items.Insert(to, it);
            App.Settings.Save();
            ReloadApps();
        }

        public void AddProgram()
        {
            var picker = new AppPicker();
            if (picker.ShowDialog() == true && picker.Chosen != null) AddItem(picker.Chosen);
        }

        private void AddItem(PinnedItem item)
        {
            var items = App.Settings.PinnedItems ??= new List<PinnedItem>();
            if (items.Any(x => string.Equals(x.Path, item.Path, StringComparison.OrdinalIgnoreCase))) return;
            items.Add(item);
            App.Settings.Save();
            ReloadApps();
        }

        public void ImportFromWindows()
        {
            App.Settings.PinnedItems = PinnedApps.ImportFromWindowsTaskbar();
            App.Settings.Save();
            ReloadApps();
        }

        // Programm oder Verknüpfung direkt auf die Symbole ziehen
        private void Apps_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                foreach (var f in files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
                    AddItem(new PinnedItem { Name = System.IO.Path.GetFileNameWithoutExtension(f), Path = f });
            e.Handled = true;
        }

        private void UpdateRunningDots()
        {
            var all = WindowTracker.Snapshot();
            SyncRunningApps(all);
            foreach (var t in _tiles)
            {
                if (t.App == null) continue;
                var wins = WindowsOf(t, all);
                bool active = wins.Exists(w => w.Hwnd == WindowTracker.LastForeground);
                t.Dot.Visibility = wins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                t.Dot.Width = active ? 14 : 5; // aktive App bekommt einen längeren Strich
            }
        }

        // ================= Vergrößern wie bei einem Dock =================

        private void Apps_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging) return;
            double strength = Math.Clamp(App.Settings.MagnifyStrength, 0, 1.0);
            if (!App.Settings.Magnify || strength < 0.02) return;
            // Position so rechnen, als wäre nichts vergrößert: dann zittert nichts.
            // Die Leiste wächst zu beiden Seiten gleich, daher die Hälfte abziehen.
            double x = e.GetPosition(AppsPanel).X - _totalExtra / 2;
            double step = TileSize + 2 * TileGap;
            foreach (var t in _tiles)
            {
                double center = t.Index * step + TileGap + TileSize / 2;
                double k = Math.Max(0, 1 - Math.Abs(x - center) / MagnifyRange);
                t.Target = 1 + strength * k * k * (3 - 2 * k);
            }
            StartAnimating();
        }

        private void Apps_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_dragging) return;
            foreach (var t in _tiles) t.Target = 1;
            StartAnimating();
        }

        /// <summary>Animation nur laufen lassen, solange sich etwas bewegt (spart Leistung).</summary>
        private void StartAnimating()
        {
            if (_animating) return;
            _animating = true;
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            bool moving = false, resized = false;

            // Vergrößern: Symbole wachsen und schieben die Nachbarn zur Seite (wie beim Mac-Dock)
            double total = 0;
            foreach (var t in _tiles)
            {
                if (Math.Abs(t.Current - t.Target) >= 0.002)
                {
                    t.Current += (t.Target - t.Current) * 0.3;
                    moving = resized = true;
                }
                else if (t.Current != t.Target) { t.Current = t.Target; resized = true; }
                double extra = (t.Current - 1) * TileSize;
                total += extra;
                if (resized)
                {
                    t.Scale.ScaleX = t.Scale.ScaleY = t.Current;
                    t.Root.Margin = new Thickness(TileGap + extra / 2, 0, TileGap + extra / 2, 0);
                }
            }
            _totalExtra = total;

            // Rand-Leuchten weich ein- und ausblenden
            if (Math.Abs(_rimTarget - _rimOpacity) > 0.004)
            {
                _rimOpacity += (_rimTarget - _rimOpacity) * 0.25;
                moving = true;
            }
            else _rimOpacity = _rimTarget;
            double g = Math.Clamp(App.Settings.GlowStrength, 0, 1);
            Rim.Opacity = _rimOpacity * g;
            Halo.Opacity = _rimOpacity * 0.55 * g;

            if (resized && _revealed)
            {
                // Sofort mitziehen, damit das Glas beim Schrumpfen nicht kurz übersteht
                Bar.UpdateLayout();
                SyncGlass();
            }
            if (resized || _sliding || _wasExtra != (_totalExtra > 0.5)) { _wasExtra = _totalExtra > 0.5; UpdateRegion(); }
            if (_sliding) moving = true;

            if (!moving)
            {
                CompositionTarget.Rendering -= OnFrame;
                _animating = false;
            }
        }

        // ================= Fenster-Vorschau =================

        private void OnHoverTimer()
        {
            _hoverTimer.Stop();
            var tile = _hoverTile;
            if (tile?.App == null || _dragging || !tile.Root.IsMouseOver) return;
            if (_previewTile == tile && _preview != null) return;
            var wins = WindowsOf(tile, WindowTracker.Snapshot());
            if (wins.Count == 0) { ClosePreview(); return; }
            ShowPreview(tile, wins);
        }

        private void ShowPreview(Tile tile, List<AppWindow> wins)
        {
            ClosePreview();
            if (PresentationSource.FromVisual(this) == null) return;
            var anchor = new Point(tile.Root.PointToScreen(new Point(TileSize / 2, 0)).X, Bar.PointToScreen(new Point(0, 0)).Y);

            _preview = new PreviewWindow();
            _previewTile = tile;
            _previewAwaySince = DateTime.MaxValue;
            var me = _preview;
            _preview.Closing2 += () => { if (_preview == me) { _preview = null; _previewTile = null; } };
            _preview.ShowFor(wins, anchor, _screen);
        }

        private void ClosePreview()
        {
            var p = _preview;
            _preview = null;
            _previewTile = null;
            p?.Close();
        }

        /// <summary>Vorschau schließen, wenn die Maus weder auf dem Symbol noch auf der Vorschau ist.</summary>
        private void CheckPreview(Native.POINT c)
        {
            if (_preview == null) return;
            bool over = _preview.ContainsCursor(c) || (_previewTile?.Root.IsMouseOver ?? false);
            if (over) { _previewAwaySince = DateTime.MaxValue; return; }
            if (_previewAwaySince == DateTime.MaxValue) _previewAwaySince = DateTime.Now;
            else if ((DateTime.Now - _previewAwaySince).TotalMilliseconds > 60) ClosePreview();
        }

        // ================= Ziehen zum Sortieren =================

        private void Apps_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_pressTile == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { _pressTile = null; return; }
            double x = e.GetPosition(AppsPanel).X;
            double dx = x - _pressX;
            var tile = _pressTile;

            if (!_dragging)
            {
                if (Math.Abs(dx) < 8) return;
                _dragging = true;
                ClosePreview();
                UpdateRegion();
                tile.Root.CaptureMouse(); // verhindert, dass beim Loslassen die App startet
                Panel.SetZIndex(tile.Root, 10);
                foreach (var t in _tiles) t.Target = 1;
                StartAnimating();
            }

            double step = TileSize + 2 * TileGap;
            tile.Shift.X = dx;
            int slot = (int)Math.Round(tile.Index + dx / step);
            slot = Math.Clamp(slot, 1, _tiles.Count(t => t.RunningKey == null) - 1); // Platz 0 gehört dem Start-Knopf
            _dragSlot = slot;

            foreach (var t in _tiles)
            {
                if (t == tile || t.IsStart) continue;
                double target = 0;
                if (tile.Index < slot && t.Index > tile.Index && t.Index <= slot) target = -step;
                if (tile.Index > slot && t.Index < tile.Index && t.Index >= slot) target = step;
                if (t.ShiftTarget != target)
                {
                    t.ShiftTarget = target;
                    t.Shift.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(target, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
            }
            e.Handled = true;
        }

        private void Apps_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            var tile = _pressTile;
            _pressTile = null;
            if (!_dragging || tile?.App == null) return;
            _dragging = false;
            ClosePreview();
            tile.Root.ReleaseMouseCapture();
            e.Handled = true;

            var items = App.Settings.PinnedItems!;
            int from = items.IndexOf(tile.App.Item);
            int to = Math.Clamp(_dragSlot - 1, 0, items.Count - 1);
            if (from >= 0 && from != to)
            {
                items.RemoveAt(from);
                items.Insert(to, tile.App.Item);
                App.Settings.Save();
            }
            ReloadApps();
        }

        private void TrackMenu(ContextMenu menu)
        {
            menu.Opened += (_, _) => _openMenus++;
            menu.Closed += (_, _) => _openMenus = Math.Max(0, _openMenus - 1);
        }

        // ================= Glas hinter der Leiste =================

        /// <summary>
        /// Nur dort, wo die Leiste (und ihr Leuchten) ist, gehört das Fenster zu uns.
        /// Überall sonst gehen Klicks durch zu den Fenstern dahinter.
        /// </summary>
        private void UpdateRegion()
        {
            if (_hwnd == IntPtr.Zero || ActualWidth <= 0) return;
            var src = PresentationSource.FromVisual(this);
            double dpi = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            Rect bar;
            try { bar = Bar.TransformToAncestor(this).TransformBounds(new Rect(Bar.RenderSize)); }
            catch { return; }

            IntPtr rgn;
            if (!_revealed && !_sliding)
            {
                rgn = Native.CreateRectRgn(0, 0, 0, 0); // ganz versteckt: nichts blockieren
            }
            else
            {
                const double glow = 16; // Platz fürs Leuchten rund um die Leiste
                var outer = Rect.Inflate(bar, glow, glow);
                int rad = (int)((Bar.CornerRadius.TopLeft + glow) * 2 * dpi);
                rgn = Native.CreateRoundRectRgn((int)(outer.Left * dpi), (int)(outer.Top * dpi), (int)(outer.Right * dpi) + 1, (int)(outer.Bottom * dpi) + 1, rad, rad);
                // Beim Vergrößern oder Ziehen wachsen die Symbole nach oben aus der Leiste heraus
                if (_totalExtra > 0.5 || _dragging)
                {
                    Rect apps;
                    try { apps = AppsPanel.TransformToAncestor(this).TransformBounds(new Rect(AppsPanel.RenderSize)); }
                    catch { apps = bar; }
                    IntPtr up = Native.CreateRectRgn((int)((apps.Left - 40) * dpi), (int)((bar.Top - 60) * dpi), (int)((apps.Right + 40) * dpi), (int)(bar.Top * dpi) + 1);
                    Native.CombineRgn(rgn, rgn, up, 2 /* RGN_OR */);
                    Native.DeleteObject(up);
                }
            }
            Native.SetWindowRgn(_hwnd, rgn, true); // Windows übernimmt die Region
        }

        /// <summary>Unten in die Mitte vom Monitor. In echten Pixeln, weil jeder Monitor anders skaliert sein kann.</summary>
        private void Reposition()
        {
            if (_hwnd == IntPtr.Zero) return;
            int w = (int)Math.Round(ActualWidth * Dpi), h = (int)Math.Round(ActualHeight * Dpi);
            Native.SetWindowPos(_hwnd, IntPtr.Zero, _screen.Left + (_screen.Right - _screen.Left - w) / 2, _screen.Bottom - h, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => { SyncGlass(); UpdateRegion(); }));
        }

        private void SyncGlass()
        {
            if (_hiddenForFullscreen || !_barShown || !_revealed || !Bar.IsVisible) return;
            var source = PresentationSource.FromVisual(Bar);
            if (source?.CompositionTarget == null) return;
            Point topLeft = Bar.PointToScreen(new Point(0, 0));
            Point bottomRight = Bar.PointToScreen(new Point(Bar.ActualWidth, Bar.ActualHeight));
            double scale = source.CompositionTarget.TransformToDevice.M11;
            _glass.Place((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y),
                (int)Math.Round(bottomRight.X - topLeft.X), (int)Math.Round(bottomRight.Y - topLeft.Y),
                (int)Math.Round(Bar.CornerRadius.TopLeft * scale));
        }

        public void ShowBar()
        {
            _barShown = true;
            _glass.Show();
            Show();
            Reposition();
        }

        public void HideBar()
        {
            _barShown = false;
            SettingsPopup.IsOpen = false;
            Hide();
            _glass.Hide();
        }

        // ================= Leuchtender Rand folgt der Maus =================

        private void UpdateGlow()
        {
            if (!_barShown || !Native.GetCursorPos(out var c)) return;
            var here = Native.MonitorAt(c);
            if (here.Right <= here.Left) return; // gerade kein Monitor da, z. B. im Ruhezustand
            UpdateAutoHide(c, here);
            CheckPreview(c);
            // Nahe am unteren Rand öfter nachsehen, damit die Leiste sofort kommt
            int far = c.Y >= here.Bottom - 60 ? 30 : 200;
            if (!_revealed) { LookEvery(far); return; }
            Point local;
            try { local = Bar.PointFromScreen(new Point(c.X, c.Y)); }
            catch { return; }

            double w = Bar.ActualWidth, h = Bar.ActualHeight;
            double dx = Math.Max(0, Math.Max(-local.X, local.X - w));
            double dy = Math.Max(0, Math.Max(-local.Y, local.Y - h));
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double target = Math.Max(0, 1 - dist / 120);

            // In der Nähe flüssig (ca. 60 mal pro Sekunde), weit weg nur 5 mal pro Sekunde
            LookEvery(dist < 200 || _preview != null ? 16 : far);

            if (target <= 0 && _rimOpacity <= 0 && _rimTarget <= 0) return;
            if (App.Settings.GlowStrength <= 0.01) { _rimTarget = 0; return; }
            if (Math.Abs(target - _rimTarget) > 0.004) { _rimTarget = target; StartAnimating(); }

            RimBrush.Center = local;
            RimBrush.GradientOrigin = local;

            // Leuchten außen: gleiche Stelle wie der Rand (um den Rand-Abstand verschoben)
            var g2 = new Point(local.X + 8, local.Y + 8);
            GlowBrush.Center = g2;
            GlowBrush.GradientOrigin = g2;
        }

        private void LookEvery(int ms)
        {
            var wanted = TimeSpan.FromMilliseconds(ms);
            if (_glowTimer.Interval != wanted) _glowTimer.Interval = wanted;
        }

        // ================= Ausblenden und Aufploppen (wie beim Mac) =================

        private bool AnythingOpen => VolumePopup.IsOpen || SettingsPopup.IsOpen || CalendarPopup.IsOpen || _openMenus > 0 || _dragging || _preview != null;

        private bool _onDesktop; // true = gerade ist der Desktop vorne, keine App

        private void UpdateDesktopState() => _onDesktop = WindowTracker.IsDesktopActive() ?? _onDesktop;

        /// <param name="c">Wo die Maus ist</param>
        /// <param name="here">Der Monitor, auf dem sie ist</param>
        private void UpdateAutoHide(Native.POINT c, Native.RECT here)
        {
            // Unten am Rand ploppt die Leiste auf, auf jedem Monitor. Es gibt nur eine, sie zieht dafür um.
            bool elsewhere = !here.Equals(_screen);
            if (AtBottomEdge(c, here) && (elsewhere ? !AnythingOpen : !_revealed))
            {
                if (elsewhere) MoveTo(here);
                Reveal();
                return;
            }

            // Auf dem Desktop bleibt sie auf dem Hauptmonitor dauerhaft da, in Apps versteckt sie sich
            var main = Native.MainMonitor;
            bool stays = (_onDesktop || !App.Settings.AutoHide) && !IsFullscreen(main);
            if (!_revealed)
            {
                if (_sliding) return;
                if (!_screen.Equals(main)) MoveTo(main); // wieder nach Hause
                if (stays) Reveal();
                return;
            }
            if (stays && _screen.Equals(main)) { _awaySince = DateTime.MaxValue; return; }

            // Ist die Maus weg von der Leiste? Dann nach kurzer Zeit wieder verstecken
            Point local;
            try { local = Bar.PointFromScreen(new Point(c.X, c.Y)); } catch { return; }
            double dx = Math.Max(0, Math.Max(-local.X, local.X - Bar.ActualWidth));
            double dy = Math.Max(0, -local.Y);
            bool near = !elsewhere && (Math.Sqrt(dx * dx + dy * dy) < 50 || c.Y >= here.Bottom - 2);
            if (near || AnythingOpen) { _awaySince = DateTime.MaxValue; return; }
            if (_awaySince == DateTime.MaxValue) _awaySince = DateTime.Now;
            else if ((DateTime.Now - _awaySince).TotalMilliseconds > 700) Conceal();
        }

        private bool AtBottomEdge(Native.POINT c, Native.RECT here)
        {
            if (c.Y < here.Bottom - 2 || IsFullscreen(here)) { _edgeLooks = 0; return false; }
            // Steht darunter noch ein Monitor, muss die Maus kurz am Rand bleiben. Sonst käme die Leiste bei jedem Wechsel hoch.
            bool lowest = Native.MonitorAt(new Native.POINT { X = c.X, Y = here.Bottom }).Equals(here);
            return lowest || ++_edgeLooks > 5;
        }

        /// <summary>Zieht auf einen anderen Monitor um, ohne dass man die Leiste dabei sieht.</summary>
        private void MoveTo(Native.RECT monitor)
        {
            Vanish();
            _screen = monitor;
            Reposition(); // zuerst umziehen: danach gilt die Skalierung vom neuen Monitor
            UpdateFullscreenHiding();
            FitWindow();
        }

        /// <summary>Sofort weg, ohne Bewegung.</summary>
        private void Vanish()
        {
            ClosePreview();
            _slide++;
            _revealed = _sliding = false;
            _awaySince = DateTime.MaxValue;
            _rimTarget = 0;
            SlideT.BeginAnimation(TranslateTransform.YProperty, null);
            SlideT.Y = ActualHeight + 4;
            _glass.Park();
            UpdateRegion();
        }

        private void Reveal()
        {
            if (_revealed) return;
            _revealed = true;
            _awaySince = DateTime.MaxValue;
            Slide(0, 280, new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut });
        }

        private void Conceal()
        {
            if (!_revealed) return;
            _revealed = false;
            _awaySince = DateTime.MaxValue;
            _glass.Park();
            _rimTarget = 0;
            Slide(ActualHeight + 4, 220, new CubicEase { EasingMode = EasingMode.EaseIn });
        }

        private void Slide(double y, int ms, IEasingFunction ease)
        {
            int slide = ++_slide;
            var anim = new DoubleAnimation(y, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
            anim.Completed += (_, _) =>
            {
                if (slide != _slide) return;
                _sliding = false;
                SyncGlass();
                UpdateRegion();
            };
            _sliding = true;
            StartAnimating();
            SlideT.BeginAnimation(TranslateTransform.YProperty, anim);
        }

        // ================= Kalender =================

        private static readonly System.Globalization.CultureInfo De = new("de-DE");
        private DateTime _calMonth;

        private void BuildCalendarHead()
        {
            foreach (var d in new[] { "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So" })
                CalHead.Children.Add(new TextBlock { Text = d, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0xA3, 0xB5)), HorizontalAlignment = HorizontalAlignment.Center });
        }

        private void Clock_Click(object sender, MouseButtonEventArgs e)
        {
            if (ClosedByThisClick(CalendarPopup)) return;
            if (CalendarPopup.IsOpen) { CalendarPopup.IsOpen = false; return; }
            var today = DateTime.Today;
            _calMonth = new DateTime(today.Year, today.Month, 1);
            BuildCalendar();
            CalendarPopup.IsOpen = true;
        }

        // Beim Öffnen: Stil wie die Leiste, sanft nach oben gleiten
        private void CalendarPopup_Opened(object? sender, EventArgs e) => Theme.Rise(CalCard, new Point(0.85, 1));
        private void SettingsPopup_Opened(object? sender, EventArgs e) => Theme.Rise(SettingsCard, new Point(0.06, 1));

        private void BuildCalendar()
        {
            var today = DateTime.Today;
            CalToday.Text = today.ToString("dddd, d. MMMM yyyy", De);
            CalMonth.Text = _calMonth.ToString("MMMM yyyy", De);
            CalGrid.Children.Clear();

            int offset = ((int)_calMonth.DayOfWeek + 6) % 7; // Montag zuerst
            var first = _calMonth.AddDays(-offset);
            var ink = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));
            var muted = new SolidColorBrush(Color.FromArgb(0x55, 0xEE, 0xF2, 0xF8));
            for (int i = 0; i < 42; i++)
            {
                var day = first.AddDays(i);
                bool isToday = day == today;
                bool inMonth = day.Month == _calMonth.Month;
                var text = new TextBlock
                {
                    Text = day.Day.ToString(),
                    FontSize = 13.5,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isToday ? new SolidColorBrush(Color.FromRgb(0x10, 0x14, 0x1C)) : inMonth ? ink : muted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                CalGrid.Children.Add(new Border
                {
                    Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Margin = new Thickness(1),
                    Background = isToday ? new SolidColorBrush(_accent) : Brushes.Transparent,
                    Child = text
                });
            }
        }

        private void ChangeMonth(int dir)
        {
            _calMonth = _calMonth.AddMonths(dir);
            BuildCalendar();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            CalSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40 * dir, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            CalGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        }

        private void CalPrev_Click(object sender, RoutedEventArgs e) => ChangeMonth(-1);
        private void CalNext_Click(object sender, RoutedEventArgs e) => ChangeMonth(1);

        private void CalMonth_Click(object sender, MouseButtonEventArgs e)
        {
            var t = DateTime.Today;
            int dir = Math.Sign((t.Year - _calMonth.Year) * 12 + t.Month - _calMonth.Month);
            if (dir == 0) return;
            _calMonth = new DateTime(t.Year, t.Month, 1).AddMonths(-dir);
            ChangeMonth(dir);
        }

        // ================= Jede Sekunde =================

        private void OnSlowTick()
        {
            _tick++;
            UpdateClock();
            _media.UpdateProgress();
            UpdateMediaProgress();
            CheckFullscreen();
            UpdateDesktopState(); // auch wenn Fenster minimiert werden, ohne dass Windows Bescheid sagt
            if (_tick % 2 == 0) UpdateRunningDots();
            // Andere Auflösung, Monitor abgezogen, oder die Leiste war beim Start versteckt
            var screen = Native.MonitorAt(_screen.Center);
            if (screen.Right > screen.Left && (!screen.Equals(_screen) || _fittedScreen != ScreenWidth)) { _screen = screen; FitWindow(); }
            if (_tick % 3 == 0 && !VolumePopup.IsOpen) UpdateVolumeIcon();
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            ClockTime.Text = now.ToString("HH:mm");
            ClockDate.Text = now.ToString("dd.MM.yyyy");
        }

        private Native.RECT? _fullscreen; // Fläche der App, die gerade ohne Rahmen vorne ist (Spiel, Film)

        /// <summary>Füllt diese App den Monitor ganz aus? Dort stört die Leiste nicht, auf den anderen Monitoren geht sie weiter.</summary>
        private bool IsFullscreen(Native.RECT monitor) => _fullscreen is { } area && area.Contains(monitor);
        public bool AnyFullscreen => _fullscreen is { } area && IsFullscreen(Native.MonitorAt(area.Center));

        private void CheckFullscreen()
        {
            _fullscreen = null;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _hwnd && fg != Native.GetShellWindow() && fg != Native.GetDesktopWindow() && Native.GetWindowRect(fg, out var r))
            {
                var cls = new StringBuilder(64);
                Native.GetClassName(fg, cls, cls.Capacity);
                string name = cls.ToString();
                // Ein maximiertes Fenster (z. B. Browser) ist KEIN Vollbild. Vollbild = ohne Titelleiste über den ganzen Bildschirm.
                const long WS_CAPTION = 0x00C00000;
                long style = Native.GetWindowLongPtr(fg, -16 /* GWL_STYLE */).ToInt64();
                bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
                if (name != "Progman" && name != "WorkerW" && !Native.IsZoomed(fg) && !hasCaption) _fullscreen = r;
                // Windows sagt selbst Bescheid bei Spielen im exklusiven Vollbild und Präsentationen
                if (Native.SHQueryUserNotificationState(out int quns) == 0 && (quns == 3 || quns == 4)) _fullscreen = Native.MonitorAt(r.Center);
            }
            UpdateFullscreenHiding();
        }

        /// <summary>Auf dem Monitor mit der Vollbild-App ist auch das Fenster der Leiste weg, damit es Spiele nicht bremst.</summary>
        private void UpdateFullscreenHiding()
        {
            bool hide = IsFullscreen(_screen);
            if (hide == _hiddenForFullscreen) return;
            _hiddenForFullscreen = hide;
            if (hide) Vanish();
            if (!_barShown) return;
            if (hide) { Hide(); _glass.Hide(); }
            else { _glass.Show(); Show(); Reposition(); }
        }

        // ================= Einstellungen =================

        private bool _settingsReady;
        private static readonly string[] Swatches = { "#5940E7", "#7CF0B4", "#7FC4FF", "#FF8FB1", "#FFC66B", "#C9A4FF", "#FFFFFF" };

        private void BuildSettings()
        {
            foreach (var hex in Swatches)
            {
                var c = ParseColor(hex);
                var b = new Button
                {
                    Width = 26, Height = 26, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Focusable = false,
                    Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
                        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>" +
                        "<Border CornerRadius='13' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='2'/></ControlTemplate>"),
                    Background = new SolidColorBrush(c),
                    Tag = hex
                };
                b.Click += (_, _) =>
                {
                    App.Settings.Accent = hex;
                    App.Settings.Save();
                    _accent = c;
                    ApplyAccent();
                    MarkSwatch();
                };
                ColorPanel.Children.Add(b);
            }
        }

        private void MarkSwatch()
        {
            foreach (Button b in ColorPanel.Children)
                b.BorderBrush = string.Equals((string)b.Tag, App.Settings.Accent, StringComparison.OrdinalIgnoreCase)
                    ? Brushes.White : Brushes.Transparent;
        }

        public void OpenSettings()
        {
            _settingsReady = false;
            GlowSlider.Value = App.Settings.GlowStrength;
            TintSlider.Value = App.Settings.GlassTint;
            MagSlider.Value = App.Settings.Magnify ? App.Settings.MagnifyStrength : 0;
            AutostartBox.IsChecked = Autostart.IsEnabled;
            UpdateBox.IsChecked = App.Settings.AutoUpdate;
            AutoHideBox.IsChecked = App.Settings.AutoHide;
            BlurBox.IsChecked = App.Settings.Blur;
            TestModeToggle.IsChecked = App.Settings.TestMode;
            TestModeToggle.Content = App.Settings.TestMode ? "An" : "Aus";
            StyleLiquid.IsChecked = App.Settings.GlassStyle != "matt";
            StyleMatt.IsChecked = App.Settings.GlassStyle == "matt";
            VersionText.Text = $"Version {Updater.Current}";
            UpdateStatus.Text = "";
            MarkSwatch();
            _settingsReady = true;
            SettingsPopup.IsOpen = true;
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (ClosedByThisClick(SettingsPopup)) return;
            if (SettingsPopup.IsOpen) SettingsPopup.IsOpen = false;
            else OpenSettings();
        }

        private void Switch_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ToggleMode();

        private void GlowSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_settingsReady) return;
            App.Settings.GlowStrength = e.NewValue;
            App.Settings.Save();
            // Kurz zeigen, wie stark es leuchtet
            _rimTarget = 1;
            StartAnimating();
        }

        private void TintSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_settingsReady) return;
            App.Settings.GlassTint = e.NewValue;
            App.Settings.Save();
            ApplyTint();
            RefreshOpenPanels();
        }

        private void Blur_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.Blur = BlurBox.IsChecked == true;
            App.Settings.Save();
            ApplyBlur();
        }

        private void ApplyBlur()
        {
            BarBase.Visibility = App.Settings.Blur ? Visibility.Collapsed : Visibility.Visible;
            if (!App.Settings.Blur) _glass.Park();
            else SyncGlass();
        }

        private void ApplyTint()
        {
            double t = Math.Clamp(App.Settings.GlassTint, 0, 1);
            if (App.Settings.GlassStyle == "matt")
            {
                // Mattglas: gleichmäßig, ohne Glanzverlauf
                byte a = (byte)(8 + 50 * t);
                Tint1.Color = Tint2.Color = Tint3.Color = Color.FromArgb(a, 255, 255, 255);
                return;
            }
            // Fast schwarz; erst weit oben am Regler „Glas-Helligkeit“ wird es deutlich heller
            Tint1.Color = Color.FromArgb((byte)(1 + 28 * t * t), 255, 255, 255);
            Tint2.Color = Color.FromArgb((byte)(1 + 14 * t * t), 255, 255, 255);
            Tint3.Color = Color.FromArgb((byte)(1 + 22 * t * t), 255, 255, 255);
        }

        private void MagSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_settingsReady) return;
            App.Settings.Magnify = e.NewValue > 0.02;
            if (App.Settings.Magnify) App.Settings.MagnifyStrength = e.NewValue;
            App.Settings.Save();
        }

        private void Autostart_Click(object sender, RoutedEventArgs e) => Autostart.Set(AutostartBox.IsChecked == true);

        private async void UpdateNow_Click(object sender, RoutedEventArgs e)
        {
            UpdateNow.IsChecked = false;
            UpdateNow.IsEnabled = false;
            UpdateStatus.Text = "Suche nach Updates …";
            UpdateStatus.Text = await ((App)Application.Current).CheckForUpdate(false);
            UpdateNow.IsEnabled = true;
        }

        private void AutoHide_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.AutoHide = AutoHideBox.IsChecked == true;
            App.Settings.Save();
        }

        private void StyleLiquid_Click(object sender, RoutedEventArgs e) => SetGlassStyle("fluessig");
        private void StyleMatt_Click(object sender, RoutedEventArgs e) => SetGlassStyle("matt");

        private void SetGlassStyle(string style)
        {
            App.Settings.GlassStyle = style;
            App.Settings.Save();
            StyleLiquid.IsChecked = style != "matt";
            StyleMatt.IsChecked = style == "matt";
            ApplyGlassStyle();
        }

        /// <summary>Offene Fenster (Einstellungen usw.) sofort im neuen Stil zeigen.</summary>
        private void RefreshOpenPanels()
        {
            foreach (var (popup, card) in new[] { (SettingsPopup, SettingsCard), (CalendarPopup, CalCard), (VolumePopup, VolumeCard) })
            {
                if (!popup.IsOpen) continue;
                Theme.ApplyPanel(card);
            }
        }

        private void ApplyGlassStyle()
        {
            bool matt = App.Settings.GlassStyle == "matt";
            Gloss.Visibility = matt ? Visibility.Collapsed : Visibility.Visible;
            _glass.SetMatt(matt);
            ApplyTint();
            RefreshOpenPanels();
        }

        private void Update_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.AutoUpdate = UpdateBox.IsChecked == true;
            App.Settings.Save();
        }

        // ================= Start =================

        private bool _startWasOpen; // war das Startmenü offen, als der Klick auf den Start-Knopf begann?

        /// <summary>
        /// Klick auf den Start-Knopf: der Leiste dabei keinen Fokus geben. Sonst schließt Windows das
        /// Startmenü schon beim Drücken, und derselbe Klick würde es gleich wieder öffnen.
        /// </summary>
        private IntPtr OnWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
            if (msg != WM_MOUSEACTIVATE || _tiles.Count == 0 || !_tiles[0].Root.IsMouseOver) return IntPtr.Zero;
            _startWasOpen = Native.IsStartMenuOpen();
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }

        /// <summary>Startmenü öffnen, oder schließen, wenn es schon offen ist.</summary>
        private void ToggleStartMenu()
        {
            bool wasOpen = _startWasOpen;
            _startWasOpen = false;
            if (wasOpen && !Native.IsStartMenuOpen()) return; // ist durch den Klick schon zugegangen
            Native.PressWinKey();
        }

        private void Start_Click(object sender, RoutedEventArgs e) => ToggleStartMenu();

        private void Bar_RightClick(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            var add = new MenuItem { Header = "Programm hinzufügen …" };
            add.Click += (_, _) => AddProgram();
            var import = new MenuItem { Header = "Aus Windows-Taskleiste übernehmen" };
            import.Click += (_, _) => ImportFromWindows();
            var reload = new MenuItem { Header = "Programme neu laden" };
            reload.Click += (_, _) => ReloadApps();
            var mag = new MenuItem { Header = "Symbole vergrößern", IsCheckable = true, IsChecked = App.Settings.Magnify };
            mag.Click += (_, _) => { App.Settings.Magnify = mag.IsChecked; App.Settings.Save(); };
            var quit = new MenuItem { Header = "Glasleiste beenden" };
            quit.Click += (_, _) => ((App)Application.Current).Quit();
            menu.Items.Add(add);
            menu.Items.Add(import);
            menu.Items.Add(reload);
            menu.Items.Add(mag);
            menu.Items.Add(new Separator());
            menu.Items.Add(quit);
            TrackMenu(menu);
            menu.IsOpen = true;
            e.Handled = true;
        }

        // ================= Musik =================

        private void SetupWaves()
        {
            var rects = new[] { W1, W2, W3, W4 };
            double[] delays = { 0, 0.3, 0.6, 0.15 };
            for (int i = 0; i < rects.Length; i++)
            {
                var anim = new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(450))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromSeconds(delays[i]),
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Storyboard.SetTarget(anim, rects[i]);
                Storyboard.SetTargetProperty(anim, new PropertyPath("RenderTransform.ScaleY"));
                var sb = new Storyboard();
                Timeline.SetDesiredFrameRate(sb, 24); // reicht fürs Auge, spart Leistung
                sb.Children.Add(anim);
                _waveAnims.Add(sb);
            }
        }

        private void UpdateMedia()
        {
            if (!_media.HasSession || string.IsNullOrEmpty(_media.Title))
            {
                MediaTitle.Text = "Keine Musik";
                MediaArtist.Text = "";
            }
            else
            {
                MediaTitle.Text = _media.Title;
                MediaArtist.Text = _media.Artist;
            }

            // Testmodus: Albumcover zeigen und in seiner Farbe leuchten
            bool showCover = _media.Cover != null && _media.HasSession;
            CoverBox.Visibility = showCover ? Visibility.Visible : Visibility.Collapsed;
            Waves.Visibility = showCover ? Visibility.Collapsed : Visibility.Visible;
            CoverImage.ImageSource = showCover ? _media.Cover : null;
            var glowColor = showCover && _media.CoverColor is { } cc ? cc : _accent;
            MediaGlowStop.Color = Color.FromArgb(0x80, glowColor.R, glowColor.G, glowColor.B);
            MediaGlowEnd.Color = Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B);
            var progressBrush = new SolidColorBrush(glowColor);
            progressBrush.Freeze();
            MediaProgress.Fill = progressBrush;

            PlayIcon.Data = Geometry.Parse(_media.IsPlaying
                ? "M6,5 h4 v14 h-4 z M14,5 h4 v14 h-4 z"
                : "M7,5 L19,12 L7,19 Z");

            var glow = new DoubleAnimation(_media.IsPlaying ? 0.9 * Math.Max(0.2, App.Settings.GlowStrength) : 0, TimeSpan.FromMilliseconds(400));
            MediaGlow.BeginAnimation(OpacityProperty, glow);

            foreach (var sb in _waveAnims)
            {
                if (_media.IsPlaying && !showCover) sb.Begin(this, true);
                else sb.Stop(this);
            }
            UpdateMediaProgress();
        }

        private void UpdateMediaProgress()
        {
            double total = Math.Max(0, MediaPill.ActualWidth - 22);
            MediaProgress.Width = total * _media.Progress;
        }

        private void PlayPause_Click(object sender, RoutedEventArgs e) => _media.PlayPause();
        private void Next_Click(object sender, RoutedEventArgs e) => _media.Next();
        private void Prev_Click(object sender, RoutedEventArgs e) => _media.Previous();
    }
}
