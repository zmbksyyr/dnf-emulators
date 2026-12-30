using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Markup;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Pipes;
using System.Security.Cryptography;
using P = System.IO.Path;
using Path = System.Windows.Shapes.Path;
using Brush = System.Windows.Media.Brush;
partial class Glass : Window
{
    const string navy = "#182C54", muted = "#506586", blue = "#2359DF";
    static Brush B(string s) => (Brush)new BrushConverter().ConvertFromString(s);
    static LinearGradientBrush Fade(string from, string to, double angle = 70) => new((Color)ColorConverter.ConvertFromString(from), (Color)ColorConverter.ConvertFromString(to), angle);
    static T Put<T>(Panel p, T v) where T : UIElement { p.Children.Add(v); return v; }
    static StackPanel Stack(Panel p, bool horizontal = false) => Put(p, new StackPanel { Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical });
    static TextBlock T(Panel p, string text, double size = 14, string color = navy, bool bold = false, int bottom = 0)
    {
        var t = new TextBlock { Text = text, Foreground = B(color), FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, bottom), TextTrimming = TextTrimming.CharacterEllipsis };
        return Put(p, t);
    }
    static Grid Columns(Panel p, params double[] widths)
    {
        var g = Put(p, new Grid()); foreach (var w in widths) g.ColumnDefinitions.Add(new() { Width = new GridLength(w, GridUnitType.Star) }); return g;
    }
    static T Col<T>(T control, int i) where T : UIElement { Grid.SetColumn(control, i); return control; }
    static StackPanel Card(Panel parent, int col = 0, int pad = 22, int right = 0)
    {
        var child = new StackPanel();
        var box = new Border { CornerRadius = new CornerRadius(23), Padding = new Thickness(pad), Margin = new Thickness(0, 0, right, 16), Child = child, Background = Fade("#DBFFFFFF", "#70EFF6FF"), BorderBrush = Fade("#FFFFFFFF", "#A2FFFFFF"), BorderThickness = new Thickness(1.3), Effect = new DropShadowEffect { Color = Color.FromRgb(53, 80, 150), BlurRadius = 24, ShadowDepth = 5, Opacity = .10 } };
        Col(Put(parent, box), col); return child;
    }
    static ControlTemplate btnStyle = (ControlTemplate)XamlReader.Parse("""
 <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
 <Border x:Name="box" CornerRadius="13" Background="{TemplateBinding Background}" BorderBrush="#A0FFFFFF" BorderThickness="1" Padding="{TemplateBinding Padding}"><ContentPresenter VerticalAlignment="Center" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"/></Border>
 <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="#6898EE"/><Setter TargetName="box" Property="Opacity" Value=".82"/></Trigger>
 <Trigger Property="IsPressed" Value="True"><Setter TargetName="box" Property="Opacity" Value=".6"/></Trigger>
 <Trigger Property="IsEnabled" Value="False"><Setter TargetName="box" Property="Opacity" Value=".42"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
 """);
    static Button Btn(Panel p, string label, Func<Task> action, bool primary = false)
    {
        var b = Put(p, new Button { Content = label, VerticalAlignment = VerticalAlignment.Center, Template = btnStyle, Background = primary ? Fade("#478AFF", "#2249CD") : B("#BFFFFFFF"), Foreground = B(primary ? "White" : navy), FontSize = 14, FontWeight = FontWeights.Medium, Cursor = Cursors.Hand, Padding = new Thickness(16, 9, 16, 9), Margin = new Thickness(0, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Center });
        b.Click += async (_, _) => { b.IsEnabled = false; try { await action(); } catch (Exception e) { MessageBox.Show(e.GetBaseException().Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Information); } finally { b.IsEnabled = true; } };
        return b;
    }
    static Button Act(Panel p, string label, Action action, bool primary = false) => Btn(p, label, () => { action(); return Task.CompletedTask; }, primary);
    static TextBox Input(Panel p, string label, string value = "", int width = 154)
    {
        var v = Stack(p); v.Margin = new Thickness(0, 0, 12, 13); T(v, label, 13, muted, false, 6);
        return Put(v, new TextBox { Text = value, FontSize = 15, Padding = new Thickness(9, 7, 9, 7), Width = width, HorizontalAlignment = HorizontalAlignment.Left, Background = B("#CBFFFFFF"), BorderBrush = B("#B5CBEE") });
    }
    static ComboBox Pick(Panel p, string label, int width, params string[] data)
    {
        var v = Stack(p); v.Margin = new Thickness(0, 0, 12, 13); T(v, label, 13, muted, false, 6);
        var c = Put(v, new ComboBox { FontSize = 14, Padding = new Thickness(9, 7, 9, 7), Width = width, HorizontalAlignment = HorizontalAlignment.Left });
        foreach (var t in data) c.Items.Add(t); if (data.Length > 0) c.SelectedIndex = 0; return c;
    }
    static void Head(Panel p, string name, string hint) { T(p, name, 19, navy, true, 6); T(p, hint, 13, muted, false, 16); }
    static bool Yes(string msg) => MessageBox.Show(msg, "确认操作", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    static void Info(string msg) => MessageBox.Show(msg, "服务端管理器");
    static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    static string Root;
    static string FileAt(string path) => P.GetFullPath(path, Root);
    static readonly string[] names = { "运行概览", "角色管理", "活动管理", "拍卖行", "副本次数", "假人管理", "运行日志", "服务设置" };
    static readonly string[] icons = { "\uE80F", "\uE716", "\uE787", "\uE7BF", "\uE9D9", "\uE902", "\uE8A5", "\uE713" };
    readonly Button[] nav = new Button[names.Length];
    StackPanel body; TextBlock title, clock, badge; ScrollViewer scroll;
    int page; bool working;
    static Grid Art()
    {
        var g = new Grid { IsHitTestVisible = false, ClipToBounds = true };
        var canvas = new Canvas { Width = 1200, Height = 800, Background = Fade("#D4ECFF", "#DBDBFD", 37) };
        Put(g, new Viewbox { Child = canvas, Stretch = Stretch.Fill });
        void glow(double x, double y, double w, string col)
        {
            var c = (Color)ColorConverter.ConvertFromString(col);
            var e = Put(canvas, new Ellipse { Width = w, Height = w, Fill = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B)) }); Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
        }
        glow(-180, -290, 780, "#9CBFFF"); glow(440, -390, 980, "#FFF6EA"); glow(870, 160, 750, "#B3ACFF");
        void ribbon(string data, string a, string b, int thickness = 2)
        {
            var shape = Put(canvas, new Path { Data = Geometry.Parse(data), Fill = Fade(a, b, 90), Stroke = Fade("#CEFFFFFF", "#18FFFFFF"), StrokeThickness = thickness });
        }
        ribbon("M-30,380 C340,50 470,910 1230,25 L1240,900 L-30,900Z", "#715AA3FD", "#2596D4FF");
        ribbon("M-40,450 C410,20 690,810 1240,140 L1240,900 L-40,900Z", "#7FFFFFFF", "#13959EF2");
        ribbon("M-10,760 C340,780 730,60 1240,515 L1240,900 L-10,900Z", "#68FAF5FF", "#115965CD");
        glow(30, 365, 660, "#8699F7FF");
        glow(610, -20, 550, "#BA9AB6FF"); glow(934, -60, 440, "#AEB5ABFF");
        ribbon("M420,355 C755,448 876,-200 1240,246 C867,-140 770,494 420,355Z", "#EF7ED6FF", "#744559F5", 3);
        ribbon("M460,366 C778,451 878,-175 1240,265 C922,-123 775,474 460,366Z", "#EAFFFFFF", "#892E75FC", 1);
        ribbon("M-50,615 C351,965 639,277 1230,492 C582,295 405,1015 -50,615Z", "#B28FF9FF", "#934E74FF", 3);
        return g;
    }
    Glass()
    {
        StyleGlass(); Title = "阿拉德 · 服务端管理"; Width = 1140; Height = 795; MinWidth = 990; MinHeight = 650; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Microsoft YaHei UI"); Foreground = B(navy); UseLayoutRounding = true;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(16) });
        var root = new Grid(); Content = root; Put(root, Art());
        var shell = Put(root, new Grid { Margin = new Thickness(18) });
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(198) }); shell.ColumnDefinitions.Add(new ColumnDefinition());
        var side = new DockPanel { Margin = new Thickness(14, 24, 14, 18) };
        Put(shell, new Border { Background = Fade("#BBFFFFFF", "#7BEBF6FF"), BorderBrush = B("#E8FFFFFF"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(25), Child = side });
        var logo = Stack(side, true); DockPanel.SetDock(logo, Dock.Top); logo.Margin = new Thickness(10, 0, 0, 34);
        var mark = Put(logo, new Grid { Width = 42, Height = 42, Margin = new Thickness(0, 0, 10, 0) });
        Put(mark, new Border { CornerRadius = new CornerRadius(14), Background = Fade("#60C2FF", "#3F46DD") });
        Put(mark, new Path { Data = Geometry.Parse("M8,30 L20,7 33,30 26,30 20,18 14,30Z M17,30 L20,24 23,30Z"), Fill = Brushes.White });
        var brand = Stack(logo); T(brand, "阿拉德", 19, navy, true); T(brand, "DNF  /  100 CN", 11, muted, true);
        var foot = Stack(side); DockPanel.SetDock(foot, Dock.Bottom); foot.Margin = new Thickness(10);
        badge = T(foot, "正在连接", 14, muted, true, 6); T(foot, "FreshRoot   ·   V34", 12, muted);
        var menu = Stack(side);
        for (int i = 0; i < names.Length; i++)
        {
            int index = i; var b = nav[i] = Act(menu, "", () => ShowPage(index)); b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 0, 0, 5); b.Padding = new Thickness(15, 11, 8, 11);
            var line = new StackPanel { Orientation = Orientation.Horizontal }; b.Content = line;
            var icon = T(line, icons[i], 17); icon.FontFamily = new FontFamily("Segoe MDL2 Assets"); icon.Margin = new Thickness(0, 0, 13, 0); var label = T(line, names[i], 15); label.ClearValue(ForegroundProperty); icon.ClearValue(ForegroundProperty);
        }
        var main = Col(Put(shell, new DockPanel { Margin = new Thickness(22, 0, 0, 0) }), 1);
        var top = Put(main, new DockPanel { Height = 72, Background = Brushes.Transparent, Margin = new Thickness(5, 0, 2, 4) }); DockPanel.SetDock(top, Dock.Top);
        top.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Maximize(); else if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        var buttons = Stack(top, true); DockPanel.SetDock(buttons, Dock.Right); buttons.VerticalAlignment = VerticalAlignment.Center;
        clock = T(buttons, "", 13, muted); clock.Margin = new Thickness(0, 0, 24, 0);
        foreach (var pair in new (string, Action)[] { ("\uE921", () => WindowState = WindowState.Minimized), ("\uE922", Maximize), ("\uE8BB", Close) })
        {
            var b = Act(buttons, pair.Item1, pair.Item2); b.FontFamily = new FontFamily("Segoe MDL2 Assets"); b.FontSize = 11; b.Padding = new Thickness(11); b.Margin = new Thickness(3, 0, 0, 0);
        }
        title = T(top, "", 26, navy, true);
        body = new StackPanel { Margin = new Thickness(5, 0, 5, 0) };
        scroll = Put(main, new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        tick.Tick += async (_, _) => await Refresh(); Closed += (_, _) => tick.Stop();
        Loaded += async (_, _) => { ShowPage(0); await Refresh(); tick.Start(); };
    }
    void Maximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void ShowPage(int i)
    {
        if (robotSaving) return;
        robotRefresh = null;
        page = i; title.Text = names[i]; body.Children.Clear(); scroll.ScrollToTop();
        for (int k = 0; k < nav.Length; k++) { nav[k].Background = k == i ? Fade("#4889FF", "#3454DB") : B("#12FFFFFF"); nav[k].Foreground = B(k == i ? "White" : muted); }
        switch (i) { case 0: Home(); break; case 1: Players(); break; case 2: Events(); break; case 3: Auction(); break; case 4: Counts(); break; case 5: Robots(); break; case 6: Logs(); break; case 7: Settings(); break; }
    }
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(P.Combine(dir.FullName, "src", "FreshRoot", "FreshRoot.csproj"))) dir = dir.Parent;
            Root = dir?.FullName ?? throw new Exception("请放在服务端根目录内运行。");
            var w = new Glass();
            app.Run(w);
        }
        catch (Exception e) { File.WriteAllText(P.Combine(AppContext.BaseDirectory, "manager-error.log"), e.ToString()); Info(e.Message); }
    }
}
