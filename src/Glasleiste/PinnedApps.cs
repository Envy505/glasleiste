using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;

namespace Glasleiste
{
    /// <summary>Ein Eintrag in der Leiste, so wie er gespeichert wird.</summary>
    public sealed class PinnedItem
    {
        public string Name { get; set; } = "";
        /// <summary>Pfad zu .lnk/.exe oder "shell:AppsFolder\..." für Store-Apps.</summary>
        public string Path { get; set; } = "";
    }

    public sealed class PinnedApp
    {
        public PinnedItem Item { get; init; } = new();
        public string Name => Item.Name;
        public string? TargetExe { get; init; }
        public BitmapSource? Icon { get; init; }
        /// <summary>Lässt sich die App neu starten? (Bei Java-Programmen z. B. kennen wir nur das Fenster.)</summary>
        public bool CanStart => Item.Path.Length > 0;
        public bool IsStoreApp => Item.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

        public bool IsRunning()
        {
            if (string.IsNullOrEmpty(TargetExe)) return false;
            string proc = System.IO.Path.GetFileNameWithoutExtension(TargetExe);
            if (proc.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return false; // läuft immer
            try
            {
                var list = Process.GetProcessesByName(proc);
                bool any = list.Length > 0;
                foreach (var p in list) p.Dispose();
                return any;
            }
            catch { return false; }
        }

        public void Launch()
        {
            try
            {
                if (IsStoreApp)
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Item.Path + "\"") { UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo(Item.Path) { UseShellExecute = true });
            }
            catch (Exception ex) { App.Log("Start fehlgeschlagen: " + Item.Path + " " + ex.Message); }
        }
    }

    public static class PinnedApps
    {
        public static string PinnedFolder => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        /// <summary>Lädt die Leiste aus deinen Einstellungen (beim ersten Start aus der Windows-Taskleiste).</summary>
        public static List<PinnedApp> Load()
        {
            if (App.Settings.PinnedItems == null)
            {
                App.Settings.PinnedItems = ImportFromWindowsTaskbar();
                App.Settings.Save();
            }
            return App.Settings.PinnedItems.Select(ToApp).ToList();
        }

        public static PinnedApp ToApp(PinnedItem item)
        {
            string? target = null;
            if (item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = ResolveShortcut(item.Path);
            else if (item.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) target = item.Path;
            return new PinnedApp { Item = item, TargetExe = target, Icon = Native.GetShellIcon(item.Path, 64) };
        }

        /// <summary>Programme, in denen andere Apps laufen: hier zählen Symbol und Titel vom Fenster.</summary>
        public static bool IsHostProgram(string? exe) =>
            System.IO.Path.GetFileName(exe ?? "").ToLowerInvariant() is "javaw.exe" or "java.exe" or "pythonw.exe" or "python.exe";

        /// <summary>Eintrag für eine geöffnete App, die nicht angeheftet ist.</summary>
        public static PinnedApp FromWindow(AppWindow w)
        {
            if (w.Aumid.Contains('!'))
            {
                string path = "shell:AppsFolder\\" + w.Aumid;
                var store = ToApp(new PinnedItem { Name = Native.GetShellName(path) ?? w.Title, Path = path });
                return store.Icon != null ? store : new PinnedApp { Item = store.Item, Icon = WindowTracker.WindowIcon(w.Hwnd) };
            }
            string exe = StableExe(w.MainExe);
            if (exe.Length == 0 || IsHostProgram(exe))
                return new PinnedApp { Item = new PinnedItem { Name = w.Title }, Icon = WindowTracker.WindowIcon(w.Hwnd) ?? (exe.Length > 0 ? Native.GetShellIcon(exe, 64) : null) };
            string name = System.IO.Path.GetFileNameWithoutExtension(exe);
            try { if (FileVersionInfo.GetVersionInfo(exe).FileDescription is { } d && !string.IsNullOrWhiteSpace(d)) name = d.Trim(); }
            catch { }
            var icon = Native.GetShellIcon(exe, 64) ?? WindowTracker.WindowIcon(w.Hwnd);
            return new PinnedApp { Item = new PinnedItem { Name = name, Path = exe }, TargetExe = exe, Icon = icon };
        }

        /// <summary>
        /// Discord, Slack usw. liegen in einem Ordner mit Versionsnummer, der sich mit jedem Update ändert.
        /// Eine Ebene höher liegt ein fester Starter mit demselben Namen: den nehmen, damit Angeheftetes weiter geht.
        /// </summary>
        private static string StableExe(string exe)
        {
            string? dir = System.IO.Path.GetDirectoryName(exe);
            if (dir == null || !System.IO.Path.GetFileName(dir).StartsWith("app-", StringComparison.OrdinalIgnoreCase)) return exe;
            string starter = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dir) ?? dir, System.IO.Path.GetFileName(exe));
            return File.Exists(starter) ? starter : exe;
        }

