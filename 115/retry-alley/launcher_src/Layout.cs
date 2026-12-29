using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Automation;
namespace Arad;

public partial class Shell
{
    static Brush B(string k) => (Brush)Application.Current.FindResource(k);
    static Style S(string k) => (Style)Application.Current.FindResource(k);
    static TextBlock T(string s, double size = 14, string tone = "Ink", bool bold = false) => new() { Text = s, FontSize = size, Foreground = B(tone), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    new static TextBlock Icon(string code, double size = 16, string tone = "Gold")
    {
        var t = T(code, size, tone);
        t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        return t;
    }
    static TView Pad<TView>(TView item, double l = 0, double t = 0, double r = 0, double b = 0) where TView : FrameworkElement
    {
        item.Margin = new(l, t, r, b);
        return item;
    }
    static StackPanel Stack(params UIElement[] items)
    {
        var p = new StackPanel();
        foreach (var c in items)
            p.Children.Add(c);
        return p;
    }
    static StackPanel Row(params UIElement[] items)
    {
        var p = Stack(items);
        p.Orientation = Orientation.Horizontal;
        return p;
    }
    static WrapPanel Flow(params FrameworkElement[] items)
    {
        var p = new WrapPanel();
        foreach (var item in items)
        {
            item.VerticalAlignment = VerticalAlignment.Bottom;
            p.Children.Add(Pad(item, 0, 0, 10, 10));
        }
        return p;
    }
    static Border Box(UIElement content, double pad = 18, string tone = "Panel", double radius = 12) => new() { Background = B(tone), BorderBrush = B("Edge"), BorderThickness = new(1), CornerRadius = new(radius), Padding = new(pad), Child = content };
    static Border Card(string title, params UIElement[] items)
    {
        var p = Stack(Pad(T(title, 16, "Ink", true), 0, 0, 0, 14));
        foreach (var c in items)
            p.Children.Add(c);
        return Pad(Box(p), 0, 0, 0, 14);
    }
    static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
    static Grid Split(UIElement first, UIElement second, double w, bool right = false)
    {
        var g = new Grid();
        var star = new GridLength(1, GridUnitType.Star);
        g.ColumnDefinitions.Add(new()
        {
            Width = right ? star : new GridLength(w)
        });
        g.ColumnDefinitions.Add(new()
        {
            Width = right ? new GridLength(w) : star
        });
        g.Children.Add(first);
        g.Children.Add(second);
        Grid.SetColumn(second, 1);
        return g;
    }
    new static DockPanel Top(UIElement header, UIElement body)
    {
        var d = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        d.Children.Add(header);
        d.Children.Add(body);
        return d;
    }
    static TextBox Input(object? v = null, double width = 135) => new() { Text = v?.ToString() ?? "", Height = 36, Width = width };
    static CheckBox Check(string text, bool on = false) => new() { Content = text, IsChecked = on };
    static FrameworkElement Field(string label, FrameworkElement control)
    {
        AutomationProperties.SetName(control, label);
        return Stack(Pad(T(label, 13, "Muted"), 0, 0, 0, 6), control);
    }
    static Button ButtonCore(object label, string style = "")
    {
        var b = new Button { Content = label };
        if (style != "")
            b.Style = S(style);
        return b;
    }
    Button Btn(object label, Action click, string style = "") => Go(label, () => { click(); return Task.CompletedTask; }, style);
    Button Go(object label, Func<Task> click, string style = "")
    {
        var b = ButtonCore(label, style);
        b.Click += async (_, _) => await Run(click);
        return b;
    }
    Button Glyph(string icon, string title, Action handler)
    {
        var b = Btn(Icon(icon, 15, "Ink"), handler, "Quiet");
        b.Padding = new(12, 5, 12, 5);
        b.ToolTip = title;
        AutomationProperties.SetName(b, title);
        return b;
    }
    static Button ActionButton(Button button)
    {
        button.Height = 48;
        button.FontSize = 16;
        return button;
    }
    static ComboBox Combo(double width, params string[] pairs)
    {
        var c = new ComboBox { Width = width, SelectedValuePath = "Key", DisplayMemberPath = "Label" };
        SetOptions(c, pairs.Select(p => p.Split('|', 2)).Select(p => new Opt(p[0], p[^1])));
        return c;
    }
    record Opt(string Key, string Label, J? Data = null)
    {
        public override string ToString() => Label;
    }
    static void SetOptions(ComboBox c, IEnumerable<Opt> opts, string? selected = null)
    {
        c.ItemsSource = opts.ToArray();
        if (selected != null)
            c.SelectedValue = selected;
        if (c.SelectedIndex < 0 && c.Items.Count > 0)
            c.SelectedIndex = 0;
    }
    static string Key(ComboBox c) => (c.SelectedItem as Opt)?.Key ?? "";
    static J Pick(ComboBox c) => (c.SelectedItem as Opt)?.Data ?? throw new InvalidOperationException("请先在列表中选择一项。");
    static long Num(object? v, long min = 0, long max = uint.MaxValue)
    {
        var raw = v switch
        {
            TextBox t => t.Text,
            ComboBox c => Key(c),
            _ => v?.ToString()
        };
        if (!long.TryParse(raw, out var result) || result < min || result > max)
        {
            if (v is Control field)
                field.Focus();
            throw new InvalidOperationException($"请填写 {min:N0} 至 {max:N0} 之间的整数。");
        }
        return result;
    }
    bool busy;
    async Task Run(Func<Task> task)
    {
        if (busy || lifetime.IsCancellationRequested)
            return;
        busy = true;
        var shield = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Wait };
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        delay.Tick += (_, _) => { delay.Stop(); if (busy) Loading.Visibility = Visibility.Visible; };
        delay.Start();
        Stage.Children.Add(shield);
        System.Windows.Controls.Panel.SetZIndex(shield, 100);
        var popup = Layer.Children.OfType<FrameworkElement>().FirstOrDefault();
        try
        {
            if (popup != null)
                popup.IsHitTestVisible = false;
            await task();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { Status(ex is TaskCanceledException ? "连接超时，请先刷新再重试。" : ex.Message, true); }
        finally { delay.Stop(); Loading.Visibility = Visibility.Collapsed; Stage.Children.Remove(shield); if (popup != null) popup.IsHitTestVisible = true; busy = false; }
    }
    void Status(string text, bool error = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => Status(text, error));
            return;
        }
        StatusText.Text = text;
        StatusText.ToolTip = text;
        StatusText.Foreground = B(error ? "Danger" : "Muted");
    }
    void Dismiss()
    {
        Stage.IsEnabled = true;
        Layer.Children.Clear();
        Layer.Visibility = Visibility.Collapsed;
        Keyboard.ClearFocus();
    }
    void Modal(string title, UIElement body, double width = 500)
    {
        Dismiss();
        var close = Glyph("\uE8BB", "关闭", Dismiss);
        var pane = Box(Top(Pad(Split(T(title, 21, "Ink", true), close, 44, true), 0, 0, 0, 15), Scroll(body)), 24);
        pane.Width = Math.Min(width, Math.Max(360, ActualWidth - 60));
        pane.MaxHeight = Math.Max(300, ActualHeight - 154);
        pane.VerticalAlignment = VerticalAlignment.Center;
        pane.HorizontalAlignment = HorizontalAlignment.Center;
        KeyboardNavigation.SetTabNavigation(pane, KeyboardNavigationMode.Cycle);
        Layer.Children.Add(pane);
        Layer.Visibility = Visibility.Visible;
        Stage.IsEnabled = false;
        close.Focus();
    }
    bool Confirm(string title, string text)
    {
        var dialog = new Window { Owner = this, Width = 458, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B("Panel"), Foreground = B("Ink"), FontFamily = FontFamily, FontSize = 14, Title = title };
        var yes = ButtonCore("确认操作", "Primary");
        var no = ButtonCore("取消");
        no.IsCancel = true;
        no.Loaded += (_, _) => no.Focus();
        yes.Click += (_, _) => dialog.DialogResult = true;
        var actions = Row(no, Pad(yes, 10));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = Box(Stack(T(title, 19, "Gold", true), Pad(T(text, 15), 0, 16, 0, 24), actions), 24, "Panel", 0);
        return dialog.ShowDialog() == true;
    }
}
