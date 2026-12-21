/* 背包页计时（开发用）：打开背包 → 切走再切回 → 换角色。配合 GMTOOL_TRACE=1 看后端分段耗时。
 *   powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_bag.js -ConnectHost 192.168.200.131 -Name 背包
 */
function bagRows() {
  var w = document.querySelector(".workspace .mt-wrap");
  return w ? w.querySelectorAll("tbody tr").length : -1;
}
window.__smokeSteps = [
  { wait: 300, run: function () { __smoke.tabNamed("背包"); } },
  { wait: 2500, run: function () { __smoke.log("[背包] 首次打开后行数 " + bagRows()); __smoke.tabNamed("发送邮件"); } },
  { wait: 800, run: function () { __smoke.tabNamed("背包"); } },
  { wait: 2000, run: function () { __smoke.log("[背包] 切回后行数 " + bagRows()); __smoke.click(document.querySelector(".account-pane.chars tbody tr:nth-child(2)"), "换第 2 个角色"); }, shot: "背包_换角色", shotWait: 1500 },
  { wait: 2500, run: function () { __smoke.log("[背包] 换角色后行数 " + bagRows()); __smoke.click(document.querySelector(".account-pane.chars tbody tr:nth-child(1)"), "换回第 1 个角色"); } },
  { wait: 2500, run: function () { __smoke.log("[背包] 结束"); } },
];