        /// <summary>
        /// Übernimmt die Programme aus der normalen Windows-Taskleiste, in derselben Reihenfolge,
        /// auch Store-Apps (WhatsApp, Xbox usw.). Es wird dort nur gelesen, nie etwas verändert.
        /// </summary>
        public static List<PinnedItem> ImportFromWindowsTaskbar()
        {
            var items = new List<PinnedItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string name, string path)
            {
                if (seen.Add(path)) items.Add(new PinnedItem { Name = name, Path = path });
            }

            // Angeheftete Verknüpfungen (normale Programme)
            var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Directory.Exists(PinnedFolder))
                    foreach (var lnk in Directory.GetFiles(PinnedFolder, "*.lnk").OrderBy(File.GetCreationTime))
                        links[System.IO.Path.GetFileName(lnk)] = lnk;
            }
            catch (Exception ex) { App.Log("Taskleiste lesen: " + ex.Message); }

            // Reihenfolge und Store-Apps stehen in der Registry unter "Taskband\Favorites"
            Dictionary<string, string>? storeNames = null;
            foreach (var token in ReadTaskbandTokens())
            {
                if (token.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    if (links.TryGetValue(System.IO.Path.GetFileName(token), out var lnk))
                        Add(System.IO.Path.GetFileNameWithoutExtension(lnk), lnk);
                }
                else
                {
                    storeNames ??= ListAllApps().Where(a => a.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                        .GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
                    string path = "shell:AppsFolder\\" + token;
                    // Nur Apps übernehmen, die wirklich installiert sind
                    if (storeNames.TryGetValue(path, out var name)) Add(name, path);
                }
            }

            // Verknüpfungen, die in der Registry nicht gefunden wurden, hinten anhängen
            foreach (var lnk in links.Values) Add(System.IO.Path.GetFileNameWithoutExtension(lnk), lnk);

            // Datei-Explorer, falls er fehlt
            bool hasExplorer = items.Any(i =>
            {
                string? t = i.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ResolveShortcut(i.Path) : i.Path;
                return t != null && System.IO.Path.GetFileName(t).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
            });
            if (!hasExplorer)
            {
                string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                items.Insert(0, new PinnedItem { Name = "Datei-Explorer", Path = explorer });
            }
            return items;
        }

        private static readonly System.Text.RegularExpressions.Regex AumidPattern =
            new(@"[A-Za-z0-9][A-Za-z0-9.\-]*_[a-z0-9]{13}![A-Za-z0-9._\-]+", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Liest der Reihe nach Verknüpfungsnamen und Store-App-Kennungen aus dem Taskleisten-Speicher.</summary>
        private static List<string> ReadTaskbandTokens()
        {
            var tokens = new List<string>();
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
                if (key?.GetValue("Favorites") is not byte[] blob) return tokens;

                // Lesbare Texte (UTF-16) aus den Daten ziehen, in ihrer Reihenfolge
                var sb = new StringBuilder();
                void Flush()
                {
                    if (sb.Length >= 4)
                    {
                        string text = sb.ToString();
                        foreach (System.Text.RegularExpressions.Match m in AumidPattern.Matches(text)) tokens.Add(m.Value);
                        if (text.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) tokens.Add(text);
                    }
                    sb.Clear();
                }
                for (int i = 0; i + 1 < blob.Length; i += 2)
                {
                    char c = (char)(blob[i] | (blob[i + 1] << 8));
                    if (c >= 0x20 && c < 0xD800 && !char.IsControl(c)) sb.Append(c);
                    else Flush();
                }
                Flush();
                // Gleiches nochmal um ein Byte versetzt, falls Texte an ungeraden Stellen beginnen
                for (int i = 1; i + 1 < blob.Length; i += 2)
                {
                    char c = (char)(blob[i] | (blob[i + 1] << 8));
                    if (c >= 0x20 && c < 0xD800 && !char.IsControl(c)) sb.Append(c);
                    else Flush();
                }
                Flush();
            }
            catch (Exception ex) { App.Log("Taskband lesen: " + ex.Message); }
            return tokens;
        }

        /// <summary>Alle Apps auf dem PC, wie im Startmenü unter „Alle Apps“ (auch Store-Apps).</summary>
        public static List<PinnedItem> ListAllApps()
        {
            var result = new List<PinnedItem>();
            try
            {
                Type? shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return result;
                dynamic shell = Activator.CreateInstance(shellType)!;
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                foreach (dynamic it in folder.Items())
                {
                    string name = it.Name;
                    string path = it.Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                    // Store-Apps haben eine App-Kennung statt eines Dateipfads
                    bool isFile = path.Contains(":\\") || path.StartsWith("\\\\");
                    result.Add(new PinnedItem { Name = name, Path = isFile ? path : "shell:AppsFolder\\" + path });
                }
                Marshal.FinalReleaseComObject(shell);
            }
            catch (Exception ex) { App.Log("App-Liste: " + ex.Message); }
            return result
                .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ---------- Ziel einer Verknüpfung lesen ----------
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class CShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr pfd, uint flags);
            // Ungenutzt (GetIDList bis SetWorkingDirectory), aber die Reihenfolge muss stimmen
            void Unused1(); void Unused2(); void Unused3(); void Unused4(); void Unused5(); void Unused6();
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        }

        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiGetShortcutTarget(string lnk, StringBuilder product, StringBuilder feature, StringBuilder component);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern int MsiGetComponentPath(string product, string component, StringBuilder path, ref int len);

        /// <summary>Verknüpfungen vom Windows Installer zeigen nur auf eine Symboldatei: das echte Programm dort erfragen.</summary>
        private static string? InstallerTarget(string lnk)
        {
            var product = new StringBuilder(39); var feature = new StringBuilder(39); var component = new StringBuilder(39);
            if (MsiGetShortcutTarget(lnk, product, feature, component) != 0) return null;
            var path = new StringBuilder(1024);
            int len = path.Capacity;
            return MsiGetComponentPath(product.ToString(), component.ToString(), path, ref len) == 3 /* INSTALLSTATE_LOCAL */ ? path.ToString() : null;
        }

        private static readonly System.Text.RegularExpressions.Regex SquirrelPattern =
            new(@"--processStart[ =]+""?([^""\\/:]+?\.exe)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string? ResolveShortcut(string lnk)
        {
            try
            {
                var link = new CShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string path = sb.ToString();
                // Discord & Co.: Die Verknüpfung startet „Update.exe --processStart Discord.exe“, gemeint ist Discord.exe
                if (System.IO.Path.GetFileName(path).Equals("Update.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var args = new StringBuilder(1024);
                    ((IShellLinkW)link).GetArguments(args, args.Capacity);
                    var app = SquirrelPattern.Match(args.ToString());
                    if (app.Success) path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? "", app.Groups[1].Value);
                }
                Marshal.FinalReleaseComObject(link);
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) path = InstallerTarget(lnk) ?? path;
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch { return null; }
        }
    }
}
