// Main Bootstrap, Sidebar Account/Character Picker & Tab Router
window.GM_APP = (function () {
  const { state, byId, toast, req, fmtNum, clearEl, closeModalDetail } = window.GM;

  const GLOBAL_TABS = new Set(['rules', 'tools']);

  function updateVisibility() {
    const hasChar = !!(state.selectedAccountId && state.selectedCharacterId);
    const isGlobal = GLOBAL_TABS.has(state.activeTab);

    byId('char-banner').classList.toggle('hidden', !hasChar);
    byId('empty-hint').classList.toggle('hidden', hasChar || isGlobal);

    document.querySelectorAll('.panel').forEach(function (p) {
      const id = p.id.replace('panel-', '');
      const show = (id === state.activeTab) && (hasChar || isGlobal);
      p.classList.toggle('hidden', !show);
      p.classList.toggle('active', show);
    });
  }

  function updateBanner() {
    const ch = state.selectedChar;
    if (!ch) return;
    const acc = state.accounts.find(function (a) { return a.accountId === state.selectedAccountId; });
    byId('banner-job-tag').textContent = 'Lv' + (ch.level || 1);
    byId('banner-name').textContent = ch.name || ('#' + ch.characterId);
    byId('banner-level').textContent = 'Lv.' + (ch.level || 1);
    const tutEl = byId('banner-tutorial');
    tutEl.textContent = ch.tutorialCompleted ? '序章完成' : '序章未完成（需修复）';
    tutEl.className = 'chip ' + (ch.tutorialCompleted ? 'chip-green' : 'chip-red');
    byId('banner-sub').textContent = '账号 ' + (acc ? acc.accountName : state.selectedAccountId) +
      ' (ID:' + state.selectedAccountId + ') · 角色 ID:' + ch.characterId + ' · 职业 ' + ch.job + '/' + ch.growth;
    byId('banner-gold').textContent = fmtNum(ch.gold || 0);
    byId('banner-cash').textContent = fmtNum(acc ? acc.cashBalance : 0);
    byId('banner-mail').textContent = String(ch.pendingMail || 0);
    byId('qr-account').value = acc ? acc.accountName : '';
  }

  function renderAccounts() {
    const list = byId('account-list');
    clearEl(list);
    const q = (byId('account-search').value || '').trim().toLowerCase();
    const filtered = state.accounts.filter(function (a) {
      if (!q) return true;
      return String(a.accountId).includes(q) || (a.accountName || '').toLowerCase().includes(q);
    });
    byId('account-count').textContent = String(filtered.length);

    filtered.forEach(function (a) {
      const li = document.createElement('li');
      li.className = 'pick-item' + (a.accountId === state.selectedAccountId ? ' active' : '');
      const t = document.createElement('div'); t.className = 'pick-title';
      t.innerHTML = '<span>' + a.accountName + '</span><span class="badge-muted">' + a.characters + ' 角色</span>';
      const s = document.createElement('div'); s.className = 'pick-sub';
      s.textContent = 'ID:' + a.accountId + ' · 点券 ' + fmtNum(a.cashBalance);
      li.append(t, s);
      li.addEventListener('click', function () { selectAccount(a.accountId); });
      list.appendChild(li);
    });
  }

  function renderCharacters() {
    const list = byId('character-list');
    clearEl(list);
    const q = (byId('character-search').value || '').trim().toLowerCase();
    const filtered = state.characters.filter(function (c) {
      if (!q) return true;
      return String(c.characterId).includes(q) || (c.name || '').toLowerCase().includes(q);
    });
    byId('character-count').textContent = String(filtered.length);

    filtered.forEach(function (c) {
      const li = document.createElement('li');
      li.className = 'pick-item' + (c.characterId === state.selectedCharacterId ? ' active' : '');
      const t = document.createElement('div'); t.className = 'pick-title';
      const nm = document.createElement('span'); nm.textContent = c.name || ('#' + c.characterId);
      const lv = document.createElement('span'); lv.className = 'chip chip-gold'; lv.textContent = 'Lv.' + c.level;
      t.append(nm, lv);
      const s = document.createElement('div'); s.className = 'pick-sub';
      s.textContent = 'ID:' + c.characterId + ' · 金币 ' + fmtNum(c.gold) + (c.tutorialCompleted ? '' : ' · ⚠序章未完');
      li.append(t, s);
      li.addEventListener('click', function () { selectCharacter(c.characterId); });
      list.appendChild(li);
    });
  }

  async function selectAccount(accountId) {
    state.selectedAccountId = accountId;
    renderAccounts();
    try {
      state.characters = await req('GET', '/gm/characters?accountId=' + accountId);
      if (state.selectedCharacterId && !state.characters.some(function (c) { return c.characterId === state.selectedCharacterId; })) {
        state.selectedCharacterId = null;
        state.selectedChar = null;
      }
      if (!state.selectedCharacterId && state.characters.length) {
        state.selectedCharacterId = state.characters[0].characterId;
      }
      state.selectedChar = state.characters.find(function (c) { return c.characterId === state.selectedCharacterId; }) || null;
      renderCharacters();
      updateBanner();
      updateVisibility();
      await loadActiveTab();
    } catch (e) {
      toast('加载角色列表失败：' + e.message, 'err');
    }
  }

  async function selectCharacter(charId) {
    state.selectedCharacterId = charId;
    state.selectedChar = state.characters.find(function (c) { return c.characterId === charId; }) || null;
    renderCharacters();
    updateBanner();
    updateVisibility();
    await loadActiveTab();
  }

  async function loadActiveTab() {
    const t = state.activeTab;
    if (t === 'rules') return window.GM_RULES_TOOLS.loadRules();
    if (t === 'tools') { window.GM_RULES_TOOLS.renderCapabilities(); return; }
    if (!state.selectedAccountId || !state.selectedCharacterId) return;
    if (t === 'overview') return window.GM_OVERVIEW.load();
    if (t === 'inventory') return window.GM_INVENTORY.load();
    if (t === 'equipment') return window.GM_ITEMS.loadEquipment();
    if (t === 'stackables') return window.GM_ITEMS.loadStackables();
    if (t === 'weiyang') return window.GM_WEIYANG_CUBES.loadWeiyang();
    if (t === 'cubes') return window.GM_WEIYANG_CUBES.loadCubes();
    if (t === 'quests') return window.GM_QUESTS_MAIL.loadQuests();
    if (t === 'mail') return window.GM_QUESTS_MAIL.loadMail();
  }

  async function refreshSelected() {
    if (!state.selectedAccountId) return;
    state.accounts = await req('GET', '/gm/accounts');
    state.characters = await req('GET', '/gm/characters?accountId=' + state.selectedAccountId);
    state.selectedChar = state.characters.find(function (c) { return c.characterId === state.selectedCharacterId; }) || null;
    renderAccounts();
    renderCharacters();
    updateBanner();
    await loadActiveTab();
  }

  async function refreshAll() {
    try {
      const [caps, presets, accounts] = await Promise.all([
        req('GET', '/gm/capabilities'),
        req('GET', '/gm/local/presets').catch(function () { return null; }),
        req('GET', '/gm/accounts')
      ]);
      state.capabilities = caps;
      state.presets = presets;
      state.hasIcons = !!(caps && caps.icons);
      state.accounts = accounts || [];

      const pill = byId('runtime-pill');
      pill.textContent = '● 服务端在线';
      pill.classList.remove('offline');
      byId('server-meta').textContent = 'PVF 索引 ' + fmtNum(caps.indexItems || 0) + ' 条 · 图标表 ' +
        (caps.icons ? (caps.iconSheets + ' 张') : '未加载') + ' · Schema v' + (caps.schema || '?');

      window.GM_OVERVIEW.updateGradPreview();
      window.GM_RULES_TOOLS.renderCapabilities();

      if (!state.selectedAccountId && state.accounts.length) {
        state.selectedAccountId = state.accounts[0].accountId;
      }
      renderAccounts();
      if (state.selectedAccountId) {
        await selectAccount(state.selectedAccountId);
      } else {
        updateVisibility();
      }
    } catch (e) {
      const pill = byId('runtime-pill');
      pill.textContent = '● 连接失败';
      pill.classList.add('offline');
      byId('server-meta').textContent = '无法连接服务端：' + e.message;
      toast('连接服务端失败：' + e.message, 'err');
    }
  }

  function bindGlobal() {
    byId('tabbar').addEventListener('click', function (ev) {
      const btn = ev.target.closest('.tab');
      if (!btn) return;
      state.activeTab = btn.dataset.tab;
      byId('tabbar').querySelectorAll('.tab').forEach(function (t) {
        t.classList.toggle('active', t === btn);
      });
      updateVisibility();
      loadActiveTab();
    });

    byId('account-search').addEventListener('input', renderAccounts);
    byId('character-search').addEventListener('input', renderCharacters);
    byId('btn-global-refresh').addEventListener('click', refreshAll);
    byId('btn-reload-chars').addEventListener('click', function () {
      if (state.selectedAccountId) selectAccount(state.selectedAccountId);
    });

    // Register Account Modal
    byId('btn-open-register').addEventListener('click', function () {
      byId('reg-account').value = '';
      byId('reg-password').value = '';
      byId('modal-register').classList.remove('hidden');
      byId('reg-account').focus();
    });
    byId('btn-close-register').addEventListener('click', function () {
      byId('modal-register').classList.add('hidden');
    });
    byId('btn-reg-submit').addEventListener('click', async function () {
      try {
        const res = await req('POST', '/gm/local/accounts/register', {
          account: byId('reg-account').value.trim(),
          password: byId('reg-password').value
        });
        toast((res && res.message) || '账号注册成功！', 'ok');
        byId('modal-register').classList.add('hidden');
        await refreshAll();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-close-detail').addEventListener('click', closeModalDetail);
    byId('modal-detail').addEventListener('click', function (ev) {
      if (ev.target === byId('modal-detail')) closeModalDetail();
    });
  }

  document.addEventListener('DOMContentLoaded', function () {
    bindGlobal();
    window.GM_OVERVIEW.bind();
    window.GM_INVENTORY.bind();
    window.GM_ITEMS.bind();
    window.GM_WEIYANG_CUBES.bind();
    window.GM_QUESTS_MAIL.bind();
    window.GM_RULES_TOOLS.bind();
    refreshAll();
  });

  return { refreshAll, refreshSelected };
})();
