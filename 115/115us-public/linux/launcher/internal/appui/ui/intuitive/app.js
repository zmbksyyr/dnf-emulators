/* DFO-115US 单机一键启动器 · 界面逻辑（M1）
   Go 侧通过 window.__dfol.dispatch(...) 推送事件；
   JS 通过 window.__dfol.call(method, params) 调用 Go（返回 Promise）。 */

(function () {
  'use strict';

  const listeners = Object.create(null);
  const pendingRPC = new Map();
  let requestID = 0;

  const api = {
    on(event, cb) {
      (listeners[event] = listeners[event] || []).push(cb);
    },
    off(event, cb) {
      const arr = listeners[event];
      if (!arr) return;
      const i = arr.indexOf(cb);
      if (i >= 0) arr.splice(i, 1);
    },
    dispatch(msg) {
      if (!msg || !msg.event) return;
      const cbs = listeners[msg.event] || [];
      for (const cb of cbs) {
        try { cb(msg.payload); } catch (e) { console.error('[__dfol] listener error', e); }
      }
    },
    async call(method, params) {
      const id = ++requestID;
      const completion = new Promise(resolve => pendingRPC.set(id, resolve));
      let raw;
      try {
        raw = await window.__dfolRpc(JSON.stringify({ id, method: method, params: params || {} }));
      } catch (err) {
        pendingRPC.delete(id);
        // 桥的 reject 值是错误字符串（而非 Error 对象），统一包装
        throw new Error(typeof err === 'string' ? err : (err && err.message) || String(err));
      }
      try {
        const res = JSON.parse(raw);
        if (!res || res.ok !== true) throw new Error('RPC 返回异常：' + method);
        if (!res.pending) return res.result;
        const reply = await completion;
        if (reply.error) throw new Error(reply.error);
        return reply.result;
      } finally { pendingRPC.delete(id); }
    },
  };
  window.__dfol = api;
  api.on('rpc.result', reply => {
    const resolve = pendingRPC.get(reply.id);
    if (resolve) { pendingRPC.delete(reply.id); resolve(reply); }
  });

  // 独立 GM 窗口只复用 RPC 桥，不运行主启动器的初始化、轮询和页面绑定。
  if (location.hash === '#gm') return;

  // 等待后端推来的一次性结果事件。配合"后台执行 + 事件回报"的长任务模式：
  // 检查更新/自更新检查等涉及慢速网络，若在 RPC 回调里同步跑会堵死 WebView2 的
  // UI 线程（窗口变"未响应"），所以后端改成先返回 started、完成后推 ...done 事件。
  function onceEvent(event, timeoutMs) {
    return new Promise((resolve, reject) => {
      let done = false;
      const timer = setTimeout(() => {
        if (done) return;
        done = true;
        api.off(event, handler);
        reject(new Error('等待结果超时'));
      }, timeoutMs || 90000);
      const handler = (p) => {
        if (done) return;
        done = true;
        clearTimeout(timer);
        api.off(event, handler);
        if (p && p.ok) resolve(p.result);
        else reject(new Error((p && p.error) || '操作失败'));
      };
      api.on(event, handler);
    });
  }

  const $ = (id) => document.getElementById(id);
  const callQuiet = (m, p) => api.call(m, p).catch((e) => console.warn('[win]', m, e.message));

  /* ---------- 离线矢量图标（sprite 在 index.html 顶部，辅助函数在 icons.js）----------
     界面上不再使用 emoji 与字符字形图标：Windows 的 emoji 是系统彩色字形，颜色不受 CSS
     控制，在深色标题栏/导航上会跟主题打架，各字体下的字符字形度量也不一致。
     引用一律写全 '#i-名字'：字面量能被 grep 到，也能被 ui_sprite_test.go 静态校验。 */
  const icoNode = window.dfoIco.node;
  const icoHTML = window.dfoIco.html;

  // 开发者选项状态（由 config.get 刷新）：游戏模式默认「按角色」、启动档位默认「原生启动」。
  // 声明放在这里而非使用处附近：初始化序列也会调用 refreshConfig，早于后文的 let 会命中 TDZ。
  let gameMode = 'auto';
  let launchMode = 'native';
  // 启动环境（存储）档位：默认 SQLite（业主 2026-10-05 决策）。detail 是后端给的
  // 一句话描述（含库位置 / DSN 主机，口令已打码），两处显示共用它。
  let storageRoute = 'sqlite';
  let storageRouteDetail = '';
  // 界面档位：simple = 简洁版（本仓这条线，也是默认档），intuitive = 直观版（合并进来的上游那套）。
  // 两棵树都在这颗 exe 里，切档只是换入口页，不动存档、账号与更新源。初值与后端
  // config.UiVariant 的默认档同值，只在 config.get 还没回来时兜底显示。
  let uiVariant = 'simple';
  // 登录账号（开发账号名）：accountName 是下次「开始游戏」要登录的那一个，accountList 是下拉的
  // 清单（后端 config.get 的 accounts：当前账号排最前 + 服务端报上来的旧账号 + 默认账号）。
  // 初值与后端 config.AccountDefault 同值，只在配置还没读出来时兜底显示。
  let accountName = 'probe';
  let accountList = [];
  // 「关闭游戏后自动停止服务端」开关（默认开）
  let autoStopClient = true;

  /* ---------- 日志面板 ---------- */
  const logBody = $('logBody');
  const MAX_LOG_LINES = 2000;

  // 日志行上的"就地修复"按钮：后端在日志里带 action 时渲染（见 logbus.Line 的 Action 字段）。
  // 这里原来是 resetPgPassword（数据库账号密码不一致时的一键重置）；2026-10-06 随业主决策
  // 「彻底移除 pgsql 支持」一起删掉 —— internal/logbus 里没有任何调用方再发这个 action，
  // 它调的 storage.resetPgPassword 后端也不存在，留着就是一条永远点不到、点到也报"未知方法"的死路。
  const LOG_ACTIONS = {};

  // statusFold 必须声明在 logFold 之前（而不是留在下文「状态区折叠」那一节）：
  // logApplyFold() 在本节末尾就要落一次初始态，它会调 statusApplyFold() → statusFolded()
  // → 读 statusFold。函数声明会提升，const 不会，放在后面会在那一刻命中 TDZ 抛
  // ReferenceError，把整条 IIFE 从那一行起全部中断（实测：init 不跑、体检与折叠按钮的
  // 监听器全挂不上）。同类的"声明顺序"坑见本文件开头 gamePhase 那段注释。
  const statusFold = { auto: false, user: null };

  // 面板折叠：**默认展开**（2026-10-04 用户改的要求；一开始是"默认收起、报错才展开"）。
  // 语义仍照搬状态区那套双状态：玩家手动点过就以手动为准，但一条新错误
  // 会夺回控制权——有问题还收着，等于把故障藏起来。
  const logFold = { auto: false, user: null };

  function logFolded() {
    return logFold.user === null ? logFold.auto : logFold.user;
  }

  function logApplyFold() {
    const folded = logFolded();
    const panel = $('logpanel');
    // 文档在后台时内核会挂起 CSS 过渡，动画永远停在起始值（状态区那边实测过），
    // 所以不可见时直接关过渡落到终态。折叠体是 display:none，本就不在 Tab 序列里，
    // 不像状态区那样需要补 inert —— 而且面板里还留着折叠按钮，整块 inert 会把入口一起断掉。
    const animate = document.visibilityState === 'visible';
    if (!animate) panel.style.transition = 'none';
    panel.classList.toggle('folded', folded);
    if (!animate) {
      void panel.offsetHeight;   // 强制一次布局，让 transition:none 真正生效
      panel.style.transition = '';
    }
    const btn = $('btnLogFold');
    btn.textContent = folded ? '▲' : '▼';
    btn.title = folded ? '展开日志面板' : '折叠日志面板';
    // 日志展开/收起会改变状态区是否被强制收起，两边必须同步重算。
    // 单向依赖：statusApplyFold 不会回头调本函数，所以不会递归。
    statusApplyFold();
  }

  function logToggleFold() {
    logFold.user = !logFolded();
    logApplyFold();
  }

  function appendLog(line) {
    if (!line) return;
    // 先展开再写行：折叠态下 .log-body 是 display:none、scrollHeight 为 0，
    // 放到后面那次"贴底滚动"就滚不动了。
    if (line.level === 'error' && logFolded()) {
      logFold.auto = false;
      logFold.user = null;
      logApplyFold();
    }
    const row = document.createElement('div');
    row.className = 'ln-' + (line.level || 'info');
    const t = document.createElement('span');
    t.className = 'ln-time';
    t.textContent = '[' + (line.time || '') + '] ';
    row.appendChild(t);
    row.appendChild(document.createTextNode(line.text || ''));
    const act = line.action ? LOG_ACTIONS[line.action] : null;
    if (act) {
      const btn = document.createElement('button');
      btn.className = 'btn btn-mini ln-action';
      btn.textContent = line.action_text || '一键修复';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        act();
      });
      row.appendChild(btn);
    }
    logBody.appendChild(row);
    while (logBody.childElementCount > MAX_LOG_LINES) logBody.removeChild(logBody.firstChild);
    logBody.scrollTop = logBody.scrollHeight;
  }
  api.on('log', appendLog);

  $('btnLogClear').addEventListener('click', () => { logBody.innerHTML = ''; });
  $('btnLogCopy').addEventListener('click', async () => {
    try {
      await navigator.clipboard.writeText(logBody.innerText);
      toast('日志已复制到剪贴板');
    } catch (e) {
      toast('复制失败：' + e.message);
    }
  });
  $('btnLogFold').addEventListener('click', logToggleFold);
  logApplyFold();   // 落一次初始态：默认收起，箭头与 title 由这里同步

  /* ---------- 提示条 ---------- */
  let toastTimer = null;
  function toast(text) {
    const el = $('toast');
    el.textContent = text;
    el.classList.add('show');
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.remove('show'), 2600);
  }

  // Go 侧需要玩家立刻看见的结论（例如"客户端根本没起来"）
  api.on('game.alert', (p) => { if (p && p.text) toast(p.text); });

  /* ---------- 进度展示：数字 + 条形 ---------- */
  // 用户要求：涉及进度的地方"除了数字还要有条形"，玩家才看得懂。
  // bytes=true 按字节显示（下载），false 按条目数显示（更新文件数）。
  // total<=0 表示拿不到总量，此时只显示"准备中…"，进度条停在起点。
  function showProgress(id, label, done, total, bytes) {
    const box = $(id);
    if (!box) return;
    const bar = box.querySelector('.progress-bar > i');
    const text = box.querySelector('.progress-text');
    box.classList.remove('indeterminate');
    box.hidden = false;
    if (!bar || !text) return;
    if (!(total > 0)) {
      bar.style.width = '0%';
      text.textContent = (label || '') + '准备中…';
      return;
    }
    // 条形按精确比例走（零宽会让人以为没动）；数字在 10% 以下给一位小数，
    // 否则 67MB 的下载刚开始时会一直停在"0%"。
    const pct = Math.max(0, Math.min(100, (done / total) * 100));
    bar.style.width = pct.toFixed(2) + '%';
    const shown = pct < 10 ? pct.toFixed(1) : String(Math.floor(pct));
    const amount = bytes
      ? fmtSize(done) + ' / ' + fmtSize(total)
      : done + ' / ' + total + ' 个文件';
    text.textContent = (label || '') + shown + '%（' + amount + '）';
  }

  // 没有确定百分比的阶段（例如 go build）：改用循环动画条，避免看着像卡死。
  function showIndeterminate(id, label) {
    const box = $(id);
    if (!box) return;
    box.hidden = false;
    box.classList.add('indeterminate');
    const text = box.querySelector('.progress-text');
    if (text) text.textContent = label || '处理中…';
  }

  function hideProgress(id) {
    const box = $(id);
    if (box) {
      box.hidden = true;
      box.classList.remove('indeterminate');
    }
  }

  /* ---------- 窗口控制（无边框） ---------- */
  $('btnMin').addEventListener('click', () => callQuiet('win.minimize'));
  $('btnClose').addEventListener('click', () => callQuiet('win.close'));

  async function toggleMaximize() {
    try {
      const r = await api.call('win.maximize');
      $('btnMax').classList.toggle('maxed', !!(r && r.maximized));
    } catch (e) { /* 忽略 */ }
  }
  $('btnMax').addEventListener('click', toggleMaximize);

  // 标题栏拖动；双击切换最大化。
  // 注意：不能依赖 dblclick 事件——首次 mousedown 已让 Go 侧进入系统拖动模态循环，
  // 第二次点击的 dblclick 会被系统循环吞掉。因此用「时间 + 位移」双阈值自行判定双击
  //（420ms / 6px，接近系统 GetDoubleClickTime 行为）。
  const dragArea = $('tbDrag');
  let lastDown = { t: 0, x: 0, y: 0 };
  dragArea.addEventListener('mousedown', (e) => {
    if (e.button !== 0) return;
    const now = Date.now();
    const isDouble = now - lastDown.t < 420 &&
      Math.abs(e.screenX - lastDown.x) < 6 && Math.abs(e.screenY - lastDown.y) < 6;
    lastDown = { t: now, x: e.screenX, y: e.screenY };
    if (isDouble) {
      lastDown.t = 0;
      toggleMaximize();
      return;
    }
    callQuiet('win.drag');
  });

  // 8 向缩放手柄
  document.querySelectorAll('.rz').forEach((el) => {
    el.addEventListener('mousedown', (e) => {
      if (e.button !== 0) return;
      e.preventDefault();
      callQuiet('win.resize', { edge: el.dataset.edge });
    });
  });

  /* ---------- 屏蔽整页缩放 ---------- */
  // WebView2 就是 Chromium，默认把 Ctrl+滚轮当页面缩放。本界面是按固定尺寸排的
  // （顶栏 62px、左轨 --rail-w、日志 --note-h 全是 px 硬编），一缩放整版就错位。
  // 必须 passive:false：Chrome 里 wheel 监听器默认是 passive 的，passive 下 preventDefault 无效。
  // 触控板捏合同样走 ctrlKey 的 wheel，所以一并挡掉。
  window.addEventListener('wheel', (e) => {
    if (e.ctrlKey) e.preventDefault();
  }, { passive: false });

  // 键盘那条路（Ctrl 与 + - = 0）会产生一模一样的破坏，只堵滚轮等于留了个后门。
  // 注：这一条超出你原话范围，不想要就删这个 keydown 监听。
  document.addEventListener('keydown', (e) => {
    if (!(e.ctrlKey || e.metaKey)) return;
    if (e.key === '=' || e.key === '+' || e.key === '-' || e.key === '_' || e.key === '0') {
      e.preventDefault();
    }
  });

  /* ---------- 导航（方案A：常驻侧边导航；旧首页「状态/更新」页签机制已随卡片下线） ---------- */
  // 抽成函数：新手指引要按步骤切页（不能只靠模拟点击）。
  // 「更新中心」页的通道/版本清单懒加载也挂在这里：走首页卡的「进入更新中心」按钮、
  // 新手引导第 5 步都会经过它，保证页面每次亮起都能读到最新清单。
  // 侧栏不放「更新中心」项（业主 2026-10-09 第二轮），更新入口收进首页卡。
  function activateNav(page) {
    document.querySelectorAll('.nav-item').forEach((b) => b.classList.toggle('active', b.dataset.page === page));
    document.querySelectorAll('.page').forEach((p) => p.classList.toggle('active', p.id === 'page-' + page));
    if (page === 'update') {
      // 点开「更新中心」页即刷新通道清单；"有没有更新"由 checkUpdate 的权威结论决定
      // （Hero「检查更新」红点会随之点亮/熄灭）。
      refreshUpdateChannels().catch(() => {});
    }
  }

  function activateTab(name) {
    // 旧首页的状态/更新页签已拆成首页卡片与「更新中心」页；本函数只为兼容
    // 新手指引的切页步骤保留，现在只负责刷新更新通道。
    if (name === 'update') refreshUpdateChannels().catch(() => {});
  }

  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled) {
        toast('该功能尚未开放（见设计文档 §1.4 演进路线）');
        return;
      }
      activateNav(btn.dataset.page);
      // 「存档」页的状态要现读：存档文件的大小/修改时间、以及"游戏是不是在跑"，都可能刚从
      // 上一次打开到现在变过。读的是 store.saveInfo（真实存在的 RPC，见 cmd/launcher/main.go）。
      if (btn.dataset.page === 'save') loadSaveInfo();
      if (btn.dataset.page === 'mods') {
        loadMods();
        // Lua 规则脚本与 mod 列表是同一页的两块，进页面一起读。
        luaLoad();
      }
    });
  });

  // 「首页」返回按钮已随方案A下线（2026-10-09）：侧边导航常驻，首页本身就是第一个条目，
  // 不再需要非首页页面右下角那颗按钮。（旧首页的 .tab 页签元素已整体移除，原页签点击
  // 绑定随之消失；activateTab 仍保留，供新手指引调用。）

  /* ---------- MOD 工具：mod 库（列表 / 导入导出 / 删除 / 批量安装卸载） ----------
     业主 2026-10-06 定的口径：原来那个「汉化补丁」勾选框下线，这一页改成 mod 库管理器。
     两套事实来源都在后端：列表 = internal/modlib 扫 <整合包>\mods（认两层）；
     安装状态 = modkit 注册表 + 服务端 mods 目录。前端只做分页渲染与勾选状态。
     「安装状态」列是**只读标记**，改它要走工具栏的安装/卸载（引擎负责落位与逐字节还原）。 */
  const modLib = {
    page: 1, size: 20, pages: 1, total: 0, reloadPending: false,
    items: [], sel: new Set(), busy: false, dir: '',
  };
  // modLiveLog 是安装/卸载进行中的那份"引擎原文"流（事件逐行追加）。
  let modLiveLog = null;

  function modSetHint(text, isError) {
    const el = $('modHint');
    el.textContent = text || '';
    el.classList.toggle('ml-error', !!isError);
  }

  // 勾选态与所有批量操作用**库内相对路径**当唯一键（modkit-web 同一口径）：
  // 同一个库里可能有两个同 id 的目录，用 id 当键会让批量操作选错对象。
  function modSelKeys() { return Array.from(modLib.sel); }

  function modDateText(rfc) {
    if (!rfc) return '—';
    const d = new Date(rfc);
    if (isNaN(d.getTime())) return rfc;
    const p = (n) => String(n).padStart(2, '0');
    return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' +
      p(d.getHours()) + ':' + p(d.getMinutes());
  }

  function modCell(row, text, cls) {
    const td = document.createElement('td');
    if (cls) td.className = cls;
    td.textContent = text;
    row.appendChild(td);
    return td;
  }

  function modSetBusy(on) {
    modLib.busy = !!on;
    modRenderToolbar();
    // 忙的时候被丢弃的刷新请求，在这里补跑一次。
    // 从前 loadMods 开头是 `if (modLib.busy) return;` —— 导入/安装刚结束时那次刷新
    // 会**凭空消失**，列表停在旧状态，看起来像"装上了但列表里没有"。
    if (!on && modLib.reloadPending) {
      modLib.reloadPending = false;
      loadMods(true);
    }
  }

  function modRenderToolbar() {
    const busy = modLib.busy;
    const n = modLib.sel.size;
    const none = busy || n === 0;
    $('btnModImport').disabled = busy;
    $('btnModExport').disabled = none;
    $('btnModInstall').disabled = none;
    $('btnModUninstall').disabled = none;
    $('btnModDelete').disabled = none;
    $('btnModOpenDir').disabled = busy || !modLib.dir;
    $('modPageSize').disabled = busy;
    $('modCheckAll').disabled = busy || modLib.items.length === 0;
    $('modPrev').disabled = busy || modLib.page <= 1;
    $('modNext').disabled = busy || modLib.page >= modLib.pages;
    $('modSelCount').textContent = n ? ('已选 ' + n + ' 项') : '';
    // 每行的热开关跟着忙闲走：安装/卸载正在写盘时翻开关，得到的实况会是半更新状态。
    // 必须在这里统一回置 —— 行是在 modSetBusy(true) 期间渲染出来的（renderRows 时 busy 仍为真），
    // 只在渲染那一刻读 busy 会把开关永久锁死。
    for (const box of $('modRows').querySelectorAll('.ml-switch input')) box.disabled = busy;
  }

  /* ---- 每行的「启用」开关：热加载模式的入口（业主 2026-10-11） ----
     开关写的必须是**这个 mod 自己认的启停凭据**，落点由后端算好交给这里（enableScope）：
       · server —— <服务端模块>\mods\enabled.json，服务端每秒读一次并把在跑的集合迁过去；
       · client —— mod 在 layers.client.enable 里声明的那把旗子（插件自己读它）；
       · both   —— 一次点击同时写两处。
     隔壁的「生效」列写**进程实况**（服务端自己落的 mods-status.json），所以它会比开关慢一拍：
     这是两个控件各说各的真相，不是"开关没生效"。 */
  function modEnableSwitch(m) {
    const label = document.createElement('label');
    label.className = 'ml-switch';
    const box = document.createElement('input');
    box.type = 'checkbox';
    box.checked = !!m.enabled;
    box.disabled = !!modLib.busy;
    box.setAttribute('aria-label', (m.name || m.id) + ' 的启用开关');
    const track = document.createElement('span');
    track.className = 'ml-switch-track';
    const tips = [];
    const scope = m.enableScope || 'server';
    if (scope === 'client') {
      tips.push(m.needsRestart
        ? '写的是这个 mod 自己那份客户端旗子：插件只在游戏启动时读它，翻完要重启游戏才与新状态一致。'
        : '写的是这个 mod 自己那份客户端旗子：插件按存盘即生效，不用重启游戏、不用重装。');
    } else if (scope === 'both') {
      tips.push('这一行两半都管：一次点击同时写服务端启用清单与客户端旗子（只停一半的话界面就不能叫"已停用"）。');
      if (!m.needsRestart) tips.push('服务端那半下一秒就按新状态派发，不用重启、不用重新编译。');
    } else if (m.hotSwitch) {
      tips.push('热生效：翻开关不用重启服务端、不用重新编译，服务端下一秒就按新状态派发。');
    } else if (!m.liveKnown) {
      tips.push('现在读不到服务端运行实况（进程没在跑，或它是不写实况的旧版程序）。' +
        '开关仍会立刻写入启用清单，生效时点以服务端下一次启动为准。');
    } else {
      tips.push('勾选会立刻写入启用清单，但这个 mod 的钩子要重启服务端才与清单一致' +
        '（原因见隔壁的状态徽章）。');
    }
    if (modLib.busy) tips.push('有导入/安装操作正在跑，先等它结束。');
    if (tips.length) label.title = tips.join('\n');
    box.addEventListener('change', () => modToggleEnable(m, box));
    label.appendChild(box);
    label.appendChild(track);
    return label;
  }

  async function modToggleEnable(m, box) {
    const want = box.checked;
    if (modLib.busy) {
      box.checked = !want;
      modSetHint('请等当前的导入/安装操作结束再改开关。', true);
      return;
    }
    box.disabled = true;
    try {
      const r = await api.call('mods.setEnabled', { id: m.id, enabled: want });
      // 先把意图记回这一行：实况要等服务端重写文件后才追得上，中间这次重渲染不能把勾翻回去。
      m.enabled = want;
      modSetHint((r && r.hint) ? r.hint :
        '已' + (want ? '启用' : '停用') + ' ' + (m.name || m.id) + '（写入这个 mod 的启用凭据）。');
      // 服务端每秒轮询清单、每 15 秒重写一次实况；2.5 秒后补一次静默刷新让状态徽章追上开关。
      // 追不上就照实显示"待服务端读取"，不假装已经生效。
      setTimeout(() => { loadMods(true); }, 2500);
    } catch (e) {
      box.checked = !want;
      modSetHint('改开关失败：' + e.message, true);
    } finally {
      box.disabled = false;
    }
  }

  function modRenderRows() {
    const tbody = $('modRows');
    tbody.innerHTML = '';
    for (const m of modLib.items) {
      const tr = document.createElement('tr');
      const picked = modLib.sel.has(m.dirName);
      if (picked) tr.classList.add('ml-picked');

      const tdChk = document.createElement('td');
      tdChk.className = 'ml-chk';
      // 库外条目（dirName 为空 = 注册表已装、库目录里没有）**不能勾选**：
      // 安装 / 导出 / 删除都以库内相对路径为键，它们没有键。只读展示 + 提示怎么卸载。
      if (!m.dirName) {
        const mark = document.createElement('span');
        mark.className = 'ml-badge ml-badge-off';
        mark.textContent = '库外';
        mark.title = m.installedNote || '不在 mod 库里';
        tdChk.appendChild(mark);
      } else {
        const box = document.createElement('input');
        box.type = 'checkbox';
        box.checked = picked;
        box.setAttribute('aria-label', '选择 ' + (m.name || m.dirName));
        box.addEventListener('change', () => {
          if (box.checked) modLib.sel.add(m.dirName);
          else modLib.sel.delete(m.dirName);
          tr.classList.toggle('ml-picked', box.checked);
          modRenderToolbar();
        });
        tdChk.appendChild(box);
      }
      tr.appendChild(tdChk);

      // 名称 + 副行（id / 版本 / 层 / 大小）+ 库内相对路径 + 校验问题
      const tdName = document.createElement('td');
      const name = document.createElement('div');
      name.className = 'ml-name';
      name.textContent = m.name || m.dirName;
      tdName.appendChild(name);
      const bits = [];
      if (m.id && m.id !== m.name) bits.push(m.id);
      if (m.version) bits.push('v' + m.version);
      if (m.layers && m.layers.length) bits.push('层：' + m.layers.join(' / '));
      bits.push(fmtSize(m.sizeBytes || 0));
      const sub = document.createElement('div');
      sub.className = 'ml-sub';
      // 路径并入同一行末尾（业主 2026-10-07：行高要缩减 —— 路径单独占一行会把每行顶高一层）。
      // 这一行是 nowrap + 省略号，全文进 title（见 .ml-table-mods .ml-sub）。
      sub.textContent = bits.join(' · ') + ' · ' + (m.dirName || '不在 mod 库（从外部路径安装）');
      sub.title = sub.textContent;
      tdName.appendChild(sub);
      if (m.problems && m.problems.length) {
        const bad = document.createElement('div');
        bad.className = 'ml-problem';
        bad.textContent = '校验不通过（不能安装）：' + m.problems.join('；');
        // 一行截断、悬停看全文：从前这段长文本在窄列里折成很多行，把整行顶得极高。
        bad.title = bad.textContent;
        tdName.appendChild(bad);
      }
      tr.appendChild(tdName);

      // 简介单独一列（业主 2026-10-07）。一行截断，全文进 title —— 行高不能因为它涨。
      const tdDesc = document.createElement('td');
      tdDesc.className = 'ml-desc';
      const desc = String(m.description || '').replace(/\s+/g, ' ').trim();
      tdDesc.textContent = desc || '—';
      if (desc) tdDesc.title = desc;
      tr.appendChild(tdDesc);

      modCell(tr, modDateText(m.addedAt), 'ml-date');

      const tdState = document.createElement('td');
      tdState.className = 'ml-state';
      const badge = document.createElement('span');
      // 「安装状态」只回答**装没装**（业主 2026-10-07：安装与生效分两列 —— 装完不等于生效，
      // 把"未编译所以不生效"塞进这一列会让玩家以为没装上）。
      // trace = 只有服务端源码残留、客户端注册表里没有安装记录：它**不是**正常的已安装，
      // 而且此刻也没法按备份还原。以前这一类被渲染成「已安装」，玩家点卸载又被引擎
      // 以"尚未通过 modkit 安装"顶回来 —— 看着像装了、实际既不生效也卸不掉。
      if (m.trace) {
        badge.className = 'ml-badge ml-badge-warn';
        badge.textContent = '残留';
      } else {
        badge.className = 'ml-badge ' + (m.installed ? 'ml-badge-on' : 'ml-badge-off');
        badge.textContent = m.installed ? '已安装' : '未安装';
      }
      if (m.installedNote) badge.title = m.installedNote;
      tdState.appendChild(badge);
      tr.appendChild(tdState);

      // 「启用」列（业主 2026-10-11：单独一列，不放「生效」列里）：这一行的开关写的是
      // 这个 mod 自己认的启停凭据 —— 服务端清单、客户端旗子，或两半同时。
      // 落点判据全在后端（internal/modlib/enable.go），这里只看 switchable。
      const tdEnable = document.createElement('td');
      tdEnable.className = 'ml-enable';
      if (m.installed && m.switchable) {
        tdEnable.appendChild(modEnableSwitch(m));
      } else {
        const dash = document.createElement('span');
        dash.className = 'ml-badge ml-badge-off';
        dash.textContent = '—';
        if (m.installed && m.clientFlagNote) dash.title = m.clientFlagNote;
        tdEnable.appendChild(dash);
      }
      tr.appendChild(tdEnable);

      // 「生效」列只回答"现在到底生不生效"：徽章取值优先来自服务端写的实况（生效中 / 已停用 /
      // 待重启生效 / 待服务端读取 / 未生效（需编译服务端）），读不到实况时退回启动器本地推断；
      // 未安装时后端给空串 → 显示 —。这一列一个控件都不放 —— 动手在隔壁。
      const tdEffective = document.createElement('td');
      tdEffective.className = 'ml-effective';
      if (m.installed && m.effectiveState) {
        const eff = document.createElement('span');
        eff.className = 'ml-badge ' + (m.effectiveWarn ? 'ml-badge-warn' : 'ml-badge-on');
        eff.textContent = m.effectiveState;
        const effTips = [];
        if (m.effectiveNote) effTips.push(m.effectiveNote);
        if (m.serverNote && m.serverNote !== m.effectiveNote) effTips.push(m.serverNote);
        if (m.serverStale) {
          effTips.push('服务端程序里没有这个 mod（未编译，或已被预编译包覆盖）。' +
            '点首页「更新中心」卡行末的「进入更新中心」，再点「强制编译服务端」，编译完成后重启游戏即生效。');
        }
        if (effTips.length) eff.title = effTips.join('\n');
        tdEffective.appendChild(eff);
        if (m.effectiveWarn && m.effectiveNote) {
          const why = document.createElement('div');
          why.className = 'ml-stale-note';
          why.textContent = m.effectiveNote;
          tdEffective.appendChild(why);
        }
      } else {
        const dash = document.createElement('span');
        dash.className = 'ml-badge ml-badge-off';
        dash.textContent = '—';
        tdEffective.appendChild(dash);
      }
      tr.appendChild(tdEffective);

      // 「操作」列（业主 2026-10-11：生效与制作人之间加一列）。
      // 判据在后端：m.settings 非空 = 这个 mod 拥有自己的管理页（mod 框架的通用架构 ——
      // 包内带 settings/manifest.json + 编辑页），这里只渲染按钮。点击后由启动器
      // 把编辑页以本机 HTTP 服务暴露，并交给系统默认浏览器打开。
      const tdOps = document.createElement('td');
      tdOps.className = 'ml-ops';
      if (m.settings && m.settings.title) {
        const edit = document.createElement('button');
        edit.type = 'button';
        edit.className = 'ml-edit';
        edit.textContent = '编辑';
        const where = m.settings.from ? '（' + m.settings.from + '）' : '';
        edit.title = '打开「' + m.settings.title + '」编辑页' + where;
        edit.addEventListener('click', async () => {
          try {
            const r = await api.call('mods.edit.open', { key: m.dirName || m.id });
            modSetHint(r && r.title ? '已打开「' + r.title + '」的编辑页' : '已打开编辑页');
          } catch (e) {
            modSetHint('打开编辑页失败：' + e.message, true);
          }
        });
        tdOps.appendChild(edit);
      } else {
        const dash = document.createElement('span');
        dash.className = 'ml-badge ml-badge-off';
        dash.textContent = '—';
        tdOps.appendChild(dash);
      }
      tr.appendChild(tdOps);

      modCell(tr, m.author || '未填写', 'ml-author');
      tbody.appendChild(tr);
    }
    $('modEmpty').hidden = modLib.total > 0;
    $('modPager').hidden = modLib.total === 0;
    $('modCount').textContent = '共 ' + modLib.total + ' 个 mod';
    $('modPageInfo').textContent = '第 ' + modLib.page + ' / ' + modLib.pages + ' 页';
    if ($('modPageSize').value !== String(modLib.size)) $('modPageSize').value = String(modLib.size);
    $('modCheckAll').checked = modLib.items.length > 0 &&
      modLib.items.every((m) => modLib.sel.has(m.dirName));
    modRenderToolbar();
  }

  // quiet = 操作完之后的后台刷新：不动提示行，把它留给调用方那句结果
  //（"已导入 N 个 / 安装完成：成功 N 个"）—— 否则刚说完就被"mod 库：…"覆盖掉。
  async function loadMods(quiet) {
    // 忙的时候**不静默丢弃**刷新请求：记一个待办，等当前操作结束时补跑（见 modSetBusy）。
    if (modLib.busy) { modLib.reloadPending = true; return; }
    modSetBusy(true);
    if (!quiet) modSetHint('正在读取 mod 库…');
    try {
      const r = await api.call('mods.list', { page: modLib.page, size: modLib.size });
      modLib.items = r.items || [];
      modLib.page = r.page || 1;
      modLib.pages = r.pages || 1;
      modLib.total = r.total || 0;
      modLib.dir = r.modsDir || '';
      modRenderRows();
      if (!quiet) {
        const notes = ['mod 库：' + (r.modsDir || '未知')];
        if (!r.clientDir) notes.push('还没配置游戏客户端目录：安装/卸载需要它（去「设置」里选 DFO.exe）');
        if (r.note) notes.push(r.note);
        modSetHint(notes.join('　|　'));
      }
    } catch (e) {
      modLib.items = [];
      modLib.total = 0;
      modRenderRows();
      modSetHint('读取 mod 库失败：' + e.message, true);
    } finally {
      modSetBusy(false);
    }
  }

  /* ---- 导入：先只校验，把每个 mod 的通过/问题逐条列出来，通过之后才落盘 ---- */
  async function modImport() {
    if (modLib.busy) return;
    modSetBusy(true);
    modSetHint('请选择要导入的 .zip 包…');
    let r;
    try {
      r = await api.call('mods.inspect');
    } catch (e) {
      modSetBusy(false);
      modSetHint('打开文件选择框失败：' + e.message, true);
      return;
    }
    modSetBusy(false);
    if (!r || r.cancelled) { modSetHint('已取消导入。'); return; }
    if (r.error) { modSetHint('这个包不能用：' + r.error, true); return; }
    modShowImportDialog(r);
  }

  function modShowImportDialog(r) {
    const cands = r.candidates || [];
    const bad = cands.filter((c) => (c.problems || []).length > 0);
    const lines = ['包：' + r.zip,
      '共 ' + cands.length + ' 个 mod，' + (cands.length - bad.length) + ' 个通过校验。', ''];
    for (const c of cands) {
      const probs = c.problems || [];
      lines.push((probs.length ? '[不通过] ' : '[通过] ') + (c.name || c.dirName) +
        '（落位目录：' + (c.dirName || '?') + '，' + fmtSize(c.bytes || 0) + '）' +
        (c.exists ? '  [库里已有同目录]' : ''));
      for (const p of probs) lines.push('    · ' + p);
    }
    if (bad.length) lines.push('', '任何一份不过就整批不落盘：请先修好包再导入。');

    // 覆盖开关只在"全部通过"时出现 —— 校验不过的包没有可导入的东西。
    let overwriteBox = null;
    showModal({
      title: bad.length ? '导入校验没通过' : '导入 mod',
      body: lines.join('\n'),
      slot: bad.length ? null : (slot) => {
        const label = document.createElement('label');
        label.className = 'chk-inline';
        overwriteBox = document.createElement('input');
        overwriteBox.type = 'checkbox';
        label.appendChild(overwriteBox);
        const span = document.createElement('span');
        span.textContent = '覆盖库里已存在的同名目录（默认跳过它们）';
        label.appendChild(span);
        slot.appendChild(label);
      },
      actions: bad.length
        ? [{ text: '关闭' }]
        : [
          { text: '取消' },
          {
            text: '校验通过，导入',
            style: 'btn-primary',
            fn: () => modRunImport(r.zip, !!(overwriteBox && overwriteBox.checked)),
          },
        ],
    });
  }

  async function modRunImport(zip, overwrite) {
    modSetBusy(true);
    modSetHint('正在导入…');
    try {
      const res = await api.call('mods.import', { zip, overwrite });
      if (res && res.error) {
        modSetHint('导入失败：' + res.error, true);
        return;
      }
      const rep = (res && res.report) || {};
      const okCount = (rep.imported || []).length;
      const skipped = (rep.skipped || []).length;
      modSetHint('已导入 ' + okCount + ' 个 mod' +
        (skipped ? '，跳过 ' + skipped + ' 个（库里已存在同目录）' : '') + '。');
      if (okCount) toast('已导入 ' + okCount + ' 个 mod');
    } catch (e) {
      modSetHint('导入失败：' + e.message, true);
    } finally {
      modSetBusy(false);
      modLib.page = 1;
      await loadMods(true);
    }
  }

  /* ---- 导出：选 1 个 = 包根就是 mod 根；多个 = 每个一个子目录（两种都能重新导入） ---- */
  async function modExport() {
    const keys = modSelKeys();
    if (!keys.length) return;
    modSetBusy(true);
    modSetHint('正在导出 ' + keys.length + ' 个 mod…');
    try {
      const r = await api.call('mods.export', { keys });
      if (r && r.cancelled) { modSetHint('已取消导出。'); return; }
      if (r) {
        modSetHint('已导出 ' + r.count + ' 个 mod（' + r.sizeText + '）：' + r.path);
        toast('已导出 ' + r.count + ' 个 mod');
      }
    } catch (e) {
      modSetHint('导出失败：' + e.message, true);
    } finally {
      modSetBusy(false);
    }
  }

  /* ---- 删除：不可撤销，所以给一次二次确认 ---- */
  function modDelete() {
    const keys = modSelKeys();
    if (!keys.length) return;
    showModal({
      title: '删除选中的 mod',
      body: '将从 mod 库删除下面 ' + keys.length + ' 个 mod（不可撤销）：\n\n' +
        keys.join('\n') +
        '\n\n只动 mod 库里的这些目录；已经装到游戏里的部分请改用「卸载选中」逐字节还原。' +
        '被别的 mod 依赖时会被拒绝。',
      actions: [
        { text: '取消' },
        { text: '确认删除', style: 'btn-red', fn: () => modRunDelete(keys) },
      ],
    });
  }

  async function modRunDelete(keys) {
    modSetBusy(true);
    modSetHint('正在删除…');
    try {
      const r = await api.call('mods.delete', { keys });
      if (r && r.error) {
        modSetHint('删除失败：' + r.error, true);
        return;
      }
      const done = (r && r.done) || [];
      for (const k of done) modLib.sel.delete(k);
      modSetHint('已删除 ' + done.length + ' 个 mod。');
      toast('已删除 ' + done.length + ' 个 mod');
    } catch (e) {
      modSetHint('删除失败：' + e.message, true);
    } finally {
      modSetBusy(false);
      await loadMods(true);
    }
  }

  /* ---- 安装 / 卸载：一键跑勾选的那些，结果进步骤面板（引擎原文照抄） ---- */
  function modStepsClear() {
    modLiveLog = null;
    const el = $('modSteps');
    el.innerHTML = '';
    el.hidden = true;
  }

  /* 「装了服务端层的 mod，但当前服务端程序里没有它」这句事实由后端判（mods.install 的
     回报里带 serverBinary：gaps + 逐项 checks），判据与 MOD 列表那一列是同一份
     （internal/modlib 的 ReportServerBinary）。界面只排版，不自己猜哪一行编过 ——
     两边各判一套的实机表现就是"界面说未生效、点开始游戏却直接放行"。 */
  function modBinaryVerdicts(r) {
    const byId = {};
    const rep = (r && r.serverBinary) || null;
    for (const c of ((rep && rep.checks) || [])) byId[String(c.id || '').toLowerCase()] = c;
    return { rep: rep, byId: byId };
  }

  // modServerLine 是这一步里那句"到底编没编进去"。四种情形分开说，含糊的那一句留给 unknown ——
  // 把"没判成"写成"已经在程序里"是假绿灯，写成"要重编"又会让玩家白跑一趟编译。
  function modServerLine(verdicts, id) {
    const c = verdicts.byId[String(id || '').toLowerCase()];
    const note = (c && c.note) ? (' ' + c.note) : '';
    if (c && c.verdict === 'present') return '含 server 层：当前服务端程序里已经有它，不用重新编译。';
    if (c && c.verdict === 'missing') return '含 server 层：当前服务端程序里没有它，要编进二进制才在跑。' + note;
    if (c && c.verdict === 'unknown') return '含 server 层：这一条没判成（确认不了它在不在当前服务端程序里）。' + note;
    return '含 server 层：改动要重新编译服务端二进制才会生效（生效状态见 MOD 列表那一列）。';
  }

  // modGapBox 把这一批里"程序中没有"的那几项单独摆一块，并给一颗能按的「立即编译」。
  function modGapBox(gaps) {
    const box = document.createElement('div');
    box.className = 'ml-step ml-step-bad';
    const head = document.createElement('div');
    head.className = 'ml-step-head';
    const mark = document.createElement('span');
    mark.className = 'ml-badge ml-badge-warn';
    mark.textContent = '未编译';
    head.appendChild(mark);
    const title = document.createElement('span');
    title.className = 'ml-step-title';
    title.textContent = gaps.length === 1
      ? '这份服务端程序里没有它 —— 装上了，但没在跑'
      : ('这份服务端程序里没有这 ' + gaps.length + ' 项 —— 装上了，但没在跑');
    head.appendChild(title);
    box.appendChild(head);

    const pre = document.createElement('pre');
    pre.className = 'ml-step-log';
    const lines = [];
    for (const g of gaps) {
      lines.push('· ' + (g.name || g.id) + '（' + g.id + '）' + (g.note ? '\n  ' + g.note : ''));
    }
    lines.push('');
    lines.push('现在点「开始游戏」，服务端会因「mod 声明与注册不一致」直接退出（它自带的 fail-closed 守卫）。');
    lines.push('「立即编译」就是更新页那颗「强制编译服务端」：在后台跑，进度见底部状态条与运行日志，不占界面。');
    pre.textContent = lines.join('\n');
    box.appendChild(pre);

    const btn = document.createElement('button');
    btn.className = 'btn btn-amber';
    btn.type = 'button';
    btn.textContent = '立即编译';
    btn.addEventListener('click', () => rebuildServer());
    box.appendChild(btn);
    return box;
  }

  function modRenderSteps(r) {
    const el = $('modSteps');
    el.innerHTML = '';
    modLiveLog = null; // 上面那一行已经把进行中的原文流删了，别留一个游离节点的引用
    const steps = (r && r.steps) || [];
    const verdicts = modBinaryVerdicts(r);
    if (!steps.length) { el.hidden = true; return; }
    for (const s of steps) {
      const box = document.createElement('div');
      box.className = 'ml-step ' + (s.ok ? 'ml-step-ok' : 'ml-step-bad');
      const head = document.createElement('div');
      head.className = 'ml-step-head';
      const mark = document.createElement('span');
      mark.className = 'ml-badge ' + (s.ok ? 'ml-badge-on' : 'ml-badge-off');
      mark.textContent = s.ok ? '成功' : (s.blocked ? '被阻断' : '失败');
      head.appendChild(mark);
      const title = document.createElement('span');
      title.className = 'ml-step-title';
      title.textContent = (s.name || s.key) + (s.id ? '（' + s.id + '）' : '');
      head.appendChild(title);
      box.appendChild(head);

      const lines = (s.lines || []).slice();
      if (s.error) lines.push('错误：' + s.error);
      if (s.needsRebuild) {
        lines.push(modServerLine(verdicts, s.id));
      }
      if (lines.length) {
        const pre = document.createElement('pre');
        pre.className = 'ml-step-log';
        pre.textContent = lines.join('\n');
        box.appendChild(pre);
      }
      el.appendChild(box);
    }
    const gaps = (verdicts.rep && verdicts.rep.gaps) || [];
    if (gaps.length) el.appendChild(modGapBox(gaps));
    el.hidden = false;
  }

  async function modRunOp(rpc, label) {
    const keys = modSelKeys();
    if (!keys.length) return;
    const dry = $('modDryRun').checked;
    modStepsClear();
    modSetBusy(true);
    modSetHint('正在' + label + (dry ? '（预演）' : '') + '…');
    try {
      const r = await api.call(rpc, { keys, dryRun: dry });
      modRenderSteps(r);
      const failed = (r && r.failed) || [];
      const done = (r && r.done) || [];
      modSetHint((r && r.summary) || (label + '完成。'), failed.length > 0);
      if (failed.length) toast(label + '：' + failed.length + ' 个没成功，详见步骤面板');
      else if (done.length) toast(label + '完成：' + done.length + ' 个');
    } catch (e) {
      modSetHint(label + '失败：' + e.message, true);
      toast(label + '失败：' + e.message);
    } finally {
      modSetBusy(false);
      if (!dry) await loadMods(true);
    }
  }

  // 引擎的逐行原文：装/卸过程中实时追加（含"正在编译服务端"这种长步骤的进度）。
  api.on('mods.progress', (p) => {
    if (!p || !p.line) return;
    const box = $('modSteps');
    if (!modLiveLog) {
      const pre = document.createElement('pre');
      pre.className = 'ml-step-log';
      box.hidden = false;
      box.appendChild(pre);
      modLiveLog = pre;
    }
    modLiveLog.textContent += (modLiveLog.textContent ? '\n' : '') + p.line;
    modLiveLog.scrollTop = modLiveLog.scrollHeight;
  });

  $('btnModImport').addEventListener('click', () => modImport());
  $('btnModExport').addEventListener('click', () => modExport());
  $('btnModInstall').addEventListener('click', () => modRunOp('mods.install', '安装'));
  $('btnModUninstall').addEventListener('click', () => modRunOp('mods.uninstall', '卸载'));
  $('btnModDelete').addEventListener('click', () => modDelete());
  $('btnModOpenDir').addEventListener('click', () => {
    if (modLib.dir) callQuiet('shell.openPath', { path: modLib.dir });
  });
  $('modCheckAll').addEventListener('change', (e) => {
    for (const m of modLib.items) {
      if (!m.dirName) continue; // 库外条目没有键，不参与勾选
      if (e.target.checked) modLib.sel.add(m.dirName);
      else modLib.sel.delete(m.dirName);
    }
    modRenderRows();
  });
  $('modPageSize').addEventListener('change', () => {
    modLib.size = Number($('modPageSize').value) || 20;
    modLib.page = 1;
    loadMods();
  });
  $('modPrev').addEventListener('click', () => {
    if (modLib.page > 1) { modLib.page -= 1; loadMods(); }
  });
  $('modNext').addEventListener('click', () => {
    if (modLib.page < modLib.pages) { modLib.page += 1; loadMods(); }
  });
  // 回到本页就重新读一次：mod 库可能在别处（资源管理器 / 另一个工具）被改过。
  window.addEventListener('focus', () => {
    if ($('page-mods').classList.contains('active')) {
      loadMods();
      luaLoad(true);
    }
  });

  /* ---------- MOD 工具页：两张卡的手风琴（业主 2026-10-07） ----------
     从前两张卡靠 CSS 的 `flex: 1 1 0` **强制等高平分**，于是 mod 列表被挤到只剩三四行。
     现在改成手风琴：**同一时间最多展开一张**，展开的那张拿走全部剩余高度。
     折叠状态只由 CSS 类决定（fold-open / fold-collapsed），这里只负责切换与无障碍属性；
     这样做的好处是"哪张展开"不影响各自的加载/渲染逻辑（列表照旧按需重读）。 */
  const modFoldCards = [$('cardMods'), $('cardLua')].filter(Boolean);
  function modFoldSetOpen(target) {
    for (const card of modFoldCards) {
      const on = card === target;
      card.classList.toggle('fold-open', on);
      card.classList.toggle('fold-collapsed', !on);
      const head = card.querySelector('.card-head');
      if (head) head.setAttribute('aria-expanded', on ? 'true' : 'false');
    }
  }
  for (const card of modFoldCards) {
    const head = card.querySelector('.card-head');
    if (!head) continue;
    // 点开的那张再点一次就收起。允许两张都收起 —— 要求"必须有一张展开"是多余的约束。
    const toggle = () => modFoldSetOpen(card.classList.contains('fold-open') ? null : card);
    head.addEventListener('click', toggle);
    head.addEventListener('keydown', (ev) => {
      if (ev.key === 'Enter' || ev.key === ' ') { ev.preventDefault(); toggle(); }
    });
  }
  // 初始态：展开 MOD 工具（这一页的主体是 mod 列表）。HTML 里已写好初始类，这里只对齐 aria。
  modFoldSetOpen($('cardMods') || null);

  /* ---------- Lua 规则脚本：服务端 <服务端模块>\mods\scripts\*.lua ----------
     这一块管的是**服务端真正读的那个目录**：服务端启动装配奖励管线时会把这里的每份
     .lua 一并加载，所以它是"不重新编译就能加一条奖励规则"的正式入口。
     三条口径写死在界面上，不做美化：
       · 由 mod 安装落位的脚本**只读**（那是那个 mod 的内容，要改就卸载它）；
       · 改完要**重启服务端**才生效（脚本是启动时一次性读进 Lua state 的）；
       · 服务端是**磁盘优先**的 —— 放一份与某个 mod 同名的脚本会盖住那个 mod 的规则。 */
  const luaRules = {
    items: [], dir: '', moduleDir: '', busy: false,
    // 编辑态：editing 为空 = 没打开；sha 是"打开时那份内容的哈希"，
    // 保存时回给后端 —— 两个人同时编辑时，后点保存的那个会被挡住而不是盖掉前一个。
    editing: '', sha: '', readonly: false,
  };

  function luaSetHint(text, isError) {
    const el = $('luaHint');
    el.textContent = text || '';
    el.classList.toggle('ml-error', !!isError);
  }

  function luaSetBusy(on) {
    luaRules.busy = !!on;
    $('btnLuaNew').disabled = !!on;
    $('btnLuaImport').disabled = !!on;
    $('btnLuaReload').disabled = !!on;
    $('btnLuaOpenDir').disabled = !!on || !luaRules.dir;
  }

  function luaDateText(rfc) {
    if (!rfc) return '—';
    const d = new Date(rfc);
    if (isNaN(d.getTime())) return rfc;
    const p = (n) => String(n).padStart(2, '0');
    return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' +
      p(d.getHours()) + ':' + p(d.getMinutes());
  }

  function luaRenderRows() {
    const tbody = $('luaRows');
    tbody.innerHTML = '';
    for (const it of luaRules.items) {
      const tr = document.createElement('tr');
      tr.className = 'lua-pick';
      if (luaRules.editing === it.name) tr.classList.add('lua-row-on');

      const tdName = document.createElement('td');
      const name = document.createElement('div');
      name.className = 'ml-name';
      name.textContent = it.name;
      tdName.appendChild(name);
      const bits = [it.sizeText || ''];
      if (it.providedBy && it.providedBy.length) {
        bits.push('会盖住 mod ' + it.providedBy.join('、') + ' 自带的同名脚本（磁盘优先）');
      }
      const sub = document.createElement('div');
      sub.className = 'ml-sub';
      sub.textContent = bits.filter(Boolean).join('　·　');
      tdName.appendChild(sub);
      if (it.ownerNote) {
        const warn = document.createElement('div');
        warn.className = 'ml-problem';
        warn.textContent = it.ownerNote;
        tdName.appendChild(warn);
      }
      tr.appendChild(tdName);

      const tdDate = document.createElement('td');
      tdDate.className = 'ml-date';
      tdDate.textContent = luaDateText(it.modTime);
      tr.appendChild(tdDate);

      const tdOwner = document.createElement('td');
      tdOwner.className = 'ml-author';
      const badge = document.createElement('span');
      badge.className = 'ml-badge ' + (it.owner ? 'ml-badge-off' : 'ml-badge-on');
      badge.textContent = it.owner ? ('mod ' + it.owner) : '手工';
      tdOwner.appendChild(badge);
      if (it.readOnly) {
        const note = document.createElement('div');
        note.className = 'ml-sub';
        note.textContent = '只读（要改请卸载那个 mod）';
        tdOwner.appendChild(note);
      }
      tr.appendChild(tdOwner);

      tr.addEventListener('click', () => luaOpen(it.name));
      tbody.appendChild(tr);
    }
    $('luaEmpty').hidden = luaRules.items.length > 0;
  }

  async function luaLoad(quiet) {
    if (luaRules.busy) return;
    luaSetBusy(true);
    if (!quiet) luaSetHint('正在读取脚本目录…');
    try {
      const r = await api.call('mods.scripts');
      luaRules.items = r.items || [];
      luaRules.dir = r.dir || '';
      luaRules.moduleDir = r.moduleDir || '';
      luaRenderRows();
      if (!quiet) {
        const notes = ['脚本目录：' + (r.dir || '未知')];
        if (r.note) notes.push(r.note);
        if (r.restartHint) notes.push(r.restartHint);
        luaSetHint(notes.join('　|　'));
      }
    } catch (e) {
      luaRules.items = [];
      luaRenderRows();
      luaSetHint('读取脚本目录失败：' + e.message, true);
    } finally {
      luaSetBusy(false);
    }
  }

  function luaCloseEditor() {
    luaRules.editing = '';
    luaRules.sha = '';
    luaRules.readonly = false;
    $('luaEditor').hidden = true;
    $('luaBody').value = '';
    luaRenderRows();
  }

  function luaShowEditor(name, body, opts) {
    const o = opts || {};
    luaRules.editing = name || '';
    luaRules.sha = o.sha || '';
    luaRules.readonly = !!o.readonly;
    $('luaEditName').textContent = name || '（新脚本）';
    $('luaEditNote').textContent = luaRules.readonly
      ? '由 mod 安装：这一页只读，要改请在 mod 列表里卸载它'
      : (luaRules.sha ? '' : '保存时会新建这个文件');
    $('luaBody').value = body || '';
    $('btnLuaSave').disabled = luaRules.readonly;
    $('btnLuaDelete').disabled = luaRules.readonly || !luaRules.sha;
    $('luaEditor').hidden = false;
    $('luaBody').focus();
    luaRenderRows();
  }

  async function luaOpen(name) {
    if (luaRules.busy) return;
    luaSetBusy(true);
    try {
      const r = await api.call('mods.scriptRead', { name });
      const meta = luaRules.items.find((x) => x.name === name) || {};
      luaShowEditor(r.name || name, r.body || '', {
        sha: r.sha256 || '', readonly: !!meta.readOnly,
      });
      luaSetHint('已打开 ' + name + '。改完点「保存」；生效要重启服务端（不需要重新编译）。');
    } catch (e) {
      luaSetHint('打开失败：' + e.message, true);
    } finally {
      luaSetBusy(false);
    }
  }

  // 新建时的模板：**必定成功、不依赖任何内容模板**的两件事（金币 + 一封无附件邮件）。
  // 发装备要过奖励目录，模板号抄错会把"脚本有没有生效"和"模板号对不对"搅在一起，
  // 所以模板里刻意不写装备 —— 与 examples/giveaway-random-equipment 同一口径。
  const LUA_TEMPLATE = [
    '-- 新规则脚本：服务端启动时加载（改完重启服务端生效，不需要重新编译）。',
    '-- 事件：character_create / level_up / quest_complete',
    '-- 可用：grant_item(id, count)（id 0 = 角色金币）',
    '--       send_mail(标题, 正文[, 附件])  附件 = { {id = 模板, count = 数量}, ... }',
    '--       grant_cera(数量)',
    '-- 装备请走 send_mail 附件（grant_item 是背包堆叠路径，装备需要实例化）。',
    '',
    'on("character_create", function(ctx)',
    '  -- 金币：id 0 是角色金币堆，不查目录，必定成功',
    '  grant_item(0, 1000000)',
    '  send_mail("新角色礼包", "这条规则来自服务端 mods 里的脚本。")',
    'end)',
    '',
  ].join('\n');

  function luaNew() {
    let nameBox = null;
    showModal({
      title: '新建规则脚本',
      body: '文件名必须以 .lua 结尾、不能带目录 —— 服务端是按平铺 *.lua 加载脚本的。\n' +
        '例：newchar-gift.lua',
      slot: (slot) => {
        const label = document.createElement('label');
        label.className = 'chk-inline';
        nameBox = document.createElement('input');
        nameBox.type = 'text';
        nameBox.placeholder = 'newchar-gift.lua';
        nameBox.style.minWidth = '260px';
        label.appendChild(nameBox);
        slot.appendChild(label);
      },
      actions: [
        { text: '取消' },
        {
          text: '开始写',
          style: 'btn-primary',
          fn: () => {
            const name = (nameBox && nameBox.value || '').trim();
            if (!name) { luaSetHint('没写文件名，已取消新建。', true); return; }
            if (luaRules.items.some((x) => x.name.toLowerCase() === name.toLowerCase())) {
              luaSetHint(name + ' 已经存在：直接点列表里那一行打开它。', true);
              return;
            }
            luaShowEditor(name, LUA_TEMPLATE, { sha: '', readonly: false });
            luaSetHint('正在写新脚本 ' + name + '：改完点「保存」才会落盘。');
          },
        },
      ],
    });
  }

  async function luaSave() {
    if (luaRules.busy || luaRules.readonly) return;
    const name = luaRules.editing;
    if (!name) { luaSetHint('先打开或新建一个脚本。', true); return; }
    luaSetBusy(true);
    try {
      const r = await api.call('mods.scriptSave', {
        name, body: $('luaBody').value, sha256: luaRules.sha,
      });
      const saved = r.name || name;
      await luaLoad(true);
      // 重新打开一次：拿回新的哈希，否则第二次保存会被"已被别处改动"挡住。
      const again = await api.call('mods.scriptRead', { name: saved });
      luaShowEditor(again.name || saved, again.body || '', {
        sha: again.sha256 || '', readonly: false,
      });
      luaSetHint((r.created ? '已新建 ' : '已保存 ') + saved +
        '：重启服务端后生效（不需要重新编译）。');
      toast((r.created ? '已新建 ' : '已保存 ') + saved);
    } catch (e) {
      luaSetHint('保存失败：' + e.message, true);
    } finally {
      luaSetBusy(false);
    }
  }

  function luaDelete() {
    const name = luaRules.editing;
    if (!name) return;
    showModal({
      title: '删除规则脚本',
      body: '将从服务端脚本目录删掉：\n\n' + name +
        '\n\n不可撤销。删掉后这条规则不再生效（重启服务端之后）；' +
        '如果它是某个 mod 装的，这里本来就不让删 —— 请去 mod 列表里卸载那个 mod。',
      actions: [
        { text: '取消' },
        { text: '确认删除', style: 'btn-red', fn: () => luaRunDelete(name) },
      ],
    });
  }

  async function luaRunDelete(name) {
    luaSetBusy(true);
    try {
      await api.call('mods.scriptDelete', { name });
      luaCloseEditor();
      await luaLoad(true);
      luaSetHint('已删除 ' + name + '：重启服务端后生效。');
      toast('已删除 ' + name);
    } catch (e) {
      luaSetHint('删除失败：' + e.message, true);
    } finally {
      luaSetBusy(false);
    }
  }

  async function luaImport() {
    if (luaRules.busy) return;
    luaSetBusy(true);
    luaSetHint('请选择要导入的 .lua 脚本…');
    try {
      const r = await api.call('mods.scriptImport');
      if (r && r.cancelled) { luaSetHint('已取消导入。'); return; }
      await luaLoad(true);
      luaSetHint('已导入 ' + (r && r.name ? r.name : '脚本') +
        '：重启服务端后生效（不需要重新编译）。');
      toast('已导入 ' + (r && r.name ? r.name : '脚本'));
    } catch (e) {
      luaSetHint('导入失败：' + e.message, true);
    } finally {
      luaSetBusy(false);
    }
  }

  // 打开脚本目录：走**专用** RPC，不拿列表里的路径去调通用的「打开指定目录」。
  //
  // 两条理由（2026-10-06 现场：这颗按钮点了无事发生）：
  //   · 脚本目录在"还没装过带脚本的 mod、也还没在这一页存过脚本"时并不存在 ——
  //     后端那条通用 RPC 会以"目录不存在"拒绝；专用 RPC 会先把它建出来再开；
  //   · 这里用**会报错**的调用而不是安静调用：出问题就写在提示行上，不留"点了没反应"。
  async function luaOpenDir() {
    if (luaRules.busy) return;
    luaSetBusy(true);
    try {
      const r = await api.call('mods.scriptOpenDir');
      const dir = (r && r.dir) || luaRules.dir || '';
      luaSetHint('已打开脚本目录：' + (dir || '（路径未解析出来）') +
        '　把一份 .lua 放进去，重启服务端后生效（不需要重新编译）。');
    } catch (e) {
      luaSetHint('打开脚本目录失败：' + e.message, true);
    } finally {
      luaSetBusy(false);
    }
  }

  $('btnLuaNew').addEventListener('click', () => luaNew());
  $('btnLuaImport').addEventListener('click', () => luaImport());
  $('btnLuaReload').addEventListener('click', () => luaLoad());
  $('btnLuaSave').addEventListener('click', () => luaSave());
  $('btnLuaDelete').addEventListener('click', () => luaDelete());
  $('btnLuaClose').addEventListener('click', () => luaCloseEditor());
  $('btnLuaOpenDir').addEventListener('click', () => luaOpenDir());

  /* ---------- 体检 ---------- */
  const DOT_CLASS = { ok: 'dot-ok', warn: 'dot-warn', error: 'dot-err', info: 'dot-idle' };

  let lastCheck = null;      // 最近一次体检结果
  let showAllChecks = false; // 明细列表是否展开全部（默认只看问题项）

  function setRow(dotId, valId, item, fallback) {
    const dot = $(dotId), val = $(valId);
    if (!item) {
      dot.className = 'dot dot-idle';
      val.textContent = fallback;
      return;
    }
    dot.className = 'dot ' + (DOT_CLASS[item.level] || 'dot-idle');
    val.textContent = item.value || fallback;
  }

  // 状态卡片前三行只表达"运行 / 未运行 / 被占用"，端口号在"启动端口"行单独列出
  function simplifyRunItem(it) {
    if (!it) return null;
    if (it.level === 'info') return { level: it.level, value: '未运行' };
    return it;
  }

  function byId(items, id) {
    return (items || []).find((x) => x.id === id);
  }

  // 问题行的内联操作入口：让玩家不必滚动找按钮——问题旁边就是解决办法。
  function actionFor(item) {
    if (!item) return null;
    if (item.id === 'client.dir' && item.level !== 'ok') {
      return { text: '选择 DFO.exe…', run: () => pickClientDir() };
    }
    if (item.id === 'storage.config') {
      if (storeInfo.state === 'no-init') return { text: '开始初始化', run: () => initStore(false) };
      if (storeInfo.state === 'conflict') return { text: '修复并初始化', run: () => initStore(true) };
      if (storeInfo.state === 'stale') return { text: '清理残留并初始化', run: () => initStore(false) };
    }
    // 存档相关的两个内联出口（storage.pgpassword「重置密码」、storage.legacy_pg「把旧存档搬过来」）
    // 已于 2026-10-06 随业主决策「去掉存档 / 彻底移除 pgsql 支持」一起删除：后端 internal/check
    // 只发 storage.route 与 storage.config，这两项永远不出现；它们要的
    // storage.resetPgPassword / storage.pgInspect / storage.pgApply 后端也都不存在。
    // 档位与服务端对不上（新服务端只认 SQLite、旧服务端只认 PostgreSQL）：一键切过去。
    // 只在体检真判定"对不上"（升成 warn）时给按钮，平时不打扰。
    if (item.id === 'storage.route' && item.level === 'warn') {
      return { text: '切到服务端认的档', run: () => switchStorageRoute() };
    }
    if (item.id === 'server.probe' && item.level !== 'ok') {
      return { text: '一键修复', run: () => repairProbe() };
    }
    if (item.id === 'env.paths' && item.level !== 'ok') {
      return { text: '修复路径', run: () => fixPaths() };
    }
    // 端口被"非本项目进程"占用时，给一个一键释放（确认后结束那个进程）。
    // 只针对游戏网关端口：存储已切到 SQLite，不再有数据库端口。
    if (item.id === 'ports.gateway') {
      if (item.level === 'warn') {
        const m = /^(\d+)/.exec(item.value || '');
        return { text: '释放端口', run: () => freePort(m ? parseInt(m[1], 10) : 0, item.value) };
      }
    }
    if (item.id === 'compat.configs' && item.level === 'error') {
      return { text: '自动处理', run: () => fixCompat() };
    }
    if (item.id === 'server.build' && item.level === 'warn') {
      return { text: '强制编译服务端', run: () => rebuildServer() };
    }
    return null;
  }

  // 「强制编译服务端」＝**强制**编译本地服务端为 exe（服务端程序 bin/wireprobe-pvf.exe +
  // 编排 CLI bin/dfolauncher.exe），编好后立即把 server_binary 切过去。
  //
  // 业主 2026-10-06 原话：「编译按钮是无论如何都触发一次编译」——这个按钮**不做"能不能编"的
  // 自我评估**，也不会改用发布清单的预编译程序：后端直接走 cmd/launcher/syncbuild.go 的
  // forceCompileServer，编译环境未备齐时按发布清单取回，随后编译；编不出来会明确报错
  // （原因是可操作的中文），盘上原程序不受影响。三个入口（更新页行末、开发者页「服务端程序」、
  // 体检项 server.build）都调这一个函数。
  //
  // 业主 2026-10-06 追加（原话：「编译组件下载进度不要遮罩，当道这俩框中间」）：这里**不再等一个
  // 模态**，也不再假定"点了就马上编译"——后端把这件事拆成两段：
  //   · 阶段①（取/解压编译环境）在后台跑：只更新卡片与日志面板之间那条 #bgTask 横幅与运行日志，
  //     玩家可以照常点「开始游戏」，下载继续；
  //   · 阶段②（编译 + 切换）只在环境空闲时跑：会话在跑就排队，停止后（或下次启动前）自动接上。
  // 进度由 server.rebuild.phase / buildenv.progress / server.rebuild.queued / server.rebuild.done
  // 四个事件驱动（见下面「后台编译进度横幅」那一节），按钮不因为任何事件被禁用。
  async function rebuildServer() {
    try {
      const r = await api.call('server.rebuild');
      if (r && r.started === false) {
        // 重复点击（已在下载）或已排队：不是失败，如实说明，别让玩家以为又下了一遍。
        toast((r && r.detail) || '已有强制编译任务在进行中');
        return;
      }
      toast('已在后台准备编译环境（不占界面，可以照常开始游戏）…');
    } catch (e) {
      toast('强制编译服务端失败：' + e.message);
    }
  }

  // 从客户端三件套（DFO.exe + sk.dat + Script.pvf）重新解出内层 PVF。
  // 约 760MB，需要几十秒；旧件会被轮换成 .stale-<时间戳>，不会直接删。
  async function regenerateInnerPVF() {
    try {
      toast('正在准备游戏资源…（约 760MB，需要几十秒，请稍候）');
      await api.call('pvf.regenerate');
    } catch (e) {
      showModal({
        title: '没能开始准备游戏资源',
        body: '启动时就出错了：\n\n' + e.message + '\n\n可以再试一次。',
        actions: [{ text: '稍后再说' }, { text: '再试一次', style: 'btn-amber', fn: () => regenerateInnerPVF() }],
      });
    }
  }

  async function fixCompat() {    try {
      const r = await api.call('config.fixCompat');
      const n = (r && r.moved && r.moved.length) || 0;
      toast(n > 0 ? '已移出 ' + n + ' 个不兼容配置（可逆）' : '没有需要处理的配置');
      await runCheck(false, true);
    } catch (e) {
      toast('处理失败：' + e.message);
    }
  }

  // 释放被其他程序占用的端口（确认后结束那个进程；本项目自身的服务会被拒绝）
  async function freePort(port, label) {
    if (!port) {
      toast('没能确定端口号，请手动处理');
      return;
    }
    showModal({
      title: '释放端口 ' + port,
      body: '将结束占用端口 ' + port + ' 的进程（' + (label || '未知占用者') +
        '）。只影响这一个进程，确认继续吗？',
      actions: [
        { text: '取消' },
        {
          text: '结束并释放', style: 'btn-primary', fn: async () => {
            try {
              const r = await api.call('ports.free', { port: port });
              toast(r && r.freed ? '已释放端口 ' + port : ((r && r.message) || '已处理'));
              await runCheck(false, true);
            } catch (e) {
              toast('释放失败：' + e.message);
            }
          },
        },
      ],
    });
  }

  // 修复"整合包搬动后失效的配置路径"（只改路径字段，不碰存档目录）
  async function fixPaths() {
    try {
      const r = await api.call('env.fixPaths');
      const n = (r && r.changed && r.changed.length) || 0;
      toast(n > 0 ? '已修复 ' + n + ' 处路径' : '无需修复');
      await runCheck(false, true);
    } catch (e) {
      toast('修复失败：' + e.message);
    }
  }

  // 数据库账号密码重置（resetPgPassword）已于 2026-10-06 随「彻底移除 pgsql 支持」删掉：
  // 后端不再提供 storage.resetPgPassword，体检项 storage.pgpassword 也不再产生，
  // 日志里没有 action=resetPgPassword 的调用方，整条链路只剩空壳。

  // 从更新源定点补取缺失的 probe.exe（发布方把该文件纳入仓库后即可用）
  async function repairProbe() {
    try {
      toast('正在从更新源补取 probe.exe…');
      const r = await api.call('probe.repair');
      // 文件已存在时后端直接同步返回 already；否则 started + probe.repair.done 事件回报
      const res = (r && r.started) ? await onceEvent('probe.repair.done', 320000) : r;
      toast(res && res.already ? '运行组件本来就是好的，无需修复' : '运行组件已补齐');
      await runCheck(false, true);
    } catch (e) {
      toast('补取失败：' + e.message);
    }
  }

  function renderCheckList() {
    const list = $('checkList');
    const toggle = $('btnToggleList');
    list.innerHTML = '';
    if (!lastCheck) {
      list.hidden = true;
      toggle.hidden = true;
      return;
    }
    const items = lastCheck.items || [];
    const problems = items.filter((it) =>
      it.level === 'warn' || it.level === 'error' || actionFor(it));
    const shown = showAllChecks ? items : problems;

    toggle.hidden = items.length === 0;
    toggle.textContent = showAllChecks
      ? '只看问题'
      : '查看全部（' + items.length + ' 项）';

    if (shown.length === 0) {
      list.hidden = true;
      return;
    }
    list.hidden = false;

    for (const it of shown) {
      const row = document.createElement('div');
      row.className = 'check-item' + (it.detail ? ' has-detail' : '');

      const dot = document.createElement('span');
      dot.className = 'ci-dot ' + (it.level || 'info');

      const name = document.createElement('span');
      name.className = 'ci-name';
      name.textContent = it.name;

      const val = document.createElement('span');
      val.className = 'ci-value';
      val.textContent = it.value;

      row.append(dot, name, val);

      const act = actionFor(it);
      if (act) {
        const btn = document.createElement('button');
        btn.className = 'btn btn-mini ci-action';
        btn.textContent = act.text;
        btn.addEventListener('click', (e) => {
          e.stopPropagation();
          act.run();
        });
        row.appendChild(btn);
      }

      if (it.detail) {
        const det = document.createElement('div');
        det.className = 'ci-detail';
        det.textContent = it.detail;
        row.appendChild(det);
        row.addEventListener('click', () => row.classList.toggle('open'));
      }
      list.appendChild(row);
    }
  }

  /* ---------- 状态区折叠 ---------- */
  // 体检全绿时把五行状态收成一行结论（首页正中间留给「开始游戏」那一条），
  // 出现 warn / error 时自动展开。玩家手动点过之后以手动为准，但一次"变成不绿"的体检
  // 会夺回控制权强制展开——出问题还收着，等于把故障藏起来。
  // statusFold 的声明在本节上方的日志折叠那一节里（TDZ 所迫，见那里的注释）。
  function statusFolded() {
    return statusFold.user === null ? statusFold.auto : statusFold.user;
  }

  function statusApplyFold() {
    // 日志面板展开时强制收起状态区：两块都要占首页左侧那一条，同时展开互相挤。
    // 做成叠在 statusFolded() 之上的硬条件、而不是去改 statusFold 本身，
    // 这样日志收回去之后，玩家原先的手动选择仍然有效。
    const folded = statusFolded() || !logFolded();
    const detail = $('statusDetail');
    // 用 class 而不是 hidden：折叠要有 .18s 的高度过渡（与 #logpanel 折叠 width 同一手感）。
    // 但 0fr 只是把内容裁没、元素还在，Tab 仍能跳进去，所以补一个 inert 断掉它。
    //
    // 文档在后台时内核会挂起 CSS 过渡，动画就永远停在起始值——实测隐藏页里把 folded 去掉后
    // grid-template-rows 仍算作 0px、整块高度 0（内容 scrollHeight 明明是 532）。
    // 所以不可见时直接关掉过渡落到终态，别让玩家回到前台看到一块空白。
    const animate = document.visibilityState === 'visible';
    if (!animate) detail.style.transition = 'none';
    detail.classList.toggle('folded', folded);
    detail.inert = folded;
    if (!animate) {
      void detail.offsetHeight;   // 强制一次布局，让上面的 transition:none 真正生效
      detail.style.transition = '';
    }
    $('statusSummary').hidden = !folded;
    const btn = $('btnStatusFold');
    btn.textContent = folded ? '\u25B6' : '\u25BC';
    btn.title = folded ? '展开环境详情' : '折叠环境详情';
  }

  function statusToggleFold() {
    // 必须按"当前实际显示态"判定，而不是 statusFolded()：后者不含日志那条硬条件。
    // 用 statusFolded() 的话会出现两种坏结果——点 ▶ 反而折得更紧，或者按钮点了没反应。
    const shownFolded = statusFolded() || !logFolded();
    if (shownFolded) {
      statusFold.user = false;               // 想展开
      if (!logFolded()) logFold.user = true; // 日志开着是硬条件，先把它收回，否则 ▶ 是个死按钮
    } else {
      statusFold.user = true;                // 当前展开 → 收起
    }
    logApplyFold();
    statusApplyFold();
  }

  $('btnStatusFold').addEventListener('click', statusToggleFold);
  $('btnStatusExpand').addEventListener('click', statusToggleFold);

  function applyStatusFromCheck(res) {
    const items = res.items || [];
    const gw = byId(items, 'ports.gateway');
    const cliDir = byId(items, 'client.dir');
    const cliFiles = byId(items, 'client.files');

    if (gamePhase === 'idle') {
      setRow('dotServer', 'valServer', simplifyRunItem(gw), '未运行');
    }


    // 客户端：目录 + 文件校验合并展示
    if (cliDir) {
      const dot = $('dotClient');
      const val = $('valClient');
      let level = cliDir.level;
      let text = cliDir.value;
      if (cliFiles) {
        text += ' · ' + cliFiles.value;
        if (cliFiles.level === 'warn' || cliFiles.level === 'error') level = cliFiles.level;
      }
      dot.className = 'dot ' + (DOT_CLASS[level] || 'dot-idle');
      val.textContent = text;
    } else {
      setRow('dotClient', 'valClient', null, '未配置');
    }

    // 端口一行：只报游戏网关端口（存储切到 SQLite 后没有数据库端口了）
    const word = (it) => (!it ? '未知' : it.level === 'ok' ? '运行中' : it.level === 'warn' ? '被占用' : '空闲');
    const dotPorts = $('dotPorts');
    dotPorts.className = 'dot ' + (gw && gw.level === 'warn' ? 'dot-warn' : gw && gw.level === 'ok' ? 'dot-ok' : 'dot-idle');
    $('valPorts').textContent = '7001 ' + word(gw);

    // 存档（启动环境）一行：玩家 2026-10-05 决策「移除 pgsql 支持」—— 界面只认 SQLite 档，
    // 所以这一行默认显示「SQLite（单机存档）」；万一是旧的 PG 档，则如实显示它的描述，
    // 让玩家一眼看出存档在哪、并知道该去「设置」页切回 SQLite（见 internal/check 的 storage.route）。
    const routeItem = byId(items, 'storage.route');
    if (routeItem) {
      setRow('dotStorage', 'valStorage', routeItem, storageRouteDefaultText());
    } else if ($('valStorage')) {
      $('valStorage').textContent = storageRouteDefaultText();
    }

    // 标题栏胶囊
    const pillDot = $('pill').querySelector('.dot');
    const pillText = $('pillText');
    if (res.error > 0) {
      pillDot.className = 'dot dot-err';
      pillText.textContent = '环境异常（' + res.error + ' 项）';
    } else if (res.warn > 0) {
      pillDot.className = 'dot dot-warn';
      pillText.textContent = '环境有警告（' + res.warn + ' 项）';
    } else {
      pillDot.className = 'dot dot-ok';
      pillText.textContent = '环境就绪';
    }

    // 折叠判定与收起后的那行结论：与上面的胶囊同一口径（error / warn 都算"不绿"）。
    // 全绿才收起；一旦不绿就强制展开，并交还给自动判定（否则下一次体检又会把它收回去）。
    const notGreen = res.error > 0 || res.warn > 0;
    statusFold.auto = !notGreen;
    if (notGreen) statusFold.user = null;
    $('sumDot').className = pillDot.className;
    $('sumText').textContent = pillText.textContent
      + ' · 服务端 ' + $('valServer').textContent
      + ' · 客户端 ' + (cliFiles ? cliFiles.value : (cliDir ? '未校验' : '未配置'));
    statusApplyFold();
    syncHeroChips();
  }

  // Hero 状态徽章行（方案A）：与「环境体检」卡同一事实源，只做镜像同步 ——
  // 把状态卡那一行的圆点颜色与文字抄一份到 Hero 上，避免双写状态逻辑。
  // 圆点用 className 整体拷贝（dot-ok / dot-warn / dot-err / dot-idle 都是单类驱动）。
  function syncHeroChips() {
    const map = [
      ['dotServer', 'heroDotServer', 'valServer', 'heroValServer'],
      ['dotClient', 'heroDotClient', 'valClient', 'heroValClient'],
      ['dotPorts', 'heroDotPorts', 'valPorts', 'heroValPorts'],
      ['dotStorage', 'heroDotStorage', 'valStorage', 'heroValStorage'],
    ];
    for (const [srcDot, dstDot, srcVal, dstVal] of map) {
      const s = $(srcDot), d = $(dstDot), v = $(srcVal), w = $(dstVal);
      if (!s || !d || !v || !w) continue;
      d.className = s.className;
      w.textContent = v.textContent;
    }
  }

  let checking = false;
  // quiet=true 用于界面自动刷新：不往日志面板写体检明细（否则关键事件会被刷屏挤走）
  async function runCheck(deep, quiet) {
    if (checking) return;
    checking = true;
    const btnCheck = $('btnCheck');
    const btnDeep = $('btnDeepCheck');
    btnCheck.disabled = true;
    btnDeep.disabled = true;
    try {
      const res = await api.call('check.run', { deep: !!deep, quiet: !!quiet });
      lastCheck = res;
      showAllChecks = false;
      await refreshConfig();
      renderCheckList();
      applyStatusFromCheck(res);
      renderGuide(res);
      tourReflow(); // 体检重绘了明细/引导卡片，正在跑的新手指引要重新对准目标元素
    } catch (e) {
      appendLog({ level: 'error', text: '体检失败：' + e.message });
    } finally {
      checking = false;
      btnCheck.disabled = false;
      btnDeep.disabled = false;
    }
  }

  $('btnCheck').addEventListener('click', () => runCheck(false));
  $('btnDeepCheck').addEventListener('click', () => runCheck(true));
  // 原 #btnRefresh（重新体检）已按需求删除；体检入口保留在「立即体检」与每次 game.phase 变化后的自动复检。
  $('btnToggleList').addEventListener('click', () => {
    showAllChecks = !showAllChecks;
    renderCheckList();
  });

  /* ---------- 配置与存储初始化（M2） ---------- */
  let storeInfo = { state: 'unknown', clientDir: '' };

  function storeStateText(s) {
    return {
      'ready': '已初始化',
      'no-init': '未初始化',
      'conflict': '配置冲突（可一键修复）',
      'orphan-db': '数据目录孤立（需人工处理）',
      'stale': '上次初始化未完成（可清理重试）',
    }[s] || '未知';
  }

  async function refreshConfig() {
    try {
      const c = await api.call('config.get');
      storeInfo.state = c.storeState || 'unknown';
      storeInfo.clientDir = c.clientDir || '';
      storeInfo.repoRoot = c.repoRoot || '';
      setRowVal('setClientDir', c.clientDir || '未配置');
      $('setStoreState').textContent = storeStateText(c.storeState);
      // 分支被改写时后端会留一句提示（现场：设置里写成 master → 服务端仓库只有 main，
      // 于是拿一个必然 404 的地址去取清单）。这里原样显示，玩家一眼知道"实际在用哪个分支"。
      const branchNotice = c.updateBranchNotice || '';
      const upHint = $('updateHint');
      if (branchNotice && upHint) upHint.textContent = branchNotice;
      // 更新源：只读展示（源切换已按业主要求禁用，界面上没有可选的控件）。
      syncUpdateSourceRow(c.updateEndpoint || '', c.updateBranch || '');
      launcherEndpoint = c.launcherEndpoint || '';
      launcherBranch = c.launcherBranch || '';
      syncLauncherSourceRow(launcherEndpoint, launcherBranch);
      // 更新页的状态提示：写明"从哪个仓库更新启动器自身"，省得玩家以为两者是同一个源。
      if (upHint && !branchNotice && launcherEndpoint) {
        upHint.textContent = '跟随上游仓库更新（仅替换 server 目录，不动存档）· 启动器自身来源：' + launcherEndpoint;
      }
      gameMode = c.gameMode || 'auto';
      launchMode = c.launchMode || 'native';
      renderGameMode(c.gameModeLabel);
      $('devLaunchMode').textContent = c.launchModeLabel || launchModeText(launchMode);
      // 启动环境（存储）：后端给的是打码后的一句话描述（SQLite 路径 / PG 主机库名）。
      storageRoute = c.storageRoute || 'sqlite';
      storageRouteDetail = c.storageRouteDetail || '';
      renderStorageRoute(c.storageRouteLabel);
      // 界面档位：顶栏两颗图标亮着的那一颗读的是后端这份档位，界面自己不猜。
      uiVariant = c.uiVariant || 'simple';
      renderUiVariant();
      // 登录账号：清单与当前档位都由后端给（accountList 未必含当前账号，renderAccount 里补）。
      accountName = c.account || accountName;
      accountList = c.accounts || [];
      renderAccount();
      autoStopClient = c.autoStopClientExit !== false;
      $('devAutoStopClient').textContent = c.autoStopClientLabel || autoStopClientText(autoStopClient);
      const initBtn = $('btnInitStore');
      initBtn.disabled = !(c.storeState === 'no-init' || c.storeState === 'conflict' || c.storeState === 'stale');
      initBtn.textContent = c.storeState === 'conflict' ? '修复…'
        : c.storeState === 'stale' ? '清理残留并初始化…' : '初始化…';
      return c;
    } catch (e) {
      appendLog({ level: 'error', text: '读取配置失败：' + e.message });
      return null;
    }
  }

  /* ---------- 更新源：固定为主源（业主 2026-10-07） ----------

     业主原话：「更新源固定为服务端 https://gitgud.io/fuckworld/115、启动器
     https://gitgud.io/yh9/115us-dfolauncher，其他的源删除，默认为主源，**不支持源切换功能
     （禁用即可，只支持自定义编辑）**，不再支持源自动回退到备用源功能」。

     所以这里**没有任何**切换控件：两个源只做只读展示（值由后端 config.get 给出），
     要自定义就走「打开设置文件」按钮改 launcher.settings.json 的
     update.endpoint / selfupdate.endpoint（后端 UpdateSource / SelfUpdateSource 照读）。
     这样既不静默忽略玩家已有的设置，也不会让人以为界面上还能换源。 */

  function syncUpdateSourceRow(endpoint, branch) {
    setRowVal('setUpdateSource', endpoint ? (endpoint + ' · ' + branch) : '—');
  }

  function syncLauncherSourceRow(endpoint, branch) {
    setRowVal('setLauncherSource', endpoint ? (endpoint + ' · ' + branch) : '—');
  }

  function openSettingsFile() {
    callQuiet('shell.openSettings');
  }

  // 带控件的行里值列改成单行省略了（app.css 的 .row:has(.row-btn) .row-val），
  // 所以每次赋值都要把全文一起挂到 title 上 —— 否则被截掉的那半串 URL / 路径就再也看不到了。
  function setRowVal(id, text) {
    const el = $(id);
    if (!el) return;
    el.textContent = text;
    el.title = text;
  }

  let launcherEndpoint = '';
  let launcherBranch = '';

  /* ---------- 游戏模式（底部按钮 + 开发者页共用） ---------- */

  // 游戏模式默认「按角色」：启动器不注入 DFO_ODYSSEY_MODE，服务端按角色存档
  // （创建请求的 options[10]）决定投影；强制档等价于上游两个 .cmd 的统一投影。
  // 启动档位决定"开始游戏"走原生链路还是 probe.exe 链路。两者都在下次启动生效。
  //
  // 游戏模式现在**只有**开发者页那一行一个入口（业主 2026-10-06：「移除游戏模式」——
  // 首页底部条上那颗重复按钮与它的 ⟳ 一起删掉），所以底部按钮的文案更新也没有了。
  function gameModeText(mode) {
    if (mode === 'odyssey') return '强制奥德赛';
    if (mode === 'scenario') return '强制剧情';
    return '按角色（自动）';
  }

  // label 传后端返回的完整文案（有就用它）。开发者页那一行是唯一的显示处。
  function renderGameMode(label) {
    $('devGameMode').textContent = label || gameModeText(gameMode);
  }

  function launchModeText(mode) {
    return mode === 'debug' ? '调试模式（probe 链路）' : '原生启动';
  }

  function pickGameMode() {
    showModal({
      title: '游戏模式',
      body: '按角色（默认）：启动器不干预服务端，每个角色按自己创建时选的模式进入（剧情 / 奥德赛）。\n' +
        '强制剧情 / 强制奥德赛：把所有角色统一投影成指定模式，等价于上游的 启动游戏.cmd 与 启动游戏-奥德赛.cmd。\n\n' +
        '改动在下次「开始游戏」生效；正在运行请先「停止游戏」。\n\n当前：' + gameModeText(gameMode),
      actions: [
        { text: '取消' },
        { text: '按角色', fn: () => setGameMode('auto') },
        { text: '强制剧情', fn: () => setGameMode('scenario') },
        { text: '强制奥德赛', fn: () => setGameMode('odyssey') },
      ],
    });
  }

  async function setGameMode(mode) {
    try {
      const r = await api.call('config.setGameMode', { mode: mode });
      gameMode = (r && r.mode) || mode;
      renderGameMode(r && r.label);
      toast('游戏模式已设为' + gameModeText(gameMode) + '：下次「开始游戏」生效');
    } catch (e) {
      toast('切换失败：' + e.message);
    }
  }

  function pickLaunchMode() {
    showModal({
      title: '启动档位（开发者选项）',
      body: '原生启动：只起服务端，再把启动参数直接交给客户端（默认，不依赖 probe.exe）。\n' +
        '调试模式：走 probe.exe 链路，安装回环网络隔离并按断点记录协议要点，供排查协议问题；' +
        '部分机器上 probe 会静默失败，导致客户端起不来。\n\n' +
        '改动在下次「开始游戏」生效。\n\n当前：' + launchModeText(launchMode),
      actions: [
        { text: '取消' },
        { text: '原生启动', fn: () => setLaunchMode('native') },
        { text: '调试模式', fn: () => setLaunchMode('debug') },
      ],
    });
  }

  async function setLaunchMode(mode) {
    try {
      const r = await api.call('config.setLaunchMode', { mode: mode });
      launchMode = (r && r.mode) || mode;
      $('devLaunchMode').textContent = (r && r.label) || launchModeText(launchMode);
      toast('启动档位已设为' + launchModeText(launchMode) + '：下次「开始游戏」生效');
    } catch (e) {
      toast('切换失败：' + e.message);
    }
  }

  /* ---------- 登录账号（开发账号名）：选择与新建（第四十四批从简洁版搬过来） ----------

     分工（业主决策「名字交给服务端建」）：启动器只存这一个名字，**不**建档、**不**读数据库。
     名字第一次被登录时由服务端按名字建出存档行，所以"新建账号"与"选旧账号"是同一条 RPC，
     区别只在名字来路：旧名字来自 GM 工具报上来的清单（见 gm.js 连接概览时的 account.remember），
     新名字由业主在这里打。

     判据也只有一份：合法字符集与长度写在后端 config.ValidateAccount 里，界面不复制正则，
     被打回时直接把后端的中文理由念出来（复制一份判据就会出现"界面放行、启动失败"）。

     这一版有两个显示位置：首页 Hero 那一格是唯一的可点入口，「环境详情」里的「当前账号」是
     只读镜像 —— renderAccount 一次把两处都写掉，只读那处不留任何自己的默认名。
  */

  const ACCOUNT_NEW = '__new__'; // 下拉末项的哨兵值：选中它 = 打开新建对话框，不是账号名

  function renderAccount() {
    const sel = $('selAccount');
    const names = (accountList && accountList.length ? accountList : [accountName]);
    sel.replaceChildren();
    for (const name of names) sel.add(new Option(name, name));
    sel.add(new Option('新建账号…', ACCOUNT_NEW));
    // 后端清单里未必有当前账号（比如设置文件被手改成服务端还没有的名字）：补进去，
    // 否则下拉一渲染就把业主正在用的档位显示成别的名字。
    if (!names.includes(accountName)) {
      sel.add(new Option(accountName, accountName));
    }
    sel.value = accountName;
    sel.title = '下次「开始游戏」用这个账号登录；服务端会在它第一次被登录时建档';
    const mirror = $('valAccount');
    if (mirror) mirror.textContent = accountName;
  }

  async function setAccount(name, isNew) {
    try {
      const r = await api.call('config.setAccount', { account: name });
      accountName = (r && r.account) || name;
      if (r && r.accounts) accountList = r.accounts;
      renderAccount();
      if (isNew) {
        toast('新账号「' + accountName + '」已记下：第一次「开始游戏」时由服务端建档，进去是一套空存档');
      } else {
        toast('登录账号已设为「' + accountName + '」：下次「开始游戏」生效');
      }
    } catch (e) {
      // 后端拒绝（名字不合法 / 写盘冲突）也要把下拉拉回真实档位，不能停在「新建账号…」上。
      renderAccount();
      toast('设置账号失败：' + e.message);
    }
  }

  function pickNewAccount(prefill, notice) {
    let box = null;
    const submit = () => {
      const name = (box && box.value || '').trim();
      if (!name) {
        pickNewAccount('', '没写账号名，已取消新建。');
        return;
      }
      // 回车绕过了动作按钮的 click 处理器，而收起弹窗写在那个处理器里：不自己收一次的话
      // 名字已经进了设置、对话框还杵在界面上。
      hideModal();
      setAccount(name, true);
    };
    showModal({
      title: '新建登录账号',
      body: (notice ? notice + '\n\n' : '') +
        '名字规则：1..32 位，只能用英文字母、数字、下划线与减号（不能有空格、中文或问号）。\n' +
        '启动器只记下这个名字：服务端在它第一次「开始游戏」时建档，进去是一套空存档（角色、背包都要重新攒）。\n' +
        '已有账号不用新建 —— 下拉里选它就行（列表由 GM 工具连上服务端后同步）。\n' +
        '角色名在所有账号之间是唯一的：新账号里建不出与别的账号同名的角色。',
      slot: (slotEl) => {
        box = document.createElement('input');
        box.type = 'text';
        box.value = prefill || '';
        box.placeholder = '例如 Tomeu-2';
        box.style.minWidth = '260px';
        // 回车 = 点「建好并选用」：业主 2026-10-06 之后这类输入框都按这个习惯走。
        box.addEventListener('keydown', (ev) => {
          if (ev.key === 'Enter') {
            ev.preventDefault();
            submit();
          }
        });
        slotEl.appendChild(box);
      },
      actions: [
        // 下拉此刻已经停在「新建账号…」这一项上，取消要把它拉回真实档位。
        { text: '取消', fn: () => renderAccount() },
        { text: '建好并选用', style: 'btn-primary', fn: submit },
      ],
    });
  }

  $('selAccount').addEventListener('change', () => {
    const value = $('selAccount').value;
    if (value === ACCOUNT_NEW) {
      pickNewAccount('', '');
      return;
    }
    if (value && value !== accountName) setAccount(value, false);
  });

  /* ---------- 启动环境（存储）：只保留 SQLite（玩家 2026-10-05 决策「移除 pgsql 支持」） ----------

     口径（本次决定的落地方式）：
       · 界面**不再提供** PostgreSQL 这一档 —— 「开发者」页那一行整个下线，「设置」页只读显示
         当前档位 + 一个迁移出口；
       · 但活动档万一是旧的 PG 档（老包升级上来的），要能**单向切回** SQLite，否则玩家会卡在
         一个界面已不支持的档位上（后端 config.setStorageRoute 仍在，本次只动界面）；
       · 后端（internal/config/storageroute.go、internal/check、dfolauncher-cli --storage-route、
         服务端口令校验等）本次**不动**，避免把存档链路的开关一并拆掉。

     要不要彻底删掉 PG：这一版只做界面下线；后端收口是后续独立一步。 */
  const STORAGE_PG_ENABLED = false;

  // storageRouteText 只用来描述"当前是哪一档"；不再用作可选项列表。
  function storageRouteText(route) {
    return route === 'postgres' ? 'PostgreSQL（已下线）' : 'SQLite';
  }

  // storageRouteDefaultText 返回"这一行该显示什么"：SQLite 档给一句自解释的话，
  // 旧的 PG 档给后端打码后的具体描述（存档在哪个库），让玩家知道要切回来。
  function storageRouteDefaultText() {
    if (storageRoute === 'postgres') return storageRouteDetail || storageRouteText(storageRoute);
    return 'SQLite（单机存档）';
  }

  // 两处（「状态」页只读行 / 「设置」页的按钮行）显示同一份状态。
  function renderStorageRoute(label) {
    const detail = storageRouteDefaultText();
    const setRow = $('setStorageRoute');
    if (setRow) setRow.textContent = detail;
    const status = $('valStorage');
    if (status) status.textContent = label || detail;
    // 迁移出口：只有活动档还是 PG 档时才可点（切回 SQLite 是单向的）。
    const btn = $('btnSetStorageRoute');
    if (btn) btn.disabled = !(STORAGE_PG_ENABLED || storageRoute === 'postgres');
  }

  function pickStorageRoute() {
    // 已经是 SQLite：没有别的档可切，如实说明（按钮平时是禁用的，这里兜住键盘/脚本触发）。
    if (storageRoute !== 'postgres') {
      showModal({
        title: '启动环境（存储）',
        body: '本启动器只使用内置的 SQLite 存档（一个文件，由服务端首次连接时自己创建）：\n' +
          '不需要安装或初始化数据库，开箱即用。\n\n' +
          '当前：' + storageRouteDefaultText() + '\n' +
          '存档位置：server\\work\\dfo-lan\\runtime\\storage\\dfolan.sqlite3',
        actions: [{ text: '知道了' }],
      });
      return;
    }
    // 旧包升级上来的 PG 档：只提供"切回 SQLite"这一条路（不提供反向）。
    showModal({
      title: '启动环境（存储）',
      body: '本启动器已不再支持 PostgreSQL 这一档，当前活动档却还是 PostgreSQL：\n' +
        (storageRouteDetail || '') + '\n\n' +
        '切回 SQLite 只改 runtime\\storage 下的档位文件，**不会搬运数据**：\n' +
        'PostgreSQL 那一档里的角色仍在原来那个库里（要搬过来，用服务端的 dfo-tool sqliteconvert，' +
        '只支持 PostgreSQL → SQLite 这一个方向）。\n\n' +
        '切换立刻写盘，环境正在运行时请先「停止游戏」。',
      actions: [
        { text: '取消' },
        { text: '切回 SQLite', fn: () => setStorageRoute('sqlite') },
      ],
    });
  }

  // 迁移出口（只对旧 PG 档有意义。切档只写档位文件、不搬数据，见 pickStorageRoute）。
  async function setStorageRoute(route) {
    try {
      const r = await api.call('config.setStorageRoute', { route: route });
      storageRoute = (r && r.route) || route;
      storageRouteDetail = (r && r.description) || '';
      renderStorageRoute(r && r.label);
      const name = (r && r.label) || storageRouteText(storageRoute);
      toast(r && r.changed ? ('启动环境已切换为' + name) : ('启动环境已经是' + name + '，未改动文件'));
      // 档位会改变体检项（SQLite 档没有数据库端口、不做数据库账号校验）：静默重跑一次体检，
      // 让「状态」页那一行与体检明细立刻跟上（quiet：明细不刷进日志面板）。
      await runCheck(false, true);
    } catch (e) {
      toast('切换启动环境失败：' + e.message);
      // 失败时把界面拉回后端的真实状态，别让玩家看着一个假的档位。
      await refreshConfig();
    }
  }

  /* ---------- 界面档位（两套界面并存） ----------

     本启动器内置两棵界面树：简洁版（simple，本仓这条线的 ui/）与直观版（intuitive，
     合并进来的上游 ui/intuitive/）。切档只换入口页 —— 存档、账号、更新源、服务端一律不动。
     合法档位只有一份判据，在后端（config.setUiVariant 那一侧）：界面不复制它，否则会出现
     "界面放行、页面跳不过去"。
  */

  function uiVariantText(v) {
    return v === 'intuitive' ? '直观版' : '简洁版';
  }

  // 顶栏那两颗图标是"当前档"的指示灯：亮着的那颗就是这一页。点亮的这颗 = 重新加载本页
  // （业主口径「直观版自己重加载自己」），点另一颗才整页跳去那一棵树。
  function renderUiVariant() {
    const opts = [['btnUiSimple', 'simple'], ['btnUiIntuitive', 'intuitive']];
    for (const pair of opts) {
      const btn = $(pair[0]);
      if (!btn) continue;
      const on = pair[1] === uiVariant;
      btn.classList.toggle('active', on);
      btn.setAttribute('aria-pressed', on ? 'true' : 'false');
    }
  }

  function chooseUiVariant(variant) {
    if (variant === uiVariant) { location.reload(); return; }
    setUiVariant(variant);
  }

  async function setUiVariant(variant) {
    let r = null;
    try {
      r = await api.call('config.setUiVariant', { variant: variant });
    } catch (e) {
      toast('切换界面失败：' + e.message);
      // 写盘被拒（档位名不合法 / 配置冲突）：把顶栏那两颗拉回后端的真实档位，别停在假状态上。
      await refreshConfig();
      return;
    }
    uiVariant = (r && r.variant) || variant;
    renderUiVariant();
    toast('界面已切换为「' + uiVariantText(uiVariant) + '」');
    // 整页跳去后端算好的新入口地址。导航交给页面自己做：这条 RPC 正跑在 UI 线程上，
    // 此时让 Go 侧再排一次导航是互相等的形状（见 app.go SwitchUIVariant）。
    location.href = r.url;
  }

  // 关闭游戏后自动停服：默认开。开着时客户端一退出，服务端/数据库/缓存自动收干净，
  // 玩家不必记得点「停止游戏」；要长时间重进游戏或做联机/调试就关掉它。
  function autoStopClientText(on) {
    return on ? '自动停止服务端' : '保持服务端运行';
  }

  function pickAutoStopClient() {
    showModal({
      title: '关闭游戏后',
      body: '开启（默认）：检测到游戏客户端 DFO.exe 退出后，自动停止服务端与数据库/缓存——' +
        '不用再点一次「停止游戏」，端口与内存都会被释放。\n' +
        '关闭：退出游戏后服务端继续运行，适合反复重进游戏、联机或排查服务端问题（自行点「停止游戏」结束）。\n\n' +
        '改动在下次「开始游戏」生效；正在运行请先「停止游戏」。\n\n当前：' +
        autoStopClientText(autoStopClient),
      actions: [
        { text: '取消' },
        { text: '自动停止服务端', fn: () => setAutoStopClient(true) },
        { text: '保持服务端运行', fn: () => setAutoStopClient(false) },
      ],
    });
  }

  async function setAutoStopClient(on) {
    try {
      const r = await api.call('config.setAutoStopClientExit', { enabled: on });
      autoStopClient = (r && typeof r.enabled === 'boolean') ? r.enabled : on;
      $('devAutoStopClient').textContent = (r && r.label) || autoStopClientText(autoStopClient);
      toast('已设为「' + autoStopClientText(autoStopClient) + '」：下次「开始游戏」生效');
    } catch (e) {
      toast('切换失败：' + e.message);
    }
  }

  $('btnDevGameMode').addEventListener('click', pickGameMode);
  // 底部工具栏的「游戏模式 · xxx」按钮已删除（业主 2026-10-06「移除游戏模式」）：
  // 它与开发者页那一行是同一个弹窗，删掉后不再有第二处绑定。
  $('btnDevLaunchMode').addEventListener('click', pickLaunchMode);
  // 启动环境（存储）：只留在「设置」页 —— 界面已不再提供 PostgreSQL 档，
  // 这个按钮只是旧 PG 档的**单向**迁回出口（已是 SQLite 时禁用，点它只会说明现状）。
  $('btnSetStorageRoute').addEventListener('click', pickStorageRoute);
  // 界面档位：切的是"看哪一棵界面树"。点另一棵那颗整页跳过去，点当前这颗重新加载本页。
  $('btnUiSimple').addEventListener('click', () => chooseUiVariant('simple'));
  $('btnUiIntuitive').addEventListener('click', () => chooseUiVariant('intuitive'));
  $('btnDevAutoStopClient').addEventListener('click', pickAutoStopClient);
  // 手动重编入口：不依赖体检结论（配置匹配时体检页不会出现该按钮）
  $('btnDevRebuild').addEventListener('click', () => rebuildServer());
  // 手动重建内层 PVF：同样不依赖体检结论。自动路径只在更新检查点跑，
  // 玩家单独换了客户端、没走更新流程时，需要这个显式入口。
  $('btnDevRegenPVF').addEventListener('click', () => regenerateInnerPVF());

  /* ---------- 从源码编译服务端：整块已摘掉（业主决策 2026-10-06） ----------

     这一行（含 devBuildServerState 状态、btnDevBuildEnv / btnDevBuildServer 两个按钮、
     devBuildProgress 进度条与 devBuildServerHint 那段 97 MB / 425 MB 的说明）已经整块下线，
     app.js 这边相应的接线也一并删除：
       · buildServerRunning / buildServerMB() / setBuildServerState() / setBuildServerButtons()；
       · refreshBuildServerState()——含界面加载时那次 server.buildFromSource {action:'estimate'}；
       · runBuildServer()；
       · build.progress / build.done / build.failed 三个事件处理器；
       · btnDevBuildServer / btnDevBuildEnv 两个点击绑定。
     业主不要这条入口，界面上也不再需要那条 RPC 出口。
     注意：上面「服务端程序 / 强制编译服务端」那一行走的是 server.rebuild（后端实现为强制编译），保留。 */

  /* ---------- 「强制编译服务端」的后台进度横幅（业主 2026-10-06：下载改后台，不弹窗占着） ----------

     业主原话：「编译组件下载进度不要遮罩，当道这俩框中间」。后端把这件事拆成两段，界面上要能同时
     看见三件事，而且**一件都不能挡住玩家**：
       · 阶段①（取/解压编译环境：Go 工具链 + 依赖模块缓存及其分片 + 服务端源码）：后台下载 ——
         进度只写首页卡片与「运行日志」面板之间那条 #bgTask 横幅（非模态、跨页面可见），
         日志面板另有逐包 MB / 百分比；
       · 阶段①完成但游戏在跑：提示「编译环境已备齐；游戏正在运行，将在停止后自动开始编译」，
         这次请求会被记住，停止游戏后自动接上（绝不静默丢掉）；
       · 阶段②（编译 + 发布 + 切换 server_binary）：只在环境空闲时发生，同样只写这条横幅。
     刻意**不**用 setupMask（整屏遮罩）与 #setupProgress —— 那是"打开启动器时准备环境"的模态；
     点编译按钮时玩家不该被挡住：他随时可以「开始游戏」，下载在后台继续（按钮的禁用/启用只由
     readiness.state 决定，与这里的任何事件无关）。

     横幅的位置与几何（fixed，夹在卡片与日志面板之间）见 index.html 里 #bgTask 上方那段注释与
     app.css 的 .bgtask-banner；这里只负责文案与显隐。 */
  let bgBuild = { phase: '', detail: '', name: '', done: 0, total: 0 };

  function renderBgBuild() {
    const el = $('bgTask');
    if (!el) return;
    const phase = bgBuild.phase;
    if (!phase) {
      el.hidden = true;
      el.textContent = '';
      return;
    }
    let text = bgBuild.detail || '';
    if (phase === 'fetch' && bgBuild.total > 0) {
      const pct = Math.min(100, Math.floor((bgBuild.done / bgBuild.total) * 100));
      text = '正在准备编译环境：' + (bgBuild.name ? bgBuild.name + ' ' : '') + pct +
        '%（' + fmtSize(bgBuild.done) + ' / ' + fmtSize(bgBuild.total) + '）· 后台进行，可照常开始游戏';
    }
    el.hidden = false;
    el.textContent = text || '正在准备编译环境…（后台进行，可照常开始游戏）';
  }

  function setBgBuild(phase, detail) {
    bgBuild.phase = phase;
    bgBuild.detail = detail || '';
    renderBgBuild();
  }

  // 阶段①的逐包字节进度（后端按整包口径累计，分片不会让进度回跳）。
  // 只在"当前没有更靠后的阶段"时把横幅切回"下载中"：阶段②里那次复核用的 Ensure 理论上不下载，
  // 万一真下了，也不该把"正在编译"的文案改回"正在准备编译环境"。
  api.on('buildenv.progress', (p) => {
    if (!p) return;
    if (!bgBuild.phase || bgBuild.phase === 'fetch') bgBuild.phase = 'fetch';
    bgBuild.name = p.name || '';
    bgBuild.done = p.done || 0;
    bgBuild.total = p.total || 0;
    renderBgBuild();
  });

  // 阶段切换：build（编译中）/ activated（启用了一份已编好的候选程序）。
  api.on('server.rebuild.phase', (p) => {
    if (!p || !p.phase) return;
    if (p.phase === 'build') {
      const by = {
        button: '编译环境已备齐：',
        stop: '停止后自动编译：',
        start: '启动前完成排队的编译：',
      };
      setBgBuild('build', '正在编译本地服务端为 exe…（进度见运行日志）');
      toast((by[p.trigger] || '') + '正在编译服务端（首次可能几分钟，可停留在界面里）…');
      return;
    }
    if (p.phase === 'activated') {
      setBgBuild('activated', p.detail || '已启用本机编译好的服务端候选程序');
      toast(p.detail || '已启用本机编译好的服务端候选程序');
    }
  });

  // 阶段①完成、但游戏在跑：请求排队，停止后自动开始（不丢请求、也不催玩家马上停）。
  api.on('server.rebuild.queued', (p) => {
    const detail = (p && p.detail) || '编译环境已备齐；游戏正在运行，将在停止后自动开始编译';
    setBgBuild('queued', detail + '（无需重复点击）');
    toast(detail);
  });

  // 收尾（成功/失败）一律清掉横幅：结论由既有的 server.rebuild.done 监听弹 toast + 复检。
  api.on('server.rebuild.done', () => {
    bgBuild = { phase: '', detail: '', name: '', done: 0, total: 0 };
    renderBgBuild();
  });


  /* ---------- 存档搬运 / 存档备份还原：整块已摘掉（业主决策 2026-10-06） ----------

     这里原来有两段，都随"存档功能整体下线"一起删除，因为它们要的 RPC 后端一件都不剩：
       · 把旧版存档搬过来：storage.pgInspect（探测）+ storage.pgApply（真搬）
         + storage.pgmigrate.done 回调（搬迁实现 internal/pgmigrate 早已删除）；
       · 存档备份 / 还原：storage.syncInfo（读状态）+ storage.syncBackup / storage.syncRestore
         （点火）+ storage.sync.done 回到，以及开发者页那一行 #devStorageSync / #btnDevStorageSync
         （那一行在界面上会永远显示"不可用：未知方法"，已连 DOM 一并摘掉）。
     保留的只有下面「启动环境（存储）」的只读显示与单向切换 —— storage.route 体检项与
     config.setStorageRoute 后端仍在，不属于这次删除范围。 */

  // 「存档备份 / 还原」已于 2026-10-06 按业主决策删除（与存档页同一次）：它要的 RPC
  // storage.syncInfo / storage.syncBackup / storage.syncRestore 后端一个都没有了，界面上的
  // 入口（开发者页那一行 #devStorageSync / #btnDevStorageSync）也已连 DOM 一起摘掉。
  // 被删掉的一整套：storageSyncEngineText / storageSyncBytes / storageSyncSummary /
  // storageSyncBackupLines、pickStorageSync / pickStorageSyncRestore / confirmStorageSync /
  // callStorageSync、storage.sync.done 处理器，以及界面加载时那次 refreshStorageSync()。
  // 下面这一段「启动环境（存储）：切到服务端认的那一档」**保留**：storage.route 体检项与
  // config.setStorageRoute 后端仍在，不属于这次删除范围。

  /* ---------- 启动环境（存储）：切到服务端认的那一档 ----------
     新服务端（2026-10-05 起）只认 SQLite、旧服务端只认 PostgreSQL；两边对不上时服务端会
     直接报错退出（它自己的注释写着"the launcher and the server must never disagree"）。
     这里给一键切换：后端 config.SetStorageRoute 会先把当前档原样存回它自己的模板
     （local.postgres.json / local.sqlite.json），随时能切回来，全程不动存档数据。 */
  async function switchStorageRoute() {
    try {
      const r = await api.call('config.setStorageRoute', { route: 'sqlite' });
      toast('已切到 SQLite 档');
      showModal({
        title: '已切到 SQLite 档',
        body: '启动环境已经切到 SQLite。' + ((r && r.detail) ? '\n\n' + r.detail : '') +
          '\n\n要是旧版本里还有角色数据，体检里那条「旧版存档」可以一键搬过来。',
        actions: [{ text: '知道了' }],
      });
    } catch (e) {
      showModal({
        title: '没能切换启动环境',
        body: '切换失败了：\n\n' + e.message + '\n\n可以再试一次。',
        actions: [{ text: '稍后再说' }, { text: '再试一次', style: 'btn-amber', fn: () => switchStorageRoute() }],
      });
    }
    await runCheck(false, true);
    await refreshConfig();
  }

  async function pickClientDir() {
    try {
      const r = await api.call('config.pickClientDir');
      if (r && r.cancelled) return;
      if (r && r.ok === false) {
        if (r.missing && r.missing.length) {
          toast('所选目录缺少：' + r.missing.join('、'));
        } else if (r.error) {
          toast(r.error);
        }
        return;
      }
      toast('已设置客户端目录');
      await refreshConfig();
      await runCheck(false, true);
      tourSync(); // 引导走到「选择游戏程序」这一步时，选完直接进入下一步
    } catch (e) {
      toast('选择目录失败：' + e.message);
    }
  }

  async function initStore(repair) {
    try {
      const r = await api.call(repair ? 'store.repair' : 'store.init');
      if (r && r.started) {
        toast(repair ? '已开始修复，进度见运行日志' : '已开始初始化，进度见运行日志');
        $('btnInitStore').disabled = true;
      }
    } catch (e) {
      toast('任务未启动：' + e.message);
    }
  }

  api.on('store.init.done', async (p) => {
    if (p && p.ok) {
      toast('本地存储初始化完成');
    } else {
      const first = p && p.error ? String(p.error).split('\n')[0] : '未知错误';
      toast('初始化失败：' + first);
    }
    await refreshConfig();
    await runCheck(false, true);
    tourResume('store.init.done', !!(p && p.ok));
  });

  api.on('server.rebuild.done', async (p) => {
    if (p && p.ok) {
      // 玩家只需要知道"我点的这件事做成了"。之前写的是"已重新编译，正在复检"——
      // 复检是启动器的内部动作，写出来反而让人以为还没完、还要等。
      if (!compileGateResume) toast('服务端程序已更新完成'); // 那次编译是为「编译并继续」跑的：话由闸门那一路说
    } else {
      const first = p && p.error ? String(p.error).split('\n')[0] : '未知错误';
      // 同一秒弹两颗框，玩家分不清哪颗说的是自己刚按的那一下 —— 闸门那颗点名的是这次启动的缺口。
      if (!compileGateResume) showModal({
        title: '服务端程序没能更新',
        body: '更新服务端程序失败了：\n\n' + first +
          '\n\n可以再试一次；如果反复失败，把底部「运行日志」里的内容发给发布者。',
        actions: [{ text: '稍后再说' }, { text: '再试一次', style: 'btn-amber', fn: () => rebuildServer() }],
      });
    }
    await runCheck(false, true);
    tourResume('server.rebuild.done', !!(p && p.ok));
  });

  api.on('pvf.regenerate.done', async (p) => {
    if (p && p.ok) {
      toast('游戏资源已准备完成');
    } else {
      const first = p && p.error ? String(p.error).split('\n')[0] : '未知错误';
      showModal({
        title: '游戏资源没能准备好',
        body: '生成游戏资源失败了：\n\n' + first + '\n\n可以再试一次。',
        actions: [{ text: '稍后再说' }, { text: '再试一次', style: 'btn-amber', fn: () => regenerateInnerPVF() }],
      });
    }
    await runCheck(false, true);
  });

  // 编译失败时后端会对账本地源码与上游，可能查出两类问题，修法不同：
  //   ・「上游已删除、本机仍存在」的残留 → 删掉（两个文件重复定义同一批符号）；
  //   ・「本机内容与上游对不上」      → 从上游重新下载覆盖（某个文件停在了旧版本，
  //      和其余文件对不上；常见于一次更新文件太多、变更清单被截断时漏下的那个文件）。
  api.on('source.extra', (p) => {
    const extra = (p && p.files) || [];
    const diverged = (p && p.diverged) || [];
    if (!extra.length && !diverged.length) return;
    const parts = [];
    const actions = [];
    if (extra.length) {
      parts.push('有 ' + extra.length + ' 个「上游已删除、本机仍存在」的源文件：\n' +
        extra.map((f) => '  ・ ' + (f.rel || '')).join('\n'));
      actions.push({ text: '清理残留并重试', style: 'btn-amber', fn: () => cleanExtraSources(extra) });
    }
    if (diverged.length) {
      parts.push('有 ' + diverged.length + ' 个「本机内容与上游对不上」的源文件：\n' +
        diverged.map((f) => '  ・ ' + (f.rel || '')).join('\n'));
      actions.push({ text: '从上游恢复并重试', style: 'btn-amber', fn: () => restoreSources(diverged) });
    }
    parts.push('这些都会让服务端编译失败；处理完会自动重新编译。');
    showModal({
      title: '源码与上游不一致',
      body: '服务端编译失败，' + parts.join('\n\n'),
      actions: [{ text: '稍后手动处理' }].concat(actions),
    });
  });

  // 从上游重新下载这些文件覆盖本地（后端走的是"应用一次更新"的同一条路：有备份、有回滚）
  async function restoreSources(files) {
    try {
      await api.call('source.restore', { files: files });
      toast('正在从上游恢复 ' + files.length + ' 个源文件，随后会自动重新编译…');
    } catch (e) {
      toast('恢复失败：' + e.message);
    }
  }

  async function cleanExtraSources(files) {
    try {
      const r = await api.call('source.clean', { files: files });
      toast('已清理 ' + ((r && r.removed) || 0) + ' 个残留文件，正在重新编译…');
    } catch (e) {
      toast('清理失败：' + e.message);
    }
  }

  function renderGuide(res) {
    const guide = $('envGuide');
    const title = $('guideTitle');
    const body = $('guideSteps');
    const items = (res && res.items) || [];
    const clientDir = byId(items, 'client.dir');

    const steps = [];
    if (clientDir && clientDir.level !== 'ok') {
      steps.push({
        text: clientDir.level === 'error'
          ? '客户端程序不见了，请重新选择 DFO.exe'
          : '选择游戏程序 DFO.exe（在游戏客户端目录里）',
        btn: '选择 DFO.exe…',
        action: 'pickClient',
      });
    } else if (!storeInfo.clientDir) {
      steps.push({
        text: '选择游戏程序 DFO.exe（在游戏客户端目录里）',
        btn: '选择 DFO.exe…',
        action: 'pickClient',
      });
    }

    // 启动器不在整合包里（或位置变了）：引导选择整合包目录
    if (!storeInfo.repoRoot) {
      steps.unshift({
        text: '选择整合包目录（含 server 与 tools 的文件夹；也可把启动器放进整合包）',
        btn: '选择目录…',
        action: 'pickRepoRoot',
      });
    }

    if (storeInfo.state === 'no-init') {
      steps.push({ text: '初始化本地数据库（首次约 10–30 秒）', btn: '开始初始化', action: 'init' });
    } else if (storeInfo.state === 'conflict') {
      steps.push({ text: '修复配置顺序问题（备份旧配置后重新初始化）', btn: '修复并初始化', action: 'repair' });
    } else if (storeInfo.state === 'stale') {
      // 上次初始化中途失败留下的残留目录：清理（改名备份）后重新初始化，不动存档
      steps.push({
        text: '清理上次初始化留下的残留目录，然后重新初始化',
        btn: '清理残留并初始化',
        action: 'init',
      });
    } else if (storeInfo.state === 'orphan-db') {
      steps.push({ text: '检测到遗留数据库目录：请勿删除，联系管理员人工处理', btn: null });
    }

    if (steps.length === 0) {
      guide.hidden = true;
      return;
    }
    guide.hidden = false;
    title.textContent = '环境引导：还差 ' + steps.length + ' 步';
    body.innerHTML = '';
    steps.forEach((s, i) => {
      const row = document.createElement('div');
      row.className = 'guide-step';
      const idx = document.createElement('span');
      idx.className = 'guide-idx';
      idx.textContent = String(i + 1);
      const txt = document.createElement('span');
      txt.className = 'guide-text';
      txt.textContent = s.text;
      row.append(idx, txt);
      if (s.btn) {
        const b = document.createElement('button');
        b.className = 'btn btn-mini';
        b.textContent = s.btn;
        // 新手指引要能按动作定位到这几个按钮（它们由引导卡片动态生成，没有固定 id）
        if (s.action) b.dataset.guideAction = s.action;
        b.addEventListener('click', () => {
          if (s.action === 'pickClient') pickClientDir();
          else if (s.action === 'init') initStore(false);
          else if (s.action === 'repair') initStore(true);
        });
        row.appendChild(b);
      }
      body.appendChild(row);
    });
  }

  $('btnPickClient').addEventListener('click', pickClientDir);
  $('btnInitStore').addEventListener('click', () => initStore(storeInfo.state === 'conflict'));

  /* ---------- 游戏会话（M3） ---------- */
  let gamePhase = 'idle';
  // 「游戏起来后自动最小化启动器」的一次性意图，由 startGame 置位、进 running 时消费掉。
  // 做成一次性标志而不是在 phase 回调里判 prev !== 'running'：启动器自己启动时会用
  // game.status 恢复当前阶段（见文末 refresh），那时 prev 是 'idle' 而游戏其实早就在跑，
  // 按 prev 判会一开窗口就把自己最小化，玩家什么都看不到。
  let minimizeOnRunning = false;
  const PHASE_TEXT = {
    idle: '未运行',
    starting: '启动中',
    running: '运行中',
    stopping: '停止中',
    error: '异常',
  };
  const PHASE_DOT = {
    starting: 'dot-info dot-pulse',
    running: 'dot-ok',
    stopping: 'dot-warn dot-pulse',
    error: 'dot-err',
  };

  function applyGamePhase(phase, detail) {
    gamePhase = phase || 'idle';
    const btn = $('btnStart');
    if (gamePhase === 'starting' || gamePhase === 'stopping') {
      btn.disabled = true;
      btn.textContent = gamePhase === 'starting' ? '启动中…' : '停止中…';
      btn.classList.remove('btn-stop');
    } else if (gamePhase === 'running') {
      btn.disabled = false;
      btn.textContent = '停止游戏';
      btn.classList.add('btn-stop');
    } else {
      btn.disabled = false;
      btn.textContent = '开始游戏';
      btn.classList.remove('btn-stop');
    }

    if (gamePhase !== 'idle') {
      const label = PHASE_TEXT[gamePhase] || gamePhase;
      $('dotServer').className = 'dot ' + (PHASE_DOT[gamePhase] || 'dot-idle');
      $('valServer').textContent = label + (detail && detail !== label ? ' · ' + detail : '');
    }

    // 标题栏胶囊同步（除体检结果外，会话异常也要醒目标示）
    if (gamePhase === 'error') {
      const d = $('pill').querySelector('.dot');
      d.className = 'dot dot-err';
      $('pillText').textContent = '启动异常：' + (detail || '');
    }

    // 「开始游戏」的门槛（2026-10-05）：阶段变化会重写按钮文案/禁用态，这里按就绪判据收尾，
    // 保证"服务端没补齐 / 客户端没配置"时按钮始终是灰的。
    applyStartGate();
    syncHeroChips();
  }

  api.on('game.phase', (p) => {
    const ph = (p && p.phase) || 'idle';
    applyGamePhase(ph, p && p.detail);
    // 只有"这次是玩家点「开始游戏」发起的、并且真的起来了"才收起启动器。
    // 异常与回到 idle 都要把意图清掉：否则一次失败之后，很久以后某条无关的 running
    // （比如「仅启动服务端」再补起来的那次）会替玩家把窗口最小化。
    if (minimizeOnRunning && (ph === 'running' || ph === 'error' || ph === 'idle')) {
      const started = ph === 'running';
      minimizeOnRunning = false;
      if (started) callQuiet('win.minimize');
    }
    // 每次阶段变化都自动重新体检（约 30ms），让存档档位、端口等状态行实时同步
    runCheck(false, true);
    // 存档页也一并跟上：游戏起来/停下会改变"能不能导入/删除"，页面上的按钮必须立刻反映出来
    // （否则玩家会盯着一个已经不可用的「导入存档…」点）。
    if ($('page-save').classList.contains('active')) loadSaveInfo(true);
  });

  async function startGame(mode) {
    try {
      // 后端在拉起会话之前会做一次端口/残留进程校验（约几十毫秒）；这一步失败会返回
      // "启动前校验未通过"并推 game.portBlocked，由下面的监听弹「强制清理并继续」。
      const r = await api.call('game.start', mode ? { mode: mode } : {});
      // 「服务端程序 ⇄ 启动配置」读不通：后端**不修、也不报错**，而是把决定交给玩家
      // （业主 2026-10-06 决策：「只需要在有问题的时候提示玩家，然后给出修复或取消按钮即可」）。
      // 走到这里盘上**一个字节都没动**（没有取包、没有换文件）：点「取消」就保持原样。
      if (r && r.decision) {
        showPairDecision(r.decision, mode);
        return;
      }
      // 已装的 mod 不在当前服务端程序里：后端不启动、也不编译，把「编译并继续 / 取消」交给玩家。
      // 必须排在「已启动」分支之前 —— 决定没做完就报"正在启动…"是假象（那次会话根本没被拉起）。
      if (r && r.compileGate) {
        showCompileGate(r.compileGate, mode);
        return;
      }
      const labels = {
        compat: '正在启动游戏环境…',
        interactive: '正在以调试模式启动（使用 probe）…',
        'server-only': '正在启动服务端…',
      };
      if (r && r.started) {
        toast(labels[mode] || '正在启动游戏环境…');
        // 「仅启动服务端」不算把游戏起来，不该最小化（玩家还要接着自己开客户端）
        minimizeOnRunning = mode !== 'server-only';
      }
    } catch (e) {
      toast('启动失败：' + e.message);
    }
  }

  async function stopGame() {
    try {
      const r = await api.call('game.stop');
      if (r && r.stopping) toast('正在停止游戏环境…');
    } catch (e) {
      toast('停止失败：' + e.message);
    }
  }

  /* ---------- 启动前端口 / 残留进程校验（2026-10-05 业主新增） ----------

     现场：每次停止再重进都会看到「PostgreSQL (25438): ACTIVE (warning)」+
     「以下端口仍被占用：25438（可能有残留进程，可在任务管理器结束）」—— 只报不改，
     玩家得自己去任务管理器猜该结束哪个进程。

     现在的口径：
       · 后端在这两处做校验 —— 点「开始游戏」拉起会话**之前**（挡住就拒绝启动，
         不再让玩家白等 30~40 秒才看到 gateway 退出），以及「停止游戏」收尾之后；
       · 结论（哪个端口、被谁占着、PID、是不是本项目自己人）经 game.portBlocked 推上来；
       · 界面**只在这时**弹一次二次确认：点「强制清理并继续」才会去结束**本项目自己的**
         残留进程（服务端 / 编排 / 探针）；不认识、不属于本项目的进程后端一律只报不杀。 */

  // portBlockedText 把占用者清单拼成一段可读正文（后端只给结构化结论，文案在这里拼）。
  function portBlockedText(report) {
    const lines = [];
    const ports = (report && report.ports) || [];
    for (const p of ports) {
      if (!p.listening) continue;
      const who = p.image
        ? (p.image + ' · PID ' + p.pid + ' · ' + kindLabel(p.kind))
        : '占用进程未知（多半是权限不足，请用管理员身份重开启动器）';
      lines.push('  · ' + (p.port_label || '端口') + ' ' + p.port + '：' + who);
    }
    const leftovers = (report && report.leftovers) || [];
    if (leftovers.length) {
      lines.push('  本项目还在跑的残留进程：' +
        leftovers.map((l) => l.image + '（PID ' + l.pid + '）').join('、'));
    }
    return lines.join('\n');
  }

  function kindLabel(kind) {
    switch (kind) {
      case 'own-server': return '本项目的服务端残留';
      case 'own-orchestrator': return '本项目的会话编排残留';
      case 'own-client': return '游戏客户端';
      case 'unknown': return '其它程序';
      default: return '';
    }
  }

  // askForceClean 弹二次确认。where = 'start'（清完继续开始游戏）| 'stop'（清完就结束）。
  function askForceClean(where, report, hint) {
    const detail = portBlockedText(report);
    const summary = (report && report.summary) || '';
    showModal({
      title: '端口被占用，无法启动',
      body: '环境还没干净：\n' + (detail || '（没有拿到占用者明细）') +
        (summary ? '\n\n结论：' + summary : '') +
        (hint ? '\n\n' + hint : '') +
        '\n\n「强制清理并继续」会结束上面列出的**本项目**残留进程（服务端 / 编排 / 探针），' +
        '然后重新校验端口；不属于本项目的进程不会被结束。',
      actions: [
        { text: '取消' },
        {
          text: '强制清理并继续', style: 'btn-red',
          fn: async () => {
            let r = null;
            try { r = await api.call('game.forceClean'); } catch (e) { toast('强制清理失败：' + e.message); return; }
            const sum = (r && r.summary) || '';
            if (r && r.blocked) {
              // 清完还被占：把复测结论再摆一次，让玩家看清剩下的到底是谁。
              toast('仍有端口被占用：' + sum);
              askForceClean(where, r.report, r.hint);
              return;
            }
            toast('已清理：' + sum);
            if (where === 'start') startGame();
          },
        },
      ],
    });
  }

  api.on('game.portBlocked', (p) => {
    if (!p || !p.report) return;
    // 'start' 这次 RPC 已经失败并 toast 过了 —— 这里给的是"下一步怎么办"，因此自动重试一次；
    // 'stop' 是收尾没做完，清掉就好，不再重复停止。
    askForceClean(p.where || 'start', p.report, p.hint);
  });

  /* ---------- 「服务端程序 ⇄ 启动配置」读不通：把决定交给玩家（业主 2026-10-06 决策） ----------

     业主原话：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，然后给出修复或取消
     按钮即可」。所以后端在三条路上都**不再自动修**，只把同一份结构化结论交到界面：

       · 点「开始游戏」（game.start）—— 这次 RPC 直接返回 decision（没有报错 toast、没有取包）；
       · 更新 / 编译收尾（server.pairDecision 事件）—— 那次 RPC 早就回去了，只能**推事件**，
         确认框出现在更新/编译结束的那一刻（业主认可这个时机）。

     两颗按钮的语义（一个字节都不许含糊）：
       · 「修复」= 调 server.pairRepair（异步注册，界面不会被冻住；进度走运行日志 + 「开始游戏」
         旁那句既有提示）。成功后刷新体检行；如果这次是玩家点「开始游戏」问出来的，**接着把那次
         启动继续做完**（他点开始游戏是要玩，不是要看一段说明）；失败就把后端那份响亮的失败文案
         原样展示（换了哪些文件、备份在哪、下一步做什么）并且**不启动**。
       · 「取消」= 什么都不写、什么都不调（后端在这条路上一个字节都不会动），只记一行日志、不启动。

     确认框沿用既有的模态卡片（与「端口被占用」同一套 showModal，业主已经接受过的版式），
     点空白处 / Esc 等同于「取消」。刻意**不用**编译那套事件/文案（buildenv.progress、
     server.rebuild.*）：那些说的是"后台准备编译环境"/"强制编译完成"，这次根本没编译。 */

  // pairDecisionText 把后端那份结构化结论拼成确认框正文（字段一个都不丢）。
  function pairDecisionText(d) {
    const info = d || {};
    const keys = info.keys || [];
    const lines = [];
    lines.push('启动配置与服务端程序不匹配：程序读不懂这份配置里的 ' + keys.length + ' 个键。');
    lines.push('');
    lines.push('· 读不懂的键：' + (keys.length ? keys.join('、') : '（后端没有点名，见下面的说明）'));
    lines.push('· 配置：' + (info.profile || '—'));
    lines.push('· 程序：' + (info.program || '—'));
    lines.push('');
    lines.push(info.consequence || '不修复就无法启动：程序读不懂这份配置。');
    if (info.advice) {
      lines.push('');
      lines.push(info.advice);
    }
    lines.push('');
    lines.push('点「修复」：按发布源把读不通的那一半换回同一版（换前先备份，旧文件不会自动删除；修完会重新问一次程序本人）。');
    lines.push('点「取消」：什么都不做（不会改动任何文件），本次不启动。');
    return lines.join('\n');
  }

  // pendingPairDecision：界面上已经有别的对话框时，先把这条决定排在这里，等它关掉再弹
  // （见 hideModal）—— 绝不互相顶掉。这也是"更新/编译收尾那一刻没有对话框开着"的兜底：
  // 没有别的对话框就直接弹，有就排队。
  let pendingPairDecision = null;

  function showPairDecision(d, mode) {
    if (!$('modalMask').hidden) {
      pendingPairDecision = { decision: d, mode: mode };
      return;
    }
    showModal({
      title: (d && d.title) || '启动配置与服务端程序不匹配',
      body: pairDecisionText(d),
      actions: [
        { text: '修复', style: 'btn-primary', fn: () => repairPairDecision(d, mode) },
        {
          text: '取消',
          fn: () => {
            // 「取消」= 一个字节都不写、一个 RPC 都不调（后端在这条路上本来就没动过任何文件）。
            appendLog({ level: 'info', text: '已取消修复「服务端程序 ⇄ 启动配置」：没有改动任何文件，本次不启动' });
          },
        },
      ],
    });
  }

  // repairPairDecision 是「修复」按钮：调唯一的修复 RPC，然后（仅当这次是启动问出来的）继续那次启动。
  async function repairPairDecision(d, mode) {
    const where = (d && d.where) || 'start';
    appendLog({ level: 'info', text: '正在按发布源修复「服务端程序 ⇄ 启动配置」（换前先备份、换完重新问一次程序本人）…' });
    toast('正在按发布源修复启动配对（进度见运行日志，不占界面）…');
    try {
      await api.call((d && d.repair) || 'server.pairRepair');
    } catch (e) {
      // 大声失败：后端文案里写清了换了哪些文件、备份在哪、下一步做什么；这一档**不启动**。
      appendLog({ level: 'error', text: '修复「服务端程序 ⇄ 启动配置」失败，本次不启动：' + e.message });
      showModal({
        title: '修复失败，本次不启动',
        body: '启动器没能按发布源把「服务端程序 ⇄ 启动配置」修好，所以这次不启动。\n\n' + e.message,
        actions: [{ text: '知道了' }],
      });
      return;
    }
    // 体检行立刻跟上：后端已经丢掉旧结论、重新问过程序本人（check.ForgetProfileVerdict + PairCheck）。
    await runCheck(false, true);
    if (where === 'start') {
      await startGame(mode); // 继续玩家本来那次「开始游戏」
      return;
    }
    toast('已按发布源修复启动配对');
  }

  // 更新 / 编译收尾推来的同一条决定（那一刻那次 RPC 早就回去了，只能推事件）。
  api.on('server.pairDecision', (p) => {
    if (!p) return;
    showPairDecision(p, undefined);
  });

  /* ---------- 已装的 mod 不在当前服务端程序里：把决定交给玩家（业主 2026-10-12 定档） ----------

     后端（game.start）判出"装了带 Go 钩子的 mod、可盘上那颗程序里没有它"时**既不启动也不编译**，
     只返回一份 compileGate 载荷（判据与 MOD 列表那一列同一份）。两个选择：

       · 「编译并继续」—— 调载荷里给的那个 RPC（就是更新页那颗「强制编译服务端」），
         等它收尾**成功**之后接着做完玩家这一次「开始游戏」；编不出来绝不启动 —— 那一半还是缺的，
         会话照样死在服务端自带的 fail-closed 守卫上；
       · 「取消」—— 一个 RPC 都不调、不启动、盘上一个字节都不动。

     为什么用事件而不是 onceEvent 等结果：后端把这件事拆成两段（取编译环境 / 编译+切换），
     整条预算是 60 分钟（buildenv.EnsureTimeout + BuildTimeout）。前端先到点只会把
     "等待结果超时"盖在后端那句更有信息量的原文上 —— 这一条宁可等，不要抢着报错。 */

  let pendingCompileGate = null;
  // compileGateResume：等 server.rebuild.done 之后要续的那次启动。
  // 为 null 时那次编译是玩家自己点的（更新页那颗），收尾与本条无关。
  let compileGateResume = null;

  // compileGateText 只把载荷排成一段话：判据原话、后果都是后端写的，界面不自己拼。
  function compileGateText(g) {
    const lines = [];
    lines.push((g && g.summary) || '当前服务端程序里没有这些 mod');
    lines.push('');
    for (const m of ((g && g.mods) || [])) {
      lines.push('· ' + (m.name || m.id) + '（' + m.id + '）' + (m.note ? '\n  ' + m.note : ''));
    }
    if (g && g.consequence) {
      lines.push('');
      lines.push(g.consequence);
    }
    lines.push('');
    lines.push('点「编译并继续」：强制重新编译服务端（进度见底部状态条与运行日志，不占界面），编完自动接着把这次启动做完。');
    lines.push('点「取消」：什么都不做（不编译、不改动任何文件），本次不启动。');
    return lines.join('\n');
  }

  function showCompileGate(g, mode) {
    if (!$('modalMask').hidden) {
      pendingCompileGate = { gate: g, mode: mode };
      return;
    }
    showModal({
      title: (g && g.title) || '服务端程序里没有这些 mod',
      body: compileGateText(g),
      actions: [
        { text: '编译并继续', style: 'btn-primary', fn: () => runCompileThenStart(g, mode) },
        {
          text: '取消',
          fn: () => {
            // 取消 = 不调任何 RPC、不启动（后端在这条路上本来就一个字节都没写）。
            appendLog({ level: 'info', text: '已取消「编译并继续」：没有发起编译，也没有改动任何文件，本次不启动' });
          },
        },
      ],
    });
  }

  async function runCompileThenStart(g, mode) {
    let r = null;
    try {
      r = await api.call((g && g.rebuild) || 'server.rebuild');
    } catch (e) {
      toast('没能开始编译：' + e.message);
      return;
    }
    if (r && r.started === false) {
      // 已有编译在跑 / 已排队：那不是为这一次启动发起的，不能认领它的收尾事件。
      toast((r && r.detail) || '已有编译任务在进行中，本次不启动');
      return;
    }
    compileGateResume = { mode: mode };
    toast('正在编译服务端（进度见底部状态条与运行日志），编完自动继续这次启动…');
  }

  api.on('server.rebuild.done', async (p) => {
    const resume = compileGateResume;
    if (!resume) return;
    compileGateResume = null;
    if (p && p.ok) {
      appendLog({ level: 'info', text: '服务端编译完成：刚才那次的缺口已编进去，继续这次「开始游戏」' });
      await startGame(resume.mode);
      return;
    }
    const why = (p && p.error) || '（后端没有给出原因，详见运行日志）';
    appendLog({ level: 'error', text: '服务端编译没成功，本次不启动：' + why });
    showModal({
      title: '编译没成功，本次不启动',
      body: '那份程序里还是没有这些 mod，启动只会撞在服务端自带的 fail-closed 守卫上，所以这次不启动。\n\n' + why,
      actions: [{ text: '知道了' }],
    });
  });

  // 编译被排进队列（这期间会话又忙起来了）：done 不会来，续启动标记必须当场撤掉。
  // 留着它，等几十分钟后队列里那次编译收尾时会**自动把玩家拉起会话** —— 那件事他没在同意的时刻做过。
  api.on('server.rebuild.queued', () => {
    if (!compileGateResume) return;
    compileGateResume = null;
    appendLog({ level: 'warn', text: '编译被排进队列：这次「开始游戏」不再自动续。'
      + '等编译完成（进度见底部状态条与运行日志）后请重新点「开始游戏」' });
  });

  // 导出诊断包：启动器日志 + 本次运行日志，打包成一个 zip 直接发给提供者
  async function exportDiag() {
    try {
      const r = await api.call('diag.export');
      toast(r && r.path ? '诊断包已导出：' + r.path : '诊断包已导出');
    } catch (e) {
      toast('导出失败：' + e.message);
    }
  }

  // 主按钮：空闲→开始；运行中→停止
  $('btnStart').addEventListener('click', () => {
    if (gamePhase === 'running') {
      stopGame();
    } else if (gamePhase === 'idle' || gamePhase === 'error') {
      startGame();   // 档位（原生 / 调试）由开发者页的设置决定
    }
  });
  $('btnServerOnly').disabled = false;
  $('btnServerOnly').addEventListener('click', () => {
    if (gamePhase === 'idle' || gamePhase === 'error') startGame('server-only');
  });

  /* ---------- 「开始游戏」的门槛（2026-10-05 业主追加要求；2026-10-06 两轮挪位后删掉） ----------
     服务端预编译程序还没补齐、或客户端还没配置时，主按钮**置灰**。判据由后端
     readiness.state 给出（状态变化时后端还会推 readiness.changed）。
     原来这里还有一句"现在在做什么 / 下一步点哪里"的说明与一颗「选择 DFO.exe…」按钮
     （#startGate / #startGatePick：先挂底部操作条，第三十批挪到卡片底部一行），业主
     2026-10-06 第二轮指出**状态页的「环境引导」已经在说同一件事**（renderGuide 那一步：
     "客户端程序不见了，请重新选择 DFO.exe" + 同一颗按钮，见 renderGuide 里 client.dir 那一步），
     于是整行删掉：引导只留一份，置灰照旧。删元素必须连 app.js 里的取用一起删 ——
     `ui_pair_test.go` 的 TestUIElementIDsExistInIndexHTML 要求每个被取元素写法引用的 id
     都在 index.html 里存在，留一半就红。（它扫的是全文，注释里照抄那个写法会被当成一条
     真引用 —— 本条注释第一版就因此把用例惹红过一次。） */
  let readyState = {
    can_start: false, server_can_start: false, server_ready: false,
    client_ready: false, detail: '', server_detail: '', client_detail: '',
  };
  let clientPrompted = false;

  function applyStartGate() {
    const btn = $('btnStart');
    if (!btn) return;
    // 运行中/启动中/停止中由 applyGamePhase 管按钮文案与可用性，这里不抢。
    if (gamePhase === 'starting' || gamePhase === 'stopping' || gamePhase === 'running') return;
    btn.disabled = !readyState.can_start;
    const onlySrv = $('btnServerOnly');
    if (onlySrv) onlySrv.disabled = !readyState.server_can_start;
  }

  async function refreshReadiness() {
    try {
      const st = await api.call('readiness.state');
      if (st) readyState = Object.assign(readyState, st);
    } catch (e) {
      /* 拿不到判据就保持上一次的结论：宁可少拦一次，也不要因为一次 RPC 失败把玩家锁在外面 */
    }
    applyStartGate();
  }

  api.on('readiness.changed', (p) => {
    if (p) readyState = Object.assign(readyState, p);
    applyStartGate();
  });
  api.on('prebuilt.progress', (p) => {
    if (p && p.detail) {
      // 补下载期间的"正在获取服务端程序 42%"（后端节流后推，见 internal/prebuilt）。
      // 第三十一批起这句**不再单独显示在首页**（原先写在已删除的 #startGate 上）：
      // 进度照旧进运行日志，卡片上由「环境引导」那一节说明还差哪一步。这里只把
      // readyState 刷新一次，让按钮的可用性跟着补齐结果走。
      readyState.detail = p.detail;
      applyStartGate();
    }
  });
  // 首次使用：后端发现"从没配置过客户端位置"→ 自动弹**既有的**「选择 DFO.exe…」选择器
  // （同一个 config.pickClientDir 与文案，不新造对话框）；取消则保持未配置，按钮继续灰着。
  api.on('client.prompt', (p) => {
    if (clientPrompted) return;
    clientPrompted = true;
    if (p && p.detail) toast(p.detail);
    pickClientDir();
  });
  refreshReadiness();

  /* ---------- 存档页（业主 2026-10-06：「存档可以读取到的话加回来」+「多加一个删除存档的功能」） ----------

     与后端的分工：**路径、状态、能不能点，全部由 store.saveInfo 说了算**，界面只负责显示与置灰。
     这样"存档读不到"时页面会照实说原因（缺文件 / 打不开 / 完整性没过 / 不是本项目的存档），
     而不是给一排点了没用、甚至点了会出事的按钮。

     三条与后端一致的硬规矩（都在页面上写清楚了）：
       · 导出走只读快照（VACUUM INTO），游戏运行时也能安全导出；
       · 导入需要先停止游戏，覆盖前自动备份；
       · 删除是"先备份、后移除"，而且要点开确认面板、输入「删除」两个字才会真的调用
         store.delete（后端还要求 confirm=true：误调用/脚本调用删不掉任何东西）。 */

  let saveInfo = null;
  // 三个动作共用一把"忙"闸：导出/导入要弹模态的系统对话框，删除要落盘，串起来点会互相打脸。
  let saveBusy = false;

  function saveSetResult(kind, text) {
    const box = $('saveResult');
    if (!text) { box.hidden = true; box.textContent = ''; return; }
    box.className = 'result' + (kind ? ' ' + kind : '');
    box.textContent = text;
    box.hidden = false;
  }

  function saveStateText(info) {
    if (!info.exists) return '不存在（还没有建库）';
    if (!info.configured) return '位置未初始化';
    if (!info.readable) return '不可读';
    if (!info.integrityOK) return '已损坏';
    if (!info.looksLikeDFO) return '不是本项目的存档';
    return info.sessionRunning ? '正常（游戏运行中，导入与删除已停用）' : '正常';
  }

  function saveDotClass(info) {
    if (!info.exists) return 'dot dot-idle';
    if (info.readable && info.integrityOK && info.looksLikeDFO) {
      return info.sessionRunning ? 'dot dot-warn' : 'dot dot-ok';
    }
    return 'dot dot-err';
  }

  function renderSaveInfo(info) {
    saveInfo = info || null;
    const info2 = saveInfo || {};
    const path = info2.path || '—';
    const backupDir = info2.backupDir || '—';

    $('savePath').textContent = path;
    $('savePath').title = path;
    $('saveState').textContent = saveStateText(info2);
    $('saveDot').className = saveDotClass(info2);
    $('saveMeta').textContent = info2.exists
      ? ((info2.sizeText || fmtSize(info2.size)) + ' · ' + saveTimeText(info2.modifiedAt))
      : '—';
    $('saveDeleteTarget').textContent = path;
    $('saveDeletePath').textContent = path;
    $('saveDeleteBackupDir').textContent = backupDir;

    // 状态说明：正常时给一句"这个文件就是你的存档"，异常时原文照搬后端给的精确原因。
    const ok = !!(info2.exists && info2.readable && info2.integrityOK && info2.looksLikeDFO);
    $('saveHint').textContent = ok
      ? '这是你的游戏存档（SQLite 数据库文件，共 ' + (info2.tables || 0) + ' 张必需表齐全' +
        (info2.sessionRunning ? '）；游戏正在运行，导入与删除已停用，导出仍然安全' : '）')
      : (info2.reason || info2.message || '读取存档状态失败');

    const canExport = !!info2.exportable;
    const canImport = !!info2.importable;
    const canDelete = !!info2.deletable;
    $('btnSaveExport').disabled = saveBusy || !canExport;
    $('btnSaveImport').disabled = saveBusy || !canImport;
    $('btnSaveDelete').disabled = saveBusy || !canDelete;
    $('saveActionHint').textContent = info2.sessionRunning
      ? '游戏正在运行：导出仍然安全（只读快照）；导入与删除需要先点「停止游戏」。'
      : '导出走只读快照（含还没写回主文件的改动）；导入需要在停止游戏后进行，覆盖前会自动把当前存档备份一份。';
    if (!canDelete) {
      $('saveDeleteHint').textContent = !info2.exists
        ? '当前还没有存档文件，无需删除。'
        : (info2.reason ? ('暂时不能删除：' + info2.reason) : '暂时不能删除，请先停止游戏。');
    } else {
      $('saveDeleteHint').textContent = '点一次只会展开确认面板，不会立即删除。';
    }
  }

  function saveTimeText(rfc3339) {
    if (!rfc3339) return '—';
    const d = new Date(rfc3339);
    if (isNaN(d.getTime())) return rfc3339;
    const p = (n) => String(n).padStart(2, '0');
    return d.getFullYear() + '-' + p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' +
      p(d.getHours()) + ':' + p(d.getMinutes()) + ':' + p(d.getSeconds());
  }

  async function loadSaveInfo(quiet) {
    try {
      renderSaveInfo(await api.call('store.saveInfo'));
    } catch (e) {
      saveInfo = null;
      $('saveState').textContent = '读取失败';
      $('saveDot').className = 'dot dot-err';
      $('saveHint').textContent = '读取存档状态失败：' + e.message;
      // 读不到状态时三个动作一律置灰：宁可不给按钮，也不给一个点了会出事的按钮。
      $('btnSaveExport').disabled = true;
      $('btnSaveImport').disabled = true;
      $('btnSaveDelete').disabled = true;
      if (!quiet) appendLog({ level: 'error', text: '读取存档状态失败：' + e.message });
    }
  }

  function closeSaveDeleteConfirm() {
    $('saveDeleteConfirm').hidden = true;
    $('saveDeletePhrase').value = '';
    $('btnSaveDeleteConfirm').disabled = true;
  }

  function openSaveDeleteConfirm() {
    if (saveBusy) return;
    const info = saveInfo || {};
    if (!info.deletable) {
      toast(info.reason ? ('暂时不能删除：' + info.reason) : '暂时不能删除，请先停止游戏');
      return;
    }
    // 每次展开都把输入框清空：确认必须"这一次"重新给，不能沿用上一次留下的字。
    $('saveDeletePhrase').value = '';
    $('btnSaveDeleteConfirm').disabled = true;
    $('saveDeleteConfirm').hidden = false;
    $('saveDeletePhrase').focus();
  }

  async function exportSave() {
    if (saveBusy) return;
    if (!saveInfo || !saveInfo.exportable) {
      toast((saveInfo && saveInfo.reason) ? ('当前存档不可导出：' + saveInfo.reason) : '当前存档不可导出');
      return;
    }
    saveBusy = true;
    renderSaveInfo(saveInfo);
    saveSetResult('', '正在导出存档（只读快照）…');
    try {
      const r = await api.call('store.export');
      if (!r || r.cancelled) {
        saveSetResult('', '已取消导出');
        return;
      }
      saveSetResult('ok', '存档已导出：' + r.path + '（' + (r.sizeText || fmtSize(r.size)) + '）。' +
        '这份文件就是完整的存档，可以直接备份或发给别人。');
      appendLog({ level: 'ok', text: '存档已导出：' + r.path });
    } catch (e) {
      saveSetResult('error', '导出失败：' + e.message);
      appendLog({ level: 'error', text: '导出存档失败：' + e.message });
    } finally {
      saveBusy = false;
      await loadSaveInfo(true);
    }
  }

  async function importSave() {
    if (saveBusy) return;
    if (saveInfo && saveInfo.sessionRunning) {
      showModal({
        title: '导入存档',
        body: '游戏正在运行：服务端握着存档库，这时候从底下把文件换掉会让新数据被写回旧库' +
          '（表现为"导入成功但数据没变"），甚至把库写坏。\n\n请先点「停止游戏」，再回来导入。',
        actions: [{ text: '知道了' }],
      });
      return;
    }
    if (saveInfo && !saveInfo.importable) {
      toast(saveInfo.reason ? ('当前不能导入：' + saveInfo.reason) : '当前不能导入存档');
      return;
    }
    saveBusy = true;
    renderSaveInfo(saveInfo);
    saveSetResult('', '正在导入存档…');
    try {
      const r = await api.call('store.import');
      if (!r || r.cancelled) {
        saveSetResult('', '已取消导入');
        return;
      }
      const counts = (r.characters || r.accounts)
        ? '（其中 ' + r.characters + ' 个角色 / ' + r.accounts + ' 个账号）' : '';
      const backup = r.backup ? ('导入前的存档已备份在 ' + r.backup) : (r.backupNote || '');
      saveSetResult('ok', '存档已导入：' + r.path + counts + '。' + backup + '；' +
        '下次「开始游戏」读到的就是这份存档。');
      appendLog({ level: 'ok', text: '存档已导入：' + r.path + (r.backup ? ('（备份：' + r.backup + '）') : '') });
    } catch (e) {
      saveSetResult('error', '导入失败：' + e.message + '（当前存档未被改动）');
      appendLog({ level: 'error', text: '导入存档失败：' + e.message });
    } finally {
      saveBusy = false;
      await loadSaveInfo(true);
    }
  }

  async function deleteSave() {
    if (saveBusy) return;
    if ($('saveDeletePhrase').value.trim() !== '删除') {
      toast('请先输入「删除」两个字');
      return;
    }
    saveBusy = true;
    $('btnSaveDeleteConfirm').disabled = true;
    saveSetResult('', '正在删除存档（会先备份）…');
    try {
      const r = await api.call('store.delete', { confirm: true });
      closeSaveDeleteConfirm();
      if (!r.deleted) {
        saveSetResult('', r.message || '当前没有存档文件，无需删除');
      } else {
        saveSetResult('ok', r.message + '。下次「开始游戏」会从零开始一份新存档。');
        appendLog({ level: 'ok', text: '存档已删除（备份在 ' + r.backup + '，可随时找回）：' + r.path });
      }
    } catch (e) {
      saveSetResult('error', '删除失败：' + e.message);
      appendLog({ level: 'error', text: '删除存档失败：' + e.message });
    } finally {
      saveBusy = false;
      await loadSaveInfo(true);
    }
  }

  $('btnSaveExport').addEventListener('click', exportSave);
  $('btnSaveImport').addEventListener('click', importSave);
  $('btnSaveDelete').addEventListener('click', openSaveDeleteConfirm);
  $('btnSaveDeleteCancel').addEventListener('click', closeSaveDeleteConfirm);
  $('btnSaveDeleteConfirm').addEventListener('click', deleteSave);
  // 「必须手动输入删除两个字」这道闸：输入不对就不放开那颗不可逆的按钮。
  $('saveDeletePhrase').addEventListener('input', () => {
    $('btnSaveDeleteConfirm').disabled = $('saveDeletePhrase').value.trim() !== '删除';
  });
  $('btnSaveCopyPath').addEventListener('click', async () => {
    const path = (saveInfo && saveInfo.path) || '';
    if (!path) { toast('还没有存档路径可复制'); return; }
    try {
      await navigator.clipboard.writeText(path);
      toast('存档路径已复制到剪贴板');
    } catch (e) {
      toast('复制失败：' + e.message);
    }
  });
  $('btnSaveOpenDir').addEventListener('click', async () => {
    const dir = (saveInfo && saveInfo.dir) || '';
    if (!dir) { toast('存档目录未知（先让启动器写一份档位）'); return; }
    // 打开的是**文件夹**而不是库文件：库文件被服务端占着时双击它会引发一堆莫名其妙的提示，
    // 而玩家的目的通常只是"我想看看这个文件、把它拷走"。
    try {
      await api.call('shell.openPath', { path: dir });
    } catch (e) {
      toast('打开目录失败：' + e.message);
    }
  });
  // 回到本页时刷新一次（会话状态、文件大小都可能已经变了）。
  window.addEventListener('focus', () => {
    if ($('page-save').classList.contains('active')) loadSaveInfo(true);
  });

  function fmtSize(n) {
    if (!n || n < 1024) return (n || 0) + ' B';
    const units = ['KB', 'MB', 'GB', 'TB'];
    let f = n;
    for (const u of units) {
      f /= 1024;
      if (f < 1024) return f.toFixed(1) + ' ' + u;
    }
    return f.toFixed(1) + ' PB';
  }

  /* ---------- 首次启动的静默准备（loading）与更新提示 ---------- */
  function showSetup(detail) {
    $('setupDetail').textContent = detail || '准备中…';
    $('setupMask').hidden = false;
  }

  api.on('setup.step', (p) => {
    if (p && p.detail) showSetup(p.detail);
  });
  api.on('setup.done', (p) => {
    $('setupMask').hidden = true;
    hideProgress('setupProgress');
    if (p && p.ok) {
      toast('环境已准备完成，可以开始游戏了');
    } else if (p && p.message) {
      toast('自动准备未完成：' + p.message);
    }
    // 初始化刚结束时服务可能还没完全稳定，稍等一下再复检，避免把瞬态当成异常
    setTimeout(() => runCheck(false, true), 1500);
    // 准备流程结束后才开始新手指引：否则两个遮罩会叠在一起
    setTimeout(maybeStartTour, 2400);
    // 首页「更新日志」卡需要上游最新一次提交：静默抓一次（只读，不碰按钮/提示）
    setTimeout(silentUpdateProbe, 3000);
  });
  // 界面可能比准备流程启动得晚，主动问一次状态
  (async function initSetup() {
    try {
      const st = await api.call('setup.status');
      if (st && st.running) showSetup(st.detail);
      else if (st && st.done && st.failed) toast('自动准备未完成：' + st.failed);
      // 没在准备 → 首次打开时开始新手指引（等首页体检先跑完，免得引导框住还没渲染的按钮）
      if (!(st && st.running)) setTimeout(maybeStartTour, 2400);
    } catch (e) {
      /* 忽略：准备流程不是必须的 */
      setTimeout(maybeStartTour, 2400);
    }
    // 无论准备状态如何，都静默抓一次上游最新提交给「更新日志」卡（setup.done 兜底，幂等）
    setTimeout(silentUpdateProbe, 3000);
  })();

  // 页面加载时静默抓一次「最新一次提交」供「更新日志」卡显示：只读探测（update.check），
  // 不碰 hint / 按钮 / 提示；结果只更新 lastUpdateRes 并重绘版本行与更新日志。
  // 与 checkUpdate 共用后端 update.check；并发保护用独立标志（不挡玩家手点检查更新）。
  let silentProbeBusy = false;
  async function silentUpdateProbe() {
    if (silentProbeBusy || updateBusy) return;
    silentProbeBusy = true;
    try {
      await api.call('update.check'); // 立即返回 started；结果由 update.check.done 事件回报
      const res = await onceEvent('update.check.done', 250000);
      if (res) {
        lastUpdateRes = res;
        renderVersionRows();
        renderUpdateLog();
      }
    } catch (e) {
      /* 静默失败不打扰玩家：卡里保持「尚未检查更新」 */
    } finally {
      silentProbeBusy = false;
    }
  }

  // 角标的唯一权威来源是「检查更新」的结果（has_update）。启动时后端那次静默检查是异步的，
  // 可能晚于玩家点开「更新中心」才推上来——它基于的基线那时可能已经变了，所以一旦 UI 自己
  // 查过（lastCheckHasUpdate !== null），就不再让这个可能过期的提醒去改角标。
  // 2026-10-09 业主第三轮：Hero「检查更新」按钮连同红点一起移除（检查更新收进更新中心卡），
  // 这里不再有 setUpdateBadge；lastCheckHasUpdate 只保留给 update.available 的提示去重。
  let lastCheckHasUpdate = null;
  let lastCheckNoBaseline = false; // 查过、但本机还没有更新基线（≠ 已是最新）
  // 最近一次「检查更新」的完整结果：更新中心页、更新日志卡与新手引导都要用
  let lastUpdateRes = null;
  // 启动后静默检查到服务端有更新：只给提示，下载仍由玩家自己点
  api.on('update.available', (p) => {
    const n = (p && p.commits) || 0;
    toast(n > 0 ? '服务端有 ' + n + ' 个新提交，可在「更新中心」查看' : '服务端有可用更新，可在「更新中心」查看');
  });
  api.on('selfupdate.available', (p) => {
    // 启动器的自检结果：在顶栏那条琥珀色版本条上亮角标 + 出现「更新」按钮
    if (p && p.latest) {
      setNavUpdate(true, p.latest);
      toast('启动器有新版本 ' + p.latest + '：点顶栏「更新」升级');
    }
  });
  // 「检查更新」收在「更新中心」卡（btnCheckUpdate）上（2026-10-09 业主第三轮：
  // Hero 那颗连同红点已移除），走同一份 checkUpdate。
  // 「进入更新中心」：首页更新卡上那颗文字按钮，切到「更新中心」页看版本明细。
  const goUpdate = $('btnGoUpdate');
  if (goUpdate) goUpdate.addEventListener('click', () => activateNav('update'));

  /* ---------- 应用内模态对话框（M3.1） ---------- */
  function showModal(opts) {
    $('modalTitle').textContent = opts.title || '';
    $('modalBody').textContent = opts.body || '';
    const actions = $('modalActions');
    actions.innerHTML = '';
    for (const a of opts.actions || []) {
      const btn = document.createElement('button');
      btn.className = 'btn' + (a.style ? ' ' + a.style : '');
      btn.textContent = a.text;
      // 带 key 的动作可以被 opts.slot 按名字找到 —— 「回退服务端」要用弹窗里的下拉
      // 联动禁用/点亮「回退并重新编译」那颗，没有稳定的句柄就做不到。
      if (a.key) btn.dataset.act = a.key;
      btn.addEventListener('click', async () => {
        hideModal();
        if (a.fn) {
          try { await a.fn(); } catch (e) { toast('操作失败：' + e.message); }
        }
      });
      actions.appendChild(btn);
    }
    // 正文用 textContent 写（配置/上游来的文本绝不进 innerHTML），所以交互控件走这个容器；
    // 必须在遮罩显示**之前**建好，否则打开瞬间会闪一下空框。
    const slot = $('modalSlot');
    slot.innerHTML = '';
    slot.hidden = !opts.slot;
    if (opts.slot) opts.slot(slot, actions);
    $('modalMask').hidden = false;
  }

  function hideModal() {
    $('modalMask').hidden = true;
    const slot = $('modalSlot');
    slot.innerHTML = '';
    slot.hidden = true;
    // 排队中的「服务端程序 ⇄ 启动配置」决定：上一个对话框关掉之后再弹，绝不互相顶掉
    // （见上面 showPairDecision 的 pendingPairDecision：更新/编译收尾那一刻界面上可能正开着别的框）。
    if (pendingPairDecision) {
      const next = pendingPairDecision;
      pendingPairDecision = null;
      showPairDecision(next.decision, next.mode);
    }
    // 排队中的「编译并继续 / 取消」同理：上一个对话框关掉之后再弹，绝不互相顶掉。
    if (pendingCompileGate) {
      const next = pendingCompileGate;
      pendingCompileGate = null;
      showCompileGate(next.gate, next.mode);
    }
  }

  // 点击遮罩空白处 = 取消
  $('modalMask').addEventListener('click', (e) => {
    if (e.target === $('modalMask')) hideModal();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && !$('modalMask').hidden) hideModal();
  });

  // 关闭窗口确认（环境运行中）——由 Go 守卫拦截关闭后推来
  api.on('app.confirm-close', (p) => {
    showModal({
      title: '游戏环境正在运行',
      body: '当前状态：' + ((p && p.detail) || '运行中') +
        '\n\n要同时停止游戏环境再退出吗？（选择“保持运行”则游戏继续运行，下次启动器可继续管理）',
      actions: [
        { text: '返回启动器' },
        { text: '保持运行并退出', fn: () => api.call('app.closeChoice', { choice: 'keep' }) },
        { text: '停止环境并退出', style: 'btn-red', fn: () => api.call('app.closeChoice', { choice: 'stop' }) },
      ],
    });
  });

  /* ---------- 服务端更新（v1.3：跟随上游仓库提交） ---------- */
  let updateBusy = false;

  // 注意：这里**不能**再定义一个同名的 fmtSize —— 同一作用域里同名函数声明后者覆盖前者，
  // 会把「存档」页的 GB/TB 版本悄悄换成只到 MB、且 0 字节显示空字符串的版本
  //（2026-10-04 审计发现：存档页 3 GiB 显示成 3072.0 MB、0 字节备份没有大小字段）。
  // 更新进度条也统一用上面那个（0 显示 "0 B"，不会留下 " / 3.4 MB" 这种半截文本）。

  function setUpdateButtons(show) {
    $('btnApplyUpdate').hidden = !show.apply;
    $('btnSetBaseline').hidden = !show.baseline;
  }

  // 渲染新提交列表（仅在"有更新"时展示）
  function renderUpdateList(res) {
    const list = $('updateList');
    list.innerHTML = '';
    const commits = (res && res.commits) || [];
    list.hidden = commits.length === 0;
    for (const c of commits) {
      const row = document.createElement('div');
      row.className = 'check-item';
      const dot = document.createElement('span');
      dot.className = 'ci-dot ok';
      const name = document.createElement('span');
      name.className = 'ci-name mono';
      name.textContent = c.short_sha || '';
      const val = document.createElement('span');
      val.className = 'ci-value';
      val.textContent = (c.title || '') + (c.when ? '  ·  ' + c.when : '');
      row.append(dot, name, val);
      list.appendChild(row);
    }
  }

  // 后端把 Go 的原始错误串直接抛上来，玩家读不懂 "context deadline exceeded"。
  // 只翻译最常见的三类，其余**原样保留**——把未知错误套进一个笼统说法比留着原文更糟。
  function friendlyUpdateError(e) {
    const m = String((e && e.message) || e || '');
    if (/deadline exceeded|timeout awaiting response headers|Client\.Timeout|等待结果超时/i.test(m)) {
      return '上游响应超时（更新源现在很慢或暂时不可达），过一会儿再点一次即可';
    }
    if (/no such host|dial tcp|connection refused|无法连接/i.test(m)) {
      return '连不上更新源：请检查本机网络（系统代理开着时也会走它）';
    }
    if (/\b(401|403)\b|Forbidden/i.test(m)) {
      return '更新源拒绝访问：仓库可能是私有的或已改名';
    }
    return m;
  }

  async function checkUpdate() {
    const hint = $('updateHint');
    if (updateBusy) {
      toast('更新任务进行中，请稍候');
      return;
    }
    hint.textContent = '正在检查更新…';
    $('btnCheckUpdate').disabled = true;
    setUpdateButtons({ apply: false, baseline: false });
    try {
      await api.call('update.check'); // 立即返回 started；结果由 update.check.done 事件回报
      // 必须大于后端 main.go 里 update.check 的那个 ctx 预算（4 分钟），否则前端先超时、
      // 报"等待结果超时"，把后端更有信息量的原文盖掉。
      const res = await onceEvent('update.check.done', 250000);
      lastUpdateRes = res;
      renderUpdateList(res);
      renderVersionRows();
      renderUpdateLog();
      if (!res) {
        hint.textContent = '未获得检查结果';
        return;
      }
      if (res.no_baseline) {
        hint.textContent = '尚未建立更新基线：将以上游当前版本（'
          + ((res.remote && res.remote.short_sha) || '?') + '）为起点，之后只同步新增变化';
        lastCheckHasUpdate = null;
        lastCheckNoBaseline = true;
        setUpdateButtons({ apply: false, baseline: true });
        return;
      }
      lastCheckNoBaseline = false;
      if (!res.has_update) {
        hint.textContent = '服务端已是最新（' + ((res.remote && res.remote.short_sha) || '') + '）';
        lastCheckHasUpdate = false;
        return;
      }
      let msg = '发现 ' + ((res.commits || []).length) + ' 个新提交，server/ 下 ' + ((res.files || []).length) + ' 个文件待更新';
      if (res.ignored > 0) {
        msg += '（另 ' + res.ignored + ' 个非 server 变化将被忽略）';
      }
      hint.textContent = msg;
      lastCheckHasUpdate = true;
      setUpdateButtons({ apply: true, baseline: false });
    } catch (e) {
      hint.textContent = '检查失败：' + humanUpdateError(e.message);
    } finally {
      $('btnCheckUpdate').disabled = false;
    }
  }

  // ---------- 更新失败文案（2026-10-05 业主口径）----------
  //
  // 现场：设置里的 update.branch 被写成 master（那是启动器自身仓库的分支名），服务端那两个源
  // 只有 main，于是更新页甩给玩家一句裸的「HTTP 404」。业主的硬要求是**不许裸 404**：
  // 说清"当前源没有这份清单 / 这个分支不存在、启动器已经按 主源 → 备用源 试过"，
  // 技术细节括注在后面（维护者仍能据此定位），并把能做的事指出来。
  function humanUpdateError(msg) {
    const text = String(msg == null ? '' : msg);
    const notes = [];
    if (/404|不存在|找不到/.test(text)) {
      notes.push('当前源上没有这份文件或这个分支（常见原因：分支名写错、或该源还没发布这份清单）；'
        + '启动器已经按「主源 → 备用源」的顺序试过');
    }
    if (/分支/.test(text)) {
      notes.push('服务端仓库的默认分支是 main（设置文件里的 update.branch / fallback_branch 就是它）');
    }
    if (/无法连接|超时|网络|connection|timeout/i.test(text)) {
      notes.push('网络不通或上游太慢：检查网络/代理后重试');
    }
    if (!notes.length) return text;
    return notes.join('；') + '\n（供提供者定位的原始信息：' + text + '）';
  }

  // 「检查并更新」（#btnSelfUpdate）已于 2026-10-06 按业主决策删除：它与旁边那颗只读的
  // 「检查更新」职责重叠，业主只要后者。跟着删掉的是 checkAndUpdate() 与 onceEventPayload()
  // ——后者只服务这一条路（app.selfUpdate.done 的负载没有 result 字段，所以不能复用 onceEvent）。
  // 启动器自身更新能力一点没少：顶栏版本号 / 「更新」按钮仍然走 selfupdate.check / selfupdate.apply。

  // 首次引导：以上游当前版本为基线起点（不下载文件）
  async function setBaselineNow() {
    if (updateBusy) return;
    updateBusy = true;
    $('btnSetBaseline').disabled = true;
    try {
      await api.call('update.baseline'); // 结果由 update.baseline.done 事件回报
      // onceEvent 已经把事件负载解包成 result（见 onceEvent：ok 为真时 resolve(p.result)），
      // 所以这里拿到的是 {sha,title}，**不是** {ok,result}。早期版本判 r.ok（永远 undefined），
      // 于是"建立成功"这条分支是死代码：按钮点了没有任何反馈，提示还停在"尚未建立更新基线"。
      // 超时取 130 秒：必须大于后端 update.baseline 的 ctx 预算。
      const r = await onceEvent('update.baseline.done', 130000);
      const sha = (r && r.sha) || '';
      toast('已以此为更新起点' + (sha ? '（' + String(sha).slice(0, 8) + '）' : ''));
      // 先解锁再复查：checkUpdate 开头会因为 updateBusy 直接返回（以前即使修好 r.ok 也复查不了）
      updateBusy = false;
      $('btnSetBaseline').disabled = false;
      await checkUpdate();
    } catch (e) {
      toast('建立基线失败：' + friendlyUpdateError(e));
    } finally {
      updateBusy = false;
      $('btnSetBaseline').disabled = false;
    }
  }

  async function applyUpdate() {
    if (updateBusy) {
      toast('已有更新任务在进行中');
      return;
    }
    updateBusy = true;
    setUpdateButtons({ apply: false, baseline: false });
    try {
      const r = await api.call('update.apply');
      if (r && r.started) {
        toast('已开始应用服务端更新（进度见左下日志）');
      } else {
        // 后端没接下单子又没报错：必须复位 updateBusy，否则以后每次更新都会被开头
        // 那句「已有更新任务在进行中」永久挡住。
        updateBusy = false;
      }
    } catch (e) {
      updateBusy = false;
      toast('无法开始更新：' + e.message);
      await checkUpdate();
    }
  }

  api.on('update.progress', (p) => {
    if (!p) return;
    const hint = $('updateHint');
    const label = p && p.stage === 'backup' ? '备份中' : '下载中';
    if (p && p.total > 0) {
      showProgress('updateProgress', label + ' ', p.done, p.total, false);
      hint.textContent = label + '…（百分比见下方进度条）';
    } else {
      showProgress('updateProgress', label + ' ', 0, 0, false);
      hint.textContent = '准备中…';
    }
  });

  api.on('update.done', async (p) => {
    updateBusy = false;
    hideProgress('updateProgress');
    if (p && p.ok) {
      if (p.no_change) {
        // 目标就是本地已经在的版本（回退到自己 / 已经是最新）：说清楚，别套用"变化都在 server/ 之外"
        toast('已经在所选版本上（' + String(p.sha || '').slice(0, 8) + '），无需改动');
      } else if (p.skipped) {
        toast('本次变化都在 server/ 之外，已跳过');
      } else if (p.program_ok === false) {
        // 源码已经落地、服务端程序却没跟上（编译失败 / 预编译没取回）：照实说这一句。
        // 以前这里一律报「服务端更新完成」，与同一时刻弹的「服务端程序没能更新」互相打脸。
        toast('服务端文件已更新，但服务端程序没能跟上：' +
          String(p.program_error || '未知原因').split('\n')[0] +
          '（在「更新」页点「强制编译服务端」补一次，否则会按旧程序启动）');
      } else {
        toast('服务端更新完成：新增 ' + p.added + ' / 更新 ' + p.updated + ' / 删除 ' + p.deleted);
      }
    } else {
      const msg = p && p.error ? String(p.error).split('\n')[0] : '未知错误';
      toast(msg.indexOf('已是最新') >= 0 ? msg : ('更新失败（已回滚）：' + msg));
    }
    await checkUpdate();
    await runCheck(false, true);
    // 提示行上的"已同步到 XXXX"要跟着这次动作变：读一次本地状态就够（不走网络）。
    // 版本清单不再自动重拉 —— 它只在点「回退服务端」时按需加载，那时拿到的自然是新的。
    refreshUpdateChannels().catch(() => {});
    tourResume('update.done', !!(p && p.ok));
  });

  // 更新已暂存、但要等游戏会话空闲才落地（后端 main.go 的分支：update.DecideAfterStage == QueueUntilIdle）。
  // 这条路上**不会**有 update.done —— 落地要等空闲钩子，所以必须在这里复位 updateBusy，
  // 否则以后每次点「更新服务端」都会被开头那句「更新任务进行中，请稍候」永久挡住。
  api.on('update.staged', (p) => {
    updateBusy = false;
    hideProgress('updateProgress');
    toast((p && p.detail) || '更新已暂存就绪：游戏会话空闲后自动应用（现在可以照常玩）');
  });

  /* ---------- 更新通道与版本（服务端源码仓库）----------
     用户 2026-10-04：更新页要能选通道（Release 发布版本 / Dev 默认分支的提交记录）与具体提交，
     列表从新到旧、时间在最前、默认最新。
     业主 2026-10-06 第二轮把"模式"从界面上拿掉：不再有「跟随最新」勾选框，页面上也没有版本
     下拉了 —— 要回退到哪一笔提交改到「回退服务端」的弹窗里挑。
     业主 2026-10-10 把通道切换也拿掉：界面上没有 Dev / Release 两颗按钮了，
     updateChannel 只由后端（launcher.settings.json 的 update.channel）决定，写在提示行里。
     两个动作各一颗按钮：
       「更新服务端」= 自动更新到选定通道的最新更新（follow_latest:true）；
       「回退服务端」= 弹窗里挑一笔提交回退本地源码（follow_latest:false），清单就活在那个弹窗里。
     两条路径都会在同步完成后自动重新编译服务端。 */
  let updateChannel = 'dev';       // 当前通道（后端持久化在 launcher.settings.json 的 update.channel）
  let updateRefs = [];             // 当前通道已加载的条目（用于取 ref / 标签）
  let updateRefsPage = 1;
  let updateRefsLoading = false;
  let updateRefsLoadedFor = '';    // 记住已加载的通道，避免重复请求

  // 一条版本在下拉里的文字：**提交时间放在最前面**（用户 2026-10-04 要求），
  // 之后是标记、版本名（或短 SHA）、提交标题（过长截断）。
  function versionLabel(e) {
    const tags = [];
    if (e.latest) tags.push(e.follow ? '最新·跟随分支' : '最新');
    else if (e.follow) tags.push('跟随分支');
    if (e.current) tags.push('当前');
    const when = e.when ? e.when + '  ·  ' : '';
    const head = (e.name && e.name !== '' ? e.name : (e.short_sha || ''));
    const title = (e.title || '').replace(/\s+/g, ' ').slice(0, 42);
    return when + (tags.length ? '【' + tags.join('·') + '】' : '') + head +
      (title ? '  ' + title : '');
  }

  // 哪一项对应"盘上现在这一版"：后端在清单里打 current 标记；个别情况下基线不在已加载的
  // 这一页里（例如回退到很旧的一笔），再用 baseline 的 SHA 兜一次底。找不到返回 -1。
  function currentRefIndex() {
    const i = updateRefs.findIndex((e) => e.current);
    if (i >= 0) return i;
    if (updateBaseline) {
      const j = updateRefs.findIndex((e) => e.sha === updateBaseline);
      if (j >= 0) return j;
    }
    return -1;
  }

  // 页面上的版本下拉已删（业主 2026-10-06 第二轮），清单只在「回退服务端」的弹窗里活着，
  // 所以这里不往任何常驻控件写东西：清单变了就通知那个弹窗重刷（没开就是空钩子）。
  let rollbackRerender = null;
  function renderUpdateRefs() {
    if (rollbackRerender) rollbackRerender();
  }

  let updateRefsHasMore = false;
  let updateRefsPendingReload = false; // 加载中又被要求重载（换通道）：结束后按新通道重来
  let updateDefaultBranch = '';   // 开发通道的默认分支（「更新服务端」就是跟到它的最新）
  let updateBaseline = '';        // 已同步到的那一笔 SHA（判断"选定的是被回退到的那一笔"要用）
  // 模式仍由后端持久化（launcher.settings.json 的 update.follow_latest）：「更新服务端」发
  // follow_latest:true、「回退服务端」发 false，界面上不再有勾选框去改它。留着这个值只为把
  // 提示写对 —— 2026-10-04 实测过：拿"本地是否恰好在最新提交上"推断模式会误判（落后一个提交
  // 不等于玩家放弃了跟随），所以以后端记录为准。
  let updateFollowLatest = true;
  let updateBehindLatest = false;  // 本地落后于通道最新（提示里说"可更新"）
  // 提示行的另外两半：跟随目标与已同步到的基线。它们来自 update.channels（读本地两个 json，
  // 不走网络），所以清单没加载时这一行也写得全 —— 见 renderChannelHint。
  let updateFollowRef = '';
  let updateBaselineShort = '';
  let updateRefsError = '';        // 清单最近一次加载失败的原因（写在提示行末尾）

  // 更新页的提示行。**只在清单已在手时**才追加"（共 N 项…）"，其余内容全部本地可算：
  // 版本清单是这条链上唯一慢的一步（实测 20~39s），不能再让它挡住"进页签/换通道"这两个动作。
  function renderChannelHint() {
    const hint = $('updateChannelHint');
    if (!hint) return;
    const branch = updateDefaultBranch || updateFollowRef || 'main';
    const name = updateChannel === 'release' ? 'Release · 稳定版' : ('Dev · 最新(不稳定)（' + branch + ' 提交记录）');
    const haveRefs = updateRefs.length > 0;
    const mode = updateFollowLatest
      ? (haveRefs && updateBehindLatest ? '跟随最新（本地落后于最新，点「更新服务端」）' : '跟随最新')
      : '本地回退模式';
    const base = updateBaselineShort ? ('已同步到 ' + updateBaselineShort) : '尚未建立更新基线';
    let text = name + ' ｜ ' + mode + ' ｜ 跟随目标：' + (updateFollowRef || '—') + ' ｜ ' + base;
    if (haveRefs) text += '（共 ' + updateRefs.length + ' 项' + (updateRefsHasMore ? '，可继续加载' : '') + '）';
    if (updateRefsError) text += ' ｜ 版本清单加载失败：' + updateRefsError + '（点「回退服务端」可重试）';
    hint.textContent = text;
  }

  // 更新日志卡（业主 2026-10-09 第三轮）：首页第一张卡的上半区 —— 上游**最新一次提交**。
  // 事实源 = 最近一次检查的 update.check 结果 commits[0]（short_sha / 说明 / 时间）；
  // 查过但该次没有 commit 条目时回退到远端 HEAD 的 short_sha；完全没查过时保持占位
  // 「尚未检查更新」（页面加载会由 silentUpdateProbe 静默抓一次，见初始化区）。
  function renderUpdateLog() {
    const res = lastUpdateRes;
    const c = (res && res.commits && res.commits[0]) || null;
    const latest = (c && c.short_sha) || (res && res.remote && res.remote.short_sha) || '—';
    const title = (c && c.title) || (res ? '（上游无提交说明）' : '尚未检查更新');
    const when = (c && c.when) || '—';
    const set = (id, text) => {
      const el = $(id);
      if (el) el.textContent = text;
    };
    set('updateLogLatest', latest);
    set('updateLogTitle', title);
    set('updateLogWhen', when);
  }

  // 版本行（方案A）：首页「更新中心」卡的「最新版本」与「更新中心」页的 当前通道/当前版本/最新版本
  // 都从这里写。事实源：当前版本 = 本地基线（updateBaselineShort），最新版本 = 最近一次检查得到的
  // 远端 HEAD（lastUpdateRes.remote.short_sha），没查过时先落基线，检查回来再补齐。
  function renderVersionRows() {
    const latest = (lastUpdateRes && lastUpdateRes.remote && lastUpdateRes.remote.short_sha)
      || updateBaselineShort
      || '—';
    const cur = updateBaselineShort || '—';
    const ch = updateChannel === 'release'
      ? 'Release · 稳定版'
      : ('Dev · 最新(不稳定)（' + (updateDefaultBranch || 'main') + ' 提交记录）');
    const set = (id, text) => {
      const el = $(id);
      if (el) el.textContent = text;
    };
    set('updateLatestVer', latest);
    set('updatePageLatest', latest);
    set('updatePageCurVer', cur);
    set('updatePageChannel', ch);
  }

  async function loadUpdateRefs(page) {
    if (updateRefsLoading) {
      // 正在加载时又被要求加载（典型：玩家在转圈时换了通道）：记下来等这次结束再按新通道重来。
      // 早期版本直接 return，于是新通道的请求被静默丢掉，旧通道的响应还会被贴上新通道的标题，
      // 并把 updateRefsLoadedFor 污染成新通道（之后再进本页也不重拉）。
      updateRefsPendingReload = true;
      return;
    }
    updateRefsLoading = true;
    const wantChannel = updateChannel; // 快照：响应回来时通道可能已经变了
    try {
      if (page <= 1) {
        updateRefs = [];
        updateRefsHasMore = false;
      }
      const r = await api.call('update.refs', { channel: wantChannel, page: page });
      if (wantChannel !== updateChannel) {
        // 期间玩家换了通道：丢弃这次结果，按新通道重新来过（否则列的是旧通道的条目）
        updateRefsPendingReload = true;
        return;
      }
      if (page <= 1) updateRefs = [];
      updateRefs = updateRefs.concat((r && r.entries) || []);
      updateRefsHasMore = !!(r && r.has_more);
      if (r && r.default_branch) updateDefaultBranch = r.default_branch;
      // baseline 只在第一页采纳：翻页的响应里不含基线那一项，会让"选定的是不是当前版本"
      // 判错（判成"不是"就放玩家去回退到已经在这的一版）。
      if (page <= 1 && r && r.baseline) updateBaseline = String(r.baseline);
      // 模式与"本地落后"都以后端为准（见 updateFollowLatest 的注释）。只在第一页采纳
      // behind_latest：翻第 2 页时响应里不含基线那一项，会把"落后"误清成"已最新"。
      updateFollowLatest = !(r && r.follow_latest === false);
      if (page <= 1) updateBehindLatest = !!(r && r.behind_latest);
      updateRefsPage = page;
      updateRefsLoadedFor = wantChannel;
      renderUpdateRefs(); // 弹窗开着的话让它重刷清单（没开就是空钩子）
      if (r && r.follow_ref) updateFollowRef = String(r.follow_ref);
      if (r && r.baseline) updateBaselineShort = String(r.baseline).slice(0, 8);
      updateRefsError = '';
      renderChannelHint();
    } catch (e) {
      // 加载失败必须把内存状态一起清干净：清单空着时「回退服务端」弹窗里没有可选项，
      // 而不是让 Number('') === 0 静默取 updateRefs[0]（本通道最新那笔）去回退。
      updateRefs = [];
      updateRefsHasMore = false;
      updateRefsPage = 1;
      updateBaseline = '';
      updateRefsLoadedFor = ''; // 允许重新打开本页时重拉（否则清单会一直停在失败态）
      updateRefsError = e.message;
      renderUpdateRefs();
      renderChannelHint(); // 失败原因写在提示行里，但通道那几段照旧留着（别把整行换成一句错误）
    } finally {
      updateRefsLoading = false;
      if (updateRefsPendingReload) {
        updateRefsPendingReload = false;
        loadUpdateRefs(1).catch(() => {});
      }
    }
  }

  // 进「更新」页签时只读本地状态：update.channels 读的是 launcher.settings.json 与
  // update-state.json，一次文件读就够，不走网络。
  //
  // 这里**不再**加载版本清单 —— 那条请求实测 20~39 秒（Release 通道要串标签、发布分支与每条分支的
  // 提交，gitgud.io 单次往返就要 2~30s），过去挂在"进页签"和"换通道"上，那一片长时间停在
  // "正在加载版本清单…"，业主 2026-10-06 报的"切换 Dev 和 Release 会导致窗口卡死"就是这个观感。
  // 清单现在只有「回退服务端」的弹窗要用，改成点它的时候按需加载（showRollbackDialog）。
  async function refreshUpdateChannels() {
    try {
      const r = await api.call('update.channels');
      updateChannel = (r && r.channel) || 'dev';
      if (r && typeof r.follow_latest === 'boolean') updateFollowLatest = r.follow_latest;
      updateFollowRef = String((r && r.follow_ref) || (r && r.ref) || '');
      updateBaselineShort = (r && r.baseline) ? String(r.baseline).slice(0, 8) : '';
      renderChannelHint();
      renderVersionRows();
    } catch (e) {
      const hint = $('updateChannelHint');
      if (hint) hint.textContent = '读取更新通道失败：' + e.message;
    }
  }

  // 两个动作共用一条流程：mode='follow' = 「更新服务端」（同步到当前通道最新）；
  // 两个动作各自一颗按钮、同时在场：点哪颗就是哪个动作，不再由勾选状态推断。
  //   「更新服务端」= 自动更新到选定通道的最新更新（follow_latest:true）；
  //   「回退服务端」= 在弹窗里挑一笔提交，把本地源码回退到它（follow_latest:false）。
  async function switchVersion(mode) {
    if (updateBusy) {
      toast('更新任务进行中，请稍候');
      return;
    }
    const channelName = updateChannel === 'release'
      ? 'Release · 稳定版'
      : ('Dev · 最新(不稳定)（' + (updateDefaultBranch || 'main') + ' 提交记录）');
    const fallbackBranch = updateDefaultBranch || 'main';

    if (mode !== 'rollback') {
      showModal({
        title: '更新服务端',
        body: '将自动更新到选定分支的最新更新：\n' + channelName +
          '\n\n同步完成后自动编译服务端程序（后端 cmd/launcher/syncbuild.go 的 applyStaged 收尾会调' +
          'ensureServerProgram：编译环境可用就编，编出来就把 server_binary 切过去）；' +
          '之后继续跟随该通道的最新。\n\n' +
          '没建立过更新基线也不要紧：这一步会先把当前状态记为起点，然后**在同一次点击里**继续同步' +
          '（后端 update.CheckForSync 的 SyncToLatest 分支），不需要先单独点「以此为起点」。\n\n' +
          '请先退出游戏（环境运行中无法操作）。要继续吗？',
        actions: [
          { text: '取消' },
          {
            text: '更新并编译', style: 'btn-amber',
            fn: async () => {
              updateBusy = true;
              setUpdateButtons({ apply: false, baseline: false });
              try {
                // 后端 update.switch 收到 follow_latest:true 后按 action=follow
                // 走 runServerUpdate → CheckForSync(SyncToLatest)，并在落地后自动触发编译。
                await api.call('update.switch', { channel: updateChannel, follow_latest: true });
                toast('已开始同步到最新（进度见右侧日志；完成后会自动编译服务端）');
              } catch (e) {
                updateBusy = false;
                toast('无法同步到最新：' + e.message);
              }
            },
          },
        ],
      });
      return;
    }
    showRollbackDialog(fallbackBranch);
  }

  // 「回退服务端」的弹窗：版本清单从页面上搬进来了（业主 2026-10-06 第二轮）。
  //
  // 确认按钮**默认置灰** —— 选中的就是盘上这一版时，回退什么内容都不改，却会白跑一趟同步
  // 加一次编译；只有选到别的一笔才点亮。
  // 弹窗开着的时候清单被重拉/翻页（loadUpdateRefs → renderUpdateRefs → rollbackRerender），
  // 重刷选项并保住已选中的那一项；钩子自己检查节点还在不在文档里，所以关掉弹窗不必额外清理。
  function showRollbackDialog(fallbackBranch) {
    let sel = null;
    let note = null;
    let confirm = null;
    let slotLabel = null;
    let picked = 0;

    const sync = () => {
      const cur = currentRefIndex(); // 每次现算：清单可能是弹窗打开之后才回来的
      const v = sel.value;
      // 空串与 __more__ 都必须当成"没选"：Number('') === 0 会把"什么都没选"当成选了最新那笔。
      if (v === '' || v === '__more__') {
        note.textContent = updateRefsError ? ('版本清单加载失败：' + updateRefsError) : '请先选一笔要回退到的版本。';
        confirm.disabled = true;
        return;
      }
      if (Number(v) === cur) {
        note.textContent = '这一笔就是当前已同步的版本，无需回退。';
        confirm.disabled = true;
        return;
      }
      note.textContent = '将回退到：' + versionLabel(updateRefs[Number(v)]);
      confirm.disabled = false;
    };

    const fill = () => {
      sel.innerHTML = '';
      if (slotLabel) slotLabel.textContent = '选择要回退到的版本（从新到旧，共 ' + updateRefs.length + ' 项）';
      updateRefs.forEach((e, i) => {
        const o = document.createElement('option');
        o.value = String(i);
        o.textContent = versionLabel(e);
        sel.appendChild(o);
      });
      if (updateRefsHasMore) {
        const more = document.createElement('option');
        more.value = '__more__';
        more.textContent = '……加载更多（更旧的版本）';
        sel.appendChild(more);
      }
      if (picked >= updateRefs.length) picked = updateRefs.length - 1;
      if (picked < 0) picked = 0;
      if (updateRefs.length === 0) {
        // 清单还没回来（或加载失败）：下拉里放一个空值占位项，sync() 会把确认键按住。
        const ph = document.createElement('option');
        ph.value = '';
        ph.textContent = updateRefsError ? '清单加载失败' : '正在加载版本清单…';
        sel.appendChild(ph);
      } else {
        sel.value = String(picked);
      }
      sync();
    };

    rollbackRerender = () => {
      if (!sel || !document.body.contains(sel)) { rollbackRerender = null; return; }
      fill();
    };

    const cur = currentRefIndex();
    picked = cur >= 0 ? cur : 0;

    showModal({
      title: '回退服务端',
      body: '回退会把本地 server/ 下的源码恢复成所选那一笔提交的内容：该提交之后新增的文件会被删除，' +
        '被改动的文件恢复成那一版（被覆盖的文件先备份），随后自动重新编译服务端程序。\n' +
        '跟随目标不变（仍是 ' + fallbackBranch + '），所以之后照旧点「更新服务端」就能再往前走回最新。\n\n' +
        '请先退出游戏（环境运行中无法操作）。',
      slot: (slot, actions) => {
        slotLabel = document.createElement('div');
        slotLabel.className = 'modal-slot-label';
        sel = document.createElement('select');
        sel.className = 'modal-select';
        note = document.createElement('div');
        note.className = 'modal-slot-note';
        slot.appendChild(slotLabel);
        slot.appendChild(sel);
        slot.appendChild(note);
        confirm = actions.querySelector('[data-act="rollback"]');
        sel.addEventListener('change', async () => {
          if (sel.value === '__more__') {
            await loadUpdateRefs(updateRefsPage + 1); // 回来由 rollbackRerender 重刷
            return;
          }
          picked = Number(sel.value);
          sync();
        });
        fill();
      },
      actions: [
        { text: '取消', fn: () => { rollbackRerender = null; } },
        {
          text: '回退并重新编译', style: 'btn-amber', key: 'rollback',
          fn: async () => {
            const e = updateRefs[Number(sel.value)];
            if (!e) return; // sync() 已把没选的情况置灰，这里只是不依赖它
            rollbackRerender = null;
            // 纯提交用 SHA；标签/分支用名字（都能作为 ref 解析）
            const ref = e.kind === 'commit' ? (e.sha || e.name) : (e.name || e.sha);
            const target = e.name || e.short_sha || '';
            updateBusy = true;
            setUpdateButtons({ apply: false, baseline: false });
            try {
              await api.call('update.switch', {
                channel: updateChannel, ref: ref, label: target, follow_latest: false,
              });
              toast('已开始回退到 ' + target + '（进度见右侧日志）');
            } catch (err) {
              updateBusy = false;
              toast('无法回退：' + err.message);
            }
          },
        },
      ],
    });

    // 清单不在手就现在去拉，但**不等它**：框立刻就在，里面先写"正在加载版本清单…"，
    // 回来由 rollbackRerender 填上。等它回来才开框的话，Dev 通道要点完 20~39 秒才有反应，
    // 等于把刚从"进页签/换通道"上摘掉的那个"看着像卡死"又搬回这颗按钮上。
    if (updateRefs.length === 0) loadUpdateRefs(1).catch(() => {});
  }

  // 通道切换的两颗按钮已删（业主 2026-10-10）：updateChannel 只从 update.channels 读一次，
  // 界面上没有第二条路径会改它，所以下面这两颗动作按钮不必再防"点一半通道变了"。
  $('btnUpdateServer').addEventListener('click', () => switchVersion('follow'));
  $('btnRollbackServer').addEventListener('click', () => switchVersion('rollback'));

  $('btnCheckUpdate').addEventListener('click', checkUpdate);
  $('btnApplyUpdate').addEventListener('click', applyUpdate);
  $('btnSetBaseline').addEventListener('click', setBaselineNow);
  // 「检查并更新」（#btnSelfUpdate）的绑定已删除（业主 2026-10-06）：那个按钮连同
  // checkAndUpdate() 一起下线，更新页只剩下只读的「检查更新」这条路。
  // 手动清理缓存：与"构建/更新之后自动清理"同一条规则（用户 2026-10-04）。
  // 只清可再生缓存；存档、设置、客户端与 bin/ 下的程序本体都不动。
  // 两个入口共用本函数：「快捷」页的按钮，以及「开发者」页的「缓存清理」行。
  async function cleanCaches() {
    try {
      const r = await api.call('cache.clean');
      const human = (r && r.freed_human) || '0 MB';
      const removed = (r && r.removed) || [];
      const devState = $('devCacheState');
      if (removed.length) {
        toast('已清理缓存，释放 ' + human);
        appendLog({ level: 'ok', text: '已清理缓存：' + removed.join('、') + '（' + human + '）' });
        if (devState) devState.textContent = '已清理 ' + removed.length + ' 项，释放 ' + human;
      } else {
        toast('缓存已经很干净了，没有需要清理的内容');
        if (devState) devState.textContent = '没有需要清理的内容';
      }
    } catch (e) {
      toast('清理缓存失败：' + e.message);
    }
  }

  $('btnCleanCache').addEventListener('click', cleanCaches);
  $('btnDevCleanCache').addEventListener('click', cleanCaches);
  // 行末的「强制编译服务端」（2026-09-23 起就在这个位置）：更新换的是源码，盘上的服务端程序还是旧的。
  // 更新成功后启动器会自动编一遍；失败、或玩家自己动过源码时，就在这里强制编译一次
  // （业主 2026-10-06：「编译按钮是无论如何都触发一次编译」——不做自我评估、也不改用预编译程序）。
  $('btnUpdateRebuild').addEventListener('click', () => rebuildServer());
  // 首页「快捷操作」卡的两颗新按钮（业主 2026-10-09 第三轮）：真实动作，非预演 ——
  // 与更新中心页的强制编译、开发者页的重建内层 PVF 走同一份函数、同一个 RPC。
  $('btnQuickRebuild').addEventListener('click', () => rebuildServer());
  $('btnQuickRegenPVF').addEventListener('click', () => regenerateInnerPVF());

  /* ---------- 启动器自身更新（v1.2，从独立发布仓库拉取）---------- */
  // 界面在顶栏右侧（2026-09-23 从「设置」页挪出来，2026-10-04 从左侧导航底部挪到顶栏）：
  // 平时只显示版本号，点它就手动检查更新；后端启动时会静默自检一次，
  // 发现新版本就在这里亮角标 + 出现「更新」按钮。
  let selfState = 'idle'; // idle | has-update | busy
  let selfCurrent = '';

  function setNavVersionText(text) {
    const el = $('btnNavVersion');
    if (!el) return;
    el.textContent = text;
    // 文字一旦被改写就说明"下载中"那段结束了：顺手把细进度线收掉（见 setNavProgress）。
    el.style.removeProperty('--nav-p');
    el.classList.remove('nav-ver-busy', 'nav-ver-sweep');
  }

  // setNavProgress 画顶栏版本胶囊底下那条细进度线（整条 .progress 放不进 30px 的顶栏）。
  // pct 为 0~100 的百分比；传 null 表示拿不到总量 → 换成循环扫条；两者都由 setNavVersionText 收尾。
  function setNavProgress(pct) {
    const el = $('btnNavVersion');
    if (!el) return;
    el.classList.add('nav-ver-busy');
    if (pct === null || pct === undefined) {
      el.classList.add('nav-ver-sweep');
      el.style.removeProperty('--nav-p');
      return;
    }
    el.classList.remove('nav-ver-sweep');
    el.style.setProperty('--nav-p', String(Math.max(0, Math.min(100, pct))));
  }

  // 角标 + 「更新」按钮的显隐与提示语。函数声明会被提升：启动时的
  // selfupdate.available 事件（上面那段）也能直接调用它。
  function setNavUpdate(on, latest) {
    const badge = $('navUpdateBadge');
    const btn = $('btnNavUpdate');
    if (badge) {
      badge.hidden = !on;
      badge.title = latest ? ('新版本 ' + latest) : '有新版本';
    }
    if (btn) btn.hidden = !on;
    // 有新版本时整块卡片换色（青 → 琥珀），不用点也知道"这里有东西可更新"
    const foot = $('navFoot');
    if (foot) foot.classList.toggle('has-update', !!on);
    const ver = $('btnNavVersion');
    if (ver) {
      ver.title = on
        ? ('有新版本' + (latest ? ' ' + latest : '') + '，点「更新」升级（当前 ' + (selfCurrent || '—') + '）')
        : '点击检查启动器更新';
    }
  }

  async function checkSelfUpdate() {
    if (selfState === 'busy') return;
    const ver = $('btnNavVersion');
    selfState = 'busy';
    if (ver) ver.disabled = true;
    setNavVersionText('检查中…');
    try {
      await api.call('selfupdate.check'); // 结果由 selfupdate.check.done 事件回报
      const st = await onceEvent('selfupdate.check.done', 40000);
      if (st && st.current) selfCurrent = st.current;
      if (st && st.has_update) {
        selfState = 'has-update';
        setNavVersionText('v' + selfCurrent);
        setNavUpdate(true, st.latest);
        toast('启动器有新版本 ' + st.latest + '（当前 ' + st.current + '）：点顶栏「更新」');
      } else {
        selfState = 'idle';
        setNavVersionText('v' + selfCurrent);
        setNavUpdate(false);
        toast('启动器已是最新版本');
      }
    } catch (e) {
      selfState = 'idle';
      setNavVersionText('v' + selfCurrent);
      toast('检查更新失败：' + humanUpdateError(e.message));
    } finally {
      if (ver) ver.disabled = false;
    }
  }

  function applySelfUpdate() {
    if (selfState === 'busy') return;
    selfState = 'busy';
    setNavVersionText('准备中…');
    api.call('selfupdate.apply').catch((e) => {
      selfState = 'idle';
      setNavVersionText('v' + (selfCurrent || '—'));
      toast('更新失败：' + humanUpdateError(e.message));
    });
  }

  api.on('selfupdate.progress', (p) => {
    if (!p) return;
    // 顶栏那条只有 30px 高，放不下整条进度条：百分比写在版本号的位置上（"下载 42%"），
    // 条形做成版本号底下一条 2px 细线（setNavProgress）。先改文字再画线——setNavVersionText
    // 会把上一条线收掉，顺序反了线就没了。字节数见左下日志。
    setNavVersionText(p.total > 0
      ? '下载 ' + Math.min(100, Math.floor((p.done / p.total) * 100)) + '%'
      : '下载中…');
    setNavProgress(p.total > 0 ? (p.done / p.total) * 100 : null);
  });

  // 精简整合包补下载编译工具链（Go 工具链 / 依赖缓存）与编译阶段：显示在准备遮罩里
  api.on('tools.progress', (p) => {
    if (!p) return;
    const prefix = p.name ? p.name + ' ' : '';
    if (!(p.total > 0)) {
      // 解压等没有百分比的阶段：换成循环动画条，别让它停在 100% 看着像卡死
      showIndeterminate('setupProgress', prefix + '正在解压…');
      return;
    }
    showProgress('setupProgress', prefix + '下载中 ', p.done, p.total, true);
  });
  api.on('tools.stage', (p) => {
    if (p && p.stage === 'build') showIndeterminate('setupProgress', '编译服务端程序…');
    if (p && p.stage === 'pvf') showIndeterminate('setupProgress', '生成内层 PVF…');
  });

  api.on('selfupdate.done', (p) => {
    if (p && p.ok) {
      setNavVersionText('已更新');
      if (p.restarting) {
        // 后端正在自动重启（新 exe 必须重新启动才生效）：只提示一句，不再弹窗问"是否现在重启"
        toast('启动器已更新到 ' + (p.version || '新版本') + '，正在自动重启…');
        return;
      }
      showModal({
        title: '更新完成',
        body: '启动器已更新到 ' + (p.version || '新版本') + '，重启后生效。\n\n是否现在重启？',
        actions: [
          { text: '稍后手动重启' },
          { text: '立即重启', style: 'btn-amber', fn: () => api.call('selfupdate.restart').catch(() => {}) },
        ],
      });
    } else {
      selfState = 'idle';
      setNavVersionText('v' + (selfCurrent || '—'));
      toast('更新失败：' + ((p && p.error) || '未知错误'));
    }
  });

  // 版本号 = 手动检查更新；「更新」按钮只在确实有新版本时出现（由 setNavUpdate 控制）
  $('btnNavVersion').addEventListener('click', checkSelfUpdate);
  $('btnNavUpdate').addEventListener('click', applySelfUpdate);

  /* ---------- 新手指引（首次打开时的操作巡览） ---------- */
  // 用户决策 2026-09-23：第一次打开时按「更新启动器 → 选择游戏程序 → 初始化数据库 → 更新服务端
  // → 重新编译 → 开始游戏」带玩家走一遍（很多玩家拿到启动器时它已经落后了，索性一次带到位）。
  //
  // 表现：整屏变暗 + 只高亮目标元素 + 旁边浮出气泡，点一次走一步；需要玩家真动作的步骤
  //（初始化 / 更新服务端 / 重新编译）会把引导先收起来、等动作做完再自动继续。
  //
  // 状态记在启动器设置里（config.setOnboardingDone）：走过或跳过都不再自动弹，
  // 「说明」页可以重新播放。程序重启（例如自更新后自动重启）时不会记录状态 → 会接着引导。
  const TOUR_TOP = 46; // 遮罩从标题栏下沿开始：窗口的最小化/关闭按钮始终可用（方案A 标题栏 46px）
  const tour = { active: false, i: 0, steps: [], waiting: null, els: null };
  let tourStarted = false;
  let onboardingDone = true; // 缺省 true：读不到配置时不打扰玩家

  function tourEls() {
    if (tour.els) return tour.els;
    const layer = document.createElement('div');
    layer.className = 'tour-layer';
    const mk = (cls) => {
      const d = document.createElement('div');
      d.className = cls;
      layer.appendChild(d);
      return d;
    };
    const blocks = [mk('tour-block'), mk('tour-block'), mk('tour-block'), mk('tour-block')];
    const ring = mk('tour-ring');
    const tip = document.createElement('div');
    tip.className = 'tour-tip';
    const step = document.createElement('div');
    step.className = 'tour-step';
    const title = document.createElement('div');
    title.className = 'tour-title';
    const body = document.createElement('div');
    body.className = 'tour-body';
    const actions = document.createElement('div');
    actions.className = 'tour-actions';
    tip.append(step, title, body, actions);
    layer.appendChild(tip);
    layer.hidden = true;
    document.body.appendChild(layer);
    window.addEventListener('resize', () => { if (tour.active) tourPlace(); });
    tour.els = { layer, blocks, ring, tip, step, title, body, actions };
    return tour.els;
  }

  // 把四块遮罩摆成"中间一个洞"，并在洞边上画高亮框（位置用视口坐标，遮罩自身从 TOUR_TOP 起）
  function tourPlace() {
    const el = tourEls();
    const cur = tour.steps[tour.i];
    const target = cur && cur.target ? cur.target() : null;
    const W = window.innerWidth;
    const H = window.innerHeight - TOUR_TOP;
    const pad = 6;
    let hole;
    if (target && target.getBoundingClientRect().width > 0) {
      const r = target.getBoundingClientRect();
      hole = { x: r.left - pad, y: r.top - TOUR_TOP - pad, w: r.width + pad * 2, h: r.height + pad * 2 };
    } else {
      hole = { x: W / 2, y: H / 2, w: 0, h: 0 };
    }
    const [top, bottom, left, right] = el.blocks;
    top.style.cssText = 'left:0;top:0;width:' + W + 'px;height:' + Math.max(0, hole.y) + 'px';
    bottom.style.cssText = 'left:0;top:' + (hole.y + hole.h) + 'px;width:' + W +
      'px;height:' + Math.max(0, H - (hole.y + hole.h)) + 'px';
    left.style.cssText = 'left:0;top:' + hole.y + 'px;width:' + Math.max(0, hole.x) + 'px;height:' + hole.h + 'px';
    right.style.cssText = 'left:' + (hole.x + hole.w) + 'px;top:' + hole.y + 'px;width:' +
      Math.max(0, W - (hole.x + hole.w)) + 'px;height:' + hole.h + 'px';
    if (hole.w > 0) {
      el.ring.style.display = '';
      el.ring.style.left = hole.x + 'px';
      el.ring.style.top = hole.y + 'px';
      el.ring.style.width = hole.w + 'px';
      el.ring.style.height = hole.h + 'px';
    } else {
      el.ring.style.display = 'none';
    }
    // 气泡：优先放在目标下方，放不下就放上方；没有目标时居中
    const tipW = 320;
    const tipH = el.tip.offsetHeight || 150;
    let tx, ty;
    if (hole.w > 0) {
      tx = Math.min(Math.max(8, hole.x + hole.w / 2 - tipW / 2), Math.max(8, W - tipW - 8));
      ty = hole.y + hole.h + 12;
      if (ty + tipH > H - 8) ty = Math.max(8, hole.y - tipH - 12);
    } else {
      tx = Math.max(8, (W - tipW) / 2);
      ty = Math.max(8, (H - tipH) / 2);
    }
    el.tip.style.left = tx + 'px';
    el.tip.style.top = ty + 'px';
  }

  function tourNext() {
    if (!tour.active) return;
    tour.i += 1;
    if (tour.i >= tour.steps.length) return endTour(true);
    return renderTourStep();
  }

  function renderTourStep() {
    const el = tourEls();
    const cur = tour.steps[tour.i];
    if (!cur) return endTour(true);
    if (cur.prepare) cur.prepare();
    const view = cur.view ? cur.view() : {
      title: cur.title || '',
      body: cur.body || '',
      icon: cur.icon || '',
      buttons: [{ text: '下一步', primary: true, run: tourNext }],
    };
    el.step.textContent = '新手指引 ' + (tour.i + 1) + ' / ' + tour.steps.length;
    el.title.textContent = view.title || '';
    // 正文用 textContent 渲染（保留 \n 与缩进，不做 HTML 解析）；需要警示图标时把
    // sprite 里的 svg 作为行内子节点插到文字前面，而不是在文案里塞 emoji。
    el.body.replaceChildren();
    if (view.icon) el.body.appendChild(icoNode(view.icon, 'ico-warn'));
    el.body.appendChild(document.createTextNode(view.body || ''));
    el.actions.innerHTML = '';
    (view.buttons || []).forEach((b) => {
      const btn = document.createElement('button');
      btn.className = 'btn btn-mini' + (b.primary ? ' tour-primary' : '');
      btn.textContent = b.text;
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        btn.disabled = true;
        try {
          await b.run();
        } finally {
          if (tour.active) btn.disabled = false;
        }
      });
      el.actions.appendChild(btn);
    });
    const sp = document.createElement('div');
    sp.className = 'spacer';
    el.actions.appendChild(sp);
    const skip = document.createElement('button');
    skip.className = 'tour-skip';
    skip.textContent = '跳过引导';
    skip.addEventListener('click', () => endTour(true));
    el.actions.appendChild(skip);
    el.layer.hidden = false;
    tourPlace();
  }

  function startTour(from) {
    tour.steps = buildTourSteps();
    tour.i = from || 0;
    tour.waiting = null;
    tour.active = true;
    tourEls().layer.hidden = false;
    renderTourStep();
  }

  async function endTour(done) {
    if (!tour.active) return;
    tour.active = false;
    tour.waiting = null;
    tourEls().layer.hidden = true;
    if (!done) return;
    onboardingDone = true;
    try {
      await api.call('config.setOnboardingDone', { done: true });
      toast('新手指引结束：以后随时可以到「说明」页重新播放');
    } catch (e) {
      /* 记不住状态不影响使用，下次打开会再演示一遍 */
    }
  }

  // 需要玩家真动作的步骤：先把引导收起来（初始化/编译有自己的进度弹窗与日志，叠在一起会乱），
  // 事件回来后自动继续。
  function tourPause(text) {
    if (!tour.active) return;
    tourEls().layer.hidden = true;
    if (text) toast(text);
  }

  function tourResume(event, ok) {
    if (!tour.active || tour.waiting !== event) return;
    tour.waiting = null;
    tourEls().layer.hidden = false;
    if (ok) tourNext();
    else renderTourStep(); // 失败：停在原地，玩家可以再试一次或跳过
  }

  // 玩家自己把当前步骤的事做完了（例如刚选完客户端）：按新状态重画这一屏
  function tourSync() {
    if (!tour.active) return;
    renderTourStep();
  }

  // 界面被其它流程重绘过（体检、配置刷新）时只重算高亮位置，不动当前步骤内容
  function tourReflow() {
    if (!tour.active) return;
    const el = tourEls();
    if (!el.layer.hidden) tourPlace();
  }

  // 首次打开时才开始（环境准备流程结束后调用，避免与准备遮罩叠在一起）
  function maybeStartTour() {
    if (tourStarted || tour.active || onboardingDone) return;
    tourStarted = true;
    startTour(0);
  }

  function buildTourSteps() {
    return [
      // 第 1 步：启动器自身的版本（玩家拿到整合包时启动器常常已经落后）
      {
        name: 'update-launcher',
        prepare: () => { activateNav('home'); activateTab('status'); },
        target: () => $('navFoot'),
        view: () => {
          const has = !$('btnNavUpdate').hidden;
          if (has) {
            return {
              title: '第 1 步 · 先把启动器更新到最新',
              body: '检测到启动器有新版本（当前 v' + (selfCurrent || '—') + '）。\n' +
                '点下面的按钮就会下载并自动重启；重启后会接着这个引导继续。',
              buttons: [
                { text: '立即更新（自动重启）', primary: true, run: () => applySelfUpdate() },
                { text: '稍后再说', run: tourNext },
              ],
            };
          }
          return {
            title: '第 1 步 · 启动器版本',
            body: '当前已是最新版本 v' + (selfCurrent || '—') + '。\n' +
              '左上这块黄色卡片就是启动器版本：以后有新版时它会亮红色角标并出现「更新」按钮，点一下即可升级。',
            buttons: [{ text: '下一步', primary: true, run: tourNext }],
          };
        },
      },
      // 第 2 步：游戏程序（选一次就记住）
      {
        name: 'pick-client',
        prepare: () => { activateNav('home'); activateTab('status'); },
        target: () => document.querySelector('[data-guide-action="pickClient"]') || $('btnPickClient'),
        view: () => {
          const dir = storeInfo.clientDir || '';
          if (dir) {
            return {
              title: '第 2 步 · 游戏程序已选好',
              body: '当前：' + dir + '\n以后要换客户端，到「设置」页点「更换…」即可。',
              buttons: [{ text: '下一步', primary: true, run: tourNext }],
            };
          }
          return {
            title: '第 2 步 · 选择游戏程序',
            body: '先告诉启动器游戏装在哪：点下面的按钮，选中游戏目录里的 DFO.exe（选一次就会记住）。',
            buttons: [
              { text: '选择 DFO.exe…', primary: true, run: () => pickClientDir() },
              { text: '下一步', run: tourNext },
            ],
          };
        },
      },
      // 第 3 步：初始化数据库（首页引导卡片里那个按钮；已就绪时只做说明）
      {
        name: 'init-store',
        prepare: () => { activateNav('home'); activateTab('status'); },
        target: () => document.querySelector('[data-guide-action="init"]') ||
          document.querySelector('[data-guide-action="repair"]'),
        view: () => {
          if (storeInfo.state === 'ready') {
            return {
              title: '第 3 步 · 数据库已经就绪',
              body: '这份整合包已经初始化过了（存档在 runtime\\storage\\pgdata），这一步不用做。\n' +
                '想备份存档就去左侧导航里的「存档管理」。',
              buttons: [{ text: '下一步', primary: true, run: tourNext }],
            };
          }
          const conflict = storeInfo.state === 'conflict';
          const stale = storeInfo.state === 'stale';
          return {
            title: '第 3 步 · 初始化数据库',
            icon: '#i-warn',
            body: '第一次玩要先初始化本地数据库（约 10–30 秒）：角色、背包、进度都存在它里面。\n' +
              '只需做一次，以后点「开始游戏」会自动带起来。\n' +
              '千万别手动删 runtime\\storage 目录——那是你的存档。',
            buttons: [
              {
                text: conflict ? '修复并初始化' : stale ? '清理残留并初始化' : '开始初始化',
                primary: true,
                run: () => {
                  tour.waiting = 'store.init.done';
                  initStore(conflict);
                  tourPause('正在初始化，完成后引导会自动继续…');
                },
              },
              { text: '稍后自己弄', run: tourNext },
            ],
          };
        },
      },
      // 第 4 步：更新服务端（只替换 server 目录，不动存档）
      {
        name: 'update-server',
        prepare: () => { activateNav('home'); activateTab('update'); },
        target: () => $('btnCheckUpdate'),
        view: () => {
          if (!lastUpdateRes || lastCheckHasUpdate === null) {
            return {
              title: '第 4 步 · 更新服务端',
              body: '启动器会跟着上游仓库同步服务端代码（只替换 server 目录，不动你的存档）。\n' +
                '先点「检查更新」看看有没有新内容。',
              buttons: [
                { text: '检查更新', primary: true, run: async () => { await checkUpdate(); renderTourStep(); } },
                { text: '跳过这步', run: tourNext },
              ],
            };
          }
          if (lastCheckNoBaseline) {
            return {
              title: '第 4 步 · 先建立更新基线',
              body: '本机还没有"从哪个版本开始跟随"的记录，所以现在无法判断有没有更新。\n' +
                '点「以此为起点」把上游当前版本记下来，之后启动器就只同步新增变化（不会覆盖你的存档）。',
              buttons: [
                { text: '以此为起点', primary: true, run: async () => { await setBaselineNow(); renderTourStep(); } },
                { text: '跳过这步', run: tourNext },
              ],
            };
          }
          if (!lastCheckHasUpdate) {
            return {
              title: '第 4 步 · 服务端已是最新',
              body: '没有新的服务端更新（当前基线 ' +
                ((lastUpdateRes.remote && lastUpdateRes.remote.short_sha) || '') + '）。\n以后想检查就点「检查更新」。',
              buttons: [{ text: '下一步', primary: true, run: tourNext }],
            };
          }
          return {
            title: '第 4 步 · 应用服务端更新',
            body: '发现 ' + ((lastUpdateRes.commits || []).length) + ' 个新提交，server/ 下 ' +
              ((lastUpdateRes.files || []).length) + ' 个文件待更新。\n' +
              '更新只替换服务端代码，你的存档不会被动。',
            buttons: [
              {
                text: '应用更新',
                primary: true,
                run: () => {
                  tour.waiting = 'update.done';
                  applyUpdate();
                  tourPause('正在更新服务端（进度见左下日志），完成后引导会自动继续…');
                },
              },
              { text: '先不更新', run: tourNext },
            ],
          };
        },
      },
      // 第 5 步：重新编译（更新换的是源码，盘上的程序还是旧的）
      {
        name: 'rebuild',
        prepare: () => { activateNav('update'); },
        target: () => $('btnUpdateRebuild'),
        view: () => ({
          title: '第 5 步 · 强制编译服务端',
          body: '更新换的只是源代码，盘上的服务端程序还是旧的——强制编译本地服务端为 exe 才会生效' +
            '（更新成功后启动器会自动编一遍，通常这一步你什么都不用做）。\n' +
            '如果编译失败、或你自己改过源码，点这个按钮再编一次即可（它无论如何都会真的编一遍，' +
            '不做"能不能编"的自我评估）；首次编译可能要几分钟（要先下载编译环境，' +
            '下载在后台进行、不占界面，进度显示在卡片与运行日志之间那条横幅上）。',
          buttons: [
            {
              text: '强制编译服务端',
              primary: true,
              run: () => {
                tour.waiting = 'server.rebuild.done';
                rebuildServer();
                tourPause('正在编译，完成后引导会自动继续…');
              },
            },
            { text: '跳过这步', run: tourNext },
          ],
        }),
      },
      // 第 6 步：开始游戏（日常入口）
      {
        name: 'start',
        prepare: () => { activateNav('home'); },
        target: () => $('btnStart'),
        view: () => ({
          title: '第 6 步 · 开始游戏',
          body: '以后就点它：启动器会依次拉起 数据库 → 缓存 → 服务端 → 客户端。\n' +
            '关掉游戏窗口后，服务端会自动停止（不必记得点「停止游戏」）。\n\n' +
            '服务端有新提交时，首页那颗「检查更新」会亮一个红点；日常检查/更新都在这张卡上。\n\n' +
            '左侧导航是全部入口：存档管理、扩展中心、MOD 工具、设置、开发者、帮助说明。\n' +
            'Hero 区右边是常驻动作：GM 工具（开独立窗口）、仅启动服务端、检查更新。\n' +
            '顶栏那条琥珀色 = 启动器自身更新；底部是可展开的运行日志（所有页面都能看）。',
          buttons: [{ text: '完成引导', primary: true, run: () => endTour(true) }],
        }),
      },
    ];
  }

  const btnReplayTour = $('btnReplayTour');
  if (btnReplayTour) {
    btnReplayTour.addEventListener('click', () => {
      activateNav('home');
      startTour(0);
    });
  }

  /* ---------- 扩展：按键连发 ---------- */
  const afState = { cfg: null, keys: [], state: null, dirty: false };

  function afEl(tag, cls, text) {
    const el = document.createElement(tag);
    if (cls) el.className = cls;
    if (text !== undefined) el.textContent = text;
    return el;
  }

  function afSelect(options, value, onPick, cls) {
    const sel = afEl('select', cls);
    options.forEach(([v, t]) => {
      const o = document.createElement('option');
      o.value = v;
      o.textContent = t;
      if (v === value) o.selected = true;
      sel.appendChild(o);
    });
    sel.addEventListener('change', () => onPick(sel.value));
    return sel;
  }

  function afKeySelect(value, onPick) {
    return afSelect(afState.keys.map((k) => [k.value, k.name]), value, onPick, 'af-key');
  }

  // 给「一键连招」挑一个不打架的触发键（避开总开关、其它触发键、以及各连发键）
  function afPickFreeTrigger(exclude) {
    const used = new Set([(afState.cfg.hotkey || 'F10').toUpperCase()]);
    (afState.cfg.entries || []).forEach((e) => {
      if (e === exclude) return;
      if (e.type === 'combo' && e.trigger) used.add(e.trigger.toUpperCase());
      if (e.type !== 'combo' && e.key) used.add(e.key.toUpperCase());
    });
    const candidates = ['F1', 'F2', 'F3', 'F4', 'F5', 'F6', 'F7', 'F8', 'F9', 'F11', 'F12', 'SCROLL', 'PAUSE', 'OEM3'];
    for (const c of candidates) {
      if (!used.has(c)) return c;
    }
    return 'F11';
  }

  function afSetDirty() {
    afState.dirty = true;
    $('btnAfSave').hidden = false;
    $('btnAfReload').hidden = false;
    $('afHint').textContent = '有未保存的修改';
  }

  function afNum(en, field, def, onSet) {
    const inp = afEl('input', 'af-num');
    inp.type = 'number';
    inp.min = '1';
    inp.max = '1000';
    inp.step = '5';
    inp.value = en[field];
    inp.addEventListener('change', () => {
      const v = parseInt(inp.value, 10);
      en[field] = Number.isFinite(v) && v > 0 ? v : def;
      inp.value = en[field];
      afSetDirty();
    });
    return inp;
  }

  function renderAfList() {
    const list = $('afList');
    const cfg = afState.cfg;
    list.innerHTML = '';
    if (!cfg || !cfg.entries.length) {
      list.appendChild(afEl('p', 'hint', '还没有配置：点「添加连发键」做按住连发，或「添加一键连招」按一个键打出一整套。'));
      return;
    }
    cfg.entries.forEach((en, idx) => {
      if (!en.type) en.type = 'rapid';
      const box = afEl('div', 'af-item');

      const head = afEl('div', 'af-head');
      head.appendChild(afSelect(
        [['rapid', '按住连发'], ['combo', '一键连招 / 搓招']],
        en.type,
        (v) => {
          en.type = v;
          if (v === 'combo') {
            if (!en.trigger) en.trigger = afPickFreeTrigger(en);
            if (!Array.isArray(en.steps) || !en.steps.length) {
              en.steps = [{ key: 'A', holdMs: 30, gapMs: 40 }];
            }
          } else if (!en.key) {
            en.key = 'X';
          }
          afSetDirty();
          renderAfList();
        },
        'af-mode'
      ));

      if (en.type === 'combo') {
        head.appendChild(afEl('span', 'af-label', '触发键'));
        if (!en.trigger) en.trigger = afPickFreeTrigger(en);
        head.appendChild(afKeySelect(en.trigger, (v) => { en.trigger = v; afSetDirty(); }));
      } else {
        head.appendChild(afEl('span', 'af-label', '键'));
        head.appendChild(afKeySelect(en.key, (v) => { en.key = v; afSetDirty(); }));
        head.appendChild(afEl('span', 'af-label', '间隔'));
        head.appendChild(afNum(en, 'intervalMs', 30, afSetDirty));
        head.appendChild(afEl('span', 'af-unit', 'ms'));
        head.appendChild(afEl('span', 'af-label', '按住'));
        head.appendChild(afNum(en, 'holdMs', 15, afSetDirty));
        head.appendChild(afEl('span', 'af-unit', 'ms'));
      }

      const lab = afEl('label', 'af-check');
      const cb = document.createElement('input');
      cb.type = 'checkbox';
      cb.checked = !!en.enabled;
      cb.addEventListener('change', () => { en.enabled = cb.checked; afSetDirty(); });
      lab.appendChild(cb);
      lab.appendChild(document.createTextNode(' 启用'));
      head.appendChild(lab);

      const del = afEl('button', 'btn btn-mini af-del', '删除');
      del.addEventListener('click', () => {
        cfg.entries.splice(idx, 1);
        afSetDirty();
        renderAfList();
      });
      head.appendChild(del);
      box.appendChild(head);

      if (en.type === 'combo') {
        const steps = afEl('div', 'af-steps');
        (en.steps || []).forEach((st, si) => {
          const row = afEl('div', 'af-step');
          row.appendChild(afEl('span', 'af-step-no', String(si + 1)));
          row.appendChild(afKeySelect(st.key, (v) => { st.key = v; afSetDirty(); }));
          row.appendChild(afEl('span', 'af-label', '按住'));
          row.appendChild(afNum(st, 'holdMs', 30, afSetDirty));
          row.appendChild(afEl('span', 'af-unit', 'ms'));
          row.appendChild(afEl('span', 'af-label', '间隔'));
          row.appendChild(afNum(st, 'gapMs', 40, afSetDirty));
          row.appendChild(afEl('span', 'af-unit', 'ms'));
          const rm = afEl('button', 'btn btn-mini af-del');
          rm.innerHTML = icoHTML('#i-close');
          rm.title = '删除这一步';
          rm.addEventListener('click', () => {
            en.steps.splice(si, 1);
            afSetDirty();
            renderAfList();
          });
          row.appendChild(rm);
          steps.appendChild(row);
        });
        const add = afEl('button', 'btn btn-mini');
        add.innerHTML = icoHTML('#i-plus') + '<span>添加步骤</span>';
        add.addEventListener('click', () => {
          en.steps.push({ key: 'Z', holdMs: 30, gapMs: 40 });
          afSetDirty();
          renderAfList();
        });
        steps.appendChild(add);
        box.appendChild(steps);
      }

      list.appendChild(box);
    });
  }

  function renderAfStatus() {
    const cfg = afState.cfg;
    const st = afState.state || {};
    const running = !!st.running;
    const master = !!st.master;
    const live = running && master;
    if (!running) {
      $('afState').textContent = '未启用';
    } else if (master) {
      $('afState').textContent = '已启用 · 运行中';
    } else {
      $('afState').textContent = '已暂停（总开关关闭）';
    }
    $('afDot').className = 'dot ' + (live ? 'dot-ok' : running ? 'dot-warn' : 'dot-idle');
    $('btnAfToggle').textContent = running && master ? '停用' : '启用';
    const targets = (st.targets || ['dfo.exe']).join(' / ');
    const hotkey = st.hotkey || (cfg && cfg.hotkey) || 'F10';
    let gate = '连发总开关 ' + hotkey + ' 在任何窗口下都可切换；仅当 ' + targets + ' 处于前台时才发送按键';
    if (live) gate += st.foreground ? '（游戏在前台，正在发送）' : '（游戏不在前台，发送已暂停）';
    $('afGate').textContent = gate;
    $('btnAfSave').hidden = !afState.dirty;
    $('btnAfReload').hidden = !afState.dirty;
    if (!afState.dirty) $('afHint').textContent = '设置已保存';
  }

  function renderAfHotkey() {
    const box = $('afHotkeyBox');
    box.innerHTML = '';
    const sel = afKeySelect(afState.cfg.hotkey || 'F10', (v) => {
      afState.cfg.hotkey = v;
      afSetDirty();
    });
    sel.title = '按一下打开连发、再按一下关闭（该键被启动器独占）';
    box.appendChild(sel);
  }

  function renderAf() {
    $('afAutoPickup').checked = !!afState.cfg.autoPickup;
    renderAfHotkey();
    renderAfList();
    renderAfStatus();
  }

  async function loadAutofire() {
    try {
      const r = await api.call('autofire.get');
      afState.cfg = r.config || { enabled: false, hotkey: 'F10', targets: ['dfo.exe'], entries: [] };
      if (!Array.isArray(afState.cfg.entries)) afState.cfg.entries = [];
      if (!afState.cfg.hotkey) afState.cfg.hotkey = 'F10';
      afState.keys = r.keys || [];
      afState.state = r.state || {};
      afState.dirty = false;
      $('afSound').checked = !afState.cfg.mute;
      renderAf();
    } catch (e) {
      $('afState').textContent = '读取失败：' + e.message;
    }
  }

  async function saveAutofire(enable) {
    const cfg = afState.cfg;
    if (!cfg) return;
    if (enable !== undefined) cfg.enabled = enable;
    try {
      const r = await api.call('autofire.save', cfg);
      afState.cfg = r.config;
      afState.state = r.state;
      afState.dirty = false;
      renderAf();
      toast(enable === undefined ? '设置已保存；自动拾取更改需完整重启游戏环境' : afState.cfg.enabled ? '连发已启用（仅在游戏前台时生效）' : '连发已停用并保存');
    } catch (e) {
      toast('保存失败：' + e.message);
    }
  }

  $('btnAfAdd').addEventListener('click', () => {
    if (!afState.cfg) return;
    afState.cfg.entries.push({ type: 'rapid', key: 'X', intervalMs: 30, holdMs: 15, enabled: true });
    afSetDirty();
    renderAfList();
  });
  // 一键搓招：预设 → → Z（节奏更快，让游戏识别成一次连续输入）
  $('btnAfAddMotion').addEventListener('click', () => {
    if (!afState.cfg) return;
    afState.cfg.entries.push({
      type: 'combo',
      trigger: afPickFreeTrigger(null),
      steps: [
        { key: 'RIGHT', holdMs: 20, gapMs: 15 },
        { key: 'RIGHT', holdMs: 20, gapMs: 15 },
        { key: 'Z', holdMs: 25, gapMs: 0 },
      ],
      enabled: true,
    });
    afSetDirty();
    renderAfList();
  });

  $('btnAfAddCombo').addEventListener('click', () => {
    if (!afState.cfg) return;
    afState.cfg.entries.push({
      type: 'combo',
      trigger: afPickFreeTrigger(null),
      steps: [
        { key: 'A', holdMs: 30, gapMs: 40 },
        { key: 'D', holdMs: 30, gapMs: 40 },
        { key: 'F', holdMs: 30, gapMs: 60 },
      ],
      enabled: true,
    });
    afSetDirty();
    renderAfList();
  });
  $('btnAfSave').addEventListener('click', () => saveAutofire());
  $('afAutoPickup').addEventListener('change', () => {
    if (!afState.cfg) return;
    afState.cfg.autoPickup = $('afAutoPickup').checked;
    afSetDirty();
  });
  $('btnAfReload').addEventListener('click', () => loadAutofire());
  $('afSound').addEventListener('change', () => {
    if (!afState.cfg) return;
    afState.cfg.mute = !$('afSound').checked;
    afSetDirty();
  });
  $('btnAfToggle').addEventListener('click', () => {
    if (!afState.cfg) return;
    if (afState.dirty) {
      toast('请先保存当前修改');
      return;
    }
    const master = !!(afState.state && afState.state.master);
    saveAutofire(!master);
  });

  // 每秒刷新状态（只改文字，不重建列表，避免打断正在编辑的输入框）
  setInterval(async () => {
    try {
      afState.state = await api.call('autofire.state');
      renderAfStatus();
    } catch (e) {
      /* 忽略：启动器可能正在退出 */
    }
  }, 1000);

  loadAutofire();

  /* ---------- 未接入功能（如实提示） ---------- */
  const notYet = (what, milestone) => () => toast(what + '将在 ' + milestone + ' 接入');
  $('btnGm').addEventListener('click', async () => {
    try { await api.call('gm.open'); } catch (e) { toast(e.message); }
  });

  $('btnOpenLogDir').addEventListener('click', () => callQuiet('shell.openAppDir'));
  $('btnOpenConfig').addEventListener('click', () => callQuiet('shell.openRepo'));
  // 源切换控件已按业主要求整体删除（2026-10-07）：设置页只剩只读展示 + 一个「打开设置文件」
  // 的出口，自定义走 launcher.settings.json（见文件顶部那段说明）。
  $('btnOpenSettings').addEventListener('click', openSettingsFile);
  $('btnOpenAppDir2').addEventListener('click', () => callQuiet('shell.openAppDir'));
  $('btnDiag').addEventListener('click', exportDiag);

  /* ---------- 动态背景（内置视频壁纸） ---------- */
  // 素材编译进 exe、启动时由后端释放到 ui\assets\live-bg.webm，这里拿到的是相对路径
  // （与已经验证可用的 assets/bg.jpg 走同一条加载路径）。素材只有视频轨、没有声音，
  // 所以界面上不存在音量开关，后端也只有一个开关要存。
  const bgVideo = $('bgVideo');
  const bg = { url: '', enabled: true };

  function bgAssign(r) {
    bg.url = (r && r.url) || '';
    bg.enabled = !(r && r.enabled === false);
  }

  function bgPlay() {
    const p = bgVideo.play();
    // 素材没有音轨，正常不会被自动播放策略挡；真被挡了也只是停在首帧，
    // 下一次 visibilitychange 或切页会再补一次，不值得打扰玩家。
    if (p && p.then) p.then(null, () => {});
  }

  // 关掉时必须摘掉 src 再 load()：只 pause() 的话解码器和已缓冲的几十 MB 仍被占着，
  // 而玩家关动态背景通常就是为了把这点资源腾回给游戏。
  function bgStop() {
    document.body.classList.remove('bg-live');
    if (bgVideo.getAttribute('src')) {
      bgVideo.pause();
      bgVideo.removeAttribute('src');
      bgVideo.load();
    }
  }

  // 把开关按钮与视频层收敛到 bg 这一份状态（唯一的写入口，避免各说各话）
  function bgSync() {
    const on = bg.enabled && !!bg.url;
    if (on) {
      if (bgVideo.getAttribute('src') !== bg.url) {
        bgVideo.src = bg.url;
        bgVideo.load();
      }
      document.body.classList.add('bg-live');
      bgPlay();
    } else {
      bgStop();
    }

    $('btnBgToggle').classList.toggle('active', on);
    $('btnBgToggle').title = on ? '动态背景：正在播放，点击回到初始静态背景'
      : (bg.url ? '动态背景：点击播放内置背景视频'
        : '动态背景：内置素材没能释放出来，只有静态原画');
    $('bgToggleText').textContent = on ? '关闭背景' : '动态背景';
  }

  async function bgSave(args) {
    try {
      bgAssign(await api.call('bg.set', args || {}));
      bgSync();
      return true;
    } catch (e) {
      toast(e.message);
      return false;
    }
  }

  async function bgReload(quiet) {
    try {
      bgAssign(await api.call('bg.get'));
      bgSync();
    } catch (e) {
      if (!quiet) toast('读取动态背景状态失败：' + e.message);
    }
  }

  async function bgToggle() {
    const want = !(bg.enabled && bg.url);
    if (want && !bg.url) { toast('内置素材没能释放出来，只有静态原画'); return; }
    if (!await bgSave({ enabled: want })) return;
    appendLog({ level: 'info', text: want ? '动态背景已开启' : '动态背景已关闭，回到初始静态背景' });
  }

  $('btnBgToggle').addEventListener('click', bgToggle);

  // 播不出来（素材损坏、解码器拒绝）：回静态背景并提示，同时把开关落回关闭，
  // 否则下次启动还会再黑一次。主动摘 src 触发的 load() 也会走到这里，用 src 判掉。
  bgVideo.addEventListener('error', () => {
    if (!bgVideo.getAttribute('src')) return;
    bg.enabled = false;
    bgSync();
    callQuiet('bg.set', { enabled: false });
    toast('内置背景播放不了，已回到静态背景');
    appendLog({ level: 'error', text: '动态背景播放失败：内置素材无法解码，已回到静态背景' });
  });

  // 窗口最小化时 WebView2 把文档标成 hidden 并暂停视频（实测隐藏页确实会停），
  // 回到前台若不补一次 play()，背景就永远停在最后一帧。
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState !== 'visible') return;
    if (!bgVideo.getAttribute('src') || !bgVideo.paused) return;
    bgPlay();
  });

  /* ---------- 初始化 ---------- */
  /* ---------- 侧栏声明条高度同步 ---------- */
  // 方案A 起 --note-h 不再参与任何布局递推（固定层几何已下线），仅保留这个函数
  // 作为 JS 兼容（:root 兜底 52px）。声明条在侧栏底部，高度不再影响内容区。
  function syncNoteHeight() {
    const note = $('authorNote');
    if (!note) return;
    const h = Math.ceil(note.getBoundingClientRect().height);
    // h 为 0 说明元素不可见（GM 窗口里 gm.css 把 #authorNote 整条 display:none），
    // 这时保留 :root 里 52px 的兜底值而不是把布局推到 0。
    if (h > 0) document.documentElement.style.setProperty('--note-h', h + 'px');
  }
  syncNoteHeight();
  window.addEventListener('resize', syncNoteHeight);

  (async function init() {
    try {
      const info = await api.call('app.info');
      if (info) {
        $('tbSub').textContent = '启动器 · ' + (info.version || '');
        selfCurrent = info.version || '';
        setNavVersionText('v' + (selfCurrent || '—'));
        $('anVersion').textContent = 'v' + (info.version || '—');
        if (info.author) $('anAuthor').textContent = info.author;
        $('setRepoRoot').textContent = info.repoRoot || '—';
        setRowVal('setClientDir', info.clientDir || '未配置（M2 开放配置）');
        $('setAdmin').textContent = info.admin ? '管理员（已提权）' : '普通用户';
        if (info.appDir) setRowVal('setAppDir', info.appDir);
        const hv = $('helpVersion');
        if (hv) hv.textContent = 'DFO-115US 单机一键启动器 · v' + (info.version || '');
      }
    } catch (e) {
      appendLog({ level: 'error', text: '获取启动器信息失败：' + e.message });
    }
    // 版本号与作者名会改写声明条第一行，可能改变它的行数 → 高度随之变化
    syncNoteHeight();
    try {
      const snap = await api.call('log.snapshot');
      (snap || []).forEach(appendLog);
    } catch (e) { /* 忽略 */ }

    // 读取配置 + 拉会话状态 + 自动体检一次
    const cfg = await refreshConfig();
    if (cfg) onboardingDone = !!cfg.onboardingDone;
    // 动态背景是装饰功能：读不到（文件夹被占、设置被手改坏）不该拖住启动流程
    await bgReload(true);
    try {
      const st = await api.call('game.status');
      if (st) applyGamePhase(st.phase, st.detail);
    } catch (e) { /* 忽略 */ }
    runCheck(false, true);
  })();
})();
