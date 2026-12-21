using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using GmTool.Core.Services;
using GmTool.Host.Miniblink;

namespace GmTool.Host
{
    /// <summary>
    /// 悬浮登录器：经典 511x380 登录器单独一个置顶小窗，自带最小化 / 关闭。
    /// 和主工具同时存在、配置互相同步；关闭只是藏起来，主窗口退出时才真正销毁。
    /// </summary>
    public class LauncherForm : Form
    {
        private readonly WebViewHostControl _webView;
        private readonly Form _main;
        private bool _reallyClose;

        public LauncherForm(GmApiDispatcher dispatcher, string frontendRoot, Form main)
        {
            _main = main;
            Text = "DNF登录器";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            ShowInTaskbar = true;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(32, 50, 74);
            if (main.Icon != null) Icon = main.Icon;

            float scale = 1f;
            try
            {
                using (var g = CreateGraphics()) scale = Math.Max(1f, g.DpiX / 96f);
            }
            catch { }
            ClientSize = new Size((int)Math.Round(511 * scale), (int)Math.Round(380 * scale));

            var wa = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1600, 900);
            Location = new Point(wa.Right - Width - 24, wa.Top + Math.Max(24, (wa.Height - Height) / 3));

            _webView = new WebViewHostControl(dispatcher, frontendRoot, "launcher.html", "ln_");
            Controls.Add(_webView);

            Shown += (s, e) => _webView.SyncSize();
            FormClosing += OnClosingHide;
        }

        public void CloseForReal()
        {
            _reallyClose = true;
            Close();
        }

        public void ShowFloating()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true;
            Activate();
        }

        private void OnClosingHide(object sender, FormClosingEventArgs e)
        {
            if (_reallyClose || e.CloseReason == CloseReason.ApplicationExitCall || e.CloseReason == CloseReason.WindowsShutDown)
                return;
            e.Cancel = true;
            Hide();
        }
    }
}
