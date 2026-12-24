/* [115US-NEW:clientlogin] 二开新增（上游基线无此文件） */
/* DFO启动器 · 界面逻辑（2026-10-19 新风格重写）
   Go → JS：window.__dfol.dispatch({event, payload}) 推送事件（rpc.result / 业务/进度事件）；
   JS → Go：单通道 jslog（本机实测：多字段普通 RPC 会丢包，只有 jslog 必达），
            msg = "ui|<method>|<rid>|<json载荷>"，回执经 Emit("rpc.result")。 */

(function () {
  'use strict';

  const $ = (sel) => document.querySelector(sel);
  const $$ = (sel) => document.querySelectorAll(sel);

  /* ---------- 工具 ---------- */
  function toast(msg, isErr) {
    const el = $('#toast');
    el.textContent = msg;
    el.className = 'toast ' + (isErr ? 'err' : 'ok');
    el.hidden = false;
    clearTimeout(toast._timer);
    toast._timer = setTimeout(() => { el.hidden = true; }, 3500);
  }

  // 调用点传裸 ID（不带 #），内部用 getElementById——querySelector('regHint') 会当标签名找。
  function hint(elId, text, isErr) {
    const el = document.getElementById(elId);
    if (!el) return;
    el.textContent = text;
    el.className = 'hint' + (isErr ? ' err' : (isErr === false ? ' ok' : ''));
  }

  function toggle(elId, show) {
    const el = document.getElementById(elId);
    if (el) el.hidden = !show;
  }

  function esc(s) {
    return String(s == null ? '' : s)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  /* ---------- 状态 ---------- */
  const STATE = {
    cfg: {},
    appSettings: { autoCloseAfterLaunch: false, minimizeToTray: false, localDebug: false },
    defaultSettings: { autoCloseAfterLaunch: false, minimizeToTray: false, localDebug: false },
    ann: [],
    annFilter: 'all',
    loggedIn: false,
    username: '',
    gameLaunched: false,
    dualLaunched: false,
    dualBusy: false,
    pvfBusy: false,
    booted: false,
  };

  /* ---------- RPC 单通道 ---------- */
  let requestID = 0;
  let logSeq = 0;
  const pending = new Map();

  function uiLog(msg) {
    try { window.__dfolRpc(JSON.stringify({ id: ++logSeq, method: 'jslog', params: { msg: String(msg) } })); } catch (e) {}
  }
  function sendRaw(msg) {
    try { window.__dfolRpc(JSON.stringify({ id: ++logSeq, method: 'jslog', params: { msg: String(msg) } })); } catch (e) {}
  }

  async function rpc(method, params, timeoutMS = 20000) {
    const id = ++requestID;
    let settle;
    const completion = new Promise(resolve => { settle = resolve; });
    pending.set(id, settle);
    sendRaw('ui|' + method + '|' + id + '|' + JSON.stringify(params || {}));
    uiLog('RPC→ ' + method + ' rid=' + id);
    setTimeout(() => {
      const cb = pending.get(id);
      if (cb) { pending.delete(id); cb({ error: '请求未送达或超时（' + method + '），请重试' }); }
    }, timeoutMS);
    try {
      const reply = await completion;
      if (reply.error) throw new Error(reply.error);
      return reply.result;
    } finally { pending.delete(id); }
  }

  window.addEventListener('error', (e) => {
    uiLog('JS异常: ' + e.message + ' @' + (e.filename || '?') + ':' + (e.lineno || '?'));
  });
  window.addEventListener('unhandledrejection', (e) => {
    const r = e.reason;
    uiLog('Promise未处理拒绝: ' + ((r && r.message) || String(r)));
  });

  const listeners = {};
  window.__dfol = {
    dispatch(msg) {
      if (!msg || !msg.event) return;
      if (msg.event === 'rpc.result' && msg.payload && msg.payload.id) {
        const cb = pending.get(msg.payload.id);
        if (cb) { pending.delete(msg.payload.id); cb(msg.payload); }
        return;
      }
      const ev = listeners[msg.event];
      if (!ev) return;
      for (const fn of ev) { try { fn(msg.payload); } catch (e) { console.error(e); } }
    }
  };
  window.__dfol.on = (event, cb) => { (listeners[event] = listeners[event] || []).push(cb); };
  window.WardrobeHost = Object.freeze({
    call: (kind, params, timeout) => rpc('wardrobe.' + kind, params, timeout),
    loggedIn: () => STATE.loggedIn,
    identity: () => JSON.stringify([STATE.cfg.serverAddr, STATE.username]),
    on: window.__dfol.on,
  });
  window.CharacterHost = Object.freeze({
    call: (kind, params, timeout) => rpc('character.' + kind, params, timeout),
    loggedIn: () => STATE.loggedIn,
    serverAddr: () => (STATE.cfg && STATE.cfg.serverAddr) || '',
    on: window.__dfol.on,
  });

  /* ---------- 公告分类元数据 ---------- */
  const CAT = {
    event:  { label: '活动', cls: 'ann-tag-event',  ico: '#i-gift' },
    hot:    { label: '热点', cls: 'ann-tag-hot',    ico: '#i-fire' },
    new:    { label: '最新', cls: 'ann-tag-new',    ico: '#i-spark' },
    normal: { label: '常规', cls: 'ann-tag-normal', ico: '#i-doc' },
  };
  function catMeta(c) { return CAT[c] || CAT.normal; }
  function fmtDate(s) {
    if (!s) return '';
    const t = String(s).replace('T', ' ');
    return t.length >= 16 ? t.slice(0, 16) : t.slice(0, 10);
  }

  /* ---------- 顶栏状态 chip ---------- */
  function setServerChip(status) {
    const dot = $('#dotServer'), txt = $('#txtServer');
    const ok = status === 'online';
    dot.className = 'dot ' + (ok ? 'dot-ok' : status === 'offline' ? 'dot-err' : 'dot-unknown');
    txt.textContent = ok ? '在线' : status === 'offline' ? '离线' : '未连接';
    $('#heroDot').className = dot.className;
    $('#heroServer').textContent = ok ? '在线' : status === 'offline' ? '离线' : '未连接';
    $('#verServer').innerHTML = (ok ? '在线' : status === 'offline' ? '离线' : '未连接') +
      ' <i class="dot ' + dot.className.split(' ')[1] + '" style="display:inline-block;vertical-align:middle;margin-left:4px"></i>';
  }
  function setPvfChip(ok, skipped) {
    const dot = $('#dotPvf'), txt = $('#txtPvf');
    if (skipped) { dot.className = 'dot dot-unknown'; txt.textContent = '已跳过检查'; }
    else if (ok === true) { dot.className = 'dot dot-ok'; txt.textContent = '版本一致'; }
    else if (ok === false) { dot.className = 'dot dot-warn'; txt.textContent = '版本不匹配'; }
    else { dot.className = 'dot dot-unknown'; txt.textContent = '未校验'; }
  }
  function setPingChip(ms) {
    const dot = $('#dotPing'), txt = $('#txtPing');
    if (typeof ms === 'number' && isFinite(ms)) {
      dot.className = 'dot ' + (ms < 100 ? 'dot-ok' : ms < 300 ? 'dot-warn' : 'dot-err');
      txt.textContent = '延迟 ' + Math.round(ms) + 'ms';
    } else { dot.className = 'dot dot-unknown'; txt.textContent = '延迟 --'; }
  }
  function setOnlineChip(n) {
    const dot = $('#dotOnline'), txt = $('#txtOnline');
    if (typeof n === 'number' && isFinite(n)) { dot.className = 'dot dot-ok'; txt.textContent = '在线 ' + n; }
    else { dot.className = 'dot dot-unknown'; txt.textContent = '在线 --'; }
  }

  /* ---------- 页面导航 ---------- */
  function showPage(name) {
    $$('.sidebar-nav .nav-item').forEach(b => b.classList.toggle('active', b.dataset.page === name));
    $$('.page').forEach(p => p.classList.toggle('active', p.id === 'page-' + name));
    if (name === 'announce') { setTimeout(reflowOpenRows, 60); }
    window.dispatchEvent(new CustomEvent('wardrobe:page', { detail: name }));
  }

  /* ---------- 公告渲染 ---------- */
  /* 公告正文支持富文本（5051 后台富文本编辑器产出 HTML）。
     正文来自服务端公告文件，这里仍做一遍标签/属性白名单清洗后再渲染，
     只放行排版类标签与 style 属性，脚本、事件属性、外链协议一律剔除。 */
  const RICH_DROP = { SCRIPT: 1, STYLE: 1, IFRAME: 1, OBJECT: 1, EMBED: 1, LINK: 1, META: 1, BASE: 1, FORM: 1, INPUT: 1, BUTTON: 1, TEXTAREA: 1, SELECT: 1, OPTION: 1, SVG: 1, MATH: 1, VIDEO: 1, AUDIO: 1, CANVAS: 1, FRAME: 1, FRAMESET: 1 };
  const RICH_KEEP = { P: 1, DIV: 1, BR: 1, SPAN: 1, B: 1, STRONG: 1, I: 1, EM: 1, U: 1, S: 1, DEL: 1, INS: 1, SUB: 1, SUP: 1, H1: 1, H2: 1, H3: 1, H4: 1, H5: 1, H6: 1, UL: 1, OL: 1, LI: 1, BLOCKQUOTE: 1, HR: 1, A: 1, IMG: 1, TABLE: 1, THEAD: 1, TBODY: 1, TFOOT: 1, TR: 1, TH: 1, TD: 1, PRE: 1, CODE: 1, FONT: 1 };
  const RICH_STYLE_OK = ['color', 'background-color', 'font-size', 'font-weight', 'font-style', 'text-decoration', 'text-align', 'line-height', 'margin', 'margin-top', 'margin-right', 'margin-bottom', 'margin-left', 'padding', 'padding-top', 'padding-right', 'padding-bottom', 'padding-left', 'border', 'border-left', 'border-radius', 'width', 'height', 'max-width', 'max-height', 'display', 'vertical-align'];
  const RICH_SIZE_MAP = { '1': '12px', '2': '14px', '3': '16px', '4': '18px', '5': '22px', '6': '26px', '7': '34px' };

  // 图片/链接地址：只认 http(s)，服务端相对地址按服务器地址补全（配图走 5051 分发）
  function richURL(u, isImg) {
    const s = String(u == null ? '' : u).trim();
    if (!s) return '';
    if (/^https?:\/\//i.test(s) || (isImg && /^data:image\//i.test(s))) return s;
    if (!isImg && /^mailto:/i.test(s)) return s;
    if (s.charAt(0) === '/') {
      const base = (STATE.cfg && STATE.cfg.serverAddr) || '';
      return base ? base.replace(/\/+$/, '') + s : '';
    }
    return '';
  }
  // style 属性只保留排版相关声明，去掉 url()/expression/javascript: 之类
  function richStyle(v) {
    const out = [];
    String(v == null ? '' : v).split(';').forEach((decl) => {
      const i = decl.indexOf(':');
      if (i < 0) return;
      const k = decl.slice(0, i).trim().toLowerCase();
      const val = decl.slice(i + 1).trim();
      if (!val || RICH_STYLE_OK.indexOf(k) < 0) return;
      if (/url\s*\(|expression|javascript:|@import/i.test(val)) return;
      out.push(k + ':' + val);
    });
    return out.join(';');
  }
  function richAppend(src, dst) {
    Array.prototype.forEach.call(src.childNodes, (n) => {
      if (n.nodeType === 3) { dst.appendChild(document.createTextNode(n.nodeValue)); return; }
      if (n.nodeType !== 1) return;
      let tag = n.tagName.toUpperCase();
      if (RICH_DROP[tag]) return;                       // 整块丢弃
      if (!RICH_KEEP[tag]) { richAppend(n, dst); return; } // 未知标签脱壳，保留文字
      const styles = [];
      if (tag === 'FONT') tag = 'SPAN';
      const el = document.createElement(tag);
      Array.prototype.forEach.call(n.attributes, (a) => {
        const name = a.name.toLowerCase();
        if (name.indexOf('on') === 0 || name === 'srcdoc' || name === 'id' || name === 'class') return;
        if (name === 'style') { const s = richStyle(a.value); if (s) styles.push(s); return; }
        if (name === 'color') { const s = richStyle('color:' + a.value); if (s) styles.push(s); return; }
        if (name === 'size' && tag === 'SPAN') { styles.push('font-size:' + (RICH_SIZE_MAP[a.value] || '16px')); return; }
        if (tag === 'A' && name === 'href') { const u = richURL(a.value, false); if (u) el.setAttribute('href', u); return; }
        if (tag === 'IMG' && name === 'src') { const u = richURL(a.value, true); if (u) el.setAttribute('src', u); return; }
        if (name === 'alt' || name === 'title') { el.setAttribute(name, a.value); return; }
        if (tag === 'IMG' && (name === 'width' || name === 'height')) { if (/^\d{1,4}$/.test(a.value)) el.setAttribute(name, a.value); return; }
        if ((tag === 'TD' || tag === 'TH') && (name === 'colspan' || name === 'rowspan')) { if (/^\d{1,2}$/.test(a.value)) el.setAttribute(name, a.value); }
      });
      if (styles.length) el.setAttribute('style', styles.join(';'));
      dst.appendChild(el);
      richAppend(n, el);
    });
  }
  function sanitizeRich(raw) {
    try {
      const doc = new DOMParser().parseFromString('<div id="dfol-rich">' + raw + '</div>', 'text/html');
      const holder = doc.getElementById('dfol-rich');
      if (!holder) return '';
      const out = document.createElement('div');
      richAppend(holder, out);
      return out.innerHTML;
    } catch (e) {
      uiLog('公告富文本清洗失败：' + e.message);
      return '';
    }
  }
  // 纯文本公告保持原样（保留换行）；富文本走白名单渲染
  function annBodyHTML(body) {
    const raw = String(body == null ? '' : body);
    if (!raw.trim()) return '';
    if (!/<[a-z!/]/i.test(raw)) return esc(raw).replace(/\r?\n/g, '<br>');
    const html = sanitizeRich(raw);
    return html ? '<div class="ann-rich">' + html + '</div>' : esc(raw).replace(/\r?\n/g, '<br>');
  }

  function annRowHTML(a, withFold) {
    const m = catMeta(a.category);
    const title = esc(a.title || '（无标题）');
    const body = annBodyHTML(a.body);
    const dt = fmtDate(a.publish_at);
    return '<article class="ann-row" data-cat="' + esc(a.category || 'normal') + '" data-id="' + esc(a.id) + '">' +
      '<button class="ann-row-head" type="button">' +
        '<span class="ann-tag ' + m.cls + '"><svg class="ico"><use href="' + m.ico + '"/></svg>' + m.label + '</span>' +
        '<span class="ann-row-title">' + title + '</span>' +
        '<span class="ann-row-date">' + esc(dt) + '</span>' +
        (withFold ? '<span class="ann-row-fold"><svg class="ico"><use href="#i-fold"/></svg></span>' : '') +
      '</button>' +
      '<div class="ann-row-body"><div class="ann-row-body-inner">' + (body || '（无内容）') + '</div></div>' +
    '</article>';
  }

  function renderAnnounceList() {
    const wrap = $('#annList');
    const list = STATE.annFilter === 'all' ? STATE.ann : STATE.ann.filter(a => a.category === STATE.annFilter);
    // 保留空态节点
    wrap.innerHTML = '<div class="ann-empty" id="annEmpty" hidden><svg class="ico"><use href="#i-info"/></svg><p>该分类下暂无公告</p></div>';
    if (!list.length) { $('#annEmpty').hidden = false; }
    else { wrap.insertAdjacentHTML('beforeend', list.map(a => annRowHTML(a, true)).join('')); }
  }

  function renderHomeMini() {
    const box = $('#homeAnnMini');
    const top = STATE.ann.slice(0, 4);
    if (!top.length) {
      box.innerHTML = '<p class="muted" style="font-size:12px;margin:0">暂无公告</p>';
      return;
    }
    box.innerHTML = top.map(a => {
      const m = catMeta(a.category);
      return '<div class="ann-mini-item" data-id="' + esc(a.id) + '">' +
        '<span class="ann-tag ' + m.cls + '"><svg class="ico"><use href="' + m.ico + '"/></svg>' + m.label + '</span>' +
        '<span class="ann-tt">' + esc(a.title || '（无标题）') + '</span>' +
        '<span class="ann-dt">' + esc(fmtDate(a.publish_at).slice(0, 10)) + '</span>' +
      '</div>';
    }).join('');
  }

  function updateAnnBadge() {
    const n = STATE.ann.length;
    const badge = $('#navAnnBadge');
    badge.textContent = n;
    badge.hidden = n === 0;
    const cnt = document.querySelector('.ann-count b');
    if (cnt) cnt.textContent = String(n);
  }

  function renderAnnouncements() { renderAnnounceList(); renderHomeMini(); updateAnnBadge(); }

  async function loadAnnouncements() {
    try {
      const res = await rpc('announcements');
      STATE.ann = (res && res.announcements) || [];
    } catch (e) {
      STATE.ann = [];
      uiLog('公告拉取失败: ' + e.message);
    }
    renderAnnouncements();
  }

  // 手风琴：展开时写入真实 scrollHeight，折叠归零（grid 方案会因 padding 漏行，已弃用）
  function reflowOpenRows() {
    $$('.ann-row.open .ann-row-body').forEach(b => { b.style.maxHeight = b.scrollHeight + 'px'; });
  }
  function toggleRow(row) {
    const body = row.querySelector('.ann-row-body');
    if (row.classList.contains('open')) {
      row.classList.remove('open');
      body.style.maxHeight = '0px';
    } else {
      row.classList.add('open');
      body.style.maxHeight = body.scrollHeight + 'px';
    }
  }

  /* ---------- PVF 更新 ---------- */
  function pvfSetBanner(cls) {
    const b = $('#pvfBanner');
    b.className = 'pvf-banner' + (cls ? ' ' + cls : '');
  }
  function pvfProgress(pct, text) {
    $('#pvfBar').style.width = Math.max(0, Math.min(100, pct)) + '%';
    $('#pvfPct').textContent = text;
  }

  async function checkPVF(autoDownload) {
    try {
      const r = await rpc('pvfCheck');
      STATE.pvf = r;
      setPvfChip(r.match, r.checkSkipped);
      if (r.checkSkipped) {
        $('#verPvf').textContent = '已跳过检查';
        toggle('pvfBanner', false);
        return;
      }
      // 与启动器红点同规则：不一致且 5051 开了强制 → 红点（禁启动）；未开强制 → 黄点（可跳过）
      const pvfDotCls = r.match ? 'dot-ok' : (r.force ? 'dot-err' : 'dot-warn');
      $('#verPvf').innerHTML = (r.version ? esc(r.version) : '未获取') +
        ' <i class="dot ' + pvfDotCls + '" id="verPvfDot" style="display:inline-block;vertical-align:middle;margin-left:4px"></i>';
      if (r.match) {
        toggle('pvfBanner', false);
        return;
      }
      // 版本不一致 → 展示横幅，并按需自动下载
      toggle('pvfBanner', true);
      pvfSetBanner('');
      $('#pvfTitle').textContent = '发现新的游戏版本' + (r.version ? '（v' + r.version + '）' : '');
      $('#pvfSub').textContent = '正在从服务器获取最新版本…';
      $('#btnPvfRetry').hidden = true;
      if (autoDownload && !STATE.pvfBusy) doPVFUpdate();
    } catch (e) {
      setPvfChip(null);
      uiLog('PVF 校验失败: ' + e.message);
    }
  }

  async function doPVFUpdate() {
    if (STATE.pvfBusy) return;
    STATE.pvfBusy = true;
    toggle('pvfBanner', true);
    pvfSetBanner('');
    $('#pvfTitle').textContent = '正在更新游戏版本';
    $('#pvfSub').textContent = '请勿关闭登录器…';
    $('#btnPvfRetry').hidden = true;
    pvfProgress(0, '开始下载…');
    uiLog('开始 PVF 更新');
    try {
      const result = await rpc('pvfUpdate');
      if (result.checkSkipped) {
        await checkPVF(false);
        return;
      }
      pvfSetBanner('ok');
      $('#pvfTitle').textContent = '游戏版本已更新完成';
      $('#pvfSub').textContent = '本地版本已与服务端一致';
      pvfProgress(100, '完成');
      setPvfChip(true);
      toast('游戏版本更新完成', false);
      $('#verPvf').innerHTML = esc((STATE.pvf && STATE.pvf.version) || '') +
        ' <i class="dot dot-ok" style="display:inline-block;vertical-align:middle;margin-left:4px"></i>';
      setTimeout(() => toggle('pvfBanner', false), 2500);
    } catch (e) {
      pvfSetBanner('err');
      $('#pvfTitle').textContent = '游戏版本更新失败';
      $('#pvfSub').textContent = e.message;
      pvfProgress(0, '已中断');
      $('#btnPvfRetry').hidden = false;
      toast('更新失败：' + e.message, true);
      uiLog('PVF 更新失败: ' + e.message);
    } finally {
      STATE.pvfBusy = false;
    }
  }

  window.__dfol.on('pvf.progress', (p) => {
    if (!p) return;
    const pct = typeof p.pct === 'number' ? p.pct : 0;
    let text = Math.round(pct) + '%';
    if (p.total > 0) {
      text += ' · ' + (p.downloaded / 1048576).toFixed(1) + ' / ' + (p.total / 1048576).toFixed(1) + ' MB';
    }
    pvfProgress(pct, text);
  });

  /* ---------- 客户端文件完整性 ---------- */
  let clientFilesBusy = false;
  async function checkClientFiles() {
    if (clientFilesBusy) return;
    clientFilesBusy = true;
    $('#btnClientFilesCheck').disabled = true;
    $('#clientFilesStatus').textContent = '正在检查…';
    $('#clientFilesList').innerHTML = '';
    try {
      const r = await rpc('clientFilesCheck');
      const files = r.files || [];
      const mismatch = r.mismatch || 0;
      if (files.length === 0) {
        $('#clientFilesStatus').textContent = '服务器未托管客户端文件基准（无需校验）';
        $('#btnClientFilesRepair').disabled = true;
        return;
      }
      const ok = files.filter(f => f.match).length;
      $('#clientFilesStatus').innerHTML = mismatch === 0
        ? '<span style="color:var(--ok,#4ade80)">全部文件与服务器一致（' + ok + '/' + files.length + '）</span>'
        : '<span style="color:var(--err,#f87171)">' + mismatch + ' 个文件异常，请点击「修复异常文件」</span>';
      let html = '<table style="width:100%;font-size:12px;border-collapse:collapse"><thead><tr style="text-align:left;color:var(--muted,#9ca3af)"><th style="padding:4px 6px">文件</th><th style="padding:4px 6px;width:60px">状态</th></tr></thead><tbody>';
      files.forEach(f => {
        const st = f.match
          ? '<span style="color:var(--ok,#4ade80)">正常</span>'
          : (f.exists ? '<span style="color:var(--err,#f87171)">异常</span>' : '<span style="color:var(--warn,#fbbf24)">缺失</span>');
        html += '<tr style="border-top:1px solid rgba(255,255,255,.06)"><td style="padding:4px 6px;word-break:break-all">' + esc(f.path) + '<div class="hint" style="margin:0;font-size:11px">' + esc(f.desc || '') + '</div></td><td style="padding:4px 6px">' + st + '</td></tr>';
      });
      html += '</tbody></table>';
      $('#clientFilesList').innerHTML = html;
      $('#btnClientFilesRepair').disabled = mismatch === 0;
      STATE.clientFilesMismatch = mismatch > 0;
    } catch (e) {
      $('#clientFilesStatus').textContent = '检查失败：' + e.message;
      $('#btnClientFilesRepair').disabled = true;
    } finally {
      clientFilesBusy = false;
      $('#btnClientFilesCheck').disabled = false;
    }
  }

  async function repairClientFiles() {
    if (clientFilesBusy) return;
    clientFilesBusy = true;
    $('#btnClientFilesCheck').disabled = true;
    $('#btnClientFilesRepair').disabled = true;
    $('#clientFilesStatus').textContent = '正在修复异常文件…';
    try {
      const r = await rpc('clientFilesCheck');
      const files = (r.files || []).filter(f => !f.match);
      if (files.length === 0) {
        $('#clientFilesStatus').textContent = '没有需要修复的文件';
        return;
      }
      for (let i = 0; i < files.length; i++) {
        const f = files[i];
        $('#clientFilesStatus').textContent = '修复中（' + (i + 1) + '/' + files.length + '）：' + f.path;
        await rpc('clientFileUpdate', { path: f.path });
      }
      $('#clientFilesStatus').innerHTML = '<span style="color:var(--ok,#4ade80)">全部异常文件已修复</span>';
      toast('客户端文件修复完成', false);
      await checkClientFiles();
    } catch (e) {
      $('#clientFilesStatus').textContent = '修复失败：' + e.message;
      toast('文件修复失败：' + e.message, true);
    } finally {
      clientFilesBusy = false;
      $('#btnClientFilesCheck').disabled = false;
    }
  }

  window.__dfol.on('clientfile.progress', (p) => {
    if (!p) return;
    const pct = typeof p.pct === 'number' ? p.pct : 0;
    let text = '修复中：' + (p.path || '') + ' ' + Math.round(pct) + '%';
    if (p.total > 0) {
      text += ' · ' + (p.downloaded / 1048576).toFixed(1) + ' / ' + (p.total / 1048576).toFixed(1) + ' MB';
    }
    $('#clientFilesStatus').textContent = text;
  });

  /* ---------- 登录器自更新 ---------- */
  // 版本面板「启动器」行：版本一致绿点；有更新但 5051 未开强制 → 黄点（可跳过）；
  // 有更新且开了强制 → 红点（禁止启动游戏，必须更新）。
  function renderLauncherVer() {
    const s = STATE.self;
    const cur = 'v' + (STATE.version || (s && s.current) || '');
    let cls = 'dot-unknown', txt = cur;
    if (s) {
      if (s.checkSkipped)              { txt = cur + '（已跳过检查）'; }
      else if (s.hasUpdate && s.force) { cls = 'dot-err';  txt = cur + ' → v' + (s.version || ''); }
      else if (s.hasUpdate)             { cls = 'dot-warn'; txt = cur + ' → v' + (s.version || ''); }
      else                              { cls = 'dot-ok';   txt = cur; }
    }
    $('#verLauncher').innerHTML = esc(txt) +
      ' <i class="dot ' + cls + '" id="verLauncherDot" style="display:inline-block;vertical-align:middle;margin-left:4px"></i>';
  }
  async function checkSelfUpdate(silent) {
    try {
      const r = await rpc('selfUpdateCheck');
      STATE.self = r;
      const has = !!r.hasUpdate;
      $('#navUpdateBadge').hidden = !has;
      $('#btnNavUpdate').hidden = !has;
      $('#navFoot').classList.toggle('has-update', has);
      $('#btnNavVersion').textContent = 'v' + (r.checkSkipped ? r.current : (r.version || r.current));
      renderLauncherVer();
      if (has && !silent) toast('发现登录器新版本 v' + r.version, false);
      if (!has && !silent) toast(r.checkSkipped ? '已跳过登录器版本检查' : '登录器已是最新版本', false);
      return r;
    } catch (e) {
      uiLog('自更新检查失败: ' + e.message);
      if (!silent) toast('检查更新失败：' + e.message, true);
      return null;
    }
  }

  async function doSelfUpdate() {
    const btn = $('#btnNavUpdate');
    btn.disabled = true;
    btn.textContent = '0%';
    const ver = $('#btnNavVersion');
    ver.classList.add('nav-ver-busy');
    ver.style.setProperty('--nav-p', 0);
    toast('正在下载登录器新版本…', false);
    try {
      const result = await rpc('selfUpdate');
      if (result.checkSkipped) {
        ver.classList.remove('nav-ver-busy');
        btn.disabled = false;
        btn.textContent = '更新';
        await checkSelfUpdate(false);
        return;
      }
      ver.style.setProperty('--nav-p', 100);
      $('#selfUpdateHint').textContent =
        '新版本 v' + ((STATE.self && STATE.self.version) || '') +
        ' 已下载完成。点击「立即重启」，登录器将退出并自动完成安装。';
      toggle('maskSelfUpdate', true);
    } catch (e) {
      ver.classList.remove('nav-ver-busy');
      btn.disabled = false;
      btn.textContent = '更新';
      toast('更新失败：' + e.message, true);
    }
  }

  window.__dfol.on('selfupdate.progress', (p) => {
    if (!p) return;
    const pct = typeof p.pct === 'number' ? p.pct : 0;
    $('#btnNavVersion').style.setProperty('--nav-p', pct);
    $('#btnNavUpdate').textContent = Math.round(pct) + '%';
  });

  /* ---------- 登录 / 账号 ---------- */
  // 启动游戏前置校验（与 Go 侧 handleStartGame 的三条强制策略同规则，做即时拦截提示；
  // Go 侧会实时重新拉取，为权威判定）。返回 null 放行，返回字符串为拦截原因。
  function startGamePrecheck() {
    const s = STATE.self;
    if (s && s.force && s.hasUpdate) {
      return '登录器版本过旧（当前 v' + (s.current || STATE.version || '') + '，服务器 v' + (s.version || '') + '），请先点击左下角「更新」升级登录器';
    }
    const p = STATE.pvf;
    if (p && p.force && p.match === false) {
      return '游戏 PVF 不是最新版本，请先完成 PVF 更新';
    }
    return null;
  }
  // 第二个窗口可以比主窗口活得更久，直到两个窗口都退出才停止轮询。
  let gameExitTimer = null;
  let gameStatusPending = false;
  let gameStatusVersion = 0;
  function startGameExitWatch() {
    if (gameExitTimer) return;
    gameExitTimer = setInterval(async () => {
      if (gameStatusPending) return;
      const version = gameStatusVersion;
      gameStatusPending = true;
      try {
        const r = await rpc('gameProcessStatus');
        if (!r || version !== gameStatusVersion) return;
        const mainExited = STATE.gameLaunched && !r.running;
        const dualExited = STATE.dualLaunched && !r.dualRunning;
        STATE.gameLaunched = !!r.running;
        STATE.dualLaunched = !!r.dualRunning;
        renderGameLaunchUI();
        if (!STATE.gameLaunched && !STATE.dualLaunched && !STATE.dualBusy) {
          clearInterval(gameExitTimer);
          gameExitTimer = null;
        }
        if (mainExited && !STATE.dualLaunched) toast('游戏已退出，可以重新登录', false);
        else if (mainExited) toast('主窗口已退出，第二窗口仍在运行', false);
        else if (dualExited) toast('第二窗口已退出', false);
      } catch (e) { /* 查询失败静默，等下一轮 */ }
      finally { gameStatusPending = false; }
    }, 5000);
  }
  function setGameLaunchedView() {
    gameStatusVersion++;
    STATE.gameLaunched = true;
    renderGameLaunchUI();
    startGameExitWatch();
  }
  function renderGameLaunchUI() {
    const active = STATE.gameLaunched ? '游戏运行中' : STATE.dualLaunched ? '第二窗口运行中' : STATE.dualBusy ? '第二窗口启动中' : '';
    $('#btnLogin').disabled = !!active;
    $('#btnLoginText').textContent = active || (STATE.loggedIn ? '已登录 · 启动游戏' : '登录并启动游戏');
    const bg = $('#btnStartGame');
    bg.disabled = !!active;
    const sp = bg.querySelector('span');
    if (sp) sp.textContent = active || '开始游戏';
    $('#btnDual').disabled = STATE.dualBusy || STATE.dualLaunched;
    $('#btnDualText').textContent = STATE.dualLaunched ? '第二窗口运行中' : '双开账号登录';
    $('#btnDualOk').disabled = !STATE.gameLaunched || STATE.dualBusy || STATE.dualLaunched;
    $('#btnDualCancel').disabled = STATE.dualBusy;
    if (!STATE.gameLaunched && !STATE.dualBusy && !$('#maskDual').hidden) {
      $('#iptDualPass').value = '';
      hint('dualHint', '请先启动主账号的游戏窗口');
    }
  }
  function closeDual(restoreFocus) {
    if (STATE.dualBusy) return;
    $('#iptDualPass').value = '';
    toggle('maskDual', false);
    if (restoreFocus) $('#btnDual').focus();
  }
  function openDual() {
    if (STATE.dualBusy || STATE.dualLaunched) return;
    $('#iptDualUser').value = '';
    $('#iptDualPass').value = '';
    hint('dualHint', '');
    toggle('maskDual', true);
    renderGameLaunchUI();
    (STATE.gameLaunched ? $('#iptDualUser') : $('#btnDualCancel')).focus();
  }
  async function doDualLogin(e) {
    e.preventDefault();
    if (!STATE.gameLaunched || STATE.dualBusy || STATE.dualLaunched) return;
    const username = $('#iptDualUser').value.trim();
    const password = $('#iptDualPass').value;
    $('#iptDualPass').value = '';
    if (!username || !password) { hint('dualHint', '请输入双开账号和密码', true); return; }
    const block = startGamePrecheck();
    if (block) { hint('dualHint', block, true); return; }
    STATE.dualBusy = true;
    renderGameLaunchUI();
    hint('dualHint', '正在验证账号并启动第二窗口…');
    let started = false;
    try {
      await rpc('startDualGame', { username, password }, 90000);
      gameStatusVersion++;
      STATE.dualLaunched = started = true;
      startGameExitWatch();
      toast('已启动第二个 DFO.exe', false);
    } catch (err) {
      hint('dualHint', err.message, true);
    } finally {
      STATE.dualBusy = false;
      if (started) closeDual(false);
      renderGameLaunchUI();
    }
  }
  function setLoggedInView(name, isNew) {
    STATE.loggedIn = true; STATE.username = name;
    window.dispatchEvent(new CustomEvent('wardrobe:auth'));
    toggle('btnLogout', true);
    toggle('loginOk', true);
    $('#loginOkName').textContent = name;
    toggle('loginOkNew', !!isNew);
    $('#iptUser').disabled = true;
    $('#iptPass').disabled = true;
    $('#chkRemember').disabled = true;
    renderGameLaunchUI();
    $('#heroAccount').textContent = name;
    $('#homeAccDot').className = 'dot dot-ok';
    $('#homeAccText').textContent = '已登录：' + name;
  }
  function setLoggedOutView() {
    STATE.loggedIn = false; STATE.username = '';
    window.dispatchEvent(new CustomEvent('wardrobe:auth'));
    renderGameLaunchUI();
    toggle('btnLogout', false);
    toggle('loginOk', false);
    $('#iptUser').disabled = false;
    $('#iptPass').disabled = false;
    $('#chkRemember').disabled = false;
    $('#iptPass').value = '';
    $('#heroAccount').textContent = '未登录';
    $('#homeAccDot').className = 'dot dot-warn';
    $('#homeAccText').textContent = '未登录';
  }

  // handleStartGameError 统一处理启动游戏失败：文件校验未通过时引导去设置页修复。
  function handleStartGameError(e) {
    const msg = e && e.message ? e.message : String(e);
    if (msg.indexOf('客户端文件校验未通过') >= 0) {
      toast(msg + '（前往「设置 → 客户端文件完整性」修复）', true);
      showPage('settings');
      setTimeout(() => checkClientFiles(), 300);
    } else {
      toast('启动游戏失败：' + msg + '，可再次点击重试', true);
    }
  }

  async function doLogin() {
    if (STATE.gameLaunched || STATE.dualLaunched || STATE.dualBusy) return;
    uiLog('点击登录按钮 loggedIn=' + STATE.loggedIn);
    if (STATE.loggedIn) {
      const block0 = startGamePrecheck();
      if (block0) { toast(block0, true); return; }
      try { await rpc('startGame'); setGameLaunchedView(); toast('已启动 DFO.exe', false); }
      catch (e) { handleStartGameError(e); }
      return;
    }
    const user = $('#iptUser').value.trim();
    const pass = $('#iptPass').value;
    const remember = $('#chkRemember').checked;
    if (!user) { hint('loginHint', '请输入账号', true); return; }
    if (!pass)  { hint('loginHint', '请输入密码', true); return; }
    hint('loginHint', '正在登录…');
    try {
      const res = await rpc('login', { username: user, password: pass, remember });
      setLoggedInView(res.username, res.autoRegistered);
      hint('loginHint', '登录成功', false);
      const block1 = startGamePrecheck();
      if (block1) { toast(block1, true); return; }
      try {
        await rpc('startGame');
        setGameLaunchedView();
        toast('登录成功，正在启动游戏…', false);
      } catch (e) {
        handleStartGameError(e);
      }
      refreshInfo();
    } catch (e) {
      hint('loginHint', e.message, true);
    }
  }

  async function doRegister() {
    const user = $('#iptRegUser').value.trim();
    const pass = $('#iptRegPass').value;
    const pass2 = $('#iptRegPass2').value;
    if (!user || !pass || !pass2) { hint('regHint', '请填写全部字段', true); return; }
    if (pass !== pass2) { hint('regHint', '两次输入的密码不一致', true); return; }
    if (pass.length < 6) { hint('regHint', '密码至少 6 位', true); return; }
    hint('regHint', '正在注册…');
    try {
      await rpc('register', { username: user, password: pass });
      toggle('maskRegister', false);
      $('#iptUser').value = user;
      $('#iptPass').value = pass;
      toast('注册成功，已自动填入账号密码', false);
      hint('loginHint', '账号注册成功，请登录');
    } catch (e) {
      hint('regHint', e.message, true);
    }
  }

  /* ---------- CDK ---------- */
  async function openCdk() {
    if (!STATE.loggedIn) { toast('请先登录再兑换 CDK', true); return; }
    $('#iptCdkCode').value = '';
    hint('cdkHint', '');
    const sel = $('#selCdkChar');
    sel.innerHTML = ''; sel.disabled = true;
    $('#btnCdkOk').disabled = true;
    hint('cdkCharHint', '正在读取角色列表…');
    toggle('maskCdk', true);
    try {
      const res = await rpc('cdkCharacters');
      const chars = (res && res.characters) || [];
      if (chars.length === 0) { hint('cdkCharHint', '该账号还没有角色，请先进游戏创建角色', true); return; }
      for (const c of chars) {
        const opt = document.createElement('option');
        opt.value = c.id;
        opt.textContent = c.name + '（Lv.' + c.level + '）';
        sel.appendChild(opt);
      }
      sel.disabled = false; $('#btnCdkOk').disabled = false;
      hint('cdkCharHint', '');
    } catch (e) { hint('cdkCharHint', e.message, true); }
  }

  async function doCdkRedeem() {
    const code = $('#iptCdkCode').value.trim();
    const charId = parseInt($('#selCdkChar').value, 10);
    if (!code) { hint('cdkHint', '请输入 CDK 兑换码', true); return; }
    if (!charId) { hint('cdkHint', '请选择角色', true); return; }
    hint('cdkHint', '正在兑换…');
    $('#btnCdkOk').disabled = true;
    try {
      const res = await rpc('cdkRedeem', { code: code, characterId: charId });
      toggle('maskCdk', false);
      let msg = (res && res.message) || '兑换成功';
      if (res && res.rewards && res.rewards.length) msg += '：' + res.rewards.join('、');
      toast(msg, false);
    } catch (e) {
      hint('cdkHint', e.message, true);
    } finally { $('#btnCdkOk').disabled = false; }
  }

  /* ---------- 设置（仅「其他」） ---------- */
  // renderLocalDebugAddr 在本地调试开关下面显示「当前连接」的具体地址：
  // 生效地址（cfg.serverAddr 已由宿主换算）与渠道地址（cfg.channelAddr，来自 dll/json）
  // 分开展示，开发者不用猜自己连的到底是哪台。勾选状态用告警色，避免忘关。
  function renderLocalDebugAddr() {
    const el = $('#localDebugAddr');
    if (!el) return;
    const on = !!(STATE.appSettings && STATE.appSettings.localDebug);
    const eff = (STATE.cfg && STATE.cfg.serverAddr) || '';
    const chan = (STATE.cfg && STATE.cfg.channelAddr) || '';
    el.textContent = on
      ? '本地调试生效中：当前连接 ' + (eff || '未取到地址') + '，分发配置 IP ' + (chan || '（无）') + ' 暂不参与'
      : '当前连接：' + (eff || '未获取到服务器地址') + (chan ? '（来自分发配置）' : '');
    el.className = 'hint' + (on ? ' warn' : '');
  }
  function loadSettingsForm() {
    $('#chkAutoClose').checked = !!STATE.appSettings.autoCloseAfterLaunch;
    $('#chkMinTray').checked = !!STATE.appSettings.minimizeToTray;
    $('#chkLocalDebug').checked = !!STATE.appSettings.localDebug;
    renderLocalDebugAddr();
  }
  async function saveSettings() {
    const autoClose = $('#chkAutoClose').checked;
    const minTray = $('#chkMinTray').checked;
    const localDebug = $('#chkLocalDebug').checked;
    const wasLocal = !!(STATE.appSettings && STATE.appSettings.localDebug);
    try {
      const res = await rpc('setAppSettings', { autoCloseAfterLaunch: autoClose, minimizeToTray: minTray, localDebug: localDebug });
      STATE.appSettings = { autoCloseAfterLaunch: autoClose, minimizeToTray: minTray, localDebug: localDebug };
      // 本地调试勾选/取消等于换了一次服务器：宿主已作废 API 客户端与登录态。
      // 这里按回执把生效地址合并进 STATE.cfg（公告配图基址、角色缓存标识都取它），
      // 界面回到未登录视图，玩家重新登录即可，不必重启登录器。
      if (res && res.config) STATE.cfg = Object.assign({}, STATE.cfg, res.config);
      loadSettingsForm();
      if (localDebug !== wasLocal) {
        setLoggedOutView();
        toast(localDebug ? '已切到本地调试：只连 127.0.0.1，请重新登录' : '已恢复分发配置地址，请重新登录', false);
        refreshAll(false);
      } else {
        toast('设置已保存', false);
      }
    } catch (e) { toast('保存失败：' + e.message, true); }
  }

  /* ---------- 刷新 ---------- */
  async function refreshInfo() {
    try {
      const info = await rpc('info');
      setServerChip(info.status);
      setPvfChip(info.pvfMatch, info.checkSkipped);
      setOnlineChip(info.onlineCount);
      if (info.serverName) { const sub = $('.tb-sub'); if (sub) sub.textContent = info.serverName; }
    } catch (e) {
      setServerChip('offline');
      setPvfChip(null);
      setOnlineChip(null);
      console.warn('拉取服务器信息失败：', e);
    }
  }
  async function refreshPing() {
    try { const r = await rpc('ping'); setPingChip(r && r.rttMs); }
    catch (e) { setPingChip(null); }
  }
  async function refreshAll(manual) {
    if (manual) toast('正在刷新…', false);
    await Promise.allSettled([refreshInfo(), refreshPing(), loadAnnouncements()]);
    checkPVF(true);
    checkSelfUpdate(true);
  }

  /* ---------- 动态背景 ---------- */
  function applyBackground(url) {
    if (!url) return;
    const v = $('#bgVideo');
    v.src = url;
    const onOk = () => document.body.classList.add('bg-live');
    v.addEventListener('canplay', onOk, { once: true });
    v.addEventListener('loadeddata', onOk, { once: true });
    v.addEventListener('error', () => uiLog('动态背景加载失败，回退静态原画'), { once: true });
    const p = v.play(); if (p && p.catch) p.catch(() => {});
  }

  /* ---------- 事件绑定 ---------- */
  document.addEventListener('DOMContentLoaded', () => {
    // 侧边导航 & data-goto
    $$('.sidebar-nav .nav-item').forEach(b => b.addEventListener('click', () => showPage(b.dataset.page)));
    $$('[data-goto]').forEach(b => b.addEventListener('click', () => showPage(b.dataset.goto)));

    // 顶栏
    $('#btnRefresh').addEventListener('click', () => refreshAll(true));
    $('#btnMin').addEventListener('click', () => rpc('windowMinimize'));
    $('#btnClose').addEventListener('click', () => rpc('windowClose'));
    // 全屏/还原（分辨率不足导致组件显示不全时使用）
    async function toggleMaximize() {
      try {
        const r = await rpc('windowMaximize');
        $('#btnMax').classList.toggle('maxed', !!(r && r.maximized));
      } catch (e) { /* 忽略 */ }
    }
    $('#btnMax').addEventListener('click', toggleMaximize);
    $('#btnNavVersion').addEventListener('click', () => checkSelfUpdate(false));
    $('#btnNavUpdate').addEventListener('click', doSelfUpdate);

    // 首页
    $('#btnStartGame').addEventListener('click', () => {
      if (STATE.gameLaunched || STATE.dualLaunched || STATE.dualBusy) return;
      if (!STATE.loggedIn) { showPage('account'); toast('请先登录账号', true); return; }
      const block = startGamePrecheck();
      if (block) { toast(block, true); return; }
      rpc('startGame').then(() => { setGameLaunchedView(); toast('正在启动游戏…', false); }).catch(e => handleStartGameError(e));
    });
    $('#btnCheckUpdate').addEventListener('click', () => refreshAll(true));
    $('#btnHomeCdk').addEventListener('click', openCdk);

    // 公告：筛选 + 手风琴（事件委托）
    $$('.ann-filter-btn').forEach(b => b.addEventListener('click', () => {
      $$('.ann-filter-btn').forEach(x => x.classList.toggle('active', x === b));
      STATE.annFilter = b.dataset.filter;
      renderAnnounceList();
    }));
    $('#annList').addEventListener('click', (e) => {
      const head = e.target.closest('.ann-row-head');
      if (!head) return;
      toggleRow(head.closest('.ann-row'));
    });
    $('#homeAnnMini').addEventListener('click', (e) => {
      const item = e.target.closest('.ann-mini-item');
      if (!item) return;
      showPage('announce');
      const id = item.getAttribute('data-id');
      const row = document.querySelector('.ann-row[data-id="' + id + '"]') ||
                  $$('.ann-row')[0];
      if (row && !row.classList.contains('open')) toggleRow(row);
    });

    // 账号页
    $('#iptPass').addEventListener('keydown', (e) => { if (e.key === 'Enter') doLogin(); });
    $('#btnLogin').addEventListener('click', doLogin);
    $('#btnDual').addEventListener('click', openDual);
    $('#btnDualCancel').addEventListener('click', () => closeDual(true));
    $('#formDual').addEventListener('submit', doDualLogin);
    $('#maskDual').addEventListener('click', (e) => { if (e.target === e.currentTarget) closeDual(true); });
    $('#maskDual').addEventListener('keydown', (e) => { if (e.key === 'Escape') closeDual(true); });
    $('#btnLogout').addEventListener('click', async () => {
      try { await rpc('logout'); } catch (e) {}
      setLoggedOutView(); toast('已退出登录', false);
    });
    $('#btnRegister').addEventListener('click', openRegister);
    $('#btnQuickReg').addEventListener('click', openRegister);
    $('#btnCdk').addEventListener('click', openCdk);
    $('#btnQuickCdk').addEventListener('click', openCdk);

    function openRegister() {
      $('#iptRegUser').value = ''; $('#iptRegPass').value = ''; $('#iptRegPass2').value = '';
      hint('regHint', '');
      toggle('maskRegister', true);
    }

    // 设置页
    $('#btnSettingsSave').addEventListener('click', saveSettings);
    $('#btnSettingsReset').addEventListener('click', () => {
      STATE.appSettings = { autoCloseAfterLaunch: false, minimizeToTray: false, localDebug: false };
      loadSettingsForm();
      toast('已恢复默认值，请点击「保存设置」生效', false);
    });

    // PVF 重试
    $('#btnPvfRetry').addEventListener('click', doPVFUpdate);

    // 客户端文件完整性
    $('#btnClientFilesCheck').addEventListener('click', checkClientFiles);
    $('#btnClientFilesRepair').addEventListener('click', repairClientFiles);

    // 模态
    $('#btnRegCancel').addEventListener('click', () => toggle('maskRegister', false));
    $('#btnRegOk').addEventListener('click', doRegister);
    $('#btnCdkCancel').addEventListener('click', () => toggle('maskCdk', false));
    $('#btnCdkOk').addEventListener('click', doCdkRedeem);
    $('#btnSelfUpdateOk').addEventListener('click', () => { rpc('quit').catch(() => {}); });
    ['maskRegister', 'maskCdk', 'maskSelfUpdate', 'maskBugReport'].forEach(id => {
      $('#' + id).addEventListener('click', (e) => { if (e.target === e.currentTarget) toggle(id, false); });
    });

    // Bug 反馈（账号化：必须登录后才能提交/查看，提交必选出问题的角色）
    let bugShotFile = '';
    let bugLastRange = null;
    // 记住描述框里最后一次光标位置：点工具栏按钮/选图后焦点会离开编辑区，
    // 插入图片前必须把选区还原回去，否则 execCommand 无处可插。
    function bugSaveRange() {
      const ed = $('#bugBody');
      const sel = window.getSelection();
      if (sel && sel.rangeCount && ed.contains(sel.anchorNode)) {
        bugLastRange = sel.getRangeAt(0).cloneRange();
      }
    }
    function bugRestoreFocus() {
      const ed = $('#bugBody');
      ed.focus();
      const sel = window.getSelection();
      if (!sel) return;
      sel.removeAllRanges();
      if (bugLastRange && ed.contains(bugLastRange.startContainer)) {
        sel.addRange(bugLastRange);
      } else {
        const r = document.createRange();
        r.selectNodeContents(ed);
        r.collapse(false);
        sel.addRange(r);
      }
    }
    const BUG_STATUS_TXT = { open: '待处理', resolved: '已解决', closed: '已关闭' };

    // 提交反馈 / 我的反馈 两个标签页切换
    function switchBugTab(tab) {
      $('#bugTabSubmit').classList.toggle('active', tab === 'submit');
      $('#bugTabMine').classList.toggle('active', tab === 'mine');
      toggle('bugSubmitPane', tab === 'submit');
      toggle('bugMinePane', tab === 'mine');
    }

    // 角色下拉：复用 CDK 的角色链路（cdkCharacters，登录态二次验证后拉取）
    async function loadBugChars() {
      const sel = $('#selBugChar');
      sel.innerHTML = '<option value="">加载中…</option>';
      sel.disabled = true;
      hint('bugCharHint', '');
      try {
        const res = await rpc('cdkCharacters');
        const chars = (res && res.characters) || [];
        sel.innerHTML = '';
        if (chars.length === 0) {
          sel.innerHTML = '<option value="">（无角色，请先进游戏创建）</option>';
          hint('bugCharHint', '该账号还没有角色，先进游戏创建后再来提交', true);
          return;
        }
        for (const c of chars) {
          const opt = document.createElement('option');
          opt.value = c.name; // 服务端按角色名落库
          opt.textContent = c.name + '（Lv.' + c.level + '）';
          sel.appendChild(opt);
        }
        sel.disabled = false;
      } catch (e) {
        sel.innerHTML = '<option value="">（角色加载失败，请重开弹窗）</option>';
        hint('bugCharHint', e.message || String(e), true);
      }
    }

    // 状态徽章：open=待处理(灰) resolved=已解决(绿) closed=已关闭(灰暗)
    function bugStatusBadge(st) {
      const cls = st === 'resolved' ? 'resolved' : (st === 'closed' ? 'closed' : 'open');
      return '<span class="bug-badge ' + cls + '">' + esc(BUG_STATUS_TXT[st] || st || '待处理') + '</span>';
    }

    // 富文本 body 只显示纯文本摘要（去标签 + 压缩空白 + 截断）
    function bugPlainSummary(html) {
      const div = document.createElement('div');
      div.innerHTML = html || '';
      const text = (div.textContent || '').replace(/\s+/g, ' ').trim();
      return text.length > 80 ? text.slice(0, 80) + '…' : text;
    }

    // 拉取并渲染「我的反馈」（服务端按登录账号隔离，只看得到自己的）
    async function loadBugMine() {
      const list = $('#bugMineList');
      hint('bugMineHint', '加载中…');
      list.innerHTML = '';
      try {
        const r = await rpc('bugMyReports');
        const items = (r && r.items) || [];
        hint('bugMineHint', items.length ? ('共 ' + items.length + ' 条反馈') : '');
        if (!items.length) {
          list.innerHTML = '<div class="hint" style="padding:18px 0;text-align:center">还没有提交过反馈</div>';
          return;
        }
        for (const it of items) {
          const d = document.createElement('div');
          d.className = 'bug-mine-item';
          const time = it.created_at ? new Date(it.created_at).toLocaleString() : '';
          let html = '<div class="bug-mine-head"><span class="bug-mine-title">' + esc(it.title) + '</span>'
            + bugStatusBadge(it.status) + '</div>'
            + '<div class="bug-mine-meta"><span>' + esc(it.category || '') + '</span>'
            + (it.character_name ? '<span>角色：' + esc(it.character_name) + '</span>' : '')
            + (time ? '<span>' + esc(time) + '</span>' : '') + '</div>';
          const summary = bugPlainSummary(it.body);
          if (summary) html += '<div class="bug-mine-body">' + esc(summary) + '</div>';
          // 已解决的展开显示解决说明（GM 端存的是富文本，直接渲染）
          if (it.status === 'resolved' && it.resolution) {
            html += '<div class="bug-mine-reso"><b>解决说明：</b><div>' + it.resolution + '</div></div>';
          }
          d.innerHTML = html;
          list.appendChild(d);
        }
      } catch (e) {
        hint('bugMineHint', e.message || String(e), true);
      }
    }

    $('#btnBugReport').addEventListener('click', () => {
      if (!STATE.loggedIn) { toast('请先登录后再提交反馈', true); return; }
      $('#selBugCat').value = 'bug';
      $('#selBugSev').value = 'medium';
      $('#iptBugTitle').value = '';
      $('#bugBody').innerHTML = '';
      $('#bugHint').textContent = '';
      $('#bugShotRow').style.display = 'none';
      $('#bugShotName').textContent = '';
      bugShotFile = '';
      $('#bugFileInput').value = '';
      switchBugTab('submit');
      toggle('maskBugReport', true);
      loadBugChars();
    });
    $('#bugTabSubmit').addEventListener('click', () => switchBugTab('submit'));
    $('#bugTabMine').addEventListener('click', () => { switchBugTab('mine'); loadBugMine(); });
    $('#btnBugMineRefresh').addEventListener('click', loadBugMine);
    $('#btnBugMineClose').addEventListener('click', () => toggle('maskBugReport', false));
    $('#btnBugCancel').addEventListener('click', () => toggle('maskBugReport', false));
    $('#bugBody').addEventListener('keyup', bugSaveRange);
    $('#bugBody').addEventListener('mouseup', bugSaveRange);
    $$('#bugEditor .rt-toolbar button[data-cmd]').forEach(btn => {
      // mousedown 必须拦住：否则焦点落到按钮上，编辑区选区丢失，execCommand 全部失效
      btn.addEventListener('mousedown', (e) => e.preventDefault());
      btn.addEventListener('click', (e) => {
        e.preventDefault();
        const cmd = btn.dataset.cmd;
        bugRestoreFocus();
        if (cmd === 'insertImage') { bugSaveRange(); $('#bugFileInput').click(); return; }
        document.execCommand(cmd, false, null);
        bugSaveRange();
      });
    });
    $('#bugFileInput').addEventListener('change', async (e) => {
      const file = e.target.files && e.target.files[0];
      if (!file) return;
      if (!/^image\//.test(file.type)) { toast('请选择图片文件', true); return; }
      if (file.size > 1 << 20) { toast('图片超过 1MB', true); return; }
      try {
        const base64 = await new Promise((res, rej) => {
          const fr = new FileReader(); fr.onload = () => res(fr.result); fr.onerror = rej; fr.readAsDataURL(file);
        });
        toast('图片上传中…');
        const r = await rpc('uploadBugScreenshot', { filename: file.name, data: base64 });
        bugRestoreFocus();
        document.execCommand('insertImage', false, r.url);
        bugSaveRange();
        bugShotFile = r.file;
        $('#bugShotPreview').src = r.url;
        $('#bugShotName').textContent = file.name + ' · ' + Math.round(r.size / 1024) + ' KB';
        $('#bugShotRow').style.display = 'flex';
        toast('图片已插入');
      } catch (err) { toast('图片上传失败：' + (err.message || err), true); }
    });
    $('#btnBugShotUpload').addEventListener('click', () => { bugSaveRange(); $('#bugFileInput').click(); });
    $('#btnBugShotRemove').addEventListener('click', () => {
      bugShotFile = ''; $('#bugShotRow').style.display = 'none'; $('#bugFileInput').value = '';
    });
    $('#btnBugSubmit').addEventListener('click', async () => {
      const character = $('#selBugChar').value;
      const title = $('#iptBugTitle').value.trim();
      const body = $('#bugBody').innerHTML.trim();
      if (!character) { $('#bugHint').textContent = '请选择出问题的角色'; $('#bugHint').className = 'hint'; return; }
      if (!title) { $('#bugHint').textContent = '请填写问题标题'; $('#bugHint').className = 'hint'; return; }
      if (!body || body === '<br>' || body === '<p><br></p>') { $('#bugHint').textContent = '请填写详细描述'; $('#bugHint').className = 'hint'; return; }
      $('#bugHint').textContent = '提交中…';
      $('#btnBugSubmit').disabled = true;
      try {
        const r = await rpc('bugReport', {
          character, title, category: $('#selBugCat').value, severity: $('#selBugSev').value,
          body, screenshot: bugShotFile,
        });
        $('#bugHint').textContent = r.message || '提交成功！';
        setTimeout(() => toggle('maskBugReport', false), 1200);
        toast('反馈已提交，感谢您的帮助！');
      } catch (err) {
        $('#bugHint').textContent = '提交失败：' + (err.message || err);
      } finally { $('#btnBugSubmit').disabled = false; }
    });

    // 标题栏拖动（WebView2 不支持 CSS -webkit-app-region）；双击切换全屏。
    // 不能依赖 dblclick 事件：首次 mousedown 已让 Go 侧进入系统拖动模态循环，
    // 第二次点击的 dblclick 会被系统循环吞掉，用「时间 + 位移」双阈值自行判定。
    let lastTbDown = { t: 0, x: 0, y: 0 };
    $('#titlebar').addEventListener('mousedown', (e) => {
      if (e.button !== 0) return;
      if (e.target.closest('button')) return;
      const now = Date.now();
      const isDouble = now - lastTbDown.t < 420 &&
        Math.abs(e.screenX - lastTbDown.x) < 6 && Math.abs(e.screenY - lastTbDown.y) < 6;
      lastTbDown = { t: now, x: e.screenX, y: e.screenY };
      if (isDouble) { lastTbDown.t = 0; toggleMaximize(); return; }
      rpc('windowDrag').catch(() => {});
    });

    window.addEventListener('resize', reflowOpenRows);

    // 公告富文本：配图异步加载会改变行高，加载完成后重算手风琴高度
    document.addEventListener('load', (e) => {
      if (e.target && e.target.tagName === 'IMG' && e.target.closest && e.target.closest('.ann-row-body')) reflowOpenRows();
    }, true);

    // 公告里的链接：拦下默认跳转（避免登录器窗口被导航走），交给系统浏览器打开
    document.addEventListener('click', (e) => {
      const a = e.target && e.target.closest ? e.target.closest('.ann-rich a') : null;
      if (!a) return;
      e.preventDefault();
      const href = a.getAttribute('href') || '';
      if (/^https?:\/\//i.test(href)) {
        rpc('openUrl', { url: href })
          .then(() => toast('已在系统浏览器中打开链接'))
          .catch(() => toast('链接：' + href));
      } else if (href) {
        toast('链接：' + href);
      }
    });

    // 初始化
    (async () => {
      try {
        const payload = await rpc('init');
        if (!payload) return;
        STATE.cfg = payload.config || {};
        const cfg = STATE.cfg;
        if (cfg.username) $('#iptUser').value = cfg.username;
        if (cfg.rememberPassword && cfg.password) {
          $('#iptPass').value = cfg.password;
          $('#chkRemember').checked = true;
        }
        // 应用设置
        if (payload.appSettings) {
          STATE.appSettings = payload.appSettings;
          STATE.defaultSettings = Object.assign({}, payload.appSettings);
        }
        loadSettingsForm();
        // 版本号
        const ver = 'v' + (payload.version || '');
        STATE.version = payload.version || '';
        $('#btnNavVersion').textContent = ver;
        $('#sideVer').textContent = ver;
        renderLauncherVer();
        // 背景
        applyBackground(payload.bg);
        // 客户端就位判断
        $('#verClient').textContent = cfg.clientPath ? '已配置' : '默认同目录';
        // 首屏
        showPage('home');
        if (cfg.serverAddr) {
          refreshAll(false);
        } else {
          setServerChip('offline');
          setPvfChip(null); setOnlineChip(null);
          loadAnnouncements();
          checkSelfUpdate(true);
          toast('未获取到服务器连接信息，请检查登录器随附配置', true);
        }
      } catch (e) {
        console.warn('初始化配置拉取失败：', e);
        toast('初始化失败：' + e.message, true);
      }
    })();

    // 顶栏状态每 30 秒自动刷新
    setInterval(() => { if (STATE.cfg.serverAddr) { refreshInfo(); refreshPing(); } }, 30000);
    // 公告每 5 分钟刷新
    setInterval(() => { if (STATE.cfg.serverAddr) loadAnnouncements(); }, 300000);
  });

})();
