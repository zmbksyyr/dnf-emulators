/** 前端共用函数。清单见仓库根目录 共用函数.md。不要在页面里再写 toast / 选角色 / 强化档位。 */
(function () {
  function emptyCurrent() {
    return { uid: null, cno: null, name: "", account: "" };
  }

  function fromChar(row) {
    if (!row) return emptyCurrent();
    return {
      uid: row.uid || null,
      cno: row.cno || null,
      name: row.name || "",
      account: row.account || "",
    };
  }

  function applyAccount(current, row) {
    const next = current ? Object.assign({}, current) : emptyCurrent();
    if (!row) return next;
    if (next.uid !== row.uid) {
      next.cno = null;
      next.name = "";
    }
    next.uid = row.uid;
    next.account = row.name || "";
    return next;
  }

  function emptyWallet() {
    return { cera: 0, cera_point: 0, sp: 0, sp2: 0, tp: 0, tp2: 0, qp: 0 };
  }

  function errText(err) {
    return String((err && err.message) || err || "未知错误");
  }

  function pad2(value) {
    return value < 10 ? "0" + value : String(value);
  }

  /** 脏数据转整数，失败回 fallback。 */
  function asInt(value, fallback) {
    const num = Number(value);
    if (!isFinite(num)) return fallback === undefined ? 0 : fallback;
    return Math.trunc(num);
  }

  /** `0小时00分00秒`（分也补零）。福利倒计时 / 已用时都走这个，别各写一份。 */
  function formatDuration(seconds) {
    const safe = Math.max(0, Math.floor(Number(seconds) || 0));
    const hours = Math.floor(safe / 3600);
    const minutes = Math.floor((safe % 3600) / 60);
    return hours + "小时" + pad2(minutes) + "分" + pad2(safe % 60) + "秒";
  }

  // -------------------------------------------------------------------------
  // 页面轮询计时器：`if (this.pollTimer) return` 那套不要再写
  //
  // owner 传组件实例（this），key 是这一路轮询的名字（"poll" / "log" / "clock"…）。
  // 同一个 owner + key 重复 start 不会起第二个定时器；deactivated 时用 stopTimers(owner)
  // 一次收干净，避免 keep-alive 页面在后台空转。
  // -------------------------------------------------------------------------
  const timerOwnerBags = typeof WeakMap === "function" ? new WeakMap() : null;

  function timerBag(owner) {
    if (!timerOwnerBags) {
      if (!owner.__gmTimers) owner.__gmTimers = {};
      return owner.__gmTimers;
    }
    let bag = timerOwnerBags.get(owner);
    if (!bag) {
      bag = {};
      timerOwnerBags.set(owner, bag);
    }
    return bag;
  }

  /** 起一路轮询。已经在跑就原样返回，不重复起。 */
  function startTimer(owner, key, fn, ms) {
    if (!owner || !key || typeof fn !== "function") return null;
    const bag = timerBag(owner);
    if (bag[key]) return bag[key];
    const id = setInterval(fn, Math.max(1, asInt(ms, 1000) || 1000));
    bag[key] = id;
    return id;
  }

  /** 停一路轮询（没起过也安全）。 */
  function stopTimer(owner, key) {
    if (!owner || !key) return;
    const bag = timerBag(owner);
    if (!bag[key]) return;
    clearInterval(bag[key]);
    delete bag[key];
  }

  /** 停掉这个 owner 的全部轮询（页面 deactivated / beforeUnmount 用）。 */
  function stopTimers(owner) {
    if (!owner) return;
    const bag = timerBag(owner);
    Object.keys(bag).forEach((key) => stopTimer(owner, key));
  }

  /** 长任务进度条文字。炸角色 / 全服索引共用（各自带自己的字段，缺的字段不会冒出来）。 */
  function jobProgressText(job, options) {
    const data = job || {};
    const opts = options || {};
    if (!data.message && !opts.busy) return "";
    const parts = [data.message || "处理中…"];
    if (data.total) parts.push(data.current + "/" + data.total + "（" + (data.percent || 0) + "%）");
    if (opts.found !== undefined && (data.kind === "scan" || opts.found)) parts.push("发现 " + opts.found);
    if (data.changed) parts.push("变更 " + data.changed);
    if (data.skipped) parts.push("跳过 " + data.skipped);
    if (data.deleted) parts.push("已删 " + data.deleted);
    if (data.failed) parts.push("失败 " + data.failed);
    if (data.speed) {
      const auto = data.phase === "export" || data.phase === "convert" ? "包/秒" : "角色/秒";
      parts.push(data.speed + " " + (opts.speedUnit || auto));
    }
    if (data.eta > 0) parts.push("剩余 " + data.eta + " 秒");
    return parts.join("  ·  ");
  }

  function nowStamp() {
    const date = new Date();
    return (
      pad2(date.getMonth() + 1) +
      "-" +
      pad2(date.getDate()) +
      " " +
      pad2(date.getHours()) +
      ":" +
      pad2(date.getMinutes()) +
      ":" +
      pad2(date.getSeconds())
    );
  }

  let logSeq = 0;
  const logHandlers = [];

  function log(text, level, source) {
    const entry = {
      id: "L" + (++logSeq),
      time: nowStamp(),
      level: level || "info",
      source: source || "",
      text: String(text || ""),
    };
    logHandlers.slice().forEach((fn) => {
      try {
        fn(entry);
      } catch (err) {
        /* ignore listener errors */
      }
    });
    return entry;
  }

  function onLog(handler) {
    if (typeof handler === "function") logHandlers.push(handler);
    return function off() {
      const index = logHandlers.indexOf(handler);
      if (index >= 0) logHandlers.splice(index, 1);
    };
  }

  /** 轻提示 + 记一条操作日志。type: success | warning | error | info（界面在 ui.js）。 */
  function toast(type, message) {
    const level = type === "error" ? "error" : type === "warning" ? "warn" : type === "success" ? "success" : "info";
    log(message, level);
    if (window.GmUI) window.GmUI.toast(type, message);
  }

  /** 确认框，返回 Promise<boolean>。type = "error" 时确定按钮为红色（界面在 ui.js）。 */
  function confirm(message, title, type) {
    if (!window.GmUI) return Promise.resolve(window.confirm(message));
    return window.GmUI.confirm(message, title, type);
  }

  function copyText(text) {
    const value = String(text || "");
    if (!value) return Promise.reject(new Error("没有可复制的内容"));
    const viaExec = () =>
      new Promise((resolve, reject) => {
        const el = document.createElement("textarea");
        el.value = value;
        el.setAttribute("readonly", "readonly");
        el.style.position = "fixed";
        el.style.left = "-9999px";
        document.body.appendChild(el);
        el.focus();
        el.select();
        try {
          if (!document.execCommand("copy")) throw new Error("copy failed");
          resolve();
        } catch (err) {
          reject(err);
        } finally {
          document.body.removeChild(el);
        }
      });
    if (navigator.clipboard && navigator.clipboard.writeText) {
      return navigator.clipboard.writeText(value).catch(viaExec);
    }
    return viaExec();
  }

  function hasAccount(current) {
    return !!(current && current.uid);
  }

  function hasChar(current) {
    return !!(current && current.cno);
  }

  function requireDb(info) {
    if (info && info.db_connected) return true;
    toast("warning", "请先连接数据库");
    return false;
  }

  function requireAccount(current) {
    if (hasAccount(current)) return true;
    toast("warning", "请先选择账号");
    return false;
  }

  function requireChar(current) {
    if (hasChar(current)) return true;
    toast("warning", "请先选择角色");
    return false;
  }

  function formatChar(row) {
    if (!row || !row.cno) return "";
    return (row.name || "-") + " (" + row.cno + ")";
  }

  function formatAccount(row) {
    if (!row || !row.uid) return "";
    return row.name || String(row.uid);
  }

  function formatTarget(current, emptyText) {
    if (hasChar(current)) {
      return "当前角色 " + formatChar(current) + "  ·  账号 " + (current.account || current.uid || "-");
    }
    if (hasAccount(current)) {
      return "已选账号 " + formatAccount(current) + "，请再点一个角色";
    }
    return emptyText || "请先在账号管理里选中角色";
  }

  function charRowClass({ row }) {
    if (!row) return "";
    if (row.deleted) return "row-deleted";
    if (row.online) return "row-online";
    return "";
  }

  function accountRowClass({ row }) {
    return row && row.online ? "row-online" : "";
  }

  function levels(max) {
    const out = [];
    for (let i = 0; i <= max; i += 1) out.push(String(i));
    return out;
  }

  function requirePvf(info) {
    if (info && info.pvf_loaded) return true;
    toast("warning", "请先加载 PVF 缓存");
    return false;
  }

  function formatSize(bytes) {
    const value = Number(bytes) || 0;
    if (value <= 0) return "—";
    const units = ["B", "KB", "MB", "GB"];
    let index = 0;
    let num = value;
    while (num >= 1024 && index < units.length - 1) {
      num /= 1024;
      index += 1;
    }
    return (index === 0 ? String(num) : num.toFixed(1)) + " " + units[index];
  }

  // -------------------------------------------------------------------------
  // 跨页定位：全服搜索 / 背包 / 物品高级编辑 共用。
  // 物品行的 key 就是 unpack_inventory 返回的 row.key（`{blob_key}:{slot}`），
  // 不要再自己拼一套坐标，也不要各页面再写一份「这个物品属于哪个子栏」。
  // -------------------------------------------------------------------------

  /** 物品行 → 背包/高级编辑的子栏 id。blob 栏直接看 blob_key，物品栏按 PVF 种类 + 槽位区间推。 */
  function itemTabIndex(row) {
    if (!row) return "all";
    const blobKey = row.blob_key || "";
    if (blobKey === "equipslot") return "wear";
    if (blobKey === "creature") return "pet-eq";
    if (blobKey === "cargo") return "cargo";
    if (blobKey === "account_cargo") return "safe";
    if (blobKey === "creature_items") return "pet";
    if (blobKey === "user_items") return "avatar";
    if (blobKey === "user_postals") return "mail";
    if (blobKey !== "inventory") return "all";
    const slot = Number(row.slot || 0);
    if (slot >= 3 && slot < 9) return "quick";
    const typeId = Number(row.type || 0);
    const range = (window.gmItem && window.gmItem.typeTabs ? window.gmItem.typeTabs : []).find(
      (item) => Number(item.type) === typeId
    );
    if (range && slot >= range.min && slot < range.max) return range.id;
    return "consume";
  }

  /** 账号管理：把本行玩家丢到顶部搜索框（账号优先，其次角色名/CID），再选中他的角色。 */
  function accountFocus(row, extra) {
    const focus = Object.assign({}, extra || {});
    const account = String((row && row.account) || "").trim();
    const name = String((row && row.name) || "").trim();
    if (account) {
      focus.search_mode = "account";
      focus.keyword = account;
    } else if (name) {
      focus.search_mode = "cName";
      focus.keyword = name;
    } else {
      focus.search_mode = "cid";
      focus.keyword = String((row && row.cno) || "");
    }
    focus.cno = (row && row.cno) || 0;
    focus.uid = (row && row.uid) || 0;
    focus.name = name;
    focus.account = account;
    return focus;
  }

  /** 按角色定位（用于没有账号信息、只拿到 cno 的场景）。 */
  function charFocus(row, extra) {
    const focus = Object.assign({}, extra || {});
    const name = String((row && row.name) || "").trim();
    focus.search_mode = name ? "cName" : "cid";
    focus.keyword = name || String((row && row.cno) || "");
    focus.cno = (row && row.cno) || 0;
    focus.uid = (row && row.uid) || 0;
    focus.name = name;
    focus.account = String((row && row.account) || "");
    return focus;
  }

  // -------------------------------------------------------------------------
  // 攒批加载器（品级 / 贴图共用一台机器）
  //
  // 审计报告 2.2：品级和贴图原本各写了一份逐行对应的批处理机（结果缓存 + 等待者登记表 +
  // 攒批数组 + 防抖定时器 + 在途标志 + 分块循环 + 等待者唤醒 + 兜底值），两边连分支结构
  // 都一样。这里抽成一台，以后要加第三种（技能图标）不用再抄第三份。
  //
  // options:
  //   call(chunk) → Promise<{ "代码": 值 }>   一块请求，返回「代码 → 值」的普通对象
  //   fallback                                请求完仍没有的代码记这个值（避免反复请求）
  //   batchMax                                每块上限，与后端批量上限一致
  //   keyOf(id)                               代码归一
  //   normalize(value)                        写缓存前归一（缺省原样）
  //   onChunk(part)                           每块应用完的副作用（同步名字表 / 提前刷新界面）
  //   tick()                                  缓存变更后通知界面重算
  //
  // 返回 { cache, load, prefetch, clear, get }：cache 直接暴露，因为 rememberRarities
  // 这类「外面拿到的数据也要塞进同一份缓存」的场景需要它。
  // -------------------------------------------------------------------------
  function createBatchLoader(options) {
    const cache = Object.create(null);
    const waiters = Object.create(null);
    const batchMax = Number(options.batchMax) > 0 ? Number(options.batchMax) : 400;
    const keyOf = options.keyOf || ((id) => String(Number(id) || 0));
    const normalize = options.normalize || ((value) => value);
    const fallback = options.fallback;
    let batch = [];
    let queued = Object.create(null); // 排着队的 + 正在请求的代码：都不再重复请求
    let scheduled = false;
    let loading = false;

    // 攒批用微任务，不用 setTimeout(0)：Miniblink 里 setTimeout 最少要等一帧（约 16ms），
    // 每批图标 / 品级都白等这一下。微任务在这一轮渲染（含各行的 onMounted）全部跑完后立刻执行，
    // 同一轮里登记的代码照样合成一批。
    function schedule() {
      if (scheduled || loading || !batch.length) return; // 在途时不发：这批回来后 flush 会接着发
      scheduled = true;
      Promise.resolve().then(flush);
    }

    /** 这一批的代码收尾：后端没回的记兜底值（避免反复请求），只唤醒这一批的等待者。 */
    function settle(keys) {
      keys.forEach((key) => {
        if (cache[key] === undefined) cache[key] = fallback;
        delete queued[key];
        const list = waiters[key];
        if (!list) return;
        delete waiters[key];
        list.forEach((resolve) => resolve(cache[key]));
      });
    }

    async function flush() {
      scheduled = false;
      if (loading) return;
      const keys = batch;
      batch = [];
      if (!keys.length) return;
      loading = true;
      try {
        // 后端一次最多 batchMax 个，前端也要分块，否则超出的会被截掉
        for (let i = 0; i < keys.length; i += batchMax) {
          const chunk = keys.slice(i, i + batchMax);
          const part = (await options.call(chunk)) || {};
          Object.keys(part).forEach((key) => {
            cache[key] = normalize(part[key]);
          });
          if (options.onChunk) options.onChunk(part);
        }
      } catch (err) {
        // 拿不到也算完成：settle 记兜底值
      } finally {
        loading = false;
      }
      settle(keys);
      options.tick();
      schedule(); // 这批在路上时又登记的代码，马上接着发（以前是每 30ms 轮询一次）
    }

    /** 批量取。自动去重、攒批、合并同一轮的请求，拿不到也算成功（写兜底值）。 */
    function load(ids) {
      const list = []
        .concat(ids || [])
        .map(keyOf)
        .filter((key) => key !== "0")
        .filter((key) => cache[key] === undefined);
      if (!list.length) return Promise.resolve();
      const promises = list.map((key) => {
        if (!queued[key]) {
          queued[key] = true;
          batch.push(key);
        }
        return new Promise((resolve) => (waiters[key] || (waiters[key] = [])).push(resolve));
      });
      schedule();
      return Promise.all(promises);
    }

    function prefetch(ids) {
      if (!ids) return;
      const arr = Array.isArray(ids) ? ids : [ids];
      for (let i = 0; i < arr.length; i += 1) {
        const key = keyOf(arr[i]);
        if (key !== "0" && cache[key] === undefined && !queued[key]) {
          queued[key] = true;
          batch.push(key);
        }
      }
      schedule();
    }

    function clear() {
      Object.keys(cache).forEach((key) => delete cache[key]);
      options.tick();
    }

    return { cache, load, prefetch, clear, keyOf, get: (id) => cache[keyOf(id)] };
  }

  // -------------------------------------------------------------------------
  // 物品品级颜色（DNF 装备品级）—— 全站唯一一份颜色表
  //
  // 品级数字来自 PVF 的 [rarity]（后端 `pvf_service.RARITY_NAMES` /
  // `get_item_rarities`），对应关系：0 普通 1 高级 2 稀有 3 神器 4 史诗
  // 5 勇者 6 传说 7 神话。后端只给数字和中文名，颜色只在这里。
  //
  // 页面**不要**自己 if/else 拼颜色：
  //   · DOM 里一律用 `<item-name :id="row.item_id" :name="row.item_name" />`
  //   · 拿到行里已经带 `rarity` 时传 `:rarity="row.rarity"`，省一次请求
  //   · 纯逻辑场景用 gmItem.rarityColor(id) / rarityName(id) / rarityInfo(id)
  // -------------------------------------------------------------------------
  const RARITIES = [
    { value: 0, name: "普通", color: "#e8e8e8", desc: "普通（白）" },
    { value: 1, name: "高级", color: "#4da6ff", desc: "高级（蓝）" },
    { value: 2, name: "稀有", color: "#b06bff", desc: "稀有（紫）" },
    { value: 3, name: "神器", color: "#ff6bd6", desc: "神器（粉）" },
    { value: 4, name: "史诗", color: "#ffa53c", desc: "史诗（橙）" },
    { value: 5, name: "勇者", color: "#ff5c5c", desc: "勇者（红）" },
    { value: 6, name: "传说", color: "#ffd54a", desc: "传说（金）" },
    { value: 7, name: "神话", color: "#ff8bd0", desc: "神话（彩虹）" },
  ];
  const RARITY_MAX = RARITIES.length - 1;
  const RARITY_BATCH_MAX = 400; // 与后端 pvf_service.RARITY_BATCH_MAX / get_item_icons 一致
  const RARITY_TABLE = {};
  RARITIES.forEach((entry) => {
    RARITY_TABLE[entry.value] = entry;
  });

  // 全局「品级版本号」：品级缓存一变就 +1，让用到它的 computed / 表格行渲染重算。
  // 刻意做全局一份，**不要**让每个 <item-name> 自己 watch——
  // 全服搜索那种几千行的表，一个实例一个 watcher 就是几千个 effect，直接卡死。
  const rarityTick = (function () {
    const V = window.Vue;
    return V && typeof V.reactive === "function" ? V.reactive({ n: 0 }) : { n: 0 };
  })();

  function bumpRarity() {
    rarityTick.n += 1;
  }

  function rarityKey(id) {
    return String(Number(id) || 0);
  }

  function clampRarity(value) {
    const num = Number(value);
    if (!isFinite(num) || num < 0) return 0;
    return Math.min(Math.floor(num), RARITY_MAX);
  }

  const rarityLoader = createBatchLoader({
    batchMax: RARITY_BATCH_MAX,
    keyOf: rarityKey,
    normalize: clampRarity,
    fallback: 0,
    tick: bumpRarity,
    async call(chunk) {
      const data = await window.gmApi.call("get_item_rarities", chunk);
      // 后端连着品级名表一起下发（改 PVF 会变），顺手同步
      const names = (data && data.names) || [];
      names.forEach((name, index) => {
        if (RARITY_TABLE[index]) RARITY_TABLE[index].name = name;
      });
      return (data && (data.items || data.rarities)) || {};
    },
    onChunk(part) {
      if (Object.keys(part).length) bumpRarity();
    },
  });
  const rarityCache = rarityLoader.cache;

  /** 从任意行对象里取物品代码（背包 item_id / 福利 itemID / 搜索结果 id 字段名不一样）。 */
  function itemIdOf(row) {
    if (!row || typeof row !== "object") return 0;
    const keys = ["item_id", "itemID", "itemId"];
    for (let i = 0; i < keys.length; i += 1) {
      const value = row[keys[i]];
      if (value !== undefined && value !== null && value !== "") return value;
    }
    return row.id || 0;
  }

  /** 已缓存才回品级数字，没查过回 null（页面据此决定要不要等）。 */
  function rarityOf(id) {
    const key = rarityKey(id);
    if (key === "0") return 0;
    const cached = rarityCache[key];
    return cached === undefined ? null : cached;
  }

  /** 整行的品级数字：行里带了 rarity 就用行的，否则查缓存（没查过当普通）。 */
  function rowRarity(row) {
    if (row && typeof row === "object" && row.rarity !== undefined && row.rarity !== null && row.rarity !== "") {
      return clampRarity(row.rarity);
    }
    const cached = rarityOf(itemIdOf(row));
    return cached === null ? 0 : cached;
  }

  /**
   * gm-table 的 `:row-class-name` —— **整行**按物品品级上色。
   *
   * 用法（模板里直接引用，不要每页再抄一份）：
   *   <gm-table :row-class-name="I.rowClass" ...>                     // 只按品级
   *   <gm-table :row-class-name="I.mergeRowClass(rowClass)" ...>      // 还要保留本页自己的行 class
   */
  function rowClass(ctx) {
    rarityTick.n; // 依赖：品级查回来以后表格会重算行 class
    return "item-row-" + rowRarity(ctx && ctx.row);
  }

  /** 把本地行 class（在线/已删除/高亮…）和品级行 class 合成一个。
   *
   * 同一个本地函数只包装一次：模板里 `:row-class-name="x(本地函数)"` 每次渲染都会调用，
   * 不缓存的话每次都返回新函数，表格会以为 prop 变了白白重算一遍。
   */
  const mergedRowClassCache = typeof WeakMap === "function" ? new WeakMap() : null;

  function mergeRowClass(fn) {
    if (typeof fn !== "function") return rowClass;
    if (!mergedRowClassCache) {
      return function (ctx) {
        return combineRowClass(fn, ctx);
      };
    }
    let cached = mergedRowClassCache.get(fn);
    if (!cached) {
      cached = function (ctx) {
        return combineRowClass(fn, ctx);
      };
      mergedRowClassCache.set(fn, cached);
    }
    return cached;
  }

  function combineRowClass(fn, ctx) {
    rarityTick.n;
    const mine = "item-row-" + rowRarity(ctx && ctx.row);
    const extra = (typeof fn === "function" ? fn(ctx) : "") || "";
    return extra ? mine + " " + extra : mine;
  }

  /** 品级对象 {value,name,color,desc}；没查过/查不到都当普通。 */
  function rarityInfo(id) {
    const cached = rarityOf(id);
    return RARITY_TABLE[cached === null ? 0 : cached] || RARITY_TABLE[0];
  }

  function rarityColor(id) {
    return rarityInfo(id).color;
  }

  function rarityName(id) {
    return rarityInfo(id).name;
  }

  /** 给表格单元格 / 任意 span 用的类名：item-rarity-0 … item-rarity-7。 */
  function rarityClass(id) {
    return "item-rarity-" + rarityInfo(id).value;
  }

  /** 内联样式，神话那条会走 CSS 渐变（这里只给兜底色）。 */
  function rarityStyle(id) {
    return { color: rarityColor(id) };
  }

  /** 把行里/接口里已经拿到的品级塞进缓存（`{代码: 品级}`）。 */
  function rememberRarities(map) {
    if (!map) return;
    let changed = false;
    Object.keys(map).forEach((key) => {
      const value = clampRarity(map[key]);
      if (rarityCache[rarityKey(key)] !== value) {
        rarityCache[rarityKey(key)] = value;
        changed = true;
      }
    });
    if (changed) bumpRarity();
  }

  /**
   * 批量取品级。自动去重、攒批、合并同一 tick 的请求，
   * 返回 Promise（拿不到也算成功，品级兜底普通）。
   */
  function loadRarities(ids) {
    return rarityLoader.load(ids);
  }

  /** 不关心结果时用：预取一批物品的品级。 */
  function prefetchRarities(ids) {
    rarityLoader.prefetch(ids);
  }

  /**
   * `<item-name>`：全站物品名唯一渲染入口（自带 DNF 品级颜色）。
   *
   * 用法：
   *   <item-name :id="row.item_id" :name="row.item_name" />
   *   <item-name :id="row.item_id" :name="row.item_name" :rarity="row.rarity" />
   *   <item-name placeholder="(空)" />          // 空槽位等占位文字，不染色
   */
  const ItemName = {
    name: "item-name",
    props: {
      id: { type: [Number, String], default: 0 },
      name: { type: String, default: "" },
      // 行里已经带品级时直接传，省一次 get_item_rarities
      rarity: { type: [Number, String], default: null },
      // 空槽位 / 「金币邮件」这类占位文字：原样显示，不染色
      placeholder: { type: String, default: "" },
      // 没名字时是否回落到代码
      showCode: { type: Boolean, default: false },
    },
    setup(props) {
      const { computed, onMounted } = window.Vue;
      const view = computed(() => {
        rarityTick.n; // 依赖：品级回来后重算
        const named = props.name || (props.showCode && Number(props.id) ? String(props.id) : "");
        const text = named || props.placeholder || "";
        let value = 0;
        if (props.rarity !== null && props.rarity !== "" && props.rarity !== undefined) {
          value = clampRarity(props.rarity);
        } else {
          const cached = rarityOf(props.id);
          value = cached === null ? 0 : cached;
        }
        const info = RARITY_TABLE[value] || RARITY_TABLE[0];
        const colored = !!named;
        return {
          text,
          cls: colored ? "item-rarity-" + info.value : "is-empty",
          // 颜色交由主题 CSS (.shell.theme-dark / .shell.theme-light) 控制，避免浅色主题下普通白字不可见
          style: null,
          title: colored ? text + " · " + info.desc : "",
        };
      });
      // 只在挂载时挂一次，不要写 watch——几千行时每实例一个 watcher 会明显卡
      onMounted(() => {
        if (props.rarity === null || props.rarity === "" || props.rarity === undefined) {
          prefetchRarities(props.id);
        } else {
          rememberRarities({ [rarityKey(props.id)]: props.rarity });
        }
      });
      return { view };
    },
    template: `
      <span
        class="item-name-text"
        :class="view.cls"
        :style="view.style"
        :title="view.title"
      >{{ view.text }}</span>
    `,
  };

  window.ItemName = ItemName;

  // -------------------------------------------------------------------------
  // 道具贴图（<item-icon>）—— ImagePacks2 的 NPK 贴图缓存
  //
  // 后端 icon_service.get_item_icon / get_item_icons 返回
  // { id, found, src(data URL), img, frame, ready, ... }，没设 ImagePacks2 /
  // 没加载 PVF 时不抛错，只是 src 为空（显示占位，不报错）。
  //
  // 页面只用 <item-icon :id="item_id">，不要自己调 NPK / 读贴图。
  // 复用品级那套「攒批 + 全局 tick」：几千行的表一个实例一个 watcher 会卡死，
  // 图标也走全局 iconTick，返回值靠 computed 依赖它重算。
  // -------------------------------------------------------------------------

  const ICON_BATCH_MAX = 60; // 分小批取贴图，避免单次 wkeRunJS 传递超大 base64 卡顿界面

  const iconTick = (function () {
    const V = window.Vue;
    return V && typeof V.reactive === "function" ? V.reactive({ n: 0 }) : { n: 0 };
  })();

  function bumpIcons() {
    iconTick.n += 1;
  }

  // 和品级同一台攒批机器（createBatchLoader），只是每块多一步「后端给的是行数组 → 取 src」
  const iconLoader = createBatchLoader({
    batchMax: ICON_BATCH_MAX,
    keyOf: iconKey,
    fallback: "", // 没图 / 没回都记空串，避免反复请求
    tick: bumpIcons,
    async call(chunk) {
      const data = await window.gmApi.call("get_item_icons", chunk);
      const part = {};
      if (data && Array.isArray(data.items)) {
        data.items.forEach((row) => {
          part[iconKey(row && row.id)] = (row && row.found && row.src) || "";
        });
      } else if (data && data.icons && typeof data.icons === "object") {
        Object.keys(data.icons).forEach((k) => {
          part[iconKey(k)] = data.icons[k] || "";
        });
      }
      return part;
    },
    onChunk(part) {
      if (Object.keys(part).length) bumpIcons();
    },
  });
  const iconCache = iconLoader.cache; // 物品代码 → data URL（"" = 查过但没图）

  function iconKey(id) {
    return String(Number(id) || 0);
  }

  /** 已缓存返回 src（查过没图是 ""），没查过返回 null。 */
  function iconOf(id) {
    const key = iconKey(id);
    if (key === "0") return "";
    const cached = iconCache[key];
    return cached === undefined ? null : cached;
  }

  /** 贴图 data URL（没图 / 没查过回空串，页面据此决定有没有图）。 */
  function iconUrl(id) {
    return iconOf(id) || "";
  }

  /** 批量取贴图，自动去重、攒批、合并同一 tick 请求。返回 Promise。 */
  function loadIcons(ids) {
    return iconLoader.load(ids);
  }

  /** 不关心结果时用：预取一批贴图。 */
  function prefetchIcons(ids) {
    iconLoader.prefetch(ids);
  }

  /** 清贴图缓存（换 ImagePacks2 / PVF 后调）。 */
  function clearIcons() {
    iconLoader.clear();
  }

  // -------------------------------------------------------------------------
  // 物品查询：搜代码 / 反查名字
  //
  // 审计报告 2.9：「查代码 → 填名字 → 找不到写『未知代码 N』」原本抄了 5 份，
  // `search_items` 的调用点也有 4 处。页面一律走这两个函数。
  // -------------------------------------------------------------------------

  /**
   * 调 `search_items` 搜物品代码。
   * 默认没加载 PVF 会 toast 提醒（`warnPvf:false` 关掉），空结果只在 `warnEmpty:true` 时提醒。
   * 失败会抛（页面自己 catch + toast）。返回 `{items, total, pvf_loaded}`。
   */
  async function searchItemCodes(keyword, options) {
    const opts = options || {};
    const limit = asInt(opts.limit, 0) > 0 ? asInt(opts.limit) : 200;
    const data = await window.gmApi.call("search_items", String(keyword == null ? "" : keyword), limit);
    const items = (data && data.items) || [];
    const result = {
      items,
      total: (data && data.total) || items.length,
      pvf_loaded: !!(data && data.pvf_loaded),
    };
    if (!result.pvf_loaded && opts.warnPvf !== false) {
      toast("warning", "还没加载 PVF，可手动填物品代码");
    }
    if (!items.length && opts.warnEmpty) {
      toast("warning", "没查到物品，换个关键词再试");
    }
    return result;
  }

  /**
   * 反查物品名。调 `get_item_info`，**失败不抛**（返回 `found:false`）。
   * 返回 `{id, name, found, display, ...}`：`display` 是直接能填进表单的文案
   * （找不到就是「未知代码 N」）。查到会顺带预取这件道具的图标。
   */
  async function lookupItemName(id) {
    const code = asInt(id, 0);
    if (code <= 0) return { id: 0, name: "", found: false, display: "" };
    let data = null;
    try {
      data = await window.gmApi.call("get_item_info", code);
    } catch (err) {
      data = null; // 失败不抛：页面照常显示「未知代码」
    }
    const found = !!(data && data.found);
    const result = Object.assign({}, data || {}, {
      id: code,
      found,
      name: found ? String((data && data.name) || "") : "",
    });
    result.display = result.name || "未知代码 " + code;
    if (found) prefetchIcons([code]);
    return result;
  }

  /**
   * `<item-icon>`：道具贴图唯一渲染入口。
   *
   * 用法：
   *   <item-icon :id="row.item_id" />
   *   <item-icon :id="row.item_id" :size="28" />   // 默认 22
   *
   * 没图时渲染一个同样尺寸的透明占位，不改变行高、不报错；
   * 贴图回来以后靠全局 iconTick 重算，不用 watch 实例。
   */
  const ItemIcon = {
    name: "item-icon",
    props: {
      id: { type: [Number, String], default: 0 },
      size: { type: [Number, String], default: 22 },
      title: { type: String, default: "" },
    },
    setup(props) {
      const { computed, onMounted } = window.Vue;
      const px = computed(() => {
        const n = Number(props.size);
        return (isFinite(n) && n > 0 ? n : 22) + "px";
      });
      const src = computed(() => {
        iconTick.n; // 依赖：贴图回来后重算
        return iconUrl(props.id);
      });
      const style = computed(() => {
        const w = px.value;
        return { width: w, height: w };
      });
      onMounted(() => {
        prefetchIcons(props.id);
      });
      return { src, style, px };
    },
    template: `
      <span class="item-icon" :style="style" :title="title">
        <img v-if="src" :src="src" :style="style" alt="" draggable="false" />
      </span>
    `,
  };

  window.ItemIcon = ItemIcon;

  /**
   * `<item-searcher>`：代码查询器（关键词 + 名称/代码表）唯一一份实现。
   *
   * 审计报告 2.8：这套「关键词框 + 名称/代码表」在邮件 / 批量邮件 / 在线福利 /
   * 全服搜索里各抄了一遍（4 份，表格结构逐行一致）。以后一律挂这个组件。
   *
   * 用法：
   *   <item-searcher v-model="keyword" :items="items" :loading="loading"
   *                  @search="searchItems" @pick="pickItem">
   *     <template #footer>分页 / 多选勾 / 自己的按钮</template>
   *   </item-searcher>
   *
   * 搜物品走 `U.searchItemCodes`，反查名字走 `U.lookupItemName`。
   */
  const ItemSearcher = {
    name: "item-searcher",
    props: {
      modelValue: { type: String, default: "" }, // v-model 关键词
      items: { type: Array, default: () => [] },
      loading: { type: Boolean, default: false },
      title: { type: String, default: "代码查询器" },
      placeholder: { type: String, default: "输入关键词，回车查询" },
      emptyText: { type: String, default: "未加载 PVF 时可手动填代码" },
      // 表格外层容器 class：各页容器不同（searcher-table / ops-table wf-embed）
      tableClass: { type: String, default: "searcher-table" },
      // 不要自带关键词框时（结果已经由外面控制）设 false
      showBar: { type: Boolean, default: true },
    },
    emits: ["update:modelValue", "search", "pick"],
    methods: {
      onInput(event) {
        this.$emit("update:modelValue", event.target.value);
      },
      onRowClick(row) {
        this.$emit("pick", row);
      },
    },
    template: `
      <div class="item-searcher">
        <div class="pane-head" v-if="title">{{ title }}</div>
        <div class="searcher-bar" v-if="showBar">
          <input
            type="text"
            :value="modelValue"
            :placeholder="placeholder"
            @input="onInput"
            @keydown.enter="$emit('search')"
          />
          <button class="btn primary" type="button" @click="$emit('search')">查询</button>
        </div>
        <div :class="tableClass" v-loading="loading">
          <gm-table
            :data="items"
            height="100%"
            highlight-current-row
            :empty-text="emptyText"
            :row-class-name="itemRowClass"
            @row-click="onRowClick"
          >
            <gm-col prop="name" label="物品名称" min-width="160" show-overflow-tooltip>
              <template #default="{ row }">
                <span class="item-cell">
                  <item-icon :id="row.id" :size="22" />
                  <item-name :id="row.id" :name="row.name" />
                </span>
              </template>
            </gm-col>
            <gm-col prop="id" label="代码" width="90" />
          </gm-table>
        </div>
        <div class="searcher-foot" v-if="$slots.footer">
          <slot name="footer"></slot>
        </div>
      </div>
    `,
  };

  window.ItemSearcher = ItemSearcher;

  /** 通用窗口级拖拽调宽/调高器（兼容 Miniblink Blink 60，不依赖 setPointerCapture）。 */
  function startSplitDrag(opts) {
    if (!opts || !opts.event) return;
    const ev = opts.event;
    if (ev.button != null && ev.button !== 0) return;
    if (ev.preventDefault) ev.preventDefault();
    const axis = opts.axis === "y" ? "y" : "x";
    const invert = !!opts.invert;
    const min = Number.isFinite(opts.min) ? opts.min : 120;
    const max = Number.isFinite(opts.max) ? opts.max : 900;
    const zoom = Number((document.body && document.body.style.zoom) || 1) || 1;
    const startPos = axis === "y" ? ev.clientY : ev.clientX;
    const startSize = Number(opts.startSize || 0);
    const bodyClass = opts.bodyClass || (axis === "y" ? "is-resizing-log" : "is-resizing-adv-split");
    let rafId = 0;
    let pending = null;

    document.body.classList.add(bodyClass);

    function clamp(v) {
      return Math.round(Math.max(min, Math.min(max, v)));
    }
    function flush() {
      rafId = 0;
      if (pending != null && typeof opts.onMove === "function") {
        opts.onMove(pending);
      }
      pending = null;
      if (window.__roKick) window.__roKick(); // Blink60 的 ResizeObserver 是 polyfill：拖动时让表格立刻跟着变
    }
    function onMove(moveEv) {
      const cur = axis === "y" ? moveEv.clientY : moveEv.clientX;
      const delta = (cur - startPos) / zoom;
      pending = clamp(startSize + (invert ? -delta : delta));
      if (!rafId) rafId = requestAnimationFrame(flush);
    }
    function stop() {
      if (rafId) {
        cancelAnimationFrame(rafId);
        rafId = 0;
      }
      if (pending != null && typeof opts.onMove === "function") {
        opts.onMove(pending);
      }
      pending = null;
      document.body.classList.remove(bodyClass);
      window.removeEventListener("mousemove", onMove);
      window.removeEventListener("mouseup", stop);
      window.removeEventListener("blur", stop);
      if (typeof opts.onDone === "function") opts.onDone();
      if (window.__roKick) window.__roKick();
    }

    window.addEventListener("mousemove", onMove);
    window.addEventListener("mouseup", stop);
    window.addEventListener("blur", stop);
  }

  /**
   * 表格每页行数跟着容器高度走：一页正好铺满，不出滚动条。
   * el 是 .mt-wrap（overflow:auto 的表格外框）。隐藏时（高度 0）不算，显示出来后自动补算。
   * onRows(n) 只在行数变化时调。返回 { check(), stop() }：数据换了、行高可能变了就 check()。
   */
  function watchFitRows(el, onRows, options) {
    const opts = options || {};
    const minRows = opts.min || 5;
    let last = 0;
    let timer = 0;
    let ro = null;
    let mo = null;
    let rowHKnown = 0; // 量到过的真实行高（表格暂时没有行时沿用）
    // 还没量到过真实行高时盯着表格：数据行一出来就按真实行高再量一次，量到就不再盯。
    // （CSS 写的 26px 和实际渲染的行高不一定一样，按猜的行高算会少放一两行）
    function watchRows(on) {
      if (on && !mo && typeof window.MutationObserver === "function") {
        mo = new window.MutationObserver(() => {
          if (el.querySelector("tbody tr")) {
            watchRows(false);
            schedule();
          }
        });
        mo.observe(el, { childList: true, subtree: true });
      } else if (!on && mo) {
        mo.disconnect();
        mo = null;
      }
    }
    function measure() {
      timer = 0;
      if (!el || !el.clientHeight) return;
      const head = el.querySelector("thead");
      const headH = head ? head.offsetHeight : 0;
      const tr = el.querySelector("tbody tr");
      if (tr && tr.offsetHeight) rowHKnown = tr.offsetHeight;
      else if (!rowHKnown) watchRows(true);
      const rowH = rowHKnown || opts.rowH || 26; // 还没有行：先按 .mt 的 26 估
      const n = Math.max(minRows, Math.floor((el.clientHeight - headH) / rowH));
      if (n !== last) {
        last = n;
        onRows(n);
      }
    }
    // 下一帧就量（以前固定等 60ms：拖窗口 / 拖日志栏时行数总慢半拍）
    function schedule() {
      if (!timer) timer = requestAnimationFrame(measure);
    }
    window.addEventListener("resize", schedule);
    if (typeof window.ResizeObserver === "function") {
      ro = new window.ResizeObserver(schedule);
      ro.observe(el);
    }
    measure();
    return {
      check: schedule,
      now: measure,
      stop() {
        window.removeEventListener("resize", schedule);
        if (ro) ro.disconnect();
        watchRows(false);
        if (timer) cancelAnimationFrame(timer);
        timer = 0;
      },
    };
  }

  /**
   * 表格上滚轮翻页：内容没有滚动条时，向下滚 = 下一页，向上 = 上一页。
   * 有滚动条（极少数行高异常）时先正常滚，滚到头再翻。
   *
   * 每一格滚轮都算数：以前 120ms 内的第二格直接丢掉，滚快了翻的页数和手上滚的格数对不上（不跟手）。
   * 现在同一帧里攒下的格数合成一次 step(±n)，渲染跟不上时也不会排长队；触控板的小增量攒满一格再翻。
   * step 返回 false = 这会儿翻不了（页面正在取数据），攒着的格数下一帧再试，最多等 1 秒。
   */
  function wheelPager(el, step) {
    const NOTCH = 100; // Windows 上滚轮一格 deltaY = 100（像素模式）
    let acc = 0; // 触控板小增量累计
    let pending = 0; // 已经算成格、还没翻的页数（带方向）
    let since = 0; // 这批格数从什么时候开始攒的
    let raf = 0;
    function flush() {
      raf = 0;
      if (!pending) return;
      if (step(pending) === false && Date.now() - since < 1000) {
        raf = requestAnimationFrame(flush);
        return;
      }
      pending = 0;
    }
    function onWheel(ev) {
      let dy = ev.deltaY || 0;
      if (!dy) return;
      if (ev.deltaMode === 1) dy *= 40; // 按行滚
      else if (ev.deltaMode === 2) dy *= NOTCH * 3; // 按页滚
      const atBottom = el.scrollTop + el.clientHeight >= el.scrollHeight - 2;
      const atTop = el.scrollTop <= 0;
      if ((dy > 0 && !atBottom) || (dy < 0 && !atTop)) return;
      ev.preventDefault();
      if (acc * dy < 0) acc = 0; // 换方向重新攒
      acc += dy;
      // 鼠标滚轮一格（大增量）直接算一页；触控板的小增量攒满一格才算
      if (Math.abs(dy) < NOTCH / 2 && Math.abs(acc) < NOTCH) return;
      acc = 0;
      const dir = dy > 0 ? 1 : -1;
      if (pending * dir < 0) pending = 0; // 换方向：之前还没翻的作废
      if (!pending) since = Date.now();
      pending += dir;
      if (!raf) raf = requestAnimationFrame(flush);
    }
    el.addEventListener("wheel", onWheel);
    return () => {
      el.removeEventListener("wheel", onWheel);
      if (raf) cancelAnimationFrame(raf);
      raf = 0;
      pending = 0;
    };
  }

  window.gmUtil = {
    watchFitRows,
    wheelPager,
    emptyCurrent,
    fromChar,
    applyAccount,
    emptyWallet,
    errText,
    asInt,
    pad2,
    formatDuration,
    log,
    onLog,
    nowStamp,
    toast,
    confirm,
    copyText,
    startSplitDrag,
    startTimer,
    stopTimer,
    stopTimers,
    jobProgressText,
    searchItemCodes,
    lookupItemName,
    hasAccount,
    hasChar,
    requireDb,
    requireAccount,
    requireChar,
    formatChar,
    formatAccount,
    formatTarget,
    charRowClass,
    accountRowClass,
    levels,
    requirePvf,
    formatSize,
    itemTabIndex,
    itemTabOfRow: itemTabIndex,
    accountFocus,
    charFocus,
  };

  // 物品栏槽位：与后端 common.INV_SLOT_RANGES 同一份（id / type / [min,max) / 中文名）。
  // 与后端同一规则：ServerItemRules.GetSlotItemType（服务端源码）+ InventoryService.BuildSlotGroups，改要两边一起改。
  const SLOT_RANGES = [
    { id: "quick", type: 0x00, min: 3, max: 9, label: "快捷栏" },
    { id: "equip", type: 0x01, min: 9, max: 57, label: "装备" },
    { id: "consume", type: 0x02, min: 57, max: 105, label: "消耗品" },
    { id: "material", type: 0x03, min: 105, max: 153, label: "材料" },
    { id: "quest", type: 0x04, min: 153, max: 201, label: "任务材料" },
    { id: "expert", type: 0x0a, min: 201, max: 249, label: "副职业" },
  ];

  window.gmItem = {
    enhanceLevels: levels(31),
    forgeLevels: levels(10),
    mailTypes: ["普通邮件", "宠物邮件", "时装邮件"],
    slotRanges: SLOT_RANGES,
    // 子栏（背包 / 高级编辑用）：由 slotRanges 滤掉快捷栏得到，不要再手写一份。
    // 区间互不重叠，所以顺序不影响 itemTabIndex 的查找。
    typeTabs: SLOT_RANGES.filter((range) => range.id !== "quick"),
    redTypes: [
      { value: "0", label: "空" },
      { value: "1", label: "异次元体力" },
      { value: "2", label: "异次元精神" },
      { value: "3", label: "异次元力量" },
      { value: "4", label: "异次元智力" },
    ],
    walletKinds: [
      { value: "cera", label: "点券" },
      { value: "cera_point", label: "代币" },
      { value: "sp", label: "SP" },
      { value: "tp", label: "TP" },
      { value: "qp", label: "QP" },
    ],
    walletKindLabel: { cera: "点券", cera_point: "代币", sp: "SP", tp: "TP", qp: "QP" },
    pvpRanks: (function () {
      const ranks = [];
      for (let i = 10; i >= 1; i -= 1) ranks.push(i + "级");
      for (let i = 1; i <= 10; i += 1) ranks.push(i + "段");
      for (let i = 1; i <= 10; i += 1) ranks.push("至尊" + i);
      return ranks.concat(["达人", "名人", "小霸王", "霸王", "斗神"]);
    })(),
    // 物品品级颜色：全站唯一一份，页面用 <item-name> 或下面这几个函数，别再写第二份
    rarities: RARITIES,
    rarityOf,
    rarityInfo,
    rarityColor,
    rarityName,
    rarityClass,
    rarityStyle,
    itemIdOf,
    rowRarity,
    rowClass,
    mergeRowClass,
    rememberRarities,
    loadRarities,
    prefetchRarities,
    emptyRarityCache() {
      Object.keys(rarityCache).forEach((key) => delete rarityCache[key]);
      bumpRarity();
    },
    // 道具贴图：页面只用 <item-icon>，非 DOM 场景才用 iconUrl
    iconUrl,
    iconOf,
    loadIcon: loadIcons,
    loadIcons,
    prefetchIcons,
    clearIcons,
    emptyMail() {
      return {
        type: "普通邮件",
        item_id: "",
        item_name: "",
        num: 1,
        gold: 0,
        enhance: "0",
        forge: "0",
        endurance: 0,
        topGrade: false,
        seal: false,
        increase_type: "0",
        increase_value: 0,
        message: "KY大佬工具唐泽雪穗狐二改 开源万岁！",
      };
    },
  };
})();
