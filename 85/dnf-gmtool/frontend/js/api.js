/**
 * 后端通道：Miniblink 原生桥 window.__nativeInvoke → C# GmApiDispatcher（方法表见 共用函数.md）。
 *
 *   await gmApi.call("方法名", 参数1, 参数2…)   成功返回 data，失败抛 Error（后端 error 文本）
 *   gmOn("事件名", fn)                           后端广播（目前有 "launcher"：登录器配置变了）
 *
 * 没有桥 = 浏览器静态预览（python -m http.server 托管 frontend），用下面的假数据兜底只看布局；
 * 地址加 ?preview=0 可关掉兜底。
 */
(function () {
  var mbSeq = 0;
  var mbPending = {};
  var prevBridgeResult = window.__onBridgeResult;

  window.__onBridgeResult = function (callbackId, resp) {
    var entry = mbPending[callbackId];
    if (entry) {
      delete mbPending[callbackId];
      if (resp && resp.ok === false) {
        entry.reject(new Error(resp.error || "接口失败"));
      } else {
        entry.resolve(resp && Object.prototype.hasOwnProperty.call(resp, "data") ? resp.data : resp);
      }
      return;
    }
    if (typeof prevBridgeResult === "function") {
      prevBridgeResult(callbackId, resp);
    }
  };

  /** 后端广播：window.__gmEvent(evt, origin)，origin 是发起方桥前缀，自己发起的不回调。 */
  var gmListeners = {};
  window.gmOn = function (evt, fn) {
    (gmListeners[evt] = gmListeners[evt] || []).push(fn);
  };
  window.__gmEvent = function (evt, origin) {
    if (origin && origin === (window.__MB_PREFIX__ || "mb_")) return;
    (gmListeners[evt] || []).forEach(function (fn) {
      try { fn(origin); } catch (e) { /* ignore */ }
    });
  };

  window.__mbCall = function (name, args) {
    return new Promise(function (resolve, reject) {
      var id = (window.__MB_PREFIX__ || "mb_") + (++mbSeq);
      mbPending[id] = { resolve: resolve, reject: reject };
      try {
        window.__nativeInvoke(id, String(name || ""), JSON.stringify(args || []));
      } catch (err) {
        delete mbPending[id];
        reject(err);
      }
    });
  };
})();

