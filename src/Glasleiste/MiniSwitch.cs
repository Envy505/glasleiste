using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Glasleiste
{
    /// <summary>
    /// Winziger Punkt unten links auf der Windows-Leiste. Ein Klick holt die Glasleiste zurück.
    /// Nur sichtbar, solange die normale Windows-Leiste aktiv ist.
    /// </summary>
    public sealed class MiniSwitch : Window
    {
        public event Action? Clicked;
        private readonly Ellipse _dot;

        public MiniSwitch()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 22; Height = 22;
            ToolTip = "Zur Glasleiste wechseln";
            Cursor = Cursors.Hand;

            _dot = new Ellipse
            {
                Width = 9, Height = 9,
                Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            // Unsichtbare, etwas größere Klickfläche
            Content = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Children = { _dot } };

            MouseEnter += (_, _) => _dot.Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            MouseLeave += (_, _) => _dot.Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
            MouseLeftButtonUp += (_, _) => Clicked?.Invoke();

            SourceInitialized += (_, _) => Native.MakeToolWindow(new WindowInteropHelper(this).Handle, true);
        }

        public void ShowOnTaskbar()
        {
            // Windows-11-Leiste ist 48 Punkte hoch: Punkt links unten mittig darauf setzen
            Left = 6;
            Top = SystemParameters.PrimaryScreenHeight - 24 - Height / 2;
            Show();
            Topmost = false;
            Topmost = true; // nach vorne holen, über die Windows-Leiste
        }
    }
}
