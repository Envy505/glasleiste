using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Glasleiste
{
    /// <summary>
    /// Unsichtbares Fenster genau hinter der Leiste. Windows macht seinen Hintergrund unscharf,
    /// dadurch sieht die Leiste wie Glas aus.
    /// </summary>
    public sealed class GlassWindow : Window
    {
        private IntPtr _hwnd;
        private int _x, _y, _w, _h, _r;

        public GlassWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false; // kein teurer „Layered“-Modus
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 10; Height = 10; Left = -100; Top = -100;
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, true);
                Native.MakeDwmTransparent(_hwnd);
                SetMatt(App.Settings.GlassStyle == "matt");
            };
        }

        /// <summary>Mattglas = dichter und dunkler getönt, flüssiges Glas = klarer.</summary>
        public void SetMatt(bool matt)
        {
            if (_hwnd == IntPtr.Zero) return;
            // Tönung im Format AABBGGRR
            // Flüssiges Glas: neutral dunkel, damit die Leiste zu dunklen Hintergründen passt
            Native.EnableBlur(_hwnd, true, matt ? Theme.BlurTint : 0xEB0A0A0Au);
        }

        /// <summary>Glas aus dem Bild schieben (während die Leiste versteckt ist).</summary>
        public void Park()
        {
            if (_hwnd == IntPtr.Zero) return;
            Native.SetWindowPos(_hwnd, IntPtr.Zero, -32000, -32000, _w, _h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            _x = -32000; _y = -32000;
        }

        /// <summary>Position und Größe in echten Bildschirm-Pixeln.</summary>
        public void Place(int x, int y, int w, int h, int radius)
        {
            if (_hwnd == IntPtr.Zero || w <= 2 || h <= 2) return;
            // Ein paar Pixel nach innen: Windows kann die Glas-Form nur mit Treppenstufen schneiden.
            // So liegt die Kante immer unter dem weichen Rand der Leiste und schaut nie grau hervor.
            // Dazu die Rundung etwas größer als bei der Leiste: so bleibt die Glas-Ecke immer
            // ein paar Pixel innerhalb der weichen Leisten-Ecke und kann nie grau herausschauen.
            if (!App.Settings.Blur) { Park(); return; }
            const int inset = 3;
            x += inset; y += inset; w -= 2 * inset; h -= 2 * inset;
            radius = Math.Min(h / 2, radius + Math.Max(5, radius / 4));
            if (x == _x && y == _y && w == _w && h == _h && radius == _r) return;
            bool sizeChanged = w != _w || h != _h || radius != _r;
            _x = x; _y = y; _w = w; _h = h; _r = radius;
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            // Kommt das Fenster auf einen Monitor mit anderer Skalierung, ändert sich dabei seine Größe: dann nochmal
            if (Native.GetWindowRect(_hwnd, out var now) && (now.Right - now.Left != w || now.Bottom - now.Top != h))
                Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (sizeChanged)
            {
                IntPtr rgn = Native.CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
                Native.SetWindowRgn(_hwnd, rgn, true); // Windows übernimmt die Region
            }
        }
    }
}
