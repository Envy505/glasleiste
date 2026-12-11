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
            if (!first) { Shutdown(); return; }

            DispatcherUnhandledException += (_, ev) =>
            {
                Log("Fehler: " + ev.Exception);
                ev.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, ev) => { Log("Absturz: " + ev.ExceptionObject); RestoreTaskbar(); };
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreTaskbar();

            Settings = Settings.Load();
            _taskbarWasAutoHide = Native.GetTaskbarAutoHide();
            ApplyTaskbarSetting();

            _main = new MainWindow();
            _main.Show();

            CreateTray();
        }

        public void ApplyTaskbarSetting()
        {
            if (Settings.HideWindowsTaskbar && !_taskbarWasAutoHide)
            {
                Native.SetTaskbarAutoHide(true);
                _taskbarChanged = true;
            }
            else if (!Settings.HideWindowsTaskbar) RestoreTaskbar();
        }

        private void RestoreTaskbar()
        {
            if (!_taskbarChanged) return;
            Native.SetTaskbarAutoHide(_taskbarWasAutoHide);
            _taskbarChanged = false;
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
            var hide = new Forms.ToolStripMenuItem("Windows-Taskleiste ausblenden") { Checked = Settings.HideWindowsTaskbar, CheckOnClick = true };
            hide.CheckedChanged += (_, _) => { Settings.HideWindowsTaskbar = hide.Checked; Settings.Save(); ApplyTaskbarSetting(); };
            var mag = new Forms.ToolStripMenuItem("Symbole beim Drüberfahren vergrößern") { Checked = Settings.Magnify, CheckOnClick = true };
            mag.CheckedChanged += (_, _) => { Settings.Magnify = mag.Checked; Settings.Save(); };
            var autostart = new Forms.ToolStripMenuItem("Mit Windows starten") { Checked = Autostart.IsEnabled, CheckOnClick = true };
            autostart.CheckedChanged += (_, _) => Autostart.Set(autostart.Checked);
            var reload = new Forms.ToolStripMenuItem("Programme neu laden");
            reload.Click += (_, _) => _main?.ReloadApps();
            var quit = new Forms.ToolStripMenuItem("Beenden");
            quit.Click += (_, _) => Quit();

            _tray.ContextMenuStrip.Items.AddRange(new Forms.ToolStripItem[] { hide, mag, autostart, reload, new Forms.ToolStripSeparator(), quit });
        }

        public void Quit()
        {
            RestoreTaskbar();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            Shutdown();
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
