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

        /// <summary>
        /// Hintergrund für Kalender, Vorschau, Einstellungen, Ablage: dunkles Glas mit weichen Ecken.
        /// Die Helligkeit folgt der Einstellung „Glas-Helligkeit“, der Glanz dem Glas-Stil.
        /// </summary>
        public static Brush PanelBackground()
        {
            byte lift = (byte)(18 * Tint); // heller, je höher die Glas-Helligkeit
            Color top = Color.FromArgb(0xF2, (byte)(0x22 + lift), (byte)(0x28 + lift), (byte)(0x36 + lift));
            Color bottom = Color.FromArgb(0xF2, (byte)(0x14 + lift), (byte)(0x18 + lift), (byte)(0x22 + lift));
            Brush b = Matt
                ? new SolidColorBrush(Color.FromArgb(0xF2, (byte)(0x1C + lift), (byte)(0x21 + lift), (byte)(0x2C + lift)))
                : new LinearGradientBrush(top, bottom, 90);
            b.Freeze();
            return b;
        }

        /// <summary>Rand: beim flüssigen Glas glänzend, beim Mattglas schlicht.</summary>
        public static Brush PanelEdge()
        {
            Brush b = Matt
                ? new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255))
                : new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x80, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(0x14, 255, 255, 255), 0.4),
                    new GradientStop(Color.FromArgb(0x0A, 255, 255, 255), 0.75),
                    new GradientStop(Color.FromArgb(0x30, 255, 255, 255), 1)
                }, new Point(0, 0), new Point(0.4, 1));
            b.Freeze();
            return b;
        }

        public static void ApplyPanel(Border card)
        {
            card.Background = PanelBackground();
            card.BorderBrush = PanelEdge();
            card.BorderThickness = new Thickness(Matt ? 1 : 1.3);
        }

        /// <summary>
        /// Öffnen-Animation für Kalender, Einstellungen und Ablage: sanft nach oben gleiten,
        /// leicht wachsen und einblenden. Kein grauer Kasten, weiche Ecken.
        /// </summary>
        public static void Rise(Border card, Point origin)
        {
            ApplyPanel(card);
            var scale = new ScaleTransform(0.96, 0.96);
            var move = new TranslateTransform(0, 10);
            card.RenderTransform = new TransformGroup { Children = { scale, move } };
            card.RenderTransformOrigin = origin;
            if (!SystemParameters.ClientAreaAnimation) { scale.ScaleX = scale.ScaleY = 1; move.Y = 0; card.Opacity = 1; return; }
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var d = TimeSpan.FromMilliseconds(200);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, d) { EasingFunction = ease });
            card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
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
                if (hwnd != IntPtr.Zero)
                {
                    IntPtr rgn = Native.CreateRoundRectRgn((int)(l * dpi), (int)(t * dpi), (int)(r * dpi) + 1, (int)(b * dpi) + 1, rad, rad);
                    Native.SetWindowRgn(hwnd, rgn, true);
                }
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
