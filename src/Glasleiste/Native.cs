using System;
using System.Runtime.InteropServices;

namespace Glasleiste
{
    /// <summary>Windows-Funktionen, die .NET nicht direkt anbietet.</summary>
    internal static class Native
    {
        // ---------- Fenster-Stil ----------
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        public static void MakeToolWindow(IntPtr hwnd, bool noActivate)
        {
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex |= WS_EX_TOOLWINDOW;
            if (noActivate) ex |= WS_EX_NOACTIVATE;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        }

        // ---------- Unschärfe hinter dem Fenster (Glas) ----------
        private enum AccentState { Disabled = 0, BlurBehind = 3, AcrylicBlurBehind = 4 }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public AccentState AccentState;
            public int AccentFlags;
            public uint GradientColor; // AABBGGRR
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        public static void EnableBlur(IntPtr hwnd, bool acrylic, uint tintAabbggrr)
        {
            var accent = new AccentPolicy
            {
                AccentState = acrylic ? AccentState.AcrylicBlurBehind : AccentState.BlurBehind,
                AccentFlags = 2,
                GradientColor = tintAabbggrr
            };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }

        // ---------- Abgerundete Fensterform ----------
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

        [DllImport("user32.dll")]
        public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
        [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);

        // ---------- Durchsichtiges Fenster, das die Grafikkarte zeichnet ----------
        [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int l, r, t, b; }
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        /// <summary>
        /// Macht ein normales Fenster durchsichtig, ohne den teuren „Layered“-Modus.
        /// Windows setzt es dann direkt per Grafikkarte zusammen: viel weniger Last.
        /// </summary>
        public static void MakeDwmTransparent(IntPtr hwnd)
        {
            if (System.Windows.Interop.HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } ct })
                ct.BackgroundColor = System.Windows.Media.Colors.Transparent;
            var m = new MARGINS { l = -1, r = -1, t = -1, b = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref m);
            int noRound = 1;                 // keine Windows-Ecken (sonst graue Ränder)
            DwmSetWindowAttribute(hwnd, 33, ref noRound, 4);
            int noBorder = unchecked((int)0xFFFFFFFE); // kein Fensterrand
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, 4);
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
        }

        // ---------- Fenster verschieben (in echten Bildschirm-Pixeln) ----------
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        public const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

        // ---------- Maus ----------
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT pt);

        // ---------- Monitore ----------
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public POINT Center => new() { X = (Left + Right) / 2, Y = (Top + Bottom) / 2 };
            public bool Contains(RECT r) => Left <= r.Left && Top <= r.Top && Right >= r.Right && Bottom >= r.Bottom;
            public bool Contains(POINT p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        /// <summary>Der Monitor an dieser Stelle (oder der nächste daneben), in echten Bildschirm-Pixeln.</summary>
        public static RECT MonitorAt(POINT pt)
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */), ref info);
            return info.rcMonitor;
        }

        /// <summary>Der Hauptmonitor. Bei ihm ist links oben immer 0, 0.</summary>
        public static RECT MainMonitor => MonitorAt(new POINT());

        // ---------- Vollbild erkennen ----------

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder sb, int max);

        // ---------- Windows-Taste (Startmenü) ----------
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        public static void PressKey(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 0x0002, UIntPtr.Zero);
        }

        /// <summary>Windows+D: Desktop anzeigen.</summary>
        public static void ShowDesktop()
        {
            keybd_event(0x5B, 0, 0, UIntPtr.Zero);
            keybd_event(0x44, 0, 0, UIntPtr.Zero);
            keybd_event(0x44, 0, 0x0002, UIntPtr.Zero);
            keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
        }

        public static void PressWinKey()
        {
            const byte VK_LWIN = 0x5B;
            const uint KEYUP = 0x0002;
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYUP, UIntPtr.Zero);
        }

        // ---------- Ist das Startmenü gerade offen? ----------
        [ComImport, Guid("2246EA2D-CAEA-4444-A3C4-6DE827E44313"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAppVisibility
        {
            [PreserveSig] int GetAppVisibilityOnMonitor(IntPtr monitor, out int mode);
            [PreserveSig] int IsLauncherVisible([MarshalAs(UnmanagedType.Bool)] out bool visible);
        }

        [ComImport, Guid("7E5FE3D9-985F-4908-91F9-EE19F9FD1514")]
        private class AppVisibility { }

        private static IAppVisibility? _appVisibility;

        public static bool IsStartMenuOpen()
        {
            try
            {
                _appVisibility ??= (IAppVisibility)new AppVisibility();
                return _appVisibility.IsLauncherVisible(out bool visible) == 0 && visible;
            }
            catch { return false; }
        }

        // ---------- Windows-Taskleiste automatisch ausblenden ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("shell32.dll")]
        private static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string cls, string? name);

        private const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        private const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? name);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);

        /// <summary>Alle Windows-Taskleisten (Haupt- und Zweitbildschirme).</summary>
        private static System.Collections.Generic.List<IntPtr> TaskbarWindows()
        {
            var list = new System.Collections.Generic.List<IntPtr>();
            IntPtr main = FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) list.Add(main);
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
            return list;
        }

        /// <summary>Windows-Taskleiste ganz verstecken (true) oder wieder zeigen (false).</summary>
        public static void SetTaskbarHidden(bool hidden)
        {
            foreach (var h in TaskbarWindows()) ShowWindow(h, hidden ? 0 : 5); // 0 = verstecken, 5 = zeigen
        }

        public static bool IsTaskbarVisible()
        {
            foreach (var h in TaskbarWindows()) if (IsWindowVisible(h)) return true;
            return false;
        }

        public static bool GetTaskbarAutoHide()
        {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = FindWindow("Shell_TrayWnd", null) };
            return ((long)SHAppBarMessage(ABM_GETSTATE, ref d).ToUInt64() & ABS_AUTOHIDE) != 0;
        }

        public static void SetTaskbarAutoHide(bool on)
        {
            var d = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = FindWindow("Shell_TrayWnd", null),
                lParam = new IntPtr(on ? ABS_AUTOHIDE : ABS_ALWAYSONTOP)
            };
            SHAppBarMessage(ABM_SETSTATE, ref d);
        }

        // ---------- Name einer App, wie er im Startmenü steht ----------
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void Unused1(); // BindToHandler
            void Unused2(); // GetParent
            [PreserveSig] int GetDisplayName(int form, out IntPtr name);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHCreateItemFromParsingName")]
        private static extern int CreateShellItem(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

        public static string? GetShellName(string path)
        {
            try
            {
                var iid = typeof(IShellItem).GUID;
                if (CreateShellItem(path, IntPtr.Zero, ref iid, out var item) != 0 || item == null) return null;
                if (item.GetDisplayName(0 /* SIGDN_NORMALDISPLAY */, out IntPtr text) != 0 || text == IntPtr.Zero) return null;
                string? name = Marshal.PtrToStringUni(text);
                Marshal.FreeCoTaskMem(text);
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch { return null; }
        }

        // ---------- Große Symbole für Dateien und Verknüpfungen ----------
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [DllImport("gdi32.dll")]
        private static extern int GetObject(IntPtr h, int size, ref BITMAP bmp);

        /// <summary>Holt ein Symbol in guter Qualität (mit Transparenz) als WPF-Bild.</summary>
        public static System.Windows.Media.Imaging.BitmapSource? GetShellIcon(string path, int px)
        {
            IntPtr hbm = IntPtr.Zero;
            try
            {
                SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
                // 0x1 = größer erlaubt, 0x4 = nur Symbol (kein Vorschaubild)
                if (factory.GetImage(new SIZE { cx = px, cy = px }, 0x1 | 0x4, out hbm) != 0 || hbm == IntPtr.Zero) return null;

                var bmp = new BITMAP();
                GetObject(hbm, Marshal.SizeOf<BITMAP>(), ref bmp);
                if (bmp.bmBits == IntPtr.Zero || bmp.bmBitsPixel != 32)
                {
                    var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero,
                        System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                int stride = bmp.bmWidthBytes, h = Math.Abs(bmp.bmHeight);
                var buf = new byte[stride * h];
                Marshal.Copy(bmp.bmBits, buf, 0, buf.Length);
                // Positive Höhe heißt: Zeilen liegen von unten nach oben
                var flipped = buf;
                if (bmp.bmHeight > 0)
                {
                    flipped = new byte[buf.Length];
                    for (int y = 0; y < h; y++)
                        Buffer.BlockCopy(buf, y * stride, flipped, (h - 1 - y) * stride, stride);
                }
                var result = System.Windows.Media.Imaging.BitmapSource.Create(bmp.bmWidth, h, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32, null, flipped, stride);
                result.Freeze();
                return result;
            }
            catch { return null; }
            finally { if (hbm != IntPtr.Zero) DeleteObject(hbm); }
        }
    }
}
