// Core API client, shared state, DOM helpers & toast system (CSP-safe)
window.GM = (function () {
  const state = {
    capabilities: null,
    presets: null,
    accounts: [],
    characters: [],
    selectedAccountId: null,
    selectedCharacterId: null,
    selectedChar: null,
    progression: null,
    revision: '',
    activeTab: 'overview',
    hasIcons: false,
    categories: null,
    eqBasket: [],
    eqCustomOptions: {},
    eqPage: 0,
    stPage: 0,
    weiyangCatalog: null,
    dropState: null,
    earlySkillRev: null,
    dungeonState: null,
    dungeonCatalog: null,
    activitiesView: null
  };

  function byId(id) { return document.getElementById(id); }

  function uuid() {
    if (window.crypto && typeof window.crypto.randomUUID === 'function') {
      return window.crypto.randomUUID();
    }
    return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, function (c) {
      const r = (Math.random() * 16) | 0;
      return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
    });
  }

  function toast(msg, type) {
    const host = byId('toast-host');
    if (!host) return;
    const el = document.createElement('div');
    el.className = 'toast ' + (type || 'ok');
    el.textContent = msg;
    host.appendChild(el);
    setTimeout(function () { el.remove(); }, 4200);
  }

  async function req(method, url, body) {
    const opts = { method: method, headers: {} };
    if (body !== undefined) {
      opts.headers['Content-Type'] = 'application/json';
      opts.body = JSON.stringify(body);
    }
    const resp = await fetch(url, opts);
    const text = await resp.text();
    let data = null;
    try { data = text ? JSON.parse(text) : null; } catch (_) { data = { raw: text }; }
    if (!resp.ok) {
      const errMsg = (data && (data.error || data.detail || data.title || data.message)) || ('HTTP ' + resp.status);
      throw new Error(errMsg);
    }
    return data;
  }

  function fmtNum(n) {
    if (n === null || n === undefined) return '0';
    return Number(n).toLocaleString('zh-CN');
  }

  const RARITY_NAMES = { 0: '普通', 1: '高级', 2: '稀有', 3: '神器', 4: '史诗', 5: '勇者', 6: '传说', 7: '神话', 8: '太初' };
  const SPACE_NAMES = { 0: '装备栏', 1: '背包/消耗', 2: '个人金库', 3: '已穿戴', 7: '装扮/其他', 12: '账号金库', 49: '个人金库2' };
  const AWAKEN_NAMES = { 0: '未觉醒', 1: '一次觉醒', 2: '二次觉醒', 3: '三次觉醒' };

  function makeIcon(itemId) {
    if (!state.hasIcons || !itemId) {
      const ph = document.createElement('div');
      ph.className = 'item-icon-placeholder';
      ph.textContent = '#';
      return ph;
    }
    const img = document.createElement('img');
    img.className = 'item-icon';
    img.loading = 'lazy';
    img.src = '/gm/items/' + encodeURIComponent(itemId) + '/icon';
    img.alt = '';
    img.addEventListener('error', function () {
      const ph = document.createElement('div');
      ph.className = 'item-icon-placeholder';
      ph.textContent = '#';
      img.replaceWith(ph);
    });
    return img;
  }

  function clearEl(el) {
    while (el && el.firstChild) el.removeChild(el.firstChild);
  }

  function showModalDetail(title, renderFn) {
    byId('detail-title').textContent = title;
    const body = byId('detail-body');
    clearEl(body);
    renderFn(body);
    byId('modal-detail').classList.remove('hidden');
  }

  function closeModalDetail() {
    byId('modal-detail').classList.add('hidden');
  }

  function needChar() {
    if (!state.selectedAccountId || !state.selectedCharacterId) {
      toast('请先在左侧选择一个账号和角色。', 'warn');
      return false;
    }
    return true;
  }

  async function refreshRevision() {
    if (!state.selectedAccountId || !state.selectedCharacterId) return '';
    try {
      const prog = await req('GET', '/gm/characters/' + state.selectedCharacterId + '/progression?accountId=' + state.selectedAccountId);
      state.progression = prog;
      if (prog && prog.revision) state.revision = prog.revision;
      return state.revision;
    } catch (_) {
      return state.revision;
    }
  }

  return {
    state,
    byId,
    uuid,
    toast,
    req,
    fmtNum,
    RARITY_NAMES,
    SPACE_NAMES,
    AWAKEN_NAMES,
    makeIcon,
    clearEl,
    showModalDetail,
    closeModalDetail,
    needChar,
    refreshRevision
  };
})();
