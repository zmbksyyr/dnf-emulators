/* 性能探针（开发用，不随工具发布）：量化「跟手」的每一跳延迟。
 *
 * 用法：
 *   powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_perf.js -ConnectHost 192.168.200.131 -Name 探针
 *   （配合环境变量 GMTOOL_TRACE=1 还能在日志里看到每次桥调用在 C# 那边的分段耗时）
 *
 * 结果写进 log\白屏诊断.log 的 [SMOKE] 行：
 *   定时器 setTimeout(0)   一次「投递任务 → 执行」要多久（Miniblink 多久处理一次内部任务）
 *   MessageChannel         同上，另一条任务通道
 *   帧间隔 rAF             两帧之间的间隔（越小越顺）
 *   改样式到下一帧          改一个 DOM 样式后多久能画出来
 *   桥 ping               JS → C# → JS 空跑一个来回
 *   真实接口              选账号 / 选角色 / 背包，从发请求到数据回到 JS
 *   点账号到角色表画出来     端到端：点击 → 角色表出现新数据 → 画完
 *   表格滚动               每帧滚 3 行，60 帧的帧间隔
 */
(function () {
  function stat(arr) {
    var a = arr.slice().sort(function (x, y) { return x - y; });
    var sum = 0;
    for (var i = 0; i < a.length; i++) sum += a[i];
    function q(p) { return a.length ? a[Math.min(a.length - 1, Math.floor(p * a.length))] : 0; }
    return "均 " + (sum / (a.length || 1)).toFixed(1) + " / 中 " + q(0.5).toFixed(1) + " / P95 " + q(0.95).toFixed(1) + " / 最大 " + (a.length ? a[a.length - 1] : 0).toFixed(1) + "ms（" + a.length + " 次）";
  }
  function log(msg) { window.__smoke.log("[探针] " + msg); }

  function chainTimeout(n, done) {
    var out = [];
    var t = performance.now();
    (function next() {
      setTimeout(function () {
        var now = performance.now();
        out.push(now - t);
        t = now;
        if (out.length >= n) done(out); else next();
      }, 0);
    })();
  }
  function chainChannel(n, done) {
    if (typeof MessageChannel !== "function") { done([]); return; }
    var ch = new MessageChannel();
    var out = [];
    var t = 0;
    ch.port1.onmessage = function () {
      var now = performance.now();
      out.push(now - t);
      if (out.length >= n) { done(out); return; }
      t = performance.now();
      ch.port2.postMessage(0);
    };
    t = performance.now();
    ch.port2.postMessage(0);
  }
  function chainRaf(n, done) {
    var out = [];
    var last = 0;
    (function next() {
      requestAnimationFrame(function (ts) {
        var now = performance.now();
        if (last) out.push(now - last);
        last = now;
        if (out.length >= n) done(out); else next();
      });
    })();
  }
  /** 改一个元素的样式 → 下一帧 rAF 回调 → 再 setTimeout(0)（画完）的耗时。 */
  function styleToPaint(n, done) {
    var el = document.querySelector(".cl-log-title") || document.body;
    var out = [];
    (function next() {
      var t0 = performance.now();
      el.style.color = out.length % 2 ? "" : "rgb(200,0,0)";
      requestAnimationFrame(function () {
        setTimeout(function () {
          out.push(performance.now() - t0);
          if (out.length >= n) { el.style.color = ""; done(out); } else setTimeout(next, 30);
        }, 0);
      });
    })();
  }
  function chainApi(name, args, n, done) {
    var out = [];
    (function next() {
      var t0 = performance.now();
      window.gmApi.call.apply(window.gmApi, [name].concat(args)).then(function () {
        out.push(performance.now() - t0);
        if (out.length >= n) done(out); else next();
      }, function (err) {
        log(name + " 失败：" + (err && err.message));
        done(out);
      });
    })();
  }

  function rootState() {
    var app = document.getElementById("app");
    var inst = app && app.__vue_app__ && app.__vue_app__._instance;
    return inst && inst.proxy ? inst.proxy.state : null;
  }

  /** 端到端：点 sel 指定的行 → 等 watchSel 里的内容变化 → 下一帧画完。 */
  function clickUntilChange(clickSel, watchSel, label, done) {
    var row = document.querySelector(clickSel);
    var box = document.querySelector(watchSel);
    if (!row || !box) { log(label + " 找不到元素"); done(); return; }
    var before = box.innerHTML;
    var t0 = performance.now();
    row.click();
    var tick = 0;
    (function poll() {
      if (box.innerHTML !== before || tick > 400) {
        var tData = performance.now() - t0;
        requestAnimationFrame(function () {
          setTimeout(function () {
            log(label + "：数据出现 " + tData.toFixed(1) + "ms / 画完 " + (performance.now() - t0).toFixed(1) + "ms" + (tick > 400 ? "（超时，内容没变）" : ""));
            done();
          }, 0);
        });
        return;
      }
      tick++;
      // 用 MessageChannel 轮询，比 setTimeout 精细
      setTimeout(poll, 0);
    })();
  }

  function scrollFrames(n, done) {
    var w = window.__smoke.activeTable();
    if (!w) { log("滚动：找不到表格"); done(); return; }
    w.scrollTop = 0;
    var out = [];
    var last = 0;
    var work = [];
    (function next() {
      requestAnimationFrame(function () {
        var now = performance.now();
        if (last) out.push(now - last);
        last = now;
        var t = performance.now();
        w.scrollTop += 26 * 3;
        void w.scrollTop;
        work.push(performance.now() - t);
        if (out.length >= n) {
          log("表格滚动 帧间隔 " + stat(out));
          log("表格滚动 每帧同步耗时 " + stat(work));
          done();
        } else next();
      });
    })();
  }

  var queue = [];
  function then(fn) { queue.push(fn); }
  function run() {
    var fn = queue.shift();
    if (fn) fn(run);
  }

  window.__perfProbe = {
    basic: function () {
      queue = [];
      then(function (next) { chainTimeout(100, function (a) { log("定时器 setTimeout(0) " + stat(a)); next(); }); });
      then(function (next) { chainChannel(100, function (a) { log("MessageChannel " + stat(a)); next(); }); });
      then(function (next) { chainRaf(60, function (a) { log("帧间隔 rAF " + stat(a)); next(); }); });
      then(function (next) { styleToPaint(20, function (a) { log("改样式到下一帧画完 " + stat(a)); next(); }); });
      then(function (next) { chainApi("ping", [], 50, function (a) { log("桥 ping 来回 " + stat(a)); next(); }); });
      run();
    },
    data: function () {
      var st = rootState();
      var uid = st && st.current && st.current.uid;
      var cno = st && st.current && st.current.cno;
      log("当前 uid " + uid + " / cno " + cno);
      queue = [];
      if (uid) then(function (next) { chainApi("list_account_characters", [uid], 10, function (a) { log("接口 list_account_characters " + stat(a)); next(); }); });
      if (cno) then(function (next) { chainApi("unpack_inventory", [cno, false], 5, function (a) { log("接口 unpack_inventory " + stat(a)); next(); }); });
      then(function (next) { chainApi("search_characters", ["", "all", 100, 0, "both"], 5, function (a) { log("接口 search_characters(浏览) " + stat(a)); next(); }); });
      run();
    },
    endToEnd: function () {
      queue = [];
      then(function (next) { clickUntilChange(".account-pane.accounts tbody tr:nth-child(2)", ".account-pane.chars tbody", "点第 2 个账号 → 角色表", next); });
      then(function (next) { setTimeout(next, 300); });
      then(function (next) { clickUntilChange(".account-pane.accounts tbody tr:nth-child(1)", ".account-pane.chars tbody", "点第 1 个账号 → 角色表（有缓存）", next); });
      then(function (next) { setTimeout(next, 300); });
      then(function (next) { clickUntilChange(".account-pane.accounts tbody tr:nth-child(3)", ".account-pane.chars tbody", "点第 3 个账号 → 角色表", next); });
      run();
    },
    scroll: function () {
      queue = [];
      then(function (next) { scrollFrames(60, next); });
      run();
    },
  };
})();

window.__smokeSteps = [
  { wait: 300, run: function () { __perfProbe.basic(); } },
  { wait: 6000, run: function () { __perfProbe.data(); } },
  { wait: 6000, run: function () { __perfProbe.endToEnd(); } },
  { wait: 4000, run: function () { __smoke.tabNamed("任务"); } },
  { wait: 1500, run: function () { __perfProbe.scroll(); } },
  { wait: 3000, run: function () { __smoke.tabNamed("背包"); } },
  { wait: 1500, run: function () { __perfProbe.scroll(); } },
  { wait: 3000, run: function () { __smoke.log("[探针] 结束"); } },
];
