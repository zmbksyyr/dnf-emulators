/* 登录器页 + 顶部打码开关自测（开发用，只看界面，不点复制 / 登录 / 注册 / 使用）。
 *   powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_launcher_pvf.js
 */
window.__smokeSteps = [
  { wait: 300, run: function () { __smoke.tabNamed("登录器"); }, shot: "登录器01_两个分区", shotWait: 1500 },
  {
    wait: 100,
    run: function () {
      var rows = document.querySelectorAll(".lp-pvf-table tbody tr");
      var picked = document.querySelector(".lp-pvf-table tbody tr.picked .lp-fname");
      var stat = document.querySelector(".lp-pvf-foot .bp-stat");
      __smoke.log("PVF 表 本页 " + rows.length + " 行 / 页码 " + (stat ? stat.textContent : "无翻页") +
        " / 使用中 " + (picked ? picked.textContent.trim() : "无") + " / 使用按钮 " + document.querySelectorAll(".lp-op .btn").length);
      // 单击别的行：只应选中，不改复制源
      var other = null;
      for (var i = 0; i < rows.length; i++) if (!rows[i].classList.contains("picked")) { other = rows[i]; break; }
      if (other) __smoke.click(other, "单击其它行");
    },
    shot: "登录器02_单击只选中",
    shotWait: 500,
  },
  {
    wait: 100,
    run: function () {
      var picked = document.querySelector(".lp-pvf-table tbody tr.picked .lp-fname");
      __smoke.log("单击后 选中行 " + document.querySelectorAll(".lp-pvf-table tbody tr.on").length + " / 使用中仍是 " + (picked ? picked.textContent.trim() : "无"));
      var mask = document.querySelector(".cb-row .cb-chk input[type=checkbox]:not([v-model])");
      var labels = document.querySelectorAll(".cb-row .cb-chk");
      for (var i = 0; i < labels.length; i++) if (labels[i].textContent.indexOf("打码") >= 0) labels[i].querySelector("input").click();
      setTimeout(function () {
        var ins = document.querySelectorAll(".cb-row input.cin");
        var types = [];
        for (var k = 0; k < ins.length; k++) types.push(ins[k].type);
        __smoke.log("打码后输入框类型 " + types.join(","));
      }, 100);
    },
    shot: "登录器03_顶部打码",
    shotWait: 500,
  },
  {
    wait: 100,
    run: function () {
      var labels = document.querySelectorAll(".cb-row .cb-chk");
      for (var i = 0; i < labels.length; i++) if (labels[i].textContent.indexOf("打码") >= 0) labels[i].querySelector("input").click();
    },
  },
];
