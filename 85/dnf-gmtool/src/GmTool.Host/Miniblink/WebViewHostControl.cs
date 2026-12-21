using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using GmTool.Core.Services;
using Newtonsoft.Json;

namespace GmTool.Host.Miniblink
{
    public class WebViewHostControl : Control
    {
        private static bool _wkeInitialized;
        private static readonly List<Delegate> PinnedDelegates = new List<Delegate>();

        private readonly GmApiDispatcher _dispatcher;
        private readonly string _frontendRoot;
        private IntPtr _webView = IntPtr.Zero;
        private bool _pageReady;
        private bool _fallbackShown;

        private WkeDocumentReadyCallback _docReadyCb;
        private WkeLoadingFinishCallback _loadingFinishCb;
        private WkeAlertBoxCallback _alertCb;
        private WkeConfirmBoxCallback _confirmCb;
        private WkeConsoleCallback _consoleCb;

        private readonly string _pageFile;
        private readonly string _channel;

        /// <param name="pageFile">frontend 下的页面文件名</param>
        /// <param name="channel">桥回调 id 前缀（页面 window.__MB_PREFIX__），用来把结果送回对应窗口</param>
        public WebViewHostControl(GmApiDispatcher dispatcher, string frontendRoot, string pageFile = "index.html", string channel = "mb_")
        {
            _dispatcher = dispatcher;
            _frontendRoot = frontendRoot;
            _pageFile = pageFile;
            _channel = channel;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(240, 240, 240);
            SetStyle(ControlStyles.Opaque, true);
        }

        private static readonly List<WebViewHostControl> Hosts = new List<WebViewHostControl>();
        private static GmApiDispatcher _activeDispatcher;

        private static WebViewHostControl FindHost(string callbackId)
        {
            lock (Hosts)
            {
                WebViewHostControl fallback = null;
                foreach (var h in Hosts)
                {
                    if (h.IsDisposed) continue;
                    if (!string.IsNullOrEmpty(callbackId) && callbackId.StartsWith(h._channel, StringComparison.Ordinal)) return h;
                    if (fallback == null && h._channel == "mb_") fallback = h;
                }
                return fallback;
            }
        }

        private static void EnsureGlobalInitialized(GmApiDispatcher dispatcher, WebViewHostControl host)
        {
            _activeDispatcher = dispatcher;
            lock (Hosts)
            {
                if (!Hosts.Contains(host)) Hosts.Add(host);
            }
            if (_wkeInitialized) return;

            WkeApi.wkeInitialize();

            WkeJsNativeFunction invokeDelegate = (es, param) =>
            {
                int argc = WkeApi.jsArgCount(es);
                string callbackId = argc > 0 ? WkeApi.PtrToUtf8(WkeApi.jsToTempString(es, WkeApi.jsArg(es, 0))) : "";
                string method = argc > 1 ? WkeApi.PtrToUtf8(WkeApi.jsToTempString(es, WkeApi.jsArg(es, 1))) : "";
                string argsJson = argc > 2 ? WkeApi.PtrToUtf8(WkeApi.jsToTempString(es, WkeApi.jsArg(es, 2))) : "[]";

                var disp = _activeDispatcher;
                var target = FindHost(callbackId);
                long tCall = TraceOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    long tStart = TraceOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    string jsonRes = disp.DispatchJson(method, argsJson);
                    if (target != null && !string.IsNullOrEmpty(callbackId) && !callbackId.StartsWith("diag_"))
                    {
                        target.DeliverBridgeResponse(callbackId, jsonRes, method, tCall, tStart);
                    }
                });
                return WkeApi.jsUndefined();
            };

