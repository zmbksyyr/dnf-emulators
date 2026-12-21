/* 服务器页自测（开发用）：只看界面，不连 SSH。
 *   powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_server.js
 */
window.__smokeSteps = [
  { wait: 300, run: function () { __smoke.tabNamed("服务器"); }, shot: "服务器01_终端", shotWait: 900 },
  {
    wait: 100,
    run: function () {
      var page = document.querySelector(".page-server");
      __smoke.log("服务器页 " + (page ? "已渲染" : "没找到") + " / 服务器下拉 " + document.querySelectorAll(".srv-pick option").length + " 项 / 常用命令 " + document.querySelectorAll(".srv-snip").length + " 个");
      __smoke.click(__smoke.byText("文件", ".srv-tabs"), "文件页签");
    },
    shot: "服务器02_文件",
    shotWait: 600,
  },
  {
    wait: 100,
    run: function () {
      __smoke.log("文件表 " + (document.querySelector(".srv-file-table .mt, .srv-file-table table") ? "有" : "无") + " / 工具栏按钮 " + document.querySelectorAll(".srv-filebar .btn").length);
      __smoke.click(__smoke.byText("编辑", ".srv-side"), "编辑常用命令");
    },
    shot: "服务器03_编辑常用命令",
    shotWait: 500,
  },
  { wait: 100, run: function () { __smoke.click(__smoke.byText("完成", ".srv-side"), "完成编辑"); } },
  { wait: 300, run: function () { __smoke.rightClick(document.querySelector(".srv-file-table"), "文件空白右键"); }, shot: "服务器04_空白右键", shotWait: 400 },
  { wait: 100, run: function () { __smoke.log("右键菜单可见 " + __smoke.visible(".acct-ctx") + "（应为 1）"); __smoke.key("Escape"); } },
];
