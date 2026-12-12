using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Glasleiste
{
    /// <summary>Ein offenes Fenster auf dem Bildschirm.</summary>
    public sealed class AppWindow
    {
        public IntPtr Hwnd;
        public string Title = "";
        public string ExePath = "";
        public string Aumid = "";
        public string ClassName = "";
    }

    /// <summary>
    /// Findet die offenen Fenster und ordnet sie den Apps in der Leiste zu.
    /// Liest nur, was Windows sowieso anzeigt (Fenstertitel, Programmname).
    /// </summary>
    public static class WindowTracker
    {
        private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(IntPtr h, ref int len, StringBuilder sb);

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;

        private static readonly uint OwnPid = (uint)Environment.ProcessId;

        /// <summary>Alle Fenster, die auch in der normalen Taskleiste auftauchen würden.</summary>
        public static List<AppWindow> Snapshot()
        {
            var list = new List<AppWindow>();
            var cache = new Dictionary<uint, (string exe, string aumid)>();
            EnumWindows((h, _) =>
            {
                try
                {
                    if (!IsWindowVisible(h)) return true;
                    long ex = Native.GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                    if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
                    if (GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero && (ex & WS_EX_APPWINDOW) == 0) return true;
                    if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
                    int len = GetWindowTextLength(h);
                    if (len == 0) return true;

                    var cls = new StringBuilder(128);
                    GetClassName(h, cls, cls.Capacity);
                    string className = cls.ToString();
                    if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

                    GetWindowThreadProcessId(h, out uint pid);
                    if (pid == OwnPid) return true;

                    // Store-Apps laufen manchmal in einem Rahmen-Prozess: echten Prozess im Inneren suchen
                    if (className == "ApplicationFrameWindow")
                    {
                        uint inner = 0;
                        EnumChildWindows(h, (c, _) =>
                        {
                            GetWindowThreadProcessId(c, out uint p);
                            if (p != pid) { inner = p; return false; }
                            return true;
                        }, IntPtr.Zero);
                        if (inner != 0) pid = inner;
                    }

                    if (!cache.TryGetValue(pid, out var info))
                    {
                        info = ProcessInfo(pid);
                        cache[pid] = info;
                    }

                    var title = new StringBuilder(len + 1);
                    GetWindowText(h, title, title.Capacity);
                    list.Add(new AppWindow { Hwnd = h, Title = title.ToString(), ExePath = info.exe, Aumid = info.aumid, ClassName = className });
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static string ExePathOf(uint pid) => ProcessInfo(pid).exe;

        private static (string exe, string aumid) ProcessInfo(uint pid)
        {
            IntPtr hp = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (hp == IntPtr.Zero) return ("", "");
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                string exe = QueryFullProcessImageName(hp, 0, sb, ref size) ? sb.ToString() : "";
                var ab = new StringBuilder(512);
                int alen = ab.Capacity;
                string aumid = GetApplicationUserModelId(hp, ref alen, ab) == 0 ? ab.ToString() : "";
                return (exe, aumid);
            }
            finally { CloseHandle(hp); }
        }

        /// <summary>Welche Fenster gehören zu dieser App?</summary>
        public static List<AppWindow> For(PinnedApp app, List<AppWindow> all)
        {
            var result = new List<AppWindow>();
            string? exeName = app.TargetExe != null ? Path.GetFileName(app.TargetExe) : null;
            string? aumid = app.IsStoreApp ? app.Item.Path.Substring(app.Item.Path.IndexOf('\\') + 1) : null;
            string? family = aumid != null && aumid.Contains('!') ? aumid[..aumid.IndexOf('!')] : null;
            bool isExplorer = string.Equals(exeName, "explorer.exe", StringComparison.OrdinalIgnoreCase);

            foreach (var w in all)
            {
                if (isExplorer)
                {
                    if (w.ClassName == "CabinetWClass") result.Add(w);
                }
                else if (aumid != null)
                {
                    if (string.Equals(w.Aumid, aumid, StringComparison.OrdinalIgnoreCase) ||
                        (family != null && w.Aumid.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)))
                        result.Add(w);
                }
                else if (exeName != null && string.Equals(Path.GetFileName(w.ExePath), exeName, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(w);
                }
            }
            return result;
        }

        public static void Activate(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9 /* SW_RESTORE */);
            SetForegroundWindow(h);
        }

        public static void Minimize(IntPtr h) => ShowWindow(h, 6 /* SW_MINIMIZE */);
        public static bool IsMinimized(IntPtr h) => IsIconic(h);
        public static void Close(IntPtr h) => PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);

        // ---------- Welches Fenster war zuletzt vorne? ----------
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        private static WinEventProc? _proc; // festhalten, sonst räumt .NET ihn weg
        public static IntPtr LastForeground { get; private set; }
        public static event Action? ForegroundChanged;

        public static void StartWatchingForeground()
        {
            _proc = (_, _, hwnd, _, _, _, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == OwnPid) return; // Klicks auf die Leiste zählen nicht
                LastForeground = hwnd;
                ForegroundChanged?.Invoke();
            };
            // EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT: kostet nichts, Windows meldet sich nur bei Wechsel
            SetWinEventHook(3, 3, IntPtr.Zero, _proc, 0, 0, 0);
            LastForeground = Native.GetForegroundWindow();
        }
    }
}
