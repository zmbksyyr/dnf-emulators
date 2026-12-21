using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using GmTool.Core.Services;
using GmTool.Host.Miniblink;

namespace GmTool.Host
{
    public class MainForm : Form
    {
        private readonly GmApiDispatcher _dispatcher;
        private readonly WebViewHostControl _webView;
        private readonly string _frontendRoot;
        private LauncherForm _launcher;

        public MainForm()
        {
            Text = "老唐GMTool v" + GmTool.Core.Utils.AppVersion.Value;
            // 默认 4:3 标准尺寸 1200×900（放不下就按工作区等比缩），之后记住用户上次关闭时的位置大小
            var wa = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1600, 900);
            int initW = 1200, initH = 900;
            if (initW > wa.Width || initH > wa.Height)
            {
                double k = Math.Min(wa.Width / (double)initW, wa.Height / (double)initH);
                initW = (int)(initW * k);
                initH = (int)(initH * k);
            }
            Size = new Size(initW, initH);
            MinimumSize = new Size(960, 720);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(240, 240, 240);

            _dispatcher = new GmApiDispatcher();
            _dispatcher.UiBridge = new WinFormsUiBridge(this);
            // 页面还在加载时，后台先把「解析参数 → 分发 → JSON 序列化」空跑一遍：
            // 第一次调用要 JIT + Newtonsoft 反射初始化（实测约 60ms），不预热的话启动时前几个接口都要多等这么久
            System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { _dispatcher.DispatchJson("ping", "[0]"); } catch { } });
            RestoreWindowBounds();

            string iconPath = Path.Combine(_dispatcher.Config.ConfigDir, "ico.ico");
            if (File.Exists(iconPath))
            {
                try { Icon = new Icon(iconPath); } catch { }
            }

            string frontendRoot = ResolveFrontendRoot();
            _frontendRoot = frontendRoot;
            _webView = new WebViewHostControl(_dispatcher, frontendRoot);
            Controls.Add(_webView);

            Shown += (s, e) =>
            {
                _webView.SyncSize();
                Activate();
                MaybeRunSmoke();
            };
            FormClosing += OnFormClosing;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;

        /// <summary>
        /// 冒烟自测（开发用，不带参数时什么都不做）：
        ///   GmTool.exe --smoke 输出目录 [--smoke-size 1200x900] [--smoke-light] [--smoke-connect 主机IP] [--smoke-script 脚本.js]
        /// 默认：依次点开每个页签截图，再快速切一轮；每次「点击 → 画完」的耗时、DOM 节点数、内存写进 log\白屏诊断.log（[SMOKE] 开头）。
        /// --smoke-connect 主机IP：只有连接栏里填的主机正好是这个 IP 才点「连接」，再选第一个账号和角色（只读查询，不改库）。
        /// --smoke-script 脚本.js：改跑脚本里的 window.__smokeSteps（写法见项目根目录 devtools\smoke_interaction.js）。
        /// </summary>
        private void MaybeRunSmoke()
        {
            string outDir = null, connectHost = null, scriptPath = null;
            bool light = false;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (args[i] == "--smoke") outDir = next;
                else if (args[i] == "--smoke-size") ApplySmokeSize(next);
                else if (args[i] == "--smoke-light") light = true;
                else if (args[i] == "--smoke-connect") connectHost = next;
                else if (args[i] == "--smoke-script") scriptPath = next;
            }
            if (string.IsNullOrEmpty(outDir)) return;
            Directory.CreateDirectory(outDir);

            // 每步 = (距上一步的等待毫秒, 动作)
            var steps = new Queue<KeyValuePair<int, Action>>();
            Action<int, Action> then = (waitMs, act) => steps.Enqueue(new KeyValuePair<int, Action>(waitMs, act));
            Action<string> js = script => _webView.RunJsForTest(script);
            Action<string> shot = name => CaptureSelf(Path.Combine(outDir, "smoke_" + name + ".png"));
            const string toggleTheme = "__smoke.click(__smoke.byText(document.documentElement.getAttribute('data-theme')==='light'?'深色':'浅色'),'切换主题');";

            then(1600, () => { js(SmokeJs); js("__smoke.boot();"); });
            if (light) then(200, () => js("if(document.documentElement.getAttribute('data-theme')!=='light'){var b=__smoke.byText('浅色');if(b)b.click();}"));
            if (!string.IsNullOrEmpty(connectHost))
            {
                then(300, () => js("__smoke.connect('" + connectHost.Replace("'", "") + "');"));
                then(5000, () => js("__smoke.click(document.querySelector('.account-pane.accounts tbody tr'),'选第一个账号');"));
                then(2500, () => js("__smoke.click(document.querySelector('.account-pane.chars tbody tr'),'选第一个角色');"));
            }
            then(string.IsNullOrEmpty(connectHost) ? 300 : 2500, () => shot("00_启动"));
            then(100, () =>
            {
                if (!string.IsNullOrEmpty(scriptPath))
                {
                    QueueSmokeScript(scriptPath, then, js, shot);
                    then(800, () => { js("__smoke.stats();"); NoteProcessMemory(); });
                    then(600, () => { _dispatcher.Diag.Flush(); Close(); });
                    return;
                }
                string[] titles = EvalJs("__smoke.tabTitles()").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                // 第一轮：首次打开（建组件 + 拉数据），每页截图
                for (int i = 0; i < titles.Length; i++)
                {
                    int idx = i;
                    then(100, () => js("__smoke.tab(" + idx + ",'首次');"));
                    then(1200, () => shot(string.Format("{0:00}_{1}", idx + 1, SafeFileName(titles[idx]))));
                }
                // 第二轮：再切一遍（keep-alive 缓存命中），只计时
                for (int i = 0; i < titles.Length; i++)
                {
                    int idx = i;
                    then(400, () => js("__smoke.tab(" + idx + ",'再切');"));
                }
                then(600, () => js("__smoke.click(__smoke.byText('连接管理'),'打开连接管理');"));
                then(900, () => shot("连接管理"));
                then(300, () => js(toggleTheme));
                then(700, () => shot("主题切换"));
                then(300, () => js(toggleTheme));
                then(800, () => { js("__smoke.stats();"); NoteProcessMemory(); });
                then(600, () => { _dispatcher.Diag.Flush(); Close(); });
            });

            var timer = new Timer { Interval = steps.Peek().Key };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                var step = steps.Dequeue();
                try { step.Value(); }
                catch (Exception ex) { _dispatcher.Diag.Note("SMOKE 步骤出错", new[] { ex.ToString() }); }
                if (steps.Count == 0) return;
                timer.Interval = Math.Max(1, steps.Peek().Key);
                timer.Start();
            };
            timer.Start();
        }

        /// <summary>
        /// 读脚本里的 window.__smokeSteps 排进队列：每步 { wait: 距上一步毫秒, run: 函数, shot: 截图名, shotWait: 动作后多久截图 }。
        /// </summary>
        private void QueueSmokeScript(string scriptPath, Action<int, Action> then, Action<string> js, Action<string> shot)
        {
            if (!File.Exists(scriptPath))
            {
                _dispatcher.Diag.Note("SMOKE", new[] { "找不到脚本 " + scriptPath });
                return;
            }
            js(File.ReadAllText(scriptPath, System.Text.Encoding.UTF8));
            int n;
            int.TryParse(EvalJs("(window.__smokeSteps || []).length"), out n);
            for (int i = 0; i < n; i++)
            {
                string step = "__smokeSteps[" + i + "]";
                int wait, shotWait;
                if (!int.TryParse(EvalJs(step + ".wait || 300"), out wait)) wait = 300;
                if (!int.TryParse(EvalJs(step + ".shotWait || 600"), out shotWait)) shotWait = 600;
                string shotName = EvalJs(step + ".shot || ''");
                string code = "try{" + step + ".run&&" + step + ".run();}catch(e){__smoke.log('步骤 " + (i + 1) + " 出错: '+e.message);}";
                then(wait, () => js(code));
                if (!string.IsNullOrEmpty(shotName)) then(shotWait, () => shot(SafeFileName(shotName)));
            }
        }

        /// <summary>冒烟自测注入页面的小工具 window.__smoke（ES5，Miniblink 可用；脚本步骤里可直接调用）。</summary>
        private const string SmokeJs = @"window.__smoke = (function () {
  function log(msg) {
    try { window.__nativeInvoke('diag_smoke', 'gm_diag_log', JSON.stringify(['[SMOKE] ' + msg])); } catch (e) {}
  }
  function ms(v) { return Math.round(v) + 'ms'; }
  function text(el) { return (el.textContent || '').replace(/\s/g, ''); }
  /** 执行动作并记录：同步耗时 / Vue 更新完 / 画完。 */
  function timed(label, fn) {
    var t0 = performance.now();
    fn();
    var tSync = performance.now() - t0;
    setTimeout(function () {
      var tFlush = performance.now() - t0;
      requestAnimationFrame(function () {
        setTimeout(function () {
          log(label + ' 同步 ' + ms(tSync) + ' / 渲染 ' + ms(tFlush) + ' / 画完 ' + ms(performance.now() - t0));
        }, 0);
      });
    }, 0);
  }
  function click(el, label) {
    if (!el) { log(label + ' 找不到'); return; }
    timed(label, function () { el.click(); });
  }
  function rightClick(el, label) {
    if (!el) { log(label + ' 找不到'); return; }
    var r = el.getBoundingClientRect();
    timed(label, function () {
      el.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, button: 2, clientX: r.left + 30, clientY: r.top + r.height / 2 }));
    });
  }
  /** 在 document 上发一个 keydown（Escape / Enter 等）。 */
  function key(k) {
    var ev = document.createEvent('Event');
    ev.initEvent('keydown', true, true);
    ev.key = k;
    ev.keyCode = { Escape: 27, Enter: 13 }[k] || 0;
    document.dispatchEvent(ev);
  }
  function byText(t, scope) {
    var root = scope ? document.querySelector(scope) : document;
    var b = root ? root.querySelectorAll('button') : [];
    for (var i = 0; i < b.length; i++) if (text(b[i]) === t) return b[i];
    return null;
  }
  function tabs() { return document.querySelectorAll('.cl-tabs .cl-tab'); }
  function visibleCount(sel) {
    var els = document.querySelectorAll(sel), n = 0;
    for (var i = 0; i < els.length; i++) if (els[i].offsetWidth) n++;
    return n;
  }
  function stats() {
    var m = performance.memory;
    log('DOM 节点 ' + document.getElementsByTagName('*').length +
      (m ? ' / JS 堆 ' + (m.usedJSHeapSize / 1048576).toFixed(1) + 'MB' : ''));
  }
  return {
    log: log,
    timed: timed,
    click: click,
    rightClick: rightClick,
    key: key,
    byText: byText,
    stats: stats,
    /** 页面上可见的某类元素个数，如 visible('.acct-ctx') 看有几个右键菜单开着。 */
    visible: visibleCount,
    /** 当前页面的第一个 gm-table 滚动容器。 */
    activeTable: function () { return document.querySelector('.workspace .gm-table'); },
    tabTitles: function () {
      var t = tabs(), out = [];
      for (var i = 0; i < t.length; i++) out.push(text(t[i]));
      return out.join('|');
    },
    tab: function (i, round) {
      var t = tabs()[i];
      click(t, '页签[' + round + '] ' + (t ? text(t) : i));
    },
    tabNamed: function (title) {
      var t = tabs();
      for (var i = 0; i < t.length; i++) if (text(t[i]) === title) { click(t[i], '页签 ' + title); return; }
      log('页签 ' + title + ' 找不到');
    },
    boot: function () {
      var pt = performance.timing || {}, n = pt.navigationStart || 0;
      log('启动 DOMContentLoaded ' + (pt.domContentLoadedEventEnd - n) + 'ms / load ' + (pt.loadEventEnd - n) + 'ms');
      stats();
    },
    connect: function (host) {
      var ip = document.querySelector('.cb-row input[placeholder=""IP""]');
      if (!ip || ip.value !== host) { log('跳过连接：连接栏主机不是 ' + host); return; }
      click(byText('连接'), '连接数据库');
    }
  };
})();";

        /// <summary>执行 JS 表达式取字符串结果（Miniblink 把脚本包在函数里跑，所以先试 return 写法）。</summary>
        private string EvalJs(string expr)
        {
            string v = _webView.RunJsForTest("return (" + expr + ");");
            if (string.IsNullOrEmpty(v) || v == "undefined") v = _webView.RunJsForTest(expr);
            return v == "undefined" ? string.Empty : (v ?? string.Empty);
        }

        private void ApplySmokeSize(string wxh)
        {
            if (string.IsNullOrEmpty(wxh)) return;
            var parts = wxh.Split('x', 'X');
            int w, h;
            if (parts.Length == 2 && int.TryParse(parts[0], out w) && int.TryParse(parts[1], out h))
            {
                Size = new Size(w, h);
                _webView.SyncSize();
            }
        }

        private static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        private void NoteProcessMemory()
        {
            using (var p = System.Diagnostics.Process.GetCurrentProcess())
            {
                _dispatcher.Diag.Note("SMOKE 进程资源", new[]
                {
                    "工作集 " + (p.WorkingSet64 >> 20) + "MB",
                    "私有内存 " + (p.PrivateMemorySize64 >> 20) + "MB",
                    "托管堆 " + (GC.GetTotalMemory(false) >> 20) + "MB",
                    "句柄 " + p.HandleCount + " / 线程 " + p.Threads.Count,
                    "CPU 时间 " + (int)p.TotalProcessorTime.TotalMilliseconds + "ms",
                });
            }
        }

        private void CaptureSelf(string pngPath)
        {
            try
            {
                using (var bmp = new Bitmap(Width, Height))
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr hdc = g.GetHdc();
                    PrintWindow(Handle, hdc, 2);
                    g.ReleaseHdc(hdc);
                    bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch { }
        }

        private string ResolveFrontendRoot()
        {
            string baseFe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "frontend");
            if (File.Exists(Path.Combine(baseFe, "index.html"))) return baseFe;

            string rootFe = Path.Combine(_dispatcher.Config.BaseRoot, "frontend");
            if (File.Exists(Path.Combine(rootFe, "index.html"))) return rootFe;

            DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string candidate = Path.Combine(dir.FullName, "frontend");
                if (File.Exists(Path.Combine(candidate, "index.html"))) return candidate;
                dir = dir.Parent;
            }
            return baseFe;
        }

        private string WindowBoundsFile
        {
            get { return Path.Combine(_dispatcher.Config.ConfigDir, "window.txt"); }
        }

        /// <summary>读回上次的窗口位置大小（x,y,w,h,max）；不在任何屏幕内就忽略，用默认居中。</summary>
        private void RestoreWindowBounds()
        {
            try
            {
                string f = WindowBoundsFile;
                if (!File.Exists(f)) return;
                var p = File.ReadAllText(f).Trim().Split(',');
                if (p.Length < 4) return;
                var r = new Rectangle(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
                if (r.Width < MinimumSize.Width || r.Height < MinimumSize.Height) return;
                bool visible = false;
                foreach (var sc in Screen.AllScreens)
                    if (sc.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 80), 30))) visible = true;
                if (!visible) return;
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
                if (p.Length >= 5 && p[4] == "1") WindowState = FormWindowState.Maximized;
            }
            catch { }
        }

        private void SaveWindowBounds()
        {
            try
            {
                if (WindowState == FormWindowState.Minimized) return;
                var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                File.WriteAllText(WindowBoundsFile, string.Format("{0},{1},{2},{3},{4}",
                    r.X, r.Y, r.Width, r.Height, WindowState == FormWindowState.Maximized ? 1 : 0));
            }
            catch { }
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            SaveWindowBounds();
            try { if (_launcher != null && !_launcher.IsDisposed) _launcher.CloseForReal(); } catch { }
            try { _dispatcher.Dispose(); } catch { }
        }

        /// <summary>弹出悬浮登录器（主窗口保持不动）；show=false 收起登录器。</summary>
        internal bool ShowLauncher(bool show)
        {
            if (show)
            {
                if (_launcher == null || _launcher.IsDisposed)
                    _launcher = new LauncherForm(_dispatcher, _frontendRoot, this);
                _launcher.ShowFloating();
                return true;
            }
            if (_launcher != null && !_launcher.IsDisposed && _launcher.Visible)
                _launcher.Close();
            return true;
        }

        private sealed class WinFormsUiBridge : IUiDialogBridge
        {
            private readonly Form _owner;

            public WinFormsUiBridge(Form owner)
            {
                _owner = owner;
            }

            private T RunOnUi<T>(Func<T> fn)
            {
                if (_owner.InvokeRequired)
                {
                    return (T)_owner.Invoke(fn);
                }
                return fn();
            }

            public string PickOpenFile(string filter, string title)
            {
                return RunOnUi(() =>
                {
                    using (var dlg = new OpenFileDialog())
                    {
                        dlg.Filter = string.IsNullOrEmpty(filter) ? "所有文件|*.*" : filter;
                        dlg.Title = string.IsNullOrEmpty(title) ? "请选择文件" : title;
                        return dlg.ShowDialog(_owner) == DialogResult.OK ? dlg.FileName : string.Empty;
                    }
                });
            }

            public string[] PickOpenFiles(string filter, string title)
            {
                return RunOnUi(() =>
                {
                    using (var dlg = new OpenFileDialog())
                    {
                        dlg.Multiselect = true;
                        dlg.Filter = string.IsNullOrEmpty(filter) ? "所有文件|*.*" : filter;
                        dlg.Title = string.IsNullOrEmpty(title) ? "请选择文件" : title;
                        return dlg.ShowDialog(_owner) == DialogResult.OK ? dlg.FileNames : new string[0];
                    }
                });
            }

            public string PickSaveFile(string filter, string defaultFileName, string title)
            {
                return RunOnUi(() =>
                {
                    using (var dlg = new SaveFileDialog())
                    {
                        dlg.Filter = string.IsNullOrEmpty(filter) ? "所有文件|*.*" : filter;
                        dlg.FileName = defaultFileName ?? "export.txt";
                        dlg.Title = string.IsNullOrEmpty(title) ? "保存文件" : title;
                        return dlg.ShowDialog(_owner) == DialogResult.OK ? dlg.FileName : string.Empty;
                    }
                });
            }

            public string PickFolder(string description)
            {
                return RunOnUi(() =>
                {
                    using (var dlg = new FolderBrowserDialog())
                    {
                        dlg.Description = string.IsNullOrEmpty(description) ? "请选择文件夹" : description;
                        return dlg.ShowDialog(_owner) == DialogResult.OK ? dlg.SelectedPath : string.Empty;
                    }
                });
            }

            public bool ShowLauncher(bool show)
            {
                var main = _owner as MainForm;
                return main != null && RunOnUi(() => main.ShowLauncher(show));
            }

            public void Broadcast(string evt, string origin)
            {
                WebViewHostControl.BroadcastEvent(evt, origin);
            }

            public bool GetTopMost()
            {
                return RunOnUi(() => _owner.TopMost);
            }

            public bool SetTopMost(bool topMost)
            {
                return RunOnUi(() =>
                {
                    _owner.TopMost = topMost;
                    for (int i = 0; i < Application.OpenForms.Count; i++)
                    {
                        try
                        {
                            Form f = Application.OpenForms[i];
                            if (f != null && !f.IsDisposed)
                            {
                                f.TopMost = topMost;
                                SetWindowPos(
                                    f.Handle,
                                    topMost ? HWND_TOPMOST : HWND_NOTOPMOST,
                                    0, 0, 0, 0,
                                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                            }
                        }
                        catch { }
                    }
                    if (topMost)
                    {
                        try
                        {
                            _owner.BringToFront();
                            _owner.Activate();
                        }
                        catch { }
                    }
                    return _owner.TopMost;
                });
            }
        }
    }
}
