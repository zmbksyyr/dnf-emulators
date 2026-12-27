// Tab 9 (Dungeon Difficulty + Drop Rates + Activities) & Tab 10 (Quick Room + Arbitrator + Diagnostics)
window.GM_RULES_TOOLS = (function () {
  const { state, byId, uuid, toast, req, clearEl } = window.GM;

  const DROP_LABELS = {
    equipment: '装备整体倍率 (%)',
    material: '材料掉落倍率 (%)',
    card: '卡片掉落倍率 (%)',
    common: '普通 (%)',
    uncommon: '高级 (%)',
    rare: '稀有 (%)',
    unique: '神器 (%)',
    epic: '史诗 (%)',
    chronicle: '勇者 (%)',
    legendary: '传说 (%)',
    mythic: '神话 (%)',
    primeval: '太初 (%)'
  };

  const ACCESS_LABELS = {
    infiniteFatigue: '无限疲劳（刷图不扣 PL）',
    ignoreDailyEntryLimits: '无视每日入场次数限制',
    ignoreWeeklyEntryLimits: '无视每周团本/军团入场次数',
    ignoreRewardLimits: '无视奖励次数限制',
    freeEntryMaterials: '免副本/团本入场门票材料',
    ignoreOdysseyMonthlyCreationLimits: '无视奥德赛每月创建与拥有数量限制',
    ignoreItemPeriodLimits: '取消道具日/周/月限购与使用次数限制'
  };

  async function loadRulesTab() {
    await Promise.all([loadDropRates(), loadDungeonRules(), loadActivities()]);
  }

  async function loadDropRates() {
    try {
      const [drop, early] = await Promise.all([
        req('GET', '/gm/drop-rates'),
        req('GET', '/gm/early-skill-customization')
      ]);
      state.dropState = drop;
      state.earlySkillRev = early.revision;
      byId('early-skill-toggle').checked = !!early.enabled;

      const host = byId('drop-fields');
      clearEl(host);
      // Access switches (infinite fatigue, free tickets, unlimited raid entries!)
      const access = (drop && drop.access) || {};
      Object.keys(ACCESS_LABELS).forEach(function (ak) {
        const row = document.createElement('label');
        row.className = 'toggle-lbl';
        const cb = document.createElement('input');
        cb.type = 'checkbox';
        cb.dataset.accessKey = ak;
        cb.checked = !!access[ak];
        const sp = document.createElement('span');
        sp.textContent = ACCESS_LABELS[ak];
        row.append(cb, sp);
        host.appendChild(row);
      });

      const defs = (drop && drop.defaults) || {};
      Object.keys(DROP_LABELS).forEach(function (k) {
        if (!(k in defs)) return;
        const row = document.createElement('div');
        row.className = 'field-row';
        const lbl = document.createElement('label');
        lbl.textContent = DROP_LABELS[k];
        const inp = document.createElement('input');
        inp.type = 'number';
        inp.className = 'input input-sm';
        inp.placeholder = '留空=PVF默认';
        inp.dataset.dropKey = k;
        inp.value = (defs[k] !== null && defs[k] !== undefined) ? String(defs[k]) : '';
        row.append(lbl, inp);
        host.appendChild(row);
      });
    } catch (e) {
      byId('drop-fields').textContent = '掉落规则暂不可用：' + e.message;
    }
  }

  async function saveDropRates() {
    if (!state.dropState) return;
    const nextDefaults = Object.assign({}, state.dropState.defaults);
    byId('drop-fields').querySelectorAll('input[data-drop-key]').forEach(function (inp) {
      const v = inp.value.trim();
      nextDefaults[inp.dataset.dropKey] = v === '' ? null : Number(v);
    });
    const nextAccess = Object.assign({}, state.dropState.access || {});
    byId('drop-fields').querySelectorAll('input[data-access-key]').forEach(function (cb) {
      nextAccess[cb.dataset.accessKey] = cb.checked;
    });
    const payload = Object.assign({}, state.dropState, { defaults: nextDefaults, access: nextAccess });
    try {
      state.dropState = await req('PUT', '/gm/drop-rates', payload);
      toast('爆率与畅玩开关（疲劳/次数/门票）已保存生效！', 'ok');
    } catch (e) { toast(e.message, 'err'); }
  }

  async function loadDungeonRules() {
    try {
      const [cat, st] = await Promise.all([
        req('GET', '/gm/dungeon-difficulty/rules/catalog'),
        req('GET', '/gm/dungeon-difficulty/rules/state')
      ]);
      state.dungeonCatalog = cat;
      state.dungeonState = st;
      byId('dr-status').textContent = (st.runtimeConnected ? '● 实时参数模块已连线 · ' : '● 服务端规则模式 · ') +
        '共 ' + ((cat.dungeons && cat.dungeons.length) || 0) + ' 个副本目录 · 当前规则 ' +
        ((st.state && st.state.rules && st.state.rules.length) || 0) + ' 条';
      renderDungeonRules();
    } catch (e) {
      byId('dr-status').textContent = '副本难度规则不可用：' + e.message;
    }
  }

  function renderDungeonRules() {
    const host = byId('dr-list');
    clearEl(host);
    const rules = (state.dungeonState && state.dungeonState.state && state.dungeonState.state.rules) || [];
    if (!rules.length) {
      const p = document.createElement('p');
      p.className = 'card-desc';
      p.textContent = '当前暂无自定义难度规则，所有副本默认按 PVF 原生数值运行。点击「+ 新增规则」可调整全服或指定等级段副本血量/攻击/复活限制。';
      host.appendChild(p);
      return;
    }

    rules.forEach(function (rule, idx) {
      const card = document.createElement('div');
      card.className = 'rule-row';

      const top = document.createElement('div');
      top.className = 'inline-controls wrap';
      const en = document.createElement('input');
      en.type = 'checkbox'; en.checked = !!rule.enabled;
      en.addEventListener('change', function () { rule.enabled = en.checked; });

      const nameInp = document.createElement('input');
      nameInp.type = 'text'; nameInp.className = 'input input-sm';
      nameInp.value = rule.name || ('规则 ' + (idx + 1));
      nameInp.addEventListener('input', function () { rule.name = nameInp.value; });

      const delBtn = document.createElement('button');
      delBtn.type = 'button'; delBtn.className = 'btn btn-xs btn-danger'; delBtn.textContent = '删除';
      delBtn.addEventListener('click', function () {
        rules.splice(idx, 1);
        renderDungeonRules();
      });
      top.append(en, nameInp, delBtn);

      const mid = document.createElement('div');
      mid.className = 'inline-controls wrap';
      function numField(label, key, min, max) {
        const l = document.createElement('label'); l.className = 'lbl'; l.textContent = label;
        const i = document.createElement('input'); i.type = 'number'; i.className = 'input input-xs';
        i.min = String(min); i.max = String(max); i.value = String(rule[key] !== undefined ? rule[key] : 100);
        i.addEventListener('input', function () { rule[key] = Number(i.value); });
        l.appendChild(i);
        return l;
      }
      mid.append(
        numField('等级≥', 'minLevel', 1, 115),
        numField('等级≤', 'maxLevel', 1, 115),
        numField('血量%', 'percent', 1, 5000),
        numField('攻击%', 'attackPercent', 1, 500),
        numField('防御%', 'defensePercent', 1, 500)
      );
      card.append(top, mid);
      host.appendChild(card);
    });
  }

  async function saveDungeonRules() {
    if (!state.dungeonState || !state.dungeonState.state) return;
    const st = state.dungeonState.state;
    try {
      const saved = await req('PUT', '/gm/dungeon-difficulty/rules/state', {
        revision: st.revision,
        catalogVersion: st.catalogVersion,
        rules: st.rules
      });
      state.dungeonState = saved;
      renderDungeonRules();
      toast('副本难度规则已保存生效！', 'ok');
    } catch (e) { toast(e.message, 'err'); }
  }

  async function loadActivities() {
    try {
      state.activitiesView = await req('GET', '/gm/activities');
      renderActivities();
    } catch (e) {
      const tb = byId('act-tbody');
      clearEl(tb);
      const tr = document.createElement('tr');
      const td = document.createElement('td'); td.colSpan = 4; td.className = 'card-desc';
      td.textContent = '活动管理不可用：' + e.message;
      tr.appendChild(td); tb.appendChild(tr);
    }
  }

  function renderActivities() {
    const tb = byId('act-tbody');
    clearEl(tb);
    const view = state.activitiesView;
    if (!view || !view.activities) return;
    const q = (byId('act-search').value || '').trim().toLowerCase();
    const activeSet = new Set(view.activeIds || []);
    const rows = view.activities.filter(function (a) {
      if (!q) return true;
      return String(a.id).includes(q) || (a.name || a.title || '').toLowerCase().includes(q);
    });
    rows.slice(0, 150).forEach(function (a) {
      const isOn = activeSet.has(a.id) || !!a.active || !!a.enabled;
      const tr = document.createElement('tr');
      const c1 = document.createElement('td'); c1.textContent = String(a.id);
      const c2 = document.createElement('td'); c2.textContent = a.name || a.title || ('活动 #' + a.id);
      const c3 = document.createElement('td');
      c3.innerHTML = '<span class="chip ' + (isOn ? 'chip-green' : 'chip-red') + '">' + (isOn ? '已开启' : '已关闭') + '</span>';
      const c4 = document.createElement('td');
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'btn btn-xs ' + (isOn ? 'btn-danger' : 'btn-gold');
      btn.textContent = isOn ? '关闭' : '开启';
      btn.addEventListener('click', async function () {
        try {
          state.activitiesView = await req('PUT', '/gm/activities', {
            changes: [{ id: a.id, action: isOn ? 'disable' : 'enable' }],
            reason: '内置 GM 控制台切换'
          });
          renderActivities();
          toast('活动 #' + a.id + ' 已' + (isOn ? '关闭' : '开启') + '。', 'ok');
        } catch (e) { toast(e.message, 'err'); }
      });
      c4.appendChild(btn);
      tr.append(c1, c2, c3, c4);
      tb.appendChild(tr);
    });
  }

  function renderCapabilities() {
    const kv = byId('caps-kv');
    clearEl(kv);
    const c = state.capabilities;
    if (!c) return;
    const pairs = [
      ['控制台状态', c.console ? '正常' : '未就绪'],
      ['邮件服务', c.mail ? '正常' : '未就绪'],
      ['PVF 内容', c.content ? '已加载' : '未加载'],
      ['PVF 物品索引', c.index ? (c.indexItems + ' 条') : '未加载'],
      ['物品图标表', c.icons ? (c.iconSheets + ' 张') : '未加载'],
      ['最高等级上限', 'Lv.' + (c.maximumLevel || 115)],
      ['数据库 Schema', 'v' + (c.schema || '?')],
      ['数据库文件', c.database || 'dnf115cn.db'],
      ['PVF 指纹', c.pvf ? c.pvf.slice(0, 16) + '…' : '—'],
      ['增幅 / 锻造支持', (c.amplification ? '支持增幅' : '无') + ' · 锻造上限 ' + (c.forgingMaximum || 8)]
    ];
    pairs.forEach(function (pair) {
      const cell = document.createElement('div'); cell.className = 'kv-cell';
      const k = document.createElement('div'); k.className = 'kv-k'; k.textContent = pair[0];
      const v = document.createElement('div'); v.className = 'kv-v'; v.textContent = String(pair[1]);
      cell.append(k, v); kv.appendChild(cell);
    });
  }

  function bind() {
    byId('btn-drop-save').addEventListener('click', saveDropRates);
    byId('btn-early-skill-save').addEventListener('click', async function () {
      try {
        const res = await req('PUT', '/gm/early-skill-customization', {
          revision: state.earlySkillRev,
          enabled: byId('early-skill-toggle').checked
        });
        state.earlySkillRev = res.revision;
        toast('1 级技能进化开关已' + (res.enabled ? '开启' : '关闭') + '！', 'ok');
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-dr-add').addEventListener('click', function () {
      if (!state.dungeonState || !state.dungeonState.state) return;
      state.dungeonState.state.rules.push({
        id: uuid(),
        name: '自定义团本/副本减负',
        enabled: true,
        mode: 'level',
        minLevel: 100,
        maxLevel: 115,
        dungeonIds: [],
        excludedIds: [],
        percent: 50,
        maxRows: 0,
        hpMode: 'custom',
        rowsMode: 'pvf',
        attackPercent: 100,
        defensePercent: 100,
        attackMode: 'custom',
        defenseMode: 'custom',
        reviveMode: 'pvf',
        reviveLimit: 3,
        potionMode: 'pvf',
        potionLimit: 5
      });
      renderDungeonRules();
    });
    byId('btn-dr-save').addEventListener('click', saveDungeonRules);
    byId('act-search').addEventListener('input', renderActivities);
    byId('btn-act-reload').addEventListener('click', loadActivities);

    document.querySelectorAll('.qr-dir').forEach(function (btn) {
      btn.addEventListener('click', async function () {
        const acc = byId('qr-account').value.trim();
        if (!acc) { toast('请输入在线账号名（如 1234）。', 'warn'); return; }
        try {
          const res = await req('POST', '/gm/tool/test/room', { account: acc, direction: btn.dataset.dir });
          toast((res && (res.message || res.detail)) || ('已发送切房指令：' + btn.dataset.dir), 'ok');
        } catch (e) { toast(e.message, 'err'); }
      });
    });

    byId('btn-arb-load').addEventListener('click', async function () {
      if (!state.selectedAccountId) { toast('请先在左侧选择一个账号。', 'warn'); return; }
      try {
        const arb = await req('GET', '/gm/tool/accounts/' + state.selectedAccountId + '/arbitrator');
        byId('arb-box').textContent = JSON.stringify(arb, null, 2);
      } catch (e) {
        byId('arb-box').textContent = '读取失败：' + e.message;
      }
    });
  }

  return { bind, loadRules: loadRulesTab, renderCapabilities };
})();
