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
    public sealed class PinnedApp
    {
        public string Name { get; init; } = "";
        public string LaunchPath { get; init; } = "";
        public string? TargetExe { get; init; }
        public BitmapSource? Icon { get; init; }

        public bool IsRunning()
        {
            if (string.IsNullOrEmpty(TargetExe)) return false;
            string proc = Path.GetFileNameWithoutExtension(TargetExe);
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
            try { Process.Start(new ProcessStartInfo(LaunchPath) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("Start fehlgeschlagen: " + LaunchPath + " " + ex.Message); }
        }
    }

    /// <summary>Liest die Programme, die du in der Windows-Taskleiste angeheftet hast.</summary>
    public static class PinnedApps
    {
        public static string PinnedFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

        public static List<PinnedApp> Load()
        {
            var apps = new List<PinnedApp>();
            try
            {
                if (Directory.Exists(PinnedFolder))
                {
                    foreach (var lnk in Directory.GetFiles(PinnedFolder, "*.lnk").OrderBy(File.GetCreationTime))
                    {
                        apps.Add(new PinnedApp
                        {
                            Name = Path.GetFileNameWithoutExtension(lnk),
                            LaunchPath = lnk,
                            TargetExe = ResolveShortcut(lnk),
                            Icon = Native.GetShellIcon(lnk, 64)
                        });
                    }
                }
            }
            catch (Exception ex) { App.Log("Angeheftete Apps: " + ex.Message); }

            // Datei-Explorer immer dabei, falls er nicht angeheftet ist
            if (!apps.Any(a => string.Equals(Path.GetFileName(a.TargetExe), "explorer.exe", StringComparison.OrdinalIgnoreCase)))
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                apps.Insert(0, new PinnedApp
                {
                    Name = "Datei-Explorer",
                    LaunchPath = explorer,
                    TargetExe = null, // explorer.exe läuft immer, daher kein Punkt
                    Icon = Native.GetShellIcon(explorer, 64)
                });
            }
            return apps;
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
