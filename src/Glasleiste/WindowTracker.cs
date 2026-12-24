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
        /// <summary>Das eigentliche Programm, falls das Fenster einem Hilfsprogramm gehört (steamwebhelper → steam).</summary>
        public string MainExe = "";
        public uint Pid;
        /// <summary>Einblendungen, die Windows auch nicht in der Taskleiste zeigt.</summary>
        public bool IsOverlay;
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
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20;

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
                    // Minimierte Store-Apps haben keinen inneren Prozess mehr: Kennung direkt vom Fenster lesen
                    string aumid = info.aumid;
                    if (aumid.Length == 0 && className == "ApplicationFrameWindow") aumid = WindowAumid(h);
                    list.Add(new AppWindow
                    {
                        Hwnd = h, Title = title.ToString(), ExePath = info.exe, Aumid = aumid, ClassName = className,
                        MainExe = MainExeOf(pid, info.exe), Pid = pid,
                        IsOverlay = (ex & WS_EX_APPWINDOW) == 0 && (ex & (WS_EX_NOACTIVATE | WS_EX_TRANSPARENT)) != 0
                    });
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static string ExePathOf(uint pid) => ProcessInfo(pid).exe;

        internal static (string exe, string aumid) ProcessInfo(uint pid)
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

        // ---------- Hilfsprogramme dem eigentlichen Programm zuordnen ----------
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(uint pid, string exe), string> MainExeCache = new(); // auch „Task beenden“ sucht hier, im Hintergrund
        private static readonly System.Text.RegularExpressions.Regex HelperPattern =
            new(@"helper|electron|\\cef|renderer|Ux\.exe$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Alle laufenden Prozesse und wer sie gestartet hat.</summary>
        internal static Dictionary<uint, uint> ParentProcesses()
        {
            var map = new Dictionary<uint, uint>();
            IntPtr snap = CreateToolhelp32Snapshot(2 /* TH32CS_SNAPPROCESS */, 0);
            if (snap == new IntPtr(-1)) return map;
            try
            {
                var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) map[e.th32ProcessID] = e.th32ParentProcessID;
            }
            finally { CloseHandle(snap); }
            return map;
        }

        /// <summary>
        /// Manche Programme zeigen ihr Fenster über ein Hilfsprogramm in einem Unterordner (Steam, Riot Client).
        /// Dann zählt das Programm, das es gestartet hat. Spiele, die ein Launcher startet, bleiben eigene Apps.
        /// </summary>
        private static string MainExeOf(uint pid, string exe)
        {
            if (exe.Length == 0) return exe;
            if (MainExeCache.TryGetValue((pid, exe), out var known)) return known;
            string main = exe;
            try
            {
                Dictionary<uint, uint>? parents = null;
                uint current = pid;
                for (int i = 0; i < 6 && HelperPattern.IsMatch(main); i++)
                {
                    parents ??= ParentProcesses();
                    if (!parents.TryGetValue(current, out uint parent) || parent == 0) break;
                    string p = ProcessInfo(parent).exe;
                    if (p.Length == 0) break;
                    current = parent;
                    if (string.Equals(p, main, StringComparison.OrdinalIgnoreCase)) continue;
                    string dir = Path.GetDirectoryName(p) + "\\";
                    if (!main.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) break;
                    string rest = main[dir.Length..];
                    if (rest.Contains("steamapps\\", StringComparison.OrdinalIgnoreCase) || !HelperPattern.IsMatch("\\" + rest)) break;
                    main = p;
                }
            }
            catch { main = exe; }
            if (MainExeCache.Count > 500) MainExeCache.Clear();
            MainExeCache[(pid, exe)] = main;
            return main;
        }

        // ---------- Kennung und Symbol direkt vom Fenster ----------
        [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
        [StructLayout(LayoutKind.Sequential)] private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p1, p2; }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }
        [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT value);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr h, int index);

        private static string WindowAumid(IntPtr h)
        {
            try
            {
                var iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(h, ref iid, out var store) != 0 || store == null) return "";
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 }; // AppUserModel.ID
                string id = "";
                if (store.GetValue(ref key, out var v) == 0)
                {
                    if (v.vt == 31 /* VT_LPWSTR */) id = Marshal.PtrToStringUni(v.p1) ?? "";
                    PropVariantClear(ref v);
                }
                Marshal.ReleaseComObject(store);
                return id;
            }
            catch { return ""; }
        }

        /// <summary>Symbol, das das Fenster selbst mitbringt (z. B. für Java-Programme wie Minecraft).</summary>
        public static System.Windows.Media.Imaging.BitmapSource? WindowIcon(IntPtr h)
        {
            try
            {
                SendMessageTimeout(h, 0x007F /* WM_GETICON */, new IntPtr(1), IntPtr.Zero, 2 /* SMTO_ABORTIFHUNG */, 100, out IntPtr icon);
                if (icon == IntPtr.Zero) icon = GetClassLongPtr(h, -14 /* GCLP_HICON */);
                if (icon == IntPtr.Zero) return null;
                var bmp = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>Fenster mit gleichem Schlüssel gehören zur selben App. null = gehört nicht in die Leiste.</summary>
        public static string? GroupKey(AppWindow w)
        {
            if (w.IsOverlay || w.ClassName == "Windows.UI.Core.CoreWindow") return null; // CoreWindow: Suche, Tastatur usw. von Windows
            if (w.Aumid.Contains('!')) return "app:" + w.Aumid[..w.Aumid.IndexOf('!')];
            string exe = Path.GetFileName(w.MainExe);
            if (exe.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (exe.Length == 0 || PinnedApps.IsHostProgram(exe)) return "pid:" + w.Pid;
            if (exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && w.ClassName != "CabinetWClass") return null;
            return "exe:" + exe.ToLowerInvariant();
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
                else if (exeName != null && (string.Equals(Path.GetFileName(w.ExePath), exeName, StringComparison.OrdinalIgnoreCase) ||
                                             string.Equals(Path.GetFileName(w.MainExe), exeName, StringComparison.OrdinalIgnoreCase)))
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

        /// <summary>Sichtbare Hinweis- und Fragefenster von Windows („Änderungen speichern?“), die diesen Prozessen gehören.</summary>
        internal static List<IntPtr> DialogsOf(HashSet<uint> pids)
        {
            var list = new List<IntPtr>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains(pid) || !IsWindowVisible(h)) return true;
                var cls = new StringBuilder(16);
                GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() == "#32770") list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        // ---------- Welches Fenster war zuletzt vorne? ----------
        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObj, int idChild, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        private static WinEventProc? _proc; // festhalten, sonst räumt .NET ihn weg
        public static IntPtr LastForeground { get; private set; }
        public static event Action? ForegroundChanged;

        private static Native.POINT _foregroundAt; // wo die Maus war, als das vorderste Fenster nach vorne kam

        /// <summary>
        /// Ist gerade auf dem Hauptmonitor der Desktop vorne (und keine App)?
        /// null = nicht eindeutig, z. B. weil nur das Startmenü offen ist: dann bleibt alles wie vorher.
        /// </summary>
        public static bool? IsDesktopActive()
        {
            var cls = new StringBuilder(128);
            GetClassName(LastForeground, cls, cls.Capacity);
            string name = cls.ToString();
            if (name is "Progman" or "WorkerW")
            {
                // Der Desktop geht über alle Monitore. Ein Klick auf einem Nebenmonitor zählt nur,
                // wenn auf dem Hauptmonitor an der Stelle der Leiste auch der Desktop zu sehen ist.
                var main = Native.MainMonitor;
                return main.Contains(_foregroundAt) || IsDesktopVisibleAt(new Native.POINT { X = main.Center.X, Y = main.Bottom - 40 });
            }

            // Startmenü, Suche, Alt+Tab und Infobereich gehören zu Windows und sind keine App
            bool shell = name is "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow"
                or "TopLevelWindowForOverflowXamlIsland" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
            if (!shell && IsWindowVisible(LastForeground) && !IsIconic(LastForeground)) return false;

            // Alles geschlossen oder minimiert: dann ist auch der Desktop zu sehen
            if (!Snapshot().Exists(w => !IsIconic(w.Hwnd))) return true;
            return shell ? null : false;
        }

        /// <summary>Liegt an dieser Stelle der Desktop ganz vorne, oder ist ein Fenster davor?</summary>
        private static bool IsDesktopVisibleAt(Native.POINT p)
        {
            var apps = new HashSet<IntPtr>();
            foreach (var w in Snapshot()) if (!w.IsOverlay) apps.Add(w.Hwnd);
            bool desktop = true;
            EnumWindows((h, _) => // Windows zählt die Fenster von vorne nach hinten auf
            {
                if (!IsWindowVisible(h) || IsIconic(h) || !Native.GetWindowRect(h, out var r) || !r.Contains(p)) return true;
                var cls = new StringBuilder(16);
                GetClassName(h, cls, cls.Capacity);
                desktop = cls.ToString() is "Progman" or "WorkerW";
                return !desktop && !apps.Contains(h);
            }, IntPtr.Zero);
            return desktop;
        }

        public static void StartWatchingForeground()
        {
            _proc = (_, _, hwnd, _, _, _, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == OwnPid) return; // Klicks auf die Leiste zählen nicht
                LastForeground = hwnd;
                Native.GetCursorPos(out _foregroundAt);
                ForegroundChanged?.Invoke();
            };
            // EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT: kostet nichts, Windows meldet sich nur bei Wechsel
            SetWinEventHook(3, 3, IntPtr.Zero, _proc, 0, 0, 0);
            LastForeground = Native.GetForegroundWindow();
            Native.GetCursorPos(out _foregroundAt);
        }
    }
}
