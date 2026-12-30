using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MokeGM;

internal sealed class MainForm : Form
{
    public const string AppTitle = "墨客 GM 控制台";
    private readonly ConsoleEndpoint _endpoint;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly TextBox _address = new() { Dock = DockStyle.Fill };
    private bool _closing;
    private readonly CancellationTokenSource _lifetime = new();
    private GmLink? _link;

    public MainForm(ConsoleEndpoint endpoint)
    {
        _endpoint = endpoint;
        Text = AppTitle;
        Size = new Size(1440, 900);
        MinimumSize = new Size(880, 560);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Controls.Add(_web);
        if (endpoint.ShowUrlBar) BuildUrlBar();
        Load += async (_, _) => await InitializeConsoleAsync();
    }

    private void BuildUrlBar()
    {
        var bar = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(6) };
        _address.Text = _endpoint.Home.AbsoluteUri;
        bar.Controls.Add(_address);
        void AddButton(string text, DockStyle dock, Action action)
        {
            var button = new Button { Text = text, Width = 72, Dock = dock };
            button.Click += (_, _) => action();
            bar.Controls.Add(button);
        }
        void Go()
        {
            if (_endpoint.Allows(_address.Text)) _web.CoreWebView2?.Navigate(_address.Text);
            else MessageBox.Show(this, "只能打开当前本地控制台的同源链接。", AppTitle);
        }
        AddButton("打开", DockStyle.Right, Go);
        AddButton("前进", DockStyle.Left, () => { if (_web.CanGoForward) _web.GoForward(); });
        AddButton("后退", DockStyle.Left, () => { if (_web.CanGoBack) _web.GoBack(); });
        AddButton("刷新", DockStyle.Right, () => _web.CoreWebView2?.Reload());
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Go();
        };
        Controls.Add(bar);
    }

    internal void ActivateMainWindow()
    {
        if (IsDisposed || _closing) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
        BringToFront();
    }

    private async Task InitializeConsoleAsync()
    {
        string stage = "管理连接配置";
        try
        {
            _link = GmLink.Create(_endpoint.Home);
            if (_link != null)
            {
                stage = "管理服务器连接";
                Text = AppTitle + " · 正在连接服务器，请在密码窗口完成认证";
                await _link.ConnectAsync(_endpoint.Home, _lifetime.Token);
                if (_closing) return;
                Text = AppTitle;
                _ = MonitorConnectionAsync(_link, _lifetime.Token);
            }
            stage = "WebView2 环境初始化";
            var browser = await CoreWebView2Environment.CreateAsync(null, AppLog.BrowserRoot);
            if (_closing) return;
            stage = "浏览器配置";
            var options = browser.CreateCoreWebView2ControllerOptions();
            // 使用独立的 WebView2 用户目录，保留服务端签发的设备会话和外观偏好。
            options.IsInPrivateModeEnabled = false;
            stage = "浏览器控件初始化";
            await _web.EnsureCoreWebView2Async(browser, options);
            if (_closing) return;
            stage = "浏览器安全设置";
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            stage = "同源访问策略";
            core.NavigationStarting += GuardNavigation;
            core.FrameNavigationStarting += GuardNavigation;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (_endpoint.Allows(e.Uri)) core.Navigate(e.Uri);
            };
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (!_endpoint.Allows(e.Request.Uri))
                    e.Response = browser.CreateWebResourceResponse(Stream.Null, 403, "Forbidden", "");
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) AppLog.Write(e.WebErrorStatus.ToString());
            };
            stage = "控制台导航";
            core.Navigate(_endpoint.Home.AbsoluteUri);
        }
        catch (Exception ex)
        {
            if (_closing) return;
            string status = AppLog.Failure(stage, ex);
            string message = ex is GmLink.ConnectionFailure failure ? failure.Message : $"无法完成{stage}。";
            MessageBox.Show(this, $"{message}\n{status}",
                AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private async Task MonitorConnectionAsync(GmLink link, CancellationToken token)
    {
        try { await link.WaitForDisconnectAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (ObjectDisposedException) when (_closing) { return; }
        catch (Exception ex) { AppLog.Write(ex.GetType().Name); }
        if (_closing || token.IsCancellationRequested) return;
        AppLog.Write("GM link disconnected");
        Close();
        MessageBox.Show("服务器连接已断开。请重新打开 GM 连接。", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void GuardNavigation(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!_endpoint.Allows(e.Uri)) e.Cancel = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closing)
        {
            _closing = true;
            _lifetime.Cancel();
            _link?.Dispose();
            _lifetime.Dispose();
            try { _web.CoreWebView2?.Stop(); }
            catch (Exception ex) { AppLog.Write(ex.GetType().Name); }
            _web.Dispose();
            _address.Dispose();
        }
        base.Dispose(disposing);
    }
}
