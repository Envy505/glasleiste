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
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 10; Height = 10; Left = -100; Top = -100;
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeToolWindow(_hwnd, true);
                // Leicht dunkle Tönung (Format AABBGGRR)
                Native.EnableBlur(_hwnd, true, 0x26140F0A);
            };
        }

        /// <summary>Position und Größe in echten Bildschirm-Pixeln.</summary>
        public void Place(int x, int y, int w, int h, int radius)
        {
            if (_hwnd == IntPtr.Zero || w <= 0 || h <= 0) return;
            if (x == _x && y == _y && w == _w && h == _h && radius == _r) return;
            bool sizeChanged = w != _w || h != _h || radius != _r;
            _x = x; _y = y; _w = w; _h = h; _r = radius;
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            if (sizeChanged)
            {
                IntPtr rgn = Native.CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
                Native.SetWindowRgn(_hwnd, rgn, true); // Windows übernimmt die Region
            }
        }
    }
}
