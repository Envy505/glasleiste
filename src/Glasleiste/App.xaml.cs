using System;
using System.IO;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Glasleiste
{
    public partial class App : Application
    {
        public static Settings Settings { get; private set; } = new();

        private Mutex? _single;
        private bool _taskbarWasAutoHide;
        private bool _taskbarChanged;
        private Forms.NotifyIcon? _tray;
        private MainWindow? _main;
        private MiniSwitch? _mini;
        private readonly System.Windows.Threading.DispatcherTimer _guard = new() { Interval = TimeSpan.FromSeconds(1) };
        private bool _ownsMutex;
        private bool _updating;
        private DateTime _retryAfter; // vorher nicht von selbst nach Updates suchen
        private readonly System.Windows.Threading.DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(30) };

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                File.AppendAllText(Path.Combine(Settings.Folder, "log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _single = new Mutex(true, "Glasleiste.EinmaligeInstanz", out bool first);
            if (!first)
            {
                // Nach einem Update wartet die neue Version, bis sich die alte beendet hat
                bool afterUpdate = Array.IndexOf(e.Args, "--nach-update") >= 0;
                try { first = afterUpdate && _single.WaitOne(TimeSpan.FromSeconds(20)); }
                catch (AbandonedMutexException) { first = true; }
                if (!first) { Shutdown(); return; }
            }
            _ownsMutex = true;
            Updater.CleanupAfterUpdate();

            DispatcherUnhandledException += (_, ev) =>
            {
                Log("Fehler: " + ev.Exception);
                ev.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, ev) => { Log("Absturz: " + ev.ExceptionObject); RestoreTaskbar(); };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreTaskbar();

            Settings = Settings.Load();
            _taskbarWasAutoHide = Native.GetTaskbarAutoHide();

            _main = new MainWindow();
            _mini = new MiniSwitch();
            _mini.Clicked += ToggleMode;

            CreateTray();
            ApplyMode();

            // Windows zeigt seine Leiste manchmal von selbst wieder: jede Sekunde nachsehen
            _guard.Tick += (_, _) =>
            {
                if (Settings.Mode == "glas" && !_main.HiddenForFullscreen && Native.IsTaskbarVisible()) Native.SetTaskbarHidden(true);
            };
            _guard.Start();

            // Erste Update-Suche 30 Sekunden nach dem Start, danach alle 30 Minuten.
            // Nicht während eines Spiels oder Films im Vollbild, weil die Leiste nach einem Update neu startet
            _updateTimer.Tick += async (_, _) =>
            {
                _updateTimer.Interval = TimeSpan.FromMinutes(30);
                if (Settings.AutoUpdate && DateTime.Now >= _retryAfter && !_main.AnyFullscreen) await CheckForUpdate(false);
            };
            _updateTimer.Start();
        }

        public async System.Threading.Tasks.Task<string> CheckForUpdate(bool manual)
        {
            if (_updating) return "Suche läuft schon …";
            _updating = true;
            try
            {
                var result = await Updater.CheckAndDownloadAsync();
                // Lässt es sich nicht installieren, erst in 6 Stunden wieder: sonst würde alle 30 Minuten alles neu geladen
                if (result.UpdateFound) _retryAfter = DateTime.Now.AddHours(6);
                if (result.UpdateFound && result.ReadyFile != null)
                {
                    ShowBalloon("Glasleiste wird aktualisiert", $"Version {result.NewVersion} wird installiert. Die Leiste startet gleich neu.");
                    await System.Threading.Tasks.Task.Delay(3000);
                    if (Updater.Apply(result.ReadyFile)) { Quit(); return "Wird aktualisiert …"; }
                    ShowBalloon("Update hat nicht geklappt", "Lade die neue Version selbst bei GitHub herunter.");
                    return "Update hat nicht geklappt.";
                }
                if (manual) ShowBalloon("Glasleiste", result.Message);
                return result.Message;
            }
            finally { _updating = false; }
        }

        private void ShowBalloon(string title, string text)
        {
            if (_tray == null) return;
            _tray.BalloonTipTitle = title;
            _tray.BalloonTipText = text;
            _tray.ShowBalloonTip(4000);
        }

        /// <summary>Zwischen Glasleiste und normaler Windows-Leiste umschalten.</summary>
        public void ToggleMode()
        {
            Settings.Mode = Settings.Mode == "glas" ? "windows" : "glas";
            Settings.Save();
            ApplyMode();
        }

        private void ApplyMode()
        {
            if (Settings.Mode == "glas")
            {
                // Automatisch ausblenden, damit Fenster den ganzen Bildschirm nutzen, und dann ganz verstecken
                if (!_taskbarWasAutoHide) Native.SetTaskbarAutoHide(true);
                Native.SetTaskbarHidden(true);
                _taskbarChanged = true;
                _mini?.Hide();
                _main?.ShowBar();
            }
            else
            {
                RestoreTaskbar();
                _main?.HideBar();
                _mini?.ShowOnTaskbar();
            }
        }

        private void RestoreTaskbar()
        {
            if (!_taskbarChanged) return;
            _taskbarChanged = false;
            Native.SetTaskbarHidden(false);
            Native.SetTaskbarAutoHide(_taskbarWasAutoHide);
        }

        private void CreateTray()
        {
            _tray = new Forms.NotifyIcon
            {
                Text = "Glasleiste",
                Icon = MakeTrayIcon(),
                Visible = true,
                ContextMenuStrip = new Forms.ContextMenuStrip()
            };
            _tray.MouseClick += (_, ev) => { if (ev.Button == Forms.MouseButtons.Left) ToggleMode(); };
            var hide = new Forms.ToolStripMenuItem("Zwischen Glasleiste und Windows-Leiste wechseln");
            hide.Click += (_, _) => ToggleMode();
            var settings = new Forms.ToolStripMenuItem("Einstellungen …");
            settings.Click += (_, _) => _main?.OpenSettings();
            var version = new Forms.ToolStripMenuItem($"Glasleiste {Updater.Current}") { Enabled = false };
            var autoUpdate = new Forms.ToolStripMenuItem("Automatisch aktualisieren") { Checked = Settings.AutoUpdate, CheckOnClick = true };
            autoUpdate.CheckedChanged += (_, _) => { Settings.AutoUpdate = autoUpdate.Checked; Settings.Save(); };
            var checkNow = new Forms.ToolStripMenuItem("Jetzt nach Updates suchen");
            checkNow.Click += async (_, _) => await CheckForUpdate(true);
            var add = new Forms.ToolStripMenuItem("Programm hinzufügen …");
            add.Click += (_, _) => _main?.AddProgram();
            var reload = new Forms.ToolStripMenuItem("Aus Windows-Taskleiste übernehmen");
            reload.Click += (_, _) => _main?.ImportFromWindows();
            var uninstall = new Forms.ToolStripMenuItem("Glasleiste vom PC entfernen …");
            uninstall.Click += (_, _) => Uninstall();
            var quit = new Forms.ToolStripMenuItem("Beenden");
            quit.Click += (_, _) => Quit();

            _tray.ContextMenuStrip.Items.AddRange(new Forms.ToolStripItem[] { version, new Forms.ToolStripSeparator(), add, reload, new Forms.ToolStripSeparator(), hide, settings, new Forms.ToolStripSeparator(), autoUpdate, checkNow, new Forms.ToolStripSeparator(), uninstall, quit });
        }

        public void Quit()
        {
            RestoreTaskbar();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            if (_ownsMutex)
            {
                try { _single?.ReleaseMutex(); } catch { }
                _ownsMutex = false;
            }
            Shutdown();
        }

        /// <summary>
        /// Entfernt alle Spuren: Autostart-Eintrag, Einstellungen, Update-Dateien.
        /// Die Windows-Taskleiste wird wie vorher eingestellt. Nur die .exe selbst musst du danach löschen.
        /// </summary>
        public void Uninstall()
        {
            var answer = MessageBox.Show(
                "Glasleiste wird beendet und alle Einstellungen werden gelöscht.\n\n" +
                "Deine normale Windows-Taskleiste kommt genau so zurück, wie sie vorher war. " +
                "Danach kannst du die Datei Glasleiste.exe einfach löschen.\n\nJetzt entfernen?",
                "Glasleiste entfernen", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;

            try { Autostart.Set(false); } catch (Exception ex) { Log("Autostart entfernen: " + ex.Message); }
            RestoreTaskbar();
            Quit();
            try { if (Directory.Exists(Settings.Folder)) Directory.Delete(Settings.Folder, true); } catch { }
            string? exe = Environment.ProcessPath;
            if (exe != null)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + exe + "\"") { UseShellExecute = true }); }
                catch { }
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            RestoreTaskbar();
            base.OnExit(e);
        }

        private static Drawing.Icon MakeTrayIcon()
        {
            using var bmp = new Drawing.Bitmap(32, 32);
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var path = new Drawing.Drawing2D.GraphicsPath();
                var r = new Drawing.Rectangle(2, 11, 28, 12);
                int d = 10;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                using var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(230, 220, 235, 255));
                g.FillPath(fill, path);
                using var dot = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 124, 240, 180));
                g.FillEllipse(dot, 7, 14, 6, 6);
                g.FillEllipse(dot, 15, 14, 6, 6);
            }
            return Drawing.Icon.FromHandle(bmp.GetHicon());
        }
    }

    internal static class Autostart
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsEnabled
        {
            get
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
                return k?.GetValue("Glasleiste") != null;
            }
        }

        public static void Set(bool on)
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            if (on) k.SetValue("Glasleiste", "\"" + Environment.ProcessPath + "\"");
            else k.DeleteValue("Glasleiste", false);
        }
    }
}
