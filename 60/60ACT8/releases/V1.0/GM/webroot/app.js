/* ACT8 网页 GM 前端（移植自 60ACT12 GM 开源 · 去假人 · 原生 JS，无第三方依赖） */
'use strict';

const $ = (s) => document.querySelector(s);
const $$ = (s) => Array.from(document.querySelectorAll(s));

const VIEW_META = {
  overview: ['总览', '服务端状态、存档与物品目录概览'],
  online: ['在线角色', '通过服务端 GM 控制口对在线角色执行指令'],
  accounts: ['账号与角色', '浏览账号/角色/背包；服务端离线时可改数值（写前自动备份）'],
  grant: ['发放物品', '搜索 PVF 物品目录并投递到角色邮箱'],
  events: ['活动开关', '全部运营活动（dnf_event_log）逐项开关，保存后 1 秒内热生效并同步给在线角色'],
  mods: ['MOD 开关', '全局 MOD 开关（如极限祭坛地图），切换后服务端实时读取生效，无需重启'],
  catalog: ['套装图鉴', '图鉴分布统计与 PVF 套装资料（只读）；单件搜索 / 发放请用「发放物品」页'],
  commands: ['GM 指令簿', '在线聊天框 // 指令速查与 GM 控制口协议'],
  about: ['关于与限制', '实现方式、边界与开源研究致谢'],
};

const state = {
  overview: null,
  online: null,
  selectedOnline: null,
  log: [],
  accounts: [],
  selectedAccountId: null,
  characters: [],
  selectedCharId: null,
  charDetail: null,
  inventory: [],
  grantChars: [],
  grantPick: null,
  grantSearchInit: false,
  grantCharsLoaded: false,
  events: null,
  mods: null,
  catalogMeta: null,
  sets: { loaded: false, list: [], selected: '', detail: null, q: '' },
  commandsRendered: false,
};

/* ---------------- 基础 ---------------- */
function esc(v) {
  return String(v ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}
function fmtNum(n) {
  const x = Number(n);
  if (!Number.isFinite(x)) return String(n ?? '');
  return x.toLocaleString('zh-CN');
}
function fmtSize(n) {
  n = Number(n) || 0;
  if (n >= 1073741824) return (n / 1073741824).toFixed(2) + ' GB';
  if (n >= 1048576) return (n / 1048576).toFixed(1) + ' MB';
  if (n >= 1024) return (n / 1024).toFixed(1) + ' KB';
  return n + ' B';
}
function nowTime() {
  const d = new Date();
  const p = (x) => String(x).padStart(2, '0');
  return `${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`;
}
let toastTimer = null;
function toast(msg, type = '') {
  const el = $('#toast');
  el.textContent = msg;
  el.className = 'toast ' + type;
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { el.hidden = true; }, type === 'err' ? 6500 : 4200);
}
async function api(path, body) {
  const opt = body !== undefined
    ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
    : {};
  let res;
  try { res = await fetch(path, opt); } catch (e) { throw new Error('无法连接网页 GM 服务: ' + e.message); }
  let data;
  try { data = await res.json(); } catch { throw new Error('接口返回不是 JSON（HTTP ' + res.status + '）'); }
  if (!data.ok) throw new Error(data.error || '操作失败');
  return data;
}
function kv(k, v, normal = false) {
  return `<div class="kv"><span class="k">${esc(k)}</span><span class="v ${normal ? 'normal' : ''}">${esc(v)}</span></div>`;
}

/* ---------------- 品质（客户端实际名称颜色） ---------------- */
// 通用配色（其余装备 / 道具）：按 [rarity] 0 普通(白) / 1 高级(蓝) / 2 稀有(紫) / 3 神器(粉) / 4 史诗(金) / 5 勇者(红)；
// 脚本没写 [rarity] 时客户端按默认白名显示 → 显示「普通（默认）」（虚线徽章）。
// 专用配色（装扮 9 部位 / 宠物 [creature]，客户端 0x48b0b0 / 0x48af80）：仅 [rarity]==2 显示紫色，其余（含未写 [rarity]）一律金色。
// item.rarity 为客户端实际色档（0..5），item.color_rule = avatar / creature / rarity。
const RARITY_SHORT = { 0: '普通', 1: '高级', 2: '稀有', 3: '神器', 4: '史诗', 5: '勇者' };
const COLOR_SHORT = { 0: '白色', 1: '蓝色', 2: '紫色', 3: '粉色', 4: '金色', 5: '红色' };
function rarityLabel(v) { return RARITY_SHORT[String(v)] || '普通'; }
function rarityClass(v) { const n = Number(v); return n >= 0 && n <= 5 ? 'rar-' + n : 'rar-none'; }
function qualityTitle(item) {
  if (!item) return '';
  if (item.color_rule === 'avatar') {
    if (item.rarity === 2) return '客户端装扮名称颜色：紫色（稀有装扮，[rarity] ' + item.rarity_raw + '）';
    return '客户端装扮专用配色：除稀有装扮（[rarity] 2 → 紫色）外一律金色' + (item.rarity_default ? '；本件 PVF 未写 [rarity]，客户端仍显示金色（不是白色）' : '；本件 [rarity] ' + item.rarity_raw);
  }
  if (item.color_rule === 'creature') {
    if (item.rarity === 2) return '客户端宠物名称颜色：紫色（[rarity] 2）';
    return '客户端宠物专用配色：除 [rarity] 2（紫色）外一律金色' + (item.rarity_default ? '；本件 PVF 未写 [rarity]，客户端仍显示金色' : '；本件 [rarity] ' + item.rarity_raw);
  }
  if (item.rarity_default) return 'PVF 未写 [rarity]：客户端按默认白色（普通）显示';
  return '客户端名称颜色：' + (COLOR_SHORT[item.rarity] || '') + '（' + (item.rarity_label || rarityLabel(item.rarity)) + '）';
}
function rarityBadge(item) {
  const label = item.rarity_label || rarityLabel(item.rarity);
  const dash = item.rarity_default && item.color_rule === 'rarity' ? ' rar-default' : '';
  return `<span class="rarity ${rarityClass(item.rarity)}${dash}" title="${esc(qualityTitle(item))}">${esc(label)}</span>`;
}
function qualityCell(item) {
  let html = rarityBadge(item);
  if (item.kind === '装扮' && item.avatar_grade_label) {
    html += `<div class="qsub" title="装扮品级来自 PVF [grade]（与名称颜色无关）">${esc(item.avatar_grade_label)}</div>`;
  }
  return html;
}
function rarityName(item) {
  return `<span class="rname ${rarityClass(item.rarity)}">${esc(item.name)}</span>`;
}

/* ---------------- 穿戴限制（PVF [minimum level] / [usable job]；道具无此概念） ---------------- */
function levelText(i) {
  if (!i || i.kind === '道具') return '—';
  return i.min_level > 0 ? 'Lv.' + i.min_level : '无限制';
}
function jobText(i) {
  if (!i || i.kind === '道具') return '—';
  return i.job_text || '全职业';
}
function levelCell(i) {
  if (!i || i.kind === '道具') return '<span class="muted">—</span>';
  return i.min_level > 0 ? `<span class="tag lv">Lv.${i.min_level}</span>` : '<span class="muted">无限制</span>';
}
function jobCell(i) {
  if (!i || i.kind === '道具') return '<span class="muted">—</span>';
  const t = i.job_text || '全职业';
  return t === '全职业' ? '<span class="muted">全职业</span>' : `<span class="tag job">${esc(t)}</span>`;
}

/* ---------------- 导航 ---------------- */
function switchView(view, force = false) {
  let sub = '';
  const slash = view.indexOf('/');
  if (slash > 0) { sub = view.slice(slash + 1); view = view.slice(0, slash); }
  if (!VIEW_META[view]) view = 'overview';
  $$('.nav-item').forEach((b) => b.classList.toggle('active', b.dataset.view === view));
  $$('.view').forEach((v) => v.classList.toggle('active', v.id === 'view-' + view));
  $('#pageTitle').textContent = VIEW_META[view][0];
  $('#pageCrumb').textContent = VIEW_META[view][1];
  try {
    const hash = view;
    if (location.hash.slice(1) !== hash) history.replaceState(null, '', '#' + hash);
  } catch (_) { }
  if (view === 'overview') loadOverview(force);
  else if (view === 'online') loadOnline();
  else if (view === 'accounts') loadAccounts();
  else if (view === 'grant') initGrant();
  else if (view === 'events') loadEvents();
  else if (view === 'mods') loadMods();
  else if (view === 'catalog') initCatalog();
  else if (view === 'commands') renderCommands();
  else if (view === 'about') renderAbout();
}

async function fetchOverview() {
  const d = await api('/api/overview');
  state.overview = d;
  $('#pillServer').className = 'pill ' + (d.online ? 'ok' : 'bad');
  $('#pillServer').innerHTML = `<i class="dot"></i>${d.online ? '服务端在线' : '服务端离线'}`;
  $('#pillServer').title = d.online_error || ('GM 控制口 127.0.0.1:' + d.gm_control_port);
  $('#pillOnline').className = 'pill ' + (d.online ? 'ok' : '');
  $('#pillOnline').innerHTML = `<i class="dot"></i>在线 ${d.online_count}`;
  $('#pillCatalog').className = 'pill ok';
  $('#pillCatalog').innerHTML = `<i class="dot"></i>目录 ${fmtNum(d.catalog_count)}`;
  return d;
}

/* ---------------- 总览 ---------------- */
async function loadOverview(force) {
  try {
    const d = await fetchOverview();
    renderOverview(d);
  } catch (e) {
    $('#overviewCards').innerHTML = `<div class="error-box">读取总览失败: ${esc(e.message)}</div>`;
  }
  if (!force) { /* 首次也需要渲染 */ }
  renderAbout();
}
function renderOverview(d) {
  $('#overviewCards').innerHTML = `
    <div class="card accent"><div class="label">账号总数</div><div class="value">${fmtNum(d.accounts)}<small>个</small></div></div>
    <div class="card"><div class="label">角色总数</div><div class="value">${fmtNum(d.characters)}<small>个</small></div></div>
    <div class="card ${d.online ? 'accent' : ''}"><div class="label">在线角色</div><div class="value">${fmtNum(d.online_count)}<small>人</small></div></div>
    <div class="card"><div class="label">物品目录</div><div class="value">${fmtNum(d.catalog_count)}<small>件</small></div></div>
    <div class="card"><div class="label">自动备份</div><div class="value">${fmtNum(d.backup_count)}<small>份</small></div></div>`;
  $('#overviewEnv').innerHTML =
    kv('服务端状态', d.online ? '在线（GM 控制口 127.0.0.1 可达）' : '离线 — ' + (d.online_error || ''), true) +
    kv('服务端主端口', d.core_port) +
    kv('GM 控制口', d.gm_control_port) +
    kv('网页 GM 端口', d.web_port) +
    kv('数据目录', d.data_dir) +
    kv('存档库', d.db_path + (d.db_exists ? '（' + fmtSize(d.db_size) + '）' : '（不存在）')) +
    kv('数据库状态', d.db_error ? '错误: ' + d.db_error : '可读', true) +
    kv('PVF 文件', d.pvf_path + '（' + fmtSize(d.pvf_size) + '）') +
    kv('客户端目录', d.client_dir || '（未配置）');
  fillAboutEnv(d);
}
function fillAboutEnv(d) {
  const el = $('#aboutEnv');
  if (!el || !d) return;
  el.innerHTML =
    kv('数据目录', d.data_dir) + kv('存档库', d.db_path) +
    kv('PVF 文件', d.pvf_path) + kv('客户端目录', d.client_dir || '（未配置）') +
    kv('服务端主端口', d.core_port) + kv('GM 控制口', d.gm_control_port) +
    kv('网页 GM 端口', d.web_port) + kv('物品目录条目', fmtNum(d.catalog_count)) +
    kv('备份目录', d.data_dir + '\\webgm-backups');
}

/* ---------------- 在线角色 ---------------- */
async function loadOnline() {
  const st = $('#onlineState');
  try {
    const d = await api('/api/online');
    state.online = d;
    if (state.selectedOnline) {
      const found = (d.characters || []).find((c) => c.account_id === state.selectedOnline.account_id && c.character_id === state.selectedOnline.character_id);
      state.selectedOnline = found || null;
    }
    renderOnline();
  } catch (e) {
    st.hidden = false;
    st.innerHTML = `<div class="error-box">${esc(e.message)}</div>`;
  }
}
function renderOnline() {
  const d = state.online;
  const st = $('#onlineState');
  const tbl = $('#onlineTable');
  const panel = $('#onlinePanel');
  if (!d) { st.hidden = false; st.textContent = '加载中…'; return; }
  if (!d.online) {
    st.hidden = false;
    st.innerHTML = `<div class="error-box"><b>游戏服务端未在线：</b>${esc(d.error || 'GM 控制口不可达')}<br>` +
      `请先启动服务端（GM 控制口 <code>127.0.0.1:${esc(d.port)}</code>），再刷新本页。服务端离线时仍可在「账号与角色 / 发放物品」中操作存档。</div>`;
    tbl.innerHTML = '';
    panel.hidden = true;
    return;
  }
  const chars = d.characters || [];
  if (chars.length === 0) {
    st.hidden = false;
    st.innerHTML = '<div class="warn-box">服务端在线，但当前没有进入城镇/副本的在线角色（只见于选角界面不算在线）。进入游戏后再刷新。</div>';
  } else {
    st.hidden = true;
  }
  tbl.innerHTML = `<thead><tr><th>账号 ID</th><th>角色 ID</th><th>角色名</th><th class="num">等级</th><th>GM 权限</th><th>操作</th></tr></thead><tbody>` +
    chars.map((c) => {
      const sel = state.selectedOnline && state.selectedOnline.character_id === c.character_id && state.selectedOnline.account_id === c.account_id;
      return `<tr data-acc="${c.account_id}" data-char="${c.character_id}" class="${sel ? 'sel' : ''}">
        <td class="num">${c.account_id}</td><td class="num">${c.character_id}</td><td>${esc(c.name)}</td><td class="num">${c.level}</td>
        <td>${c.enabled ? '<span class="tag on">GM 已开</span>' : '<span class="tag">普通</span>'}</td><td><span class="tag">${sel ? '已选中' : '点击选择'}</span></td></tr>`;
    }).join('') + '</tbody>';
  tbl.querySelectorAll('tbody tr').forEach((tr) => {
    tr.onclick = () => {
      const c = chars.find((x) => x.account_id === Number(tr.dataset.acc) && x.character_id === Number(tr.dataset.char));
      if (!c) return;
      state.selectedOnline = c;
      renderOnline();
    };
  });
  if (!state.selectedOnline) { panel.hidden = true; return; }
  const c = state.selectedOnline;
  panel.hidden = false;
  $('#onlineTarget').textContent = `${c.name}（账号 ${c.account_id} / 角色 ${c.character_id} · Lv.${c.level}）`;
  const badge = $('#onlineGmBadge');
  badge.className = 'badge ' + (c.enabled ? 'on' : 'off');
  badge.textContent = c.enabled ? '账号 GM 权限：已开启' : '账号 GM 权限：未开启';
  renderCmdLog();
}
function renderCmdLog() {
  const box = $('#cmdLog');
  if (!state.log.length) { box.innerHTML = '<div class="empty small">指令发送记录将显示在这里</div>'; return; }
  box.innerHTML = state.log.map((x) =>
    `<div class="line"><span class="t">${esc(x.t)}</span><span class="c">${esc(x.cmd)}</span><span class="r ${x.ok ? 'ok' : 'err'}">${esc(x.msg)}</span></div>`).join('');
  box.scrollTop = box.scrollHeight;
}
async function sendGm(cmd) {
  const c = state.selectedOnline;
  if (!c) { toast('请先在上方选择在线角色', 'err'); return; }
  const entry = { t: nowTime(), cmd, ok: true, msg: '已进入执行队列' };
  try {
    const d = await api('/api/gm-command', { account_id: c.account_id, character_id: c.character_id, command: cmd });
    entry.ok = true;
    entry.msg = d.message || '已进入执行队列';
    toast(cmd + ' → 已发送', 'ok');
  } catch (e) {
    entry.ok = false;
    entry.msg = e.message;
    toast('指令失败: ' + e.message, 'err');
  }
  state.log.push(entry);
  if (state.log.length > 60) state.log.splice(0, state.log.length - 60);
  renderCmdLog();
  if (entry.ok) setTimeout(() => { if ($('#view-online').classList.contains('active')) loadOnline(); }, 1600);
}

/* ---------------- 账号与角色 ---------------- */
async function loadAccounts() {
  try {
    const q = encodeURIComponent($('#accSearch').value.trim());
    const d = await api('/api/accounts?q=' + q);
    state.accounts = d.accounts || [];
    renderAccounts();
    if (state.selectedAccountId && !state.accounts.some((a) => a.account_id === state.selectedAccountId)) {
      state.selectedAccountId = null; state.characters = []; state.selectedCharId = null; state.charDetail = null; state.inventory = [];
      renderCharacters(); hideCharDetail();
    } else if (state.selectedAccountId) {
      await loadCharacters(state.selectedAccountId);
    } else if (state.accounts.length) {
      // 2026-12-21 phase12：默认选中第一个账号，进入页面即可看到角色列表与「OP·105度游戏管家」开关
      state.selectedAccountId = state.accounts[0].account_id;
      renderAccounts();
      await loadCharacters(state.selectedAccountId);
    } else {
      $('#charTable').innerHTML = ''; $('#accTarget').textContent = '';
      hideCharDetail();
    }
  } catch (e) {
    $('#accTable').innerHTML = `<tbody><tr><td><div class="error-box">${esc(e.message)}</div></td></tr></tbody>`;
  }
}
function renderAccounts() {
  const tbl = $('#accTable');
  if (!state.accounts.length) { tbl.innerHTML = '<tbody><tr><td><div class="empty">没有匹配的账号</div></td></tr></tbody>'; return; }
  tbl.innerHTML = `<thead><tr><th>ID</th><th>账号</th><th class="num">角色</th><th class="num">点券</th><th>GM</th></tr></thead><tbody>` +
    state.accounts.map((a) => {
      const sel = a.account_id === state.selectedAccountId;
      return `<tr data-id="${a.account_id}" class="${sel ? 'sel' : ''}"><td class="num">${a.account_id}</td><td>${esc(a.account_name)}</td>
        <td class="num">${a.char_count}</td><td class="num">${fmtNum(a.cera)}</td>
        <td>${a.gm_enabled ? '<span class="tag on">是</span>' : '<span class="tag">否</span>'}</td></tr>`;
    }).join('') + '</tbody>';
  tbl.querySelectorAll('tbody tr').forEach((tr) => {
    tr.onclick = () => { state.selectedAccountId = Number(tr.dataset.id); renderAccounts(); loadCharacters(state.selectedAccountId); };
  });
}
async function loadCharacters(accountId) {
  try {
    const d = await api('/api/characters?account_id=' + accountId);
    state.characters = d.characters || [];
    const acc = state.accounts.find((a) => a.account_id === accountId);
    $('#accTarget').textContent = acc ? `${acc.account_name}（ID ${accountId}）` : `ID ${accountId}`;
    renderCharacters();
    const keep = state.characters.find((c) => c.character_id === state.selectedCharId);
    if (keep) await selectChar(keep.character_id, true); else { state.selectedCharId = null; hideCharDetail(); }
  } catch (e) {
    $('#charTable').innerHTML = `<tbody><tr><td><div class="error-box">${esc(e.message)}</div></td></tr></tbody>`;
  }
}
function renderCharacters() {
  const tbl = $('#charTable');
  if (!state.characters.length) { tbl.innerHTML = '<tbody><tr><td><div class="empty">该账号下没有角色</div></td></tr></tbody>'; return; }
  tbl.innerHTML = `<thead><tr><th>角色 ID</th><th>名称</th><th class="num">等级</th><th class="num">金币</th><th>职业/转职</th><th class="qol-col">OP·105度游戏管家</th></tr></thead><tbody>` +
    state.characters.map((c) => {
      const sel = c.character_id === state.selectedCharId;
      const qon = !!c.qol_guard;
      return `<tr data-id="${c.character_id}" class="${sel ? 'sel' : ''}"><td class="num">${c.character_id}</td><td>${esc(c.name)}</td>
        <td class="num">${c.level}</td><td class="num">${fmtNum(c.gold)}</td><td>${esc(c.job_line || c.job_label || c.job)}</td>
        <td class="qol-col"><button class="qol-sw ${qon ? 'on' : ''}" data-cid="${c.character_id}" title="开启后该角色在游戏内按 ~ 可呼出「OP·105度游戏管家」内辅；关闭后无法呼出"><span class="led"></span>${qon ? '已开启' : '未开启'}</button></td></tr>`;
    }).join('') + '</tbody>';
  tbl.querySelectorAll('tbody tr').forEach((tr) => {
    tr.onclick = () => selectChar(Number(tr.dataset.id));
    const sw = tr.querySelector('.qol-sw');
    if (sw) sw.onclick = (ev) => { ev.stopPropagation(); toggleQolGuard(sw); };
  });
}
async function toggleQolGuard(btn) {
  const cid = Number(btn.dataset.cid);
  const c = state.characters.find((x) => x.character_id === cid);
  if (!c) return;
  const next = !c.qol_guard;
  btn.disabled = true;
  try {
    const d = await api('/api/qol-guard', { character_id: cid, enabled: next });
    c.qol_guard = !!d.enabled;
    toast(`「OP·105度游戏管家」${c.name}：${c.qol_guard ? '已开启，游戏内按 ~ 可呼出内辅（角色在线即时生效）' : '已关闭，该角色无法呼出内辅'}`, 'ok');
    renderCharacters();
    if (state.charDetail && state.charDetail.character_id === cid) { state.charDetail.qol_guard = c.qol_guard; renderCharDetail(); }
  } catch (e) {
    btn.disabled = false;
    toast('切换管家开关失败: ' + e.message, 'err');
  }
}
function hideCharDetail() {
  $('#charDetail').hidden = true;
  $('#invTable').innerHTML = '';
  $('#invHint').textContent = '选择角色后显示';
}
async function selectChar(id, silent) {
  state.selectedCharId = id;
  renderCharacters();
  try {
    const [cd, inv] = await Promise.all([api('/api/character?id=' + id), api('/api/inventory?character_id=' + id)]);
    state.charDetail = cd.character;
    state.inventory = inv.items || [];
    renderCharDetail();
    renderInventory();
    if (!silent) toast('已加载角色 ' + cd.character.name);
  } catch (e) {
    toast('读取角色失败: ' + e.message, 'err');
  }
}
function renderCharDetail() {
  const c = state.charDetail;
  if (!c) { hideCharDetail(); return; }
  $('#charDetail').hidden = false;
  $('#charDetailName').textContent = `${c.name}`;
  $('#charDetailTag').textContent = `角色 #${c.character_id} · 账号 #${c.account_id} ${c.account_name || ''}`;
  const jobNames = ['鬼剑士', '格斗家', '男神枪手', '魔法师', '圣职者', '女神枪手', '盗贼'];
  $('#charStats').innerHTML =
    kv('等级 / 经验', `${c.level} / ${fmtNum(c.exp)}`) +
    kv('职业 / 转职 / 觉醒', `${c.job_line || jobNames[c.job] || c.job}（job=${c.job} · grow=${c.grow_type} · awaken=${c.awakening_type}）`, true) +
    kv('金币', fmtNum(c.gold)) + kv('复活币', fmtNum(c.revival_coins)) + kv('胜点', fmtNum(c.win_points)) +
    kv('点券（账号）', fmtNum(c.cera)) + kv('账号 GM', c.gm_enabled ? '已开启' : '未开启', true) +
    kv('OP·105度游戏管家', c.qol_guard ? '已开启（游戏内按 ~ 呼出内辅）' : '未开启（不可呼出内辅）', true) +
    kv('疲劳（已用/上限）', `${c.used_fatigue} / ${c.max_fatigue}`) +
    kv('SP', `${c.skill_points} / ${c.skill_points2}`) +
    kv('PvP 段位 / 经验', `${c.pvp_grade} / ${fmtNum(c.pvp_exp)}`) +
    kv('MaxHP / MaxMP', `${c.max_hp} / ${c.max_mp}`) +
    kv('四维 力/智/体/精', `${c.strength} / ${c.intelligence} / ${c.vitality} / ${c.spirit}`) +
    kv('位置 城镇/区域', `${c.town_id} / ${c.area_id} (${c.pos_x},${c.pos_y})`) +
    kv('最后更新', c.updated_at, true);
  $('#edCera').value = c.cera;
  $('#edGm').checked = !!c.gm_enabled;
  $('#edGold').value = c.gold;
  $('#edCoin').value = c.revival_coins;
  $('#edWin').value = c.win_points;
  updateEditHint();
}
function updateEditHint() {
  const el = $('#editHint');
  const online = state.overview && state.overview.online;
  el.innerHTML = online
    ? '<span style="color:#ffe1ad">当前服务端在线：离线修改会被服务端拒绝（避免内存与存档不一致）。请先运行「停止服务端.cmd」，或改用「在线角色」页的 GM 指令。物品发放与备份不受影响。</span>'
    : '离线模式：保存前会自动备份整库到 <code>runtime\\webgm-backups\\</code>；启动服务端并选角后生效。等级/经验/技能修改请用在线 GM 指令。';
}
function renderInventory() {
  const tbl = $('#invTable');
  $('#invHint').textContent = state.charDetail ? `角色 ${state.charDetail.name}（${state.inventory.length} 条）` : '选择角色后显示';
  if (!state.inventory.length) { tbl.innerHTML = '<tbody><tr><td><div class="empty">背包为空</div></td></tr></tbody>'; return; }
  const spaceNames = { 0: '主背包/装备', 1: '装扮', 7: '宠物/徽章' };
  tbl.innerHTML = `<thead><tr><th>空间</th><th class="num">槽位</th><th class="num">物品 ID</th><th>名称</th><th>类别</th><th class="num">数量</th><th class="num">耐久</th><th class="num">强化</th></tr></thead><tbody>` +
    state.inventory.map((it) => `<tr><td>${esc(spaceNames[it.space] ?? ('空间 ' + it.space))}</td><td class="num">${it.slot}</td>
      <td class="num">${it.item_id}</td><td class="wrap">${esc(it.name)}</td><td>${esc(it.kind)}</td>
      <td class="num">${fmtNum(it.count)}</td><td class="num">${it.durability}</td>
      <td class="num">${it.enhance_type || it.enhance_value ? '+' + it.enhance_value + '(' + it.enhance_type + ')' : '—'}</td></tr>`).join('') + '</tbody>';
}
async function saveAccountEdit() {
  const c = state.charDetail;
  if (!c) return;
  const cera = Number($('#edCera').value);
  const gm = $('#edGm').checked;
  if (!Number.isInteger(cera) || cera < 0) { toast('点券需为非负整数', 'err'); return; }
  try {
    const d = await api('/api/offline/account', { account_id: c.account_id, cera, gm_enabled: gm });
    toast(d.message || '账号已保存', 'ok');
    await loadAccounts();
  } catch (e) { toast('保存失败: ' + e.message, 'err'); }
}
async function saveCharEdit() {
  const c = state.charDetail;
  if (!c) return;
  const gold = Number($('#edGold').value), coin = Number($('#edCoin').value), win = Number($('#edWin').value);
  for (const [n, v] of [['金币', gold], ['复活币', coin], ['胜点', win]]) {
    if (!Number.isInteger(v) || v < 0) { toast(n + '需为非负整数', 'err'); return; }
  }
  try {
    const d = await api('/api/offline/character', { character_id: c.character_id, gold, revival_coins: coin, win_points: win });
    toast(d.message || '角色已保存', 'ok');
    await selectChar(c.character_id, true);
    await loadAccounts();
  } catch (e) { toast('保存失败: ' + e.message, 'err'); }
}
async function questClear(mode, label) {
  const c = state.charDetail;
  if (!c) { toast('请先选择角色', 'err'); return; }
  const cmd = mode === 'all' ? '//questclear' : '//questclear ' + mode;
  if (!confirm(`确认对角色「${c.name}」（#${c.character_id}）执行「${label}」？\n\n将按 ACT8 任务规则结算全部符合条件的任务：每个任务发放经验/金币/物品奖励，背包放不下的物品自动改发系统邮件。\n需要该角色在线且身处城镇（副本内请先回城）。`)) return;
  try {
    const d = await api('/api/gm-command', { account_id: c.account_id, character_id: c.character_id, command: cmd });
    toast(`${label} → 已提交（结果请看游戏内聊天提示）`, 'ok');
    setTimeout(() => { if (state.charDetail && state.charDetail.character_id === c.character_id) selectChar(c.character_id, true); }, 2600);
  } catch (e) {
    toast('发送失败: ' + e.message + '（需角色在线并进入城镇、且账号已开启 GM）', 'err');
  }
}

/* ---------------- 发放物品 ---------------- */
async function initGrant() {
  if (!state.grantCharsLoaded) {
    state.grantCharsLoaded = true;
    await loadGrantChars();
  }
  if (!state.grantSearchInit) {
    state.grantSearchInit = true;
    try { await ensureCatalogMeta(); } catch (e) { toast('读取品质/细分列表失败: ' + e.message, 'err'); }
    searchGrant();
    let timer = null;
    $('#grantSearch').addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(searchGrant, 260); });
    $('#grantSearch').addEventListener('keydown', (e) => { if (e.key === 'Enter') { clearTimeout(timer); searchGrant(); } });
    const btnReset = $('#btnGrantReset');
    if (btnReset) btnReset.addEventListener('click', resetGrantFilters);
    $('#grantKind').addEventListener('change', onGrantKindChange);
    $('#grantType').addEventListener('change', onGrantTypeChange);
    $('#grantGroup').addEventListener('change', onGrantGroupChange);
    if ($('#grantSlot')) $('#grantSlot').addEventListener('change', onGrantSlotChange);
    $('#grantRarity').addEventListener('change', searchGrant);
    $('#grantJob').addEventListener('change', searchGrant);
    $('#grantLevel').addEventListener('change', searchGrant);
    $('#grantChar').addEventListener('change', () => { renderGrantPick(); loadMail(); });
    $('#btnMailRefresh').onclick = loadMail;
    $('#btnMailSearch').onclick = loadMail;
    $('#mailSearch').addEventListener('keydown', (e) => { if (e.key === 'Enter') loadMail(); });
    $('#mailTable').addEventListener('click', onMailTableClick);
    // 物品列表滚动加载：滚到接近底部时自动取下一页（每页 200 条），直到全部展示
    const grantWrap = $('#grantTable') ? $('#grantTable').parentElement : null;
    if (grantWrap) grantWrap.addEventListener('scroll', () => {
      const g = state.grant;
      if (!g || g.loading || g.page >= g.pages) return;
      if (grantWrap.scrollTop + grantWrap.clientHeight >= grantWrap.scrollHeight - 300) {
        loadGrantPage(false).catch((e) => toast('加载更多失败: ' + e.message, 'err'));
      }
    });
    syncGrantOpts(null);
  }
  loadMail();
}
async function loadGrantChars() {
  try {
    const d = await api('/api/characters?account_id=0');
    state.grantChars = d.characters || [];
    const sel = $('#grantChar');
    const prev = sel.value;
    sel.innerHTML = state.grantChars.length
      ? state.grantChars.map((c) => `<option value="${c.character_id}">[${c.character_id}] ${esc(c.name)} · Lv.${c.level} · ${esc(c.job_label || '')} · ${esc(c.account_name)}</option>`).join('')
      : '<option value="">（没有角色，先用客户端创建角色）</option>';
    if (prev && state.grantChars.some((c) => String(c.character_id) === prev)) sel.value = prev;
    renderGrantPick();
  } catch (e) { toast('读取角色列表失败: ' + e.message, 'err'); }
}
function categoryText(i) {
  const parts = [];
  if (i && i.cls) parts.push(i.cls);
  if (i && i.group) parts.push(i.group);
  if (i && i.slot) parts.push(i.slot);
  return parts.join(' · ') || '—';
}
function kindTag(kind) {
  const c = kind === '装备' ? 'equip' : kind === '装扮' ? 'avatar' : 'item';
  return `<span class="tag ${c}">${esc(kind || '—')}</span>`;
}
function isUpgradableItem(item) {
  return !!item && item.kind === '装备' && ['武器', '防具', '首饰'].includes(item.cls || '');
}
function syncGrantOpts(item) {
  const ok = isUpgradableItem(item);
  ['grantReinforce', 'grantAmplify', 'grantQuality'].forEach((id) => { const el = $('#' + id); if (el) el.disabled = !ok; });
  const hint = $('#grantOptsHint');
  if (!hint) return;
  if (ok) hint.textContent = `已选 ${item.cls}「${item.name}」：可设置强化（增幅）等级 +1 ~ +31、增幅属性（力量 / 智力 / 体力 / 精神）与装备品级（默认 / 随机 / 最下级 ~ 最上级）。`;
  else if (item) hint.textContent = `当前物品（${item.kind}${item.cls ? ' · ' + item.cls : ''}）不支持强化 / 增幅 / 品级，相关选项已禁用。`;
  else hint.textContent = '选择武器 / 防具 / 首饰后可设置：强化（增幅）等级 +1 ~ +31、增幅属性（力量 / 智力 / 体力 / 精神）、装备品级（默认 / 随机 / 最下级 / 下级 / 中级 / 上级 / 最上级）。装扮 / 称号 / 宠物 / 宠物装备与道具不支持这些选项。';
}
async function searchGrant() {
  // 2026-12-21：不再只显示前 30 件 —— 改成分页滚动加载（每页 200 条，滚到底部自动取下一页），直到全部展示。
  const req = (state.grantReq = (state.grantReq || 0) + 1);
  state.grant = {
    req,
    query: grantQueryString(),
    items: [], total: 0, page: 0, pages: 1, loading: false,
  };
  try {
    await loadGrantPage(true);
  } catch (e) {
    if (req === state.grantReq) toast('搜索失败: ' + e.message, 'err');
  }
}
const GRANT_PAGE_SIZE = 200;
function grantQueryString() {
  const v = (id) => encodeURIComponent($('#' + id) ? $('#' + id).value : '');
  return 'q=' + encodeURIComponent($('#grantSearch').value.trim()) + '&kind=' + v('grantKind') + '&cls=' + v('grantType')
    + '&group=' + v('grantGroup') + '&slot=' + v('grantSlot') + '&rarity=' + v('grantRarity') + '&job=' + v('grantJob') + '&lvl=' + v('grantLevel');
}
function grantHeadHtml() {
  return '<thead><tr><th class="num">ID</th><th>名称</th><th>品质 / 装扮品级</th><th>类别</th><th>类型 / 细分 / 部位</th><th>穿戴等级</th><th>适用职业</th><th class="num">叠加</th></tr></thead>';
}
function grantRowHtml(i) {
  return `<td class="num">${i.id}</td><td class="wrap">${rarityName(i)}</td>
        <td class="qcell">${qualityCell(i)}</td>
        <td>${kindTag(i.kind)}</td><td>${esc(categoryText(i))}</td>
        <td>${levelCell(i)}</td><td>${jobCell(i)}</td>
        <td class="num">${i.stackable ? fmtNum(i.stack_limit) : '—'}</td>`;
}
function updateGrantTotal() {
  const g = state.grant;
  const el = $('#grantTotal');
  if (!el || !g) return;
  if (!g.total) { el.textContent = '共 0 件'; return; }
  el.textContent = `共 ${fmtNum(g.total)} 件` + (g.items.length < g.total
    ? `（已加载 ${fmtNum(g.items.length)} 件，列表内向下滚动继续加载）`
    : '（已全部显示）');
}
async function loadGrantPage(first) {
  const g = state.grant;
  if (!g || g.loading || (!first && g.page >= g.pages)) return;
  g.loading = true;
  try {
    const page = g.page + 1;
    const d = await api('/api/catalog?' + g.query + '&size=' + GRANT_PAGE_SIZE + '&page=' + page);
    if (g.req !== state.grantReq || g !== state.grant) return;
    if (first && d.facets) applyGrantFacets(d.facets);
    g.total = d.total || 0;
    g.page = d.page || page;
    g.pages = d.pages || 1;
    const tbl = $('#grantTable');
    if (first) {
      if (!d.items.length) {
        tbl.innerHTML = grantHeadHtml() + '<tbody><tr><td colspan="8"><div class="empty">没有匹配的物品</div></td></tr></tbody>';
        updateGrantTotal();
        return;
      }
      tbl.innerHTML = grantHeadHtml() + '<tbody></tbody>';
    }
    const tbody = tbl.querySelector('tbody');
    if (tbody) {
      const frag = document.createDocumentFragment();
      d.items.forEach((i) => {
        const tr = document.createElement('tr');
        tr.dataset.id = i.id;
        tr.innerHTML = grantRowHtml(i);
        tr.onclick = () => pickGrantItem(i);
        frag.appendChild(tr);
        g.items.push(i);
      });
      tbody.appendChild(frag);
    }
    updateGrantTotal();
  } finally {
    g.loading = false;
  }
}
function grantCompatWarning(item) {
  if (!item || item.kind === '道具') return '';
  const c = (state.grantChars || []).find((x) => String(x.character_id) === String($('#grantChar').value));
  if (!c) return '';
  const issues = [];
  if (item.min_level > 0 && Number(c.level) < item.min_level)
    issues.push(`穿戴等级要求 Lv.${item.min_level}，当前角色为 Lv.${c.level}`);
  const jobs = Array.isArray(item.jobs) ? item.jobs : [];
  if (jobs.length && !jobs.includes('all') && c.job_code && !jobs.includes(c.job_code))
    issues.push(`仅限 ${item.job_text || jobs.join('/')} 使用，当前角色为 ${c.job_label || ''}`);
  return issues.join('；');
}
function renderGrantPick(d) {
  const item = state.grantPick;
  if (!item) return;
  const box = $('#grantPick');
  box.className = 'pick has';
  const gradeText = item.kind === '装扮' && item.avatar_grade_label ? ` · 装扮品级：${esc(item.avatar_grade_label)}` : '';
  let html = `<div class="pname">${rarityName(item)}<span class="pid">#${item.id}</span></div>
    <div class="pmeta">类别：${esc(item.kind)} · 分类：${esc(categoryText(item))} · 品质：${rarityBadge(item)}${gradeText} · 穿戴等级：${esc(levelText(item))} · 适用职业：${esc(jobText(item))} · ${item.stackable ? '可堆叠（上限 ' + fmtNum(item.stack_limit) + '）' : '不可堆叠（仅 1 件）'} · 背包空间 ${item.space}</div>`;
  const warn = grantCompatWarning(item);
  if (warn) html += `<div class="hint" style="color:#ffcf7a;margin-top:6px">⚠ 目标角色可能无法穿戴/使用：${esc(warn)}（仅提示，仍可发放）</div>`;
  if (d) html += `<div class="hint" style="color:#b9f4dd">${esc(d.message)}（邮件 #${d.mail_id}）</div>`;
  box.innerHTML = html;
}
function pickGrantItem(item) {
  if (!item) return;
  state.grantPick = item;
  renderGrantPick();
  const cnt = $('#grantCount');
  if (!item.stackable) cnt.value = 1;
  cnt.max = item.stackable ? item.stack_limit : 1;
  cnt.disabled = !item.stackable;
  $('#btnGrant').disabled = false;
  syncGrantOpts(item);
}
async function doGrant() {
  const item = state.grantPick;
  if (!item) return;
  const charId = Number($('#grantChar').value);
  if (!charId) { toast('请先选择目标角色', 'err'); return; }
  const count = Number($('#grantCount').value);
  if (!Number.isInteger(count) || count < 1) { toast('数量必须为正整数', 'err'); return; }
  const payload = { character_id: charId, item_id: item.id, count };
  if (isUpgradableItem(item)) {
    payload.reinforce = Number($('#grantReinforce').value) || 0;
    payload.amplify_type = Number($('#grantAmplify').value) || 0;
    payload.quality = $('#grantQuality').value || 'default';
  }
  $('#btnGrant').disabled = true;
  try {
    const d = await api('/api/grant-item', payload);
    toast(d.message || '已投递到角色邮箱', 'ok');
    renderGrantPick(d);
    loadMail();
  } catch (e) {
    toast('发放失败: ' + e.message, 'err');
  } finally { $('#btnGrant').disabled = false; }
}

/* ---------------- 角色邮箱（查看 / 删除误发邮件） ---------------- */
function fmtUnix(sec) {
  const n = Number(sec) || 0;
  if (n <= 0) return '—';
  const d = new Date(n * 1000);
  const p = (x) => String(x).padStart(2, '0');
  return `${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}
function mailItemCell(m) {
  if (m.item_id) {
    return `<span class="rname">${esc(m.item_name)}</span><span class="muted"> #${m.item_id}</span>${m.item_group ? ` <span class="tag">${esc(m.item_group)}</span>` : ''}`;
  }
  if (m.gold) return `金币 ${fmtNum(m.gold)}`;
  return '<span class="muted">（纯文本信件）</span>';
}
// 增幅属性（PVF [option mapping table] 的旧标签 → 异次元四维）：1 体力 / 2 精神 / 3 力量 / 4 智力
const AMPLIFY_LABEL = { 1: '体力', 2: '精神', 3: '力量', 4: '智力' };
function amplifyLabel(m) {
  if (m.amplify_label) return m.amplify_label;
  return AMPLIFY_LABEL[m.amplify_type] || ('#' + m.amplify_type);
}
function mailAttrCell(m) {
  const parts = [];
  if (m.reinforce > 0) parts.push((m.amplify_type > 0 ? '增幅 +' : '强化 +') + m.reinforce);
  if (m.amplify_type > 0) parts.push(`增幅属性 ${amplifyLabel(m)} +${m.amplify_value}`);
  if (m.quality_seed >= 0) parts.push('品级种子 ' + m.quality_seed);
  return parts.length ? parts.join(' · ') : '—';
}
function mailPayload(m) {
  if (m.item_id) {
    return { name: m.item_name, id: m.item_id, kind: m.item_kind, type_label: m.item_type_label || '', group: m.item_group || '', count: m.count };
  }
  return null;
}
async function loadMail() {
  const tbl = $('#mailTable');
  const charId = Number($('#grantChar').value);
  if (!charId) { tbl.innerHTML = '<tbody><tr><td><div class="empty">先选择目标角色</div></td></tr></tbody>'; $('#mailCount').textContent = ''; return; }
  const q = encodeURIComponent($('#mailSearch').value.trim());
  const req = (state.mailReq = (state.mailReq || 0) + 1);
  try {
    const d = await api('/api/mail?character_id=' + charId + '&q=' + q);
    if (req !== state.mailReq) return;
    const mails = d.mails || [];
    const unclaimed = mails.filter((m) => !m.claimed && (m.item_id || m.gold)).length;
    $('#mailCount').textContent = `共 ${fmtNum(mails.length)} 封（未领取 ${unclaimed}）`;
    if (!mails.length) { tbl.innerHTML = '<tbody><tr><td><div class="empty">没有邮件</div></td></tr></tbody>'; return; }
    tbl.innerHTML = `<thead><tr><th class="num">邮件</th><th>状态</th><th>物品 / 内容</th><th class="num">数量</th><th>属性</th><th>发送者</th><th>时间</th><th>操作</th></tr></thead><tbody>` +
      mails.map((m) => `<tr><td class="num">#${m.id}</td>
        <td>${m.claimed ? '<span class="tag">已领取</span>' : '<span class="tag on">未领取</span>'}</td>
        <td class="wrap">${mailItemCell(m)}${m.subject ? `<div class="muted">${esc(m.subject)}</div>` : ''}</td>
        <td class="num">${m.item_id ? fmtNum(m.count) : (m.gold ? fmtNum(m.gold) : '—')}</td>
        <td class="wrap">${esc(mailAttrCell(m))}</td>
        <td>${esc(m.sender || '—')}</td>
        <td>${esc(fmtUnix(m.created_at))}</td>
        <td><button class="btn danger small" data-mail-del="${m.id}">删除</button></td></tr>`).join('') + '</tbody>';
  } catch (e) { toast('读取邮箱失败: ' + e.message, 'err'); }
}
async function onMailTableClick(ev) {
  const btn = ev.target.closest ? ev.target.closest('[data-mail-del]') : null;
  if (!btn) return;
  const mailId = Number(btn.dataset.mailDel);
  const charId = Number($('#grantChar').value);
  if (!mailId || !charId) return;
  const tr = btn.closest('tr');
  const desc = tr ? Array.from(tr.children).slice(1, 5).map((td) => td.textContent.trim().replace(/\s+/g, ' ')).join(' | ') : '';
  if (!confirm(`确定删除邮件 #${mailId}？\n${desc}\n\n删除后游戏内邮箱不再显示该邮件（写前自动整库备份；仅软删除 deleted=1，数据仍保留在库中）。`)) return;
  btn.disabled = true;
  try {
    const d = await api('/api/mail/delete', { character_id: charId, mail_id: mailId });
    toast(d.message || '邮件已删除', 'ok');
    await loadMail();
  } catch (e) { toast('删除失败: ' + e.message, 'err'); btn.disabled = false; }
}

/* ---------------- 物品检索（发放物品页筛选 + 图鉴元数据） ---------------- */
// 分类层级（全部由后端从 PVF 字段推导，只读）：类别 → 类型 → 细分（武器种类 / 甲种 / 首饰部位 / 宠物装备颜色）；防具另有 部位
// 下拉选项与计数来自 /api/catalog 的 facets：数字 = 其余筛选条件不变时选该项会匹配的件数（0 件自动隐藏）
function optionHtml(items, valueField, labelField) {
  return items.map((x) => `<option value="${esc(String(x[valueField]))}">${esc(x[labelField] || String(x[valueField]))}（${fmtNum(x.count)}）</option>`).join('');
}
function groupedOptions(items, valueField, labelField, groupField) {
  const map = new Map();
  items.forEach((x) => { const g = x[groupField] || ''; if (!map.has(g)) map.set(g, []); map.get(g).push(x); });
  return Array.from(map.entries()).map(([g, arr]) => `<optgroup label="${esc(g || '其他')}">${optionHtml(arr, valueField, labelField)}</optgroup>`).join('');
}
async function ensureCatalogMeta() {
  if (state.catalogMeta) return state.catalogMeta;
  const meta = await api('/api/catalog/meta');
  state.catalogMeta = meta;
  const gk = $('#grantKind');
  if (gk) gk.innerHTML = '<option value="">全部类别</option>' + optionHtml((meta.kinds || []).filter((k) => Number(k.count) > 0), 'kind', 'kind');
  const gt = $('#grantType');
  if (gt) gt.innerHTML = '<option value="">全部类型</option>' + groupedOptions((meta.classes || []).filter((c) => Number(c.count) > 0), 'cls', 'label', 'kind');
  const gg = $('#grantGroup');
  if (gg) gg.innerHTML = '<option value="">全部细分</option>' + groupedOptions((meta.groups || []).filter((c) => Number(c.count) > 0), 'group', 'label', 'cls');
  const gs = $('#grantSlot');
  if (gs) gs.innerHTML = '<option value="">全部部位</option>' + optionHtml((meta.slots || []).filter((c) => Number(c.count) > 0), 'slot', 'label');
  fillRaritySelect('#grantRarity', meta.rarities);
  fillJobSelect('#grantJob', meta.jobs);
  fillLevelSelect('#grantLevel', meta.levels);
  fillGrantOptionSelects(meta);
  syncGrantKindUi();
  renderStats(meta);
  return meta;
}
function fillRaritySelect(sel, rarities) {
  const el = typeof sel === 'string' ? $(sel) : sel;
  if (!el) return;
  const cur = el.value;
  const list = rarities || [];
  el.innerHTML = '<option value="">全部品质</option>' + list.map((r) => `<option value="${r.value}">${esc(r.label)}（${fmtNum(r.count)}）</option>`).join('');
  if (cur && list.some((r) => String(r.value) === cur)) el.value = cur;
}
function fillJobSelect(sel, jobs) {
  const el = typeof sel === 'string' ? $(sel) : sel;
  if (!el) return;
  const cur = el.value;
  const list = jobs || [];
  el.innerHTML = '<option value="">全部职业</option>' + list.map((j) => `<option value="${esc(j.value)}">${esc(j.label)}（${fmtNum(j.count)}）</option>`).join('');
  if (cur && list.some((j) => String(j.value) === cur)) el.value = cur;
}
function fillLevelSelect(sel, levels) {
  const el = typeof sel === 'string' ? $(sel) : sel;
  if (!el) return;
  const cur = el.value;
  const list = levels || [];
  el.innerHTML = '<option value="">全部等级</option>' + list.map((l) => `<option value="${esc(l.value)}">${esc(l.label)}（${fmtNum(l.count)}）</option>`).join('');
  if (cur && list.some((l) => String(l.value) === cur)) el.value = cur;
}
/* 分面计数重写下拉：只保留当前条件下 >0 件的选项；若当前选中值已无匹配，保留该项并标 0（便于用户看到并改回） */
function fillFacetSelect(el, allLabel, opts, cfg = {}) {
  if (!el) return;
  const cur = el.value;
  const valueField = cfg.valueField || 'value';
  const labelField = cfg.labelField || 'label';
  const list = (opts || []).filter((o) => Number(o.count) > 0);
  let body = cfg.groupField ? groupedOptions(list, valueField, labelField, cfg.groupField) : optionHtml(list, valueField, labelField);
  if (cur && !list.some((o) => String(o[valueField]) === cur)) {
    const prevOpt = Array.from(el.options).find((o) => o.value === cur);
    const prevLabel = prevOpt ? prevOpt.textContent.replace(/（[^）]*）\s*$/, '') : cur;
    body += `<option value="${esc(cur)}">${esc(prevLabel)}（0）</option>`;
  }
  el.innerHTML = `<option value="">${esc(allLabel)}</option>` + body;
  el.value = cur;
  if (el.value !== cur) el.value = '';
}
function applyGrantFacets(f) {
  const kindVal = $('#grantKind') ? $('#grantKind').value : '';
  const clsVal = $('#grantType') ? $('#grantType').value : '';
  fillFacetSelect($('#grantKind'), '全部类别', (f.kinds || []).map((k) => ({ value: k.kind, label: k.kind, count: k.count })));
  fillFacetSelect($('#grantType'), '全部类型', (f.classes || []).map((c) => ({ value: c.cls, label: c.label || c.cls, count: c.count, kind: c.kind })), { groupField: kindVal ? '' : 'kind' });
  fillFacetSelect($('#grantGroup'), '全部细分', (f.groups || []).map((g) => ({ value: g.group, label: g.label || g.group, count: g.count, cls: g.cls })), { groupField: clsVal ? '' : 'cls' });
  fillFacetSelect($('#grantSlot'), '全部部位', (f.slots || []).map((s) => ({ value: s.slot, label: s.label || s.slot, count: s.count })));
  fillFacetSelect($('#grantRarity'), '全部品质', (f.rarities || []).map((r) => ({ value: String(r.value), label: r.label, count: r.count })));
  fillFacetSelect($('#grantJob'), '全部职业', (f.jobs || []).map((j) => ({ value: j.value, label: j.label, count: j.count })));
  fillFacetSelect($('#grantLevel'), '全部等级', (f.levels || []).map((l) => ({ value: l.value, label: l.label, count: l.count })));
  syncGrantKindUi();
}
function grantMetaClass(cls) { return (state.catalogMeta?.classes || []).find((c) => c.cls === cls) || null; }
function grantMetaGroup(group) { return (state.catalogMeta?.groups || []).find((g) => g.group === group) || null; }
function grantMetaSlot(slot) { return (state.catalogMeta?.slots || []).find((s) => s.slot === slot) || null; }
/* 类别切换：清掉不属于新类别的下级选择；选「道具」时清空仅装备 / 装扮才有的细分 / 部位 / 职业 / 等级 */
function onGrantKindChange() {
  const kind = $('#grantKind').value;
  const clsSel = $('#grantType');
  if (clsSel && clsSel.value) {
    const c = grantMetaClass(clsSel.value);
    if (kind && c && c.kind !== kind) clsSel.value = '';
  }
  if (!clsSel || !clsSel.value) {
    if ($('#grantGroup')) $('#grantGroup').value = '';
    if ($('#grantSlot')) $('#grantSlot').value = '';
  }
  if (kind === '道具') {
    ['grantGroup', 'grantSlot', 'grantJob', 'grantLevel'].forEach((id) => { const el = $('#' + id); if (el) el.value = ''; });
  }
  syncGrantKindUi();
  searchGrant();
}
/* 类型切换：选类型自动补全类别；清掉与新类型不符的细分 / 部位 */
function onGrantTypeChange() {
  const cls = $('#grantType') ? $('#grantType').value : '';
  const kindSel = $('#grantKind');
  if (cls) {
    const c = grantMetaClass(cls);
    if (c && kindSel && !kindSel.value) kindSel.value = c.kind;
    const gv = $('#grantGroup') ? $('#grantGroup').value : '';
    if (gv) { const g = grantMetaGroup(gv); if (!g || g.cls !== cls) $('#grantGroup').value = ''; }
    const sv = $('#grantSlot') ? $('#grantSlot').value : '';
    if (sv) { const s = grantMetaSlot(sv); if (!s || s.cls !== cls) $('#grantSlot').value = ''; }
  } else {
    if ($('#grantGroup')) $('#grantGroup').value = '';
    if ($('#grantSlot')) $('#grantSlot').value = '';
  }
  syncGrantKindUi();
  searchGrant();
}
/* 细分 / 部位：直接选下级时自动补全上级（选「重甲」→ 类型=防具、类别=装备；选「鞋」→ 类型=防具） */
function onGrantGroupChange() {
  const g = grantMetaGroup($('#grantGroup') ? $('#grantGroup').value : '');
  if (g) {
    if ($('#grantType') && $('#grantType').value !== g.cls) $('#grantType').value = g.cls;
    if ($('#grantKind') && $('#grantKind').value !== g.kind) $('#grantKind').value = g.kind;
  }
  syncGrantKindUi();
  searchGrant();
}
function onGrantSlotChange() {
  const s = grantMetaSlot($('#grantSlot') ? $('#grantSlot').value : '');
  if (s) {
    if ($('#grantType') && $('#grantType').value !== s.cls) $('#grantType').value = s.cls;
    if ($('#grantKind') && $('#grantKind').value !== s.kind) $('#grantKind').value = s.kind;
  }
  syncGrantKindUi();
  searchGrant();
}
/* 根据当前 类别 / 类型 启用或禁用下级下拉：道具无细分/部位/职业/等级；非防具无部位；称号/宠物等无细分 */
function syncGrantKindUi() {
  const kind = $('#grantKind') ? $('#grantKind').value : '';
  const cls = $('#grantType') ? $('#grantType').value : '';
  const isItem = kind === '道具';
  const isAvatar = kind === '装扮';
  const hasGroup = cls ? (state.catalogMeta?.groups || []).some((g) => g.cls === cls) : (!kind || kind === '装备');
  const hasSlot = cls ? (state.catalogMeta?.slots || []).some((s) => s.cls === cls) : (!kind || kind === '装备');
  const gg = $('#grantGroup');
  if (gg) {
    gg.disabled = isItem || isAvatar || !hasGroup;
    gg.title = isItem ? '道具没有细分（细分只用于装备：武器种类 / 甲种 / 首饰部位 / 宠物装备颜色）'
      : (isAvatar ? '装扮没有细分（部位即类型：上衣 / 下装 / 帽子 / 头发 …）'
      : (!hasGroup ? `「${cls}」没有细分` : '按细分筛选（武器=武器种类，防具=甲种，首饰=部位，宠物装备=颜色）'));
  }
  const gs = $('#grantSlot');
  if (gs) {
    gs.disabled = isItem || isAvatar || !hasSlot;
    gs.title = isItem ? '道具没有部位'
      : (isAvatar ? '装扮的部位在「类型」里选（上衣 / 下装 / 帽子 …）'
      : (!hasSlot ? '部位仅防具有（上衣 / 下装 / 鞋 / 护肩 / 腰带）' : '按防具部位筛选'));
  }
  const job = $('#grantJob'); if (job) { job.disabled = isItem; job.title = isItem ? '道具没有适用职业' : '按适用职业筛选（装备 / 装扮）'; }
  const lv = $('#grantLevel'); if (lv) { lv.disabled = isItem; lv.title = isItem ? '道具没有穿戴等级' : '按穿戴等级筛选（装备 / 装扮）'; }
}
function resetGrantFilters() {
  ['grantSearch', 'grantKind', 'grantType', 'grantGroup', 'grantSlot', 'grantRarity', 'grantJob', 'grantLevel'].forEach((id) => { const el = $('#' + id); if (el) el.value = ''; });
  syncGrantKindUi();
  searchGrant();
}
function fillGrantOptionSelects(meta) {
  const r = $('#grantReinforce');
  if (r) {
    let html = '<option value="0">无（+0）</option>';
    const max = Number(meta.max_reinforce) || 31;
    for (let v = 1; v <= max; v++) html += `<option value="${v}">+${v}</option>`;
    r.innerHTML = html;
  }
  const a = $('#grantAmplify');
  if (a) a.innerHTML = '<option value="0">无</option>' + (meta.amplify_types || []).map((x) => {
    const eff = x.effect ? ' · ' + x.effect : '';
    return `<option value="${x.value}">${esc(x.label)}（基础值 ${x.base_value}${eff}）</option>`;
  }).join('');
  const q = $('#grantQuality');
  if (q) q.innerHTML = (meta.qualities || []).map((x) => `<option value="${esc(x.value)}">${esc(x.label)}</option>`).join('');
}

/* ---------------- 套装图鉴（原物品目录页重构：分布统计 + PVF 套装资料 + 整套发放） ---------------- */
function statCard(title, sub, rows) {
  const peak = Math.max(1, ...rows.map((r) => r.count));
  const body = rows.map((r) => `<div class="stat-row"><span class="stat-label" title="${esc(r.label)}">${esc(r.label)}</span><span class="stat-bar"><i style="width:${Math.max(2, Math.round(r.count / peak * 100))}%"></i></span><span class="stat-num">${fmtNum(r.count)}</span></div>`).join('');
  return `<div class="stat-card"><div class="stat-title"><span>${esc(title)}</span><span class="muted">${esc(sub || '')}</span></div>${body || '<div class="muted">（无数据）</div>'}</div>`;
}
function renderStats(meta) {
  const el = $('#catStats');
  if (!el) return;
  const classes = (meta.classes || []).slice(0, 14).map((c) => ({ label: `${c.kind} · ${c.label || c.cls}`, count: c.count }));
  const groups = (meta.groups || []).filter((g) => ['武器', '防具', '首饰'].includes(g.cls)).slice(0, 12).map((g) => ({ label: g.group, count: g.count }));
  el.innerHTML =
    statCard('类别', '装备 / 装扮 / 道具', (meta.kinds || []).map((k) => ({ label: k.kind, count: k.count }))) +
    statCard('类型 Top 14', `共 ${(meta.classes || []).length} 类`, classes) +
    statCard('品质（客户端名称颜色）', '装扮 / 宠物专用配色：仅稀有档紫色，其余金色', (meta.rarities || []).map((r) => ({ label: r.label, count: r.count }))) +
    statCard('基础细分 Top 12', '武器种类 / 护甲材质 / 首饰部位', groups) +
    statCard('适用职业', '装备 + 装扮', (meta.jobs || []).map((j) => ({ label: j.label, count: j.count }))) +
    statCard('穿戴等级', '装备 + 装扮', (meta.levels || []).map((l) => ({ label: l.label, count: l.count })));
  const cc = $('#catCount');
  if (cc) cc.textContent = `目录 ${fmtNum(meta.total || 0)} 件 · 套装 ${fmtNum(meta.sets_count || 0)} 套`;
}
async function initCatalog() {
  try { await ensureCatalogMeta(); } catch (e) { toast('读取图鉴统计失败: ' + e.message, 'err'); }
  if (!state.grantCharsLoaded) {
    state.grantCharsLoaded = true;
    try { await loadGrantChars(); } catch (e) { /* 角色列表失败不阻塞图鉴 */ }
  }
  loadSets();
}
async function loadSets(force = false) {
  if (!state.sets.loaded || force) {
    try {
      const d = await api('/api/sets');
      state.sets.list = d.sets || [];
      state.sets.loaded = true;
    } catch (e) {
      $('#setTable').innerHTML = `<tbody><tr><td><div class="error-box">读取套装失败: ${esc(e.message)}</div></td></tr></tbody>`;
      return;
    }
  }
  renderSets();
}
function setMatches(s, q) {
  if (!q) return true;
  const hay = `${s.name} ${s.pieces || ''} ${s.jobs || ''} ${s.level_text || ''} ${s.rarity_label || ''}`.toLowerCase();
  return q.toLowerCase().split(/\s+/).every((w) => hay.includes(w));
}
function renderSets() {
  const tbl = $('#setTable');
  if (!tbl) return;
  const q = (state.sets.q || '').trim();
  const list = state.sets.list.filter((s) => setMatches(s, q));
  const cnt = $('#setCount');
  if (cnt) cnt.textContent = q ? `匹配 ${fmtNum(list.length)} / ${fmtNum(state.sets.list.length)} 套` : `共 ${fmtNum(list.length)} 套`;
  if (!list.length) {
    tbl.innerHTML = '<tbody><tr><td><div class="empty">没有匹配的套装</div></td></tr></tbody>';
    return;
  }
  tbl.innerHTML = `<thead><tr><th>套装名</th><th class="num">件数</th><th>内容（部位 / 细分）</th><th>适用职业</th><th class="num">等级</th></tr></thead><tbody>` +
    list.map((s) => `<tr data-set="${esc(s.name)}" class="${state.sets.selected === s.name ? 'sel' : ''}">
      <td class="wrap">${esc(s.name)}</td><td class="num">${s.count}</td><td class="wrap">${esc(s.pieces || '—')}</td>
      <td>${esc(s.jobs || '—')}</td><td class="num">${esc(s.level_text || '—')}</td></tr>`).join('') + '</tbody>';
  if (!state.sets.selected || !list.some((s) => s.name === state.sets.selected)) {
    selectSet(list[0].name);
  }
}
async function selectSet(name) {
  state.sets.selected = name;
  document.querySelectorAll('#setTable tbody tr').forEach((tr) => tr.classList.toggle('sel', tr.dataset.set === name));
  const box = $('#setDetail');
  $('#setDetailName').textContent = name;
  $('#setDetailCount').textContent = '';
  box.innerHTML = '<div class="empty">读取套装成员…</div>';
  try {
    state.sets.detail = await api('/api/sets/detail?name=' + encodeURIComponent(name));
    if (state.sets.selected !== name) return;
    renderSetDetail();
  } catch (e) {
    box.innerHTML = `<div class="error-box">读取套装详情失败: ${esc(e.message)}</div>`;
  }
}
function renderSetDetail() {
  const d = state.sets.detail;
  const box = $('#setDetail');
  if (!d || !box) return;
  $('#setDetailName').textContent = d.name;
  $('#setDetailCount').textContent = `${d.count} 件`;
  const rows = (d.items || []).map((i) => `<tr><td>${rarityBadge(i)}</td><td class="wrap">${rarityName(i)}<span class="muted"> #${i.id}</span></td>
    <td>${kindTag(i.kind)}</td><td>${esc(categoryText(i))}</td>
    <td>${levelCell(i)}</td><td>${jobCell(i)}</td></tr>`).join('');
  const chars = state.grantChars || [];
  const opts = chars.length
    ? chars.map((c) => `<option value="${c.character_id}">[${c.character_id}] ${esc(c.name)} · Lv.${c.level} · ${esc(c.job_label || '')}</option>`).join('')
    : '<option value="">（没有角色，先用客户端创建角色）</option>';
  box.innerHTML = `
    <div class="kv-grid">
      <div class="kv"><span class="k">套装内容</span><span class="v normal">${esc(d.pieces || '—')}</span></div>
      <div class="kv"><span class="k">适用职业</span><span class="v normal">${esc(d.jobs || '—')}</span></div>
    </div>
    <div class="table-wrap" style="margin-top:10px;max-height:300px"><table class="tbl"><thead><tr><th>品质</th><th>名称</th><th>类别</th><th>类型 / 细分 / 部位</th><th>穿戴等级</th><th>适用职业</th></tr></thead><tbody>${rows}</tbody></table></div>
    <div class="equip-opts">
      <div class="op-title">整套发放 <span class="muted">（每件各 1 件，原样无强化 / 增幅 / 品级）</span></div>
      <div class="inline-inputs"><label class="grow">目标角色<select id="setChar" class="inp">${opts}</select></label><button class="btn primary" id="btnSetGrant">整套发放到邮箱（${d.count} 件）</button></div>
      <div class="hint" id="setGrantHint">整套发放只投递原样装备；需要强化 / 增幅 / 品级或单件选择，请到「发放物品」页搜索该物品后发放。</div>
    </div>`;
  $('#btnSetGrant').onclick = grantSet;
}
async function grantSet() {
  const d = state.sets.detail;
  if (!d) return;
  const charId = Number($('#setChar')?.value || 0);
  if (!charId) { toast('请先选择目标角色', 'err'); return; }
  if (!confirm(`确定把套装「${d.name}」（${d.count} 件）整套发放到所选角色的邮箱？`)) return;
  const btn = $('#btnSetGrant');
  if (btn) btn.disabled = true;
  try {
    const r = await api('/api/grant-set', { character_id: charId, name: d.name });
    toast(r.message || '整套已发放', 'ok');
    const hint = $('#setGrantHint');
    if (hint) { hint.style.color = '#b9f4dd'; hint.textContent = r.message; }
  } catch (e) {
    toast('整套发放失败: ' + e.message, 'err');
    if (btn) btn.disabled = false;
  }
}

/* ---------------- GM 指令簿 ---------------- */
const GM_COMMANDS = [
  ['等级与成长', '//up', '当前角色升 1 级'],
  ['等级与成长', '//down', '当前角色降 1 级'],
  ['等级与成长', '//level <1-60>', '设置角色等级（也可写 //level up|down）'],
  ['等级与成长', '//job <0-4>', '设置当前职业的转职分支'],
  ['等级与成长', '//career <转职0-4> <觉醒0-2>', '转职 + 觉醒一次到位（重建技能表）'],
  ['等级与成长', '//reset', '重置全部技能点'],
  ['技能', '//skill <技能ID> <等级>', '设置指定技能等级（0 = 移除）'],
  ['技能', '//add skill <技能ID> <等级>', '学习/设置技能（原版命令）'],
  ['技能', '//clear [all]', '清理全部已学技能（也可 //clear 或 //clear skill）'],
  ['物品', '//item <物品ID> [数量]', '发放物品到背包（例：//item 27501 5）'],
  ['物品', '//add item <物品ID> [数量]', '同上（原版 //add item 形式）'],
  ['物品', '//add avatar <时装ID> [属性选项] [天数]', '发放时装；天数 0 表示永久'],
  ['货币', '//gold <数量>', '增加金币'],
  ['货币', '//cera <数量>', '增加点券并刷新商城余额'],
  ['货币', '//coin <数量>', '增加复活币'],
  ['货币', '//pvp <数量>', '增加 PvP 胜点'],
  ['任务', '//quest <任务ID> [奖励选项]', '完成单个任务（发经验/金币/物品奖励）'],
  ['任务', '//questclear [all|main|sub|daily|repeat|achieve]', '一键完成任务：不填=所有任务，main=主线，sub=支线，daily=每日；每次完成发奖励，背包满自动改发邮件'],
  ['其它', '//killall', '秒杀当前战斗房间内已生成的怪物（含 BOSS）'],
  ['其它', '//next reinforce', '下一次有效强化必定成功'],
  ['其它', '//upgrade success|fail|random', '设置下一次强化结果'],
  ['其它', '//premium blackdiamond|monarch|expert <天数>', '延长黑钻 / 霸王契约 / 达人契约'],
  ['其它', '//setgm add|remove <账号ID>', '打开 / 关闭指定账号的 GM 权限（原生命令）'],
  ['其它', '//fatigue [剩余疲劳]', '恢复疲劳与虚弱（不填=回满，也可 //stamina）'],
  ['其它', '//move [area] <城镇> <区域>', '城镇内传送到指定地图（仅城镇可用）'],
];

function renderCommands() {
  if (state.commandsRendered) return;
  state.commandsRendered = true;
  const tbl = $('#cmdRefTable');
  tbl.innerHTML = `<thead><tr><th>分组</th><th>指令</th><th>说明</th></tr></thead><tbody>` +
    GM_COMMANDS.map(([g, c, d]) => `<tr><td><span class="tag">${esc(g)}</span></td><td><code>${esc(c)}</code></td><td class="wrap">${esc(d)}</td></tr>`).join('') + '</tbody>';
  const port = state.overview?.gm_control_port || 27002;
  $('#ctlSample').textContent =
`# 行协议：127.0.0.1:${port}，UTF-8 JSON + 换行，应答一行 JSON
# 1) 列出在线角色
{"op":"list","account_id":0}
# 2) 对指定在线角色执行聊天 GM 指令（等价于游戏内 //gold 10000）
{"account_id":1,"character_id":1,"command":"//gold 10000"}
# 3) 开关账号 GM 权限
{"op":"set_gm","account_id":1,"character_id":1,"enabled":true}

# PowerShell 示例：
# $c = New-Object Net.Sockets.TcpClient('127.0.0.1', ${port})
# $s = $c.GetStream(); $b = [Text.Encoding]::UTF8.GetBytes('{"op":"list","account_id":0}' + "\`n")
# $s.Write($b, 0, $b.Length); (New-Object IO.StreamReader($s)).ReadLine()`;
}

/* ---------------- 活动开关 ---------------- */
async function loadEvents() {
  try {
    const d = await api('/api/events');
    state.events = d;
    renderEvents();
  } catch (e) {
    $('#evSummary').textContent = '加载失败';
    $('#eventsTable').innerHTML = `<tr><td class="empty">读取活动列表失败: ${esc(e.message)}</td></tr>`;
    toast('读取活动列表失败: ' + e.message, 'err');
  }
}

function evFmtLocalInput(sec) {
  const n = Number(sec) || 0;
  if (n <= 0) return '';
  const d = new Date(n * 1000);
  const p = (x) => String(x).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
}
function evFmtShow(sec) {
  const n = Number(sec) || 0;
  if (n <= 0) return '—';
  const d = new Date(n * 1000);
  const p = (x) => String(x).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

/* -------- 活动 12/29（s208/s253）：单独时间段开关 —— 本活动只按自己的时段生效，不受上方活动总开关及其时段影响 -------- */
function evPotWinHtml(ev, id) {
  const wid = Number(id) || 12;
  const w = ev && ev.own_window ? ev.own_window : null;
  const on = !!(w && w.enabled && w.has_window);
  const st = on ? evFmtLocalInput(w.start_time) : '';
  const et = on ? evFmtLocalInput(w.end_time) : '';
  const phaseCls = { on: 'on', waiting: 'dirty', ended: 'off', off: 'off' };
  const badge = on
    ? `<span class="badge ${phaseCls[w.phase] || 'off'}">${esc(w.phase_text || '')}</span>`
    : '<span class="badge off">未启用 · 跟随总开关</span>';
  const span = on ? `${evFmtShow(w.start_time)} ~ ${evFmtShow(w.end_time)}` : '';
  return `<div class="ev-pot-win">
      <div class="ev-pot-win-bar">
        <input type="checkbox" class="ev-pot-win-toggle" data-id="${wid}" ${on ? 'checked' : ''}
               title="单独时间段开关：勾上 = 本活动只在所设时段内生效（到点自动生效 / 自动结束），不受活动总开关及其时段影响；取消勾选 = 清空单独时段，恢复跟随活动总开关">
        ${badge}
        <label>开始 <input type="datetime-local" class="ev-pot-win-start" data-id="${wid}" step="60" value="${st}"></label>
        <label>结束 <input type="datetime-local" class="ev-pot-win-end" data-id="${wid}" step="60" value="${et}"></label>
        <button class="btn small primary ev-pot-win-save" data-id="${wid}">按时段启用</button>
        <button class="btn ghost small ev-pot-win-clear" data-id="${wid}">清空时段</button>
      </div>
      <div class="ev-hint">${on
        ? `生效时段：<b>${span}</b>（${esc(w.phase_text || '')}）· 只按本时段生效，不受总开关影响`
        : '未启用：跟随上方活动总开关生效。'}</div>
    </div>`;
}

/* -------- 活动 29（s258）：层层阻力，寸步难行 —— 被其他玩家拉黑按层数扣 7 项属性 + 商城/交易手续费 -------- */
const EV29_SHORT_EFFECT = '活动期间，玩家每被其他玩家列入黑名单 1 次 = 累计 1 层（按累计被拉黑次数计算，只增不减；解除拉黑 / 自动衰减都不扣层数），按层数叠加：<br>HP恢复量 / MP恢复量 / 力量 / 智力 / 体力 / 精神 / 回避率 7 项属性按「填入值 × 层数」扣减；商城消费点券手续费 +[填入]% × 层数、各类交易手续费（拍卖行 / 摆摊 / 玩家间交易）+[填入]% × 层数（总交易费率封顶 100%）；<br>填 0 = 该项不惩罚；只有活动生效（设了单独时间段则只在时段内）才生效';

function evStubbornHtml(ev) {
  const st = ev.stubborn || {};
  const statRows = [
    ['hp_regen', 'HP恢复量'],
    ['mp_regen', 'MP恢复量'],
    ['strength', '力量'],
    ['intelligence', '智力'],
    ['vitality', '体力'],
    ['spirit', '精神'],
    ['evasion', '回避率'],
  ].map(([key, label]) => `<div class="ev-stub-stat">
      <span class="ev-stub-lbl">${label}</span>
      <span class="ev-stub-minus">−</span>
      <input class="inp small ev-stub-inp" data-id="29" data-key="${key}" type="number" min="0" max="65535"
             value="${Number(st[key]) > 0 ? Number(st[key]) : ''}" placeholder="0" title="${label}：每被拉黑 1 次扣减的数值（按累计被拉黑次数叠加，只增不减；0 或留空 = 不惩罚该项）">
    </div>`).join('');
  return `<div class="ev-stubborn" data-id="29">
      <div class="ev-stub-title">被其他玩家累计列入黑名单时，每层（每 1 人）生效：</div>
      <div class="ev-stub-stats">${statRows}</div>
      <div class="ev-stub-fees">
        <div class="ev-stub-fee"><span class="ev-stub-lbl">商城消费点券手续费</span><span class="ev-stub-plus">+</span>
          <input class="inp small ev-stub-inp" data-id="29" data-key="mall_cera_fee" type="number" min="0" max="100"
                 value="${Number(st.mall_cera_fee) > 0 ? Number(st.mall_cera_fee) : ''}" placeholder="0" title="每层 +%：在原价基础上额外收取 原价×手续费%（向上取整）"><span class="ev-stub-unit">%</span></div>
        <div class="ev-stub-fee"><span class="ev-stub-lbl">各类交易手续费（拍卖行 / 玩家交易）</span><span class="ev-stub-plus">+</span>
          <input class="inp small ev-stub-inp" data-id="29" data-key="trade_fee" type="number" min="0" max="100"
                 value="${Number(st.trade_fee) > 0 ? Number(st.trade_fee) : ''}" placeholder="0" title="每层 +%：在原费率上叠加，总费率封顶 100%"><span class="ev-stub-unit">%</span></div>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-stub-apply" data-id="29">保存并启用</button>
        <button class="btn small ghost ev-stub-off" data-id="29">关闭活动</button>
        <span class="ev-hint">框内只填正数（面板自动显示 − 减号 / + 加号）；0 或留空 = 该项不惩罚；7 项属性与手续费至少填一项才能启用</span>
      </div>
    </div>`;
}

/* -------- 活动 43（s258）：暗夜使者升级活动 / 越战越勇 —— 每升 N 级发金币 / 点券 / 随机 1~60 级装备 -------- */
const EV43_SHORT_EFFECT = '暗夜使者（职业 6，含转职 / 一次觉醒职业）每升 <b>N</b> 级，由系统邮件发放一次「设定金币 + 点券 + 随机 1 件 1~60 级指定品质装备」；<br>品质框可填 <b>全</b>（六档全部）或 普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者（可填多个，如 普通/高级/神器）；只有活动生效期间实际升级跨过档位才发奖，首次只记基线不补发旧等级';

function evThiefLevelHtml(ev) {
  const tf = ev.thief_level || {};
  return `<div class="ev-thief" data-id="43">
      <div class="ev-param-row">
        <span class="ev-thief-lbl">暗夜使者（含转职 / 一觉）每升</span>
        <input class="inp small ev-thief-step" data-id="43" type="number" min="0" max="60"
               value="${Number(tf.step) > 0 ? Number(tf.step) : ''}" placeholder="0" title="每升 N 级（1~60）：达到 N、2N、3N… 档位时发一次奖励">
        <span class="ev-thief-lbl">级，赠送</span>
        <input class="inp small ev-thief-gold" data-id="43" type="number" min="0" max="2000000000"
               value="${Number(tf.gold) > 0 ? Number(tf.gold) : ''}" placeholder="0" title="每个档位发放的金币（0 或留空 = 不发金币）">
        <span class="ev-thief-lbl">金币</span>
        <input class="inp small ev-thief-cera" data-id="43" type="number" min="0" max="2000000000"
               value="${Number(tf.cera) > 0 ? Number(tf.cera) : ''}" placeholder="0" title="每个档位发放的点券（0 或留空 = 不发点券）">
        <span class="ev-thief-lbl">点券，随机一件 1~60 级</span>
        <input class="inp ev-thief-qual" data-id="43" type="text"
               value="${esc(tf.qualities || '')}" placeholder="全 或 普通/高级/神器" title="装备品质：可填 全（六档全部）或 普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者，多个用逗号或斜杠分隔；留空 = 不发装备">
        <span class="ev-thief-lbl">品级装备</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-thief-apply" data-id="43">保存并启用</button>
        <button class="btn small ghost ev-thief-off" data-id="43">关闭活动</button>
        <span class="ev-hint">每升 N 级必填（1~60），金币 / 点券 / 装备品质至少填一项；金币、点券填 0 = 不发该项；品质留空 = 只发金币/点券</span>
      </div>
    </div>`;
}

/* -------- 活动 69（s259）：谁是幸运儿？ —— 每隔 N 分钟从全服在线角色抽幸运儿发金币/点券 -------- */
const EV69_SHORT_EFFECT = '每隔 <b>X</b> 分钟，从全服在线角色中随机抽取 <b>N</b> 位幸运儿（默认 0 人，最多 999 人），每人由系统邮件发放设定金币 + 点券；<br>结算严格在活动开启后的第 X、2X、3X… 分钟整点执行（如 30 分钟整点）；<b>整点当秒活动仍生效才结算，若提前被 GM 关闭或单独时段提前结束，则到点不结算、不事后补抽</b>';

function evLuckyHtml(ev) {
  const lk = ev.lucky || {};
  return `<div class="ev-lucky" data-id="69">
      <div class="ev-param-row">
        <span class="ev-lucky-lbl">每隔</span>
        <input class="inp small ev-lucky-interval" data-id="69" type="number" min="1" max="65535"
               value="${Number(lk.interval_minutes) > 0 ? Number(lk.interval_minutes) : ''}" placeholder="如 30" title="每隔多少分钟抽取一次（1~65535 分钟）：在活动开启后的第 X、2X、3X… 分钟整点结算">
        <span class="ev-lucky-lbl">分钟，从全服在线角色中随机抽取</span>
        <input class="inp small ev-lucky-winners" data-id="69" type="number" min="0" max="999"
               value="${Number(lk.winners) > 0 ? Number(lk.winners) : ''}" placeholder="0" title="每次抽取幸运儿人数（默认 0 人 = 不结算；最多 999 人；在线不足时按实际在线人数全抽）">
        <span class="ev-lucky-lbl">位幸运儿，发送</span>
        <input class="inp small ev-lucky-gold" data-id="69" type="number" min="0" max="2000000000"
               value="${Number(lk.gold) > 0 ? Number(lk.gold) : ''}" placeholder="0" title="每位幸运儿发放的金币（0 或留空 = 不发金币）">
        <span class="ev-lucky-lbl">金币</span>
        <input class="inp small ev-lucky-cera" data-id="69" type="number" min="0" max="2000000000"
               value="${Number(lk.cera) > 0 ? Number(lk.cera) : ''}" placeholder="0" title="每位幸运儿发放的点券（0 或留空 = 不发点券）">
        <span class="ev-lucky-lbl">点券</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-lucky-apply" data-id="69">保存并启用</button>
        <button class="btn small ghost ev-lucky-off" data-id="69">关闭活动</button>
        <span class="ev-hint">间隔必填（1~65535 分钟）；人数默认 0 不能启用（填 1~999）；金币 / 点券至少填一项；整点当秒活动仍生效才结算，提前关闭或时段提前结束不结算、不补抽</span>
      </div>
    </div>`;
}

/* -------- 活动 70（s259）：来自阿拉德的先辈们 —— 每隔 N 分钟给全服在线玩家发 APC 人偶 -------- */
const EV70_SHORT_EFFECT = '每隔 <b>X</b> 分钟，向全服在线玩家发放 <b>N</b> 种 APC 人偶消耗品（只能选本服 PVF 的 APC 人偶：阿甘左 / G.S.D / 德利拉 等 26 种；可填 1~10 种），每种数量分别设置（1~1000 个），由系统邮件发放；<br>结算严格在活动开启后的第 X、2X、3X… 分钟整点执行；<b>整点当秒活动仍生效才结算，若提前被 GM 关闭或单独时段提前结束，则到点不结算、不事后补发</b>';

function evApcDollHtml(ev) {
  const apc = ev.apc_dolls || {};
  const items = Array.isArray(apc.items) ? apc.items : [];
  const pool = Array.isArray(apc.pool) ? apc.pool : [];
  const rows = [];
  for (let i = 1; i <= 10; i++) {
    const it = items.find((x) => Number(x && x.slot) === i) || { item_id: 0, item_name: '', count: 0 };
    const val = Number(it.item_id) > 0 ? String(it.item_name || '') : '';
    const cnt = Number(it.count) > 0 ? String(Number(it.count)) : '';
    rows.push(`<div class="ev-apc-row" data-slot="${i}" data-item-id="${Number(it.item_id) || 0}" data-old-name="${esc(it.item_name || '')}">
        <span class="ev-apc-slot">${i}</span>
        <input class="inp small ev-apc-item" data-id="70" data-slot="${i}" list="evApcDollList" autocomplete="off"
               value="${esc(val)}" placeholder="选择 APC 人偶名称" title="只能填本服 PVF 的 APC 人偶（stackable/professional/puppet 下 26 种），从下拉中选择；留空 = 不发放该种">
        <span class="ev-apc-x">×</span>
        <input class="inp small ev-apc-count" data-id="70" data-slot="${i}" type="number" min="1" max="1000"
               value="${esc(cnt)}" placeholder="数量" title="该种 APC 人偶每次发放的数量（1~1000 个）；填了人偶就必须填数量">
        <span class="ev-apc-unit">个</span>
      </div>`);
  }
  const options = pool.map((p) => `<option value="${esc(p.name)}"></option>`).join('');
  return `<div class="ev-apc" data-id="70">
      <div class="ev-param-row">
        <span class="ev-apc-lbl">每隔</span>
        <input class="inp small ev-apc-interval" data-id="70" type="number" min="1" max="65535"
               value="${Number(apc.interval_minutes) > 0 ? Number(apc.interval_minutes) : ''}" placeholder="如 30" title="每隔多少分钟发放一次（1~65535 分钟）：在活动开启后的第 X、2X、3X… 分钟整点结算">
        <span class="ev-apc-lbl">分钟，向全服在线玩家发放以下 APC 人偶（可填 1~10 种，每种数量分别填写）：</span>
      </div>
      <datalist id="evApcDollList">${options}</datalist>
      <div class="ev-apc-grid">${rows.join('')}</div>
      <div class="ev-param-row">
        <button class="btn small primary ev-apc-apply" data-id="70">保存并启用</button>
        <button class="btn small ghost ev-apc-off" data-id="70">关闭活动</button>
        <span class="ev-hint">种类只能从本服 PVF 的 APC 人偶中选择（共 ${pool.length} 种，本版本没有「遗迹少女」「28号」）；至少填 1 种并填数量（1~1000）；空白行忽略；整点当秒活动仍生效才结算，提前关闭或时段提前结束不结算、不补发</span>
      </div>
    </div>`;
}

function evApcDollResolve(ev, raw) {
  const text = String(raw || '').trim();
  if (!text) return null;
  const pool = Array.isArray(ev && ev.apc_dolls && ev.apc_dolls.pool) ? ev.apc_dolls.pool : [];
  let m = text.match(/^(.*?)\s*#(\d+)$/);
  if (m) {
    const id = Number(m[2]);
    const hit = pool.find((p) => Number(p.id) === id);
    if (hit && (!m[1] || m[1] === hit.name)) return hit;
    return null;
  }
  const hit = pool.find((p) => String(p.name) === text);
  return hit || null;
}

async function applyApcDollEvent70() {
  try {
    const box = $('#eventsTable .ev-apc[data-id="70"]');
    if (!box) throw new Error('找不到活动 70 配置面板');
    const ev = (state.events && state.events.events || []).find((e) => Number(e.id) === 70);
    const intervalInp = box.querySelector('.ev-apc-interval');
    const rawInterval = String(intervalInp ? intervalInp.value || '' : '').trim();
    const interval = rawInterval === '' ? 0 : Number(rawInterval);
    if (!Number.isInteger(interval) || interval < 1 || interval > 65535)
      throw new Error('「每隔多少分钟」必填（1 ~ 65535 的整数）');
    const items = [];
    const seen = new Set();
    for (const row of Array.from(box.querySelectorAll('.ev-apc-row'))) {
      const slot = row.dataset.slot || '?';
      const nameInp = row.querySelector('.ev-apc-item');
      const cntInp = row.querySelector('.ev-apc-count');
      const rawName = String(nameInp ? nameInp.value || '' : '').trim();
      const rawCnt = String(cntInp ? cntInp.value || '' : '').trim();
      if (!rawName) {
        if (rawCnt !== '') throw new Error(`第 ${slot} 种：填了数量但没填 APC 人偶名称`);
        continue;
      }
      let picked = null;
      if (rawName === row.dataset.oldName && Number(row.dataset.itemId) > 0) {
        const oldId = Number(row.dataset.itemId);
        picked = ((ev && ev.apc_dolls && ev.apc_dolls.pool) || []).find((p) => Number(p.id) === oldId) || null;
        if (!picked) picked = { id: oldId, name: rawName };
      } else {
        picked = evApcDollResolve(ev, rawName);
      }
      if (!picked) {
        throw new Error(`第 ${slot} 种「${rawName}」不是本服 PVF 的 APC 人偶消耗品。只能从下拉里选（本版可用：阿甘左 / G.S.D / 德利拉 等 26 种，没有「遗迹少女」「28号」）`);
      }
      const count = rawCnt === '' ? 0 : Number(rawCnt);
      if (!Number.isInteger(count) || count < 1 || count > 1000)
        throw new Error(`第 ${slot} 种「${picked.name}」的数量必须在 1 ~ 1000 之间`);
      if (seen.has(Number(picked.id)))
        throw new Error(`APC 人偶「${picked.name}」重复设置了多次，请合并成一种并填写总数量`);
      seen.add(Number(picked.id));
      items.push({ item_id: Number(picked.id), name: picked.name, count });
    }
    if (items.length === 0) throw new Error('至少填写 1 种 APC 人偶（及对应数量）后才能保存并启用');
    if (items.length > 10) throw new Error('APC 人偶最多设置 10 种');
    intervalInp.value = interval;
    await setEventState(70, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, { interval_minutes: interval, items });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 30（s254）：升级成长有礼活动 —— 职业过滤（填入灯亮生效）+ 6 组升至等级奖励 + 每升 N 级 + 初次转职 / 一次觉醒奖励 -------- */
const EV30_SHORT_EFFECT = '职业过滤框可填 全职业 / 鬼剑士 / 神枪手 / 圣职者 / 剑魂 / 阿修罗 / 剑圣 等（可填多个，逗号分隔），填入有效职业灯亮生效；<br>活动期间角色升至目标等级 / 每升 N 级 / 完成初次转职 / 完成一次觉醒时，由系统邮件发放对应奖励（每项每轮仅发一次；留空或 0 = 0 参数不发放；<b>必须在本轮活动生效期间实际达成才发，活动开始前已有的等级 / 转职 / 觉醒不补发</b>）';

function evGrowthSplitClasses(text) {
  return String(text || '').split(/[,，;；、\/\\\s]+/).map((s) => s.trim()).filter(Boolean);
}

function evGrowthRefreshLamp(box) {
  if (!box) return;
  const inp = box.querySelector('.ev-growth-classes');
  const lamp = box.querySelector('.ev-growth-lamp');
  if (!inp || !lamp) return;
  const opts = Array.from(box.querySelectorAll('.ev-growth-class-list option')).map((o) => o.value);
  const known = new Set(opts.length ? opts : ['全职业']);
  const tokens = evGrowthSplitClasses(inp.value);
  if (tokens.length === 0) {
    lamp.className = 'ev-growth-lamp off';
    lamp.textContent = '● 未填职业（不生效）';
    inp.classList.remove('bad');
    return;
  }
  const bad = tokens.filter((t) => !known.has(t));
  if (bad.length) {
    lamp.className = 'ev-growth-lamp bad';
    lamp.textContent = `● 未识别：${bad.join('、')}（不生效）`;
    inp.classList.add('bad');
    return;
  }
  lamp.className = 'ev-growth-lamp on';
  lamp.textContent = tokens.includes('全职业') ? '● 全职业 · 生效中' : `● 已填 ${tokens.length} 个职业 · 生效中`;
  inp.classList.remove('bad');
}

function evGrowthHtml(ev) {
  const g = ev && ev.growth ? ev.growth : {};
  const ms = Array.isArray(g.milestones) ? g.milestones : [];
  const opts = Array.isArray(g.class_options) && g.class_options.length ? g.class_options : ['全职业', '鬼剑士', '格斗家', '神枪手', '魔法师', '圣职者', '女神枪手', '暗夜使者', '剑魂', '阿修罗', '剑圣'];
  const itemVal = (id, name) => (Number(id) > 0 ? `${name || ''} #${Number(id)}`.trim() : '');
  const valOrEmpty = (n) => (Number(n) > 0 ? String(Number(n)) : '');
  const msRows = [0, 1, 2, 3, 4, 5].map((i) => {
    const m = ms.find((x) => Number(x && x.slot) === i + 1) || { slot: i + 1, level: 0, item_id: 0, item_name: '', count: 0 };
    return `<div class="ev-growth-row ev-growth-msrow" data-slot="${i + 1}">
        <span class="ev-growth-slot">${i + 1}</span>
        <span class="ev-growth-lbl">升至</span>
        <input class="inp small ev-growth-ms-level" data-id="30" data-slot="${i + 1}" type="number" min="0" max="60"
               value="${valOrEmpty(m.level)}" placeholder="0" title="目标等级 1~60（留空 = 0 = 该组不触发）">
        <span class="ev-growth-lbl">级 赠送</span>
        <span class="ev-growth-plus" title="设置奖励：物品名称 + 数量">+</span>
        <input class="inp small ev-growth-ms-item" data-id="30" data-slot="${i + 1}" list="evGiftList" autocomplete="off"
               value="${esc(itemVal(m.item_id, m.item_name))}" placeholder="第 ${i + 1} 组奖励物品" title="输入物品名称并从下拉里点选（格式：名称 #ID）；留空 = 该组不发放">
        <input class="inp small ev-growth-ms-count" data-id="30" data-slot="${i + 1}" type="number" min="0" max="65535"
               value="${valOrEmpty(m.count)}" placeholder="数量" title="数量：可堆叠 1 ~ 叠加上限；装备等不可堆叠只能 1；留空或 0 = 不发放">
      </div>`;
  }).join('');
  const classText = g.classes_text || '';
  const classValid = !!g.class_valid;
  const lampCls = classValid ? 'on' : (evGrowthSplitClasses(classText).length ? 'bad' : 'off');
  const lampTxt = classValid
    ? (classText.includes('全职业') ? '● 全职业 · 生效中' : `● 已填 ${evGrowthSplitClasses(classText).length} 个职业 · 生效中`)
    : (evGrowthSplitClasses(classText).length ? '● 含未识别职业（不生效）' : '● 未填职业（不生效）');
  const optionsHtml = opts.map((n) => `<option value="${esc(n)}"></option>`).join('');
  const rec = `<div class="ev-growth-row ev-growth-recrow">
      <span class="ev-growth-lbl">每升</span>
      <input class="inp small ev-growth-rec-step" data-id="30" type="number" min="0" max="60"
             value="${valOrEmpty(g.recurring_step)}" placeholder="0" title="每升多少级发一次 1~60（留空 = 0 = 不触发）">
      <span class="ev-growth-lbl">级 赠送</span>
      <span class="ev-growth-plus" title="设置奖励：物品名称 + 数量">+</span>
      <input class="inp small ev-growth-rec-item" data-id="30" list="evGiftList" autocomplete="off"
             value="${esc(itemVal(g.recurring_item_id, g.recurring_item_name))}" placeholder="每升 N 级奖励物品" title="输入物品名称并从下拉里点选（格式：名称 #ID）；留空 = 不发放">
      <input class="inp small ev-growth-rec-count" data-id="30" type="number" min="0" max="65535"
             value="${valOrEmpty(g.recurring_item_count)}" placeholder="数量" title="留空或 0 = 不发放">
    </div>`;
  const job = `<div class="ev-growth-row ev-growth-jobrow">
      <span class="ev-growth-lbl ev-growth-lbl-wide">完成初次转职 赠送</span>
      <span class="ev-growth-plus" title="设置奖励：物品名称 + 数量">+</span>
      <input class="inp small ev-growth-job-item" data-id="30" list="evGiftList" autocomplete="off"
             value="${esc(itemVal(g.jobchange_item_id, g.jobchange_item_name))}" placeholder="初次转职奖励物品" title="输入物品名称并从下拉里点选（格式：名称 #ID）；留空 = 不发放">
      <input class="inp small ev-growth-job-count" data-id="30" type="number" min="0" max="65535"
             value="${valOrEmpty(g.jobchange_item_count)}" placeholder="数量" title="留空或 0 = 不发放">
    </div>`;
  const awk = `<div class="ev-growth-row ev-growth-awkrow">
      <span class="ev-growth-lbl ev-growth-lbl-wide">完成一次觉醒 赠送</span>
      <span class="ev-growth-plus" title="设置奖励：物品名称 + 数量">+</span>
      <input class="inp small ev-growth-awk-item" data-id="30" list="evGiftList" autocomplete="off"
             value="${esc(itemVal(g.awaken_item_id, g.awaken_item_name))}" placeholder="一次觉醒奖励物品" title="输入物品名称并从下拉里点选（格式：名称 #ID）；留空 = 不发放">
      <input class="inp small ev-growth-awk-count" data-id="30" type="number" min="0" max="65535"
             value="${valOrEmpty(g.awaken_item_count)}" placeholder="数量" title="留空或 0 = 不发放">
    </div>`;
  return `<div class="ev-growth" data-id="30">
      <div class="ev-growth-classrow">
        <span class="ev-growth-lbl ev-growth-lbl-wide">职业过滤</span>
        <input class="inp small ev-growth-classes" data-id="30" list="evGrowthClassList" autocomplete="off"
               value="${esc(classText)}" placeholder="全职业 / 鬼剑士 / 剑魂,阿修罗 / 剑圣" title="可填 全职业 / 基础职业 / 转职名 / 一次觉醒名；多个用逗号分隔（如 剑魂,阿修罗,剑圣）；填入有效职业灯亮生效，留空不生效">
        <span class="ev-growth-lamp ${lampCls}" title="职业过滤灯：填入有效职业后亮绿灯并生效；留空或含未识别职业为灭灯不生效">${esc(lampTxt)}</span>
      </div>
      <div class="ev-growth-msbox">${msRows}</div>
      ${rec}${job}${awk}
      <div class="ev-param-row">
        <button class="btn small primary ev-growth-apply" data-id="30">保存并启用</button>
        <button class="btn small ghost ev-growth-off" data-id="30">关闭活动</button>
        <span class="ev-hint">职业框填入有效职业灯亮生效（留空灯灭不生效）；升级 / 转职 / 觉醒奖励留空或 0 = 不发放；<b>必须在本轮活动生效期间实际达成才发奖</b>（升级跨过目标等级、由未转职变为已转职、由未觉醒变为已觉醒）；活动开始前已经达到的等级 / 已完成转职或觉醒不补发（首次核对只记录当前基线）；保存会刷新活动时间并重置本轮基线记录</span>
      </div>
      <datalist id="evGrowthClassList" class="ev-growth-class-list">${optionsHtml}</datalist>
    </div>`;
}

/* -------- 活动 66（s209）：骑士源助力活动 —— 专属配置行（开关 + 时段 + 8 位骑士×2 据点频道），不走 dnf_event_log / 总开关 -------- */
const EV66_SHORT_EFFECT = '8 位骑士各 2 个据点频道，据点内击杀怪物拉升胜率；游侠凯莉商店 5 万金币购骑士币（不可交易，单角色上限 999），<br>结束前 60 秒停售并快照，开奖后持有获胜骑士币按 6 × 47500 金币发 GM 邮件';

function evKnightHtml(ev) {
  const kd = ev && ev.knight_duel ? ev.knight_duel : null;
  if (!kd) return '';
  const st = kd.start_time > 0 ? evFmtLocalInput(kd.start_time) : '';
  const et = kd.end_time > 0 ? evFmtLocalInput(kd.end_time) : '';
  const phaseCls = { running: 'on', waiting: 'dirty', stopped: 'dirty', pending_draw: 'dirty', drawn: 'off', inactive: 'off', unconfigured: 'off' };
  const chs = Array.isArray(kd.channels) ? kd.channels : [];
  const chRows = chs.map((k) => {
    const a = k.channels && k.channels[0] ? k.channels[0] : null;
    const b = k.channels && k.channels[1] ? k.channels[1] : null;
    const fld = (c, slot) => `<input class="inp small ev-knight-ch" data-idx="${k.knight_idx}" data-slot="${slot}" list="evChannelList" autocomplete="off"
        placeholder="频道${slot + 1}" title="${esc(k.knight)}骑士据点频道 ${slot + 1}（填频道编号或从下拉选，如 06 交易-拍卖行）；16 个据点频道必须两两不重复"
        value="${esc(c && c.channel_id > 0 ? `${String(c.channel_id).padStart(2, '0')} ${c.name}` : '')}">`;
    return `<div class="ev-knight-chrow"><span class="ev-knight-chname" title="${esc(k.coin)}">${esc(k.knight)}</span>${fld(a, 0)}${fld(b, 1)}</div>`;
  }).join('');
  const durMin = kd.duration_seconds > 0 ? Math.round(kd.duration_seconds / 60) : 0;
  const bcastMin = kd.rules && kd.rules.broadcast_interval_seconds > 0 ? Math.round(kd.rules.broadcast_interval_seconds / 60) : 0;
  const line = kd.window_valid
    ? `时长 <b>${durMin} 分钟</b> · <b>${evFmtShow(kd.stop_at).slice(11)}</b> 停售并快照 · <b>${evFmtShow(kd.end_time).slice(11)}</b> 开奖并删全部骑士币（每枚获胜币 <b>${Number(kd.rules.reward_gold_per_coin).toLocaleString()} 金币</b>）· 开窗期间每 <b>${bcastMin} 分钟</b>全服播报排行`
    : '未配置时段：填开始 / 结束时间后点【保存并启用】（最短 10 分钟，最长 2 小时，如 18:00 ~ 19:00）；16 个据点频道同一行内两两不重复';
  return `<div class="ev-knight">
      <div class="ev-knight-bar">
        <span class="badge ${phaseCls[kd.phase] || 'off'}">${esc(kd.phase_text || '')}</span>
        <label>开始 <input type="datetime-local" class="ev-knight-start" step="60" value="${st}"></label>
        <label>结束 <input type="datetime-local" class="ev-knight-end" step="60" value="${et}"></label>
        <button class="btn small primary ev-knight-save">保存并启用</button>
        <button class="btn ghost small ev-knight-off">关闭活动</button>
      </div>
      <div class="ev-knight-grid">${chRows}</div>
      <div class="ev-hint">${line}</div>
    </div>`;
}

/* 活动 66 右侧列：击杀排行 / 胜率 / 快照持币 / 发奖汇总 */
function evKnightRankHtml(ev) {
  const kd = ev && ev.knight_duel ? ev.knight_duel : null;
  if (!kd) return '<span class="muted">—</span>';
  const list = (Array.isArray(kd.channels) ? kd.channels : []).slice()
    .sort((a, b) => (Number(b.kills) - Number(a.kills)) || (Number(a.knight_idx) - Number(b.knight_idx)));
  const taken = !!(kd.snapshot && kd.snapshot.taken);
  const rows = list.map((k, i) => `<div class="ev-knight-rank">
      <span class="rk">${i + 1}</span>
      <span class="nm" title="${esc(k.coin)}">${esc(k.knight)}</span>
      <span class="kl">${Number(k.kills) || 0} 杀</span>
      <span class="rt">${esc(k.rate_text || '')}</span>${taken ? `<span class="hd">持 ${Number(k.held_coins) || 0}</span>` : ''}
    </div>`).join('');
  const snap = kd.snapshot || {};
  const pay = kd.payout || {};
  const snapLine = taken
    ? `快照：<b>${Number(snap.holders) || 0}</b> 人 · <b>${Number(snap.coins) || 0}</b> 枚（${evFmtShow(kd.snapshot_at).slice(11)}）`
    : (kd.phase === 'running' || kd.phase === 'stopped' ? '快照：尚未到停售时间' : '快照：未开始');
  const payLine = kd.drawn_at > 0
    ? `发奖：<b>${Number(pay.holders) || 0}</b> 人 · <b>${Number(pay.coins) || 0}</b> 枚 · <b>${Number(pay.gold || 0).toLocaleString()}</b> 金币${pay.done ? '（已发放）' : '（发放中…）'}`
    : '发奖：未开奖';
  const winLine = kd.winner >= 0 && kd.winner < 8
    ? `<div class="ev-hint">获胜骑士：<b>${esc((kd.channels[kd.winner] || {}).coin || '')}</b>（胜率 ${esc((kd.channels[kd.winner] || {}).rate_text || '')}）</div>`
    : '';
  return `<div class="ev-knight-rank-box">
      <div class="ev-knight-rank-head">击杀排行 / 胜率（总 ${Number(kd.total_kills) || 0} 杀）</div>
      ${rows}${winLine}
      <div class="ev-hint">${snapLine}</div>
      <div class="ev-hint">${payLine}</div>
    </div>`;
}

/* 活动 12 简述（s208b）：行内说明列只保留一句，详细说明见页面下方「活动 12」段落 */
const EV12_SHORT_EFFECT = '右侧关键词匹配的随机开启类道具（袖珍罐 / 魔盒 / 随机盒 等）每次多抽 参数 次，多抽奖励走 GM 邮件';

/* -------- 活动 64「副本夺宝」/ 65「深渊赐福」（s211）：六品质装备爆率（六个品质名下方各一个输入框填 %，合计必须 = 100%） -------- */
const EV_QRATE_NAMES = ['普通', '高级', '稀有', '神器', '史诗', '勇者'];
/* s226b：六品质名字体配色（与内辅管家品质 chip / 游戏内一致：普通白 高级蓝 稀有紫 神器粉 史诗金 勇者橙） */
const EV_QRATE_COLORS = ['#eeeae2', '#76b0ff', '#c68aff', '#ff82c8', '#ffce60', '#ff9646'];
const EV64_SHORT_EFFECT = '调整【地下城所有副本（不含深渊）】的装备掉落品质<br><span class="ev-qrate-sub">（普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者，合计 = 100%）</span>';
const EV65_SHORT_EFFECT = '调整【所有副本深渊模式】的装备掉落品质<br><span class="ev-qrate-sub">（含 8+2 格兰之森 / 洛兰 / 洛兰深处，合计 = 100%）</span>';

function evQualityRateHtml(ev) {
  const id = Number(ev.id);
  const qr = ev.quality_rates || {};
  const names = Array.isArray(qr.names) && qr.names.length === 6 ? qr.names : EV_QRATE_NAMES;
  // s228：未配置（活动关闭）时回填 PVF 原版默认六品质爆率（服务端 quality_rates.default_percents），已配置则显示已保存的数值
  const defVals = Array.isArray(qr.default_percents) && qr.default_percents.length === 6 ? qr.default_percents : null;
  const isCfg = !!(qr.configured && Array.isArray(qr.percents) && qr.percents.length === 6);
  const vals = isCfg ? qr.percents : (defVals || ['', '', '', '', '', '']);
  const cells = names.map((nm, i) => `<div class="ev-qrate-cell">
      <div class="ev-qrate-name" style="color:${EV_QRATE_COLORS[i] || '#ffd76a'}">${esc(nm)}</div>
      <div class="ev-qrate-inpwrap"><input class="inp small ev-qrate-inp${isCfg ? '' : ' is-default'}" data-id="${id}" data-slot="${i}" type="text" inputmode="decimal"
             value="${esc(vals[i] != null ? vals[i] : '')}" placeholder="0" title="${esc(nm)}爆率（%）：0~100，最多 2 位小数；六品质合计必须 = 100%${isCfg ? '' : '（当前为 PVF 原版默认值，未保存；保存后按 GM 数值覆盖）'}"><span class="ev-qrate-pct">%</span></div>
    </div>`).join('');
  const defTotal = defVals ? defVals.reduce((s, v) => s + Math.round(Number(v) * 100), 0) / 100 : null;
  const total = isCfg && qr.total_percent != null ? qr.total_percent + '%' : (defTotal != null ? defTotal + '%' : '未配置');
  const sumTail = isCfg ? '（必须 = 100%）' : (defVals ? '（默认回填，未保存）' : '（必须 = 100%）');
  return `<div class="ev-qrate" data-id="${id}">
      <div class="ev-qrate-grid">${cells}</div>
      <div class="ev-param-row ev-qrate-row">
        <button class="btn small primary ev-qrate-apply" data-id="${id}">保存爆率并启用</button>
        <span class="ev-qrate-sum" data-id="${id}">合计：<b>${esc(total)}</b>${sumTail}</span>
      </div>
      <div class="ev-hint">${id === 64
        ? '六个品质下方分别填百分比（0~100，如 50 / 30 / 15 / 4 / 0.9 / 0.1），合计必须 = 100%；只作用于普通副本掉落与翻牌。'
        : '六个品质下方分别填百分比（0~100，如 50 / 30 / 15 / 4 / 0.9 / 0.1），合计必须 = 100%；作用于所有副本深渊模式掉落。'}</div>
      ${qr.default_note ? `<div class="ev-hint ev-qrate-defnote">${esc(qr.default_note)}</div>` : ''}
    </div>`;
}

function updateQrateSum(box) {
  if (!box) return;
  const ins = Array.from(box.querySelectorAll('input.ev-qrate-inp'));
  let sum = 0, bad = false;
  ins.forEach((inp) => {
    const raw = (inp.value || '').trim().replace(/[%％]/g, '');
    if (raw === '') { bad = true; return; }
    const v = Number(raw);
    if (!Number.isFinite(v) || v < 0 || v > 100) { bad = true; return; }
    sum += Math.round(v * 100);
  });
  const b = box.querySelector('.ev-qrate-sum b');
  if (!b) return;
  const txt = `${(sum / 100).toFixed(2).replace(/\.?0+$/, '') || '0'}%`;
  b.textContent = bad ? txt + '（有空白/无效）' : txt;
  b.style.color = (!bad && sum === 10000) ? '#7ee787' : '#ff8a8a';
}

function collectQualityRates(id) {
  const row = document.querySelector(`#eventsTable tr[data-id="${id}"]`);
  if (!row) throw new Error('找不到活动行，请刷新页面');
  const inputs = Array.from(row.querySelectorAll('input.ev-qrate-inp'));
  if (inputs.length !== 6) throw new Error('六品质输入框数量异常，请刷新页面');
  const out = [];
  let sum = 0;
  for (let i = 0; i < 6; i++) {
    const raw = (inputs[i].value || '').trim().replace(/[%％]/g, '');
    if (raw === '') throw new Error(`「${EV_QRATE_NAMES[i]}」爆率不能为空（可填 0）`);
    if (!/^\d+(\.\d{1,2})?$/.test(raw)) throw new Error(`「${EV_QRATE_NAMES[i]}」爆率无效：「${inputs[i].value}」——请填 0~100 的百分比，最多 2 位小数`);
    const v = Number(raw);
    if (!(v >= 0 && v <= 100)) throw new Error(`「${EV_QRATE_NAMES[i]}」爆率需在 0~100 之间`);
    out.push(v);
    sum += Math.round(v * 100);
  }
  if (sum !== 10000) throw new Error(`六品质爆率合计必须 = 100%，当前合计 ${(sum / 100).toFixed(2).replace(/\.?0+$/, '')}%`);
  return out;
}

async function applyQualityRateEvent(id) {
  let rates;
  try { rates = collectQualityRates(Number(id)); } catch (e) { toast(e.message, 'err'); return; }
  await setEventState(Number(id), true, undefined, undefined, undefined, undefined, rates);
}

/* -------- 活动 60「装备强化乐翻天」（s229）/ 活动 59「天空套的合同旅途」（s232）：全服成功率 —— 指针（滑块）+ 方框（数值框）模式 -------- */
/* 与服务器 EventEnhanceRateRules / EventComposeRateRules 一致：65535 / 留空 = 系统率（不干预，走原版成功率）；0..100 = 字面成功率 % */
const EV60_SYS_RATE = 65535;
const EV60_SHORT_EFFECT = '调整【全服装备强化】的成功率<br><span class="ev-qrate-sub">（0% = 必定失败 · 100% = 必定成功 · 默认 = 系统强化率）</span>';
const EV59_SHORT_EFFECT = '调整【全服天空套合成】的成功率<br><span class="ev-qrate-sub">（0% = 永不出稀有 · 100% = 必中稀有 · 默认 = 系统合成率）</span>';

function evEnhRateHtml(ev) {
  const id = Number(ev.id) === 59 ? 59 : 60;
  const isSky = id === 59;
  const cur = Number(ev.parameter1);
  const hasVal = cur >= 0 && cur <= 100;
  const sliderVal = hasVal ? cur : -1; // -1 = 指针最左 = 系统率
  const title = isSky ? '天空套合成率' : '强化成功率';
  const sysName = isSky ? '系统合成率' : '系统强化率';
  const titleTip = isSky
    ? '天空套合成率 %（0~100 整数）：0 = 永不出稀有（只出普通装扮），100 = 必中稀有（同部位天空套）；留空 = 系统合成率（不干预，走原版装扮合成概率）'
    : '强化成功率 %（0~100 整数）：0 = 必定失败，100 = 必定成功；留空 = 系统强化率（不干预，走原版成功率）';
  // 刻度：最左「系统」+ 10..100（每 10 一格；0 位紧贴「系统」会重叠，0 = 必败/不出稀有 见提示与方框），位置按 (v + 1) / 101 与滑块 min=-1 max=100 对齐
  const pos = (v) => (((v + 1) / 101) * 100).toFixed(3) + '%';
  const ticks = ['系统', 10, 20, 30, 40, 50, 60, 70, 80, 90, 100]
    .map((t) => `<span style="left:${pos(t === '系统' ? -1 : t)}">${t}</span>`).join('');
  const footHint = isSky
    ? '0% = 永不出稀有（只出普通装扮）；100% = 必中稀有（同部位天空套）；只作用于装扮合成器 / 远古合成器的随机合成（不含 GM 一次性必中）；活动 59 开启期间内辅管家巅峰模式 模块5 锁定：每次保存/调整（含取消勾选）都会清空全服所有角色的管家 模块5 合成必中率，且活动开启期间管家合成修改无法保存也不生效，活动关闭后管家才可使用'
    : '0% = 必定失败；100% = 必定成功；只作用于凯丽普通装备强化（不含必成券 / 增幅）；活动 60 开启期间内辅管家巅峰模式 模块4 锁定：每次保存/调整（含取消勾选）都会清空全服所有角色的管家 模块4 强化效果，且活动开启期间管家强化修改无法保存也不生效，活动关闭后管家才可使用';
  return `<div class="ev-enh" data-id="${id}">
      <div class="ev-enh-head">
        <span class="ev-enh-title">${title}</span>
        <input class="inp small ev-enh-num${hasVal ? '' : ' is-default'}" data-id="${id}" type="number" min="0" max="100" step="1"
               value="${hasVal ? cur : ''}" placeholder="系统"
               title="${titleTip}">
        <span class="ev-enh-pct">%</span>
        <span class="ev-enh-state">${hasVal ? `当前：<b>${cur}%</b>` : `当前：<b>${sysName}（默认）</b>`}</span>
      </div>
      <div class="ev-enh-sliderwrap">
        <input class="ev-enh-slider" data-id="${id}" type="range" min="-1" max="100" step="1" value="${sliderVal}"
               title="拖动指针设置${title}：最左 = ${sysName}（不干预）；0 = ${isSky ? '永不出稀有' : '必定失败'}；100 = ${isSky ? '必中稀有' : '必定成功'}">
        <div class="ev-enh-ticks">${ticks}</div>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-enh-apply" data-id="${id}">保存并启用</button>
        <label class="ev-enh-free-wrap" title="${isSky ? '勾选后：装扮合成不扣金币、不扣装扮合成器（合成器槽为空或数量不足也放行）' : '勾选后：普通装备强化不扣金币、不扣炉岩炭等强化材料（材料槽为空也放行）'}">
          <input type="checkbox" class="ev-enh-free" data-id="${id}" ${ev.free_cost ? 'checked' : ''}> 免金币免材料
        </label>
        <span class="ev-hint">指针拖到最左（或方框留空）= ${sysName}（不干预，走原版${isSky ? '装扮合成' : '成功率'}概率）</span>
      </div>
      <div class="ev-hint">${footHint}；「免金币免材料」${ev.free_cost ? '已勾选：' + (isSky ? '装扮合成不扣金币、不扣装扮合成器' : '普通强化不扣金币、不扣炉岩炭等材料') : '未勾选（正常扣金币与材料）'}（点「保存并启用」时一并保存）</div>
    </div>`;
}

function enh60Paint(box, v, fromSlider) {
  if (!box) return;
  const isSky = Number(box.dataset.id) === 59;
  const sysName = isSky ? '系统合成率' : '系统强化率';
  const num = box.querySelector('input.ev-enh-num');
  const slider = box.querySelector('input.ev-enh-slider');
  const state = box.querySelector('.ev-enh-state');
  const n = Math.round(Number(v));
  const isSys = !(n >= 0);
  const val = isSys ? -1 : Math.min(100, n);
  if (slider) slider.value = String(val);
  if (num) {
    if (fromSlider) num.value = val >= 0 ? String(val) : '';
    num.classList.toggle('is-default', val < 0);
  }
  if (state) state.innerHTML = val >= 0 ? `当前：<b>${val}%</b>` : `当前：<b>${sysName}（默认）</b>`;
}

function enh60FromSlider(slider) {
  const box = slider && slider.closest ? slider.closest('.ev-enh') : null;
  enh60Paint(box, Number(slider.value), true);
}

function enh60FromNum(num) {
  const box = num && num.closest ? num.closest('.ev-enh') : null;
  if (!box) return;
  const raw = (num.value || '').trim().replace(/[%％]/g, '');
  const state = box.querySelector('.ev-enh-state');
  if (raw === '') { enh60Paint(box, -1, false); return; }
  const v = Number(raw);
  if (!Number.isFinite(v) || !Number.isInteger(v) || v < 0 || v > 100) {
    if (state) state.innerHTML = '<b style="color:#ff8a8a">需 0~100 的整数</b>';
    return;
  }
  enh60Paint(box, v, false);
}

async function applyEnhRateEvent60(evId) {
  const id = Number(evId || 60) === 59 ? 59 : 60;
  const isSky = id === 59;
  const label = isSky ? '天空套合成率' : '强化成功率';
  const row = document.querySelector(`#eventsTable tr[data-id="${id}"]`);
  const num = row ? row.querySelector('input.ev-enh-num') : null;
  if (!row || !num) { toast(`找不到活动 ${id} 行，请刷新页面`, 'err'); return; }
  const raw = (num.value || '').trim().replace(/[%％]/g, '');
  let param = EV60_SYS_RATE; // 留空 = 系统率（不干预）
  if (raw !== '') {
    if (!/^\d+$/.test(raw)) { toast(`${label}请填 0~100 的整数（留空 = 系统${isSky ? '合成率' : '强化率'}）`, 'err'); return; }
    const v = Number(raw);
    if (v < 0 || v > 100) { toast(`${label}需在 0~100 之间（${isSky ? '0 = 永不出稀有，100 = 必中稀有' : '0 = 必定失败，100 = 必定成功'}）`, 'err'); return; }
    param = v;
  }
  const freeChk = row.querySelector('input.ev-enh-free');
  const freeCost = freeChk ? !!freeChk.checked : undefined;   // s238：免金币免材料复选框随「保存并启用」一起提交
  await setEventState(id, true, param, undefined, undefined, undefined, undefined, freeCost);
}

/* -------- 活动 67「天界的神力」（s252）：全服角色面板 14 项属性赋能 + 每项可生效频道（布局同内辅上帝模式左 7 右 7） -------- */
const EV67_SHORT_EFFECT = '天界的神力：调整【全服角色面板】14 项属性（HP / MP / 力量 / 智力 / 体力 / 精神 / 回避率 / HP恢复量 / MP恢复量 / 硬直 / 火·冰·光·暗属性抗性）<br><span class="ev-qrate-sub">（每项属性下方填可生效频道，留空 = 全频道；仅角色当前所在频道命中时该项生效）</span>';

function evGodParseChannels(text, name) {
  const out = [];
  const push = (n) => { if (!out.includes(n)) out.push(n); };
  const parts = String(text || '').split(/[,，;；、/\n\r]+/).map((s) => s.trim()).filter(Boolean);
  for (const part of parts) {
    // 「06 交易-拍卖行」这种从频道下拉里点选的格式：只取前面的频道编号
    const m = part.match(/^(\d{1,3})(?:\s*[^\d\s].*)?$/);
    if (m) { push(Number(m[1])); continue; }
    const nums = part.split(/\s+/).filter(Boolean);
    if (nums.every((x) => /^\d{1,3}$/.test(x))) { nums.forEach((x) => push(Number(x))); continue; }
    throw new Error(`「${name}」的可生效频道写法不对：「${part}」—— 请填频道编号（如 06）或用逗号 / 斜杠分隔（如 06,23）`);
  }
  if (out.length > 64) throw new Error(`「${name}」的可生效频道最多设置 64 个`);
  const known = (state.events && state.events.channel_options) || [];
  if (known.length) {
    const bad = out.filter((c) => !known.some((k) => Number(k.id) === c));
    if (bad.length) throw new Error(`「${name}」的频道 ${bad.map((c) => String(c).padStart(2, '0')).join('、')} 不存在，请从频道下拉里点选`);
  }
  out.sort((a, b) => a - b);
  return out;
}

function evGodHtml(ev) {
  const list = Array.isArray(ev.god_stats) ? ev.god_stats : [];
  const cells = list.map((g) => {
    const idx = Number(g.index);
    const val = Number(g.value) || 0;
    const cap = Number(g.limit_cap) || 0;
    const unit = g.unit || '';
    const chVal = Array.isArray(g.channels) ? g.channels.map((c) => String(c).padStart(2, '0')).join(',') : '';
    const nm = String(g.name || `属性${idx}`);
    return `<div class="ev-god-cell" data-index="${idx}" data-name="${esc(nm)}" data-cap="${cap}">
        <div class="ev-god-top">
          <span class="ev-god-name" title="${esc(nm)}${unit ? '（单位 ' + esc(unit) + '）' : ''}">${esc(nm)}${unit ? `<i class="ev-god-unit">${esc(unit)}</i>` : ''}</span>
          <input class="inp small ev-god-val" data-index="${idx}" type="number" min="-${cap}" max="${cap}" step="1"
                 value="${val === 0 ? '' : val}" placeholder="0"
                 title="${esc(nm)}调整量：-${cap} ~ +${cap}（整数；正数 = 增加，负数 = 减少，留空 / 0 = 不调整${unit ? '；单位 ' + unit : ''}）">
          <span class="ev-god-range" title="允许范围 -${cap} ~ +${cap}">±${cap}</span>
        </div>
        <input class="inp small ev-god-ch" data-index="${idx}" list="evChannelList" autocomplete="off"
               placeholder="频道编号，留空 = 全频道" value="${esc(chVal)}"
               title="${esc(nm)}的可生效频道：填频道编号（如 06，多个用逗号 / 斜杠分隔，如 06,23），可点下拉选频道；留空 = 全频道生效">
      </div>`;
  }).join('');
  return `<div class="ev-god" data-id="67">
      <div class="ev-god-grid">${cells || '<span class="muted">未读取到 14 项属性配置，请刷新页面</span>'}</div>
      <div class="ev-param-row ev-god-actions">
        <button class="btn small primary ev-god-apply" data-id="67">保存属性并启用</button>
        <button class="btn small ev-god-off" data-id="67">关闭活动</button>
        <span class="ev-hint">数值留空 = 0（不调整）；每项属性下方的频道只对该项生效。活动 67 每次保存 / 调整（含关闭）都会清空全服内辅管家「上帝模式」属性，且活动开启期间管家上帝模式锁定（无法保存且不生效，活动关闭后才可使用）。</span>
      </div>
    </div>`;
}

function collectGodStats(id) {
  const box = document.querySelector(`#eventsTable .ev-god[data-id="${id}"]`);
  if (!box) throw new Error('找不到活动 67 属性配置区，请刷新页面');
  const cells = Array.from(box.querySelectorAll('.ev-god-cell'));
  if (cells.length !== 14) throw new Error(`活动 67 应有 14 项属性，当前读取到 ${cells.length} 项，请刷新页面`);
  const out = [];
  for (const cell of cells) {
    const idx = Number(cell.dataset.index);
    const name = cell.dataset.name || `属性${idx}`;
    const cap = Number(cell.dataset.cap) || 0;
    const valInp = cell.querySelector('input.ev-god-val');
    const chInp = cell.querySelector('input.ev-god-ch');
    const raw = valInp ? String(valInp.value || '').trim() : '';
    let value = 0;
    if (raw !== '') {
      if (!/^[+-]?\d+$/.test(raw)) throw new Error(`「${name}」调整量无效：「${raw}」—— 请填整数（如 4000 或 -500，留空 = 0）`);
      value = Number(raw);
      if (!Number.isSafeInteger(value)) throw new Error(`「${name}」调整量无效：「${raw}」—— 请填整数`);
      if (value < -cap || value > cap) throw new Error(`「${name}」调整量超出范围：-${cap} ~ +${cap}（当前 ${value}）`);
    }
    const chText = chInp ? String(chInp.value || '').trim() : '';
    const channels = chText ? evGodParseChannels(chText, name) : [];
    out.push({ index: idx, value, channels });
  }
  return out;
}

function applyGodEvent67() {
  let stats;
  try { stats = collectGodStats(67); } catch (e) { toast(e.message, 'err'); return; }
  return setEventState(67, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, stats);
}

/* -------- 活动 58「105度的宝库」（s244）：频道 / 地区 / 物品 / 概率 / 怪物筛选额外掉落 -------- */
const EV58_SHORT_EFFECT = '105度的宝库：击杀指定频道/地区内符合条件的怪物，按设定概率额外掉落配置物品<br><span class="ev-qrate-sub">（每件物品独立判定；频道/地区与全选互斥；条件为空时不生效）</span>';
const EV58_MONSTER_MAP = {
  '普通怪': 0, '普通': 0, '普通怪物': 0,
  '精英怪': 1, '精英': 1, '精英怪物': 1,
  '将领': 2, '统领': 2,
  '领主': 3, '首领': 3, 'boss': 3,
};
const EV58_HELL_MAP = { '普通': 0, '冒险': 1, '勇士': 2, '王者': 3 };
const EV58_FALLBACK_REGIONS = ['格兰之森', '天空之城', '天帷巨兽', '万年雪山', '斯顿雪域', '诺斯玛尔', '暗黑城', '诺伊佩拉', '阿法利亚营地', '阿法利亚', '阿法莉雅', '赫顿玛尔', '月光酒馆', 'GBL与暴戾搜捕团', '南部灰地', '南部溪谷', '海岸三番街', '鲁夫特悬空海港', '安特贝鲁峡谷', '堕落之殿', '异界地下城', '异次元裂缝', '根特'];

function evVaultRegionNorm(s) {
  return String(s || '').replace(/\s+/g, '').toLowerCase();
}

function evVaultRegionOptions() {
  const opts = state.events && Array.isArray(state.events.vault_region_options) ? state.events.vault_region_options : null;
  return opts && opts.length ? opts : EV58_FALLBACK_REGIONS;
}

function evVaultCanonRegion(raw) {
  const key = evVaultRegionNorm(raw);
  if (!key) return '';
  const hit = evVaultRegionOptions().find((o) => evVaultRegionNorm(o) === key);
  return hit || '';
}

function evVaultResolveChannels(text) {
  const known = (state.events && Array.isArray(state.events.channel_options)) ? state.events.channel_options : [];
  const parts = String(text || '').split(/[\/,，;；、\n\r]+/).map((s) => s.trim()).filter(Boolean);
  const out = [];
  const push = (id) => { if (!out.includes(id)) out.push(id); };
  for (const part of parts) {
    const ids = [];
    const m = part.match(/^(\d{1,3})(?:\s|$)/);
    if (m) {
      const id = Number(m[1]);
      if (id < 1 || id > 255 || (known.length && !known.some((k) => Number(k.id) === id)))
        throw new Error(`频道无效：「${part}」——请填频道编号（如 10）或频道名称（如 格兰之森 A）`);
      ids.push(id);
    } else if (known.length) {
      const p = part.toLowerCase();
      const exact = known.filter((k) => String(k.label || '').toLowerCase() === p || String(k.name || '').toLowerCase() === p);
      const pool = exact.length ? exact : known.filter((k) => {
        const nm = String(k.name || '').toLowerCase();
        return nm === p || nm.startsWith(p + ' ') || nm.startsWith(p + '-');
      });
      pool.forEach((k) => { if (!ids.includes(Number(k.id))) ids.push(Number(k.id)); });
    }
    if (!ids.length) throw new Error(`找不到频道「${part}」；可填频道名称（如 格兰之森 A；只填 格兰之森 = 该地区全部频道）或频道编号（如 10）`);
    ids.forEach(push);
  }
  return out.sort((a, b) => a - b);
}

function evVaultParseMonsters(text) {
  const raw = String(text || '').trim();
  if (!raw) return [];
  const out = [];
  for (const part of raw.split(/[\/,，、;；\s]+/).map((s) => s.trim()).filter(Boolean)) {
    const idx = EV58_MONSTER_MAP[part] ?? EV58_MONSTER_MAP[part.toLowerCase()];
    if (idx === undefined)
      throw new Error(`普通怪类别无效：「${part}」——只能填 普通怪 / 精英怪 / 将领 / 领主，多个用 / 分隔（如 普通怪/领主）`);
    if (!out.includes(idx)) out.push(idx);
  }
  return out.sort((a, b) => a - b);
}

function evVaultParseHells(text) {
  const raw = String(text || '').trim();
  if (!raw) return [];
  const out = [];
  for (const part of raw.split(/[\/,，、;；\s]+/).map((s) => s.trim()).filter(Boolean)) {
    let key = part.replace(/深渊$/g, '').replace(/级$/g, '');
    const idx = EV58_HELL_MAP[key] ?? EV58_HELL_MAP[part];
    if (idx === undefined)
      throw new Error(`深渊难度无效：「${part}」——只能填 普通级深渊 / 冒险级深渊 / 勇士级深渊 / 王者级深渊，多个用 / 分隔（如 普通级深渊/王者级深渊）`);
    if (!out.includes(idx)) out.push(idx);
  }
  return out.sort((a, b) => a - b);
}

function evVaultSetLamp(el, mode) {
  if (!el) return;
  el.classList.remove('on', 'bad');
  if (mode === 'on') el.classList.add('on');
  else if (mode === 'bad') el.classList.add('bad');
}

function evVaultRefresh(box) {
  if (!box) return;
  const allCh = box.querySelector('input.ev-vault-all-ch');
  const chInp = box.querySelector('input.ev-vault-channels');
  const chText = chInp ? (chInp.value || '').trim() : '';
  let chOk = true;
  if (chText) { try { evVaultResolveChannels(chText); } catch (_) { chOk = false; } }
  if (chText && allCh) allCh.checked = false;
  evVaultSetLamp(box.querySelector('.ev-vault-lamp-ch'), !chText ? 'off' : (chOk ? 'on' : 'bad'));
  evVaultSetLamp(box.querySelector('.ev-vault-lamp-allch'), allCh && allCh.checked && !chText ? 'on' : 'off');

  const allD = box.querySelector('input.ev-vault-all-dung');
  let anyRegion = false;
  box.querySelectorAll('.ev-vault-regionwrap').forEach((wrap) => {
    const inp = wrap.querySelector('input.ev-vault-region');
    const val = inp ? (inp.value || '').trim() : '';
    if (!val) { evVaultSetLamp(wrap.querySelector('.ev-vault-lamp'), 'off'); return; }
    anyRegion = true;
    evVaultSetLamp(wrap.querySelector('.ev-vault-lamp'), evVaultCanonRegion(val) ? 'on' : 'bad');
  });
  if (anyRegion && allD) allD.checked = false;
  evVaultSetLamp(box.querySelector('.ev-vault-lamp-alld'), allD && allD.checked && !anyRegion ? 'on' : 'off');

  box.querySelectorAll('.ev-vault-itemwrap').forEach((wrap) => {
    const inp = wrap.querySelector('input.ev-vault-item');
    const val = inp ? (inp.value || '').trim() : '';
    const m = val.match(/#(\d+)\s*$/);
    const ok = !val || !val.includes('#') || !!m;
    evVaultSetLamp(wrap.querySelector('.ev-vault-lamp'), !val ? 'off' : (ok ? 'on' : 'bad'));
  });

  const monInp = box.querySelector('input.ev-vault-monsters');
  const monVal = monInp ? (monInp.value || '').trim() : '';
  let monOk = true;
  if (monVal) { try { evVaultParseMonsters(monVal); } catch (_) { monOk = false; } }
  evVaultSetLamp(box.querySelector('.ev-vault-lamp-mon'), !monVal ? 'off' : (monOk ? 'on' : 'bad'));

  const hellInp = box.querySelector('input.ev-vault-hells');
  const hellVal = hellInp ? (hellInp.value || '').trim() : '';
  let hellOk = true;
  if (hellVal) { try { evVaultParseHells(hellVal); } catch (_) { hellOk = false; } }
  evVaultSetLamp(box.querySelector('.ev-vault-lamp-hell'), !hellVal ? 'off' : (hellOk ? 'on' : 'bad'));
}

function evVaultSyncProb(box, value) {
  if (!box) return;
  const num = box.querySelector('input.ev-vault-prob-num');
  const slider = box.querySelector('input.ev-vault-prob-slider');
  const st = box.querySelector('.ev-vault-prob-state');
  let v = Math.round(Number(value));
  if (!Number.isFinite(v)) v = 100;
  v = Math.max(0, Math.min(100, v));
  if (num) num.value = String(v);
  if (slider) slider.value = String(v);
  if (st) st.innerHTML = `当前：<b>${v}%</b>`;
}

function evVaultStepProb(btn) {
  const box = btn && btn.closest ? btn.closest('.ev-vault') : null;
  if (!box) return;
  const num = box.querySelector('input.ev-vault-prob-num');
  const curRaw = num ? String(num.value || '').trim().replace(/[%％]/g, '') : '';
  const cur = curRaw === '' ? 100 : Number(curRaw);
  const step = Number(btn.dataset.step || 0);
  evVaultSyncProb(box, (Number.isFinite(cur) ? cur : 100) + step);
}

let evVaultItemDlTimer = 0;
function fillEvVaultItemDatalist(kw) {
  const dl = $('#evVaultItemList');
  if (!dl) return;
  const raw = String(kw || '').trim();
  const idm = raw.match(/#(\d+)\s*$/);
  const q = idm ? idm[1] : (raw.replace(/#\d+\s*$/, '').trim());
  clearTimeout(evVaultItemDlTimer);
  evVaultItemDlTimer = setTimeout(async () => {
    try {
      const d = await api('/api/catalog?q=' + encodeURIComponent(q) + '&size=30');
      const items = d.items || [];
      dl.innerHTML = items.map((i) => `<option value="${esc(i.name)} #${i.id}">${esc(i.kind || '')} · ${i.stackable ? '可堆叠' : '不可堆叠'}</option>`).join('');
    } catch (_) { /* 查询失败仍可手输 名称 #ID */ }
  }, 180);
}

async function evVaultResolveItem(raw) {
  const text = String(raw || '').trim();
  if (!text) return null;
  let itemId = 0;
  const m = text.match(/#(\d+)\s*$/);
  if (m) itemId = Number(m[1]);
  const plain = m ? text.slice(0, m.index).trim() : text;
  let item = null;
  if (itemId) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(String(itemId)) + '&size=50');
    item = (d.items || []).find((x) => Number(x.id) === itemId) || null;
  }
  if (!item && plain) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(plain) + '&size=50');
    const exact = (d.items || []).filter((x) => x.name === plain);
    item = exact[0] || null;
  }
  if (!item) throw new Error(`未找到物品「${text}」，请从物品下拉里点选（格式：名称 #ID）`);
  return { item_id: Number(item.id), name: item.name };
}

async function collectVaultConfig() {
  const box = document.querySelector('#eventsTable .ev-vault[data-id="58"]');
  if (!box) throw new Error('找不到活动 58 配置区，请刷新页面');
  const chInp = box.querySelector('input.ev-vault-channels');
  const chText = chInp ? (chInp.value || '').trim() : '';
  const channels = chText ? evVaultResolveChannels(chText) : [];
  const allChEl = box.querySelector('input.ev-vault-all-ch');
  const allChannels = channels.length > 0 ? false : !!(allChEl && allChEl.checked);

  const regions = [];
  for (const wrap of Array.from(box.querySelectorAll('.ev-vault-regionwrap'))) {
    const inp = wrap.querySelector('input.ev-vault-region');
    const raw = inp ? (inp.value || '').trim() : '';
    if (!raw) continue;
    const canon = evVaultCanonRegion(raw);
    if (!canon) throw new Error(`未知地区「${raw}」；可用地区：${evVaultRegionOptions().join('、')}`);
    if (!regions.includes(canon)) regions.push(canon);
  }
  if (regions.length > 3) throw new Error('地区最多填写 3 个');
  const allDEl = box.querySelector('input.ev-vault-all-dung');
  const allDungeons = regions.length > 0 ? false : !!(allDEl && allDEl.checked);

  const itemIds = [];
  for (const inp of Array.from(box.querySelectorAll('input.ev-vault-item'))) {
    const raw = inp ? (inp.value || '').trim() : '';
    if (!raw) continue;
    const item = await evVaultResolveItem(raw);
    if (!item) continue;
    if (itemIds.includes(item.item_id)) throw new Error(`掉落物品重复：「${item.name}」只能填一次`);
    if (itemIds.length >= 5) throw new Error('掉落物品最多 5 件');
    inp.value = `${item.name} #${item.item_id}`;
    itemIds.push(item.item_id);
  }

  const num = box.querySelector('input.ev-vault-prob-num');
  const probRaw = num ? String(num.value || '').trim().replace(/[%％]/g, '') : '';
  let probability = 100;
  if (probRaw !== '') {
    if (!/^\d+$/.test(probRaw) || Number(probRaw) < 0 || Number(probRaw) > 100)
      throw new Error('掉落概率需填 0~100 的整数');
    probability = Number(probRaw);
  }
  const monInp = box.querySelector('input.ev-vault-monsters');
  const hellInp = box.querySelector('input.ev-vault-hells');
  const monsterKinds = evVaultParseMonsters(monInp ? monInp.value : '');
  const hellDifficulties = evVaultParseHells(hellInp ? hellInp.value : '');

  return {
    parameter: probability,
    vault: {
      all_channels: allChannels,
      all_dungeons: allDungeons,
      channels,
      regions,
      item_ids: itemIds,
      monster_kinds: monsterKinds,
      hell_difficulties: hellDifficulties,
    },
  };
}

async function applyVaultEvent58() {
  try {
    const cfg = await collectVaultConfig();
    await setEventState(58, true, cfg.parameter, undefined, undefined, undefined, undefined, undefined, cfg.vault);
  } catch (e) {
    toast(e.message, 'err');
  }
}

function evVaultHtml(ev) {
  const cur = Number(ev.parameter1);
  const prob = cur >= 0 && cur <= 100 ? cur : 100;
  const v = ev.vault || {};
  const chObjs = Array.isArray(v.channels) ? v.channels : [];
  const chText = v.channels_text || chObjs.map((c) => c.label || `${String(c.channel_id).padStart(2, '0')} ${c.name || ''}`).join('/');
  const allCh = chObjs.length > 0 ? false : (v.all_channels !== undefined ? !!v.all_channels : true);
  const regions = Array.isArray(v.regions) ? v.regions : [];
  const allD = regions.filter((r) => String(r || '').trim()).length > 0 ? false : (v.all_dungeons !== undefined ? !!v.all_dungeons : true);
  const items = Array.isArray(v.items) ? v.items : [];
  const itemVals = [0, 1, 2, 3, 4].map((i) => {
    const it = items[i];
    return it ? `${it.item_name || ('#' + it.item_id)} #${it.item_id}` : '';
  });
  const monText = v.normal_monsters_text || '';
  const hellText = v.hell_difficulties_text || '';
  const pos = (val) => ((val / 100) * 100).toFixed(3) + '%';
  const ticks = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100]
    .map((t) => `<span style="left:${pos(t)}">${t}</span>`).join('');
  const regionInputs = [0, 1, 2].map((i) => `<div class="ev-vault-regionwrap">
      <input class="inp small ev-vault-region" data-slot="${i + 1}" list="evVaultRegionList" autocomplete="off"
             placeholder="地区 ${i + 1}" value="${esc(regions[i] || '')}"
             title="填写地区后自动点亮并取消全地下城；留空不点亮">
      <i class="ev-vault-lamp"></i>
    </div>`).join('');
  const itemInputs = itemVals.map((val, i) => `<div class="ev-vault-itemwrap">
      <input class="inp small ev-vault-item" data-slot="${i + 1}" list="evVaultItemList" autocomplete="off"
             placeholder="物品 ${i + 1}" value="${esc(val)}"
             title="从怪物身上额外掉落的物品（最多 5 件，填名称后从下拉里点选；输入后自动点亮）">
      <i class="ev-vault-lamp"></i>
    </div>`).join('');
  return `<div class="ev-vault" data-id="58">
      <div class="ev-vault-row ev-vault-row1">
        <label class="ev-vault-check" title="点亮 = 全频道生效；填写右侧指定频道时自动熄灭（互斥）">
          <input type="checkbox" class="ev-vault-all-ch" ${allCh ? 'checked' : ''}>
          <span>全频道开启</span><i class="ev-vault-lamp ev-vault-lamp-allch${allCh && !chText ? ' on' : ''}"></i>
        </label>
        <label class="ev-vault-check" title="点亮 = 全地下城生效；填写下方地区时自动熄灭（互斥）">
          <input type="checkbox" class="ev-vault-all-dung" ${allD ? 'checked' : ''}>
          <span>全地下城副本</span><i class="ev-vault-lamp ev-vault-lamp-alld${allD && regions.filter((r) => String(r || '').trim()).length === 0 ? ' on' : ''}"></i>
        </label>
        <div class="ev-vault-chwrap">
          <input class="inp small ev-vault-channels" list="evChannelList" autocomplete="off"
                 placeholder="指定频道：频道名称/频道名称（如 格兰之森 A/天帷巨兽 B）" value="${esc(chText)}"
                 title="输入频道名称或编号，多个用 / 分隔；输入后自动点亮并关闭全频道开启；可只填 格兰之森 = 该地区全部频道">
          <i class="ev-vault-lamp ev-vault-lamp-ch${chText ? ' on' : ''}"></i>
        </div>
      </div>
      <div class="ev-vault-row ev-vault-regions">
        <span class="ev-vault-label">指定地区</span>
        ${regionInputs}
      </div>
      <div class="ev-vault-row ev-vault-items-row">
        <span class="ev-vault-label">掉落物品</span>
        <div class="ev-vault-items">${itemInputs}</div>
      </div>
      <div class="ev-vault-prob">
        <div class="ev-enh-head">
          <span class="ev-enh-title">掉落概率</span>
          <button type="button" class="btn small ev-vault-step" data-step="-1" title="减少 1%">−</button>
          <input class="inp small ev-vault-prob-num" type="number" min="0" max="100" step="1" value="${prob}"
                 title="掉落概率 0~100 整数；每个已配置物品独立按此概率判定（100 = 必掉）">
          <span class="ev-enh-pct">%</span>
          <button type="button" class="btn small ev-vault-step" data-step="1" title="增加 1%">+</button>
          <span class="ev-enh-state ev-vault-prob-state">当前：<b>${prob}%</b></span>
        </div>
        <div class="ev-enh-sliderwrap">
          <input class="ev-vault-prob-slider" type="range" min="0" max="100" step="1" value="${prob}" title="拖动指针设置掉落概率 0~100%">
          <div class="ev-enh-ticks">${ticks}</div>
        </div>
      </div>
      <div class="ev-vault-row ev-vault-kill-row">
        <div class="ev-vault-killgrp">
          <span class="ev-vault-killtxt">击杀</span>
          <input class="inp small ev-vault-monsters" autocomplete="off" value="${esc(monText)}"
                 placeholder="普通怪/精英怪/将领/领主（留空=全部普通怪）"
                 title="可填 普通怪 / 精英怪 / 将领 / 领主，多个用 / 分隔（如 普通怪/领主）；留空=默认全部普通怪（不含深渊）">
          <i class="ev-vault-lamp ev-vault-lamp-mon${monText ? ' on' : ''}"></i>
          <span class="ev-vault-killtxt">掉落</span>
        </div>
        <div class="ev-vault-killgrp">
          <span class="ev-vault-killtxt">击杀</span>
          <input class="inp small ev-vault-hells" autocomplete="off" value="${esc(hellText)}"
                 placeholder="普通级深渊/王者级深渊（留空=全部深渊）"
                 title="可填 普通级深渊 / 冒险级深渊 / 勇士级深渊 / 王者级深渊，多个用 / 分隔；留空=默认全部深渊">
          <i class="ev-vault-lamp ev-vault-lamp-hell${hellText ? ' on' : ''}"></i>
          <span class="ev-vault-killtxt">掉落</span>
        </div>
      </div>
      <div class="ev-param-row ev-vault-actions">
        <button class="btn small primary ev-vault-apply" data-id="58">保存并启用</button>
        <span class="ev-hint">灯亮 = 条件已选；全频道与指定频道互斥、全地下城与指定地区互斥；普通怪留空 = 全部普通怪（不含深渊），深渊留空 = 全部深渊</span>
      </div>
    </div>`;
}

function evRowHtml(ev) {
  const checked = !!ev.checked;
  const active = !!ev.active;
  const def = Number(ev.default_parameter);
  const cur = Number(ev.parameter1);
  const isGift = Number(ev.id) === 5;
  const isGuide = Number(ev.id) === 6;
  const isPot = Number(ev.id) === 12;
  const isCera = Number(ev.id) === 13;
  const isKnight = Number(ev.id) === 66;
  const isQRate = Number(ev.id) === 64 || Number(ev.id) === 65;
  const isEnhRate = Number(ev.id) === 60;
  const isComposeRate = Number(ev.id) === 59; // s232：活动 59「天空套的合同旅途」—— 全服天空套合成率（指针 + 方框，同活动 60）
  const isVault = Number(ev.id) === 58; // s244：活动 58「105度的宝库」
  const isGod = Number(ev.id) === 67; // s252：活动 67「天界的神力」—— 14 项角色面板属性 + 每项可生效频道
  const isOnline = Number(ev.id) === 29; // s258：活动 29 改为「层层阻力，寸步难行」（沿用 isOnline 变量名避免遗漏）
  const isThief = Number(ev.id) === 43; // s258：活动 43「暗夜使者升级活动 / 越战越勇」—— 每升 N 级发金币/点券/随机装备
  const isGrowth = Number(ev.id) === 30; // s254：活动 30「升级成长有礼活动」—— 职业过滤 + 6 组升至等级 + 每升 N 级 + 转职/觉醒奖励
  const isProtection = Number(ev.id) === 57; // s255：活动 57「消费陷阱与拍卖行的保护费」—— 拍卖行押金/手续费 + 商城中售商品折扣或上涨
  const isPartyClear = Number(ev.id) === 16; // s256：活动 16「一个人怕孤单」—— 与好友/公会成员累计组队通关指定地区副本
  const isMentor = Number(ev.id) === 24; // s257：活动 24「师徒情深与恩断义绝」—— 形成师徒发 3 件装备 + 师父金币/点券；解约双方各付金币
  const isLucky = Number(ev.id) === 69; // s259：活动 69「谁是幸运儿？」—— 每隔 N 分钟抽全服在线幸运儿发金币/点券
  const isApc = Number(ev.id) === 70; // s259：活动 70「来自阿拉德的先辈们」—— 每隔 N 分钟给全服在线玩家发 APC 人偶
  const isCos = Number(ev.id) === 71; // s260：活动 71「COS装扮狂欢节」—— 活动期间累计在线 N 分钟随机发 K 种 COS 消耗品
  const isFive = Number(ev.id) === 72; // s260：活动 72「五罐朝贺」—— 每消耗 N 疲劳值发五色袖珍罐各 K 个
  const isDiligent = Number(ev.id) === 73; // s261：活动 73「勤劳的你」—— 累计完成指定类型任务 N 个发金币 + 点券
  const isSeria = Number(ev.id) === 76; // s262：活动 76「赛丽亚的呵护」—— 在赛丽亚房间累计在线 N 分钟发六色小晶块
  const isPower = Number(ev.id) === 56; // s263：活动 56「为了变强」—— 每获得 1 张神器卡片按手动概率随机发强化券
  const isDress = Number(ev.id) === 49; // s263：活动 49「开始注重打扮」—— 每购买 2 件高级时装按手动概率随机送 1 张装扮兑换券
  const isAmazing = Number(ev.id) === 52; // s264：活动 52「炽星魔盒的挑衅」—— 每消耗 N 个魔锤获得 M 个炽星魔盒
  const kdInfo = isKnight && ev.knight_duel ? ev.knight_duel : null;
  let paramTxt;
  if (isMentor) {
    const mt = ev.mentor || {};
    const nm = (i) => Number(mt['item' + i]) > 0 ? `${esc(mt['item' + i + '_name'] || ('#' + mt['item' + i]))}` : '<span style="color:#ff8a8a">未选（必填）</span>';
    paramTxt = `<div class="ev-hint">形成师徒 · 徒弟 3 件装备：<b>${nm(1)}</b> / <b>${nm(2)}</b> / <b>${nm(3)}</b>（只能选装备、三个框都必填）</div>
       <div class="ev-hint">形成师徒 · 师父奖励：<b>${Number(mt.master_gold) || 0}</b> 金币 + <b>${Number(mt.master_cera) || 0}</b> 点券</div>
       <div class="ev-hint">解除师徒：师徒双方各自向系统支付 <b>${Number(mt.dissolve_gold) || 0}</b> 金币（任一方不足无法解除）</div>`;
  } else if (isPartyClear) {
    const pc = ev.party_clear || {};
    const regTxt = pc.all_regions ? '全地区' : (String(pc.regions || '').trim() || '未填地区（不生效）');
    const itemTxt = Number(pc.reward_item_id) > 0 && Number(pc.reward_item_count) > 0
      ? `${esc(pc.reward_item_name || ('#' + pc.reward_item_id))} × <b>${Number(pc.reward_item_count)}</b>`
      : '未配置物品';
    paramTxt = `<div class="ev-hint">好友/公会成员不少于：<b>${Number(pc.min_companions) || 1}</b> 名</div>
       <div class="ev-hint">指定地区：<b>${esc(regTxt)}</b></div>
       <div class="ev-hint">累计组队通关：<b>${Number(pc.target_clears) || 1}</b> 次 → 赠送 ${itemTxt}</div>
       <div class="ev-hint">每次通关奖励：<b>${Number(pc.gold_per_clear) || 0}</b> 金币 + <b>${Number(pc.cera_per_clear) || 0}</b> 点券</div>`;
  } else if (isProtection) {
    const p = ev.protection_fee || {};
    const dep = p.deposit_set ? `<b>${Number(p.deposit_gold).toLocaleString()}</b> 金币` : `<span class="muted">系统默认 ${Number(p.system_deposit_gold) || 10000} 金币</span>`;
    const fee = p.fee_set ? `<b>${Number(p.fee_percent)}%</b>` : `<span class="muted">系统默认（普通 5% / 优惠券 3%）</span>`;
    const mode = Number(p.mall_mode) || 0;
    const mall = mode === 1 ? `<b>${esc(p.mall_discount_text || ((Number(p.mall_discount_tenths) / 10) + ' 折'))}</b>`
      : mode === 2 ? `<b>上涨 ${Number(p.mall_increase_percent)}%</b>`
      : '<span class="muted">系统原价</span>';
    paramTxt = `<div class="ev-hint">拍卖行押金：${dep}</div>
       <div class="ev-hint">拍卖行手续费：${fee}</div>
       <div class="ev-hint">商城中售商品：${mall}</div>`;
  } else if (isGrowth) {
    const g = ev.growth || {};
    const gMs = Array.isArray(g.milestones) ? g.milestones : [];
    const gClasses = Array.isArray(g.classes) && g.classes.length ? g.classes.join('、') : '未填职业（灯灭不生效）';
    const lines = [];
    for (const m of gMs) {
      if (!m || Number(m.level) <= 0) continue;
      const rew = Number(m.item_id) > 0 && Number(m.count) > 0 ? `${esc(m.item_name || ('#' + m.item_id))} × <b>${Number(m.count)}</b>` : '未配置奖励';
      lines.push(`<div class="ev-hint">第 ${Number(m.slot)} 组：升至 Lv.<b>${Number(m.level)}</b> → ${rew}</div>`);
    }
    if (Number(g.recurring_step) > 0) {
      const rew = Number(g.recurring_item_id) > 0 && Number(g.recurring_item_count) > 0 ? `${esc(g.recurring_item_name || ('#' + g.recurring_item_id))} × <b>${Number(g.recurring_item_count)}</b>` : '未配置奖励';
      lines.push(`<div class="ev-hint">每升 <b>${Number(g.recurring_step)}</b> 级 → ${rew}</div>`);
    }
    if (Number(g.jobchange_item_id) > 0 && Number(g.jobchange_item_count) > 0)
      lines.push(`<div class="ev-hint">完成初次转职 → ${esc(g.jobchange_item_name || ('#' + g.jobchange_item_id))} × <b>${Number(g.jobchange_item_count)}</b></div>`);
    if (Number(g.awaken_item_id) > 0 && Number(g.awaken_item_count) > 0)
      lines.push(`<div class="ev-hint">完成一次觉醒 → ${esc(g.awaken_item_name || ('#' + g.awaken_item_id))} × <b>${Number(g.awaken_item_count)}</b></div>`);
    paramTxt = `<div class="ev-hint">职业：<b>${esc(gClasses)}</b>（${g.class_valid ? '灯亮生效' : '灯灭不生效'}）</div>${lines.join('') || '<div class="ev-hint muted">未配置成长奖励（不发放）</div>'}`;
  } else if (isOnline) {
    const st = ev.stubborn || {};
    const stLines = [];
    const stDefs = [['hp_regen', 'HP恢复量'], ['mp_regen', 'MP恢复量'], ['strength', '力量'], ['intelligence', '智力'], ['vitality', '体力'], ['spirit', '精神'], ['evasion', '回避率']];
    for (const [key, label] of stDefs) {
      if (Number(st[key]) > 0) stLines.push(`<div class="ev-hint">${label}：<b>−${Number(st[key])}</b> / 层</div>`);
    }
    if (Number(st.mall_cera_fee) > 0) stLines.push(`<div class="ev-hint">商城消费点券手续费：<b>+${Number(st.mall_cera_fee)}%</b> / 层</div>`);
    if (Number(st.trade_fee) > 0) stLines.push(`<div class="ev-hint">各类交易手续费（拍卖行 / 玩家交易）：<b>+${Number(st.trade_fee)}%</b> / 层</div>`);
    paramTxt = stLines.length
      ? `<div class="ev-hint">按累计被拉黑次数（每被拉黑 1 次 = 1 层，只增不减）叠加：</div>${stLines.join('')}`
      : '<div class="ev-hint muted">未配置惩罚（7 项属性与手续费全为 0，开启也不会生效）</div>';
  } else if (isThief) {
    const tf = ev.thief_level || {};
    const tfLines = [];
    if (Number(tf.step) > 0) tfLines.push(`<div class="ev-hint">暗夜使者（含转职 / 一觉）每升 <b>${Number(tf.step)}</b> 级</div>`);
    if (Number(tf.gold) > 0) tfLines.push(`<div class="ev-hint">金币：<b>${Number(tf.gold).toLocaleString()}</b></div>`);
    if (Number(tf.cera) > 0) tfLines.push(`<div class="ev-hint">点券：<b>${Number(tf.cera).toLocaleString()}</b></div>`);
    if (String(tf.qualities || '').trim()) tfLines.push(`<div class="ev-hint">随机 1 件 1~60 级装备：<b>${esc(tf.qualities)}</b></div>`);
    paramTxt = tfLines.length ? tfLines.join('') : '<div class="ev-hint muted">未配置（每升等级 / 金币 / 点券 / 品质均未填）</div>';
  } else if (isLucky) {
    const lk = ev.lucky || {};
    const lkLines = [];
    if (Number(lk.interval_minutes) > 0) lkLines.push(`<div class="ev-hint">每隔 <b>${Number(lk.interval_minutes)}</b> 分钟，从全服在线角色中抽取 <b>${Number(lk.winners) || 0}</b> 位幸运儿</div>`);
    const rewards = [];
    if (Number(lk.gold) > 0) rewards.push(`<b>${Number(lk.gold).toLocaleString()}</b> 金币`);
    if (Number(lk.cera) > 0) rewards.push(`<b>${Number(lk.cera).toLocaleString()}</b> 点券`);
    if (rewards.length) lkLines.push(`<div class="ev-hint">每位中奖者发送：${rewards.join(' + ')}（系统邮件分开发放）</div>`);
    paramTxt = lkLines.length ? lkLines.join('') : '<div class="ev-hint muted">未配置（间隔 / 人数 / 金币 / 点券均未填）</div>';
  } else if (isApc) {
    const apc = ev.apc_dolls || {};
    const apcItems = Array.isArray(apc.items) ? apc.items : [];
    const aLines = [];
    if (Number(apc.interval_minutes) > 0) aLines.push(`<div class="ev-hint">每隔 <b>${Number(apc.interval_minutes)}</b> 分钟，向全服在线玩家发放 <b>${apcItems.length}</b> 种 APC 人偶</div>`);
    for (const it of apcItems)
      aLines.push(`<div class="ev-hint">${esc(it.item_name || ('#' + it.item_id))}：<b>${Number(it.count) || 0}</b> 个</div>`);
    paramTxt = aLines.length ? aLines.join('') : '<div class="ev-hint muted">未配置（间隔 / APC 人偶均未填）</div>';
  } else if (isCos) {
    const cp = ev.cos_party || {};
    const cs = Array.isArray(cp.counts) ? cp.counts : [];
    const cLines = [];
    if (Number(cp.online_minutes) > 0) cLines.push(`<div class="ev-hint">活动期间累计在线 <b>${Number(cp.online_minutes)}</b> 分钟</div>`);
    if (Number(cp.kinds) > 0) cLines.push(`<div class="ev-hint">随机发放 COS 类消耗品 <b>${Number(cp.kinds)}</b> 种（从 17 种中随机抽不同种类）</div>`);
    if (cs.length) cLines.push(`<div class="ev-hint">数量分别为：<b>${cs.slice(0, Math.max(0, Number(cp.kinds) || cs.length)).map((x) => Number(x) || 0).join(' / ')}</b> 个</div>`);
    paramTxt = cLines.length ? cLines.join('') : '<div class="ev-hint muted">未配置（累计分钟 / 种数 / 数量均未填）</div>';
  } else if (isPower) {
    const pw = ev.power_cards || {};
    const pr = Array.isArray(pw.rates) ? pw.rates : [];
    if (!pw.configured) {
      paramTxt = '<div class="ev-hint muted">未配置（5 项强化券概率须填满且合计为 1，并填写每角色最多触发次数）</div>';
    } else {
      const labels = ['+5', '+7', '+8', '+10', '+12'];
      const line = labels.map((lb, i) => `${lb} <b>${Number(pr[i] || 0)}</b>`).join(' / ');
      paramTxt = `<div class="ev-hint">概率：${line}</div>
         <div class="ev-hint">每名角色（按角色名）每周期最多触发：<b>${Number(pw.max_triggers) || 0}</b> 次</div>`;
    }
  } else if (isDress) {
    const du = ev.dress_up || {};
    const dr = Array.isArray(du.rates) ? du.rates : [];
    if (!du.configured) {
      paramTxt = '<div class="ev-hint muted">未配置（7 种装扮兑换券概率须填满且合计为 1）</div>';
    } else {
      const labels = ['普通7天', '普通30天', '普通无期限', '高级7天', '高级30天', '高级无期限', '稀有'];
      paramTxt = `<div class="ev-hint">每购买 2 件高级时装 → 随机 1 张装扮兑换券</div>` +
        labels.map((lb, i) => `<div class="ev-hint">${lb}：<b>${Number(dr[i] || 0)}</b></div>`).join('');
    }
  } else if (isAmazing) {
    const ab = ev.amazing_box || {};
    if (!ab.configured) {
      paramTxt = '<div class="ev-hint muted">未配置（默认：每消耗 20 个魔锤 → 获得 5 个炽星魔盒，保存后生效）</div>';
    } else {
      paramTxt = `<div class="ev-hint">每消耗 <b>${Number(ab.hammer_per) || 0}</b> 个魔锤 → 获得 <b>${Number(ab.box_count) || 0}</b> 个炽星魔盒</div>
         <div class="ev-hint muted">系统邮件发放，可重复触发</div>`;
    }
  } else if (isGod) {
    const gsArr = Array.isArray(ev.god_stats) ? ev.god_stats : [];
    const gsCfg = gsArr.filter((g) => Number(g && g.value) !== 0);
    if (gsCfg.length === 0) {
      paramTxt = '<span class="muted">未配置（14 项全 0，开启也不会改变角色面板）</span>';
    } else {
      const lines = gsCfg.map((g) => {
        const val = Number(g.value) || 0;
        const unit = g.unit || '';
        const chTxt = (g.channels_text || '').trim() || '全频道';
        return `<div class="ev-hint">${esc(g.name)}：<b>${val > 0 ? '+' : ''}${val}${esc(unit)}</b>（${esc(chTxt)}）</div>`;
      }).join('');
      paramTxt = `<div class="ev-hint">已配置 <b>${gsCfg.length}</b> / 14 项属性：</div>${lines}`;
    }
  } else if (isVault) {
    const vv = ev.vault || {};
    const vp = cur >= 0 && cur <= 100 ? cur : 100;
    const vItems = Array.isArray(vv.items) ? vv.items : [];
    const vChObjs = Array.isArray(vv.channels) ? vv.channels : [];
    const vCh = vChObjs.length > 0 ? `指定频道 ${vChObjs.length} 个` : (vv.all_channels ? '全频道' : '未选频道');
    const vRegions = Array.isArray(vv.regions) ? vv.regions.filter((r) => String(r || '').trim()) : [];
    const vScope = vRegions.length > 0 ? vRegions.join('、') : (vv.all_dungeons ? '全地下城' : '未选地区');
    paramTxt = `<div class="ev-hint">掉落概率：<b>${vp}%</b> · 物品 <b>${vItems.length}</b> 件</div>
       <div class="ev-hint">频道：<b>${esc(vCh)}</b> · 副本：<b>${esc(vScope)}</b></div>
       <div class="ev-hint">击杀普通怪：<b>${esc(vv.normal_monsters_text || '全部（不含深渊）')}</b></div>
       <div class="ev-hint">击杀深渊：<b>${esc(vv.hell_difficulties_text || '全部深渊')}</b></div>`;
  } else if (isGift) {
    // 活动 5（s195）：新建角色赠送物品 —— 3 格「物品名称 + 数量」，名称从物品目录下拉里点选（格式：名称 #ID），最多 3 种
    const gifts = Array.isArray(ev.gift_items) ? ev.gift_items : [];
    const rowsHtml = [0, 1, 2].map((i) => {
      const g = gifts[i];
      const nameVal = g ? `${g.item_name} #${g.item_id}` : '';
      return `<div class="ev-gift-row" data-slot="${i + 1}">
          <input class="inp small ev-gift-name" data-id="5" data-slot="${i + 1}" list="evGiftList" autocomplete="off"
                 placeholder="物品名称（第 ${i + 1} 种）" value="${esc(nameVal)}" title="输入物品名称，从下拉里点选（格式：名称 #ID）；留空 = 不送该格">
          <input class="inp small ev-gift-count" data-id="5" data-slot="${i + 1}" type="number" min="1" max="65535"
                 placeholder="数量" value="${g ? g.count : ''}" title="数量：可堆叠道具 1 ~ 叠加上限；装备等不可堆叠只能 1 件">
        </div>`;
    }).join('');
    paramTxt = `<div class="ev-gift-box">${rowsHtml}</div>
       <div class="ev-param-row">
         <button class="btn small primary ev-gift-apply" data-id="5">应用</button>
         <span class="ev-hint">最多 3 种；全部留空 = 旧默认（复活币×参数 + 10,000 金币）</span>
       </div>
       <div class="ev-hint">${esc(ev.parameter_text || '')}</div>`;
  } else if (isGuide) {
    // 活动 6（s196）：引导频道 —— 固定指定 1 个或多个频道（如 06 拍卖行频道 或 06,23,24），所设频道内通关经验 +参数% 都生效
    const chans = Array.isArray(ev.channels) ? ev.channels : [];
    const chVal = chans.map((c) => String(c.channel_id).padStart(2, '0')).join(',');
    const chLabel = chans.length > 0
      ? chans.map((c) => `${String(c.channel_id).padStart(2, '0')} ${c.name}`).join('、')
      : '未指定（沿用旧规则 Lv≤18 新手全频道）';
    paramTxt = `<div class="ev-guide-box">
         <div class="ev-param-row">
           <input class="inp small ev-param ev-guide-pct" data-id="6" type="number" min="-1" max="65535"
                  value="${cur >= 0 ? cur : ''}" placeholder="默认 ${def}" title="经验加成 %，填数值后按回车或点【应用】；留空 = 用默认值 ${def}">
           <button class="btn small primary ev-guide-apply" data-id="6">应用</button>
         </div>
         <div class="ev-param-row">
           <input class="inp small ev-guide-channels" data-id="6" list="evChannelList" autocomplete="off"
                  placeholder="频道：06 或 06,23,24" value="${esc(chVal)}"
                  title="固定指定的频道编号（1 个或多个，逗号分隔），如 06 拍卖行频道 或 06,23,24；留空 = 不指定频道（沿用旧规则 Lv≤18 新手全频道）">
         </div>
         <div class="ev-hint">${esc(ev.parameter_text || '')} · 已选频道：<b>${esc(chLabel)}</b></div>
       </div>`;
  } else if (isPot) {
    // 活动 12（s199）：土罐改版 —— GM 填写道具名称关键词（子串匹配：填「土罐的袖珍罐」= 所有土罐的袖珍罐都生效；填「土罐的袖珍罐 (首饰)」= 只对那一件生效），
    // 对 袖珍罐 / 魔盒 / 随机盒 等一切随机开启类消耗品生效：主奖励进背包，多抽出的奖励由 GM 邮件发送
    const pots = Array.isArray(ev.pot_items) ? ev.pot_items : [];
    const potVal = pots.map((p) => p.keyword).join(', ');
    const potLabel = pots.length > 0
      ? pots.map((p) => `${p.keyword}（匹配 ${p.match_count != null ? p.match_count : 0} 件）`).join('、')
      : '未配置（本活动暂不作用于任何道具）';
    paramTxt = `<div class="ev-guide-box ev-pot-box">
         <div class="ev-param-row">
           <input class="inp small ev-param ev-pot-rolls" data-id="12" type="number" min="1" max="999"
                  value="${cur >= 0 ? cur : ''}" placeholder="默认 ${def}" title="额外多抽次数 1~999（可填 99 / 199 等）；多抽 1 次 = 开 1 个道具得 2 份奖励（只扣 1 个道具）：主奖励进背包，多抽的 1 份走 GM 邮件">
           <button class="btn small primary ev-pot-apply" data-id="12">应用</button>
         </div>
         <div class="ev-param-row">
           <input class="inp small ev-pot-items" data-id="12" list="evPotList" autocomplete="off"
                  placeholder="关键词：土罐的袖珍罐 或 关键词1,关键词2" value="${esc(potVal)}"
                  title="道具名称关键词（1~16 个，逗号分隔，从下拉里点选或手输片段）：名称包含关键词的道具都生效 —— 填「土罐的袖珍罐」= 所有土罐的袖珍罐；填「土罐的袖珍罐 (首饰)」= 只对那一件生效；适用 袖珍罐 / 魔盒 / 随机盒 等一切随机开启类消耗品；留空 = 不作用于任何道具">
         </div>
         <div class="ev-hint">${esc(ev.parameter_text || '')} · 关键词：<b>${esc(potLabel)}</b> · 多抽奖励走 GM 邮件</div>
       </div>`;
  } else if (isCera) {
    // 活动 13（s201 / s202）：点券狂欢活动 —— 每日每个点「游戏开始」进入赛丽亚房间的角色由 GM 邮件发放 参数 点券（默认 1000，1~9999999）
    paramTxt = `<div class="ev-param-row">
           <input class="inp small ev-param ev-cera-amount" data-id="13" type="number" min="1" max="9999999"
                  value="${cur >= 0 ? cur : ''}" placeholder="默认 ${def}" title="每日点券 1~9999999（默认 1000）；每天每个进赛丽亚房间的角色发一封 GM 邮件，领取后直接充入账号点券">
           <button class="btn small primary ev-apply" data-id="13">应用</button>
         </div>
         <div class="ev-hint">${esc(ev.parameter_text || '')} · 当前：${cur >= 0 ? '<b>参数 ' + cur + '</b>' : '默认 ' + def}</div>`;
  } else if (isEnhRate || isComposeRate) {
    // 活动 60「装备强化乐翻天」（s229）/ 活动 59「天空套的合同旅途」（s232）：右侧列只显示当前成功率摘要（指针 + 方框在中间列）
    paramTxt = cur >= 0 && cur <= 100
      ? `<div class="ev-hint">当前${isComposeRate ? '天空套合成率' : '强化成功率'}：<b>${cur}%</b></div>`
      : `<span class="muted">${isComposeRate ? '系统合成率' : '系统强化率'}（默认，不干预）</span>`;
  } else if (isQRate) {
    // 活动 64 副本夺宝 / 65 深渊赐福（s211）：右侧列只显示当前六品质爆率摘要（六个输入框在中间列）
    const qr = ev.quality_rates || {};
    const qrNames = Array.isArray(qr.names) && qr.names.length === 6 ? qr.names : EV_QRATE_NAMES;
    const qrPcts = Array.isArray(qr.percents) && qr.percents.length === 6 ? qr.percents : null;
    paramTxt = qr.configured && qrPcts
      ? `<div class="ev-hint">当前爆率：` + qrNames.map((n, i) => `<span style="color:${EV_QRATE_COLORS[i] || '#ffd76a'}">${esc(n)}</span> <b>${esc(qrPcts[i])}%</b>`).join(' / ') + `</div><div class="ev-hint">合计：<b>${esc(qr.total_percent || '100')}%</b></div>`
      : (Array.isArray(qr.default_percents) && qr.default_percents.length === 6
          ? '<span class="muted">未配置爆率（按 PVF 默认回填，开启也不会改变爆率）</span>'
          : '<span class="muted">未配置爆率（开启也不会改变爆率）</span>');
  } else if (isKnight) {
    // 活动 66（s209）：骑士源助力活动 —— 右侧列显示击杀排行 / 胜率 / 快照持币 / 发奖汇总（配置在中间列）
    paramTxt = evKnightRankHtml(ev);
  } else if (Number(ev.id) === 41) {
    // 活动 41 角色活动（s332）：当日职业 0-6 位图（0鬼剑士 1格斗家 2神枪手 3魔法师 4圣职者 5暗夜使者 6全职业），允许 1/2 等多数字组合
    const curTxt41 = cur >= 0 ? ev41JobInputValue(cur) : '';
    paramTxt = ev.parameter_enabled
      ? `<div class="ev-param-row">
           <input class="inp small ev-param ev-param41" data-id="41" type="text" autocomplete="off"
                  value="${esc(curTxt41)}" placeholder="默认 65535（全职业）｜可填 1/2" title="当日职业 0-6：0鬼剑士 1格斗家 2神枪手 3魔法师 4圣职者 5暗夜使者 6全职业（含转职及一次觉醒的职业，例如剑魂、剑圣）；允许填 1/2 等多数字组合；留空 = 全职业">
           <button class="btn small primary ev-apply" data-id="41">应用</button>
         </div>
         <div class="ev-hint">${esc(ev.parameter_text || '')} · 当前：${cur >= 0 ? '<b>' + esc(ev41JobText(cur)) + '</b>' : '默认 ' + def + '（全职业）'}</div>`
      : '<span class="muted">开关即生效，无参数</span>';
  } else {
    paramTxt = ev.parameter_enabled
      ? `<div class="ev-param-row">
           <input class="inp small ev-param" data-id="${ev.id}" type="number" min="-1" max="65535"
                  value="${cur >= 0 ? cur : ''}" placeholder="默认 ${def}" title="填数值后按回车或点【应用】；留空 = 用默认值 ${def}（-1）">
           <button class="btn small primary ev-apply" data-id="${ev.id}">应用</button>
         </div>
         <div class="ev-hint">${esc(ev.parameter_text || '')} · 当前：${cur >= 0 ? '<b>参数 ' + cur + '</b>' : '默认 ' + def}</div>`
      : '<span class="muted">开关即生效，无参数</span>';
  }
  const kind = ev.server_effect
    ? '<span class="tag on">服务端生效</span>'
    : '<span class="tag">仅展示</span>';
  const giftCountNow = Array.isArray(ev.gift_items) ? ev.gift_items.length : 0;
  const guideChanNow = Array.isArray(ev.channels) ? ev.channels : [];
  const potNow = Array.isArray(ev.pot_items) ? ev.pot_items : [];
  const paramNow = isMentor
    ? (() => {
        const mt = ev.mentor || {};
        return `<span class="muted">徒弟 3 件装备（${Number(mt.item1) > 0 && Number(mt.item2) > 0 && Number(mt.item3) > 0 ? '已配齐' : '未配齐'}）· 师父 ${Number(mt.master_gold) || 0} 金币 + ${Number(mt.master_cera) || 0} 点券 · 解约双方各付 ${Number(mt.dissolve_gold) || 0} 金币</span>`;
      })()
    : isPartyClear
    ? (() => {
        const pc = ev.party_clear || {};
        const regTxt = pc.all_regions ? '全地区' : (String(pc.regions || '').trim() || '未填地区');
        return `<span class="muted">好友/公会 ≥${Number(pc.min_companions) || 1} 名 · ${esc(regTxt)} · 累计 ${Number(pc.target_clears) || 1} 次 · 每次 ${Number(pc.gold_per_clear) || 0} 金币 + ${Number(pc.cera_per_clear) || 0} 点券</span>`;
      })()
    : isProtection
    ? evProtectionSummary(ev)
    : isGrowth
    ? (() => {
        const g = ev.growth || {};
        const nMs = (Array.isArray(g.milestones) ? g.milestones : []).filter((m) => m && Number(m.level) > 0).length;
        const cls = Array.isArray(g.classes) && g.classes.length ? g.classes.join('、') : '未填职业（不生效）';
        return `<span class="muted">职业 ${esc(cls)}（${g.class_valid ? '灯亮' : '灯灭'}）· 升至等级 ${nMs} 组${Number(g.recurring_step) > 0 ? ' · 每升 ' + Number(g.recurring_step) + ' 级' : ''}${Number(g.jobchange_item_count) > 0 ? ' · 初转奖励' : ''}${Number(g.awaken_item_count) > 0 ? ' · 觉醒奖励' : ''}</span>`;
      })()
    : isOnline
    ? (() => {
        const st = ev.stubborn || {};
        const stDefs = [['hp_regen', 'HP恢复量'], ['mp_regen', 'MP恢复量'], ['strength', '力量'], ['intelligence', '智力'], ['vitality', '体力'], ['spirit', '精神'], ['evasion', '回避率']];
        const nStat = stDefs.filter(([k]) => Number(st[k]) > 0).length;
        const feeParts = [];
        if (Number(st.mall_cera_fee) > 0) feeParts.push(`商城点券 +${Number(st.mall_cera_fee)}%`);
        if (Number(st.trade_fee) > 0) feeParts.push(`交易 +${Number(st.trade_fee)}%`);
        return `<span class="muted">属性减益 ${nStat} / 7 项${feeParts.length ? ' · ' + esc(feeParts.join(' / ')) : ''}（均按被拉黑层数叠加）</span>`;
      })()
    : isThief
    ? (() => {
        const tf = ev.thief_level || {};
        const parts = [];
        if (Number(tf.step) > 0) parts.push(`每升 ${Number(tf.step)} 级`);
        if (Number(tf.gold) > 0) parts.push(`${Number(tf.gold)} 金币`);
        if (Number(tf.cera) > 0) parts.push(`${Number(tf.cera)} 点券`);
        if (String(tf.qualities || '').trim()) parts.push('装备 ' + tf.qualities);
        return `<span class="muted">${parts.length ? esc(parts.join(' · ')) : '未配置'}</span>`;
      })()
    : isLucky
    ? (() => {
        const lk = ev.lucky || {};
        const parts = [];
        if (Number(lk.interval_minutes) > 0) parts.push(`每隔 ${Number(lk.interval_minutes)} 分钟`);
        if (Number(lk.winners) > 0) parts.push(`抽 ${Number(lk.winners)} 人`);
        const rw = [];
        if (Number(lk.gold) > 0) rw.push(`${Number(lk.gold)} 金币`);
        if (Number(lk.cera) > 0) rw.push(`${Number(lk.cera)} 点券`);
        if (rw.length) parts.push(`每人 ${rw.join(' + ')}`);
        return `<span class="muted">${parts.length ? esc(parts.join(' · ')) : '未配置'}</span>`;
      })()
    : isApc
    ? (() => {
        const apc = ev.apc_dolls || {};
        const items = Array.isArray(apc.items) ? apc.items : [];
        const parts = [];
        if (Number(apc.interval_minutes) > 0) parts.push(`每隔 ${Number(apc.interval_minutes)} 分钟`);
        if (items.length) parts.push(`${items.length} 种人偶（` + items.map((i) => `${i.item_name}×${i.count}`).join('、') + '）');
        return `<span class="muted">${parts.length ? esc(parts.join(' · ')) : '未配置'}</span>`;
      })()
    : isCos
    ? (() => {
        const cp = ev.cos_party || {};
        const cs = Array.isArray(cp.counts) ? cp.counts : [];
        const parts = [];
        if (Number(cp.online_minutes) > 0) parts.push(`累计在线 ${Number(cp.online_minutes)} 分钟`);
        if (Number(cp.kinds) > 0) parts.push(`随机 ${Number(cp.kinds)} 种 COS 消耗品`);
        if (cs.length) parts.push('数量 ' + cs.slice(0, Math.max(0, Number(cp.kinds) || cs.length)).map((x) => Number(x) || 0).join('/'));
        return `<span class="muted">${parts.length ? esc(parts.join(' · ')) : '未配置'}</span>`;
      })()
    : isPower
    ? (() => {
        const pw = ev.power_cards || {};
        if (!pw.configured) return '<span class="muted">未配置（5 项概率合计 1 + 触发次数）</span>';
        const pr = Array.isArray(pw.rates) ? pw.rates : [];
        const labels = ['+5', '+7', '+8', '+10', '+12'];
        const rateTxt = labels.map((lb, i) => `${lb} ${Number(pr[i] || 0)}`).join(' · ');
        return `<span class="muted">${esc(rateTxt)} · 每角色最多 ${Number(pw.max_triggers) || 0} 次</span>`;
      })()
    : isDress
    ? (() => {
        const du = ev.dress_up || {};
        if (!du.configured) return '<span class="muted">未配置（7 项概率合计 1）</span>';
        const dr = Array.isArray(du.rates) ? du.rates : [];
        return `<span class="muted">7 项概率 ${esc(dr.map((x) => Number(x) || 0).join(' / '))}（合计 1）</span>`;
      })()
    : isAmazing
    ? (() => {
        const ab = ev.amazing_box || {};
        if (!ab.configured) return '<span class="muted">未配置（默认 20 魔锤 → 5 炽星魔盒）</span>';
        return `<span class="muted">每消耗 ${Number(ab.hammer_per) || 0} 魔锤 → ${Number(ab.box_count) || 0} 炽星魔盒</span>`;
      })()
    : isGod
    ? (() => {
        const gsArr = Array.isArray(ev.god_stats) ? ev.god_stats : [];
        const n = gsArr.filter((g) => Number(g && g.value) !== 0).length;
        return `<span class="muted">${n > 0 ? '已配置 ' + n + ' 项属性' : '未配置（14 项全 0）'}</span>`;
      })()
    : isVault
    ? `<span class="muted">概率 ${cur >= 0 && cur <= 100 ? cur : 100}% · 物品 ${Array.isArray(ev.vault && ev.vault.items) ? ev.vault.items.length : 0} 件${ev.vault && ev.vault.channels && ev.vault.channels.length ? ' · 指定频道' : (ev.vault && ev.vault.all_channels ? ' · 全频道' : ' · 未选频道')}${ev.vault && ev.vault.regions && ev.vault.regions.length ? ' · ' + esc(ev.vault.regions.join('、')) : (ev.vault && ev.vault.all_dungeons ? ' · 全地下城' : ' · 未选地区')}</span>`
    : isGift
    ? `<span class="muted">${giftCountNow > 0 ? '自选物品 ' + giftCountNow + ' 种' : '旧默认 复活币×' + def + ' + 金币'}</span>`
    : isGuide
      ? `<span class="muted">${cur >= 0 ? '参数 ' + cur + '%' : '默认参数 ' + def + '%'} · ${guideChanNow.length > 0
          ? '频道 ' + esc(guideChanNow.map((c) => String(c.channel_id).padStart(2, '0') + ' ' + c.name).join('、'))
          : '未指定频道（Lv≤18 全频道）'}</span>`
      : isPot
        ? `<span class="muted">${cur >= 0 ? '多抽 ' + cur + ' 次' : '默认多抽 ' + def + ' 次'}（共 ${1 + (cur >= 0 ? cur : def)} 份，多抽 ${cur >= 0 ? cur : def} 份走 GM 邮件）· ${potNow.length > 0
            ? '关键词 ' + esc(potNow.map((p) => p.keyword).join('、'))
            : '未配置关键词（不生效）'}</span>`
        : isCera
          ? `<span class="muted">${cur >= 0 ? '每日点券 ' + cur : '默认每日点券 ' + def}</span>`
          : isQRate
            ? ''
            : (isEnhRate || isComposeRate)
              ? `<span class="muted">${cur >= 0 && cur <= 100 ? (isComposeRate ? '天空套合成率 ' : '强化成功率 ') + cur + '%' : (isComposeRate ? '系统合成率（默认）' : '系统强化率（默认）')}</span>`
              : `<span class="muted">${cur >= 0 ? '参数 ' + cur : '默认参数 ' + def}</span>`;
  // s208：活动 12 的单独时间段（其余活动 own_window 为 null）
  const ownWin = ev.own_window || null;
  const ownWinOn = !!(ownWin && ownWin.enabled && ownWin.has_window);
  const knightPhaseCls = { running: 'on', waiting: 'dirty', stopped: 'dirty', pending_draw: 'dirty', drawn: 'off', inactive: 'off', unconfigured: 'off' };
  const stateTxt = isKnight && kdInfo
    ? `<span class="badge ${knightPhaseCls[kdInfo.phase] || 'off'}">${esc(kdInfo.phase_text || '')}</span> <span class="muted">活动 66 专属配置 · 不受总开关约束</span>`
    : active
    ? `<span class="badge on">生效中</span>${ownWinOn ? ` <span class="badge on">单独时段内</span>` : ''} ${paramNow}`
    : checked
      ? (ownWinOn
          ? `<span class="badge ${ownWin.phase === 'waiting' ? 'dirty' : 'off'}">已勾选 · ${esc(ownWin.phase_text || '单独时段未生效')}</span> ${paramNow}`
          : `<span class="badge dirty">已勾选 · 总开关未生效</span> ${paramNow}`)
      : '<span class="badge off">未勾选</span>';
  // s208b：活动 12 的说明列改用一句简述；单独时间段控件从右侧参数列挪到中间说明列
  // s209：活动 66 说明列同样用一句简述 + 专属配置面板（时段 / 据点频道 / 保存并启用 / 关闭活动）
  // s229：活动 60「装备强化乐翻天」说明列用一句简述 + 指针（滑块）/ 方框（数值框）配置
  // s232：活动 59「天空套的合同旅途」同款指针（滑块）/ 方框（数值框）配置
  const effectTxt = isMentor ? EV24_SHORT_EFFECT : isPartyClear ? EV16_SHORT_EFFECT : isProtection ? EV57_SHORT_EFFECT : isGrowth ? EV30_SHORT_EFFECT : isOnline ? EV29_SHORT_EFFECT : isThief ? EV43_SHORT_EFFECT : isLucky ? EV69_SHORT_EFFECT : isApc ? EV70_SHORT_EFFECT : isCos ? EV71_SHORT_EFFECT : isFive ? EV72_SHORT_EFFECT : isDiligent ? EV73_SHORT_EFFECT : isSeria ? EV76_SHORT_EFFECT : isPower ? EV56_SHORT_EFFECT : isDress ? EV49_SHORT_EFFECT : isAmazing ? EV52_SHORT_EFFECT : isGod ? EV67_SHORT_EFFECT : isVault ? EV58_SHORT_EFFECT : isPot ? esc(EV12_SHORT_EFFECT) : isKnight ? EV66_SHORT_EFFECT : isQRate ? (Number(ev.id) === 64 ? EV64_SHORT_EFFECT : EV65_SHORT_EFFECT) : isEnhRate ? EV60_SHORT_EFFECT : isComposeRate ? EV59_SHORT_EFFECT : esc(ev.effect_text);
  const checkCell = isKnight
    ? `<label class="switch" title="活动 66 开关（专属配置）：勾上 = 先把本行时段与 16 个据点频道填好，点【保存并启用】；取消勾选 = 关闭活动 66（保留已填时段与频道）"><input type="checkbox" class="ev-knight-toggle" data-id="66" ${checked ? 'checked' : ''}><span class="track"></span><span class="state">${checked ? '已选' : '未选'}</span></label>`
    : isGrowth
      ? `<label class="switch" title="活动 30 开关：建议用本行【保存并启用】/【关闭活动】；勾上需要已保存有效职业过滤"><input type="checkbox" class="ev-toggle" data-id="${ev.id}" ${checked ? 'checked' : ''}><span class="track"></span><span class="state">${checked ? '已选' : '未选'}</span></label>`
      : isProtection
        ? `<label class="switch" title="活动 57 开关：建议用本行【保存并启用】/【关闭活动】；勾上按已保存的押金/手续费/商城配置保存并启用"><input type="checkbox" class="ev-toggle" data-id="${ev.id}" ${checked ? 'checked' : ''}><span class="track"></span><span class="state">${checked ? '已选' : '未选'}</span></label>`
        : isPartyClear
          ? `<label class="switch" title="活动 16 开关：建议用本行【保存并启用】/【关闭活动】；勾上按本行好友/公会人数、地区、累计次数、奖励物品、金币/点券配置保存并启用"><input type="checkbox" class="ev-toggle" data-id="${ev.id}" ${checked ? 'checked' : ''}><span class="track"></span><span class="state">${checked ? '已选' : '未选'}</span></label>`
          : isMentor
            ? `<label class="switch" title="活动 24 开关：建议用本行【保存并启用】/【关闭活动】；勾上按本行 3 件装备、师父金币/点券、解约双方各付金币配置保存并启用"><input type="checkbox" class="ev-toggle" data-id="${ev.id}" ${checked ? 'checked' : ''}><span class="track"></span><span class="state">${checked ? '已选' : '未选'}</span></label>`
        : `<label class="switch" title="只是备选勾选；要生效需打开上方活动总开关"><input type="checkbox" class="ev-toggle" data-id="${ev.id}" ${checked ? 'checked' : ''}><span class="track"></span><span class="state">${checked ? '已选' : '未选'}</span></label>`;
  return `<tr data-id="${ev.id}">
    <td>${checkCell}</td>
    <td class="ev-name"><b>${esc(ev.name)}</b><div class="muted mono">#${ev.id}</div><div class="ev-state">${stateTxt}</div></td>
    <td>${kind}</td>
    <td class="wrap">${effectTxt}${isGod ? evGodHtml(ev) : ''}${isVault ? evVaultHtml(ev) : ''}${(isPot || isOnline || isThief || isGrowth || isProtection || isPartyClear || isMentor || isLucky || isApc || isCos || isFive || isDiligent || isSeria || isPower || isDress || isAmazing) ? evPotWinHtml(ev, ev.id) : ''}${isDress ? evDressUpHtml(ev) : ''}${isPower ? evPowerCardsHtml(ev) : ''}${isAmazing ? evAmazingBoxHtml(ev) : ''}${isOnline ? evStubbornHtml(ev) : ''}${isThief ? evThiefLevelHtml(ev) : ''}${isLucky ? evLuckyHtml(ev) : ''}${isApc ? evApcDollHtml(ev) : ''}${isCos ? evCosPartyHtml(ev) : ''}${isFive ? evFivePotsHtml(ev) : ''}${isDiligent ? evDiligentHtml(ev) : ''}${isSeria ? evSeriaCareHtml(ev) : ''}${isGrowth ? evGrowthHtml(ev) : ''}${isProtection ? evProtectionHtml(ev) : ''}${isPartyClear ? evPartyClearHtml(ev) : ''}${isMentor ? evMentorHtml(ev) : ''}${isKnight ? evKnightHtml(ev) : ''}${isQRate ? evQualityRateHtml(ev) : ''}${(isEnhRate || isComposeRate) ? evEnhRateHtml(ev) : ''}</td>
    <td class="ev-param-cell">${paramTxt}</td>
  </tr>`;
}

function renderEventMaster() {
  const d = state.events;
  const m = d && d.master;
  if (!m) return;
  const cb = $('#evMasterToggle');
  if (cb) cb.checked = !!m.enabled;
  const st = $('#evMasterState');
  if (st) st.textContent = m.enabled ? '开' : '关';
  const badge = $('#evMasterBadge');
  const phaseCls = { on: 'on', waiting: 'dirty', ended: 'off', off: 'off' };
  if (badge) {
    badge.className = 'badge ' + (phaseCls[m.phase] || 'off');
    badge.textContent = m.phase_text || '总开关关闭';
  }
  const desc = $('#evMasterDesc');
  if (desc) {
    if (m.phase === 'on') desc.textContent = `正在放行下方已勾选的 ${d.checked_count} 个活动` + (m.has_window ? `（${evFmtShow(m.end_time)} 自动结束）` : '（长期生效，直到手动关闭）');
    else if (m.phase === 'waiting') desc.textContent = `${evFmtShow(m.start_time)} 自动生效，${evFmtShow(m.end_time)} 自动结束关闭`;
    else if (m.phase === 'ended') desc.textContent = `时段 ${evFmtShow(m.start_time)} ~ ${evFmtShow(m.end_time)} 已结束，活动已回归关闭；重新设时段或清空时段可再用`;
    else desc.textContent = '默认关闭：下方活动的勾选只是备选，按下总开关后才生效';
  }
  const ws = $('#evWinStart'), we = $('#evWinEnd');
  if (ws && document.activeElement !== ws) ws.value = m.has_window ? evFmtLocalInput(m.start_time) : '';
  if (we && document.activeElement !== we) we.value = m.has_window ? evFmtLocalInput(m.end_time) : '';
  const tip = $('#evMasterTip');
  if (tip) {
    tip.innerHTML = `当前总开关：<b>${m.enabled ? '开' : '关'}</b> · 已勾选活动 <b>${d.checked_count}</b> 个 · 真正生效 <b>${d.active_count}</b> 个` +
      (m.has_window ? ` · 生效时段：<b>${evFmtShow(m.start_time)} ~ ${evFmtShow(m.end_time)}</b>` : ' · 未设时间段（按总开关状态长期生效）') +
      '。设置时间段并点【按时段启用】会同时打开总开关，到点自动生效、超时自动回关；【清空时段】后保留当前总开关状态。';
  }
}

/* ================= s265 / EV2：活动开关台（按《ACT8_GM活动模块设计优化提案》） =================
 * 设计口径：51 项活动 = 51 枚开关，一屏看到总闸、7 个模块、每枚开关的灯 / 名称 / 一句话 / 当前值 / 展开明细。
 * 数据口径：完全复用 /api/events 实时数据与原表格开关（通过 dispatch change 走既有校验与保存接口），不新增写接口。
 * 状态 4 种：生效中（绿 on）/ 待生效（金 wait）/ 未启用（灰 off）/ 缺配置（红 red，仅已勾选且配置不完整时亮红）。
 */
const EV2_ST = { q: '', status: 'all', openId: 0, bound: false };
const EV2_QUICK_PARAM = new Set([2, 3, 4, 5, 6, 7, 8, 12, 13, 17, 25, 32, 33, 39, 40, 41, 42, 53, 54, 74, 75, 77]);
const EV2_CFG_KEYS = ['dress_up', 'power_cards', 'lucky', 'apc_dolls', 'cos_party', 'amazing_box', 'vault', 'growth', 'protection_fee', 'party_clear', 'mentor', 'stubborn', 'thief_level', 'five_pots', 'diligent', 'seria_care', 'quality_rates', 'knight_duel', 'god_stats', 'online_rewards', 'gift_items', 'channels', 'pot_items'];

function ev2Cfg(ev) {
  if (!ev) return null;
  for (const k of EV2_CFG_KEYS) {
    const v = ev[k];
    if (v && typeof v === 'object' && !Array.isArray(v)) return v;
  }
  return null;
}
function ev2Status(ev, d) {
  const m = (d && d.master) || {};
  const cfg = ev2Cfg(ev);
  if (ev.checked && cfg && (cfg.configured === false || cfg.usable === false)) return { key: 'red', text: '缺配置' };
  if (ev.active) return { key: 'on', text: '生效中' };
  if (ev.checked) {
    const own = ev.own_window;
    const ownOn = !!(own && own.enabled && own.has_window);
    if (ownOn && own.phase === 'ended') return { key: 'off', text: '独立时段已结束' };
    if (!ownOn && !m.enabled) return { key: 'off', text: '总闸关闭' };
    return { key: 'wait', text: '待生效' };
  }
  return { key: 'off', text: '未启用' };
}
function ev41JobDecode(v) {
  var n = Number(v);
  if (!isFinite(n) || n < 0 || n === 65535 || n > 127 || (n & 64)) return '6';
  var out = [];
  for (var j = 0; j < 6; j++) if (n & (1 << j)) out.push(String(j));
  return out.length ? out.join('/') : '6';
}
function ev41JobEncode(text) {
  var s = String(text == null ? '' : text).trim();
  if (s === '') return 65535;
  s = s.replace(/／/g, '/');
  var parts = s.split(/[\/,，、;；\s]+/).filter(function (x) { return x !== ''; });
  var mask = 0;
  for (var i = 0; i < parts.length; i++) {
    var v = String(parts[i]).trim();
    if (!/^[0-6]$/.test(v)) throw new Error('当日职业只能填 0-6（0鬼剑士 1格斗家 2神枪手 3魔法师 4圣职者 5暗夜使者 6全职业），多个用 / 分隔，如 1/2');
    var n = Number(v);
    if (n === 6) mask |= 64; else mask |= (1 << n);
  }
  return mask || 65535;
}
function ev41JobText(v) {
  var n = Number(v);
  if (!isFinite(n) || n < 0 || n === 65535 || n > 127 || (n & 64)) return '全职业';
  var s = ev41JobDecode(n);
  return s && s !== '6' ? ('职业 ' + s) : '全职业';
}
function ev41JobInputValue(v) {
  var n = Number(v);
  if (!isFinite(n) || n < 0 || n === 65535) return '';
  return ev41JobDecode(n);
}
function ev2ParamValue(ev) {
  const p = Number(ev.parameter1);
  if (Number.isFinite(p) && p >= 0) return p;
  return Number(ev.default_parameter) || 0;
}
function ev2Chip(ev, d) {
  const id = Number(ev.id);
  const meta = (window.EV2_META && window.EV2_META.events && window.EV2_META.events[id]) || {};
  const p = ev2ParamValue(ev);
  const cfg = ev2Cfg(ev);
  switch (id) {
    case 2: return `${p}`;
    case 3: return `+${p}%`;
    case 4: return `${p} 个/日`;
    case 5: {
      const gi = Array.isArray(ev.gift_items) ? ev.gift_items.filter((x) => x && (x.name || x.item_name || x.item_id)) : [];
      return gi.length ? `自选 ${gi.length} 种` : `默认 ${p} 币`;
    }
    case 6: {
      const chs = Array.isArray(ev.channels) ? ev.channels : [];
      const first = chs.length && chs[0] && chs[0].label ? String(chs[0].label).split(' ')[0] : '全频道';
      const ch = chs.length > 1 ? `${first}+${chs.length - 1}` : first;
      return `${ch} · +${p}%`;
    }
    case 7: return `×${p}`;
    case 8: case 32: return `+${p} 胜点`;
    case 12: {
      const pi = Array.isArray(ev.pot_items) ? ev.pot_items : [];
      return `${p} 次` + (pi.length ? ` · ${pi.length} 项` : '');
    }
    case 13: return `${fmtNum(p)} 点券`;
    case 16: {
      const n = cfg && Number(cfg.target_clears);
      return n ? `累计 ${n} 次` : (meta.chip || '独立配置');
    }
    case 17: return `返 ${p}%`;
    case 24: return cfg && cfg.usable ? '已配置' : '未配置';
    case 25: case 53: case 54: case 75: return `+${p}% 经验`;
    case 29: return cfg && cfg.configured ? '按层累计' : '未配置';
    case 30: {
      const ms = cfg && Array.isArray(cfg.milestones) ? cfg.milestones.filter((x) => x && x.level > 0) : [];
      return ms.length ? `${ms.length} 档奖励` : (meta.chip || '专属配置');
    }
    case 33: return `+${p}% 公会`;
    case 39: return `+${p}% 胜点`;
    case 40: return `减 ${p}%`;
    case 41: return ev41JobText(p);
    case 42: return `+${p}% 经验`;
    case 43: {
      const m2 = cfg && cfg.summary ? String(cfg.summary).match(/每升\s*(\d+)\s*级/) : null;
      return m2 ? `每 ${m2[1]} 级` : (cfg && cfg.configured ? '已配置' : '未配置');
    }
    case 49: return cfg && cfg.configured ? `${cfg.pieces_per_reward || 2} 件 → 1 张` : '未配置';
    case 52: return cfg ? `${cfg.hammer_per} 锤 → ${cfg.box_count} 盒` : '未配置';
    case 57: {
      if (!cfg || !cfg.has_any_override) return '系统默认';
      const bits = [];
      if (cfg.mall_discount_text) bits.push(cfg.mall_discount_text.replace(/\s+/g, ''));
      if (cfg.fee_set) bits.push(`${cfg.fee_percent}%`);
      else if (cfg.deposit_set) bits.push('押金改');
      return bits.join(' · ') || '已配置';
    }
    case 58: {
      const n = cfg && Array.isArray(cfg.items) ? cfg.items.length : 0;
      return n ? `${n} 件 · ${p}%` : `${p}%`;
    }
    case 59: case 60: {
      const v = ev2ParamValue(ev);
      const base = (v >= 65535 || v < 0) ? '系统默认' : `${v}%`;
      return ev.free_cost ? `${base} · 免料` : base;
    }
    case 64: case 65: return cfg && cfg.configured ? '合计 100%' : '未配置';
    case 66: {
      const kd = cfg;
      if (!kd) return '专属配置';
      if (kd.phase === 'drawn') return '已开奖';
      if (kd.phase === 'on') return '进行中';
      if (kd.phase === 'waiting') return '待开始';
      return '专属配置';
    }
    case 67: return '14 项属性';
    case 69: return cfg && cfg.configured ? `${cfg.interval_minutes} 分 · ${cfg.winners} 人` : '未配置';
    case 70: return cfg && cfg.configured ? `${cfg.interval_minutes} 分 · ${(cfg.items || []).length} 种` : '未配置';
    case 71: return cfg && cfg.configured ? `${cfg.online_minutes} 分 · ${cfg.kinds} 种` : '未配置';
    case 72: return cfg ? `${cfg.fatigue_per} 疲劳 · 各 ${cfg.pot_count}` : (meta.chip || '');
    case 73: return cfg && cfg.configured ? `${cfg.need_tasks} 任务 · ${fmtNum(cfg.gold)} 金` : '未配置';
    case 74: return p >= 10000 ? '必触发' : `${(p / 100).toFixed(2).replace(/\.?0+$/, '')}%`;
    case 76: {
      const cs = cfg && Array.isArray(cfg.counts) ? cfg.counts.length : 0;
      return cfg && cfg.configured ? `${cfg.minutes} 分 · ${cs} 色` : '未配置';
    }
    case 77: return `+${p}% 掉率`;
    case 102: return '抑制';
    default: return meta.chip || '';
  }
}
function ev2PanelHtml(mod, evs, d) {
  const rows = evs.map((ev) => {
    const id = Number(ev.id);
    const meta = (window.EV2_META.events && window.EV2_META.events[id]) || {};
    const st = ev2Status(ev, d);
    const one = meta.one || String(ev.effect_text || '').replace(/\s+/g, ' ').slice(0, 30);
    const chip = ev2Chip(ev, d);
    const chipCls = st.key === 'red' ? 'red' : st.key === 'wait' ? 'warn' : st.key === 'off' ? 'off' : '';
    const open = EV2_ST.openId === id;
    const row = `<div class="ev2-row" data-id="${id}">
      <span class="ev2-lamp ${st.key}" title="${esc(st.text)}"></span>
      <span class="ev2-name" data-ev2-open="${id}" title="${esc(ev.name)}（#${id}）· 点击${open ? '收起' : '展开'}完整说明"><span class="id">#${id}</span>${esc(ev.name)}</span>
      <span class="ev2-one" title="${esc(one)}">${esc(one)}</span>
      <span class="ev2-chip ${chipCls}" title="${esc(chip || st.text)}">${esc(chip || st.text)}</span>
      <button class="ev2-more" data-ev2-open="${id}" title="${open ? '收起说明' : '展开说明'}">${open ? '▾' : '▸'}</button>
      <label class="ev2-tg" title="${esc(st.text)} · 点击${ev.checked ? '关闭' : '开启'}（走原活动开关校验与保存）"><input type="checkbox" data-ev2-toggle="${id}" ${ev.checked ? 'checked' : ''}><span class="track2"></span><span class="knob2"></span></label>
    </div>`;
    return row + (open ? ev2DetailHtml(ev, d, st, meta) : '');
  }).join('');
  const onCnt = evs.filter((e) => ev2Status(e, d).key === 'on').length;
  return `<div class="ev2-panel">
    <div class="ev2-ph"><img src="${esc(mod.img)}" alt="" loading="lazy"><div><div class="nm">${esc(mod.name)}</div><div class="ct">${esc(mod.desc)}</div></div><div class="rt ${onCnt ? '' : 'idle'}"><i></i>${onCnt}/${evs.length} 生效</div></div>
    ${rows}
  </div>`;
}
function ev2DetailHtml(ev, d, st, meta) {
  const id = Number(ev.id);
  const cfg = ev2Cfg(ev);
  const bits = [];
  bits.push(`<div class="meta2"><b>状态</b>：${esc(st.text)} · <b>类型</b>：${ev.server_effect ? '服务端生效' : '仅客户端展示'}${ev.in_db ? '' : ' · 未入库(默认)'} · <b>编号</b>：#${id}</div>`);
  if (ev.own_window && ev.own_window.enabled && ev.own_window.has_window) {
    bits.push(`<div class="meta2 win"><b>独立时段</b>：${evFmtShow(ev.own_window.start_time)} ~ ${evFmtShow(ev.own_window.end_time)} · ${esc(ev.own_window.phase_text || ev.own_window.phase || '')}</div>`);
  }
  if (id === 66 && ev.knight_duel) {
    bits.push(`<div class="meta2 win"><b>骑士源助力</b>：${esc(ev.knight_duel.phase_text || ev.knight_duel.phase || '')}${ev.knight_duel.duration_seconds ? ` · 本轮 ${Math.round(ev.knight_duel.duration_seconds / 60)} 分钟` : ''}</div>`);
  }
  if (cfg && cfg.summary) {
    bits.push(`<div class="meta2"><b>当前配置</b>：${esc(cfg.summary)}</div>`);
  } else if (ev.parameter_enabled) {
    const pv = ev2ParamValue(ev);
    const pvTxt = id === 41 ? ev41JobText(pv) : String(pv);
    bits.push(`<div class="meta2"><b>当前参数</b>：${esc(pvTxt)}${ev.parameter_text ? `（${esc(ev.parameter_text)}）` : ''}</div>`);
  }
  let edit = '';
  if (ev.parameter_enabled && EV2_QUICK_PARAM.has(id)) {
    const cur = id === 5 ? (Number(ev.parameter1) >= 0 ? ev.parameter1 : ev.default_parameter) : (Number(ev.parameter1) >= 0 ? ev.parameter1 : ev.default_parameter);
    edit = id === 41
      ? `<div class="ev2-param-edit"><span>快速改参数（当日职业 0-6，可填 1/2）：</span><input class="ev2-param-input" type="text" autocomplete="off" value="${esc(ev41JobInputValue(cur))}" placeholder="如 1/2 或 6" aria-label="活动 41 当日职业"><button class="ev2-mini-btn" data-ev2-param-save="41">保存参数</button></div>`
      : `<div class="ev2-param-edit"><span>快速改参数（${esc(ev.parameter_text || '数值')}）：</span><input class="ev2-param-input" type="number" step="any" value="${esc(String(cur))}" aria-label="活动 ${id} 参数"><button class="ev2-mini-btn" data-ev2-param-save="${id}">保存参数</button></div>`;
  }
  return `<div class="ev2-detail" data-ev2-detail="${id}">
    <div class="raw">${esc(ev.effect_text || '')}</div>
    ${bits.join('')}${edit}
    <div style="margin-top:6px"><button class="ev2-goto" data-ev2-goto="${id}">在下方详细配置中调整（专属参数 / 时段 / 奖励） ›</button></div>
  </div>`;
}
function renderEv2Board() {
  const box = $('#ev2Board');
  if (!box) return;
  const d = state.events;
  const META = window.EV2_META;
  if (!d || !d.events || !META) {
    if (!d || !d.events) box.innerHTML = '<div class="ev2-empty">正在读取活动列表…</div>';
    else box.innerHTML = '<div class="ev2-empty">未加载 event_meta.js，活动开关台元数据缺失</div>';
    return;
  }
  const m = d.master || {};
  const evs = d.events || [];
  const counts = { on: 0, wait: 0, red: 0, off: 0 };
  evs.forEach((e) => { counts[ev2Status(e, d).key]++; });
  if (!box.querySelector('.ev2-cols')) {
    box.innerHTML = `<div class="ev2-corner tl"></div><div class="ev2-corner tr"></div><div class="ev2-corner bl"></div><div class="ev2-corner br"></div>
      <div class="ev2-hd">
        <div class="ev2-brand"><div class="ev2-crest">EV2</div><div><h2 class="ev2-h1">活动开关台</h2><div class="ev2-sub">ACT8 · 运营活动总览与逐项开关 · 7 个模块 · 51 项活动 · 勾选后 1 秒内热生效</div></div></div>
        <div class="ev2-master"><div><div class="lab">活动总闸 · MASTER</div><div class="val" id="ev2MasterVal">—</div></div><label class="ev2-lever" title="活动总开关（与下方原表格总开关同步）"><input type="checkbox" id="ev2MasterChk"><span class="bar"></span><span class="knob"></span></label></div>
      </div>
      <div class="ev2-stats" id="ev2Stats"></div>
      <div class="ev2-tools">
        <input type="search" id="ev2Search" placeholder="搜索活动编号 / 名称 / 一句话 / 说明…" autocomplete="off">
        <select id="ev2Status" title="按状态筛选">
          <option value="all">全部状态</option><option value="on">● 生效中</option><option value="wait">● 待生效</option><option value="red">● 缺配置</option><option value="off">● 未启用</option>
        </select>
        <span class="ev2-tool-note">灯亮 = 已勾选；点活动名展开完整说明；右侧开关走原活动校验并热生效</span>
      </div>
      <div class="ev2-cols" id="ev2BoardBody"></div>`;
    box.querySelector('#ev2Search').addEventListener('input', (e) => { EV2_ST.q = e.target.value || ''; renderEv2Board(); });
    box.querySelector('#ev2Status').addEventListener('change', (e) => { EV2_ST.status = e.target.value || 'all'; renderEv2Board(); });
    box.querySelector('#ev2MasterChk').addEventListener('change', (e) => { postEventMaster({ enabled: !!e.target.checked }); });
  }
  const masterChk = box.querySelector('#ev2MasterChk');
  if (masterChk && document.activeElement !== masterChk) masterChk.checked = !!m.enabled;
  box.querySelector('#ev2MasterVal').textContent = `${m.enabled ? '已开启' : '已关闭'} · ${m.phase_text || ''} · 已勾选 ${d.checked_count ?? '—'}/${d.total ?? evs.length}`;
  const nowTxt = d.now ? (() => { const t = new Date(Number(d.now) * 1000); return isNaN(t.getTime()) ? nowTime() : `${String(t.getHours()).padStart(2, '0')}:${String(t.getMinutes()).padStart(2, '0')}:${String(t.getSeconds()).padStart(2, '0')}`; })() : nowTime();
  box.querySelector('#ev2Stats').innerHTML = `<div class="ev2-stat green"><b>${counts.on}</b>生效中</div><div class="ev2-stat amber"><b>${counts.wait}</b>待生效</div><div class="ev2-stat red"><b>${counts.red}</b>缺配置</div><div class="ev2-stat"><b>${counts.off}</b>未启用</div><div class="ev2-stat"><b>${evs.length}</b>项活动 · 7 模块</div><div class="ev2-sync">实时同步 ${esc(nowTxt)} · 服务端生效 ${d.server_active ?? '—'}/${d.server_total ?? '—'}</div>`;
  const searchEl = box.querySelector('#ev2Search');
  if (searchEl && document.activeElement !== searchEl && searchEl.value !== EV2_ST.q) searchEl.value = EV2_ST.q;
  const statusEl = box.querySelector('#ev2Status');
  if (statusEl && statusEl.value !== EV2_ST.status) statusEl.value = EV2_ST.status;
  const q = EV2_ST.q.trim().toLowerCase();
  const body = box.querySelector('#ev2BoardBody');
  const html = META.modules.map((mod) => {
    const list = evs.filter((ev) => ((META.events[ev.id] && META.events[ev.id].cat) || '') === mod.key)
      .filter((ev) => EV2_ST.status === 'all' || ev2Status(ev, d).key === EV2_ST.status)
      .filter((ev) => {
        if (!q) return true;
        const meta = META.events[ev.id] || {};
        return `#${ev.id} ${ev.id} ${ev.name} ${meta.one || ''} ${ev.effect_text || ''}`.toLowerCase().includes(q);
      })
      .sort((a, b) => Number(a.id) - Number(b.id));
    return list.length ? ev2PanelHtml(mod, list, d) : '';
  }).join('');
  body.innerHTML = html || '<div class="ev2-empty">没有匹配的活动（试试清空搜索或切换状态筛选）</div>';
  if (EV2_ST.bound) return;
  EV2_ST.bound = true;
  box.addEventListener('change', (e) => {
    const tg = e.target && e.target.closest ? e.target.closest('input[data-ev2-toggle]') : null;
    if (!tg) return;
    const id = Number(tg.dataset.ev2Toggle);
    ev2Toggle(id, !!tg.checked);
  });
  box.addEventListener('click', (e) => {
    const openBtn = e.target && e.target.closest ? e.target.closest('[data-ev2-open]') : null;
    if (openBtn) {
      const id = Number(openBtn.dataset.ev2Open);
      EV2_ST.openId = EV2_ST.openId === id ? 0 : id;
      renderEv2Board();
      return;
    }
    const gotoBtn = e.target && e.target.closest ? e.target.closest('[data-ev2-goto]') : null;
    if (gotoBtn) { ev2GotoLegacy(Number(gotoBtn.dataset.ev2Goto)); return; }
    const saveBtn = e.target && e.target.closest ? e.target.closest('[data-ev2-param-save]') : null;
    if (saveBtn) {
      const id = Number(saveBtn.dataset.ev2ParamSave);
      const detail = saveBtn.closest('.ev2-detail');
      const inp = detail ? detail.querySelector('.ev2-param-input') : null;
      const raw = inp ? inp.value.trim() : '';
      let param;
      if (id === 41) {
        try { param = ev41JobEncode(raw); } catch (err) { toast(err.message || '当日职业格式错误', 'err'); return; }
      } else {
        if (raw === '' || !Number.isFinite(Number(raw))) { toast('请填写有效数字参数', 'err'); return; }
        param = Number(raw);
      }
      const ev = (state.events.events || []).find((x) => Number(x.id) === id);
      if (!ev) return;
      setEventState(id, !!ev.checked, param);
    }
  });
}
function ev2Toggle(id, want) {
  const row = document.querySelector(`#eventsTable tr[data-id="${id}"]`);
  const inp = row ? (row.querySelector('input.ev-knight-toggle') || row.querySelector('input.ev-toggle')) : null;
  if (inp) {
    if (inp.checked !== want) {
      inp.checked = want;
      inp.dispatchEvent(new Event('change', { bubbles: true }));
    }
    return;
  }
  setEventState(id, want);
}
function ev2GotoLegacy(id) {
  const leg = $('#ev2Legacy');
  if (leg) leg.open = true;
  const hit = () => {
    const row = document.querySelector(`#eventsTable tr[data-id="${id}"]`);
    if (!row) return false;
    row.scrollIntoView({ behavior: 'smooth', block: 'center' });
    row.style.outline = '2px solid #f0c36b';
    row.style.outlineOffset = '-1px';
    setTimeout(() => { row.style.outline = ''; row.style.outlineOffset = ''; }, 2600);
    return true;
  };
  if (hit()) return;
  const s = $('#evSearch'), f = $('#evFilter');
  if (s) s.value = '';
  if (f) f.value = 'all';
  if (state.events) renderEvents();
  setTimeout(hit, 60);
}

function renderEvents() {
  const d = state.events;
  if (!d) return;
  renderEventMaster();
  const q = ($('#evSearch')?.value || '').trim().toLowerCase();
  const filter = $('#evFilter')?.value || 'all';
  const rows = (d.events || []).filter((ev) => {
    if (filter === 'active' && !ev.active) return false;
    if (filter === 'on' && !ev.checked) return false;
    if (filter === 'off' && ev.checked) return false;
    if (filter === 'server' && !ev.server_effect) return false;
    if (filter === 'display' && ev.server_effect) return false;
    if (q && !(`#${ev.id} ${ev.id} ${ev.name} ${ev.effect_text}`.toLowerCase().includes(q))) return false;
    return true;
  });
  $('#evSummary').textContent = `共 ${d.total} 个 · 已勾选 ${d.checked_count} 个 · 生效 ${d.active_count} 个`;
  $('#evCount').textContent = `显示 ${rows.length} / ${d.events.length}`;
  const pa = $('#pillEvActive'), ps = $('#pillEvServer'), pd = $('#pillEvDisplay');
  pa.className = 'pill ' + (d.active_count ? 'ok' : '');
  pa.innerHTML = `<i class="dot"></i>生效中 ${d.active_count}/${d.catalog_total}`;
  ps.className = 'pill ' + (d.server_active ? 'ok' : (d.server_checked ? 'warn' : ''));
  ps.innerHTML = `<i class="dot"></i>服务端生效 ${d.server_active}/${d.server_total}（已勾选 ${d.server_checked}）`;
  pd.className = 'pill';
  pd.innerHTML = `<i class="dot"></i>仅客户端展示 ${d.display_total} 个`;
  const chDl = $('#evChannelList');
  if (chDl) {
    const chOpts = Array.isArray(d.channel_options) ? d.channel_options : [];
    chDl.innerHTML = chOpts.map((c) => `<option value="${esc(c.label)}">频道 ${String(c.id).padStart(2, '0')} · ${esc(c.name)}</option>`).join('');
  }
  const rgDl = $('#evVaultRegionList');
  if (rgDl) {
    const rgOpts = Array.isArray(d.vault_region_options) ? d.vault_region_options : EV58_FALLBACK_REGIONS;
    rgDl.innerHTML = rgOpts.map((r) => `<option value="${esc(r)}"></option>`).join('');
  }
  const head = '<colgroup><col style="width:78px"><col style="width:200px"><col style="width:88px"><col><col style="width:330px"></colgroup>' +
    '<thead><tr><th>勾选（备选）</th><th>活动</th><th>类型</th><th>效果 / 来源说明</th><th>参数调整（数值 / 活动5 物品自选 / 活动6 指定频道 / 活动12 罐类多抽）</th></tr></thead>';
  const body = rows.length
    ? rows.map(evRowHtml).join('')
    : '<tr><td colspan="5" class="empty">没有匹配的活动</td></tr>';
  $('#eventsTable').innerHTML = head + `<tbody>${body}</tbody>`;
  const vaultBox = $('#eventsTable .ev-vault[data-id="58"]');
  if (vaultBox) evVaultRefresh(vaultBox);
  const growthBox = $('#eventsTable .ev-growth[data-id="30"]');
  if (growthBox) evGrowthRefreshLamp(growthBox);
  const dressBoxInit = $('#eventsTable .ev-dress[data-id="49"]');
  if (dressBoxInit) evUpdateRateSum(dressBoxInit, 'ev-dress-rate', '.ev-sum');
  const powerBoxInit = $('#eventsTable .ev-power[data-id="56"]');
  if (powerBoxInit) evUpdateRateSum(powerBoxInit, 'ev-pw-rate', '.ev-sum');
  renderEv2Board();
}

async function setEventState(id, enabled, parameter, giftItems, channels, potItems, qualityRates, freeCost, vault, godStats, onlineRewards, growth, protectionFee, partyClear, mentor, stubborn, thiefLevel, lucky, apcDolls, cosParty, fivePots, diligent, seriaCare, powerCards, dressUp, amazingBox) {
  try {
    const body = { id: Number(id), enabled: !!enabled };
    if (parameter !== undefined && parameter !== null && parameter !== '') {
      if (Number(id) === 41) body.parameter = (typeof parameter === 'number') ? parameter : ev41JobEncode(parameter);
      else body.parameter = Number(parameter);
    }
    if (giftItems !== undefined) body.gift_items = giftItems;
    if (channels !== undefined) body.channels = channels;
    if (potItems !== undefined) body.pot_items = potItems;
    if (qualityRates !== undefined) body.quality_rates = qualityRates;
    if (freeCost !== undefined) body.free_cost = !!freeCost;   // s238：活动 60 / 59 免金币免材料（不传 = 保留原配置）
    if (vault !== undefined) body.vault = vault;               // s244：活动 58「105度的宝库」配置（不传 = 保留原配置）
    if (godStats !== undefined) body.god_stats = godStats;     // s252：活动 67「天界的神力」14 项属性 + 每项可生效频道（不传 = 保留原配置）
    if (onlineRewards !== undefined) body.online_rewards = onlineRewards; // s253：活动 29「累计在线有奖活动」六套奖励（不传 = 保留原配置）
    if (growth !== undefined) body.growth = growth;             // s254：活动 30「升级成长有礼活动」职业过滤 + 成长奖励（不传 = 保留原配置）
    if (protectionFee !== undefined) body.protection_fee = protectionFee; // s255：活动 57「消费陷阱与拍卖行的保护费」押金/手续费/商城折扣或上涨（不传 = 保留原配置）
    if (partyClear !== undefined) body.party_clear = partyClear; // s256：活动 16「一个人怕孤单」组队累计通关配置（不传 = 保留原配置）
    if (mentor !== undefined) body.mentor = mentor;             // s257：活动 24「师徒情深与恩断义绝」3 件装备 + 师父金币/点券 + 解约双方金币（不传 = 保留原配置）
    if (stubborn !== undefined) body.stubborn = stubborn;       // s258：活动 29「层层阻力，寸步难行」7 项属性 + 商城/交易手续费（不传 = 保留原配置）
    if (thiefLevel !== undefined) body.thief_level = thiefLevel; // s258：活动 43「暗夜使者升级活动 / 越战越勇」每升 N 级 + 金币/点券 + 装备品质（不传 = 保留原配置）
    if (lucky !== undefined) body.lucky = lucky;                 // s259：活动 69「谁是幸运儿？」每隔 N 分钟 + 抽 N 人 + 金币/点券（不传 = 保留原配置）
    if (apcDolls !== undefined) body.apc_dolls = apcDolls;       // s259：活动 70「来自阿拉德的先辈们」每隔 N 分钟 + APC 人偶清单与各数量（不传 = 保留原配置）
    if (cosParty !== undefined) body.cos_party = cosParty;       // s260：活动 71「COS装扮狂欢节」累计在线 N 分钟 + 随机 K 种 COS 消耗品及各自数量（不传 = 保留原配置）
    if (fivePots !== undefined) body.five_pots = fivePots;       // s260：活动 72「五罐朝贺」每消耗 N 疲劳值 + 五色袖珍罐各数量（不传 = 保留原配置）
    if (diligent !== undefined) body.diligent = diligent;        // s261：活动 73「勤劳的你」完成任务数 + 任务类型 + 金币/点券（不传 = 保留原配置）
    if (seriaCare !== undefined) body.seria_care = seriaCare;    // s262：活动 76「赛丽亚的呵护」房间累计在线分钟数 + 六色小晶块各数量（不传 = 保留原配置）
    if (powerCards !== undefined) body.power_cards = powerCards; // s263：活动 56「为了变强」5 项强化券概率 + 每角色每周期最多触发次数（不传 = 保留原配置）
    if (dressUp !== undefined) body.dress_up = dressUp;          // s263：活动 49「开始注重打扮」7 项装扮兑换券概率（不传 = 保留原配置）
    if (amazingBox !== undefined) body.amazing_box = amazingBox; // s264：活动 52「炽星魔盒的挑衅」每消耗 N 个魔锤 / 获得 M 个炽星魔盒（不传 = 保留原配置）
    const d = await api('/api/event-set', body);
    toast(d.message || '已更新', 'ok');
  } catch (e) {
    toast('操作失败: ' + e.message, 'err');
  }
  await loadEvents();
}

/* -------- 活动 5（s195）：新建角色赠送物品 —— 3 格「物品名称 + 数量」自选 -------- */
async function evResolveGiftRow(row) {
  const nameInp = row.querySelector('.ev-gift-name');
  const cntInp = row.querySelector('.ev-gift-count');
  const rawName = (nameInp.value || '').trim();
  const rawCnt = (cntInp.value || '').trim();
  const slot = row.dataset.slot || '?';
  if (!rawName) {
    if (rawCnt !== '') throw new Error(`第 ${slot} 格：填了数量但没填物品名称`);
    return null;
  }
  let itemId = 0;
  const m = rawName.match(/#(\d+)\s*$/);
  if (m) itemId = Number(m[1]);
  const plainName = m ? rawName.slice(0, m.index).trim() : rawName;
  let item = null;
  if (itemId) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(String(itemId)) + '&size=50');
    item = (d.items || []).find((x) => Number(x.id) === itemId) || null;
  }
  if (!item && plainName) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(plainName) + '&size=50');
    const exact = (d.items || []).filter((x) => x.name === plainName);
    item = exact.find((x) => x.stackable) || exact[0] || null;
  }
  if (!item) throw new Error(`第 ${slot} 格：没找到物品「${rawName}」，请从物品名称下拉里点选（格式：名称 #ID）`);
  let count = rawCnt === '' ? 1 : Number(rawCnt);
  if (!Number.isInteger(count) || count < 1) throw new Error(`第 ${slot} 格：「${item.name}」数量必须是正整数`);
  if (!item.stackable) {
    count = 1;
  } else {
    const maxCnt = Math.min(Number(item.stack_limit || 0), 65535);
    if (count > maxCnt) { count = maxCnt; toast(`「${item.name}」最多堆叠 ${maxCnt}，已自动改为 ${maxCnt}`, ''); }
  }
  nameInp.value = `${item.name} #${item.id}`;
  cntInp.value = count;
  return { item_id: item.id, count };
}

async function collectGiftItems() {
  const rows = $$('#eventsTable .ev-gift-row');
  const out = [];
  for (const row of rows) {
    const g = await evResolveGiftRow(row);
    if (g) out.push(g);
  }
  if (out.length > 3) throw new Error('最多只能设置 3 种物品');
  return out;
}

let evGiftDlTimer = 0;
function fillEvGiftDatalist(kw) {
  const dl = $('#evGiftList');
  if (!dl) return;
  clearTimeout(evGiftDlTimer);
  evGiftDlTimer = setTimeout(async () => {
    try {
      const d = await api('/api/catalog?q=' + encodeURIComponent(kw || '') + '&size=30');
      const items = d.items || [];
      dl.innerHTML = items.map((i) => `<option value="${esc(i.name)} #${i.id}">${esc(i.kind || '')} · ${i.stackable ? '可堆叠 ' + i.stack_limit : '不可堆叠（只能 1 件）'}</option>`).join('');
    } catch (e) { /* 目录查询失败时忽略：用户仍可手输「名称 #ID」 */ }
  }, 180);
}

async function applyGiftEvent5() {
  try {
    const gifts = await collectGiftItems();
    await setEventState(5, true, undefined, gifts);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 29（s258）：层层阻力，寸步难行 —— 7 项属性按被拉黑层数扣减 + 商城点券/交易手续费按层数加收 -------- */
async function applyStubbornEvent29() {
  try {
    const box = $('#eventsTable .ev-stubborn[data-id="29"]');
    if (!box) throw new Error('找不到活动 29 配置面板');
    const out = {};
    for (const inp of $$('#eventsTable .ev-stubborn[data-id="29"] .ev-stub-inp')) {
      const key = inp.dataset.key;
      const raw = String(inp.value || '').trim();
      if (!['hp_regen', 'mp_regen', 'strength', 'intelligence', 'vitality', 'spirit', 'evasion', 'mall_cera_fee', 'trade_fee'].includes(key)) continue;
      let v = raw === '' ? 0 : Number(raw);
      if (!Number.isInteger(v) || v < 0) throw new Error(`「${inp.title.split('：')[0]}」必须填 0 或正整数（留空 = 0）`);
      if (key === 'mall_cera_fee' || key === 'trade_fee') {
        if (v > 100) throw new Error(`「${inp.title.split('：')[0]}」每层加收不能超过 100%`);
      } else if (v > 65535) {
        throw new Error(`「${inp.title.split('：')[0]}」每层扣减不能超过 65535`);
      }
      out[key] = v;
      inp.value = v > 0 ? v : '';
    }
    if (!Object.values(out).some((v) => v > 0)) throw new Error('7 项属性与 2 项手续费全为 0（或留空），至少填一项才能启用活动 29');
    await setEventState(29, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, out);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 43（s258）：暗夜使者升级活动 / 越战越勇 —— 每升 N 级发金币 / 点券 / 随机 1~60 级装备 -------- */
async function applyThiefEvent43() {
  try {
    const box = $('#eventsTable .ev-thief[data-id="43"]');
    if (!box) throw new Error('找不到活动 43 配置面板');
    const stepInp = box.querySelector('.ev-thief-step');
    const goldInp = box.querySelector('.ev-thief-gold');
    const ceraInp = box.querySelector('.ev-thief-cera');
    const qualInp = box.querySelector('.ev-thief-qual');
    const readInt = (inp, label, min, max, def) => {
      const raw = inp ? String(inp.value || '').trim() : '';
      if (raw === '') return def;
      const v = Number(raw);
      if (!Number.isInteger(v) || v < min || v > max) throw new Error(`${label}必须是 ${min} ~ ${max} 的整数（留空 = ${def}）`);
      return v;
    };
    const step = readInt(stepInp, '每升等级', 1, 60, 0);
    if (step <= 0) throw new Error('「每升 N 级」必填（1 ~ 60）');
    const gold = readInt(goldInp, '金币', 0, 2000000000, 0);
    const cera = readInt(ceraInp, '点券', 0, 2000000000, 0);
    const qualities = qualInp ? String(qualInp.value || '').trim() : '';
    if (gold <= 0 && cera <= 0 && !qualities) throw new Error('金币 / 点券 / 装备品质至少填一项');
    if (qualities) {
      const known = new Set(['全', '全部', '普通', '高级', '稀有', '神器', '史诗', '勇者']);
      const toks = qualities.split(/[,，;；、\/\\\s|]+/).map((s) => s.trim()).filter(Boolean);
      const bad = toks.filter((t) => !known.has(t));
      if (bad.length) throw new Error(`装备品质未识别：${bad.join('、')}（可填 全 或 普通/高级/稀有/神器/史诗/勇者）`);
    }
    stepInp.value = step;
    if (gold > 0) goldInp.value = gold;
    if (cera > 0) ceraInp.value = cera;
    await setEventState(43, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, { step, gold, cera, qualities });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 69（s259）：谁是幸运儿？ —— 每隔 N 分钟抽全服在线幸运儿发金币 / 点券 -------- */
async function applyLuckyEvent69() {
  try {
    const box = $('#eventsTable .ev-lucky[data-id="69"]');
    if (!box) throw new Error('找不到活动 69 配置面板');
    const intervalInp = box.querySelector('.ev-lucky-interval');
    const winnersInp = box.querySelector('.ev-lucky-winners');
    const goldInp = box.querySelector('.ev-lucky-gold');
    const ceraInp = box.querySelector('.ev-lucky-cera');
    const readInt = (inp, label, min, max, def) => {
      const raw = inp ? String(inp.value || '').trim() : '';
      if (raw === '') return def;
      const v = Number(raw);
      if (!Number.isInteger(v) || v < min || v > max) throw new Error(`${label}必须是 ${min} ~ ${max} 的整数（留空 = ${def}）`);
      return v;
    };
    const interval = readInt(intervalInp, '「每隔多少分钟」', 1, 65535, 0);
    if (interval <= 0) throw new Error('「每隔多少分钟」必填（1 ~ 65535）');
    const winners = readInt(winnersInp, '「抽取人数」', 0, 999, 0);
    if (winners <= 0) throw new Error('「抽取人数」必填（1 ~ 999；默认 0 人不能启用）');
    const gold = readInt(goldInp, '金币', 0, 2000000000, 0);
    const cera = readInt(ceraInp, '点券', 0, 2000000000, 0);
    if (gold <= 0 && cera <= 0) throw new Error('金币 / 点券至少填一项');
    intervalInp.value = interval;
    winnersInp.value = winners;
    if (gold > 0) goldInp.value = gold;
    if (cera > 0) ceraInp.value = cera;
    await setEventState(69, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, { interval_minutes: interval, winners, gold, cera });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 71（s260）：COS装扮狂欢节 —— 活动期间累计在线 N 分钟，随机发 K 种 COS 消耗品（各自数量） -------- */
const EV71_SHORT_EFFECT = '活动期间，玩家累计在线 <b>X</b> 分钟，随机发放 COS 类的消耗品 <b>N</b> 种（从本服 PVF 的 17 种 [disguise] COS 消耗品中随机抽取不同种类，每角色本轮仅一次），数量分别为 <b>q1 / q2 / …</b> 个；<br>只在本轮活动生效期间（设了单独时间段则只在时段内）累计在线，达到设定分钟数的当秒活动仍生效才发放，时段结束仍未达到或提前关闭则不发放';

function evCosPartySyncKinds(box) {
  if (!box) return;
  const inp = box.querySelector('.ev-cos-kinds');
  const n = Math.max(0, Math.min(10, parseInt(String(inp ? inp.value : '0'), 10) || 0));
  box.querySelectorAll('.ev-cos-cw').forEach((el) => {
    const slot = Number(el.dataset.slot) || 0;
    el.classList.toggle('hidden', slot > n);
  });
}

function evCosPartyHtml(ev) {
  const c = ev.cos_party || {};
  const pool = Array.isArray(c.pool) ? c.pool : [];
  const kinds = Math.max(0, Math.min(10, Number(c.kinds) || 0));
  const counts = Array.isArray(c.counts) ? c.counts : [];
  const countFields = [];
  for (let i = 1; i <= 10; i++) {
    const v = Number(counts[i - 1]) > 0 ? String(Number(counts[i - 1])) : '';
    countFields.push(`<span class="ev-cos-cw${i > kinds ? ' hidden' : ''}" data-slot="${i}">
        <span class="ev-cos-lbl">第 ${i} 种</span>
        <input class="inp small ev-cos-count" data-id="71" data-slot="${i}" type="number" min="1" max="100"
               value="${esc(v)}" placeholder="数量" title="第 ${i} 种 COS 消耗品每次发放的数量（1~100 个）">
        <span class="ev-cos-lbl">个</span>
      </span>`);
  }
  const poolNames = pool.map((p) => p.name).join('、');
  return `<div class="ev-cos" data-id="71">
      <div class="ev-param-row">
        <span class="ev-cos-lbl">活动期间，玩家累计在线</span>
        <input class="inp small ev-cos-minutes" data-id="71" type="number" min="0" max="65535"
               value="${Number(c.online_minutes) > 0 ? Number(c.online_minutes) : ''}" placeholder="分钟" title="累计在线多少分钟后发奖（1~65535 分钟；活动开始前/时段外在线不计入）">
        <span class="ev-cos-lbl">分钟，随机发放 COS 类的消耗品</span>
        <input class="inp small ev-cos-kinds" data-id="71" type="number" min="0" max="10"
               value="${kinds > 0 ? kinds : ''}" placeholder="种数" title="随机发放几种不同的 COS 消耗品（1~10 种，从本服 17 种 COS 消耗品中随机抽）">
        <span class="ev-cos-lbl">种，数量分别为</span>
      </div>
      <div class="ev-cos-counts">${countFields.join('')}</div>
      <div class="ev-param-row">
        <button class="btn small primary ev-cos-apply" data-id="71">保存并启用</button>
        <button class="btn small ghost ev-cos-off" data-id="71">关闭活动</button>
        <span class="ev-hint">累计分钟必填（1~65535）；种数填 1~10（每角色本轮只发一次）；每种数量 1~100 逐个填；COS 消耗品从本服 PVF 的 ${pool.length} 种 [disguise] 中随机抽取（${esc(poolNames)}）；只在本轮活动生效期间累计在线，达到分钟数当秒活动仍生效才发</span>
      </div>
    </div>`;
}

async function applyCosPartyEvent71() {
  try {
    const box = $('#eventsTable .ev-cos[data-id="71"]');
    if (!box) throw new Error('找不到活动 71 配置面板');
    const minInp = box.querySelector('.ev-cos-minutes');
    const kindInp = box.querySelector('.ev-cos-kinds');
    const rawMin = String(minInp ? minInp.value || '' : '').trim();
    const minutes = rawMin === '' ? 0 : Number(rawMin);
    if (!Number.isInteger(minutes) || minutes < 1 || minutes > 65535)
      throw new Error('「累计在线分钟数」必填（1 ~ 65535 的整数）');
    const rawKinds = String(kindInp ? kindInp.value || '' : '').trim();
    const kinds = rawKinds === '' ? 0 : Number(rawKinds);
    if (!Number.isInteger(kinds) || kinds < 1 || kinds > 10)
      throw new Error('「随机发放种数」必填（1 ~ 10 的整数）');
    const counts = [];
    for (let i = 1; i <= kinds; i++) {
      const inp = box.querySelector(`.ev-cos-count[data-slot="${i}"]`);
      const raw = String(inp ? inp.value || '' : '').trim();
      const v = raw === '' ? 0 : Number(raw);
      if (!Number.isInteger(v) || v < 1 || v > 100)
        throw new Error(`第 ${i} 种数量必填（1 ~ 100 的整数）`);
      counts.push(v);
    }
    minInp.value = minutes;
    kindInp.value = kinds;
    await setEventState(71, true, 0, ...Array(16).fill(undefined), { online_minutes: minutes, kinds, counts });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 72（s260）：五罐朝贺 —— 每消耗 N 疲劳值发金/木/水/火/土袖珍罐各 K 个 -------- */
const EV72_SHORT_EFFECT = '活动期间，玩家每消耗 <b>X</b> 点疲劳值，赠送 <b>金罐、木罐、水罐、火罐、土罐</b> 的袖珍罐各 <b>N</b> 个（系统邮件，可重复触发）；<br>仅在本轮活动生效期间（设了单独时间段则只在时段内）实际消耗的疲劳值才累计，活动开始前 / 时段外 / 关闭后消耗的不计入，时段结束仍未满额部分不发放';

function evFivePotsHtml(ev) {
  const fp = ev.five_pots || {};
  const pots = Array.isArray(fp.pots) ? fp.pots : [];
  const potNames = pots.map((p) => p.name || (p.color + '的袖珍罐')).join('、') || '金罐、木罐、水罐、火罐、土罐的袖珍罐';
  return `<div class="ev-five" data-id="72">
      <div class="ev-param-row">
        <span class="ev-cos-lbl">玩家每消耗</span>
        <input class="inp small ev-five-fatigue" data-id="72" type="number" min="0" max="65535"
               value="${Number(fp.fatigue_per) > 0 ? Number(fp.fatigue_per) : ''}" placeholder="疲劳值" title="每累计消耗多少疲劳值发一轮（1~65535 点）">
        <span class="ev-cos-lbl">疲劳值，赠送 金罐、木罐、水罐、火罐、土罐 的袖珍罐各</span>
        <input class="inp small ev-five-count" data-id="72" type="number" min="0" max="1000"
               value="${Number(fp.pot_count) > 0 ? Number(fp.pot_count) : ''}" placeholder="数量" title="每种袖珍罐每轮发放数量（1~1000 个）">
        <span class="ev-cos-lbl">个</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-five-apply" data-id="72">保存并启用</button>
        <button class="btn small ghost ev-five-off" data-id="72">关闭活动</button>
        <span class="ev-hint">每消耗疲劳值（1~65535）与每种数量（1~1000）必填；五色袖珍罐：${esc(potNames)}；仅活动生效期间实际消耗的疲劳值累计，每满一轮发五罐各 N 个（系统邮件，可重复触发）</span>
      </div>
    </div>`;
}

async function applyFivePotsEvent72() {
  try {
    const box = $('#eventsTable .ev-five[data-id="72"]');
    if (!box) throw new Error('找不到活动 72 配置面板');
    const fatigueInp = box.querySelector('.ev-five-fatigue');
    const countInp = box.querySelector('.ev-five-count');
    const readInt = (inp, label, min, max, def) => {
      const raw = inp ? String(inp.value || '').trim() : '';
      if (raw === '') return def;
      const v = Number(raw);
      if (!Number.isInteger(v) || v < min || v > max) throw new Error(`${label}必须是 ${min} ~ ${max} 的整数（留空 = ${def}）`);
      return v;
    };
    const fatigue = readInt(fatigueInp, '「每消耗多少疲劳值」', 1, 65535, 0);
    if (fatigue <= 0) throw new Error('「每消耗多少疲劳值」必填（1 ~ 65535 的整数）');
    const potCount = readInt(countInp, '「每种袖珍罐数量」', 1, 1000, 0);
    if (potCount <= 0) throw new Error('「每种袖珍罐数量」必填（1 ~ 1000 的整数）');
    fatigueInp.value = fatigue;
    countInp.value = potCount;
    await setEventState(72, true, 0, ...Array(17).fill(undefined), { fatigue_per: fatigue, pot_count: potCount });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 73（s261）：勤劳的你 —— 累计完成指定类型任务 N 个发金币 + 点券 -------- */
const EV73_SHORT_EFFECT = '玩家累计完成 <b>X</b> 个指定类型任务（主线 / 支线 / 重复 / 成就 / 每日，可多选），赠 <b>金币 + 点券</b>（系统邮件发奖，每角色本轮一次）；<br>仅在本轮活动生效期间（设了单独时间段则只在时段内）实际完成选定类型的任务才累计，活动开始前 / 时段外完成的不计入，时段结束仍未达到不发放，GM 一键完成不计入';

function evDiligentHtml(ev) {
  const dl = ev.diligent || {};
  const types = Array.isArray(dl.task_types) && dl.task_types.length
    ? dl.task_types
    : [
        { bit: 1, name: '主线' }, { bit: 2, name: '支线' }, { bit: 4, name: '重复' },
        { bit: 8, name: '成就' }, { bit: 16, name: '每日' },
      ];
  const mask = Number(dl.task_mask) || 0;
  const bits = types.map((t) => `<label class="ev-dil-bit-lbl" title="累计完成任务时计入该类型">
        <input type="checkbox" class="ev-dil-bit" data-id="73" value="${Number(t.bit)}" ${(mask & Number(t.bit)) ? 'checked' : ''}>
        <span>${esc(t.name)}</span>
      </label>`).join('');
  return `<div class="ev-diligent" data-id="73">
      <div class="ev-param-row">
        <span class="ev-cos-lbl">玩家完成</span>
        <input class="inp small ev-dil-need" data-id="73" type="number" min="0" max="65535"
               value="${Number(dl.need_tasks) > 0 ? Number(dl.need_tasks) : ''}" placeholder="任务数" title="累计完成多少个符合条件的任务后发奖（1~65535 个）">
        <span class="ev-cos-lbl">个</span>
        <span class="ev-dil-bits">${bits}</span>
        <span class="ev-cos-lbl">任务，可获得</span>
        <input class="inp small ev-dil-gold" data-id="73" type="number" min="0" max="999999999"
               value="${Number(dl.gold) > 0 ? Number(dl.gold) : ''}" placeholder="0" title="达到任务数后发放的金币（0 或留空 = 不发金币；金币/点券至少一项 > 0）">
        <span class="ev-cos-lbl">金币</span>
        <input class="inp small ev-dil-cera" data-id="73" type="number" min="0" max="999999999"
               value="${Number(dl.cera) > 0 ? Number(dl.cera) : ''}" placeholder="0" title="达到任务数后发放的点券（0 或留空 = 不发点券；金币/点券至少一项 > 0）">
        <span class="ev-cos-lbl">点券</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-dil-apply" data-id="73">保存并启用</button>
        <button class="btn small ghost ev-dil-off" data-id="73">关闭活动</button>
        <span class="ev-hint">任务数必填（1~65535）；任务类型至少勾选 1 种（可多选）；金币 / 点券至少填一项（0 = 不发该项）；仅活动生效期间实际完成选定类型任务才累计，每角色本轮一次</span>
      </div>
    </div>`;
}

async function applyDiligentEvent73() {
  try {
    const box = $('#eventsTable .ev-diligent[data-id="73"]');
    if (!box) throw new Error('找不到活动 73 配置面板');
    const needInp = box.querySelector('.ev-dil-need');
    const goldInp = box.querySelector('.ev-dil-gold');
    const ceraInp = box.querySelector('.ev-dil-cera');
    const readInt = (inp, label, min, max, def) => {
      const raw = inp ? String(inp.value || '').trim() : '';
      if (raw === '') return def;
      const v = Number(raw);
      if (!Number.isInteger(v) || v < min || v > max) throw new Error(`${label}必须是 ${min} ~ ${max} 的整数（留空 = ${def}）`);
      return v;
    };
    const need = readInt(needInp, '「需完成任务数」', 1, 65535, 0);
    if (need <= 0) throw new Error('「需完成任务数」必填（1 ~ 65535 的整数）');
    let mask = 0;
    box.querySelectorAll('input.ev-dil-bit').forEach((el) => {
      if (el.checked) mask += Number(el.value) || 0;
    });
    if (mask <= 0) throw new Error('任务类型至少勾选 1 种（主线 / 支线 / 重复 / 成就 / 每日）');
    const gold = readInt(goldInp, '金币', 0, 999999999, 0);
    const cera = readInt(ceraInp, '点券', 0, 999999999, 0);
    if (gold <= 0 && cera <= 0) throw new Error('金币与点券至少填一项大于 0');
    needInp.value = need;
    if (gold > 0) goldInp.value = gold;
    if (cera > 0) ceraInp.value = cera;
    await setEventState(73, true, 0, ...Array(18).fill(undefined), { need_tasks: need, task_mask: mask, gold, cera });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 52（s264）：炽星魔盒的挑衅 —— 每消耗 N 个魔锤，获得 M 个炽星魔盒 -------- */
const EV52_SHORT_EFFECT = '玩家每消耗设定数量的 <b>魔锤</b>，将获得设定数量的 <b>炽星魔盒</b>：默认每消耗 <b>20 个魔锤 → 5 个炽星魔盒</b>（可在下方修改，系统邮件发放，可重复触发）；<br>仅在本轮活动生效期间（设了单独时间段则只在时段内）用魔锤开盒并成功扣除魔锤才累计，活动开始前 / 时段外 / 关闭后消耗的魔锤不计入；GM 每次保存/调整（含取消勾选）会刷新活动时间并重置本轮累计进度';

function evAmazingBoxHtml(ev) {
  const ab = ev.amazing_box || {};
  const configured = !!ab.configured;
  const hammer = configured ? Number(ab.hammer_per) || 1 : (Number(ab.hammer_per) > 0 ? Number(ab.hammer_per) : 20);
  const count = configured ? Number(ab.box_count) || 1 : (Number(ab.box_count) > 0 ? Number(ab.box_count) : 5);
  const hammerName = ab.hammer_item_name || '魔锤';
  const boxName = ab.box_item_name || '炽星魔盒';
  return `<div class="ev-amazing" data-id="52">
      <div class="ev-param-row">
        <span class="ev-cos-lbl">玩家每消耗</span>
        <input class="inp small ev-amz-hammer" data-id="52" type="number" min="1" max="65535" step="1"
               value="${hammer}" title="每消耗多少个魔锤（${esc(hammerName)}，物品 ${Number(ab.hammer_item_id) || 201}）触发一轮奖励（1~65535）">
        <span class="ev-cos-lbl">个${esc(hammerName)}，获得</span>
        <input class="inp small ev-amz-count" data-id="52" type="number" min="1" max="1000" step="1"
               value="${count}" title="每轮获得多少个${esc(boxName)}（物品 ${Number(ab.box_item_id) || 200}）（1~1000）">
        <span class="ev-cos-lbl">个${esc(boxName)}</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-amz-apply" data-id="52">保存并启用</button>
        <button class="btn small ghost ev-amz-off" data-id="52">关闭活动</button>
        <span class="ev-hint">默认 20 个魔锤 → 5 个炽星魔盒；魔锤开盒成功扣除才累计，系统邮件发放，可重复触发</span>
      </div>
    </div>`;
}

async function applyAmazingBoxEvent52() {
  try {
    const box = $('#eventsTable .ev-amazing[data-id="52"]');
    if (!box) throw new Error('找不到活动 52 配置面板');
    const rawHammer = String((box.querySelector('.ev-amz-hammer') || {}).value || '').trim();
    const rawCount = String((box.querySelector('.ev-amz-count') || {}).value || '').trim();
    if (rawHammer === '') throw new Error('「每消耗多少个魔锤」必填（1~65535）');
    if (rawCount === '') throw new Error('「获得多少个炽星魔盒」必填（1~1000）');
    const hammerPer = Number(rawHammer);
    if (!Number.isInteger(hammerPer) || hammerPer < 1 || hammerPer > 65535)
      throw new Error('「每消耗多少个魔锤」必须是 1~65535 的整数');
    const boxCount = Number(rawCount);
    if (!Number.isInteger(boxCount) || boxCount < 1 || boxCount > 1000)
      throw new Error('「获得多少个炽星魔盒」必须是 1~1000 的整数');
    await setEventState(52, true, 0, ...Array(22).fill(undefined), { hammer_per: hammerPer, box_count: boxCount });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 49（s263）：开始注重打扮 —— 每购买 2 件高级时装按 7 项手动概率随机送 1 张装扮兑换券 -------- */
const EV49_SHORT_EFFECT = '每购买 <b>2 件高级时装</b>，随机赠送 <b>1 张装扮兑换券</b>：普通装扮兑换券（7天 / 30天 / 无期限）、高级装扮兑换券（7天 / 30天 / 无期限）、稀有装扮兑换券；<br>7 项抽取概率在下方并排手动填写（每项 0~1，<b>合计必须为 1</b>，最多 3 位小数），系统邮件发放；仅在本轮活动生效期间（设了单独时间段则只在时段内）成功购买高级时装才累计（每满 2 件触发 1 次），活动开始前 / 时段外购买的不计入';
const EV49_RATE_LABELS = ['普通装扮兑换券(7天)', '普通装扮兑换券(30天)', '普通装扮兑换券(无期限)', '高级装扮兑换券(7天)', '高级装扮兑换券(30天)', '高级装扮兑换券(无期限)', '稀有装扮兑换券'];
const EV49_RATE_SHORT = ['普通7天', '普通30天', '普通无期限', '高级7天', '高级30天', '高级无期限', '稀有'];

function evDressUpHtml(ev) {
  const du = ev.dress_up || {};
  const rates = Array.isArray(du.rates) ? du.rates : [];
  const configured = !!du.configured;
  const cells = EV49_RATE_SHORT.map((lb, i) => {
    const v = configured ? Number(rates[i] || 0) : (Number(rates[i]) > 0 ? Number(rates[i]) : '');
    return `<span class="ev-rate-cell" title="${esc(EV49_RATE_LABELS[i])}">
        <span class="ev-rate-lbl">${esc(lb)}</span>
        <input class="inp small ev-dress-rate" data-id="49" data-idx="${i}" type="number" min="0" max="1" step="0.001"
               value="${v === '' ? '' : esc(String(v))}" placeholder="0" title="${esc(EV49_RATE_LABELS[i])} 抽取概率（0~1，最多 3 位小数，7 项合计必须为 1）">
      </span>`;
  }).join('');
  return `<div class="ev-dress" data-id="49">
      <div class="ev-rate-grid ev-rate-grid-7">${cells}</div>
      <div class="ev-param-row">
        <span class="ev-sum" data-kind="49">合计：0 / 1（已填 0/7）</span>
        <span class="ev-hint">7 项并排填写概率（0~1，最多 3 位小数），合计必须为 1；每购买 2 件高级时装箱随机送 1 张</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-dress-apply" data-id="49">保存并启用</button>
        <button class="btn small ghost ev-dress-off" data-id="49">关闭活动</button>
      </div>
    </div>`;
}

async function applyDressUpEvent49() {
  try {
    const box = $('#eventsTable .ev-dress[data-id="49"]');
    if (!box) throw new Error('找不到活动 49 配置面板');
    const rates = evCollectRates(box, 'ev-dress-rate', EV49_RATE_LABELS);
    await setEventState(49, true, 0, ...Array(21).fill(undefined), { rates });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 56（s263）：为了变强 —— 每获得 1 张神器卡片按 5 项手动概率随机发强化券 -------- */
const EV56_SHORT_EFFECT = '每获得 <b>1 张神器品质卡片</b>（怪物卡片，[rarity] 3，副本地面拾取入包），随机获得 <b>1 张强化券</b>（+5 / +7 / +8 / +10 / +12 装备强化券）；<br>5 项抽取概率在下方并排手动填写（每项 0~1，<b>合计必须为 1</b>，最多 3 位小数），系统邮件发放；<b>每名角色（按角色名统计）每周期最多触发次数</b>也手动填写；仅在本轮活动生效期间（设了单独时间段则只在时段内）实际拾取入包才触发，活动开始前 / 时段外获得的不计入；GM 每次保存/调整（含取消勾选）会刷新活动时间并重置本轮次数';
const EV56_RATE_LABELS = ['+5 装备强化券', '+7 装备强化券', '+8 装备强化券', '+10 装备强化券', '+12 装备强化券'];
const EV56_RATE_SHORT = ['+5', '+7', '+8', '+10', '+12'];

function evPowerCardsHtml(ev) {
  const pw = ev.power_cards || {};
  const rates = Array.isArray(pw.rates) ? pw.rates : [];
  const configured = !!pw.configured;
  const cells = EV56_RATE_SHORT.map((lb, i) => {
    const v = configured ? Number(rates[i] || 0) : (Number(rates[i]) > 0 ? Number(rates[i]) : '');
    return `<span class="ev-rate-cell" title="${esc(EV56_RATE_LABELS[i])}">
        <span class="ev-rate-lbl">${esc(lb)}</span>
        <input class="inp small ev-pw-rate" data-id="56" data-idx="${i}" type="number" min="0" max="1" step="0.001"
               value="${v === '' ? '' : esc(String(v))}" placeholder="0" title="${esc(EV56_RATE_LABELS[i])} 抽取概率（0~1，最多 3 位小数，5 项合计必须为 1）">
      </span>`;
  }).join('');
  const maxV = Number(pw.max_triggers) > 0 ? Number(pw.max_triggers) : '';
  return `<div class="ev-power" data-id="56">
      <div class="ev-rate-grid ev-rate-grid-5">${cells}</div>
      <div class="ev-param-row">
        <span class="ev-cos-lbl">每名角色（按角色名）每周期最多触发</span>
        <input class="inp small ev-pw-max" data-id="56" type="number" min="0" max="9999"
               value="${maxV === '' ? '' : maxV}" placeholder="次数" title="每名角色（按角色名统计）在一个活动周期内最多触发几次（1~9999）">
        <span class="ev-cos-lbl">次</span>
        <span class="ev-sum" data-kind="56">合计：0 / 1（已填 0/5）</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-pw-apply" data-id="56">保存并启用</button>
        <button class="btn small ghost ev-pw-off" data-id="56">关闭活动</button>
        <span class="ev-hint">5 项并排填写概率（0~1，最多 3 位小数），合计必须为 1；触发次数必填（1~9999）</span>
      </div>
    </div>`;
}

function evRateSumText(permille) {
  return (permille / 1000).toFixed(3).replace(/\.?0+$/, '') || '0';
}

function evCollectRates(box, cls, labels) {
  const inputs = Array.from(box.querySelectorAll(`input.${cls}`));
  if (inputs.length !== labels.length) throw new Error(`概率输入框数量不对（应为 ${labels.length} 个）`);
  const out = [];
  let sum = 0;
  for (let i = 0; i < inputs.length; i++) {
    const raw = String(inputs[i].value || '').trim();
    if (raw === '') throw new Error(`「${labels[i]}」概率必填（0~1，最多 3 位小数）`);
    const v = Number(raw);
    if (!Number.isFinite(v) || v < 0 || v > 1) throw new Error(`「${labels[i]}」概率必须在 0~1 之间`);
    const scaled = v * 1000;
    const permille = Math.round(scaled);
    if (Math.abs(scaled - permille) > 0.001) throw new Error(`「${labels[i]}」概率最多允许 3 位小数（如 0.285 / 0.001）`);
    out.push(permille / 1000);
    sum += permille;
  }
  if (sum !== 1000) throw new Error(`${labels.length} 项概率合计必须为 1（当前 ${evRateSumText(sum)}）`);
  return out;
}

function evUpdateRateSum(box, cls, sumSel) {
  const inputs = Array.from(box.querySelectorAll(`input.${cls}`));
  const el = box.querySelector(sumSel);
  if (!el) return;
  let sum = 0, filled = 0, bad = false;
  for (const inp of inputs) {
    const raw = String(inp.value || '').trim();
    if (raw === '') continue;
    const v = Number(raw);
    if (!Number.isFinite(v) || v < 0 || v > 1) { bad = true; continue; }
    const scaled = v * 1000, permille = Math.round(scaled);
    if (Math.abs(scaled - permille) > 0.001) { bad = true; continue; }
    sum += permille; filled++;
  }
  if (bad) {
    el.textContent = '概率须为 0~1（最多 3 位小数）';
    el.className = 'ev-sum bad';
    return;
  }
  el.textContent = `合计：${evRateSumText(sum)} / 1（已填 ${filled}/${inputs.length}）`;
  el.className = 'ev-sum ' + (filled === inputs.length && sum === 1000 ? 'ok' : (sum > 1000 ? 'bad' : ''));
}

async function applyPowerCardsEvent56() {
  try {
    const box = $('#eventsTable .ev-power[data-id="56"]');
    if (!box) throw new Error('找不到活动 56 配置面板');
    const rates = evCollectRates(box, 'ev-pw-rate', EV56_RATE_LABELS);
    const rawMax = String((box.querySelector('.ev-pw-max') || {}).value || '').trim();
    if (rawMax === '') throw new Error('「每名角色每周期最多触发次数」必填（1~9999）');
    const maxTriggers = Number(rawMax);
    if (!Number.isInteger(maxTriggers) || maxTriggers < 1 || maxTriggers > 9999)
      throw new Error('「每名角色每周期最多触发次数」必须是 1~9999 的整数');
    await setEventState(56, true, 0, ...Array(20).fill(undefined), { max_triggers: maxTriggers, rates });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 76（s262）：赛丽亚的呵护 —— 在赛丽亚房间累计在线 N 分钟发六色小晶块 -------- */
const EV76_SHORT_EFFECT = '在赛丽亚的房间（艾尔文防线）累计在线满 <b>X</b> 分钟，赠送 <b>黑、白、红、蓝、无、金</b> 色小晶块分别 <b>q1 / q2 / … / q6</b> 个（系统邮件发奖，每角色本轮一次）；<br>仅在本轮活动生效期间（设了单独时间段则只在时段内）且角色实际在赛丽亚房间的在线时间才计入，活动开始前 / 时段外 / 不在赛丽亚房间的时间均不计入，时段结束仍未达到不发放';

function evSeriaCareHtml(ev) {
  const sc = ev.seria_care || {};
  const counts = Array.isArray(sc.counts) ? sc.counts : [];
  const items = Array.isArray(sc.items) && sc.items.length
    ? sc.items
    : [
        { name: '黑色小晶块', item_id: 3033, count: 0 }, { name: '白色小晶块', item_id: 3034, count: 0 },
        { name: '红色小晶块', item_id: 3035, count: 0 }, { name: '蓝色小晶块', item_id: 3036, count: 0 },
        { name: '无色小晶块', item_id: 3037, count: 0 }, { name: '金色小晶块', item_id: 3262, count: 0 },
      ];
  const fields = items.map((it, idx) => {
    const v = Number(Array.isArray(sc.counts) ? counts[idx] : it.count) > 0 ? String(Number(counts[idx] ?? it.count)) : '';
    const label = String(it.name || '').replace(/小晶块$/, '');
    return `<span class="ev-seria-cw" data-slot="${idx + 1}">
        <span class="ev-cos-lbl">${esc(label)}</span>
        <input class="inp small ev-seria-count" data-id="76" data-slot="${idx + 1}" type="number" min="0" max="1000"
               value="${esc(v)}" placeholder="数量" title="${esc(it.name)}数量（1~1000 个；留空 = 未填，开启前必须 6 种都填写）">
        <span class="ev-cos-lbl">个</span>
      </span>`;
  }).join('');
  return `<div class="ev-seria" data-id="76">
      <div class="ev-param-row">
        <span class="ev-cos-lbl">在赛丽亚的房间（艾尔文防线）累计在线满</span>
        <input class="inp small ev-seria-minutes" data-id="76" type="number" min="0" max="65535"
               value="${Number(sc.minutes) > 0 ? Number(sc.minutes) : ''}" placeholder="分钟" title="在赛丽亚的房间累计在线多少分钟后发奖（1~65535 分钟；活动开始前/时段外/不在房间的在线不计入）">
        <span class="ev-cos-lbl">分钟，赠送</span>
      </div>
      <div class="ev-seria-counts">${fields}</div>
      <div class="ev-param-row">
        <button class="btn small primary ev-seria-apply" data-id="76">保存并启用</button>
        <button class="btn small ghost ev-seria-off" data-id="76">关闭活动</button>
        <span class="ev-hint">累计分钟必填（1~65535）；黑/白/红/蓝/无/金 色小晶块各自数量均必填（1~1000）；仅活动生效期间且角色在赛丽亚的房间（本服为艾尔文防线城镇）的在线时间累计，满分钟当秒活动仍生效才发（系统邮件，每角色本轮一次）</span>
      </div>
    </div>`;
}

async function applySeriaCareEvent76() {
  try {
    const box = $('#eventsTable .ev-seria[data-id="76"]');
    if (!box) throw new Error('找不到活动 76 配置面板');
    const minInp = box.querySelector('.ev-seria-minutes');
    const rawMin = String(minInp ? minInp.value || '' : '').trim();
    const minutes = rawMin === '' ? 0 : Number(rawMin);
    if (!Number.isInteger(minutes) || minutes < 1 || minutes > 65535)
      throw new Error('「累计在线分钟数」必填（1 ~ 65535 的整数）');
    const counts = [];
    const names = ['黑色小晶块', '白色小晶块', '红色小晶块', '蓝色小晶块', '无色小晶块', '金色小晶块'];
    for (let i = 1; i <= 6; i++) {
      const inp = box.querySelector(`.ev-seria-count[data-slot="${i}"]`);
      const raw = String(inp ? inp.value || '' : '').trim();
      const v = raw === '' ? 0 : Number(raw);
      if (!Number.isInteger(v) || v < 1 || v > 1000)
        throw new Error(`「${names[i - 1]}」数量必填（1 ~ 1000 的整数）`);
      counts.push(v);
    }
    minInp.value = minutes;
    await setEventState(76, true, 0, ...Array(19).fill(undefined), { minutes, counts });
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 30（s254）：升级成长有礼活动 —— 收集职业过滤与 9 项奖励，校验后保存并启用 -------- */
async function evResolveGrowthReward(nameInp, cntInp, label) {
  if (!nameInp || !cntInp) return null;
  const rawName = String(nameInp.value || '').trim();
  const rawCnt = String(cntInp.value || '').trim();
  if (!rawName) {
    if (rawCnt !== '' && Number(rawCnt) !== 0) throw new Error(`${label}：填了数量但没填物品名称`);
    return null;
  }
  let count = rawCnt === '' ? 0 : Number(rawCnt);
  if (!Number.isInteger(count) || count < 0) throw new Error(`${label}：数量必须是 0 或正整数（留空 = 0 = 不发放）`);
  if (count === 0) return null;   // 数量留空 / 0 → 按 0 参数处理：该奖励不发放
  let itemId = 0;
  const m = rawName.match(/#(\d+)\s*$/);
  if (m) itemId = Number(m[1]);
  const plainName = m ? rawName.slice(0, m.index).trim() : rawName;
  let item = null;
  if (itemId) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(String(itemId)) + '&size=50');
    item = (d.items || []).find((x) => Number(x.id) === itemId) || null;
  }
  if (!item && plainName) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(plainName) + '&size=50');
    const exact = (d.items || []).filter((x) => x.name === plainName);
    item = exact.find((x) => x.stackable) || exact[0] || null;
  }
  if (!item) throw new Error(`${label}：没找到物品「${rawName}」，请从物品名称下拉里点选（格式：名称 #ID）`);
  if (!item.stackable) {
    count = 1;
  } else {
    const maxCnt = Math.min(Number(item.stack_limit || 0), 65535);
    if (maxCnt > 0 && count > maxCnt) { count = maxCnt; toast(`「${item.name}」最多堆叠 ${maxCnt}，已自动改为 ${maxCnt}`, ''); }
  }
  nameInp.value = `${item.name} #${item.id}`;
  cntInp.value = count;
  return { item_id: item.id, count };
}

async function collectGrowthConfig() {
  const box = $('#eventsTable .ev-growth[data-id="30"]');
  if (!box) throw new Error('找不到活动 30 配置面板');
  const classInp = box.querySelector('.ev-growth-classes');
  const tokens = evGrowthSplitClasses(classInp ? classInp.value : '');
  if (tokens.length === 0) throw new Error('请先填写职业过滤（如 全职业 / 剑魂,阿修罗 / 剑圣）；填入有效职业灯亮后才会生效');
  const opts = Array.from(box.querySelectorAll('.ev-growth-class-list option')).map((o) => o.value);
  const known = new Set(opts.length ? opts : ['全职业']);
  const bad = tokens.filter((t) => !known.has(t));
  if (bad.length) throw new Error(`职业过滤里有未识别的职业：${bad.join('、')}（可填 全职业 / 鬼剑士 / 神枪手 / 圣职者 / 剑魂 / 阿修罗 / 剑圣 等，多个用逗号分隔）`);

  const milestones = [];
  for (let i = 1; i <= 6; i++) {
    const row = box.querySelector(`.ev-growth-msrow[data-slot="${i}"]`);
    if (!row) continue;
    const lvInp = row.querySelector('.ev-growth-ms-level');
    const rawLv = String(lvInp ? lvInp.value : '').trim();
    let level = rawLv === '' ? 0 : Number(rawLv);
    if (!Number.isInteger(level) || level < 0 || level > 60) throw new Error(`第 ${i} 组「升至 X 级」等级必须是 0 ~ 60 的整数（留空 = 0 = 不触发）`);
    const r = await evResolveGrowthReward(row.querySelector('.ev-growth-ms-item'), row.querySelector('.ev-growth-ms-count'), `第 ${i} 组升至等级奖励`);
    if (level === 0 && r) throw new Error(`第 ${i} 组：填了奖励但没填「升至 X 级」的等级（1 ~ 60）`);
    milestones.push({ slot: i, level, item_id: r ? r.item_id : 0, count: r ? r.count : 0 });
  }

  const recStepInp = box.querySelector('.ev-growth-rec-step');
  const rawStep = String(recStepInp ? recStepInp.value : '').trim();
  let step = rawStep === '' ? 0 : Number(rawStep);
  if (!Number.isInteger(step) || step < 0 || step > 60) throw new Error('「每升 X 级」的等级间隔必须是 0 ~ 60 的整数（留空 = 0 = 不触发）');
  const rec = await evResolveGrowthReward(box.querySelector('.ev-growth-rec-item'), box.querySelector('.ev-growth-rec-count'), '「每升 X 级」奖励');
  if (step === 0 && rec) throw new Error('填了「每升 X 级」奖励但没填等级间隔「每升多少级」，请填写每升 X 级的 X（1 ~ 60）');

  const job = await evResolveGrowthReward(box.querySelector('.ev-growth-job-item'), box.querySelector('.ev-growth-job-count'), '完成初次转职奖励');
  const awk = await evResolveGrowthReward(box.querySelector('.ev-growth-awk-item'), box.querySelector('.ev-growth-awk-count'), '完成一次觉醒奖励');

  return {
    classes: tokens,
    milestones,
    recurring_step: step,
    recurring_item_id: rec ? rec.item_id : 0,
    recurring_item_count: rec ? rec.count : 0,
    jobchange_item_id: job ? job.item_id : 0,
    jobchange_item_count: job ? job.count : 0,
    awaken_item_id: awk ? awk.item_id : 0,
    awaken_item_count: awk ? awk.count : 0,
  };
}

async function applyGrowthEvent30() {
  try {
    const growth = await collectGrowthConfig();
    await setEventState(30, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, growth);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 57（s255）：消费陷阱与拍卖行的保护费 —— 拍卖行押金/手续费 + 商城中售商品折扣或上涨（留空 = 系统默认） -------- */
/* -------- 活动 16（s256）：一个人怕孤单 —— 与不少于 N 名好友/公会成员累计组队通关指定地区副本 -------- */
const EV16_SHORT_EFFECT = '与不少于 <b>N</b> 名游戏好友（已添加好友）或公会成员累计组队通关 <b>指定地区</b>（全地区 / 天空之城、格兰之森…可填多个）副本 <b>X</b> 次 → 一次性赠送 <b>物品 ×Y</b>；每次符合条件的通关额外奖励 <b>金币（默认 0）+ 点券（默认 0）</b>。<br>可设单独时间段，只在时段内通关才计数；单人 / 队伍里不是自己好友或同公会成员的人数不足 N / 地区不符均不计数；每名玩家分别累计；有单独时间段时不受总开关影响';
function evPartyClearHtml(ev) {
  const pc = ev && ev.party_clear ? ev.party_clear : {};
  const regOpts = ['全地区'].concat(Array.isArray(pc.region_options) ? pc.region_options : []);
  const regList = [...new Set(regOpts)].map((r) => `<option value="${esc(r)}"></option>`).join('');
  const regionsVal = pc.all_regions ? '全地区' : String(pc.regions || '');
  const itemVal = Number(pc.reward_item_id) > 0 ? `${pc.reward_item_name || ('#' + pc.reward_item_id)} #${Number(pc.reward_item_id)}` : '';
  return `<div class="ev-party-clear" data-id="16">
      <datalist id="evPcRegionList">${regList}</datalist>
      <datalist id="evPcItemList"></datalist>
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">好友/公会成员不少于</span>
        <input class="inp small ev-pc-min" data-id="16" type="number" min="1" max="3" step="1"
               value="${Number(pc.min_companions) || 1}" title="队伍中除自己外，至少有几名是自己的游戏好友（任一方已添加）或同公会成员才算有效组队（1~3）">
        <span class="ev-prot-unit">名</span>
        <span class="ev-prot-sep"></span>
        <span class="ev-prot-lbl">累计通关</span>
        <input class="inp small ev-pc-target" data-id="16" type="number" min="1" max="9999" step="1"
               value="${Number(pc.target_clears) || 1}" title="累计组队通关指定地区副本次数目标（1~9999）；达到后一次性邮件赠送物品">
        <span class="ev-prot-unit">次</span>
      </div>
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">指定地区</span>
        <input class="inp ev-pc-regions" data-id="16" list="evPcRegionList" autocomplete="off"
               value="${esc(regionsVal)}" placeholder="全地区 或 天空之城、格兰之森（可填多个）"
               title="填「全地区」= 任意地区；或填 天空之城、格兰之森 等多个地区（用顿号/逗号分隔，可从下拉点选）">
      </div>
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">达成赠送物品</span>
        <input class="inp ev-pc-item" data-id="16" list="evPcItemList" autocomplete="off"
               value="${esc(itemVal)}" placeholder="物品名称（从下拉点选）" title="累计次数达成后通过系统邮件一次性赠送的物品；输入名称从下拉点选（格式：名称 #ID）">
        <input class="inp small ev-pc-count" data-id="16" type="number" min="1" max="65535" step="1"
               value="${Number(pc.reward_item_count) || 1}" title="赠送数量：可堆叠道具 1 ~ 叠加上限；装备等不可堆叠只能 1 件">
        <span class="ev-prot-unit">个</span>
      </div>
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">每次通关奖励</span>
        <input class="inp small ev-pc-gold" data-id="16" type="number" min="0" max="2000000000" step="1"
               value="${Number(pc.gold_per_clear) || 0}" title="每次符合条件的通关额外奖励金币（默认 0 = 不发金币）">
        <span class="ev-prot-unit">金币</span>
        <span class="ev-prot-sep"></span>
        <span class="ev-prot-lbl">点券</span>
        <input class="inp small ev-pc-cera" data-id="16" type="number" min="0" max="2000000000" step="1"
               value="${Number(pc.cera_per_clear) || 0}" title="每次符合条件的通关额外奖励点券（默认 0 = 不发点券）">
        <span class="ev-prot-unit">点券</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-pc-apply" data-id="16">保存并启用</button>
        <button class="btn small ghost ev-pc-off" data-id="16">关闭活动</button>
        <span class="ev-hint">每名玩家单独累计；队伍里自己的好友（任一方已添加）或同公会成员不足 N 名、单人、地区不符、不在活动时段内均不计数；累计达标后物品由系统邮件发放（每轮一次），每次通关金币/点券直接到账；<b>先点【保存并启用】，再设上方单独时间段；活动只在时段内生效</b></span>
      </div>
    </div>`;
}

let evPcItemDlTimer = 0;
function fillEvPcItemDatalist(kw) {
  const dl = $('#evPcItemList');
  if (!dl) return;
  clearTimeout(evPcItemDlTimer);
  evPcItemDlTimer = setTimeout(async () => {
    try {
      const d = await api('/api/catalog?q=' + encodeURIComponent(kw || '') + '&size=30');
      const items = d.items || [];
      dl.innerHTML = items.map((i) => `<option value="${esc(i.name)} #${i.id}">${esc(i.kind || '')} · ${i.stackable ? '可堆叠 ' + i.stack_limit : '不可堆叠（只能 1 件）'}</option>`).join('');
    } catch (e) { /* 目录查询失败时忽略：用户仍可手输「名称 #ID」 */ }
  }, 180);
}

async function collectPartyClearConfig() {
  const box = $('#eventsTable .ev-party-clear[data-id="16"]');
  if (!box) throw new Error('找不到活动 16 配置面板');
  const min = Number(String(box.querySelector('.ev-pc-min')?.value || '').trim());
  if (!Number.isInteger(min) || min < 1 || min > 3) throw new Error('好友/公会成员人数必须是 1 ~ 3 的整数（队伍最多 4 人，不含自己）');
  const target = Number(String(box.querySelector('.ev-pc-target')?.value || '').trim());
  if (!Number.isInteger(target) || target < 1 || target > 9999) throw new Error('累计通关次数必须是 1 ~ 9999 的整数');
  const regions = String(box.querySelector('.ev-pc-regions')?.value || '').trim();
  if (!regions) throw new Error('地区不能为空：请填「全地区」或「天空之城、格兰之森」等多个地区（用顿号/逗号分隔）');

  const rawItem = String(box.querySelector('.ev-pc-item')?.value || '').trim();
  if (!rawItem) throw new Error('请填写达成赠送物品并从物品下拉点选');
  let itemId = 0;
  const m = rawItem.match(/#(\d+)\s*$/);
  if (m) itemId = Number(m[1]);
  const plainName = m ? rawItem.slice(0, m.index).trim() : rawItem;
  let item = null;
  if (itemId) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(String(itemId)) + '&size=50');
    item = (d.items || []).find((x) => Number(x.id) === itemId) || null;
  }
  if (!item && plainName) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(plainName) + '&size=50');
    const exact = (d.items || []).filter((x) => x.name === plainName);
    item = exact.find((x) => x.stackable) || exact[0] || null;
  }
  if (!item) throw new Error(`没找到赠送物品「${rawItem}」，请从物品名称下拉里点选（格式：名称 #ID）`);
  let count = Number(String(box.querySelector('.ev-pc-count')?.value || '').trim());
  if (!Number.isInteger(count) || count < 1) throw new Error(`「${item.name}」数量必须是正整数`);
  if (!item.stackable) {
    count = 1;
  } else {
    const maxCnt = Math.min(Number(item.stack_limit || 0), 65535);
    if (maxCnt > 0 && count > maxCnt) throw new Error(`「${item.name}」最多堆叠 ${maxCnt}，请把数量改到 1 ~ ${maxCnt}`);
  }
  const itemInp = box.querySelector('.ev-pc-item');
  if (itemInp) itemInp.value = `${item.name} #${item.id}`;
  const cntInp = box.querySelector('.ev-pc-count');
  if (cntInp) cntInp.value = String(count);

  const gold = Number(String(box.querySelector('.ev-pc-gold')?.value || '0').trim() || '0');
  if (!Number.isInteger(gold) || gold < 0 || gold > 2000000000) throw new Error('每次通关奖励金币必须是 0 ~ 2,000,000,000 的整数（默认 0）');
  const cera = Number(String(box.querySelector('.ev-pc-cera')?.value || '0').trim() || '0');
  if (!Number.isInteger(cera) || cera < 0 || cera > 2000000000) throw new Error('每次通关奖励点券必须是 0 ~ 2,000,000,000 的整数（默认 0）');

  return {
    min_companions: min,
    regions,
    target_clears: target,
    reward_item_id: Number(item.id),
    reward_item_count: count,
    gold_per_clear: gold,
    cera_per_clear: cera,
  };
}

async function applyPartyClearEvent16() {
  try {
    const pc = await collectPartyClearConfig();
    await setEventState(16, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, pc);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 24（s257）：师徒情深与恩断义绝 —— 形成师徒奖励（徒弟 3 件装备 + 师父金币/点券）；解除师徒双方各付金币 -------- */
const EV24_SHORT_EFFECT = '形成师徒：徒弟获得 <b>3 件装备</b>（三个框都必填、<b>只能选装备</b>、不能留空）；师父获得设定 <b>金币 + 点券</b>。<br>解除师徒：活动生效期间（设了单独时间段则只在时段内）师徒<b>双方各自向系统支付设定金币</b>，任一方金币不足则无法解除；<b>时间段外发生的不奖励、不收费</b>；活动开始前已经是师徒的不补发奖励；同一轮同一对师徒只发一次';
function evMentorHtml(ev) {
  const mt = ev && ev.mentor ? ev.mentor : {};
  const itemVal = (i) => Number(mt['item' + i]) > 0 ? `${mt['item' + i + '_name'] || ('#' + mt['item' + i])} #${Number(mt['item' + i])}` : '';
  const row = (i, label) => `<div class="ev-prot-row">
        <span class="ev-prot-lbl">${label}</span>
        <input class="inp ev-mt-item" data-id="24" data-slot="${i}" list="evMentorItemList" autocomplete="off"
               value="${esc(itemVal(i))}" placeholder="只能选装备（必填，从下拉点选）" title="徒弟第 ${i} 件奖励装备：三个框都必须填，且只能从装备里选（不能选消耗品/材料/装扮等），不能留空">
      </div>`;
  return `<div class="ev-mentor" data-id="24">
      <datalist id="evMentorItemList"></datalist>
      ${row(1, '徒弟第 1 件装备')}
      ${row(2, '徒弟第 2 件装备')}
      ${row(3, '徒弟第 3 件装备')}
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">师父获得</span>
        <input class="inp small ev-mt-mgold" data-id="24" type="number" min="0" max="2000000000" step="1"
               value="${Number(mt.master_gold) || 0}" title="形成师徒时师父获得的金币（走系统邮件，默认 0）">
        <span class="ev-prot-unit">金币</span>
        <span class="ev-prot-sep"></span>
        <span class="ev-prot-lbl">点券</span>
        <input class="inp small ev-mt-mcera" data-id="24" type="number" min="0" max="2000000000" step="1"
               value="${Number(mt.master_cera) || 0}" title="形成师徒时师父获得的点券（走系统邮件，默认 0）">
        <span class="ev-prot-unit">点券</span>
      </div>
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">解除师徒双方各付</span>
        <input class="inp small ev-mt-dgold" data-id="24" type="number" min="0" max="2000000000" step="1"
               value="${Number(mt.dissolve_gold) || 0}" title="活动生效期间解除师徒关系：师父和徒弟各自向系统支付该金币；任一方不足则无法解除；填 0 = 不收费；时间段外解除不收费">
        <span class="ev-prot-unit">金币</span>
        <span class="ev-hint">（师父、徒弟各自支付；不足则无法解除；0 = 不收费）</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-mt-apply" data-id="24">保存并启用</button>
        <button class="btn small ghost ev-mt-off" data-id="24">关闭活动</button>
        <span class="ev-hint">徒弟 3 个框都必须选<b>装备</b>且不能为空；奖励由系统邮件发放（同一轮同一对师徒仅一次，解除后再结不重复发）；先点【保存并启用】，再设上方单独时间段；<b>只在活动生效期间发生的事才奖励/收费</b>，活动开始前已是师徒的不补发</span>
      </div>
    </div>`;
}

let evMentorItemDlTimer = 0;
function fillEvMentorItemDatalist(kw) {
  const dl = $('#evMentorItemList');
  if (!dl) return;
  clearTimeout(evMentorItemDlTimer);
  evMentorItemDlTimer = setTimeout(async () => {
    try {
      const d = await api('/api/catalog?q=' + encodeURIComponent(kw || '') + '&kind=' + encodeURIComponent('装备') + '&size=30');
      const items = d.items || [];
      dl.innerHTML = items.map((i) => `<option value="${esc(i.name)} #${i.id}">${esc(i.kind || '')} · ${esc(i.type || '')}</option>`).join('');
    } catch (e) { /* 目录查询失败时忽略：用户仍可手输「名称 #ID」 */ }
  }, 180);
}

async function resolveMentorEquipment(raw, slot) {
  const text = String(raw || '').trim();
  if (!text) throw new Error(`徒弟第 ${slot} 个装备框不能为空：必须从装备下拉里点选一件装备`);
  let itemId = 0;
  const m = text.match(/#(\d+)\s*$/);
  if (m) itemId = Number(m[1]);
  const plainName = m ? text.slice(0, m.index).trim() : text;
  let item = null;
  if (itemId) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(String(itemId)) + '&size=50');
    item = (d.items || []).find((x) => Number(x.id) === itemId) || null;
  }
  if (!item && plainName) {
    const d = await api('/api/catalog?q=' + encodeURIComponent(plainName) + '&kind=' + encodeURIComponent('装备') + '&size=50');
    const exact = (d.items || []).filter((x) => x.name === plainName);
    item = exact[0] || null;
  }
  if (!item) throw new Error(`徒弟第 ${slot} 个装备框没找到「${text}」，请从装备下拉里点选（格式：装备名称 #ID）`);
  if (item.kind !== '装备') throw new Error(`徒弟第 ${slot} 个框只能选装备：「${item.name}」是「${item.kind || '未知'}」，不能选`);
  return item;
}

async function collectMentorConfig() {
  const box = $('#eventsTable .ev-mentor[data-id="24"]');
  if (!box) throw new Error('找不到活动 24 配置面板');
  const inputs = [...box.querySelectorAll('.ev-mt-item')].sort((a, b) => Number(a.dataset.slot) - Number(b.dataset.slot));
  if (inputs.length !== 3) throw new Error('徒弟装备框数量异常（应为 3 个）');
  const ids = [];
  for (let i = 0; i < inputs.length; i++) {
    const slot = i + 1;
    const item = await resolveMentorEquipment(inputs[i].value, slot);
    inputs[i].value = `${item.name} #${item.id}`;
    ids.push(Number(item.id));
  }
  const readNum = (sel, label, def) => {
    const el = box.querySelector(sel);
    const raw = String(el ? el.value : '').trim();
    if (raw === '') return def;
    const n = Number(raw);
    if (!Number.isInteger(n) || n < 0 || n > 2000000000) throw new Error(`${label}必须是 0 ~ 2,000,000,000 的整数`);
    return n;
  };
  const masterGold = readNum('.ev-mt-mgold', '师父金币', 0);
  const masterCera = readNum('.ev-mt-mcera', '师父点券', 0);
  const dissolveGold = readNum('.ev-mt-dgold', '解除师徒双方各自支付金币', 0);
  return { item_ids: ids, master_gold: masterGold, master_cera: masterCera, dissolve_gold: dissolveGold };
}

async function applyMentorEvent24() {
  try {
    const mt = await collectMentorConfig();
    await setEventState(24, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, mt); // args: gift,channels,pot,quality,free,vault,god,online,growth,protection,partyClear,mentor
  } catch (e) {
    toast(e.message, 'err');
  }
}

const EV57_SHORT_EFFECT = '拍卖行：上架押金 <b>金币</b>、成交手续费 <b>%</b>；商城：在售商品 <b>X 折</b> 或 <b>上涨 X%</b>（二选一）。<br>所有框留空 = 系统默认值（押金 10,000 金币；手续费普通 5% / 有拍卖行优惠券 3%；商城原价）；押金填 0 = 免押金，手续费填 0 = 免手续费（0 按字面生效）；可设单独时间段，只在时段内生效';

function evProtectionHtml(ev) {
  const p = ev && ev.protection_fee ? ev.protection_fee : {};
  const depositVal = p.deposit_set ? String(Number(p.deposit_gold)) : '';
  const feeVal = p.fee_set ? String(Number(p.fee_percent)) : '';
  const mode = Number(p.mall_mode) || 0;
  const discVal = mode === 1 && Number(p.mall_discount_tenths) > 0 ? String(Number(p.mall_discount_tenths) / 10) : '';
  const incVal = mode === 2 && Number(p.mall_increase_percent) >= 0 ? String(Number(p.mall_increase_percent)) : '';
  return `<div class="ev-protection" data-id="57">
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">拍卖行上架押金</span>
        <input class="inp small ev-prot-deposit" data-id="57" type="number" min="0" max="2000000000" step="1"
               value="${depositVal}" placeholder="留空 = 系统 ${Number(p.system_deposit_gold) || 10000}" title="拍卖行每次上架的押金（金币）。留空 = 系统默认 10,000 金币；填 0 = 免押金（0 按字面生效，不是关闭）；每笔挂单按上架时押金记录；未成交/到期退还押金，撤单不返还押金，成交随货款返还">
        <span class="ev-prot-unit">金币</span>
        <span class="ev-prot-sep"></span>
        <span class="ev-prot-lbl">成交手续费</span>
        <input class="inp small ev-prot-fee" data-id="57" type="number" min="0" max="100" step="1"
               value="${feeVal}" placeholder="留空 = 默认 5%（券 3%）" title="拍卖行成交手续费 %。留空 = 系统默认：普通 5%、有拍卖行优惠券 3%；填 0 = 免手续费（0 按字面生效）；填 0~100 按该费率记录到每笔挂单结算">
        <span class="ev-prot-unit">%</span>
      </div>
      <div class="ev-prot-row">
        <span class="ev-prot-lbl">商城中售商品</span>
        <input class="inp small ev-prot-discount" data-id="57" type="number" min="0.1" max="10" step="0.1"
               value="${discVal}" placeholder="留空" title="折扣（X 折）：范围 1.0 ~ 10.0 折，如 8.5 = 原价 85%（8.5 折）。与右侧「上涨 %」二选一，留空且右侧也留空 = 系统原价">
        <span class="ev-prot-unit">折</span>
        <span class="ev-prot-or">或</span>
        <span class="ev-prot-lbl">上涨</span>
        <input class="inp small ev-prot-increase" data-id="57" type="number" min="0" max="1000" step="1"
               value="${incVal}" placeholder="留空" title="上涨百分比 %：范围 0 ~ 1000%，如 20 = 原价 +20%。与左侧「X 折」二选一，留空且左侧也留空 = 系统原价">
        <span class="ev-prot-unit">%</span>
      </div>
      <div class="ev-param-row">
        <button class="btn small primary ev-prot-apply" data-id="57">保存并启用</button>
        <button class="btn small ghost ev-prot-off" data-id="57">关闭活动</button>
        <span class="ev-hint">留空 = 系统默认；押金 0 = 免押金、手续费 0% = 免手续费；商城「折」与「上涨 %」只能填一个，都留空 = 原价。仅服务端实际扣费按活动价结算，客户端商品面板标价仍显示原价，购买后聊天栏提示实付金额。<b>先点【保存并启用】，再设上方单独时间段；活动只在时段内生效</b></span>
      </div>
    </div>`;
}

function evProtectionSummary(ev) {
  const p = ev && ev.protection_fee ? ev.protection_fee : {};
  const dep = p.deposit_set ? `${Number(p.deposit_gold).toLocaleString()} 金币` : `${Number(p.system_deposit_gold) || 10000} 金币（默认）`;
  const fee = p.fee_set ? `${Number(p.fee_percent)}%` : `默认 5% / 券 3%`;
  const mode = Number(p.mall_mode) || 0;
  const mall = mode === 1 ? `${Number(p.mall_discount_tenths) / 10} 折` : mode === 2 ? `上涨 ${Number(p.mall_increase_percent)}%` : '原价（默认）';
  return `<span class="muted">押金 ${esc(dep)} · 手续费 ${esc(fee)} · 商城 ${esc(mall)}${p.has_any_override ? '' : ' · 未设置（全默认）'}</span>`;
}

function collectProtectionFeeConfig() {
  const box = $('#eventsTable .ev-protection[data-id="57"]');
  if (!box) throw new Error('找不到活动 57 配置面板');
  const rawDep = String(box.querySelector('.ev-prot-deposit')?.value || '').trim();
  const rawFee = String(box.querySelector('.ev-prot-fee')?.value || '').trim();
  const rawDisc = String(box.querySelector('.ev-prot-discount')?.value || '').trim();
  const rawInc = String(box.querySelector('.ev-prot-increase')?.value || '').trim();

  let deposit = -1;
  if (rawDep !== '') {
    const n = Number(rawDep);
    if (!Number.isInteger(n) || n < 0 || n > 2000000000) throw new Error('拍卖行上架押金必须是 0 ~ 2,000,000,000 的整数金币（留空 = 系统默认 10,000 金币；填 0 = 免押金）');
    deposit = n;
  }
  let fee = -1;
  if (rawFee !== '') {
    const n = Number(rawFee);
    if (!Number.isInteger(n) || n < 0 || n > 100) throw new Error('拍卖行成交手续费必须是 0 ~ 100 的整数百分比（留空 = 系统默认 5% / 券 3%；填 0 = 免手续费）');
    fee = n;
  }
  if (rawDisc !== '' && rawInc !== '') throw new Error('商城在售商品「X 折」与「上涨 X%」只能二选一，请清空其中一个输入框');
  let mallMode = 0, discountTenths = 0, increasePercent = -1;
  if (rawDisc !== '') {
    const n = Number(rawDisc);
    const tenths = Math.round(n * 10);
    if (!Number.isFinite(n) || n <= 0 || n > 10 || Math.abs(tenths - n * 10) > 1e-6)
      throw new Error('商城折扣必须在 0.1 ~ 10.0 折之间（最多 1 位小数，如 8.5 折；留空且不填上涨 = 系统原价）');
    mallMode = 1;
    discountTenths = tenths;
  } else if (rawInc !== '') {
    const n = Number(rawInc);
    if (!Number.isInteger(n) || n < 0 || n > 1000) throw new Error('商城上涨百分比必须是 0 ~ 1000 的整数（留空且不填折扣 = 系统原价）');
    mallMode = 2;
    increasePercent = n;
  }
  return {
    deposit_gold: deposit,
    fee_percent: fee,
    mall_mode: mallMode,
    mall_discount_tenths: discountTenths,
    mall_increase_percent: increasePercent,
  };
}

async function applyProtectionEvent57() {
  try {
    const pf = collectProtectionFeeConfig();
    await setEventState(57, true, 0, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, undefined, pf);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 6（s196）：引导频道 —— 固定指定 1 个或多个频道（06 拍卖行频道 / 06,23,24），所设频道内通关经验 +参数% 都生效 -------- */
function evParseChannels(text) {
  const out = [];
  const push = (n) => { if (!out.includes(n)) out.push(n); };
  const parts = String(text || '').split(/[,，;；、\n\r]+/).map((s) => s.trim()).filter(Boolean);
  for (const part of parts) {
    // 「06 交易-拍卖行」这种从下拉里点选的格式：只取前面的频道编号
    const m = part.match(/^(\d{1,3})(?:\s*[^\d\s].*)?$/);
    if (m) { push(Number(m[1])); continue; }
    // 允许用空格分隔多个纯数字：如 "06 23 24"
    const nums = part.split(/\s+/).filter(Boolean);
    if (nums.every((x) => /^\d{1,3}$/.test(x))) { nums.forEach((x) => push(Number(x))); continue; }
    throw new Error(`频道写法不对：「${part}」——请填频道编号（如 06）或用逗号分隔（如 06,23,24）`);
  }
  return out;
}

async function applyGuideEvent6() {
  try {
    const pctInp = $('#eventsTable .ev-guide-pct[data-id="6"]');
    const chInp = $('#eventsTable .ev-guide-channels[data-id="6"]');
    const pct = pctInp && pctInp.value !== '' ? pctInp.value : undefined;
    const channels = chInp ? evParseChannels(chInp.value) : [];
    if (channels.length > 64) throw new Error('最多指定 64 个频道');
    const known = (state.events && state.events.channel_options) || [];
    if (known.length) {
      const bad = channels.filter((c) => !known.some((k) => Number(k.id) === c));
      if (bad.length) throw new Error(`频道 ${bad.map((c) => String(c).padStart(2, '0')).join('、')} 不存在，请从频道下拉里点选`);
    }
    await setEventState(6, true, pct, undefined, channels);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 12（s199）：土罐改版 —— GM 填写道具名称关键词（子串匹配：填「土罐的袖珍罐」= 所有名称含该字眼的罐都生效；
   填「土罐的袖珍罐 (首饰)」= 只对那一件生效），适用 袖珍罐 / 魔盒 / 随机盒 等一切有随机性开启的消耗品：
   每次开启额外多抽参数（1~999，s200 上限由 3 放宽）次（只扣 1 个道具），主奖励进背包、多抽出的奖励由 GM 邮件发送 -------- */
let evPotDlTimer = 0;
function fillEvPotDatalist(kw) {
  const dl = $('#evPotList');
  if (!dl) return;
  // 输入框里可能是「关键词1, 关键词2」：只拿最后一个分隔符后面的片段当搜索词
  const parts = String(kw || '').split(/[,，;；、\n\r]+/);
  const last = (parts[parts.length - 1] || '').trim();
  clearTimeout(evPotDlTimer);
  evPotDlTimer = setTimeout(async () => {
    try {
      const d = await api('/api/catalog?q=' + encodeURIComponent(last) + '&lottery=1&size=40');
      const items = d.items || [];
      dl.innerHTML = items.map((i) => `<option value="${esc(i.name)}">${esc(i.type_label || '')} · 可随机开启（点选后只对该道具生效；只填「土罐的袖珍罐」这类片段则全部匹配）</option>`).join('');
    } catch (e) { /* 目录查询失败时忽略：仍可手输关键词 */ }
  }, 180);
}

async function applyPotEvent12() {
  try {
    const rollsInp = $('#eventsTable .ev-param.ev-pot-rolls[data-id="12"]');
    const potInp = $('#eventsTable .ev-pot-items[data-id="12"]');
    const rolls = rollsInp && rollsInp.value !== '' ? rollsInp.value : undefined;
    if (rolls !== undefined) {
      const rv = Number(rolls);
      if (!Number.isInteger(rv) || rv < 1 || rv > 999) throw new Error('额外抽取次数需为 1 ~ 999 的整数（可填 99 / 199 等；多抽 1 次 = 开 1 个道具得 2 份奖励：主奖励进背包，多抽的 1 份走 GM 邮件）');
    }
    const keywords = String(potInp ? potInp.value : '').split(/[,，;；、\n\r]+/).map((s) => s.trim()).filter(Boolean);
    if (keywords.length > 16) throw new Error('关键词最多设置 16 个');
    // 交给服务端归一化（全角括号→半角）、按目录里可随机开启的消耗品校验关键词是否命中，并在返回消息里给出匹配件数
    await setEventState(12, true, rolls, undefined, undefined, keywords);
  } catch (e) {
    toast(e.message, 'err');
  }
}

/* -------- 活动 12（s208）：单独时间段开关 -------- */
async function postEventWindow(id, body) {
  try {
    const d = await api('/api/event-window', Object.assign({ id: Number(id) }, body || {}));
    toast(d.message || '已更新', 'ok');
  } catch (e) {
    toast('单独时间段操作失败: ' + e.message, 'err');
  }
  await loadEvents();
}

function applyPotWindow12(id) {
  const wid = Number(id) || 12;
  const s = $(`#eventsTable .ev-pot-win-start[data-id="${wid}"]`);
  const e = $(`#eventsTable .ev-pot-win-end[data-id="${wid}"]`);
  const sv = s ? s.value : '', evv = e ? e.value : '';
  if (!sv || !evv) { toast(`请先选择活动 ${wid} 单独时间段的开始时间和结束时间（年-月-日 时:分）`, 'err'); loadEvents(); return; }
  const st = Math.floor(new Date(sv).getTime() / 1000);
  const et = Math.floor(new Date(evv).getTime() / 1000);
  if (!Number.isFinite(st) || !Number.isFinite(et)) { toast('时间格式不正确', 'err'); loadEvents(); return; }
  if (et <= st) { toast('结束时间必须晚于开始时间', 'err'); loadEvents(); return; }
  postEventWindow(wid, { start_time: st, end_time: et });
}

/* -------- 活动 66（s209）：骑士源助力活动 —— 专属配置（开关 / 时段 / 8 骑士×2 据点频道） -------- */
async function postKnightDuel(body) {
  try {
    const d = await api('/api/knight-duel', body);
    toast(d.message || '已更新', 'ok');
  } catch (e) {
    toast('骑士源助力配置失败: ' + e.message, 'err');
  }
  await loadEvents();
}

/* 频道输入框文本 → 频道编号：允许 "06"、"06 交易-拍卖行"、"6"、或频道名片段（从 #evChannelList 下拉里匹配） */
function evChannelIdFromText(v) {
  const s = (v || '').trim();
  if (!s) return 0;
  const m = s.match(/^\d+/);
  if (m) return Number(m[0]);
  const opt = Array.from(document.querySelectorAll('#evChannelList option')).find((o) => (o.value || '').includes(s));
  const mm = opt ? (opt.value || '').match(/^\d+/) : null;
  return mm ? Number(mm[0]) : NaN;
}

function applyKnightDuel(fromToggle) {
  const row = document.querySelector('#eventsTable tr[data-id="66"]');
  if (!row) return;
  const revertToggle = () => {
    const ev66 = (state.events && state.events.events || []).find((x) => Number(x.id) === 66);
    const t = row.querySelector('input.ev-knight-toggle');
    if (t) t.checked = !!(ev66 && ev66.knight_duel && ev66.knight_duel.enabled);
    if (fromToggle) loadEvents();
  };
  const s = row.querySelector('.ev-knight-start'), e = row.querySelector('.ev-knight-end');
  const sv = s ? s.value : '', evv = e ? e.value : '';
  if (!sv || !evv) { toast('请先填写活动 66 的开始时间和结束时间（如 18:00 ~ 19:00）', 'err'); revertToggle(); return; }
  const st = Math.floor(new Date(sv).getTime() / 1000);
  const et = Math.floor(new Date(evv).getTime() / 1000);
  if (!Number.isFinite(st) || !Number.isFinite(et)) { toast('时间格式不正确', 'err'); revertToggle(); return; }
  if (et <= st) { toast('结束时间必须晚于开始时间', 'err'); revertToggle(); return; }
  if (et - st < 600 || et - st > 7200) { toast(`活动时长需在 10 分钟 ~ 2 小时之间（当前 ${Math.round((et - st) / 60)} 分钟）`, 'err'); revertToggle(); return; }
  const inputs = Array.from(row.querySelectorAll('input.ev-knight-ch'));
  if (inputs.length !== 16) { toast('据点频道输入框数量异常，请刷新页面', 'err'); revertToggle(); return; }
  const chs = [];
  const seen = {};
  for (let i = 0; i < inputs.length; i++) {
    const id = evChannelIdFromText(inputs[i].value);
    const label = `第 ${i + 1} 个输入框（${(i >> 1) + 1} 号骑士第 ${(i % 2) + 1} 个频道）`;
    if (!Number.isFinite(id) || id < 1 || id > 255) { toast(`${label}频道无效：「${inputs[i].value || ''}」——请填频道编号（如 06）或从下拉里点选`, 'err'); revertToggle(); inputs[i].focus(); return; }
    if (seen[id] !== undefined) { toast(`据点频道不能重复：频道 ${String(id).padStart(2, '0')} 同时填在${seen[id]}和${label}，8 位骑士 × 2 个据点频道必须两两不同`, 'err'); revertToggle(); inputs[i].focus(); return; }
    seen[id] = label;
    chs.push(id);
  }
  postKnightDuel({ enabled: true, start_time: st, end_time: et, channels: chs });
}

/* 活动 66 实时轮询（s209）：正在开窗 / 已停售 / 等待开奖时每 5 秒刷新一次排行与阶段；用户在活动表内输入时不打扰 */
let evKnightPollBusy = false;
async function evKnightPoll() {
  if (evKnightPollBusy) return;
  const view = document.querySelector('#view-events.active');
  if (!view) return;
  const d = state.events;
  const ev66 = d && Array.isArray(d.events) ? d.events.find((x) => Number(x.id) === 66) : null;
  const kd = ev66 && ev66.knight_duel;
  if (!kd || !['running', 'stopped', 'pending_draw'].includes(kd.phase)) return;
  const ae = document.activeElement;
  if (ae && ae.closest && ae.closest('#eventsTable')) return;
  evKnightPollBusy = true;
  try {
    const wrap = document.querySelector('#eventsTable')?.closest('.table-wrap');
    const scrollTop = wrap ? wrap.scrollTop : 0;
    const r = await api('/api/events');
    state.events = r;
    renderEvents();
    const wrap2 = document.querySelector('#eventsTable')?.closest('.table-wrap');
    if (wrap2) wrap2.scrollTop = scrollTop;
  } catch (_) { /* 轮询失败静默，下次再试 */ }
  finally { evKnightPollBusy = false; }
}

async function bulkEventState(enabled, scope) {
  const label = scope === 'server' ? '仅服务端生效活动' : scope === 'display' ? '仅客户端展示活动' : '全部活动';
  const verb = enabled ? '勾选' : '取消勾选';
  if (!confirm(`确认${verb}${label}？\n（只是备选勾选：总开关开启后才生效；写库前会自动整库备份）`)) return;
  try {
    const d = await api('/api/events-bulk', { enabled: !!enabled, scope });
    toast(d.message || '已更新', 'ok');
  } catch (e) {
    toast('批量操作失败: ' + e.message, 'err');
  }
  await loadEvents();
}

async function postEventMaster(body) {
  try {
    const d = await api('/api/events-master', body);
    toast(d.message || '已更新', 'ok');
  } catch (e) {
    toast('活动总开关操作失败: ' + e.message, 'err');
  }
  await loadEvents();
}

function bindEventEvents() {
  $('#btnEventsRefresh').onclick = loadEvents;
  $('#evMasterToggle').addEventListener('change', (ev) => {
    postEventMaster({ enabled: !!ev.target.checked });
  });
  $('#btnEvWinSave').onclick = () => {
    const s = $('#evWinStart').value, e = $('#evWinEnd').value;
    if (!s || !e) { toast('请先选择开始时间和结束时间（年-月-日 时:分）', 'err'); return; }
    const st = Math.floor(new Date(s).getTime() / 1000);
    const et = Math.floor(new Date(e).getTime() / 1000);
    if (!Number.isFinite(st) || !Number.isFinite(et)) { toast('时间格式不正确', 'err'); return; }
    if (et <= st) { toast('结束时间必须晚于开始时间', 'err'); return; }
    postEventMaster({ start_time: st, end_time: et });
  };
  $('#btnEvWinClear').onclick = () => {
    if (!confirm('确认清空时间段？\n（清空后不再按时间自动开关，保留当前总开关状态）')) return;
    postEventMaster({ clear_window: true });
  };
  $('#btnEvAllOn').onclick = () => bulkEventState(true, 'all');
  $('#btnEvServerOn').onclick = () => bulkEventState(true, 'server');
  $('#btnEvDisplayOn').onclick = () => bulkEventState(true, 'display');
  $('#btnEvAllOff').onclick = () => bulkEventState(false, 'all');
  $('#evSearch').addEventListener('input', () => renderEvents());
  $('#evFilter').addEventListener('change', () => renderEvents());
  $('#eventsTable').addEventListener('change', (ev) => {
    // s208：活动 12 单独时间段开关（勾上 = 应用所填时段；取消 = 清空时段、恢复跟随总开关）
    const winTgl = ev.target && ev.target.closest ? ev.target.closest('input.ev-pot-win-toggle') : null;
    if (winTgl) {
      const wid = Number(winTgl.dataset.id) || 12;
      if (!winTgl.checked) { postEventWindow(wid, { clear: true }); return; }
      applyPotWindow12(wid);
      return;
    }
    // s209：活动 66 骑士源助力开关（勾上 = 按本行时段 + 16 据点频道保存并启用；取消 = 关闭活动 66）
    const knightTgl = ev.target && ev.target.closest ? ev.target.closest('input.ev-knight-toggle') : null;
    if (knightTgl) {
      if (!knightTgl.checked) {
        if (confirm('确认关闭活动 66「骑士源助力活动」？\n（关闭后活动 66 不再生效、骑士币停售；已填时段与据点频道保留）')) postKnightDuel({ enabled: false });
        else loadEvents();
        return;
      }
      applyKnightDuel(true);
      return;
    }
    // s244：活动 58「105度的宝库」—— 全频道/指定频道互斥，全地下城/指定地区互斥
    const vaultAllCh = ev.target && ev.target.closest ? ev.target.closest('input.ev-vault-all-ch') : null;
    if (vaultAllCh) {
      const box = vaultAllCh.closest('.ev-vault');
      if (vaultAllCh.checked) {
        const chInp = box ? box.querySelector('input.ev-vault-channels') : null;
        if (chInp) chInp.value = '';
      }
      evVaultRefresh(box);
      return;
    }
    const vaultAllD = ev.target && ev.target.closest ? ev.target.closest('input.ev-vault-all-dung') : null;
    if (vaultAllD) {
      const box = vaultAllD.closest('.ev-vault');
      if (vaultAllD.checked && box) box.querySelectorAll('input.ev-vault-region').forEach((inp) => { inp.value = ''; });
      evVaultRefresh(box);
      return;
    }
    const cb = ev.target && ev.target.closest ? ev.target.closest('input.ev-toggle') : null;
    if (!cb) return;
    const id = cb.dataset.id;
    if (Number(id) === 67) {
      if (!cb.checked) { setEventState(67, false); return; }
      applyGodEvent67();
      return;
    }
    if (Number(id) === 29) {
      if (!cb.checked) { setEventState(29, false); return; }
      applyStubbornEvent29();
      return;
    }
    if (Number(id) === 43) {
      if (!cb.checked) { setEventState(43, false); return; }
      applyThiefEvent43();
      return;
    }
    // s259：活动 69「谁是幸运儿？」—— 勾选 = 按本行间隔 / 人数 / 金币 / 点券保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 69) {
      if (!cb.checked) { setEventState(69, false); return; }
      applyLuckyEvent69();
      return;
    }
    // s259：活动 70「来自阿拉德的先辈们」—— 勾选 = 按本行间隔 / APC 人偶清单保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 70) {
      if (!cb.checked) { setEventState(70, false); return; }
      applyApcDollEvent70();
      return;
    }
    // s260：活动 71「COS装扮狂欢节」—— 勾选 = 按本行配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 71) {
      if (!cb.checked) { setEventState(71, false); return; }
      applyCosPartyEvent71();
      return;
    }
    // s260：活动 72「五罐朝贺」—— 勾选 = 按本行配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 72) {
      if (!cb.checked) { setEventState(72, false); return; }
      applyFivePotsEvent72();
      return;
    }
    // s261：活动 73「勤劳的你」—— 勾选 = 按本行配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 73) {
      if (!cb.checked) { setEventState(73, false); return; }
      applyDiligentEvent73();
      return;
    }
    // s262：活动 76「赛丽亚的呵护」—— 勾选 = 按本行配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 76) {
      if (!cb.checked) { setEventState(76, false); return; }
      applySeriaCareEvent76();
      return;
    }
    // s263：活动 56「为了变强」/ 活动 49「开始注重打扮」/ s264 活动 52「炽星魔盒的挑衅」—— 勾选 = 按本行配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 56) {
      if (!cb.checked) { setEventState(56, false); return; }
      applyPowerCardsEvent56();
      return;
    }
    if (Number(id) === 49) {
      if (!cb.checked) { setEventState(49, false); return; }
      applyDressUpEvent49();
      return;
    }
    if (Number(id) === 52) {
      if (!cb.checked) { setEventState(52, false); return; }
      applyAmazingBoxEvent52();
      return;
    }
    if (Number(id) === 58) {
      if (!cb.checked) { setEventState(58, false); return; }
      applyVaultEvent58();
      return;
    }
    // s254：活动 30「升级成长有礼活动」—— 勾选 = 按本行职业过滤 + 成长奖励保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 30) {
      if (!cb.checked) { setEventState(30, false); return; }
      applyGrowthEvent30();
      return;
    }
    // s255：活动 57「消费陷阱与拍卖行的保护费」—— 勾选 = 按本行押金/手续费/商城配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 57) {
      if (!cb.checked) { setEventState(57, false); return; }
      applyProtectionEvent57();
      return;
    }
    // s256：活动 16「一个人怕孤单」—— 勾选 = 按本行配置保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 16) {
      if (!cb.checked) { setEventState(16, false); return; }
      applyPartyClearEvent16();
      return;
    }
    // s257：活动 24「师徒情深与恩断义绝」—— 勾选 = 按本行 3 件装备/师父金币点券/解约金币保存并启用；取消勾选 = 关闭活动（配置保留）
    if (Number(id) === 24) {
      if (!cb.checked) { setEventState(24, false); return; }
      applyMentorEvent24();
      return;
    }
    if (Number(id) === 5 && cb.checked) { applyGiftEvent5(); return; }
    if (Number(id) === 6 && cb.checked) { applyGuideEvent6(); return; }
    if (Number(id) === 12 && cb.checked) { applyPotEvent12(); return; }
    // s211：活动 64 副本夺宝 / 65 深渊赐福 —— 勾选 = 按本行六品质爆率保存并启用；取消勾选 = 只取消勾选（保留已存爆率）
    if (Number(id) === 64 || Number(id) === 65) {
      if (!cb.checked) { setEventState(id, false); return; }
      applyQualityRateEvent(Number(id));
      return;
    }
    // s229：活动 60 装备强化乐翻天 —— 勾选 = 按本行指针/方框的强化成功率保存并启用；取消勾选 = 只取消勾选（保留已设成功率）
    // s232：活动 59 天空套的合同旅途 —— 同款（按本行指针/方框的天空套合成率保存并启用）
    if (Number(id) === 60 || Number(id) === 59) {
      if (!cb.checked) { setEventState(id, false); return; }
      applyEnhRateEvent60(Number(id));
      return;
    }
    const inp = $(`.ev-param[data-id="${id}"]`);
    // 开启时把同一行输入框里的数值一起提交；留空则不传（服务端沿用原参数/默认值）
    setEventState(id, cb.checked, cb.checked && inp && inp.value !== '' ? inp.value : undefined);
  });
  $('#eventsTable').addEventListener('click', (ev) => {
    // s208：活动 12 单独时间段 —— 按时段启用 / 清空时段
    const potWinSave = ev.target && ev.target.closest ? ev.target.closest('button.ev-pot-win-save') : null;
    if (potWinSave) { applyPotWindow12(Number(potWinSave.dataset.id) || 12); return; }
    const potWinClear = ev.target && ev.target.closest ? ev.target.closest('button.ev-pot-win-clear') : null;
    if (potWinClear) {
      const wid = Number(potWinClear.dataset.id) || 12;
      const wEv = (state.events && state.events.events || []).find((x) => Number(x.id) === wid);
      const wName = wEv ? wEv.name : ('活动 ' + wid);
      if (confirm(`确认清空活动 ${wid}「${wName}」的单独时间段？\n（清空后恢复为跟随上方活动总开关）`)) postEventWindow(wid, { clear: true });
      return;
    }
    // s258：活动 29「层层阻力，寸步难行」—— 保存并启用 / 关闭活动
    const stubBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-stub-apply') : null;
    if (stubBtn) { applyStubbornEvent29(); return; }
    const stubOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-stub-off') : null;
    if (stubOff) {
      if (confirm('确认关闭活动 29「层层阻力，寸步难行」？\n（关闭后所有属性减益与手续费立即失效；已填数值保留，下次勾选沿用）')) setEventState(29, false);
      return;
    }
    // s258：活动 43「暗夜使者升级活动 / 越战越勇」—— 保存并启用 / 关闭活动
    const thiefBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-thief-apply') : null;
    if (thiefBtn) { applyThiefEvent43(); return; }
    const thiefOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-thief-off') : null;
    if (thiefOff) {
      if (confirm('确认关闭活动 43「暗夜使者升级活动 / 越战越勇」？\n（关闭后停止每升 N 级发奖；已填每升等级 / 金币 / 点券 / 品质保留，下次勾选沿用）')) setEventState(43, false);
      return;
    }
    // s259：活动 69「谁是幸运儿？」—— 保存并启用 / 关闭活动
    const luckyBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-lucky-apply') : null;
    if (luckyBtn) { applyLuckyEvent69(); return; }
    const luckyOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-lucky-off') : null;
    if (luckyOff) {
      if (confirm('确认关闭活动 69「谁是幸运儿？」？\n（关闭后到点不再抽取与结算；若关闭时刻早于下一个整点，该整点不结算、不补抽；已填配置保留，下次勾选按新的开启时间重新起算）')) setEventState(69, false);
      return;
    }
    // s259：活动 70「来自阿拉德的先辈们」—— 保存并启用 / 关闭活动
    const apcBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-apc-apply') : null;
    if (apcBtn) { applyApcDollEvent70(); return; }
    const apcOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-apc-off') : null;
    if (apcOff) {
      if (confirm('确认关闭活动 70「来自阿拉德的先辈们」？\n（关闭后到点不再发放；若关闭时刻早于下一个整点，该整点不结算、不补发；已填配置保留，下次勾选按新的开启时间重新起算）')) setEventState(70, false);
      return;
    }
    // s260：活动 71「COS装扮狂欢节」—— 保存并启用 / 关闭活动
    const cosBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-cos-apply') : null;
    if (cosBtn) { applyCosPartyEvent71(); return; }
    const cosOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-cos-off') : null;
    if (cosOff) {
      if (confirm('确认关闭活动 71「COS装扮狂欢节」？\n（关闭后停止累计在线与发奖；已填分钟/种数/数量保留，下次勾选沿用；重新保存会重置本轮累计进度）')) setEventState(71, false);
      return;
    }
    // s260：活动 72「五罐朝贺」—— 保存并启用 / 关闭活动
    const fiveBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-five-apply') : null;
    if (fiveBtn) { applyFivePotsEvent72(); return; }
    const fiveOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-five-off') : null;
    if (fiveOff) {
      if (confirm('确认关闭活动 72「五罐朝贺」？\n（关闭后停止累计消耗疲劳与发罐；已填每消耗疲劳值/数量保留，下次勾选沿用；重新保存会重置本轮累计进度）')) setEventState(72, false);
      return;
    }
    // s261：活动 73「勤劳的你」—— 保存并启用 / 关闭活动
    const dilBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-dil-apply') : null;
    if (dilBtn) { applyDiligentEvent73(); return; }
    const dilOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-dil-off') : null;
    if (dilOff) {
      if (confirm('确认关闭活动 73「勤劳的你」？\n（关闭后停止累计完成任务与发奖；已填任务数/类型/金币/点券保留，下次勾选沿用；重新保存会重置本轮累计进度）')) setEventState(73, false);
      return;
    }
    // s262：活动 76「赛丽亚的呵护」—— 保存并启用 / 关闭活动
    const seriaBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-seria-apply') : null;
    if (seriaBtn) { applySeriaCareEvent76(); return; }
    const seriaOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-seria-off') : null;
    if (seriaOff) {
      if (confirm('确认关闭活动 76「赛丽亚的呵护」？\n（关闭后停止累计房间在线与发六色小晶块；已填分钟/各数量保留，下次勾选沿用；重新保存会重置本轮累计进度）')) setEventState(76, false);
      return;
    }
    // s263：活动 56「为了变强」—— 保存并启用 / 关闭活动
    const pwBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-pw-apply') : null;
    if (pwBtn) { applyPowerCardsEvent56(); return; }
    const pwOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-pw-off') : null;
    if (pwOff) {
      if (confirm('确认关闭活动 56「为了变强」？\n（关闭后停止拾取神器卡片触发强化券；已填 5 项概率与触发次数保留，下次勾选沿用；重新保存会重置本轮触发次数）')) setEventState(56, false);
      return;
    }
    // s263：活动 49「开始注重打扮」—— 保存并启用 / 关闭活动
    const dressBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-dress-apply') : null;
    if (dressBtn) { applyDressUpEvent49(); return; }
    const dressOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-dress-off') : null;
    if (dressOff) {
      if (confirm('确认关闭活动 49「开始注重打扮」？\n（关闭后停止累计购买高级时装与送装扮兑换券；已填 7 项概率保留，下次勾选沿用；重新保存会重置本轮购买件数）')) setEventState(49, false);
      return;
    }
    // s264：活动 52「炽星魔盒的挑衅」—— 保存并启用 / 关闭活动
    const amzBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-amz-apply') : null;
    if (amzBtn) { applyAmazingBoxEvent52(); return; }
    const amzOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-amz-off') : null;
    if (amzOff) {
      if (confirm('确认关闭活动 52「炽星魔盒的挑衅」？\n（关闭后停止累计消耗魔锤与发炽星魔盒；已填消耗魔锤数/炽星魔盒数保留，下次勾选沿用；重新保存会重置本轮累计进度）')) setEventState(52, false);
      return;
    }
    // s254：活动 30「升级成长有礼活动」—— 保存并启用 / 关闭活动
    const growthBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-growth-apply') : null;
    if (growthBtn) { applyGrowthEvent30(); return; }
    const growthOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-growth-off') : null;
    if (growthOff) {
      if (confirm('确认关闭活动 30「升级成长有礼活动」？\n（关闭后停止核对与发奖；已填职业过滤与成长奖励保留，下次勾选沿用）')) setEventState(30, false);
      return;
    }
    // s255：活动 57「消费陷阱与拍卖行的保护费」—— 保存并启用 / 关闭活动
    const protBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-prot-apply') : null;
    if (protBtn) { applyProtectionEvent57(); return; }
    const protOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-prot-off') : null;
    if (protOff) {
      if (confirm('确认关闭活动 57「消费陷阱与拍卖行的保护费」？\n（关闭后拍卖行押金/手续费与商城调价立即恢复系统默认；已填配置保留，下次勾选沿用）')) setEventState(57, false);
      return;
    }
    // s256：活动 16「一个人怕孤单」—— 保存并启用 / 关闭活动
    const partyBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-pc-apply') : null;
    if (partyBtn) { applyPartyClearEvent16(); return; }
    const partyOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-pc-off') : null;
    if (partyOff) {
      if (confirm('确认关闭活动 16「一个人怕孤单」？\n（关闭后停止组队累计与发奖；已填配置保留，下次勾选沿用；重新保存会重置全服累计进度）')) setEventState(16, false);
      return;
    }
    // s257：活动 24「师徒情深与恩断义绝」—— 保存并启用 / 关闭活动
    const mentorBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-mt-apply') : null;
    if (mentorBtn) { applyMentorEvent24(); return; }
    const mentorOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-mt-off') : null;
    if (mentorOff) {
      if (confirm('确认关闭活动 24「师徒情深与恩断义绝」？\n（关闭后新形成师徒不再发奖，解除师徒也不再收金币；已填 3 件装备、师父金币/点券与解约金币保留，下次勾选沿用）')) setEventState(24, false);
      return;
    }
    // s209：活动 66 骑士源助力 —— 保存并启用 / 关闭活动
    const knightSave = ev.target && ev.target.closest ? ev.target.closest('button.ev-knight-save') : null;
    if (knightSave) { applyKnightDuel(false); return; }
    const knightOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-knight-off') : null;
    if (knightOff) {
      if (confirm('确认关闭活动 66「骑士源助力活动」？\n（关闭后活动 66 不再生效、骑士币停售；已填时段与据点频道保留）')) postKnightDuel({ enabled: false });
      return;
    }
    // s211：活动 64 副本夺宝 / 65 深渊赐福 —— 保存六品质爆率并启用
    const qrateBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-qrate-apply') : null;
    if (qrateBtn) { applyQualityRateEvent(Number(qrateBtn.dataset.id)); return; }
    // s229：活动 60 装备强化乐翻天 —— 保存强化成功率并启用（s232：活动 59 同款）
    const enhBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-enh-apply') : null;
    if (enhBtn) { applyEnhRateEvent60(enhBtn.dataset.id); return; }
    // s252：活动 67「天界的神力」—— 保存 14 项属性并启用 / 关闭活动
    const godBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-god-apply') : null;
    if (godBtn) { applyGodEvent67(); return; }
    const godOff = ev.target && ev.target.closest ? ev.target.closest('button.ev-god-off') : null;
    if (godOff) {
      if (confirm('确认关闭活动 67「天界的神力」？\n（关闭后 14 项属性赋能立即失效，并清空全服内辅管家「上帝模式」属性；已填 14 项数值与频道保留，下次勾选沿用）')) setEventState(67, false);
      return;
    }
    // s244：活动 58「105度的宝库」—— 保存并启用 / 概率 ±1
    const vaultBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-vault-apply') : null;
    if (vaultBtn) { applyVaultEvent58(); return; }
    const vaultStep = ev.target && ev.target.closest ? ev.target.closest('button.ev-vault-step') : null;
    if (vaultStep) { evVaultStepProb(vaultStep); return; }
    const giftBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-gift-apply') : null;
    if (giftBtn) { applyGiftEvent5(); return; }
    const guideBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-guide-apply') : null;
    if (guideBtn) { applyGuideEvent6(); return; }
    const potBtn = ev.target && ev.target.closest ? ev.target.closest('button.ev-pot-apply') : null;
    if (potBtn) { applyPotEvent12(); return; }
    const btn = ev.target && ev.target.closest ? ev.target.closest('button.ev-apply') : null;
    if (!btn) return;
    const id = btn.dataset.id;
    const inp = $(`.ev-param[data-id="${id}"]`);
    setEventState(id, true, inp && inp.value !== '' ? inp.value : undefined);
  });
  $('#eventsTable').addEventListener('keydown', (ev) => {
    if (ev.key !== 'Enter') return;
    const giftInp = ev.target && ev.target.closest ? ev.target.closest('.ev-gift-name, .ev-gift-count') : null;
    if (giftInp) {
      ev.preventDefault();
      applyGiftEvent5();
      return;
    }
    const guideInp = ev.target && ev.target.closest ? ev.target.closest('.ev-guide-pct, .ev-guide-channels') : null;
    if (guideInp) {
      ev.preventDefault();
      applyGuideEvent6();
      return;
    }
    const potWinInp = ev.target && ev.target.closest ? ev.target.closest('.ev-pot-win-start, .ev-pot-win-end') : null;
    if (potWinInp) {
      ev.preventDefault();
      applyPotWindow12(Number(potWinInp.dataset.id) || 12);
      return;
    }
    // s258：活动 29「层层阻力，寸步难行」—— 任意数值框按回车 = 保存并启用
    const stubInp = ev.target && ev.target.closest ? ev.target.closest('.ev-stubborn input.ev-stub-inp') : null;
    if (stubInp) {
      ev.preventDefault();
      applyStubbornEvent29();
      return;
    }
    // s258：活动 43「暗夜使者升级活动 / 越战越勇」—— 任意输入框按回车 = 保存并启用
    const thiefInp = ev.target && ev.target.closest ? ev.target.closest('.ev-thief input') : null;
    if (thiefInp) {
      ev.preventDefault();
      applyThiefEvent43();
      return;
    }
    // s259：活动 69「谁是幸运儿？」—— 任意输入框按回车 = 保存并启用
    const luckyInp = ev.target && ev.target.closest ? ev.target.closest('.ev-lucky input') : null;
    if (luckyInp) {
      ev.preventDefault();
      applyLuckyEvent69();
      return;
    }
    // s259：活动 70「来自阿拉德的先辈们」—— 任意输入框按回车 = 保存并启用
    const apcInp = ev.target && ev.target.closest ? ev.target.closest('.ev-apc input') : null;
    if (apcInp) {
      ev.preventDefault();
      applyApcDollEvent70();
      return;
    }
    // s260：活动 71「COS装扮狂欢节」—— 任意输入框按回车 = 保存并启用
    const cosInp = ev.target && ev.target.closest ? ev.target.closest('.ev-cos input') : null;
    if (cosInp) {
      ev.preventDefault();
      applyCosPartyEvent71();
      return;
    }
    // s260：活动 72「五罐朝贺」—— 任意输入框按回车 = 保存并启用
    const fiveInp = ev.target && ev.target.closest ? ev.target.closest('.ev-five input') : null;
    if (fiveInp) {
      ev.preventDefault();
      applyFivePotsEvent72();
      return;
    }
    // s261：活动 73「勤劳的你」—— 任意输入框按回车 = 保存并启用
    const dilInp = ev.target && ev.target.closest ? ev.target.closest('.ev-diligent input') : null;
    if (dilInp) {
      ev.preventDefault();
      applyDiligentEvent73();
      return;
    }
    // s262：活动 76「赛丽亚的呵护」—— 任意输入框按回车 = 保存并启用
    const seriaInp = ev.target && ev.target.closest ? ev.target.closest('.ev-seria input') : null;
    if (seriaInp) {
      ev.preventDefault();
      applySeriaCareEvent76();
      return;
    }
    // s263：活动 56「为了变强」/ 活动 49「开始注重打扮」—— 任意输入框按回车 = 保存并启用
    const pwInp = ev.target && ev.target.closest ? ev.target.closest('.ev-power input') : null;
    if (pwInp) {
      ev.preventDefault();
      applyPowerCardsEvent56();
      return;
    }
    const dressInp = ev.target && ev.target.closest ? ev.target.closest('.ev-dress input') : null;
    if (dressInp) {
      ev.preventDefault();
      applyDressUpEvent49();
      return;
    }
    // s264：活动 52「炽星魔盒的挑衅」—— 任意输入框按回车 = 保存并启用
    const amzInp = ev.target && ev.target.closest ? ev.target.closest('.ev-amazing input') : null;
    if (amzInp) {
      ev.preventDefault();
      applyAmazingBoxEvent52();
      return;
    }
    // s254：活动 30「升级成长有礼活动」—— 任意输入框按回车 = 保存并启用
    const growthInp = ev.target && ev.target.closest ? ev.target.closest('.ev-growth input') : null;
    if (growthInp) {
      ev.preventDefault();
      applyGrowthEvent30();
      return;
    }
    // s255：活动 57「消费陷阱与拍卖行的保护费」—— 任意输入框按回车 = 保存并启用
    const protInp = ev.target && ev.target.closest ? ev.target.closest('.ev-protection input') : null;
    if (protInp) {
      ev.preventDefault();
      applyProtectionEvent57();
      return;
    }
    // s256：活动 16「一个人怕孤单」—— 任意输入框按回车 = 保存并启用
    const partyInp = ev.target && ev.target.closest ? ev.target.closest('.ev-party-clear input') : null;
    if (partyInp) {
      ev.preventDefault();
      applyPartyClearEvent16();
      return;
    }
    // s257：活动 24「师徒情深与恩断义绝」—— 任意输入框按回车 = 保存并启用
    const mentorInp = ev.target && ev.target.closest ? ev.target.closest('.ev-mentor input') : null;
    if (mentorInp) {
      ev.preventDefault();
      applyMentorEvent24();
      return;
    }
    // s209：活动 66 骑士源助力 —— 时间 / 据点频道输入框按回车 = 保存并启用
    const knightInp = ev.target && ev.target.closest ? ev.target.closest('.ev-knight-start, .ev-knight-end, .ev-knight-ch') : null;
    if (knightInp) {
      ev.preventDefault();
      applyKnightDuel(false);
      return;
    }
    const potInp = ev.target && ev.target.closest ? ev.target.closest('.ev-pot-rolls, .ev-pot-items') : null;
    if (potInp) {
      ev.preventDefault();
      applyPotEvent12();
      return;
    }
    // s211：活动 64/65 六品质爆率输入框按回车 = 保存爆率并启用
    const qrateInp = ev.target && ev.target.closest ? ev.target.closest('.ev-qrate-inp') : null;
    if (qrateInp) {
      ev.preventDefault();
      applyQualityRateEvent(Number(qrateInp.dataset.id));
      return;
    }
    // s229：活动 60 装备强化乐翻天 —— 强化成功率方框按回车 = 保存并启用（s232：活动 59 同款）
    const enhInp = ev.target && ev.target.closest ? ev.target.closest('input.ev-enh-num') : null;
    if (enhInp) {
      ev.preventDefault();
      applyEnhRateEvent60(enhInp.dataset.id);
      return;
    }
    // s252：活动 67「天界的神力」—— 属性/频道输入框回车 = 保存属性并启用
    const godInp = ev.target && ev.target.closest ? ev.target.closest('.ev-god input') : null;
    if (godInp) {
      ev.preventDefault();
      applyGodEvent67();
      return;
    }
    // s244：活动 58「105度的宝库」—— 任意输入框回车 = 保存并启用
    const vaultInp = ev.target && ev.target.closest ? ev.target.closest('.ev-vault input') : null;
    if (vaultInp) {
      ev.preventDefault();
      applyVaultEvent58();
      return;
    }
    const inp = ev.target && ev.target.closest ? ev.target.closest('input.ev-param') : null;
    if (!inp) return;
    ev.preventDefault();
    const id = inp.dataset.id;
    const btn = $(`.ev-apply[data-id="${id}"]`);
    if (btn) btn.click(); else setEventState(id, true, inp.value !== '' ? inp.value : undefined);
  });
  $('#eventsTable').addEventListener('input', (ev) => {
    const giftName = ev.target && ev.target.closest ? ev.target.closest('input.ev-gift-name') : null;
    if (giftName) fillEvGiftDatalist(giftName.value || '');
    // s254：活动 30「升级成长有礼活动」—— 职业过滤实时刷新灯；奖励物品输入拉物品下拉
    const growthBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-growth') : null;
    if (growthBoxEl) {
      if (ev.target.classList.contains('ev-growth-classes')) evGrowthRefreshLamp(growthBoxEl);
      if (ev.target.closest && ev.target.closest('.ev-growth-ms-item, .ev-growth-rec-item, .ev-growth-job-item, .ev-growth-awk-item'))
        fillEvGiftDatalist(ev.target.value || '');
    }
    // s255：活动 57「消费陷阱与拍卖行的保护费」—— 折扣 / 上涨互斥：一侧输入时自动清空另一侧；押金/手续费留空提示
    const protBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-protection') : null;
    if (protBoxEl) {
      const t = ev.target;
      if (t.classList.contains('ev-prot-discount') && String(t.value || '').trim() !== '') {
        const inc = protBoxEl.querySelector('.ev-prot-increase');
        if (inc) inc.value = '';
      } else if (t.classList.contains('ev-prot-increase') && String(t.value || '').trim() !== '') {
        const disc = protBoxEl.querySelector('.ev-prot-discount');
        if (disc) disc.value = '';
      }
    }
    // s256：活动 16「一个人怕孤单」—— 赠送物品输入拉物品下拉
    const partyBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-party-clear') : null;
    if (partyBoxEl && ev.target.classList.contains('ev-pc-item')) fillEvPcItemDatalist(ev.target.value || '');
    // s257：活动 24「师徒情深与恩断义绝」—— 3 个装备输入框拉装备下拉（仅装备）
    const mentorBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-mentor') : null;
    if (mentorBoxEl && ev.target.classList.contains('ev-mt-item')) fillEvMentorItemDatalist(ev.target.value || '');
    // s260：活动 71「COS装扮狂欢节」—— 改「种数」时显示/隐藏对应数量框
    const cosBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-cos') : null;
    if (cosBoxEl && ev.target.classList.contains('ev-cos-kinds')) evCosPartySyncKinds(cosBoxEl);
    // s263：活动 49 / 56 —— 手动概率输入时实时汇总合计（= 1 显示绿色，否则红色）
    const dressBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-dress') : null;
    if (dressBoxEl && ev.target.classList.contains('ev-dress-rate')) evUpdateRateSum(dressBoxEl, 'ev-dress-rate', '.ev-sum');
    const powerBoxEl = ev.target && ev.target.closest ? ev.target.closest('.ev-power') : null;
    if (powerBoxEl && ev.target.classList.contains('ev-pw-rate')) evUpdateRateSum(powerBoxEl, 'ev-pw-rate', '.ev-sum');
    const potItems = ev.target && ev.target.closest ? ev.target.closest('input.ev-pot-items') : null;
    if (potItems) fillEvPotDatalist(potItems.value || '');
    // s244：活动 58「105度的宝库」—— 指针/方框联动、物品下拉、条件灯刷新
    const vaultBox = ev.target && ev.target.closest ? ev.target.closest('.ev-vault') : null;
    if (vaultBox) {
      const vt = ev.target;
      if (vt.type === 'checkbox') return;   // 勾选框由 change 事件处理（先在 input 里刷新会把刚勾上的全频道/全地下城又按互斥压灭）
      if (vt.classList.contains('ev-vault-prob-slider')) {
        evVaultSyncProb(vaultBox, vt.value);
        return;
      }
      if (vt.classList.contains('ev-vault-prob-num')) {
        const raw = String(vt.value || '').trim().replace(/[%％]/g, '');
        const st = vaultBox.querySelector('.ev-vault-prob-state');
        if (raw === '') { if (st) st.innerHTML = '<b style="color:#ff8a8a">需 0~100 的整数</b>'; return; }
        const n = Number(raw);
        if (!Number.isInteger(n) || n < 0 || n > 100) { if (st) st.innerHTML = '<b style="color:#ff8a8a">需 0~100 的整数</b>'; return; }
        const sl = vaultBox.querySelector('input.ev-vault-prob-slider');
        if (sl) sl.value = String(n);
        if (st) st.innerHTML = `当前：<b>${n}%</b>`;
        return;
      }
      if (vt.classList.contains('ev-vault-item')) fillEvVaultItemDatalist(vt.value || '');
      evVaultRefresh(vaultBox);
      return;
    }
    // s211：活动 64/65 六品质爆率 —— 输入时实时汇总合计（= 100% 显示绿色，否则红色）
    const qrateInput = ev.target && ev.target.closest ? ev.target.closest('input.ev-qrate-inp') : null;
    if (qrateInput) updateQrateSum(qrateInput.closest('.ev-qrate'));
    // s229：活动 60 装备强化乐翻天 —— 指针（滑块）↔ 方框（数值框）联动
    const enhSlider = ev.target && ev.target.closest ? ev.target.closest('input.ev-enh-slider') : null;
    if (enhSlider) { enh60FromSlider(enhSlider); return; }
    const enhNum = ev.target && ev.target.closest ? ev.target.closest('input.ev-enh-num') : null;
    if (enhNum) { enh60FromNum(enhNum); return; }
  });
}

/* ---------------- MOD 开关 ---------------- */
async function loadMods(force = false) {
  const box = $('#modList');
  if (!box) return;
  if (!state.mods || force) box.innerHTML = '<div class="empty">正在读取 MOD 开关…</div>';
  try {
    const d = await api('/api/mods');
    state.mods = d.mods || [];
    renderMods();
  } catch (e) {
    box.innerHTML = `<div class="error-box">读取 MOD 开关失败: ${esc(e.message)}</div>`;
  }
}
function renderMods() {
  const box = $('#modList');
  if (!box) return;
  const mods = state.mods || [];
  if (!mods.length) { box.innerHTML = '<div class="empty">没有可用的 MOD 开关</div>'; return; }
  box.innerHTML = mods.map((m) => {
    const when = m.updated_at ? ` · 更新时间 ${new Date(m.updated_at * 1000).toLocaleString('zh-CN')}` : '';
    return `
      <div class="mod-item ${m.enabled ? 'on' : ''}" data-mod-item="${esc(m.key)}">
        <div class="mod-main">
          <div class="mod-title">${esc(m.name)} <span class="badge ${m.enabled ? 'on' : 'off'}">${m.enabled ? '已开启' : '已关闭'}</span></div>
          <div class="mod-desc">${esc(m.description)}</div>
          <div class="mod-key">key: ${esc(m.key)}${esc(when)}</div>
        </div>
        <div class="mod-side">
          <label class="switch" title="${m.enabled ? '点击关闭' : '点击开启'}">
            <input type="checkbox" data-mod-key="${esc(m.key)}" ${m.enabled ? 'checked' : ''}>
            <span class="track"></span>
            <span class="state">${m.enabled ? '开' : '关'}</span>
          </label>
        </div>
      </div>`;
  }).join('');
}
async function toggleMod(key, enabled, input) {
  if (input) input.disabled = true;
  try {
    const d = await api('/api/mod-set', { key, enabled });
    toast(`MOD 开关已${d.enabled ? '开启' : '关闭'}（实时生效，无需重启）`, 'ok');
    await loadMods(true);
  } catch (e) {
    if (input) { input.checked = !enabled; input.disabled = false; }
    toast('切换 MOD 开关失败: ' + e.message, 'err');
  }
}

/* ---------------- 关于 ---------------- */
function renderAbout() {
  if (state.overview) fillAboutEnv(state.overview);
}

/* ---------------- 初始化与事件绑定 ---------------- */
function bindEvents() {
  $$('.nav-item').forEach((b) => { b.onclick = () => switchView(b.dataset.view); });
  $$('[data-goto]').forEach((b) => { b.onclick = () => switchView(b.dataset.goto); });

  $('#btnRefreshAll').onclick = async () => {
    try { await fetchOverview(); toast('状态已刷新', 'ok'); } catch (e) { toast(e.message, 'err'); }
    const active = $('.nav-item.active')?.dataset.view;
    if (active && active !== 'overview') switchView(active);
  };
  $('#btnBackup').onclick = async () => {
    try { const d = await api('/api/backup', {}); toast(d.message, 'ok'); await fetchOverview(); renderOverview(state.overview); }
    catch (e) { toast('备份失败: ' + e.message, 'err'); }
  };
  $('#btnShutdown').onclick = async () => {
    if (!confirm('确认向本目录的游戏服务端发送优雅停服信号？\n（只影响 Server\\runtime 对应的服务端；在线玩家会断开）')) return;
    try { const d = await api('/api/shutdown-request', {}); toast(d.message, 'ok'); }
    catch (e) { toast(e.message, 'err'); }
  };

  // 在线角色
  $('#btnRefreshOnline').onclick = loadOnline;
  $$('#onlinePanel [data-gm]').forEach((b) => { b.onclick = () => sendGm(b.dataset.gm); });
  $('#btnLevel').onclick = () => sendGm('//level ' + Number($('#inLevel').value));
  $('#btnCareer').onclick = () => sendGm(`//career ${Number($('#inCareer').value)} ${Number($('#inAwake').value)}`);
  $('#btnGold').onclick = () => sendGm('//gold ' + Number($('#inGold').value));
  $('#btnCera').onclick = () => sendGm('//cera ' + Number($('#inCera').value));
  $('#btnCoin').onclick = () => sendGm('//coin ' + Number($('#inCoin').value));
  $('#btnPvp').onclick = () => sendGm('//pvp ' + Number($('#inPvp').value));
  $('#btnItem').onclick = () => {
    const id = Number($('#inItemId').value), count = Number($('#inItemCount').value) || 1;
    if (!id) { toast('请输入物品 ID', 'err'); return; }
    sendGm(`//item ${id} ${count}`);
  };
  $('#btnQuest').onclick = () => {
    const id = Number($('#inQuestId').value);
    if (!id) { toast('请输入任务 ID', 'err'); return; }
    sendGm('//quest ' + id);
  };
  $('#btnCustomCmd').onclick = () => {
    const cmd = $('#inCustomCmd').value.trim();
    if (!cmd) return;
    sendGm(cmd);
    $('#inCustomCmd').value = '';
  };
  $('#inCustomCmd').addEventListener('keydown', (e) => { if (e.key === 'Enter') $('#btnCustomCmd').click(); });
  $('#btnToggleGm').onclick = async () => {
    const c = state.selectedOnline;
    if (!c) return;
    try {
      const d = await api('/api/set-gm', { account_id: c.account_id, character_id: c.character_id, enabled: !c.enabled });
      toast(d.message, 'ok');
      await loadOnline();
    } catch (e) { toast('切换失败: ' + e.message, 'err'); }
  };

  // 账号与角色
  $('#btnAccSearch').onclick = loadAccounts;
  $('#accSearch').addEventListener('keydown', (e) => { if (e.key === 'Enter') loadAccounts(); });
  $('#btnSaveAccount').onclick = saveAccountEdit;
  $('#btnSaveChar').onclick = saveCharEdit;
  $('#btnQuestAll').onclick = () => questClear('all', '一键完成所有任务');
  $('#btnQuestMain').onclick = () => questClear('epic', '一键完成主线任务');
  $('#btnQuestSub').onclick = () => questClear('common', '一键完成支线任务');
  $('#btnQuestDaily').onclick = () => questClear('daily', '一键完成每日任务');

  // MOD 开关
  $('#btnModsRefresh').onclick = () => loadMods(true);
  $('#modList').addEventListener('change', (ev) => {
    const inp = ev.target && ev.target.closest ? ev.target.closest('input[data-mod-key]') : null;
    if (inp) toggleMod(inp.dataset.modKey, inp.checked, inp);
  });

  // 发放物品
  $('#btnGrantSearch').onclick = searchGrant;
  $('#btnGrant').onclick = doGrant;
  $('#btnReloadGrantChars').onclick = loadGrantChars;

}

/* ---------------- 套装图鉴页事件与启动 ---------------- */
function bindCatalogEvents() {
  $('#btnStatsReload').onclick = async () => {
    state.catalogMeta = null;
    state.sets.loaded = false;
    state.sets.selected = '';
    state.sets.detail = null;
    try { await ensureCatalogMeta(); } catch (e) { toast('读取图鉴统计失败: ' + e.message, 'err'); }
    loadSets(true);
  };
  const doSearch = () => { state.sets.q = $('#setSearch').value.trim(); renderSets(); };
  $('#btnSetSearch').onclick = doSearch;
  $('#setSearch').addEventListener('keydown', (e) => { if (e.key === 'Enter') doSearch(); });
  $('#setTable').addEventListener('click', (ev) => {
    const tr = ev.target.closest ? ev.target.closest('tr[data-set]') : null;
    if (tr) selectSet(tr.dataset.set);
  });
}
async function boot() {
  bindEvents();
  bindCatalogEvents();
  bindEventEvents();
  try { await fetchOverview(); renderOverview(state.overview); }
  catch (e) { toast('无法读取总览: ' + e.message, 'err'); }
  renderCommands();
  renderAbout();
  const initial = (location.hash || '').replace(/^#/, '');
  const initialView = initial.split('/')[0];
  switchView(VIEW_META[initialView] ? initial : 'overview');
  setInterval(evKnightPoll, 5000); // s209：活动 66 进行中时每 5 秒刷新击杀排行 / 阶段
}
document.addEventListener('DOMContentLoaded', boot);
