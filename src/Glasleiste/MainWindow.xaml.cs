using System;
using System.Collections.Generic;
using System.Collections.Specialized;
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
        private const double TileSize = 44;
        private const double TileGap = 3;
        private const double MagnifyRange = 110; // wie weit die Vergrößerung zu den Nachbarn reicht (Pixel)

        private readonly GlassWindow _glass = new();
        private readonly MediaService _media = new();
        private readonly List<Tile> _tiles = new();
        // Maus-Abfrage: schnell nur, wenn die Maus in der Nähe ist, sonst ganz gemütlich
        private readonly DispatcherTimer _glowTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(200) };
        private bool _animating;
        private bool _barShown;
        public bool HiddenForFullscreen => _hiddenForFullscreen;
        private readonly DispatcherTimer _slowTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly List<Storyboard> _waveAnims = new();
        private IntPtr _hwnd;
        private Color _accent;
        private int _tick;
        private bool _hiddenForFullscreen;
        private double _rimOpacity, _rimTarget;

        private sealed class Tile
        {
            public PinnedApp App = null!;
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
            BuildSettings();

            _glass.Show();
            Owner = _glass; // so liegt die Leiste immer über dem Glas

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, false);
            };

            ReloadApps();
            RefreshShelf();
            UpdateClock();
            SetupWaves();

            _media.Changed += () => Dispatcher.BeginInvoke(new Action(UpdateMedia));
            _ = _media.StartAsync();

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
            foreach (var app in PinnedApps.Load())
            {
                var tile = CreateTile(app);
                tile.Index = _tiles.Count;
                _tiles.Add(tile);
                AppsPanel.Children.Add(tile.Root);
            }
            UpdateRunningDots();
        }

        private Tile CreateTile(PinnedApp app)
        {
            var tile = new Tile { App = app };
            tile.Scale = new ScaleTransform(1, 1);
            tile.Shift = new TranslateTransform();
            tile.Hop = new TranslateTransform();

            var img = new Image
            {
                Source = app.Icon,
                Width = 28,
                Height = 28,
                RenderTransform = tile.Hop
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var button = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Background = (Brush)FindResource("TileFill"),
                Width = TileSize,
                Height = TileSize,
                Content = img,
                ToolTip = app.Name
            };
            button.Click += (_, _) => LaunchTile(tile);
            button.MouseRightButtonUp += (_, e) => { ShowTileMenu(tile); e.Handled = true; };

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
            return tile;
        }

        private void LaunchTile(Tile tile)
        {
            // Hüpfen: zweimal hoch und runter
            var hop = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1100) };
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(-16, KeyTime.FromPercent(0.2), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.45), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(-10, KeyTime.FromPercent(0.65), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.9), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            tile.Hop.BeginAnimation(TranslateTransform.YProperty, hop);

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
            menu.Items.Add(new Separator());
            menu.Items.Add(left);
            menu.Items.Add(right);
            menu.Items.Add(remove);
            menu.IsOpen = true;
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
            foreach (var t in _tiles)
                t.Dot.Visibility = t.App.IsRunning() ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================= Vergrößern wie bei einem Dock =================

        private void Apps_MouseMove(object sender, MouseEventArgs e)
        {
            double strength = Math.Clamp(App.Settings.MagnifyStrength, 0, 1.0);
            if (!App.Settings.Magnify || strength < 0.02) return;
            // Mit festen Positionen rechnen (ohne Vergrößerung), dann gibt es kein Zittern
            double x = e.GetPosition(AppsPanel).X;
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
            bool moving = false;

            // Weiches Hin- und Zurückgleiten der Vergrößerung. Nur Verschieben und Vergrößern,
            // keine neue Anordnung: das ist für den PC am billigsten.
            foreach (var t in _tiles)
            {
                if (Math.Abs(t.Current - t.Target) < 0.002) { t.Current = t.Target; continue; }
                t.Current += (t.Target - t.Current) * 0.3;
                moving = true;
            }
            double total = 0;
            foreach (var t in _tiles) total += (t.Current - 1) * TileSize;
            double left = 0;
            foreach (var t in _tiles)
            {
                double extra = (t.Current - 1) * TileSize;
                t.Scale.ScaleX = t.Scale.ScaleY = t.Current;
                t.Shift.X = left - (total - left - extra); // Nachbarn zur Seite schieben
                t.Shift.X /= 2;
                left += extra;
            }

            // Rand-Leuchten weich ein- und ausblenden
            if (Math.Abs(_rimTarget - _rimOpacity) > 0.004)
            {
                _rimOpacity += (_rimTarget - _rimOpacity) * 0.25;
                moving = true;
            }
            else _rimOpacity = _rimTarget;
            double g = Math.Clamp(App.Settings.GlowStrength, 0, 1);
            Rim.Opacity = _rimOpacity * g;
            Sheen.Opacity = _rimOpacity * 0.8 * g;
            Halo.Opacity = _rimOpacity * 0.55 * g;

            if (!moving)
            {
                CompositionTarget.Rendering -= OnFrame;
                _animating = false;
            }
        }

        // ================= Glas hinter der Leiste =================

        private void Reposition()
        {
            Left = (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2;
            Top = SystemParameters.PrimaryScreenHeight - ActualHeight;
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(SyncGlass));
        }

        private void SyncGlass()
        {
            if (_hiddenForFullscreen || !_barShown || !Bar.IsVisible) return;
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
            ShelfPopup.IsOpen = false;
            SettingsPopup.IsOpen = false;
            Hide();
            _glass.Hide();
        }

        // ================= Leuchtender Rand folgt der Maus =================

        private void UpdateGlow()
        {
            if (_hiddenForFullscreen || !_barShown || !Native.GetCursorPos(out var c)) return;
            Point local;
            try { local = Bar.PointFromScreen(new Point(c.X, c.Y)); }
            catch { return; }

            double w = Bar.ActualWidth, h = Bar.ActualHeight;
            double dx = Math.Max(0, Math.Max(-local.X, local.X - w));
            double dy = Math.Max(0, Math.Max(-local.Y, local.Y - h));
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double target = Math.Max(0, 1 - dist / 120);

            // In der Nähe flüssig (ca. 60 mal pro Sekunde), weit weg nur 5 mal pro Sekunde
            var wanted = TimeSpan.FromMilliseconds(dist < 200 ? 16 : 200);
            if (_glowTimer.Interval != wanted) _glowTimer.Interval = wanted;

            if (target <= 0 && _rimOpacity <= 0 && _rimTarget <= 0) return;
            if (App.Settings.GlowStrength <= 0.01) { _rimTarget = 0; return; }
            if (Math.Abs(target - _rimTarget) > 0.004) { _rimTarget = target; StartAnimating(); }

            RimBrush.Center = local;
            RimBrush.GradientOrigin = local;
            SheenBrush.Center = local;
            SheenBrush.GradientOrigin = local;

            // Halo sitzt am nächsten Punkt der Leiste zur Maus, leicht nach außen
            double hx = Math.Clamp(local.X, -14, w + 14);
            double hy = Math.Clamp(local.Y, -14, h + 14);
            Canvas.SetLeft(Halo, hx - Halo.Width / 2);
            Canvas.SetTop(Halo, hy - Halo.Height / 2);
        }

        // ================= Jede Sekunde =================

        private void OnSlowTick()
        {
            _tick++;
            UpdateClock();
            _media.UpdateProgress();
            UpdateMediaProgress();
            CheckFullscreen();
            if (_tick % 3 == 0) UpdateRunningDots();
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            ClockTime.Text = now.ToString("HH:mm");
            ClockDate.Text = now.ToString("dd.MM.yyyy");
        }

        private void CheckFullscreen()
        {
            bool full = false;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _hwnd && fg != Native.GetShellWindow() && fg != Native.GetDesktopWindow())
            {
                var cls = new StringBuilder(64);
                Native.GetClassName(fg, cls, cls.Capacity);
                string name = cls.ToString();
                if (name != "Progman" && name != "WorkerW" && Native.GetWindowRect(fg, out var r))
                {
                    var screen = System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
                    if (screen is { } s)
                        full = r.Left <= s.Left && r.Top <= s.Top && r.Right >= s.Right && r.Bottom >= s.Bottom;
                }
            }

            if (full && !_hiddenForFullscreen)
            {
                _hiddenForFullscreen = true;
                if (_barShown) { Hide(); _glass.Hide(); }
            }
            else if (!full && _hiddenForFullscreen)
            {
                _hiddenForFullscreen = false;
                if (_barShown) { _glass.Show(); Show(); Reposition(); }
            }
        }

        // ================= Einstellungen =================

        private bool _settingsReady;
        private static readonly string[] Swatches = { "#7CF0B4", "#7FC4FF", "#FF8FB1", "#FFC66B", "#C9A4FF", "#FFFFFF" };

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
            VersionText.Text = $"Glasleiste {Updater.Current}";
            MarkSwatch();
            _settingsReady = true;
            SettingsPopup.IsOpen = true;
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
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
        }

        private void ApplyTint()
        {
            double t = Math.Clamp(App.Settings.GlassTint, 0, 1);
            Tint1.Color = Color.FromArgb((byte)(10 + 90 * t), 255, 255, 255);
            Tint2.Color = Color.FromArgb((byte)(2 + 34 * t), 255, 255, 255);
            Tint3.Color = Color.FromArgb((byte)(6 + 62 * t), 255, 255, 255);
        }

        private void MagSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_settingsReady) return;
            App.Settings.Magnify = e.NewValue > 0.02;
            if (App.Settings.Magnify) App.Settings.MagnifyStrength = e.NewValue;
            App.Settings.Save();
        }

        private void Autostart_Click(object sender, RoutedEventArgs e) => Autostart.Set(AutostartBox.IsChecked == true);

        private void Update_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.AutoUpdate = UpdateBox.IsChecked == true;
            App.Settings.Save();
        }

        // ================= Start =================

        private void Start_Click(object sender, RoutedEventArgs e) => Native.PressWinKey();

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

            PlayIcon.Data = Geometry.Parse(_media.IsPlaying
                ? "M6,5 h4 v14 h-4 z M14,5 h4 v14 h-4 z"
                : "M7,5 L19,12 L7,19 Z");

            var glow = new DoubleAnimation(_media.IsPlaying ? 0.9 * Math.Max(0.2, App.Settings.GlowStrength) : 0, TimeSpan.FromMilliseconds(400));
            MediaGlow.BeginAnimation(OpacityProperty, glow);

            foreach (var sb in _waveAnims)
            {
                if (_media.IsPlaying) sb.Begin(this, true);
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

        // ================= Ablagefach =================

        private void Shelf_DragEnter(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            ShelfPill.BorderBrush = new SolidColorBrush(_accent);
        }

        private void Shelf_DragLeave(object sender, DragEventArgs e)
        {
            ShelfPill.BorderBrush = (Brush)FindResource("TileEdge");
        }

        private void Shelf_Drop(object sender, DragEventArgs e)
        {
            ShelfPill.BorderBrush = (Brush)FindResource("TileEdge");
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddToShelf(files);
            e.Handled = true;
        }

        private void AddToShelf(IEnumerable<string> paths)
        {
            foreach (var p in paths)
                if (!App.Settings.ShelfFiles.Contains(p, StringComparer.OrdinalIgnoreCase))
                    App.Settings.ShelfFiles.Add(p);
            App.Settings.Save();
            RefreshShelf();
        }

        private void ShelfPill_Click(object sender, MouseButtonEventArgs e)
        {
            ShelfPopup.IsOpen = !ShelfPopup.IsOpen;
        }

        private void ShelfPaste_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                    AddToShelf(Clipboard.GetFileDropList().Cast<string>());
            }
            catch (Exception ex) { App.Log("Einfügen: " + ex.Message); }
        }

        private void ShelfCopy_Click(object sender, RoutedEventArgs e)
        {
            var existing = App.Settings.ShelfFiles.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (existing.Length == 0) return;
            try
            {
                var list = new StringCollection();
                list.AddRange(existing);
                Clipboard.SetFileDropList(list);
            }
            catch (Exception ex) { App.Log("Kopieren: " + ex.Message); }
        }

        private void ShelfClear_Click(object sender, RoutedEventArgs e)
        {
            App.Settings.ShelfFiles.Clear();
            App.Settings.Save();
            RefreshShelf();
        }

        private void RefreshShelf()
        {
            // Dateien, die es nicht mehr gibt, fliegen raus
            App.Settings.ShelfFiles.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
            int n = App.Settings.ShelfFiles.Count;
            ShelfCount.Text = n == 0 ? "leer" : n == 1 ? "1 Datei" : $"{n} Dateien";
            ShelfEmpty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;

            ShelfList.Items.Clear();
            foreach (var path in App.Settings.ShelfFiles)
                ShelfList.Items.Add(CreateShelfRow(path));
        }

        private UIElement CreateShelfRow(string path)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = path };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new Image { Source = Native.GetShellIcon(path, 32), Width = 20, Height = 20, Margin = new Thickness(2, 4, 10, 4) };
            var name = new TextBlock
            {
                Text = System.IO.Path.GetFileName(path),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8)),
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var remove = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 26,
                Height = 26,
                ToolTip = "Aus der Ablage nehmen",
                Content = new TextBlock { Text = "✕", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0xA3, 0xB5)) }
            };
            remove.Click += (_, _) =>
            {
                App.Settings.ShelfFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                App.Settings.Save();
                RefreshShelf();
            };

            Grid.SetColumn(icon, 0);
            Grid.SetColumn(name, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(icon);
            row.Children.Add(name);
            row.Children.Add(remove);

            // Rausziehen: Datei aus der Ablage in einen Ordner oder ein Programm ziehen
            Point? start = null;
            row.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(row);
            row.PreviewMouseLeftButtonUp += (_, _) => start = null;
            row.MouseMove += (_, e) =>
            {
                if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
                var delta = e.GetPosition(row) - start.Value;
                if (Math.Abs(delta.X) < 6 && Math.Abs(delta.Y) < 6) return;
                start = null;
                var data = new DataObject(DataFormats.FileDrop, new[] { path });
                DragDrop.DoDragDrop(row, data, DragDropEffects.Copy); // nur kopieren, das Original bleibt immer, wo es ist
            };
            // Doppelklick öffnet die Datei
            row.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
                    catch { }
                }
            };
            return row;
        }
    }
}
