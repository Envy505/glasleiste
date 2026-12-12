using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Glasleiste
{
    /// <summary>
    /// Ein gemeinsamer Look für Leiste, Kalender, Vorschau und Menüs.
    /// Alles richtet sich nach deinen Einstellungen (Glas-Stil, Helligkeit, Farbe).
    /// </summary>
    public static class Theme
    {
        public static bool Matt => App.Settings.GlassStyle == "matt";
        public static double Tint => Math.Clamp(App.Settings.GlassTint, 0, 1);

        public static Color Accent
        {
            get
            {
                try { return (Color)ColorConverter.ConvertFromString(App.Settings.Accent); }
                catch { return Color.FromRgb(0x7C, 0xF0, 0xB4); }
            }
        }

        /// <summary>Unschärfe-Tönung (AABBGGRR) für Fenster mit Glas dahinter.</summary>
        public static uint BlurTint => Matt ? 0xA61C1712u : 0x59140F0Au;

        /// <summary>Hintergrund für Kalender, Vorschau, Einstellungen, Ablage.</summary>
        public static Brush PanelBackground()
        {
            byte w = (byte)(6 + 40 * Tint);
            Brush b;
            if (Matt)
                b = new SolidColorBrush(Color.FromArgb((byte)(20 + w), 255, 255, 255));
            else
                b = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb((byte)(26 + w), 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb((byte)(4 + w / 3), 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb((byte)(10 + w / 2), 255, 255, 255), 1)
                }, 90);
            b.Freeze();
            return b;
        }

        /// <summary>Rand: beim flüssigen Glas glänzend, beim Mattglas schlicht.</summary>
        public static Brush PanelEdge()
        {
            Brush b = Matt
                ? new SolidColorBrush(Color.FromArgb(0x2E, 255, 255, 255))
                : new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xA0, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0.35),
                    new GradientStop(Color.FromArgb(0x08, 255, 255, 255), 0.7),
                    new GradientStop(Color.FromArgb(0x55, 255, 255, 255), 1)
                }, new Point(0, 0), new Point(1, 1));
            b.Freeze();
            return b;
        }

        public static void ApplyPanel(Border card)
        {
            card.Background = PanelBackground();
            card.BorderBrush = PanelEdge();
            card.BorderThickness = new Thickness(Matt ? 1 : 1.3);
        }

        /// <summary>Glas hinter ein Popup legen (Kalender, Einstellungen, Ablage) und es aufploppen lassen.</summary>
        public static void GlassPopup(Popup popup, Border card, double radius, Point origin, IEasingFunction ease, double from, int ms)
        {
            ApplyPanel(card);
            if (PresentationSource.FromVisual(card) is not HwndSource src) return;
            IntPtr hwnd = src.Handle;
            Native.EnableBlur(hwnd, true, BlurTint);
            var scale = card.RenderTransform as ScaleTransform;
            if (scale == null || scale.IsFrozen)
            {
                scale = new ScaleTransform(1, 1);
                card.RenderTransform = scale;
            }
            card.RenderTransformOrigin = origin;
            PopAnimator.Run(hwnd, card, scale, origin, radius, ease, from, ms, null);
        }
    }

    /// <summary>
    /// Lässt ein Fenster aus einem Punkt herauswachsen. Inhalt und Fensterform wachsen gemeinsam,
    /// damit auch das Glas dahinter mitwächst.
    /// </summary>
    public static class PopAnimator
    {
        public static void Run(IntPtr hwnd, FrameworkElement content, ScaleTransform scale, Point originRel,
            double radiusDip, IEasingFunction ease, double from, int ms, Action<double>? onFrame)
        {
            var src = PresentationSource.FromVisual(content);
            double dpi = src?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            double w = content.ActualWidth, h = content.ActualHeight;
            if (w <= 0 || h <= 0) return;
            Point offset = new(0, 0);
            if (src?.RootVisual is Visual root && root != content)
            {
                try { offset = content.TransformToAncestor(root).Transform(new Point(0, 0)); } catch { }
            }
            bool reduce = !SystemParameters.ClientAreaAnimation;
            var start = DateTime.Now;

            void Apply(double f)
            {
                scale.ScaleX = scale.ScaleY = f;
                double ox = offset.X + w * originRel.X, oy = offset.Y + h * originRel.Y;
                double l = ox + (offset.X - ox) * f, t = oy + (offset.Y - oy) * f;
                double r = ox + (offset.X + w - ox) * f, b = oy + (offset.Y + h - oy) * f;
                int rad = (int)Math.Max(2, radiusDip * 2 * Math.Min(1, f) * dpi);
                IntPtr rgn = Native.CreateRoundRectRgn((int)(l * dpi), (int)(t * dpi), (int)(r * dpi) + 1, (int)(b * dpi) + 1, rad, rad);
                Native.SetWindowRgn(hwnd, rgn, true);
                onFrame?.Invoke(f);
            }

            if (reduce) { Apply(1); return; }
            Apply(from);
            EventHandler? tick = null;
            tick = (_, _) =>
            {
                double p = Math.Min(1, (DateTime.Now - start).TotalMilliseconds / ms);
                double f = from + (1 - from) * ease.Ease(p);
                Apply(f);
                if (p >= 1)
                {
                    CompositionTarget.Rendering -= tick;
                    Apply(1);
                }
            };
            CompositionTarget.Rendering += tick;
        }
    }
}
