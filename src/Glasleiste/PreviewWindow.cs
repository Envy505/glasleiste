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

        private const double ThumbW = 220, ThumbH = 130;

        private readonly List<(AppWindow win, Border box)> _cards = new();
        private readonly List<IntPtr> _thumbs = new();
        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
        private IntPtr _hwnd;
        private readonly ScaleTransform _pop = new(1, 1);

        public event Action? Closing2;

        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x99, 0xA3, 0xB5));
        private static readonly Brush CardHover = new SolidColorBrush(Color.FromArgb(0xFF, 0x2A, 0x31, 0x42));
        private static readonly Brush CardNormal = new SolidColorBrush(Color.FromArgb(0xFF, 0x1F, 0x25, 0x33));

        public PreviewWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1A, 0x24));
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            Content = new Border { Padding = new Thickness(8), Child = _row, RenderTransform = _pop, RenderTransformOrigin = new Point(0.5, 1) };

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, true);
                int round = 2; // abgerundete Ecken (Windows 11)
                DwmSetWindowAttribute(_hwnd, 33, ref round, 4);
                int dark = 1; // dunkler Rahmen
                DwmSetWindowAttribute(_hwnd, 20, ref dark, 4);
            };
            Closed += (_, _) => { ClearThumbs(); Closing2?.Invoke(); };
        }

        public void ShowFor(List<AppWindow> windows, Point anchorDip)
        {
            _row.Children.Clear();
            _cards.Clear();
            foreach (var w in windows) _row.Children.Add(MakeCard(w));

            Left = -10000; Top = -10000;
            Show();
            UpdateLayout();
            Left = Math.Max(4, Math.Min(anchorDip.X - ActualWidth / 2, SystemParameters.PrimaryScreenWidth - ActualWidth - 4));
            Top = anchorDip.Y - ActualHeight - 10;
            UpdateLayout();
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
                Close();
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
            var src = PresentationSource.FromVisual(this);
            double scale = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            foreach (var (win, box) in _cards)
            {
                if (DwmRegisterThumbnail(_hwnd, win.Hwnd, out IntPtr thumb) != 0) continue;
                _thumbs.Add(thumb);
                DwmQueryThumbnailSourceSize(thumb, out SIZE size);
                Point p = box.TransformToAncestor(this).Transform(new Point(0, 0));
                double bw = ThumbW, bh = ThumbH;
                double ratio = size.cx > 0 && size.cy > 0 ? Math.Min(bw / size.cx, bh / size.cy) : 1;
                double w = size.cx * ratio, h = size.cy * ratio;
                double x = p.X + (bw - w) / 2, y = p.Y + (bh - h) / 2;
                var props = new THUMBPROPS
                {
                    dwFlags = 0x1 | 0x4 | 0x8 | 0x10, // Ziel, Deckkraft, sichtbar, nur Inhalt
                    rcDestination = new RECT { L = (int)(x * scale), T = (int)(y * scale), R = (int)((x + w) * scale), B = (int)((y + h) * scale) },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false
                };
                DwmUpdateThumbnailProperties(thumb, ref props);
            }
        }

        private void ClearThumbs()
        {
            foreach (var t in _thumbs) DwmUnregisterThumbnail(t);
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
