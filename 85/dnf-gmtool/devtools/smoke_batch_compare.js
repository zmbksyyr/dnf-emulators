/* 合并查询结果对比（开发用）：同一批账号 / 角色调 list_account_characters、get_wallet、unpack_inventory，
 * 把每个结果的指纹记进日志。跑两遍（一遍默认合并查询，一遍 GMTOOL_NO_BATCH=1 逐条查），两份指纹应完全一样。
 *   $env:GMTOOL_NO_BATCH='';  powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_batch_compare.js -ConnectHost 192.168.200.131 -Name 对比_合并
 *   $env:GMTOOL_NO_BATCH='1'; powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 -Script devtools\smoke_batch_compare.js -ConnectHost 192.168.200.131 -Name 对比_逐条
 * 只读，不改库。
 */
(function () {
  function fnv(str) {
    var h = 0x811c9dc5;
    for (var i = 0; i < str.length; i++) {
      h ^= str.charCodeAt(i);
      h = (h + ((h << 1) + (h << 4) + (h << 7) + (h << 8) + (h << 24))) >>> 0;
    }
    return ("0000000" + h.toString(16)).slice(-8);
  }
  function log(s) { window.__smoke.log("[对比] " + s); }
  function call(name, args) { return window.gmApi.call.apply(window.gmApi, [name].concat(args)); }

  async function record(label, name, args) {
    try {
      var data = await call(name, args);
      var s = JSON.stringify(data);
      log(label + " len=" + s.length + " hash=" + fnv(s));
      return data;
    } catch (err) {
      log(label + " 出错 " + (err && err.message));
      return null;
    }
  }

  window.__batchCompare = async function () {
    var browse = await call("search_characters", ["", "all", 40, 0, "both"]);
    var accounts = (browse && browse.accounts) || [];
    var chars = (browse && browse.characters) || [];
    log("账号 " + accounts.length + " 个 / 角色 " + chars.length + " 个");
    for (var i = 0; i < accounts.length && i < 25; i++) {
      var uid = accounts[i].uid;
      await record("list_account_characters uid=" + uid, "list_account_characters", [uid]);
      await record("get_wallet uid=" + uid, "get_wallet", [uid, 0]);
    }
    for (var j = 0; j < chars.length && j < 15; j++) {
      var c = chars[j];
      await record("get_wallet uid=" + c.uid + " cno=" + c.cno, "get_wallet", [c.uid, c.cno]);
      var bag = await record("unpack_inventory cno=" + c.cno, "unpack_inventory", [c.cno, false]);
      if (bag && bag.items) {
        var kinds = {};
        bag.items.forEach(function (it) { kinds[it.kind] = (kinds[it.kind] || 0) + 1; });
        log("unpack_inventory cno=" + c.cno + " 各类行数 " + JSON.stringify(kinds));
      }
    }
    log("完成");
  };
})();

window.__smokeSteps = [
  { wait: 1500, run: function () { window.__batchCompare(); } },
  { wait: 15000, run: function () { __smoke.log("[对比] 结束"); } },
];
