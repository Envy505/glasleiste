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

        /// <summary>Übernimmt die Programme, die in der normalen Windows-Taskleiste angeheftet sind.</summary>
        public static List<PinnedItem> ImportFromWindowsTaskbar()
        {
            var items = new List<PinnedItem>();
            string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            items.Add(new PinnedItem { Name = "Datei-Explorer", Path = explorer });
            try
            {
                if (Directory.Exists(PinnedFolder))
                {
                    foreach (var lnk in Directory.GetFiles(PinnedFolder, "*.lnk").OrderBy(File.GetCreationTime))
                    {
                        string? target = ResolveShortcut(lnk);
                        if (target != null && System.IO.Path.GetFileName(target).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                        items.Add(new PinnedItem { Name = System.IO.Path.GetFileNameWithoutExtension(lnk), Path = lnk });
                    }
                }
            }
            catch (Exception ex) { App.Log("Taskleiste übernehmen: " + ex.Message); }
            return items;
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
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        }

        private static string? ResolveShortcut(string lnk)
        {
            try
            {
                var link = new CShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                ((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                Marshal.FinalReleaseComObject(link);
                string path = sb.ToString();
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch { return null; }
        }
    }
}
