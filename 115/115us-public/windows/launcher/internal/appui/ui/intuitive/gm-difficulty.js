/* 115us 副本难度：21 项怪物属性，规则互斥启用。 */
(function () {
  'use strict';
  const $ = id => document.getElementById('gmDr-' + id);
  const page = document.getElementById('gmDifficulty');

  const PAGE = 20;
  const CATS = {
    'leveling-candidate': '普通升级候选', raid: '团本', legion: '军团', advanced: '高级地下城',
    special: '特殊 / 机制保护', story: '剧情副本', unknown: '待识别', conflict: '证据冲突',
    'special-linked': '关联保护',
  };
  const CAT_ORDER = ['leveling-candidate', 'story', 'special', 'raid', 'legion', 'advanced', 'unknown', 'conflict', 'special-linked'];
  const STEP_NAMES = ['生效范围', '参数', '确认保存'];
  const COMBAT = [
    ['attack', '攻击倍率', '同时调整怪物物理、魔法攻击属性。'],
    ['attackSpeed', '攻击速度倍率', '调整原生攻击速度；不改变攻击欲望或技能冷却。'],
    ['moveSpeed', '移动速度倍率', '调整怪物原生移动速度。'],
    ['defense', '防御倍率', '同时调整物理、魔法防御属性；实际减伤按原生公式计算。'],
  ];
  const AI = [
    ['attackWait', '小怪攻击等待加速', '仅普通小怪，2倍将原等待减半，达到原生安全下限后不再缩短；不改变技能冷却。'],
    ['sight', '小怪索敌范围倍率', '仅普通小怪，扩大原生视野，不扩大攻击判定范围；BOSS使用下方独立设置，特殊怪物保持原版。'],
  ];
  const AI_EXTRA = [
    ['warlike', '小怪好战性倍率', '仅普通小怪，放大原生好战性数值；不等于每次攻击概率，仍受技能与AI条件限制。'],
    ['skillCooldown', '小怪技能冷却加速', '仅普通小怪，2倍将原技能冷却减半；零冷却保持，正值最低1，不绕过动作或特殊锁定。'],
  ];
  const BOSS_AI = [
    ['bossAttackWait', 'BOSS 攻击等待加速', '缩短领主原生攻击等待；思考间隔、动作和阶段等待仍按原生处理。'],
    ['bossSight', 'BOSS 索敌范围倍率', '调整领主原生视野，不扩大技能攻击区域；原视野很大时效果可能不明显。'],
    ['bossWarlike', 'BOSS 好战性倍率', '放大领主原生好战性；不等同攻击概率，不改变脚本随机条件。'],
    ['bossSkillCooldown', 'BOSS 技能冷却加速', '缩短领主常规技能冷却；特殊锁定、转阶段与演出时间保持原版。'],
  ];
  const HITSTUN = [
    ['hitRecovery', '小怪硬直恢复值倍率', '调整原生硬直恢复属性，不保证硬直时间按同比缩短。'],
    ['hitResistance', '小怪硬直抗性值倍率', '调整原生基础值，结果限制0～100；不是霸体或眩晕抗性，基值为0时乘倍仍为0。'],
    ['hitResistanceIncreaseTime', '小怪硬直抗性增长时间倍率', '调整抗性系统增长时间，2倍时间变长、0.5倍变短；原本关闭的系统保持关闭。'],
    ['hitResistanceDecreaseTime', '小怪硬直抗性衰减时间倍率', '调整抗性系统衰减时间，2倍时间变长、0.5倍变短；不清空当前累积状态。'],
    ['bossHitRecovery', 'BOSS 硬直恢复值倍率', '调整原生硬直恢复属性，不保证硬直时间按同比缩短。'],
    ['bossHitResistance', 'BOSS 硬直抗性值倍率', '调整原生基础值，结果限制0～100；不是霸体或眩晕抗性，基值为0时乘倍仍为0。'],
    ['bossHitResistanceIncreaseTime', 'BOSS 硬直抗性增长时间倍率', '调整抗性系统增长时间，2倍时间变长、0.5倍变短；原本关闭的系统保持关闭。'],
    ['bossHitResistanceDecreaseTime', 'BOSS 硬直抗性衰减时间倍率', '调整抗性系统衰减时间，2倍时间变长、0.5倍变短；不清空当前累积状态。'],
  ];
  const FACTORS = [...COMBAT, ...AI, ...AI_EXTRA, ...BOSS_AI, ...HITSTUN];

  // 因子 → 能力位由后端给出（FactorSpec.Capability 就是能力位的 json 字段名），
  // 前端不再手抄一张会漂移的映射表；这里只是把它缓存在 FACTOR_CAP 里。
  let factorCap = {}, factorFloor = {};
  // state 在 load() 完成前是 null，这里必须自己兜住：能力位读取在初始化早期就会被调用，
  // 直接读 state.caps 会抛 "Cannot read properties of null"，把整个加载流程打断。
  const caps = () => (state && state.caps && state.caps.capabilities) || {};
  const supported = key => !!caps()[factorCap[key]] || (key === 'moveSpeed' && !!caps().combatMultipliersSupported)
    || (['hitRecovery', 'bossHitRecovery'].includes(key) && !!caps().hitstunOptionsSupported);
  let usageSupported = false, bossSupported = false, extendedSupported = false;

  let catalog = null;      // {list:[{id,path,minLevel,category}], byId:Map, unknownLevel}
  let state = null;        // 规则集信封（schemaVersion/revision/catalogVersion/rules）
  let summary = null;      // 命中统计（byRule / byCategory）
  let draft = null, step = 1, draftDirty = false, showPicker = false, busy = false;
  let toastTimer = 0;
  let picker = { q: '', kind: '', level: '', page: 0 };
  let impact = { q: '', rule: '', page: 0, total: 0, matched: 0, all: 0 };

  /* ---------- 基础工具 ---------- */
  function toast(text, error) {
    const el = $('toast');
    el.textContent = text;
    el.className = 'gm-dr-toast show' + (error ? ' err' : '');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { el.className = 'gm-dr-toast'; }, error ? 6500 : 3600);
  }

  async function call(method, query = {}, body) {
    const values = {};
    for (const [key, value] of Object.entries(query)) {
      if (value !== '' && value !== undefined) values[key] = [String(value)];
    }
    const result = await window.__dfol.call('gm.call', { method, query: values, body });
    if (result && result.error) throw new Error(result.error);
    return result;
  }

  function guard(action) {
    if (busy) return Promise.resolve();
    busy = true;
    page.classList.add('gm-dr-busy');
    return Promise.resolve().then(action)
      .catch(error => toast(error.message, true))
      .finally(() => { busy = false; page.classList.remove('gm-dr-busy'); });
  }

  const pathOf = id => (catalog && catalog.byId.get(id) ? catalog.byId.get(id).path : '');
  const stemOf = path => { const file = (path || '').split('/').pop().replace(/\.dgn$/i, ''); return file || ''; };
  const nameOf = id => {
    const english = stemOf(pathOf(id)) || ('副本 ' + id);
    const d = catalog && catalog.byId.get(id);
    return d && d.nameZh ? english + '（' + d.nameZh + '）' : english;
  };
  const ruleById = id => state && state.rules.find(r => r.id === id);
  const catLabel = key => CATS[key] || key;
  const isSaved = () => !!draft && state.rules.some(r => r.id === draft.id);

  function node(tag, value, className) {
    const el = document.createElement(tag);
    if (value !== undefined) el.textContent = String(value);
    if (className) el.className = className;
    return el;
  }

  // 离线矢量图标：sprite 在 index.html 顶部，辅助函数在 icons.js（引用一律写全 '#i-名字'）。
  const icoHTML = window.dfoIco.html;

  /* ---------- 规则与命中 ---------- */
  function blankDraft() {
    const r = {
      id: crypto.randomUUID(), name: '', enabled: true, mode: 'levels', minLevel: 1, maxLevel: 114,
      dungeonIds: [], excludedIds: [], percent: 300, maxRows: 3, bossHpBar: 0, smallHpBar: 0,
      hpMode: 'pvf', rowsMode: 'pvf', reviveMode: 'pvf', reviveLimit: 3, potionMode: 'pvf', potionLimit: 5,
    };
    // 20 项默认一律 1.00 倍（= 保持原版）。硬直类的下限是 0.01 倍，但那只是**校验下限**，
    // 不是默认值 —— 拿下限当默认会让人误以为「把硬直压到原版的 1%」。
    for (const [key] of FACTORS) { r[key + 'Mode'] = 'pvf'; r[key + 'Percent'] = 100; }
    return r;
  }

  function scopeText(r) {
    if (r.mode === 'selected') return '只对指定的 ' + (r.dungeonIds || []).length + ' 个副本';
    if (r.mode === 'below110') return '入场等级 1～109（不含110）';
    return '入场等级 ' + r.minLevel + '～' + r.maxLevel;
  }

  // 与 110 一致：等级未知（minLevel===null）的副本不参与等级匹配。
  function hitsOf(rule) {
    if (!catalog) return [];
    return catalog.list.filter(d => {
      if (rule.excludedIds.indexOf(d.id) >= 0) return false;
      if (rule.mode === 'below110') return d.minLevel != null && d.minLevel < 110;
      if (rule.mode === 'levels') return d.minLevel != null && d.minLevel >= rule.minLevel && d.minLevel <= rule.maxLevel;
      return rule.dungeonIds.indexOf(d.id) >= 0;
    });
  }

  function catBreakdown(list) {
    const counts = new Map();
    for (const d of list) counts.set(d.category, (counts.get(d.category) || 0) + 1);
    return CAT_ORDER.filter(c => counts.has(c)).map(c => catLabel(c) + ' ' + counts.get(c)).join(' · ');
  }

  function withDraft() {
    const list = structuredClone(state.rules);
    const copy = structuredClone(draft);
    copy.name = (copy.name || '').trim() || '未命名规则';
    const i = list.findIndex(r => r.id === copy.id);
    if (i < 0) list.push(copy); else list[i] = copy;
    if (copy.enabled) list.forEach(r => { if (r.id !== copy.id) r.enabled = false; });
    return list;
  }

  const ruleCount = id => {
    const row = (summary && summary.byRule || []).find(x => x.ruleId === id);
    return row ? row.count : 0;
  };

  const hpText = r => (r.hpMode === 'pvf' ? '跟随 PVF' : (r.percent / 100) + ' 倍');
  const factorText = r => FACTORS.map(([key, label]) => label + ' ' +
    (r[key + 'Mode'] === 'custom' ? (r[key + 'Percent'] / 100) + ' 倍' : '跟随 PVF')).join(' · ');

  /* ---------- 步骤条 ---------- */
  function renderSteps() {
    const host = $('steps');
    host.replaceChildren();
    STEP_NAMES.forEach((name, i) => {
      const n = i + 1;
      const btn = node('button', undefined, 'gm-dr-step' + (step > n ? ' done' : ''));
      btn.type = 'button';
      btn.setAttribute('aria-current', String(step === n));
      btn.append(node('span', step > n ? '' : String(n), 'n'), node('span', name, 't'));
      if (step > n) btn.querySelector('.n').innerHTML = icoHTML('#i-check');
      btn.onclick = () => { if (n <= step) { step = n; renderSteps(); renderStep(); } };
      host.append(btn);
      if (i < STEP_NAMES.length - 1) host.append(node('span', undefined, 'gm-dr-sep'));
    });
  }

  function goto(n) { step = n; renderSteps(); renderStep(); }

  function renderStep() {
    const body = $('stepBody');
    body.replaceChildren();
    if (!draft) draft = blankDraft();
    if (step === 1) renderStep1(body);
    else if (step === 2) renderStep2(body);
    else renderStep3(body);
  }

  /* ---------- ① 生效范围 ---------- */
  function renderStep1(body) {
    const box = node('div', undefined, 'gm-dr-section');
    const h = node('h3', '这条规则作用于哪些副本？');
    box.append(h);

    const minInput = document.createElement('input');
    minInput.type = 'number'; minInput.min = '1'; minInput.max = '200';
    minInput.value = String(draft.mode === 'below110' ? 1 : draft.minLevel);
    const maxInput = document.createElement('input');
    maxInput.type = 'number'; maxInput.min = '1'; maxInput.max = '200';
    maxInput.value = String(draft.mode === 'below110' ? 109 : draft.maxLevel);
    const applyRange = () => {
      draft.minLevel = Number(minInput.value) || 1;
      draft.maxLevel = Number(maxInput.value) || 114;
      // 110 的语义：1～109 就是 below110，其它区间才是 levels —— 界面只有两个单选。
      draft.mode = (draft.minLevel === 1 && draft.maxLevel === 109) ? 'below110' : 'levels';
      syncChoices(); draftDirty = true; refreshEstimate();
    };
    minInput.oninput = applyRange;
    maxInput.oninput = applyRange;
    const range = node('span', undefined, 'gm-dr-inline');
    range.append(minInput, node('span', '至'), maxInput);

    const sel = node('span', undefined, 'gm-dr-inline');
    const selInfo = node('span', undefined, 'gm-dr-muted');
    const pickBtn = node('button', undefined, 'btn');
    pickBtn.type = 'button';
    pickBtn.onclick = () => { showPicker = !showPicker; renderStep(); };
    sel.append(selInfo, pickBtn);

    const choices = [];
    const mk = (mode, title, desc, extra) => {
      const label = node('label', undefined, 'gm-dr-choice');
      const radio = document.createElement('input');
      radio.type = 'radio'; radio.name = 'gmDr-mode'; radio.value = mode;
      radio.onchange = () => {
        if (mode === 'selected') { showPicker = true; draft.mode = 'selected'; }
        else {
          draft.mode = (minInput.value === '1' && maxInput.value === '109') ? 'below110' : 'levels';
          showPicker = false;
        }
        draftDirty = true; renderStep();
      };
      const ct = node('span', undefined, 'ct');
      ct.append(node('b', title), node('small', desc));
      label.append(radio, ct);
      if (extra) ct.append(extra);
      box.append(label);
      choices.push({ mode, radio, label });
    };
    mk('levels', '按入场等级范围', '副本自己的最低入场等级落在范围内即命中；与玩家等级无关。', range);
    mk('selected', '只对指定副本', '手工挑选要调整难度的副本，不限制选择数量。', sel);

    const syncChoices = () => {
      const current = draft.mode === 'selected' ? 'selected' : 'levels';
      for (const c of choices) {
        const on = c.mode === current;
        c.radio.checked = on;
        c.label.setAttribute('aria-checked', String(on));
      }
      minInput.disabled = draft.mode === 'selected';
      maxInput.disabled = draft.mode === 'selected';
      selInfo.textContent = (draft.dungeonIds || []).length
        ? '已指定 ' + (draft.dungeonIds || []).length + ' 个：' + draft.dungeonIds.slice(0, 6).map(nameOf).join('、') + ((draft.dungeonIds || []).length > 6 ? '…' : '')
        : '尚未指定副本';
      pickBtn.textContent = (draft.mode === 'selected' || showPicker)
        ? '收起选择面板' : ((draft.dungeonIds || []).length ? '修改指定副本…' : '选择副本…');
    };
    syncChoices();

    const estimate = node('div', undefined, 'gm-dr-estimate');
    estimate.id = 'gmDr-stepEstimate';
    box.append(estimate);
    const pickerHost = node('div');
    pickerHost.id = 'gmDr-pickerHost';
    box.append(pickerHost);
    body.append(box);
    if (draft.mode === 'selected' || showPicker) renderPicker(pickerHost);
    refreshEstimate();

    const actions = node('div', undefined, 'gm-dr-actions');
    const right = node('div', undefined, 'right');
    const next = node('button', '下一步：设置参数', 'btn btn-blue');
    next.type = 'button';
    next.onclick = () => {
      if (draft.mode === 'selected' && !(draft.dungeonIds || []).length) { toast('请先选择至少一个副本。', true); return; }
      if (draft.mode !== 'selected' && !(draft.minLevel >= 1 && draft.maxLevel <= 200 && draft.minLevel <= draft.maxLevel)) {
        toast('入场等级范围需在 1～200 且下限不大于上限。', true); return;
      }
      goto(2);
    };
    right.append(next);
    actions.append(node('span'), right);
    body.append(actions);
  }

  function refreshEstimate() {
    const el = $('stepEstimate');
    if (!el) return;
    if (draft.mode === 'selected' && !(draft.dungeonIds || []).length) {
      el.replaceChildren(node('span', '尚未选择副本，当前命中 '), node('b', '0'), node('span', ' 个。'));
      return;
    }
    const hits = hitsOf(draft);
    el.replaceChildren(node('span', '按当前范围预计命中 '), node('b', hits.length.toLocaleString()), node('span', ' 个副本。'));
    el.append(node('div', '统计以当前整合包副本目录的 ID 为单位，包含剧情、活动和特殊副本；不是地图选择界面数量。', 'cats'));
    if (hits.length) el.append(node('div', '分类分布：' + catBreakdown(hits), 'cats'));
    if (draft.mode !== 'selected' && catalog && catalog.unknownLevel > 0) {
      el.append(node('div', '等级未知的 ' + catalog.unknownLevel + ' 个副本不会参与等级匹配，需要改为「只对指定副本」单独加入。', 'cats'));
    }
  }

  function pickerRows() {
    const q = picker.q.trim().toLowerCase();
    const lv = picker.level ? Number(picker.level) : null;
    return catalog.list.filter(d => {
      if (picker.kind && d.category !== picker.kind) return false;
      if (lv != null && !(d.minLevel != null && d.minLevel <= lv)) return false;
      if (q && !(d.id + ' ' + d.path + ' ' + nameOf(d.id)).toLowerCase().includes(q)) return false;
      return true;
    });
  }

  function renderPicker(host) {
    const wrap = node('div', undefined, 'gm-dr-picker');
    const head = node('div', undefined, 'gm-dr-inline space');
    const close = node('button', '收起', 'btn');
    close.type = 'button';
    close.onclick = () => { showPicker = false; renderStep(); };
    head.append(node('strong', '选择副本'), close);
    wrap.append(head);

    const filters = node('div', undefined, 'gm-dr-filters');
    const mkField = (label, control) => {
      const l = node('label', undefined, 'gm-dr-field');
      l.append(node('span', label), control);
      return l;
    };
    const qi = document.createElement('input');
    qi.type = 'search'; qi.value = picker.q; qi.placeholder = '例如：幽暗密林、5、Act1';
    qi.oninput = () => { picker.q = qi.value; picker.page = 0; renderPickerRows(); };
    const ks = document.createElement('select');
    ks.append(new Option('全部分类', ''));
    for (const item of (catalog.categories || [])) {
      // 本版不产出的分类（conflict / special-linked）不进筛选项
      if (item.produced === false) continue;
      ks.append(new Option(item.label || item.key, item.key));
    }
    ks.value = picker.kind;
    ks.onchange = () => { picker.kind = ks.value; picker.page = 0; renderPickerRows(); };
    const li = document.createElement('input');
    li.type = 'number'; li.min = '1'; li.max = '200'; li.value = picker.level; li.placeholder = '不限';
    li.oninput = () => { picker.level = li.value; picker.page = 0; renderPickerRows(); };
    filters.append(mkField('搜索副本中文名、ID 或路径', qi), mkField('分类', ks), mkField('入场等级不超过', li));
    wrap.append(filters);

    const bar = node('div', undefined, 'gm-dr-inline space gap');
    const info = node('span', undefined, 'gm-dr-muted');
    info.id = 'gmDr-pickInfo';
    const tools = node('span', undefined, 'gm-dr-inline');
    const all = node('button', '全选当前筛选结果', 'btn');
    all.type = 'button';
    all.onclick = () => {
      for (const d of pickerRows()) if (draft.dungeonIds.indexOf(d.id) < 0) draft.dungeonIds.push(d.id);
      draftDirty = true; renderStep();
    };
    const clear = node('button', '清空已选', 'btn');
    clear.type = 'button';
    clear.onclick = () => { draft.dungeonIds = []; draftDirty = true; renderStep(); };
    const done = node('button', '完成选择', 'btn btn-blue');
    done.type = 'button';
    done.onclick = () => { showPicker = false; if ((draft.dungeonIds || []).length) draft.mode = 'selected'; renderStep(); };
    tools.append(all, clear, done);
    bar.append(info, tools);
    wrap.append(bar);

    const tablewrap = node('div', undefined, 'gm-dr-tablewrap');
    const table = node('table', undefined, 'gm-table');
    table.innerHTML = '<thead><tr><th style="width:38px"></th><th>副本</th><th style="width:92px">入场等级</th><th style="width:150px">分类</th><th style="width:70px"></th></tr></thead>';
    const tbody = document.createElement('tbody');
    tbody.id = 'gmDr-pickRows';
    table.append(tbody);
    tablewrap.append(table);
    wrap.append(tablewrap);

    const pager = node('div', undefined, 'gm-dr-pager');
    const count = node('span');
    count.id = 'gmDr-pickCount';
    const nav = node('span', undefined, 'gm-dr-nav');
    const prev = node('button', '上一页', 'btn');
    prev.type = 'button';
    prev.id = 'gmDr-pickPrev';
    prev.onclick = () => { picker.page--; renderPickerRows(); };
    const next = node('button', '下一页', 'btn');
    next.type = 'button';
    next.id = 'gmDr-pickNext';
    next.onclick = () => { picker.page++; renderPickerRows(); };
    nav.append(prev, next);
    pager.append(count, nav);
    wrap.append(pager);

    host.append(wrap);
    renderPickerRows();
  }

  function renderPickerRows() {
    const rows = $('pickRows');
    if (!rows) return;
    const list = pickerRows();
    const pages = Math.max(1, Math.ceil(list.length / PAGE));
    picker.page = Math.max(0, Math.min(picker.page, pages - 1));
    rows.replaceChildren();
    for (const d of list.slice(picker.page * PAGE, picker.page * PAGE + PAGE)) {
      const tr = node('tr');
      const td0 = node('td');
      const cb = document.createElement('input');
      cb.type = 'checkbox';
      cb.checked = draft.dungeonIds.indexOf(d.id) >= 0;
      cb.onchange = () => {
        if (cb.checked) draft.dungeonIds.push(d.id);
        else draft.dungeonIds = draft.dungeonIds.filter(x => x !== d.id);
        draftDirty = true;
        const info = $('pickInfo');
        if (info) info.textContent = '已选 ' + (draft.dungeonIds || []).length + ' 个副本 · 当前筛选 ' + pickerRows().length + ' 个';
        refreshEstimate();
      };
      td0.append(cb);

      const td1 = node('td', undefined, 'pathcell');
      td1.append(node('strong', nameOf(d.id)));
      td1.append(node('small', '副本 ' + d.id + ' · ' + d.path));

      const td2 = node('td', d.minLevel == null ? '未知' : d.minLevel + ' 级');
      const td3 = node('td');
      td3.append(node('span', catLabel(d.category), 'gm-dr-badge ' + d.category));
      const td4 = node('td');
      const detail = node('button', '详情', 'btn');
      detail.type = 'button';
      detail.onclick = () => openDetail(d.id);
      td4.append(detail);

      tr.append(td0, td1, td2, td3, td4);
      rows.append(tr);
    }
    const info = $('pickInfo');
    if (info) info.textContent = '已选 ' + (draft.dungeonIds || []).length + ' 个副本 · 当前筛选 ' + list.length + ' 个';
    const count = $('pickCount');
    if (count) count.textContent = '第 ' + (picker.page + 1) + ' / ' + pages + ' 页';
    const prev = $('pickPrev'), next = $('pickNext');
    if (prev) prev.disabled = picker.page === 0;
    if (next) next.disabled = picker.page >= pages - 1;
  }

  /* ---------- ② 参数 ---------- */
  function renderStep2(body) {
    const box = node('div', undefined, 'gm-dr-section');
    box.append(node('h3', isSaved() ? '正在编辑：' + draft.name : '参数'));

    const grid = node('div', undefined, 'gm-dr-two');
    const nameInput = document.createElement('input');
    nameInput.maxLength = 60; nameInput.value = draft.name; nameInput.placeholder = '例如：前期升级血量';
    nameInput.oninput = () => { draft.name = nameInput.value; draftDirty = true; };
    const nameField = node('label', undefined, 'gm-dr-field');
    nameField.append(node('span', '规则名称'), nameInput);
    const scopeInput = document.createElement('input');
    scopeInput.value = scopeText(draft); scopeInput.disabled = true;
    const scopeField = node('label', undefined, 'gm-dr-field');
    scopeField.append(node('span', '生效范围（上一步设置）'), scopeInput);
    grid.append(nameField, scopeField);
    box.append(grid);

    // 血量倍率 / 血条层数上限：界面按「倍」输入，存储仍是百分之一倍
    const pctInput = document.createElement('input');
    pctInput.type = 'number'; pctInput.min = '1'; pctInput.step = '0.01';
    pctInput.value = String(draft.percent / 100);
    pctInput.oninput = () => { draft.percent = Math.round((Number(pctInput.value) || 0) * 100); draftDirty = true; updateEstimate2(); };
    const pctField = node('label', undefined, 'gm-dr-field');
    pctField.append(node('span', '血量倍率'), pctInput);
    const modeControl = (label, input, key, fallback, capabilityKey) => {
      const select = document.createElement('select');
      select.append(new Option('跟随 PVF', 'pvf'), new Option('自定义', 'custom'));
      select.value = draft[key] || 'custom';
      // 不按能力位禁用控件：115 的策略是「补丁没装也允许先把规则写好」（与保存/警告策略一致），
      // 锁死控件会让这个流程根本没法用。缺少的能力只在下面用一行说明提示。
      // （110 之所以禁用，是因为它在能力位不全时直接拒绝保存。）
      const sync = () => { input.disabled = select.value === 'pvf'; input.hidden = input.disabled; };
      sync();
      select.onchange = () => {
        draft[key] = select.value;
        if (key === 'hpMode' && !(draft.percent >= 100)) draft.percent = 100;
        if (key === 'rowsMode' && !(draft.maxRows >= 1)) draft.maxRows = 1;
        input.value = key === 'hpMode' ? draft.percent / 100 : draft.maxRows;
        sync(); draftDirty = true;
      };
      label.insertBefore(select, input);
      label.append(node('small', fallback));
      if (capabilityKey && !caps()[capabilityKey]) {
        label.append(node('small', '客户端补丁未就绪：这一项暂时不会在游戏里生效（可以先写好规则，补丁到位后点「重新读取」）。'));
      }
    };
    modeControl(pctField, pctInput, 'hpMode', '按原生基础血量缩放，实际上限仍按游戏系数计算；切换保留受伤比例，整数血量会取整。', 'hpMultiplierSupported');
    const tabs = node('div', undefined, 'gm-dr-parametertabs');
    tabs.setAttribute('role', 'tablist');
    tabs.setAttribute('aria-label', '参数分类');
    box.append(tabs);
    const groups = [];
    const selectTab = index => {
      groups.forEach((g, i) => {
        g.section.hidden = i !== index;
        g.button.setAttribute('aria-selected', String(i === index));
        g.button.tabIndex = i === index ? 0 : -1;
      });
    };
    const group = (title, description) => {
      const section = node('section', undefined, 'gm-dr-parametergroup');
      const index = groups.length;
      section.id = 'gmDr-parameter-panel-' + index;
      section.setAttribute('role', 'tabpanel');
      const button = node('button', title);
      button.type = 'button';
      button.id = 'gmDr-parameter-tab-' + index;
      button.setAttribute('role', 'tab');
      button.setAttribute('aria-controls', section.id);
      button.onclick = () => selectTab(index);
      button.onkeydown = event => {
        let next;
        if (event.key === 'ArrowRight') next = (index + 1) % groups.length;
        else if (event.key === 'ArrowLeft') next = (index + groups.length - 1) % groups.length;
        else if (event.key === 'Home') next = 0;
        else if (event.key === 'End') next = groups.length - 1;
        else return;
        event.preventDefault();
        selectTab(next);
        groups[next].button.focus();
      };
      tabs.append(button);
      groups.push({ section, button });
      section.append(node('h4', title), node('p', description, 'gm-dr-muted'));
      const fields = node('div', undefined, 'gm-dr-two');
      section.append(fields);
      box.append(section);
      return fields;
    };

    const common = group('共用参数', '以下参数同时作用于小怪和 BOSS。');
    common.append(pctField);

    const addFactors = (target, factors) => {
      for (const [key, title, help] of factors) {
        if (draft[key + 'Mode'] === undefined) draft[key + 'Mode'] = 'pvf';
        if (draft[key + 'Percent'] === undefined) draft[key + 'Percent'] = 100;
        const label = node('label', undefined, 'gm-dr-field');
        label.append(node('span', title));
        const mode = document.createElement('select');
        mode.append(new Option('跟随 PVF', 'pvf'), new Option('自定义', 'custom'));
        mode.value = draft[key + 'Mode'];
        mode.setAttribute('aria-label', title + '模式');
        const input = document.createElement('input');
        input.type = 'number';
        input.min = String((factorFloor[key] ?? 1) / 100);
        input.step = '0.01';
        input.value = String(draft[key + 'Percent'] / 100);
        input.setAttribute('aria-label', title);
        // 只有「跟随 PVF」时才隐藏数值框 —— 与 110 一致；不因能力位禁用（见上面 modeControl 的说明）。
        const sync = () => { input.disabled = mode.value === 'pvf'; input.hidden = input.disabled; };
        sync();
        mode.onchange = () => { draft[key + 'Mode'] = mode.value; draftDirty = true; sync(); };
        input.oninput = () => { draft[key + 'Percent'] = Math.round(Number(input.value) * 100); draftDirty = true; };
        const tail = key === 'attackWait' || key === 'skillCooldown' || key === 'bossAttackWait' || key === 'bossSkillCooldown'
          ? ' 1=原版，1.5=原时间÷1.5。' : ' 1=原版，1.5=原值×1.5。';
        const helpText = help + tail + (supported(key) ? ''
          : '（客户端补丁未就绪：这一项暂时不会在游戏里生效，可以先写好规则）');
        label.append(mode, input, node('small', helpText));
        target.append(label);
      }
    };
    addFactors(common, COMBAT);

    const subgroup = (target, title) => target.append(node('h5', title, 'gm-dr-subheading'));
    const smallGroup = group('小怪', '普通小怪的独立设置；BOSS 不受本区参数影响。');
    subgroup(smallGroup, '攻击行为');
    addFactors(smallGroup, [...AI, ...AI_EXTRA]);
    subgroup(smallGroup, '受击与硬直');
    addFactors(smallGroup, HITSTUN.filter(([key]) => !key.startsWith('boss')));
    const bossGroup = group('BOSS', 'BOSS 的独立设置；特殊机制仍遵循各参数说明。');
    subgroup(bossGroup, '攻击行为');
    addFactors(bossGroup, BOSS_AI);
    subgroup(bossGroup, '受击与硬直');
    addFactors(bossGroup, HITSTUN.filter(([key]) => key.startsWith('boss')));
    selectTab(0);

    const det = node('details', undefined, 'gm-dr-excluded');
    det.append(node('summary', '例外副本（本条规则不适用）'));
    const chooseExcluded = node('button', '选择例外副本（已选 ' + (draft.excludedIds || []).length + ' 个）', 'btn');
    chooseExcluded.type = 'button';
    chooseExcluded.onclick = () => openExcludedPicker();
    det.append(chooseExcluded);
    det.append(node('p', draft.excludedIds.map(id => nameOf(id) + '（' + id + '）').join('、') || '未设置例外副本', 'gm-dr-muted'));
    det.append(node('small', '排除只影响这一条规则，排在后面的规则仍可能命中它们。'));
    box.append(det);

    const est = node('div', undefined, 'gm-dr-estimate');
    est.id = 'gmDr-stepEstimate2';
    box.append(est);
    body.append(box);
    updateEstimate2();

    const actions = node('div', undefined, 'gm-dr-actions');
    const back = node('button', '上一步', 'btn');
    back.type = 'button';
    back.onclick = () => goto(1);
    const right = node('div', undefined, 'right');
    const next = node('button', '下一步：确认保存', 'btn btn-blue');
    next.type = 'button';
    next.onclick = () => {
      if (!draft.name.trim()) { toast('请填写规则名称。', true); return; }
      try { validateValues(); } catch (error) { toast(error.message, true); return; }
      goto(3);
    };
    right.append(next);
    actions.append(back, right);
    body.append(actions);
  }

  function updateEstimate2() {
    const el = $('stepEstimate2');
    if (!el) return;
    const hits = hitsOf(draft);
    el.replaceChildren(node('span', '这条规则覆盖 '), node('b', hits.length.toLocaleString()), node('span', ' 个副本。'));
    if (hits.length) el.append(node('div', catBreakdown(hits), 'cats'));
  }

  function validateValues() {
    if (!Number.isInteger(draft.percent) || draft.percent < 100 || draft.percent > 2147483647) {
      throw new Error('倍率至少1，最多两位小数；超出客户端数值范围（21474836.47倍）。');
    }
    for (const [key, label] of FACTORS) {
      const n = draft[key + 'Percent'] === undefined ? 100 : draft[key + 'Percent'];
      if (!Number.isInteger(n) || n < (factorFloor[key] ?? 1) || n > 2147483647) {
        throw new Error(label + '至少' + String((factorFloor[key] ?? 1) / 100) + '，最多两位小数，且不能超出客户端数值范围。');
      }
    }
    if (!Number.isInteger(draft.maxRows) || draft.maxRows < 1 || draft.maxRows > 2147483647) {
      throw new Error('层数需为正整数；超出客户端数值范围（2147483647层）。');
    }
  }

  function openExcludedPicker() {
    const selected = new Set(draft.excludedIds);
    let page = 0;
    const dialog = document.createElement('dialog');
    dialog.className = 'gm-dr-subdialog';
    const host = document.getElementById('gmDifficulty');
    host.append(dialog);
    dialog.append(node('h3', '选择例外副本'));
    const search = document.createElement('input');
    search.type = 'search';
    search.placeholder = '搜索副本名称、ID 或路径';
    search.setAttribute('aria-label', '搜索例外副本');
    const info = node('p', undefined, 'gm-dr-muted');
    const list = node('div', undefined, 'gm-dr-tablewrap');
    const nav = node('div', undefined, 'gm-dr-actions');
    const prev = node('button', '上一页', 'btn');
    const next = node('button', '下一页', 'btn');
    const clear = node('button', '清空已选', 'btn');
    const cancel = node('button', '取消', 'btn');
    const done = node('button', '确定选择', 'btn btn-blue');
    [prev, next, clear, cancel, done].forEach(b => { b.type = 'button'; });
    const render = () => {
      const q = search.value.trim().toLowerCase();
      const rows = catalog.list.filter(d => (nameOf(d.id) + ' ' + d.id + ' ' + d.path).toLowerCase().includes(q));
      const pages = Math.max(1, Math.ceil(rows.length / PAGE));
      page = Math.max(0, Math.min(page, pages - 1));
      info.textContent = '已选 ' + selected.size + ' 个 · 筛选 ' + rows.length + ' 个 · 第 ' + (page + 1) + ' / ' + pages + ' 页';
      list.replaceChildren();
      for (const d of rows.slice(page * PAGE, (page + 1) * PAGE)) {
        const label = node('label', undefined, 'gm-dr-choice');
        const cb = document.createElement('input');
        cb.type = 'checkbox';
        cb.checked = selected.has(d.id);
        cb.onchange = () => { if (cb.checked) selected.add(d.id); else selected.delete(d.id); render(); };
        label.append(cb, node('span', nameOf(d.id) + ' · ID ' + d.id + ' · ' + (d.minLevel == null ? '等级未知' : d.minLevel + '级')));
        list.append(label);
      }
      prev.disabled = page === 0;
      next.disabled = page >= pages - 1;
    };
    search.oninput = () => { page = 0; render(); };
    prev.onclick = () => { page--; render(); };
    next.onclick = () => { page++; render(); };
    clear.onclick = () => { selected.clear(); render(); };
    cancel.onclick = () => dialog.close();
    done.onclick = () => { draft.excludedIds = [...selected]; draftDirty = true; dialog.close(); renderStep(); };
    dialog.addEventListener('close', () => dialog.remove());
    nav.append(prev, next, clear, cancel, done);
    dialog.append(search, info, list, nav);
    render();
    dialog.showModal();
    search.focus();
  }

  /* ---------- ③ 确认保存 ---------- */
  function renderStep3(body) {
    const hits = hitsOf(draft);
    const box = node('div', undefined, 'gm-dr-section');
    box.append(node('h3', '确认'));
    const facts = node('div', undefined, 'gm-dr-facts');
    const fact = (k, v) => {
      const b = node('div');
      b.append(node('small', k), node('strong', v));
      facts.append(b);
    };
    fact('规则名称', draft.name || '（未命名）');
    fact('生效范围', scopeText(draft));
    fact('血量倍率', hpText(draft));
    for (const [key, label] of FACTORS) fact(label, draft[key + 'Mode'] === 'custom' ? (draft[key + 'Percent'] / 100) + ' 倍' : '跟随 PVF');
    fact('例外副本', (draft.excludedIds || []).length ? (draft.excludedIds || []).length + ' 个' : '无');
    box.append(facts);

    const est = node('div', undefined, 'gm-dr-estimate');
    est.replaceChildren(node('span', '本条规则覆盖 '), node('b', hits.length.toLocaleString()), node('span', ' 个副本。'));
    if (hits.length) est.append(node('div', catBreakdown(hits), 'cats'));
    box.append(est);

    const serv = node('div', undefined, 'gm-dr-estimate');
    serv.id = 'gmDr-serverPreview';
    serv.textContent = '正在按规则顺序计算…';
    box.append(serv);
    body.append(box);

    const actions = node('div', undefined, 'gm-dr-actions');
    const back = node('button', '上一步', 'btn');
    back.type = 'button';
    back.onclick = () => goto(2);
    const right = node('div', undefined, 'right');
    const impactBtn = node('button', '查看命中清单', 'btn');
    impactBtn.type = 'button';
    impactBtn.onclick = () => openImpact();
    const save = node('button', '保存规则', 'btn btn-blue');
    save.type = 'button';
    save.onclick = () => saveDraft();
    right.append(impactBtn, save);
    actions.append(back, right);
    body.append(actions);

    // 这里不用 guard()：guard 不可重入（busy 时直接返回），而本预览可能在保存后的
    // 重渲染里被调用，套 guard 会被静默跳过、永远停在「正在计算…」。这是只读预览，不必锁界面。
    (async () => {
      const list = withDraft();
      const result = await call('rules.preview', {}, { rules: list });
      const all = result.matches || [];
      const mine = all.filter(m => m.ruleId === draft.id);
      const index = list.findIndex(r => r.id === draft.id);
      const earlier = list.slice(0, index).filter(r => r.enabled).length;
      const el = $('serverPreview');
      if (!el) return;
      el.replaceChildren();
      if (isSaved()) {
        const shadow = hits.length - mine.length;
        el.append(node('span', '按顺序计算：实际采用本条规则的有 '), node('b', mine.length.toLocaleString()), node('span', ' 个副本'));
        el.append(node('span', shadow > 0
          ? '（前 ' + earlier + ' 条启用规则优先，其余 ' + shadow.toLocaleString() + ' 个被更靠前的规则接管）。'
          : '。'));
      } else {
        el.append(node('span', '按顺序计算：保存并排在最后时，本条规则会接管 '), node('b', mine.length.toLocaleString()), node('span', ' 个副本'));
        el.append(node('span', mine.length < hits.length
          ? '，其余 ' + (hits.length - mine.length).toLocaleString() + ' 个已由现有规则覆盖或排除。' : '。'));
      }
    })().catch(error => {
      const el = $('serverPreview');
      if (el) el.textContent = '顺序预览失败：' + error.message;
    });
  }

  async function saveDraft() {
    try {
      if (!draft.name.trim()) throw new Error('请填写规则名称。');
      validateValues();
      if (draft.mode === 'selected' && !(draft.dungeonIds || []).length) throw new Error('请先选择至少一个副本。');
      if (draft.mode !== 'selected' && !(draft.minLevel >= 1 && draft.maxLevel <= 200 && draft.minLevel <= draft.maxLevel)) {
        throw new Error('入场等级范围需在 1～200 且下限不大于上限。');
      }
    } catch (error) { toast(error.message, true); return; }
    await guard(async () => {
      const payload = {
        schemaVersion: state.schemaVersion || 1,
        revision: state.revision,
        catalogVersion: state.catalogVersion,
        rules: withDraft().map(r => (r.id === draft.id ? { ...r, name: r.name.trim() } : r)),
      };
      await saveSet(payload);
      draft = blankDraft(); step = 1; draftDirty = false; showPicker = false;
      renderSteps(); renderStep(); renderRules(); renderStatus();
      toast('规则已保存；启用本条时，其它规则会自动停用。');
    });
  }

  // saveSet 统一走一次保存并刷新本地状态（revision 会被服务端换新）。
  async function saveSet(payload) {
    for (const r of payload.rules) { r.rowsMode = 'pvf'; r.bossHpBar = 0; r.smallHpBar = 0; r.reviveMode = 'pvf'; r.potionMode = 'pvf'; }
    const snapshot = await call('rules.save', {}, payload);
    applySnapshot(snapshot);
    return snapshot;
  }

  function applySnapshot(snapshot) {
    if (snapshot.set) state = snapshot.set;
    if (snapshot.summary) summary = snapshot.summary;
    if (snapshot.caps) state.caps = snapshot.caps;
    if (snapshot.capsLabels) state.capsLabels = snapshot.capsLabels;
    if (snapshot.factorFields) updateFactorCap(snapshot.factorFields);
    if (snapshot.catalog && snapshot.catalog.version) state.catalogVersion = snapshot.catalog.version;
    if (snapshot.capabilityWarning && snapshot.capabilityWarning.length) showWarnings(snapshot.capabilityWarning);
  }

  function updateFactorCap(fields) {
    factorCap = {};
    for (const spec of fields) { factorCap[stripMode(spec.modeKey)] = spec.capability; factorFloor[stripMode(spec.modeKey)] = spec.floor; }
    for (const [key] of FACTORS) {
      if (!factorCap[key]) console.warn('副本难度：后端没有返回因子 ' + key + ' 的能力位键名，界面会把它当作不支持。');
    }
    refreshCapabilityFlags();
  }

  const stripMode = modeKey => String(modeKey).replace(/Mode$/, '');

  function refreshCapabilityFlags() {
    const c = caps();
    usageSupported = !!c.usageLimitsSupported;
    bossSupported = !!c.bossHpBarSupported;
    extendedSupported = !!c.extendedHpOptionsSupported;
  }

  function showWarnings(list) {
    const box = $('warnings');
    box.replaceChildren(...list.map(text => node('li', text)));
    box.hidden = !list.length;
  }

  /* ---------- 已保存规则 ---------- */
  function renderRules() {
    const host = $('rules');
    host.replaceChildren();
    $('rulesSummary').textContent = state.rules.length
      ? '共 ' + state.rules.length + ' 条 · 命中 ' + ((summary && summary.matched) || 0).toLocaleString() + ' 个副本' : '';
    if (!state.rules.length) {
      const empty = node('div', undefined, 'gm-dr-emptyrules');
      empty.append(node('span', '还没有规则。'), node('br'), node('small', '用上面的三步建立第一条：选范围 → 设参数 → 确认保存。'));
      host.append(empty);
      return;
    }
    state.rules.forEach((r, i) => {
      const box = node('article', undefined, 'gm-dr-rule' + (!r.enabled ? ' off' : '') + (draft && draft.id === r.id ? ' editing' : ''));
      const head = node('h3');
      head.append(node('span', String(i + 1), 'no'), node('span', r.name), node('span', r.enabled ? '启用' : '停用', 'gm-dr-state' + (r.enabled ? '' : ' off')));
      const scope = node('p', undefined, 'scope');
      scope.append(node('span', scopeText(r) + ' · ' + factorText(r) + ' · '), node('b', hpText(r)));
      scope.append(node('span', ' · 命中 '));
      scope.append(node('b', ruleCount(r.id).toLocaleString()));
      scope.append(node('span', ' 个' + ((r.excludedIds || []).length ? ' · 排除 ' + (r.excludedIds || []).length + ' 个' : '')));
      const foot = node('footer');
      const mk = (label, cls, fn) => {
        const b = node('button', label, cls || 'btn');
        b.type = 'button';
        b.onclick = fn;
        foot.append(b);
        return b;
      };
      mk('编辑', 'btn', () => {
        if (draftDirty && !window.confirm('放弃当前未保存的编辑？')) return;
        draft = structuredClone(r); step = 2; draftDirty = false; showPicker = false;
        renderSteps(); renderStep(); renderRules();
        $('steps').scrollIntoView({ block: 'start' });
      });
      mk('命中清单', 'btn', () => { impact.rule = r.id; impact.page = 0; openImpact(); });
      const up = mk('上移', 'btn', () => {
        const list = structuredClone(state.rules);
        const t = list[i - 1]; list[i - 1] = list[i]; list[i] = t;
        persist(list, '顺序已保存。');
      });
      up.disabled = i === 0;
      const down = mk('下移', 'btn', () => {
        const list = structuredClone(state.rules);
        const t = list[i + 1]; list[i + 1] = list[i]; list[i] = t;
        persist(list, '顺序已保存。');
      });
      down.disabled = i === state.rules.length - 1;
      mk(r.enabled ? '停用' : '启用', 'btn', () => {
        const list = structuredClone(state.rules);
        const turningOn = !list[i].enabled;
        list[i].enabled = turningOn;
        // 互斥启用：规则按顺序"第一条命中生效"，同时启用多条只会让后面的永不生效，
        // 所以开启一条就把其它条全部停用（后端保存时也会再收敛一次）。
        if (turningOn) list.forEach((item, index) => { if (index !== i) item.enabled = false; });
        persist(list, turningOn ? '已启用该规则；其它规则已自动停用。' : '已停用该规则。');
      });
      mk('删除', 'btn btn-danger', () => {
        if (!window.confirm('删除规则「' + r.name + '」？规则文件仍保留上一版备份。')) return;
        const list = structuredClone(state.rules);
        list.splice(i, 1);
        persist(list, '规则已删除。');
      });
      box.append(head, scope, foot);
      host.append(box);
    });
  }

  async function persist(list, message) {
    await guard(async () => {
      await saveSet({
        schemaVersion: state.schemaVersion || 1,
        revision: state.revision,
        catalogVersion: state.catalogVersion,
        rules: list,
      });
      renderRules(); renderStatus();
      if (step === 3 && isSaved()) renderStep();
      toast(message);
    });
  }

  function renderStatus() {
    const el = $('saveState');
    el.textContent = '已保存 · ' + state.rules.length + ' 条规则';
    el.className = 'gm-dr-pill ok';
  }

  /* ---------- 详情 / 命中清单 ---------- */
  async function openDetail(id) {
    const d = catalog.byId.get(id);
    if (!d) return;
    $('detailTitle').textContent = nameOf(id);
    $('detailSub').textContent = '副本 ' + id + ' · ' + d.path;
    const body = $('detailBody');
    body.replaceChildren();
    const facts = node('div', undefined, 'gm-dr-facts');
    const fact = (k, v) => {
      const b = node('div');
      b.append(node('small', k), node('strong', v));
      facts.append(b);
    };
    fact('自动分类', catLabel(d.category));
    fact('最低入场等级', d.minLevel == null ? '未知' : d.minLevel + ' 级');
    fact('当前状态', '读取中…');
    body.append(facts);
    const note = node('p', '正在读取分类依据…', 'gm-dr-muted');
    body.append(note);
    $('detailDialog').showModal();
    try {
      const [detail, impactResult] = await Promise.all([
        call('rules.detail', { id }, undefined),
        call('rules.impact', { keyword: id, limit: 1 }, undefined),
      ]);
      const x = (detail && detail.dungeon) || {};
      const mine = (impactResult.matches || []).find(m => String(m.id) === String(id));
      fact('当前状态', mine ? (mine.ruleName + ' · ' + (mine.percent / 100) + '倍') : '未命中规则，保持原版');
      note.remove();
      const extra = node('div', undefined, 'gm-dr-facts');
      const f2 = (k, v) => {
        const b = node('div');
        b.append(node('small', k), node('strong', v));
        extra.append(b);
      };
      f2('基准等级', x.basisLevel == null || x.basisLevel === 0 ? '未知' : x.basisLevel);
      f2('非任务布局', (x.ordinaryMazeIndexes || []).length ? x.ordinaryMazeIndexes.join('、') : '无');
      f2('任务布局', (x.storyMazeIndexes || []).length ? x.storyMazeIndexes.join('、') : '无');
      f2('关联主线任务', (x.epicQuestIds || []).length ? x.epicQuestIds.join('、') : '无');
      f2('世界地图入口', (x.worldmapSlots || []).length ? x.worldmapSlots.join('、') : '无');
      body.append(extra);
      if ((x.evidence || []).length) {
        body.append(node('h3', '分类依据'));
        const ul = node('ul', undefined, 'gm-dr-reasons');
        for (const reason of x.evidence) ul.append(node('li', reason));
        body.append(ul);
      }
      if ((x.mazeClasses || []).length) {
        body.append(node('h3', '布局明细'));
        body.append(node('pre', x.mazeClasses.join('\n')));
      }
    } catch (error) {
      note.textContent = '读取分类依据失败：' + error.message;
    }
  }

  function openImpact() {
    const sel = $('impactRule');
    sel.replaceChildren(new Option('全部规则', ''));
    for (const r of state.rules) sel.append(new Option(r.name, r.id));
    sel.value = impact.rule;
    impact.page = 0;
    $('impactDialog').showModal();
    loadImpact();
  }

  async function loadImpact() {
    const result = await call('rules.impact', {
      keyword: impact.q, rule: impact.rule,
      offset: impact.page * PAGE, limit: PAGE,
    }, undefined);
    impact.total = result.total;
    impact.matched = result.matched;
    impact.all = result.all;
    const rows = $('impactRows');
    rows.replaceChildren();
    for (const m of result.matches || []) {
      const tr = node('tr');
      const td1 = node('td', undefined, 'pathcell');
      td1.append(node('strong', nameOf(m.id)), node('small', '副本 ' + m.id + ' · ' + m.path));
      const td2 = node('td', m.minLevel ? m.minLevel + ' 级' : '未知');
      const td3 = node('td');
      td3.append(node('span', catLabel(m.category), 'gm-dr-badge ' + m.category));
      const td4 = node('td', m.ruleName + ' · ' + (m.percent / 100) + '倍');
      const td5 = node('td');
      const info = node('button', '详情', 'btn');
      info.type = 'button';
      info.onclick = () => openDetail(m.id);
      td5.append(info);
      tr.append(td1, td2, td3, td4, td5);
      rows.append(tr);
    }
    $('impactEmpty').hidden = (result.matches || []).length > 0;
    const pages = Math.max(1, Math.ceil(result.total / PAGE));
    $('impactCount').textContent = result.total.toLocaleString() + ' 个命中（全部命中 ' + result.matched.toLocaleString() +
      ' / ' + result.all.toLocaleString() + '）· 第 ' + (impact.page + 1) + ' / ' + pages + ' 页';
    $('impactPrev').disabled = impact.page === 0;
    $('impactNext').disabled = impact.page >= pages - 1;
  }

  /* ---------- 批量导入 / 导出 ---------- */
  function importSummaryText(preview) {
    return '已校验通过：将追加 ' + (preview.report ? preview.report.imported : 0) + ' 条规则（启用 ' +
      (preview.importedEnabled || 0) + ' 条）。追加后共 ' + (preview.nextCount || 0) + ' / ' + (preview.ruleLimit || 32) + ' 条。';
  }

  async function importFiles(files) {
    if (files.length > 32 || files.reduce((n, f) => n + f.size, 0) > 2 * 1024 * 1024) {
      throw new Error('最多选择32个文件，总大小不能超过2 MB。');
    }
    const payload = [];
    for (const file of files) payload.push({ name: file.name, text: await file.text() });
    const preview = await call('rules.import', {}, { files: payload, dryRun: true });
    $('importSummary').textContent = importSummaryText(preview);
    const names = $('importNames');
    names.replaceChildren(...(preview.importedNames || []).map(name => node('li', name)));
    $('importError').textContent = '';
    const warnings = [...((preview.report && preview.report.warnings) || []), ...(preview.capabilityWarning || [])];
    if (warnings.length) $('importError').textContent = warnings.join('\n');
    pendingImport = payload;
    $('importConfirm').disabled = (preview.nextCount || 0) > (preview.ruleLimit || 32);
    $('importDialog').showModal();
  }

  let pendingImport = null;

  /* ---------- 自检 ---------- */
  function renderDiagnostics(result) {
    const box = $('diagnostics');
    const report = result.report || {};
    const rows = [
      ['规则文件', report.path || '—'],
      ['文件状态', report.exists ? '已生成 · ' + report.size + ' 字节' : '尚未保存过'],
      ['规则条数', (report.ruleCount || 0) + ' 条（启用 ' + (report.enabledCount || 0) + '）'],
      ['命中副本', (report.matchedCount || 0) + ' / ' + (report.catalogCount || 0)],
      ['目录指纹', report.catalogMatch ? '一致' : '不一致（规则是按另一份目录写的，命中仍按当前目录重算）'],
      ['revision', report.revision || '—'],
      ['能力位', report.capsSummary || '—'],
      ['可回滚备份', Object.keys(report.backups || {}).length
        ? Object.entries(report.backups).map(([name, size]) => name + '（' + size + ' 字节）').join('、') : '无（还没覆盖过）'],
    ];
    box.replaceChildren();
    box.hidden = false;
    box.append(node('p', result.message || '自检完成。', 'gm-dr-diagtitle'));
    const table = node('dl', undefined, 'gm-dr-diagtable');
    for (const [key, value] of rows) table.append(node('dt', key), node('dd', value));
    box.append(table);
    for (const problem of report.problems || []) box.append(node('p', '问题：' + problem, 'gm-dr-diagproblem'));
    for (const note of report.notes || []) box.append(node('p', '说明：' + note, 'gm-dr-diagproblem'));
  }

  /* ---------- 初始化 ---------- */
  async function load() {
    await guard(async () => {
      try {
        const [cat, meta, snapshot] = await Promise.all([
          call('rules.catalog', {}, undefined),
          call('rules.meta', {}, undefined),
          call('rules.get', {}, undefined),
        ]);
        const byId = new Map();
        for (const d of cat.dungeons) byId.set(d.id, d);
        catalog = { list: cat.dungeons, byId, categories: cat.categories, unknownLevel: cat.unknownLevel || 0 };
        // 先把 state / summary 落好，再更新因子表 —— updateFactorCap 会读能力位，
        // 顺序反了就会在 state 还是 null 的时候去读 state.caps。
        state = snapshot.set;
        state.caps = snapshot.caps;
        state.factorFields = snapshot.factorFields;
        summary = snapshot.summary;
        updateFactorCap(meta.factorFields || snapshot.factorFields || []);
        if (snapshot.capabilityWarning && snapshot.capabilityWarning.length) showWarnings(snapshot.capabilityWarning);
        draft = blankDraft(); step = 1; draftDirty = false; showPicker = false;
        renderSteps(); renderStep(); renderRules(); renderStatus();
      } catch (error) {
        // 外置工具补丁：把失败原因显式暴露出来（悬停可见 + 控制台 + 侧栏提示），
        // 否则界面上只有"读取失败"四个字，连是接口问题还是渲染问题都分不出来。
        const reason = (error && error.message) ? error.message : String(error);
        $('saveState').textContent = '读取失败';
        $('saveState').className = 'gm-dr-pill warn';
        $('saveState').title = reason;
        console.error('副本难度读取失败：' + reason, error);
        if (window.__tpShell && window.__tpShell.notice) {
          window.__tpShell.notice('副本难度读取失败：' + reason, true);
        }
        throw error;
      }
    });
  }

  function wire() {
    $('reload').onclick = () => {
      if (draftDirty && !window.confirm('放弃当前未保存的编辑？')) return;
      load();
    };
    $('help').onclick = () => $('helpDialog').showModal();
    $('selfcheck').onclick = () => guard(async () => {
      const result = await call('rules.selfcheck', {}, undefined);
      renderDiagnostics(result);
      toast(result.message || '自检完成。');
    });
    $('reset').onclick = () => {
      if (!window.confirm('确定清空全部副本难度规则？规则文件会保留上一版备份（.bak）。')) return;
      guard(async () => {
        const snapshot = await call('rules.reset', {}, undefined);
        applySnapshot(snapshot);
        summary = snapshot.summary;
        draft = blankDraft(); step = 1; draftDirty = false;
        renderSteps(); renderStep(); renderRules(); renderStatus();
        toast(snapshot.message || '规则已清空。');
      });
    };
    $('export').onclick = () => {
      if (!state) return;
      if (!state.rules.length) { toast('暂无已保存规则可导出。', true); return; }
      guard(async () => {
        const result = await call('rules.export', {}, undefined);
        const blob = new Blob([result.text], { type: 'application/json' });
        const link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = result.fileName;
        document.body.append(link);
        link.click();
        setTimeout(() => { URL.revokeObjectURL(link.href); link.remove(); }, 1000);
        toast('已导出全部 ' + result.ruleCount + ' 条已保存规则。');
      });
    };
    $('import').onclick = () => { if (!state) return; $('importFiles').value = ''; $('importFiles').click(); };
    $('importFiles').onchange = () => {
      const files = [...($('importFiles').files || [])];
      if (!files.length) return;
      guard(() => importFiles(files).catch(error => { $('importError').textContent = error.message; throw error; }));
    };
    $('importConfirm').onclick = () => guard(async () => {
      if (!pendingImport) return;
      try {
        const snapshot = await call('rules.import', {}, { files: pendingImport });
        pendingImport = null;
        $('importDialog').close();
        applySnapshot(snapshot);
        summary = snapshot.summary;
        renderStatus(); renderRules();
        toast(snapshot.message || '规则已批量追加导入。');
      } catch (error) {
        $('importError').textContent = error.message;
        throw error;
      }
    });
    $('impactQ').oninput = () => { impact.q = $('impactQ').value; impact.page = 0; loadImpact(); };
    $('impactRule').onchange = () => { impact.rule = $('impactRule').value; impact.page = 0; loadImpact(); };
    $('impactPrev').onclick = () => { impact.page--; loadImpact(); };
    $('impactNext').onclick = () => { impact.page++; loadImpact(); };

    for (const dialog of document.getElementById('gmDifficulty').querySelectorAll('dialog')) {
      dialog.addEventListener('click', event => {
        if (event.target.closest('[data-close]') || event.target === dialog) dialog.close();
      });
    }
    window.addEventListener('beforeunload', event => {
      if (!draftDirty) return undefined;
      event.preventDefault();
      event.returnValue = '';
      return '';
    });
  }

  let initialized = false;

  if (page) {
    wire();
    window.__gmRules = {
      async refreshCapabilities() {
        if (!state || busy) return;
        const snapshot = await call('rules.get', {}, undefined);
        applySnapshot(snapshot);
        refreshCapabilityFlags();
        renderStep(); renderRules(); renderStatus();
      },
      async show() {
        if (initialized) { if (state) renderStatus(); return; }
        await load();
        initialized = !!state;
      },
      reset() { initialized = false; if (state) { draft = blankDraft(); step = 1; draftDirty = false; } },
    };
  }
})();
