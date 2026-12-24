using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace Glasleiste
{
    /// <summary>
    /// „Task beenden“: beendet eine App komplett, bis auch im Task-Manager nichts mehr von ihr läuft.
    /// Andere Apps, die sie nur gestartet hat (Steam ein Spiel, Discord den Browser), laufen weiter.
    /// </summary>
    public static class TaskEnder
    {
        public enum Result { Ended, Cancelled, NoRights }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint exitCode);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(IntPtr h, out bool critical);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr h);

        private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
        private static readonly uint OwnPid = (uint)Environment.ProcessId;

        /// <summary>Gibt es etwas zu beenden? Ja, wenn die App offen ist oder noch im Hintergrund läuft.</summary>
        public static bool CanEnd(PinnedApp app, List<AppWindow> wins)
        {
            if (IsProtected(app.TargetExe ?? "")) return false;
            try { return wins.Count > 0 || ProcessesOf(app, wins).Count > 0; }
            catch (Exception ex) { App.Log("Task suchen: " + ex.Message); return false; }
        }

        /// <summary>
        /// Schließt die App erst ganz normal, damit sie noch speichern kann, und beendet dann alles, was noch läuft.
        /// Dauert ein paar Sekunden, deshalb nicht im Haupt-Thread aufrufen.
        /// </summary>
        public static Result End(PinnedApp app, List<AppWindow> wins, Action onQuestion)
        {
            // Bis zum Schluss festhalten: solange vergibt Windows die Prozess-Nummern nicht an andere Programme
            var running = new List<(uint pid, IntPtr handle)>();
            bool denied = false;

            bool Find()
            {
                int before = running.Count;
                foreach (uint pid in ProcessesOf(app, wins))
                {
                    IntPtr h = OpenProcess(0x1 /* TERMINATE */ | 0x1000 /* QUERY_LIMITED_INFORMATION */ | 0x100000 /* SYNCHRONIZE */, false, pid);
                    if (h == IntPtr.Zero) denied |= Marshal.GetLastWin32Error() == 5; // ERROR_ACCESS_DENIED
                    else if (IsRunning(h)) running.Add((pid, h));
                    else CloseHandle(h);
                }
                return running.Count > before;
            }

            try
            {
                if (!Find() && denied) return Result.NoRights;
                if (!CloseNicely(wins, running, onQuestion)) return Result.Cancelled;
                for (int round = 0; round < 3; round++)
                {
                    Kill(running);
                    Thread.Sleep(200);
                    if (!Find()) break; // sonst hat sich die App selbst wieder gestartet: nochmal
                }
                return denied ? Result.NoRights : Result.Ended;
            }
            finally { foreach (var (_, h) in running) CloseHandle(h); }
        }

        /// <summary>
        /// Schließt die Fenster und wartet kurz. Fragt die App noch etwas („Änderungen speichern?“),
        /// kommt die Frage nach vorne und es wird auf die Antwort gewartet. false = auf „Abbrechen“ geklickt.
        /// </summary>
        private static bool CloseNicely(List<AppWindow> wins, List<(uint pid, IntPtr handle)> running, Action onQuestion)
        {
            // Hängt die App oder zeigt sie schon eine Frage, wird nicht mehr gewartet: So hilft ein zweites „Task beenden“ immer
            var asked = wins.Select(w => w.Hwnd).Where(h => IsWindowEnabled(h) && !IsHungAppWindow(h)).ToList();
            if (asked.Count == 0) return true;
            var pids = running.Select(r => r.pid).ToHashSet();
            var before = WindowTracker.DialogsOf(pids);
            foreach (var h in asked) WindowTracker.Close(h);

            IntPtr question = IntPtr.Zero;
            DateTime until = DateTime.Now.AddSeconds(3), giveUp = DateTime.Now.AddMinutes(5);
            while (running.Exists(r => IsRunning(r.handle)))
            {
                Thread.Sleep(question == IntPtr.Zero ? 50 : 200);
                IntPtr now = WindowTracker.DialogsOf(pids).Find(d => !before.Contains(d));
                if (now == IntPtr.Zero)
                {
                    // Eigene Fragefenster erkennt man daran, dass das Hauptfenster solange gesperrt ist
                    IntPtr locked = asked.Find(h => IsWindow(h) && !IsWindowEnabled(h));
                    if (locked != IntPtr.Zero) now = GetLastActivePopup(locked);
                }
                if (now != IntPtr.Zero)
                {
                    if (DateTime.Now > giveUp) return false;
                    until = DateTime.Now.AddSeconds(3);
                    if (now == question) continue;
                    question = now;
                    WindowTracker.Activate(now);
                    onQuestion();
                }
                else if (DateTime.Now > until) return question == IntPtr.Zero || !asked.Exists(IsWindowVisible);
            }
            return true;
        }

        private static void Kill(List<(uint pid, IntPtr handle)> running)
        {
            foreach (var (_, h) in running)
                if (IsRunning(h) && !(IsProcessCritical(h, out bool critical) && critical)) TerminateProcess(h, 1);
            long until = Environment.TickCount64 + 3000;
            foreach (var (_, h) in running) WaitForSingleObject(h, (uint)Math.Max(0, until - Environment.TickCount64));
        }

        private static bool IsRunning(IntPtr handle) => WaitForSingleObject(handle, 0) != 0;

        // ---------- Was gehört zu einer App? ----------

        /// <summary>Alle laufenden Prozesse der App, das Hauptprogramm zuerst (sonst startet es seine Helfer neu).</summary>
        private static List<uint> ProcessesOf(PinnedApp app, List<AppWindow> wins)
        {
            var parents = WindowTracker.ParentProcesses();
            var info = parents.Keys.ToDictionary(pid => pid, WindowTracker.ProcessInfo);

            // Das Programm selbst: wem die Fenster gehören, dazu jede laufende Kopie derselben Datei
            var programs = wins.SelectMany(w => new[] { w.ExePath, w.MainExe }).Append(app.TargetExe ?? "")
                .Where(p => p.Length > 0 && !InWindows(p) && !IsShared(p)).ToList();
            string family = app.IsStoreApp ? Family(app.Item.Path[(app.Item.Path.IndexOf('\\') + 1)..]) : "";

            bool IsMain(uint pid)
            {
                if (pid == OwnPid || !info.TryGetValue(pid, out var p) || IsProtected(p.exe)) return false;
                return wins.Exists(w => w.Pid == pid && w.ExePath == p.exe) || programs.Exists(x => SameProgram(x, p.exe)) || IsStoreProgram(p.exe, p.aumid, family);
            }

            var result = parents.Keys.Where(IsMain).OrderBy(Started).ToList();
            var folders = result.Select(pid => AppFolder(info[pid].exe)).Where(f => f.Length > 0).Distinct().ToList();

            // Fenster anderer Apps: sie selbst und alles, worüber sie gestartet wurden, bleibt in Ruhe
            var others = new HashSet<uint> { OwnPid };
            foreach (var w in WindowTracker.Snapshot())
            {
                if (wins.Exists(x => x.Hwnd == w.Hwnd) || WindowTracker.GroupKey(w) == null) continue;
                for (uint p = w.Pid; p != 0 && !IsMain(p) && others.Add(p);) p = parents.TryGetValue(p, out uint up) && IsOlder(up, p) ? up : 0;
            }

            // Helfer: von der App gestartet und aus ihrem Ordner, mit demselben Namen, von Windows (cmd, conhost)
            // oder eine Laufzeit (WebView2, Java). Alles andere ist ein eigenes Programm.
            bool IsHelper(uint pid)
            {
                var (exe, aumid) = info[pid];
                if (exe.Length == 0 || IsProtected(exe)) return false;
                return InWindows(exe) || IsShared(exe) || (family.Length > 0 && Family(aumid) == family) || folders.Exists(f => InAppFolder(exe, f))
                    || programs.Exists(p => Path.GetFileName(p).Equals(Path.GetFileName(exe), IgnoreCase));
            }

            // Manche Helfer startet die App über einen Umweg (Discord den „DiscordSystemHelper“): Wer sie gestartet hat, läuft nicht mehr.
            // Man erkennt sie daran, dass sie in einem Unterordner des Programms liegen und jünger sind als es selbst.
            var installed = result.Where(pid => AppFolder(info[pid].exe) is { Length: > 0 } f && !f.Contains('\\') && !IsShared(info[pid].exe)).ToList();
            result.AddRange(parents.Keys.Where(pid => !result.Contains(pid) && !others.Contains(pid)
                && installed.Exists(main => InSubfolder(info[pid].exe, info[main].exe) && IsOlder(main, pid))
                && (!parents.ContainsKey(parents[pid]) || !IsOlder(parents[pid], pid))).ToList());

            var children = parents.ToLookup(p => p.Value, p => p.Key);
            for (int i = 0; i < result.Count; i++)
                foreach (uint child in children[result[i]])
                    if (!result.Contains(child) && !others.Contains(child) && IsHelper(child) && IsOlder(result[i], child)) result.Add(child);
            return result;
        }

        /// <summary>Windows vergibt Nummern neu: Nur wer älter ist, kann den anderen auch gestartet haben.</summary>
        private static bool IsOlder(uint starter, uint pid) => Started(starter) <= Started(pid);

        private static long Started(uint pid)
        {
            IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return 0;
            try { return GetProcessTimes(h, out long created, out _, out _, out _) ? created : 0; }
            finally { CloseHandle(h); }
        }

        private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        private static bool InWindows(string exe) => exe.StartsWith(WindowsFolder, IgnoreCase);

        /// <summary>Daran hängen Desktop, Taskleiste und alle Store-Apps, oder es wird gerade etwas installiert: nie hart beenden.</summary>
        private static bool IsProtected(string exe) =>
            Path.GetFileName(exe).ToLowerInvariant() is "explorer.exe" or "applicationframehost.exe" or "msiexec.exe";

        /// <summary>Programme, die viele Apps benutzen: hier zählt nur die Kopie, die zur App gehört.</summary>
        private static bool IsShared(string exe) =>
            PinnedApps.IsHostProgram(exe) || Path.GetFileName(exe).ToLowerInvariant() is "msedgewebview2.exe" or "node.exe" or "dotnet.exe";

        private static string Family(string aumid) => aumid.Contains('!') ? aumid[..aumid.IndexOf('!')] : "";

        /// <summary>
        /// Liegt das Programm im Ordner der Store-App? Nur auf die Kennung zu schauen reicht nicht:
        /// Die erben auch andere Programme, die von der App gestartet wurden.
        /// </summary>
        private static bool IsStoreProgram(string exe, string aumid, string family) =>
            family.Length > 0 && Family(aumid) == family && !IsShared(exe)
            && (exe.Contains("\\" + family.Split('_')[0] + "_", IgnoreCase) || (InWindows(exe) && family.EndsWith("_cw5n1h2txyewy"))); // Apps von Windows selbst

        private static readonly Regex Version = new(@"\\app-\d[^\\]*(?=\\)|\d+(\.\d+)+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Dieselbe Datei, auch wenn sie nach einem Update in einem anderen Versions-Ordner liegt (Discord\app-1.0.9275).</summary>
        private static bool SameProgram(string a, string b) => Version.Replace(a, "").Equals(Version.Replace(b, ""), IgnoreCase);

        private const string SteamGames = @"\steamapps\common\";
        private static readonly string[] AppFolders = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        }.Where(f => f.Length > 0).Select(f => f + "\\").ToArray();

        /// <summary>
        /// Woran man Teile derselben App erkennt. In „Programme“, „AppData“ und „ProgramData“ ist es der Name des Ordners
        /// („Steam“, „Discord“), weil viele Apps auf mehrere dieser Orte verteilt sind. Sonst ist es der ganze Pfad.
        /// </summary>
        private static string AppFolder(string exe)
        {
            if (exe.Length == 0 || InWindows(exe)) return "";
            int game = exe.IndexOf(SteamGames, IgnoreCase);
            if (game >= 0) // jedes Spiel ist eine eigene App, auch wenn es im Steam-Ordner liegt
            {
                int end = exe.IndexOf('\\', game + SteamGames.Length);
                return end < 0 ? exe : exe[..end];
            }
            foreach (string place in AppFolders)
            {
                if (!exe.StartsWith(place, IgnoreCase)) continue;
                int end = exe.IndexOf('\\', place.Length);
                if (end < 0) return exe;
                string name = exe[place.Length..end];
                if (!name.Equals("Temp", IgnoreCase)) return name;
                break;
            }
            return Path.GetDirectoryName(exe) ?? exe;
        }

        private static bool InSubfolder(string exe, string program)
        {
            string folder = Path.GetDirectoryName(program) + "\\";
            return exe.StartsWith(folder, IgnoreCase) && exe.IndexOf('\\', folder.Length) > 0 && !exe.Contains(SteamGames, IgnoreCase);
        }

        private static bool InAppFolder(string exe, string folder)
        {
            string own = AppFolder(exe);
            return own.Equals(folder, IgnoreCase)
                || (folder.Contains('\\') && own.StartsWith(folder + "\\", IgnoreCase) && !own.Contains(SteamGames, IgnoreCase));
        }
    }
}