window.gmApi = {
  _miniblink() {
    return typeof window.__nativeInvoke === "function";
  },

  /** 桥在页面脚本运行前就注入好了，不用等；保留给旧调用方 await。 */
  ready() {
    return Promise.resolve();
  },

  call(name, ...args) {
    if (this._miniblink()) return window.__mbCall(name, args);
    if (!this._previewAllowed()) return Promise.reject(new Error("后端未就绪，无法调用：" + name));
    return Promise.resolve().then(() => this._fallback(name, args));
  },

  /** 假数据兜底的闸门：?preview=0 可以在浏览器里关掉兜底，用来验证真实报错。 */
  _previewAllowed() {
    try {
      return new URLSearchParams(window.location.search).get("preview") !== "0";
    } catch (err) {
      return true;
    }
  },

  /** 浏览器预览下用 <input type=file> 兜底选 PVF。 */
  _pickFileFallback() {
    return new Promise((resolve) => {
      const input = document.createElement("input");
      input.type = "file";
      input.accept = ".pvf";
      input.style.display = "none";
      input.addEventListener("change", () => {
        const file = input.files && input.files[0];
        document.body.removeChild(input);
        resolve(file ? { path: file.name, cancelled: false, browser: true } : { path: "", cancelled: true });
      });
      document.body.appendChild(input);
      input.click();
    });
  },

  _fallback(name, args) {
    if (name === "ping") return { pong: true };
    if (name === "get_app_info") {
      return {
        name: "定制工具",
        author: "很大丶1184582324",
        version: "20260914",
        db_connected: false,
        pvf_loaded: false,
        stage: "db-search",
        stage_hint: "先到「登录」页连库，再打开「账号管理」搜账号/角色。",
        current: window.gmUtil ? window.gmUtil.emptyCurrent() : { uid: null, cno: null, name: "", account: "" },
      };
    }
    if (name === "get_db_form") {
      // 浏览器预览兜底：没有 pywebview 就没有后端，给一个可自由编辑的表单。
      return {
        host: window.localStorage.getItem("gmPreviewHost") || "127.0.0.19.153",
        port: Number(window.localStorage.getItem("gmPreviewPort") || 3306),
        user: window.localStorage.getItem("gmPreviewUser") || "game",
        password: "",
        remember: true,
        auto_login: false,
        connected: false,
      };
    }
    if (name === "connect_db") {
      throw new Error("浏览器预览无法连库，请用 grok制作\\run.bat 打开桌面窗口");
    }
    if (name === "disconnect_db") {
      return { connected: false, message: "数据库已断开" };
    }
    if (name === "pick_pvf_file") {
      return this._pickFileFallback();
    }
    if (name === "import_pvf") {
      throw new Error("浏览器预览无法解析 PVF，请用 grok制作\\run.bat 打开桌面窗口");
    }
    if (name === "set_db_auto_login") {
      return { auto_login: !!((args && args[0]) || false) };
    }
    if (name === "auto_load_pvf_cache") {
      return { pvf_loaded: false, skipped: true, message: "浏览器预览无法加载 PVF 缓存" };
    }
    if (name === "list_pvf_caches") {
      return {
        caches: [],
        current_md5: "",
        pvf_loaded: false,
        cache_dir: "",
        cache_version: "",
        load_detail: true,
      };
    }
    if (name === "log_poll") return { lines: [], next: 0, total: 0 };
    if (name === "log_clear") return { cleared: true, next: 0, total: 0 };
    if (name === "app_log") return { id: 0 };
    if (name === "crash_poll_job") {
      return { running: false, state: "idle", items: [], item_next: 0, percent: 0, message: "" };
    }
    if (name === "item_search_status") {
      return {
        ready: true,
        scanning: false,
        stale: false,
        exists: true,
        created_at: "2026-09-15 14:56:25",
        scanned_at: "2026-09-15 14:56:25",
        char_count: 49284,
        row_count: 3621476,
        message: "浏览器预览用示例结果，真机请用 grok制作\\run.bat 连库",
      };
    }
    if (name === "item_search_poll") {
      return { running: false, state: "idle", phase: "", current: 0, total: 0, percent: 0, message: "" };
    }
    if (name === "item_search_start_scan" || name === "item_search_cancel") {
      throw new Error("浏览器预览无法建索引，请用 grok制作\\run.bat 打开桌面窗口");
    }
    if (name === "item_search") {
      const itemId = Number((args && args[0]) || 0);
      const allRows = [
        { row_key: "41966:18013889:900", account: "2829626232", name: "我保护你", cno: 41966, uid: 18013889, item_id: itemId || 900, item_name: itemId ? ("代码 " + itemId) : "魔锤", rarity: 4, item_type: 2, detail: "快捷栏#4", qty: 999, slots: [{ loc: "inventory", part: "快捷栏", slot: 4, qty: 999 }] },
        { row_key: "28543:18010093:111", account: "acc-b", name: "乙", cno: 28543, uid: 18010093, item_id: itemId || 111, item_name: itemId ? ("代码 " + itemId) : "无色小晶块", rarity: 0, item_type: 3, detail: "消耗品#63", qty: 500, slots: [{ loc: "inventory", part: "消耗品", slot: 63, qty: 500 }] },
        { row_key: "33296:18011381:3", account: "acc-c", name: "丙", cno: 33296, uid: 18011381, item_id: itemId || 3, item_name: itemId ? ("代码 " + itemId) : "代码 3", rarity: 3, item_type: 2, detail: "仓库#2", qty: 120, slots: [{ loc: "cargo", part: "仓库", slot: 2, qty: 120 }] },
      ];
      return {
        item_id: itemId,
        item_name: itemId ? ("代码 " + itemId) : "",
        all_items: itemId <= 0,
        rows: allRows,
        total: allRows.length,
        holders: allRows.length,
        qty_total: 1619,
        page: 1,
        page_size: 50,
        page_count: 1,
        limited: false,
      };
    }
    if (name === "search_characters") {
      const keyword = String((args && args[0]) || "").trim();
      const type = (args && args[1]) || "all";
      const table = [
        { uid: 18013889, cno: 41966, name: "我保护你", account: "2829626232", lev: 100, job_name: "鬼剑士", deleted: false, online: false },
        { uid: 18010093, cno: 28543, name: "乙", account: "acc-b", lev: 90, job_name: "格斗家", deleted: false, online: true },
        { uid: 18011381, cno: 33296, name: "丙", account: "acc-c", lev: 80, job_name: "神枪手", deleted: false, online: false },
      ];
      // 按查询方式过滤，跟真后端一样：全部 / 账号 / 角色名 / UID / CID
      const hit = table.filter((row) => {
        if (!keyword) return true;
        if (type === "all") {
          return (
            row.account.indexOf(keyword) >= 0 ||
            row.name.indexOf(keyword) >= 0 ||
            String(row.uid) === keyword ||
            String(row.cno) === keyword
          );
        }
        if (type === "account") return row.account.indexOf(keyword) >= 0;
        if (type === "cName") return row.name.indexOf(keyword) >= 0;
        if (type === "uid") return String(row.uid) === keyword;
        if (type === "cid" || type === "cNo") return String(row.cno) === keyword;
        return String(row.cno) === keyword || String(row.uid) === keyword;
      });
      return {
        accounts: hit.map((row) => ({ uid: row.uid, name: row.account, online: row.online, ip: "" })),
        characters: hit,
        keyword,
        search_type: type,
        online_count: hit.filter((row) => row.online).length,
      };
    }
    if (name === "list_account_characters") {
      const characters = [
        { uid: 18013889, cno: 41966, name: "我保护你", lev: 100, job_name: "鬼剑士", deleted: false, online: false },
        { uid: 18013889, cno: 41967, name: "小号", lev: 30, job_name: "鬼剑士", deleted: false, online: false },
      ];
      return { account: { uid: (args && args[0]) || 18013889, name: "2829626232" }, characters };
    }
    if (name === "select_character" || name === "select_account") {
      return { cno: (args && args[0]) || null, uid: (args && args[1]) || null };
    }
    if (name === "job_catalog") return { jobs: [] };
    if (name === "unpack_inventory") {
      // 浏览器预览：按角色返回一格，键跟 item_search 的 slots 对得上，方便试「打开」定位
      const bySlot = {
        41966: { key: "inventory:4", blob_key: "inventory", tab: "物品栏", slot: 4 },
        28543: { key: "inventory:63", blob_key: "inventory", tab: "物品栏", slot: 63 },
        33296: { key: "cargo:2", blob_key: "cargo", tab: "仓库", slot: 2 },
      };
      const row = bySlot[Number((args && args[0]) || 0)];
      return {
        items: row
          ? [
              Object.assign({}, row, {
                kind: "blob", ui_id: 0, item_id: 3, item_name: "代码 3",
                num: 5, num_grade: 5, enhance: 0, forge: 0, seal: false, durability: 0,
                increase_type: 0, increase_value: 0, type: 2, type_zh: "消耗品",
                orb: 0, otherworld: "0000", cover_magic: 0, seals: [], bytes_hex: "",
                empty: false, readonly: false,
                groups: row.blob_key === "cargo" ? ["all", "cargo"] : ["all", "quick", "consume"],
              }),
            ]
          : [],
        money: 0,
        pay_coin: 0,
        types: [],
      };
    }
    if (name === "list_mails") return { items: [], count: 0, include_received: true };
    if (name === "search_items") {
      const keyword = String((args && args[0]) || "");
      const all = [
        { id: 900, name: "魔锤", type: 2, type_zh: "礼盒/魔盒", rarity: 4, rarity_name: "史诗", min_level: 1, stack_limit: 1000 },
        { id: 111, name: "111", type: 3, type_zh: "材料", rarity: 4, rarity_name: "史诗", min_level: 1, stack_limit: 1000 },
        { id: 601155, name: "无色A.I头盔", type: 8, type_zh: "帽子装扮", is_avatar: true, rarity: 3, rarity_name: "神器", min_level: 1, stack_limit: 1 },
      ];
      const items = keyword
        ? all.filter((row) => String(row.id).indexOf(keyword) >= 0 || row.name.indexOf(keyword) >= 0)
        : all;
      return { items, total: items.length, pvf_loaded: false };
    }
    if (name === "query_mail_catalog") {
      const q = (args && args[0]) || {};
      const keyword = String(q.keyword || "").trim();
      const all = [
        { id: 900, name: "魔锤", category: "stackable", type_tag: "[booster]", type: 2, type_zh: "礼包/魔盒", rarity: 4, rarity_name: "史诗", min_level: 1, stack_limit: 1000 },
        { id: 111, name: "无色小晶块", category: "stackable", type_tag: "[material]", type: 3, type_zh: "材料", rarity: 0, rarity_name: "普通", min_level: 1, stack_limit: 10000 },
        { id: 100051173, name: "冰花：绽放花瓣", category: "equipment", type_tag: "[coat]", type: 1, type_zh: "上衣", rarity: 4, rarity_name: "史诗", min_level: 105, stack_limit: 1 },
        { id: 601155, name: "无色A.I头盔", category: "equipment", type_tag: "[cap avatar]", type: 8, type_zh: "帽子装扮", is_avatar: true, rarity: 3, rarity_name: "神器", min_level: 1, stack_limit: 1 },
      ];
      const items = all.filter((row) => {
        if (keyword && String(row.id).indexOf(keyword) < 0 && row.name.indexOf(keyword) < 0) return false;
        if (q.rarity >= 0 && row.rarity !== q.rarity) return false;
        if (q.category === "equ_all" && row.category !== "equipment") return false;
        if (q.category === "stk_all" && row.category !== "stackable") return false;
        return true;
      });
      return {
        items,
        total: items.length,
        page: 1,
        page_size: q.page_size || 35,
        page_count: 1,
        pvf_loaded: true,
        categories: [
          { key: "all", label: "全部物品", group: "总览", count: all.length },
          { key: "equ_all", label: "全部装备", group: "装备", count: 2 },
          { key: "stk_all", label: "全部道具", group: "道具", count: 2 },
        ],
      };
    }
    if (name === "search_item_holder") {
      const itemId = Number((args && args[0]) || 0);
      const holders = [
        { cno: 41966, uid: 18013889, name: "我保护你", account: "2829626232", loc: "equipslot", slot: 3 },
      ];
      return { item_id: itemId, found: !!itemId, source: "avatar", pvf_loaded: false, slot: 3, slot_name: "鞋子", holders };
    }
    if (name === "get_item_info") {
      const id = Number((args && args[0]) || 0);
      const map = { 900: "魔锤", 111: "111", 601155: "无色A.I头盔" };
      const rarity = { 900: 4, 111: 4, 601155: 3 };
      return {
        id,
        name: map[id] || "",
        found: !!map[id],
        pvf_loaded: false,
        type: 0,
        type_zh: id === 601155 ? "时装" : "",
        rarity: rarity[id] || 0,
        rarity_name: ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"][rarity[id] || 0],
      };
    }
    // 浏览器预览：给几个示例品级，方便先看颜色（真机走 pvf_service）
    if (name === "get_item_rarities" || name === "get_item_rarity") {
      const ids = (name === "get_item_rarity" ? [args && args[0]] : (args && args[0]) || []).map(Number);
      const demo = { 900: 4, 111: 4, 601155: 3, 3: 5 };
      const items = {};
      ids.forEach((id) => {
        items[id] = demo[id] || 0;
      });
      return {
        id: ids[0] || 0,
        rarity: items[ids[0]] || 0,
        rarity_name: ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"][items[ids[0]] || 0],
        items,
        names: ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"],
        pvf_loaded: false,
      };
    }
    if (name === "char_backup_list") {
      // 浏览器预览：示例表清单 + 两个假备份文件，方便先看布局（真机走 char_backup_service）
      const table = (key, kind, title) => ({ key, kind, title, default: kind === "character" });
      return {
        tables: [
          table("taiwan_cain.charac_stat", "character", "角色属性"),
          table("taiwan_cain.charac_info", "character", "等级信息"),
          table("taiwan_cain.new_charac_quest", "character", "任务数据"),
          table("taiwan_cain.charac_quest_shop", "character", "QP商店"),
          table("taiwan_cain.charac_titlebook", "character", "称号簿"),
          table("taiwan_cain.pvp_result", "character", "PK段位"),
          table("taiwan_cain.charac_dimension_inout", "character", "副本限制"),
          table("taiwan_cain.charac_blood_dungeon_reward", "character", "无尽的祭坛"),
          table("taiwan_cain_2nd.inventory", "character", "背包"),
          table("taiwan_cain_2nd.charac_inven_expand", "character", "仓库"),
          table("taiwan_cain_2nd.skill", "character", "技能"),
          table("taiwan_cain_2nd.user_items", "character", "时装"),
          table("taiwan_cain_2nd.creature_items", "character", "宠物"),
          table("taiwan_cain.account_cargo", "account", "账号金库"),
          table("taiwan_cain.member_dungeon", "account", "副本难度"),
          table("taiwan_login.member_premium", "account_risk", "账号契约"),
          table("taiwan_login_play.member_key_option", "account_risk", "按键设置"),
        ],
        files: [
          { name: "我保护你_41966_20260915_233000.zip", path: "D:\\char_bak\\我保护你_41966_20260915_233000.zip", size: 187392, mtime_text: "2026-09-15 23:30:00" },
          { name: "我保护你_41966_20260914_210000.sql", path: "D:\\char_bak\\我保护你_41966_20260914_210000.sql", size: 96256, mtime_text: "2026-09-14 21:00:00" },
        ],
      };
    }
    if (name === "window_get_topmost") {
      return { topmost: false };
    }
    if (name === "window_set_topmost") {
      const next = !!(args && args[0]);
      return { ok: true, topmost: next, message: next ? "已置顶全部窗口（预览）" : "已取消置顶（预览）" };
    }
    if (name === "launcher_get_settings" || name === "launcher_save_settings") {
      return Object.assign({
        server_address: "192.168.200.131",
        client_path: "",
        pvf_source_path: "",
        account: "",
        password: "",
        uid: "",
        remember_password: true,
        kill_dnf: false,
        copy_pvf: false,
        fixed_token: "",
        token_mode: "public",
        public_key: "",
        private_key: "",
        config_dir: "",
        give_cera: false,
        give_cera_point: false,
        give_avatar_coin: false,
      }, (name === "launcher_save_settings" && args && args[0]) ? args[0] : {});
    }
    if (String(name || "").indexOf("welfare_") === 0) {
      return this._welfareFallback(name, args);
    }
    throw new Error("请用 grok制作\\run.bat 打开桌面窗口（浏览器预览无法连库）");
  },

  _welfareFallback(name) {
    const status = {
      running: false,
      busy: false,
      status: "福利服务未启动（浏览器预览）",
      seconds_to_next: -1,
      hint: "请用 run.bat 打开桌面窗口才能挂机发放",
    };
    const templates = [
      {
        id: "demo1",
        name: "900",
        enabled: true,
        drawMode: "all",
        drawCount: 1,
        sender: "很大丶1184582324",
        message: "",
        item_count: 2,
        gold: 0,
        cera: 610000,
        ceraPoint: 0,
        preview: "魔锤 x30",
        used_by: ["默认"],
        used_text: "默认",
        created: "2023-01-09 20:11:00",
        updated: "2026-09-14 23:30:00",
        rewards: [
          {
            id: "r0", itemID: 0, itemName: "", num: 0, gold: 0, cera: 610000, ceraPoint: 0,
            mailType: "普通邮件", enhanceValue: 0, forgeLevel: 0, increaseType: 0, increaseValue: 0,
            seal: 0, topGrade: 0, endurance: 0,
          },
          {
            id: "r1", itemID: 900, itemName: "魔锤", num: 30, gold: 0, cera: 0, ceraPoint: 0,
            mailType: "普通邮件", enhanceValue: 0, forgeLevel: 0, increaseType: 0, increaseValue: 0,
            seal: 0, topGrade: 0, endurance: 0,
          },
          {
            id: "r2", itemID: 601155, itemName: "无色A.I头盔", num: 1, gold: 0, cera: 0, ceraPoint: 0,
            mailType: "时装邮件", enhanceValue: 0, forgeLevel: 0, increaseType: 0, increaseValue: 0,
            seal: 0, topGrade: 0, endurance: 0,
          },
        ],
      },
      {
        id: "demo2",
        name: "111",
        drawMode: "all",
        drawCount: 1,
        sender: "很大丶1184582324",
        message: "",
        item_count: 1,
        gold: 0,
        cera: 0,
        ceraPoint: 0,
        preview: "111 x1",
        used_by: [],
        used_text: "（未使用）",
        created: "2026-09-14 23:00:00",
        updated: "2026-09-14 23:20:00",
        rewards: [
          {
            id: "r3", itemID: 111, itemName: "111", num: 1, gold: 0, cera: 0, ceraPoint: 0,
            mailType: "普通邮件", enhanceValue: 0, forgeLevel: 0, increaseType: 0, increaseValue: 0,
            seal: 0, topGrade: 0, endurance: 0,
          },
        ],
      },
    ];
    const schemes = [
      {
        id: "s2",
        name: "整点福利",
        enabled: true,
        scheduleMode: "timed",
        schedule_name: "定时发放",
        schedule_text: "09:00:00 / 21:00:00",
        times: ["09:00:00", "21:00:00"],
        intervalSeconds: 10,
        intervalMinutes: 30,
        intervalHours: 1,
        loopCount: 0,
        firedCount: 0,
        loop_text: "无限",
        repeatDaily: true,
        sendOnline: true,
        sendChosen: false,
        filterBot: true,
        minLev: 1,
        maxLev: 100,
        chosenCount: 1,
        groupIds: ["demo1", "demo2"],
        groups_text: "900、111",
        today_text: "0/2",
        today_done: 0,
        today_total: 2,
        target_text: "在线玩家",
        level_text: "1-100",
      },
      {
        id: "s1",
        name: "默认",
        enabled: true,
        scheduleMode: "timed",
        schedule_name: "定时发放",
        schedule_text: "21:47:00",
        times: ["21:47:00"],
        intervalMinutes: 30,
        intervalHours: 1,
        loopCount: 0,
        firedCount: 0,
        loop_text: "无限",
        repeatDaily: true,
        sendOnline: true,
        sendChosen: false,
        filterBot: true,
        minLev: 1,
        maxLev: 100,
        chosenCount: 1,
        groupIds: ["demo1"],
        groups_text: "900",
        today_text: "0/1",
        today_done: 0,
        today_total: 1,
        target_text: "在线玩家",
        level_text: "1-100",
      },
    ];
    const blankReward = {
      itemID: 0, itemName: "", num: 1, gold: 0, cera: 0, ceraPoint: 0,
      mailType: "普通邮件", enhanceValue: 0, forgeLevel: 0,
      increaseType: 0, increaseValue: 0, seal: 0, topGrade: 0, endurance: 0,
    };
    if (name === "welfare_list_templates" || name === "welfare_status") {
      return Object.assign({ templates }, status);
    }
    if (name === "welfare_list_schemes") return Object.assign({ schemes }, status);
    if (name === "welfare_list_logs") return Object.assign({ logs: [], scheme_names: ["默认"] }, status);
    if (name === "welfare_blank_template") {
      return {
        template: {
          id: "", name: "", enabled: true, drawMode: "all", drawCount: 1,
          sender: "很大丶1184582324", message: "", rewards: [], item_count: 0,
          gold: 0, cera: 0, ceraPoint: 0, preview: "（空礼包）",
          used_by: [], used_text: "（未使用）",
        },
      };
    }
    if (name === "welfare_blank_reward") return { reward: blankReward };
    if (name === "welfare_blank_scheme") {
      return {
        scheme: {
          id: "", name: "新福利方案", enabled: true, scheduleMode: "timed",
          schedule_name: "定时发放", schedule_text: "20:00",
          times: ["20:00:00"], intervalMinutes: 30, intervalHours: 1,
          loopCount: 0, firedCount: 0, loop_text: "无限",
          repeatDaily: true, sendOnline: true, sendChosen: false, filterBot: true,
          minLev: 1, maxLev: 100, chosenCount: 1, groupIds: [],
          groups_text: "（没有启用的福利道具）", today_text: "0/1", today_done: 0, today_total: 1,
        },
      };
    }
    if (name === "welfare_save_template" || name === "welfare_copy_template") {
      return { template: templates[0], message: "浏览器预览不保存" };
    }
    if (name === "welfare_save_scheme") {
      return { scheme: schemes[0], message: "浏览器预览不保存" };
    }
    if (name === "welfare_preview") {
      return { note: "浏览器预览无法试算在线玩家", online: [], chosen: [] };
    }
    return Object.assign({ templates, schemes, logs: [], scheme_names: ["默认"], reward: blankReward }, status);
  },
};
