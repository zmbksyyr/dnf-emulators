/* 交互自测脚本（开发用，不随工具发布）。
 *
 * 用法（务必在改了 exe 名的测试副本里跑，别动正在用的 GmTool.exe）：
 *   GmToolXxx.exe --smoke 截图目录 --smoke-size 1200x900 --smoke-connect 192.168.200.131 --smoke-script devtools\smoke_interaction.js
 * 结果：截图目录里的 smoke_交互*.png + log\白屏诊断.log 里 [SMOKE] 开头的行。
 *
 * 每步 { wait: 距上一步毫秒, run: 动作, shot: 截图名(可选), shotWait: 动作后多久截图(默认 600) }
 * 可用工具 window.__smoke（MainForm.SmokeJs 注入）：
 *   log(msg) / timed(label, fn) / click(el, label) / rightClick(el, label) / key('Escape')
 *   byText(按钮文字, 范围选择器?) / tabNamed('任务') / activeTable() / visible('.acct-ctx') / stats()
 *
 * 只做界面操作：开菜单、开弹窗、勾选、滚动、排序，不点任何会写库的按钮。
 */
window.__smokeSteps = [
  // ---- 1. 轻提示 + 确认框（Esc 取消）----
  { wait: 200, run: function () { GmUI.toast("success", "提示条测试"); }, shot: "交互01_提示条", shotWait: 300 },
  {
    wait: 100,
    run: function () {
      GmUI.confirm("确认框测试：随后按 Esc 取消", "测试").then(function (ok) { __smoke.log("确认框 Esc 返回 " + ok); });
    },
    shot: "交互02_确认框",
    shotWait: 400,
  },
  { wait: 100, run: function () { __smoke.key("Escape"); } },
  { wait: 300, run: function () { __smoke.log("确认框残留 " + __smoke.visible(".gm-confirm")); } },

  // ---- 2. 左栏右键：账号 → 角色（开新菜单时旧菜单自动关）----
  { wait: 100, run: function () { __smoke.rightClick(document.querySelector(".account-pane.accounts tbody tr"), "账号右键"); }, shot: "交互03_账号右键", shotWait: 400 },
  { wait: 100, run: function () { __smoke.rightClick(document.querySelector(".account-pane.chars tbody tr"), "角色右键"); }, shot: "交互04_角色右键", shotWait: 400 },
  { wait: 100, run: function () { __smoke.log("角色右键后可见菜单 " + __smoke.visible(".acct-ctx") + "（应为 1）"); document.body.click(); } },
  { wait: 300, run: function () { __smoke.log("点空白后可见菜单 " + __smoke.visible(".acct-ctx") + "（应为 0）"); } },

  // ---- 3. 背包：物品右键（只看菜单）----
  { wait: 100, run: function () { __smoke.tabNamed("背包"); } },
  { wait: 900, run: function () { __smoke.rightClick(document.querySelector(".workspace .mt tbody tr"), "背包右键"); }, shot: "交互05_背包右键", shotWait: 400 },
  { wait: 100, run: function () { __smoke.key("Escape"); } },
  { wait: 300, run: function () { __smoke.log("Esc 后可见菜单 " + __smoke.visible(".acct-ctx") + "（应为 0）"); } },

  // ---- 4. 任务：大表虚拟滚动 + 勾选 + 表头全选 ----
  { wait: 100, run: function () { __smoke.tabNamed("任务"); } },
  {
    wait: 1200,
    run: function () {
      var w = __smoke.activeTable();
      if (!w) { __smoke.log("任务表 找不到"); return; }
      __smoke.log("任务表 总高 " + w.scrollHeight + "px / 已渲染行 " + w.querySelectorAll("tbody.gm-body tr").length);
      __smoke.timed("任务表滚动", function () { w.scrollTop = 2400; });
    },
    shot: "交互06_任务滚动",
    shotWait: 500,
  },
  {
    wait: 100,
    run: function () {
      var w = __smoke.activeTable();
      var rows = w ? w.querySelectorAll("tbody.gm-body tr") : [];
      var th = w && w.querySelector("thead th");
      __smoke.log("滚动后 已渲染行 " + rows.length + " / 首行序号 " + (rows[0] ? rows[0].getAttribute("data-i") : "无") +
        " / 表头离顶 " + (th ? Math.round(th.getBoundingClientRect().top - w.getBoundingClientRect().top) : "无") + "px（应为 0）");
      __smoke.click(w && w.querySelector("tbody.gm-body td.gm-sel input"), "任务勾选一行");
    },
    shot: "交互07_任务勾选",
    shotWait: 400,
  },
  { wait: 100, run: function () { var w = __smoke.activeTable(); __smoke.click(w && w.querySelector("thead th.gm-sel input"), "任务表头全选"); } },
  {
    wait: 500,
    run: function () {
      var w = __smoke.activeTable();
      __smoke.log("全选后 可见行已勾 " + (w ? w.querySelectorAll("tbody.gm-body td.gm-sel input:checked").length : 0));
      __smoke.click(w && w.querySelector("thead th.gm-sel input"), "任务表头取消全选");
    },
  },
  { wait: 400, run: function () { var w = __smoke.activeTable(); __smoke.log("取消后 可见行已勾 " + (w ? w.querySelectorAll("tbody.gm-body td.gm-sel input:checked").length : 0)); } },

  // ---- 5. 连接管理：排序 + 新建连接弹窗（Esc 关，不保存）+ 连接表右键 ----
  { wait: 100, run: function () { __smoke.click(__smoke.byText("连接管理"), "打开连接管理"); } },
  {
    wait: 800,
    run: function () {
      var ths = document.querySelectorAll(".workspace .gm-table thead th"), th = null;
      for (var i = 0; i < ths.length; i++) if ((ths[i].textContent || "").replace(/\s/g, "").indexOf("名称") === 0) th = ths[i];
      __smoke.click(th, "名称列排序");
    },
    shot: "交互08_连接排序",
    shotWait: 400,
  },
  { wait: 100, run: function () { __smoke.click(__smoke.byText("＋新建连接"), "新建连接弹窗"); }, shot: "交互09_新建连接弹窗", shotWait: 500 },
  { wait: 100, run: function () { __smoke.key("Escape"); } },
  {
    wait: 300,
    run: function () {
      __smoke.log("Esc 后弹窗残留 " + __smoke.visible(".gm-dialog .dlg"));
      __smoke.rightClick(document.querySelector(".workspace .gm-table tbody.gm-body tr"), "连接表右键");
    },
    shot: "交互10_连接右键",
    shotWait: 400,
  },
  { wait: 100, run: function () { __smoke.key("Escape"); } },

  // ---- 6. 发送邮件：物品右键快捷菜单（不点发送）----
  { wait: 300, run: function () { __smoke.tabNamed("发送邮件"); } },
  { wait: 1200, run: function () { __smoke.rightClick(document.querySelector(".workspace .mt tbody tr"), "物品右键"); }, shot: "交互11_物品右键", shotWait: 400 },
  { wait: 100, run: function () { __smoke.key("Escape"); } },

  // ---- 7. 日志面板收起 / 展开 ----
  { wait: 300, run: function () { __smoke.click(__smoke.byText("收起", ".cl-log"), "日志收起"); }, shot: "交互12_日志收起", shotWait: 400 },
  { wait: 100, run: function () { __smoke.click(__smoke.byText("展开", ".cl-log"), "日志展开"); } },
  { wait: 500, run: function () { __smoke.log("结束时可见菜单 " + __smoke.visible(".acct-ctx") + " / 弹窗 " + __smoke.visible(".dlg-mask")); } },
];
