using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Glasleiste
{
    /// <summary>
    /// Vorschau der offenen Fenster einer App, erscheint über dem Symbol.
    /// Die Bilder kommen live von Windows selbst (wie bei der normalen Taskleiste).
    /// </summary>
    public sealed class PreviewWindow : Window
    {
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        private struct THUMBPROPS
        {
            public uint dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            public bool fVisible;
            public bool fSourceClientAreaOnly;
        }
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS props);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int l, r, t, b; }
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);

        private const double ThumbW = 220, ThumbH = 130;

        private readonly List<(AppWindow win, Border box)> _cards = new();
        private readonly List<(IntPtr thumb, Rect dest)> _thumbs = new();
        private readonly Border _card = new() { CornerRadius = new CornerRadius(16), Padding = new Thickness(8) };
        private double _dpi = 1;
        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
        private IntPtr _hwnd;
        private readonly ScaleTransform _pop = new(1, 1);

        public event Action? Closing2;

        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x99, 0xA3, 0xB5));
        private static readonly Brush CardHover = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        private static readonly Brush CardNormal = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));

        public PreviewWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = Brushes.Transparent;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            _card.Child = _row;
            _card.Margin = new Thickness(2);
            _card.RenderTransform = _pop;
            Theme.ApplyPanel(_card);
            Content = _card;

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, true);
                // Durchsichtig mit weichen Ecken, von der Grafikkarte gezeichnet (kein grauer Kasten)
                Native.MakeDwmTransparent(_hwnd);
            };
            Closed += (_, _) => { ClearThumbs(); Closing2?.Invoke(); };
        }

        /// <param name="anchor">Mitte vom Symbol und Oberkante der Leiste, in echten Bildschirm-Pixeln</param>
        internal void ShowFor(List<AppWindow> windows, Point anchor, Native.RECT screen)
        {
            _anchor = anchor;
            _screen = screen;
            _row.Children.Clear();
            _cards.Clear();
            foreach (var w in windows) _row.Children.Add(MakeCard(w));

            Left = -10000; Top = -10000;
            Show();
            MoveTo(anchor.X, anchor.Y); // gleich auf den richtigen Monitor, damit seine Skalierung gilt
            double left = Place();
            RegisterThumbs();

            // Aus dem Symbol herauswachsen: Fensterform, Inhalt und Live-Bilder wachsen zusammen
            double ox = Math.Clamp((anchor.X - left) / (ActualWidth * _dpi), 0, 1);
            _card.RenderTransformOrigin = new Point(ox, 1);
            var origin = new Point(ox * ActualWidth, ActualHeight);
            _card.Opacity = 0;
            _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            PopAnimator.Run(IntPtr.Zero, _card, _pop, new Point(ox, 1), 16,
                new CubicEase { EasingMode = EasingMode.EaseOut }, 0.6, 220,
                f => UpdateThumbs(origin, f));
        }

        private Point _anchor;
        private Native.RECT _screen;

        /// <summary>Mittig über das Symbol, aber nie über den Rand vom Monitor hinaus. Gibt die linke Kante zurück.</summary>
        private double Place()
        {
            UpdateLayout();
            _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double w = ActualWidth * _dpi;
            double left = Math.Max(_screen.Left + 4, Math.Min(_anchor.X - w / 2, _screen.Right - w - 4));
            MoveTo(left, _anchor.Y - (ActualHeight + 10) * _dpi);
            return left;
        }

        private void MoveTo(double x, double y) => Native.SetWindowPos(_hwnd, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

        /// <summary>Ein Fenster wurde geschlossen: nur seine Karte entfernen, die Vorschau bleibt offen.</summary>
        private void RemoveCard(AppWindow w)
        {
            int i = _cards.FindIndex(c => c.win.Hwnd == w.Hwnd);
            if (i < 0) return;
            _row.Children.RemoveAt(i);
            _cards.RemoveAt(i);
            if (_cards.Count == 0) { Close(); return; }
            ClearThumbs();
            Place();
            RegisterThumbs();
        }

        private UIElement MakeCard(AppWindow w)
        {
            var title = new TextBlock { Text = w.Title, Foreground = Ink, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 0) };
            var close = new Button
            {
                Content = new TextBlock { Text = "✕", FontSize = 11, Foreground = Muted },
                Width = 22, Height = 22, Cursor = Cursors.Hand, Focusable = false, ToolTip = "Fenster schließen",
                Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
                    "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>" +
                    "<Border x:Name='B' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' CornerRadius='6' Background='Transparent'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
                    "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Background' Value='#C42B1C'/></Trigger></ControlTemplate.Triggers></ControlTemplate>")
            };
            close.Click += (_, e) =>
            {
                WindowTracker.Close(w.Hwnd);
                e.Handled = true;
                RemoveCard(w);
            };

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(title);

            var thumbBox = new Border { Width = ThumbW, Height = ThumbH }; // Platzhalter, hier zeichnet Windows die Vorschau rein
            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(thumbBox);

            var card = new Border
            {
                Width = ThumbW + 16, Padding = new Thickness(8), Margin = new Thickness(4), CornerRadius = new CornerRadius(10),
                Background = CardNormal, Cursor = Cursors.Hand, Child = stack
            };
            card.MouseEnter += (_, _) => card.Background = CardHover;
            card.MouseLeave += (_, _) => card.Background = CardNormal;
            card.MouseLeftButtonUp += (_, _) => { WindowTracker.Activate(w.Hwnd); Close(); };
            _cards.Add((w, thumbBox));
            return card;
        }

        private void RegisterThumbs()
        {
            ClearThumbs();
            foreach (var (win, box) in _cards)
            {
                if (DwmRegisterThumbnail(_hwnd, win.Hwnd, out IntPtr thumb) != 0) continue;
                DwmQueryThumbnailSourceSize(thumb, out SIZE size);
                Point p = box.TransformToAncestor(this).Transform(new Point(0, 0));
                double ratio = size.cx > 0 && size.cy > 0 ? Math.Min(ThumbW / size.cx, ThumbH / size.cy) : 1;
                double w = size.cx * ratio, h = size.cy * ratio;
                _thumbs.Add((thumb, new Rect(p.X + (ThumbW - w) / 2, p.Y + (ThumbH - h) / 2, w, h)));
            }
            UpdateThumbs(new Point(0, 0), 1);
        }

        /// <summary>Live-Bilder an die aktuelle Größe der Animation anpassen.</summary>
        private void UpdateThumbs(Point origin, double f)
        {
            foreach (var (thumb, d) in _thumbs)
            {
                double l = origin.X + (d.Left - origin.X) * f, t = origin.Y + (d.Top - origin.Y) * f;
                double r = origin.X + (d.Right - origin.X) * f, b = origin.Y + (d.Bottom - origin.Y) * f;
                var props = new THUMBPROPS
                {
                    dwFlags = 0x1 | 0x4 | 0x8 | 0x10, // Ziel, Deckkraft, sichtbar, nur Inhalt
                    rcDestination = new RECT { L = (int)(l * _dpi), T = (int)(t * _dpi), R = (int)(r * _dpi), B = (int)(b * _dpi) },
                    opacity = (byte)(255 * Math.Clamp((f - 0.6) / 0.4, 0, 1)),
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };
                DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        private void ClearThumbs()
        {
            foreach (var (t, _) in _thumbs) DwmUnregisterThumbnail(t);
            _thumbs.Clear();
        }

        /// <summary>Ist die Maus gerade über der Vorschau?</summary>
        internal bool ContainsCursor(Native.POINT c)
        {
            if (!IsVisible) return false;
            try
            {
                Point p = PointFromScreen(new Point(c.X, c.Y));
                return p.X >= -6 && p.Y >= -6 && p.X <= ActualWidth + 6 && p.Y <= ActualHeight + 16;
            }
            catch { return false; }
        }
    }
}
