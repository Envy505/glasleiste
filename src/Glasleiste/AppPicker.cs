using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Glasleiste
{
    /// <summary>Fenster mit allen Apps zum Auswählen (auch Store-Apps wie WhatsApp oder Xbox).</summary>
    public sealed class AppPicker : Window
    {
        private readonly List<PinnedItem> _all;
        private readonly ListBox _list = new();
        private readonly TextBox _search = new();
        private readonly Dictionary<string, Image> _icons = new();
        public PinnedItem? Chosen { get; private set; }

        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x99, 0xA3, 0xB5));

        public AppPicker()
        {
            Title = "Programm hinzufügen";
            Width = 420; Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            Background = new SolidColorBrush(Color.FromRgb(0x14, 0x18, 0x22));
            Foreground = Ink;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");

            _all = PinnedApps.ListAllApps();

            var root = new DockPanel { Margin = new Thickness(14) };

            var hint = new TextBlock { Text = "Tippe den Namen, dann doppelklicken oder Enter.", Foreground = Muted, FontSize = 12.5, Margin = new Thickness(2, 0, 0, 8) };
            DockPanel.SetDock(hint, Dock.Top);
            root.Children.Add(hint);

            _search.FontSize = 15;
            _search.Padding = new Thickness(8, 6, 8, 6);
            _search.Margin = new Thickness(0, 0, 0, 10);
            _search.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x32));
            _search.Foreground = Ink;
            _search.CaretBrush = Ink;
            _search.BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x3C, 0x50));
            _search.TextChanged += (_, _) => Fill();
            _search.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Down && _list.Items.Count > 0) { _list.SelectedIndex = 0; ((ListBoxItem)_list.ItemContainerGenerator.ContainerFromIndex(0))?.Focus(); }
                if (e.Key == Key.Enter) Pick();
            };
            DockPanel.SetDock(_search, Dock.Top);
            root.Children.Add(_search);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var cancel = new Button { Content = "Abbrechen", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var add = new Button { Content = "Hinzufügen", Padding = new Thickness(14, 6, 14, 6), IsDefault = true };
            add.Click += (_, _) => Pick();
            buttons.Children.Add(cancel);
            buttons.Children.Add(add);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            _list.Background = Brushes.Transparent;
            _list.BorderThickness = new Thickness(0);
            _list.Foreground = Ink;
            _list.MouseDoubleClick += (_, _) => Pick();
            _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Pick(); };
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetIsVirtualizing(_list, true);
            root.Children.Add(_list);

            Content = root;
            Loaded += (_, _) => { _search.Focus(); Fill(); };
        }

        private void Fill()
        {
            string q = _search.Text.Trim();
            _list.Items.Clear();
            foreach (var item in _all.Where(i => q.Length == 0 || i.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            {
                if (!_icons.TryGetValue(item.Path, out var img))
                {
                    img = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) };
                    _icons[item.Path] = img;
                    var path = item.Path;
                    // Symbole nach und nach laden, damit das Fenster sofort da ist
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => img.Source = Native.GetShellIcon(path, 32)));
                }
                if (img.Parent is Panel old) old.Children.Remove(img);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 2, 3) };
                row.Children.Add(img);
                row.Children.Add(new TextBlock { Text = item.Name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink });
                _list.Items.Add(new ListBoxItem { Content = row, Tag = item });
            }
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        }

        private void Pick()
        {
            if (_list.SelectedItem is ListBoxItem { Tag: PinnedItem item })
            {
                Chosen = item;
                DialogResult = true;
            }
        }
    }
}
