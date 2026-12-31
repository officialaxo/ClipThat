using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipThat.App.Themes;

/// <summary>A small picture of every theme, in groups.</summary>
internal sealed class ThemePicker : StackPanel
{
    private bool _updating;
    private readonly List<ListBox> _groups = [];
    public event Action? Chosen;

    public ThemePicker()
    {
        foreach (var (kind, name) in new[] { (ThemeKind.Solid, "Solid"), (ThemeKind.Framed, "Framed"), (ThemeKind.Animated, "Animated") })
        {
            var title = new TextBlock { Text = name, FontSize = 13, Margin = new Thickness(0, _groups.Count == 0 ? 2 : 10, 0, 6) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Children.Add(title);
            var list = new ListBox { Template = Bare(), ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel))) };
            AutomationProperties.SetName(list, name);
            foreach (var theme in Theme.All.Where(t => t.Kind == kind))
            {
                var label = new TextBlock { Text = theme.Name, FontSize = 12, Margin = new Thickness(2, 6, 0, 0) };
                var item = new ListBoxItem { Tag = theme, Margin = new Thickness(-1, 0, 5, 4), Padding = new Thickness(4), Style = (Style)Application.Current.Resources["Swatch"], Content = new StackPanel { Children = { new Preview(theme), label } } };
                AutomationProperties.SetName(item, theme.Name);
                list.Items.Add(item);
            }
            list.SelectionChanged += OnChosen;
            _groups.Add(list);
            Children.Add(list);
        }
        Mark();
    }

    // Without its own scrolling, so the wheel moves the settings.
    private static ControlTemplate Bare() => new(typeof(ListBox)) { VisualTree = new FrameworkElementFactory(typeof(ItemsPresenter)) };

    private void OnChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ((ListBox)sender).SelectedItem is not ListBoxItem item) return;
        Theme.Choose((Theme)item.Tag);
        Mark();
        Chosen?.Invoke();
    }

    private void Mark()
    {
        _updating = true;
        foreach (var list in _groups) list.SelectedItem = list.Items.Cast<ListBoxItem>().FirstOrDefault(i => (Theme)i.Tag == Theme.Current);
        _updating = false;
    }

    private sealed class Preview : FrameworkElement
    {
        private readonly Theme _theme;

        public Preview(Theme theme)
        {
            _theme = theme;
            (Width, Height) = (100, 63);
            Clip = new RectangleGeometry(new Rect(0, 0, Width, Height), 6, 6);
        }

        protected override void OnRender(DrawingContext d)
        {
            var area = new Rect(0, 0, Width, Height);
            var light = _theme.Base.R > 200;
            if (_theme.Kind == ThemeKind.Animated)
            {
                d.DrawImage(new BitmapImage(new Uri($"pack://application:,,,/themes/{_theme.Id}.jpg")), area);
                return;
            }
            if (_theme.Kind == ThemeKind.Framed) Decor.Background(d, _theme, area, 0.4);
            else d.DrawRectangle(new SolidColorBrush(_theme.Base), null, area);
            d.DrawRectangle(new SolidColorBrush(Color.FromArgb(light ? (byte)16 : (byte)70, 0, 0, 0)), null, new Rect(0, 0, 25, Height));
            var card = new SolidColorBrush(light ? Colors.White : Theme.Mix(_theme.Base, _theme.Accent, 0.16));
            for (var i = 0; i < 3; i++) d.DrawRoundedRectangle(card, null, new Rect(34, 12 + i * 14, 56, 10), 2.5, 2.5);
            d.DrawRoundedRectangle(new SolidColorBrush(_theme.Accent), null, new Rect(75, 42.5, 12, 5), 2.5, 2.5);
            if (_theme.Kind == ThemeKind.Framed) Decor.Frame(d, _theme, area, 0.45);
        }
    }
}