            PinnedDelegates.Add(invokeDelegate);
            WkeApi.wkeJsBindFunction(WkeApi.ToUtf8Z("__nativeInvoke"), invokeDelegate, IntPtr.Zero, 3);
            _wkeInitialized = true;
        }

        /// <summary>
        /// 文字渲染：Miniblink 默认的平滑文字边缘发灰发虚。
        /// 环境变量 GMTOOL_SMOOTH_TEXT / GMTOOL_ANTIALIAS 可覆盖（"0" / "1"），便于对比。
        /// </summary>
        private void ApplyTextRendering()
        {
            try
            {
                string smooth = Environment.GetEnvironmentVariable("GMTOOL_SMOOTH_TEXT");
                string aa = Environment.GetEnvironmentVariable("GMTOOL_ANTIALIAS");
                if (string.IsNullOrEmpty(smooth)) smooth = DefaultSmoothText;
                if (!string.IsNullOrEmpty(smooth))
                    WkeApi.wkeSetDebugConfig(_webView, WkeApi.ToUtf8Z("smootTextEnable"), WkeApi.ToUtf8Z(smooth));
                if (!string.IsNullOrEmpty(aa))
                    WkeApi.wkeSetDebugConfig(_webView, WkeApi.ToUtf8Z("antiAlias"), WkeApi.ToUtf8Z(aa));
            }
            catch (Exception ex)
            {
                _dispatcher.Diag.Note("Miniblink", new[] { "wkeSetDebugConfig 失败: " + ex.Message });
            }
        }

        private const string DefaultSmoothText = "0";

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_webView != IntPtr.Zero) return;

            EnsureGlobalInitialized(_dispatcher, this);

            _webView = WkeApi.wkeCreateWebWindow(
                WkeWindowType.Control,
                Handle,
                0,
                0,
                Math.Max(100, Width),
                Math.Max(100, Height));

            if (_webView == IntPtr.Zero)
            {
                _dispatcher.Diag.Note("Miniblink", new[] { "wkeCreateWebWindow 返回空句柄" });
                Controls.Add(new Label
                {
                    Dock = DockStyle.Fill,
                    ForeColor = Color.White,
                    BackColor = Color.FromArgb(30, 30, 30),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Text = "Miniblink 窗口初始化失败，请确认程序目录存在 x86 版本 node.dll。"
                });
                return;
            }

            ApplyTextRendering();
            WkeApi.wkeSetNavigationToNewWindowEnable(_webView, false);
            WkeApi.wkeSetMemoryCacheEnable(_webView, true);
            WkeApi.wkeSetNpapiPluginsEnabled(_webView, false);

            _docReadyCb = OnDocumentReady;
            _loadingFinishCb = OnLoadingFinish;
            _alertCb = OnAlertBox;
            _confirmCb = OnConfirmBox;
            _consoleCb = OnConsoleMessage;
            PinnedDelegates.Add(_docReadyCb);
            PinnedDelegates.Add(_loadingFinishCb);
            PinnedDelegates.Add(_alertCb);
            PinnedDelegates.Add(_confirmCb);
            PinnedDelegates.Add(_consoleCb);

            WkeApi.wkeOnDocumentReady(_webView, _docReadyCb, IntPtr.Zero);
            WkeApi.wkeOnLoadingFinish(_webView, _loadingFinishCb, IntPtr.Zero);
            WkeApi.wkeOnAlertBox(_webView, _alertCb, IntPtr.Zero);
            WkeApi.wkeOnConfirmBox(_webView, _confirmCb, IntPtr.Zero);
            WkeApi.wkeOnConsole(_webView, _consoleCb, IntPtr.Zero);

            WkeApi.wkeShowWindow(_webView, true);
            SyncSize();

            string indexPath = Path.Combine(_frontendRoot ?? string.Empty, _pageFile);
            _dispatcher.Diag.Note("前端入口", new[] { "加载: " + indexPath, "存在: " + File.Exists(indexPath) });
            if (File.Exists(indexPath))
            {
                WkeApi.wkeLoadFileW(_webView, indexPath);
            }
            else
            {
                ShowFallbackErrorHtml("未找到前端页面文件", indexPath);
            }
        }

        public void SyncSize()
        {
            if (_webView != IntPtr.Zero && Width > 0 && Height > 0)
            {
                WkeApi.wkeMoveWindow(_webView, 0, 0, Width, Height);
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            SyncSize();
        }

        /// <summary>通知所有窗口的页面：window.__gmEvent(evt, origin)。origin 是发起方的桥前缀，页面据此忽略自己的回声。</summary>
        public static void BroadcastEvent(string evt, string origin)
        {
            string script = string.Format("window.__gmEvent && window.__gmEvent({0}, {1});",
                JsonConvert.SerializeObject(evt ?? ""), JsonConvert.SerializeObject(origin ?? ""));
            List<WebViewHostControl> list;
            lock (Hosts) list = new List<WebViewHostControl>(Hosts);
            foreach (var h in list)
            {
                if (h.IsDisposed || !h.IsHandleCreated) continue;
                var host = h;
                try
                {
                    host.BeginInvoke((MethodInvoker)(() =>
                    {
                        if (host._webView != IntPtr.Zero && !host.IsDisposed)
                            WkeApi.wkeRunJS(host._webView, WkeApi.ToUtf8Z(script));
                    }));
                }
                catch { }
            }
        }

        /// <summary>执行一段 JS 并取回字符串结果（测试用；要取值请写 return ...;）。</summary>
        public string RunJsForTest(string script)
        {
            if (_webView == IntPtr.Zero) return string.Empty;
            long val = WkeApi.wkeRunJS(_webView, WkeApi.ToUtf8Z(script));
            try { return WkeApi.PtrToUtf8(WkeApi.jsToTempString(WkeApi.wkeGlobalExec(_webView), val)) ?? string.Empty; }
            catch { return string.Empty; }
        }

        /// <summary>环境变量 GMTOOL_TRACE=1 时把每次桥调用的分段耗时写进 白屏诊断.log（[TRACE] 开头），平时不计时。</summary>
        private static readonly bool TraceOn = Environment.GetEnvironmentVariable("GMTOOL_TRACE") == "1";

        private static double TicksToMs(long ticks)
        {
            return ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }

        public void DeliverBridgeResponse(string callbackId, string jsonResponse, string method = null, long tCall = 0, long tStart = 0)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                string safeJson = EscapeJsStringPayload(jsonResponse);
                long tDone = TraceOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                BeginInvoke((MethodInvoker)(() =>
                {
                    if (_webView == IntPtr.Zero || IsDisposed) return;
                    long tUi = TraceOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    string script = string.Format(
                        "window.__onBridgeResult && window.__onBridgeResult({0}, {1});",
                        JsonConvert.SerializeObject(callbackId),
                        safeJson);
                    WkeApi.wkeRunJS(_webView, WkeApi.ToUtf8Z(script));
                    if (TraceOn && tCall != 0)
                    {
                        long tEnd = System.Diagnostics.Stopwatch.GetTimestamp();
                        _dispatcher.Diag.AppendFrontend(string.Format(
                            "[TRACE] {0} 排队 {1:0.0} / 处理 {2:0.0} / 等界面线程 {3:0.0} / 执行JS {4:0.0} / 合计 {5:0.0}ms / {6}KB",
                            method, TicksToMs(tStart - tCall), TicksToMs(tDone - tStart), TicksToMs(tUi - tDone),
                            TicksToMs(tEnd - tUi), TicksToMs(tEnd - tCall), (jsonResponse ?? "").Length / 1024));
                    }
                }));
            }
            catch { }
        }

        private static string EscapeJsStringPayload(string json)
        {
            if (string.IsNullOrEmpty(json)) return "null";
            return json.Replace("\u2028", "\\u2028").Replace("\u2029", "\\u2029");
        }

        private void OnDocumentReady(IntPtr webView, IntPtr param)
        {
            _pageReady = true;
            _dispatcher.Diag.Note("Miniblink", new[] { "OnDocumentReady" });
        }

        private void OnLoadingFinish(IntPtr webView, IntPtr param, IntPtr urlStr, WkeLoadingResult result, IntPtr failedReasonStr)
        {
            if (result == WkeLoadingResult.Succeeded)
            {
                _dispatcher.Diag.Note("Miniblink", new[] { "OnLoadingFinish: Succeeded" });
                return;
            }
            string url = WkeApi.PtrToUtf8(WkeApi.wkeGetString(urlStr));
            string reason = WkeApi.PtrToUtf8(WkeApi.wkeGetString(failedReasonStr));
            LogService.Append(string.Format("[WebUI 加载失败] ({0}) {1} - {2}", result, url, reason), "error", "UI");
            _dispatcher.Diag.Note("Miniblink 加载失败", new[] { result + " " + url + " " + reason });
            if (!_pageReady && !_fallbackShown && _webView != IntPtr.Zero)
            {
                ShowFallbackErrorHtml("前端页面加载失败 (" + result + ")", url + " : " + reason);
            }
        }

        private void ShowFallbackErrorHtml(string title, string detail)
        {
            _fallbackShown = true;
            string html = string.Format(
                "<!DOCTYPE html><html><head><meta charset='utf-8'></head>" +
                "<body style='background:#1e1e1e;color:#f48771;font-family:\"Microsoft YaHei UI\",sans-serif;padding:28px;'>" +
                "<h3>{0}</h3><p style='color:#d4d4d4;word-break:break-all;'>{1}</p></body></html>",
                EscapeHtmlText(title),
                EscapeHtmlText(detail));
            WkeApi.wkeLoadHTML(_webView, WkeApi.ToUtf8Z(html));
        }

        private static string EscapeHtmlText(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private void OnAlertBox(IntPtr webView, IntPtr param, IntPtr msgStr)
        {
            string msg = WkeApi.PtrToUtf8(WkeApi.wkeGetString(msgStr));
            MessageBox.Show(this, msg, "老唐GMTool", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private bool OnConfirmBox(IntPtr webView, IntPtr param, IntPtr msgStr)
        {
            string msg = WkeApi.PtrToUtf8(WkeApi.wkeGetString(msgStr));
            return MessageBox.Show(this, msg, "请确认", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
        }

        private void OnConsoleMessage(
            IntPtr webView,
            IntPtr param,
            WkeConsoleLevel level,
            IntPtr message,
            IntPtr sourceName,
            uint sourceLine,
            IntPtr stackTrace)
        {
            string msg = WkeApi.PtrToUtf8(WkeApi.wkeGetString(message));
            string src = WkeApi.PtrToUtf8(WkeApi.wkeGetString(sourceName));
            string line = string.Format("[Console.{0}:{1}] {2} ({3})", level, sourceLine, msg, src);
            _dispatcher.Diag.AppendFrontend(line);
            if (level == WkeConsoleLevel.Error)
            {
                LogService.Append(line, "error", "WebUI");
            }
        }

        protected override void Dispose(bool disposing)
        {
            lock (Hosts) Hosts.Remove(this);
            if (_webView != IntPtr.Zero)
            {
                try { WkeApi.wkeDestroyWebWindow(_webView); } catch { }
                _webView = IntPtr.Zero;
            }
            base.Dispose(disposing);
        }
    }
}
