/* 滚轮翻页自测（开发用）：在账号表 / 背包表上连发几格滚轮，看翻的页数和格数对不对得上。
 *   powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_wheel.js -ConnectHost 192.168.200.131 -Name 滚轮
 * 期望：同一瞬间滚 3 格 → 翻 3 页（以前 120ms 内的后两格被丢掉，只翻 1 页）；再往回滚 1 格 → 退 1 页。
 */
(function () {
  function wheel(el, dy, times) {
    for (var i = 0; i < times; i++) {
      el.dispatchEvent(new WheelEvent("wheel", { deltaY: dy, deltaMode: 0, bubbles: true, cancelable: true }));
    }
  }
  function accPageText() {
    var pg = document.querySelector(".account-pane.accounts .pane-pg span");
    return pg ? pg.textContent.trim() : "(没有分页)";
  }
  function firstAccUid() {
    var td = document.querySelector(".account-pane.accounts tbody tr td:nth-child(2)");
    return td ? td.textContent.trim() : "";
  }
  window.__wheelTest = {
    acc3: function () {
      var w = document.querySelector(".account-pane.accounts .pane-body");
      if (!w) { __smoke.log("[滚轮] 找不到账号表"); return; }
      __smoke.log("[滚轮] 账号表 滚前 页 " + accPageText() + " 首行 UID " + firstAccUid());
      wheel(w, 100, 3);
    },
    accBack1: function () {
      __smoke.log("[滚轮] 账号表 连滚 3 格后 页 " + accPageText() + " 首行 UID " + firstAccUid());
      var w = document.querySelector(".account-pane.accounts .pane-body");
      wheel(w, -100, 1);
    },
    accDone: function () {
      __smoke.log("[滚轮] 账号表 回滚 1 格后 页 " + accPageText() + " 首行 UID " + firstAccUid());
    },
    pad: function () {
      // 触控板：很多个小增量，攒满一格（100）才翻一页
      var w = document.querySelector(".account-pane.accounts .pane-body");
      __smoke.log("[滚轮] 触控板前 页 " + accPageText());
      for (var i = 0; i < 9; i++) wheel(w, 25, 1); // 225 → 2 页
    },
    padDone: function () {
      __smoke.log("[滚轮] 触控板 9×25 后 页 " + accPageText() + "（应比触控板前多 2 页）");
    },
  };
})();

window.__smokeSteps = [
  { wait: 800, run: function () { __wheelTest.acc3(); } },
  { wait: 400, run: function () { __wheelTest.accBack1(); } },
  { wait: 400, run: function () { __wheelTest.accDone(); } },
  { wait: 300, run: function () { __wheelTest.pad(); } },
  { wait: 400, run: function () { __wheelTest.padDone(); } },
];
