(function () {
  const host = window.CharacterHost, wdHost = window.WardrobeHost;
  const $ = id => document.getElementById(id);
  const state = { roles: [], role: null, equipped: null, fame: null, profession: 0, visible: false, rankScope: 'all' };

  // 装扮槽口径与服务端 internal/inventory/expand_slots.go 一致：
  // 8 皮肤、9 光环本体、10 武器装扮、11 光环幻化。
  const AVATAR_PARTS = [
    { slot: 0, name: '头发' }, { slot: 1, name: '帽子' }, { slot: 2, name: '脸部' },
    { slot: 3, name: '胸部' }, { slot: 4, name: '上衣' }, { slot: 5, name: '腰部' },
    { slot: 6, name: '下装' }, { slot: 7, name: '鞋' }, { slot: 8, name: '皮肤' },
    { slot: 9, name: '光环' }, { slot: 10, name: '武器装扮' }, { slot: 11, name: '光环幻化' },
  ];
  // 晶体槽 36..46 共 11 个（44..46 为太初晶体），47 为誓约核心。
  const OATH_SLOTS = [
    { slot: 36, name: '晶体1' }, { slot: 37, name: '晶体2' }, { slot: 38, name: '晶体3' },
    { slot: 39, name: '晶体4' }, { slot: 40, name: '晶体5' }, { slot: 41, name: '晶体6' },
    { slot: 42, name: '晶体7' }, { slot: 43, name: '晶体8' }, { slot: 44, name: '太初晶体1' },
    { slot: 45, name: '太初晶体2' }, { slot: 46, name: '太初晶体3' }, { slot: 47, name: '誓约核心' },
  ];

  // query 必须按 url.Values 形状传数组，服务端 Query 字段是 map[string][]string。
  function cloud(action, query) { return host.call('cloud', { action, query }, 30000); }
  function local(method, query) { return wdHost.call('local', { method, query }, 30000); }

  function findItem(items, slot) {
    if (!items) return null;
    for (const it of items) if (it.slot === slot) return it;
    return null;
  }

  function fillSlot(slotEl, item) {
    const inner = slotEl.querySelector('.char-slot-item');
    if (!item) {
      slotEl.classList.remove('filled', 'rarity-3', 'rarity-4', 'rarity-5');
      inner.innerHTML = '<span class="char-slot-text">（空）</span>';
      slotEl.removeAttribute('data-template');
      return;
    }
    slotEl.classList.add('filled');
    if (item.rarity >= 5) slotEl.classList.add('rarity-5');
    else if (item.rarity === 4) slotEl.classList.add('rarity-4');
    else if (item.rarity === 3) slotEl.classList.add('rarity-3');
    // 渲染图标 + 名称
    let html = '';
    if (item.icon) {
      html += `<img class="char-slot-icon" src="${item.icon}" alt="${item.name || ''}">`;
    }
    html += `<span class="char-slot-text">${item.name || ('物品 ' + item.template)}</span>`;
    inner.innerHTML = html;
    slotEl.dataset.template = item.template;
  }

  function renderEquipment() {
    const eq = state.equipped || {};
    document.querySelectorAll('#charEquipment .char-slot[data-cat="equipment"]').forEach(el => {
      const slot = Number(el.dataset.slot);
      fillSlot(el, findItem(eq.equipment, slot));
    });
    // 宠物
    const creatureEl = document.querySelector('#charEquipment .char-slot[data-cat="creature"]');
    if (creatureEl) fillSlot(creatureEl, eq.creature || null);
  }

  function renderOath() {
    const eq = state.equipped || {};
    const grid = $('charOathGrid');
    grid.innerHTML = '';
    OATH_SLOTS.forEach(o => {
      const el = document.createElement('div');
      el.className = 'char-slot';
      el.dataset.slot = o.slot;
      el.dataset.cat = 'oath';
      el.innerHTML = `<span class="char-slot-name">${o.name}</span><div class="char-slot-item"></div>`;
      fillSlot(el, findItem(eq.oath, o.slot));
      bindSlotTooltip(el);
      grid.appendChild(el);
    });
  }

  function renderCostume() {
    const eq = state.equipped || {};
    const grid = $('charCostumeGrid');
    grid.innerHTML = '';
    AVATAR_PARTS.forEach(p => {
      const el = document.createElement('div');
      el.className = 'char-slot';
      el.dataset.slot = p.slot;
      el.dataset.cat = 'avatar';
      el.innerHTML = `<span class="char-slot-name">${p.name}</span><div class="char-slot-item"></div>`;
      fillSlot(el, findItem(eq.avatar, p.slot));
      bindSlotTooltip(el);
      grid.appendChild(el);
    });
  }

  function renderFame() {
    const val = state.fame && state.fame.total != null ? state.fame.total : 0;
    $('charFameValue').textContent = val > 0 ? val.toLocaleString() : '--';
  }

  function bindSlotTooltip(el) {
    el.addEventListener('mouseenter', () => showTooltip(el));
    el.addEventListener('mouseleave', hideTooltip);
    el.addEventListener('mousemove', moveTooltip);
  }

  let tooltipTimer = null;
  function showTooltip(el) {
    const tpl = el.dataset.template;
    if (!tpl) return;
    clearTimeout(tooltipTimer);
    tooltipTimer = setTimeout(async () => {
      try {
        const detail = await local('item.detail', { id: tpl });
        renderTooltip(detail, el);
      } catch (e) {
        renderTooltip({ error: e.message }, el);
      }
    }, 200);
  }
  function hideTooltip() {
    clearTimeout(tooltipTimer);
    $('charTooltip').hidden = true;
  }
  function moveTooltip(e) {
    const tip = $('charTooltip');
    if (tip.hidden) return;
    let x = e.clientX + 16, y = e.clientY + 16;
    const w = tip.offsetWidth, h = tip.offsetHeight;
    if (x + w > window.innerWidth - 10) x = e.clientX - w - 16;
    if (y + h > window.innerHeight - 10) y = e.clientY - h - 16;
    tip.style.left = x + 'px';
    tip.style.top = y + 'px';
  }

  function renderTooltip(d, el) {
    const tip = $('charTooltip');
    if (d.error) {
      tip.innerHTML = `<div style="color:#f294a2">${d.error}</div>`;
    } else {
      const rows = [];
      rows.push(`<h4>${d.name || '物品详情'}</h4>`);
      if (d.rarity_label) rows.push(`<div class="tt-row"><span class="tt-label">品质</span><span class="tt-val">${d.rarity_label}</span></div>`);
      if (d.type) rows.push(`<div class="tt-row"><span class="tt-label">类型</span><span class="tt-val">${d.type}</span></div>`);
      if (d.level) rows.push(`<div class="tt-row"><span class="tt-label">等级</span><span class="tt-val">${d.level}</span></div>`);
      const fame = d.fame;
      if (fame && fame.base != null) rows.push(`<div class="tt-row"><span class="tt-label">名望</span><span class="tt-val tt-fame">${fame.base}</span></div>`);
      if (fame && fame.status) rows.push(`<div class="tt-row"><span class="tt-label">名望状态</span><span class="tt-val">${fame.status}</span></div>`);
      if (d.physical_attack) rows.push(`<div class="tt-row"><span class="tt-label">物理攻击</span><span class="tt-val">${d.physical_attack}</span></div>`);
      if (d.magical_attack) rows.push(`<div class="tt-row"><span class="tt-label">魔法攻击</span><span class="tt-val">${d.magical_attack}</span></div>`);
      if (d.physical_defense) rows.push(`<div class="tt-row"><span class="tt-label">物理防御</span><span class="tt-val">${d.physical_defense}</span></div>`);
      if (d.magical_defense) rows.push(`<div class="tt-row"><span class="tt-label">魔法防御</span><span class="tt-val">${d.magical_defense}</span></div>`);
      if (d.strength) rows.push(`<div class="tt-row"><span class="tt-label">力量</span><span class="tt-val">${d.strength}</span></div>`);
      if (d.intelligence) rows.push(`<div class="tt-row"><span class="tt-label">智力</span><span class="tt-val">${d.intelligence}</span></div>`);
      if (d.vitality) rows.push(`<div class="tt-row"><span class="tt-label">体力</span><span class="tt-val">${d.vitality}</span></div>`);
      if (d.spirit) rows.push(`<div class="tt-row"><span class="tt-label">精神</span><span class="tt-val">${d.spirit}</span></div>`);
      if (d.reinforcement) rows.push(`<div class="tt-row"><span class="tt-label">强化/增幅</span><span class="tt-val">+${d.reinforcement}</span></div>`);
      tip.innerHTML = rows.join('');
    }
    tip.hidden = false;
    const rect = el.getBoundingClientRect();
    moveTooltip({ clientX: rect.right, clientY: rect.top });
  }

  async function loadRoles() {
    try {
      const data = await wdHost.call('cloud', { action: 'init' }, 30000);
      state.roles = (data && data.characters) || [];
      const sel = $('charRole');
      sel.innerHTML = '';
      state.roles.forEach(r => {
        const opt = document.createElement('option');
        opt.value = r.id;
        opt.textContent = `${r.name}（Lv.${r.level || 1}）`;
        sel.appendChild(opt);
      });
      if (state.roles.length > 0) {
        state.role = state.roles[0];
        sel.value = state.role.id;
        await loadCharacter();
      }
    } catch (e) {
      console.error(e);
    }
  }

  async function loadCharacter() {
    if (!state.role) return;
    state.profession = state.role.profession;
    try {
      const [equipped, fame] = await Promise.all([
        cloud('equipped', { character: [String(state.role.id)] }),
        cloud('fame', { character: [String(state.role.id)] }),
      ]);
      state.equipped = equipped;
      state.fame = fame;
      state.avatar = equipped;
      renderEquipment();
      renderOath();
      renderCostume();
      renderFame();
      renderAvatar();
    } catch (e) {
      console.error(e);
      alert('读取角色装备失败：' + e.message);
    }
  }

  function renderAvatar() {
    const box = $('charAvatarBox');
    if (!box) return;
    const art = state.avatar || {};
    const stage = art.awakening || 0;
    const stageNames = ['未觉醒', '一觉', '二觉', '三觉'];
    const stageName = stageNames[stage] || '未觉醒';
    const label = $('charStageLabel');
    if (label) label.textContent = stageName;
    const face = $('charFaceIcon');
    if (face) {
      face.hidden = !art.face;
      if (art.face) face.src = art.face;
    }
    let html = '';
    if (art.portrait) {
      html = `<img src="${art.portrait}" alt="${stageName}立绘">`;
    } else if (art.face) {
      // 未觉醒没有过场立绘，用职业头像放大顶上。
      html = `<img class="char-face-large" src="${art.face}" alt="角色头像">`;
    } else {
      html = '<span>角色立绘</span>';
    }
    box.innerHTML = html;
  }

  function switchTab(name) {
    document.querySelectorAll('[data-char-tab]').forEach(b => b.classList.toggle('active', b.dataset.charTab === name));
    $('charEquipment').hidden = name !== 'equipment';
    $('charOath').hidden = name !== 'oath';
    $('charCostume').hidden = name !== 'costume';
  }

  async function loadRanking(scope) {
    state.rankScope = scope;
    document.querySelectorAll('[data-rank-scope]').forEach(b => b.classList.toggle('active', b.dataset.rankScope === scope));
    const base = host.serverAddr().replace(/\/+$/, '');
    const url = base + '/api/launcher/fame/ranking?limit=100' + (scope === 'profession' ? '&profession=' + state.profession : '');
    try {
      const resp = await fetch(url);
      const data = await resp.json();
      renderRanking(data.ranking || []);
    } catch (e) {
      $('charRankList').innerHTML = `<div style="padding:20px;color:#f294a2">加载排名失败：${e.message}</div>`;
    }
  }

  function renderRanking(rows) {
    const list = $('charRankList');
    if (!rows.length) { list.innerHTML = '<div style="padding:20px;text-align:center;color:#8e8aa3">暂无排名数据</div>'; return; }
    let html = '<div class="char-rank-row head"><span>排名</span><span>角色</span><span>职业</span><span>等级</span><span style="text-align:right">名望</span></div>';
    rows.forEach((r, i) => {
      html += `<div class="char-rank-row"><span class="rank-num">${i + 1}</span><span>${r.name}</span><span>${r.profession_name || r.profession}</span><span>${r.level || '-'}</span><span class="rank-fame">${(r.fame || 0).toLocaleString()}</span></div>`;
    });
    list.innerHTML = html;
  }

  function onShow() {
    if (!host.loggedIn()) {
      $('charGate').hidden = false;
      $('charBody').hidden = true;
      return;
    }
    $('charGate').hidden = true;
    $('charBody').hidden = false;
    if (!state.roles.length) loadRoles();
  }

  // 事件绑定
  $('charRole').addEventListener('change', e => {
    state.role = state.roles.find(r => String(r.id) === e.target.value) || null;
    if (state.role) loadCharacter();
  });
  $('charRefresh').onclick = () => loadCharacter();
  document.querySelectorAll('[data-char-tab]').forEach(b => b.addEventListener('click', () => switchTab(b.dataset.charTab)));
  $('charOpenWardrobe').onclick = () => {
    document.querySelector('.nav-item[data-page="wardrobe"]').click();
  };
  $('charFameRank').onclick = () => {
    $('charFameRankDialog').showModal();
    loadRanking(state.rankScope);
  };
  document.querySelectorAll('[data-rank-scope]').forEach(b => b.addEventListener('click', () => loadRanking(b.dataset.rankScope)));

  // 页面可见性
  window.addEventListener('wardrobe:page', e => {
    state.visible = e.detail === 'character';
    if (state.visible) onShow();
  });
})();
