/* 启动器内置的独立 GM 窗口。所有数据通过专用 RPC 获取。 */
(function () {
  'use strict';
  if (location.hash !== '#gm') return;
  const $ = id => document.getElementById(id);
  const page = $('page-gm');
  // 仅保留最近浏览的数据，淘汰后仍可从后端或磁盘缓存重新读取。
  class RecentCache extends Map {
    constructor(limit) { super(); this.limit = limit; }
    get(key) {
      const value = super.get(key);
      if (super.has(key)) { super.delete(key); super.set(key, value); }
      return value;
    }
    set(key, value) {
      super.delete(key);
      super.set(key, value);
      while (this.size > this.limit) super.delete(this.keys().next().value);
      return this;
    }
  }
  const state = { ready: false, busy: false, root: '', account: 0, role: null, roles: [], profession: null, tab: 'character', page: 1, pageSize: 60, total: 0, basket: [], history: [], historySelected: new Set(), rows: [], headers: [], bag: [], bagKind: 'all', bagQuery: '', bagView: 'grid', bagPick: null, icons: new RecentCache(1024), iconToken: 0, catKey: '', filters: null, types: [], tryOn: [], appear: null, appearJob: '', appearPlaying: true, appearZoom: 2, appearToken: 0 };
  const awakeningNames = ['未觉醒', '一次觉醒', '二次觉醒', '三次觉醒'];
  const avatarParts = [['hair', '头部'], ['hat', '帽子'], ['face', '脸部'], ['breast', '胸部'], ['coat', '上衣'], ['waist', '腰带'], ['pants', '下装'], ['shoes', '鞋子'], ['skin', '皮肤'], ['weapon', '武器装扮'], ['aurora', '光环']];
  state.avatarPart = 'hair';
  state.avatarMode = 'single';
  state.avatarMember = null;
  state.avatarSetID = '';
  state.appearPanX = 0;
  state.appearPanY = 0;
  state.appearFit = true;
  state.appearAction = 'rest';
  const catalogTabs = ['equipment', 'items', 'pets', 'avatar'];
  state.quests = []; state.questSelected = new Set(); state.questPage = 1; state.questTarget = ''; state.questLoaded = false;
  state.materialDrafts = new Map();
  state.catalogRows = [];
  state.materialTarget = '';
  function node(tag, value, className) {
    const el = document.createElement(tag);
    if (value !== undefined) el.textContent = String(value);
    if (className) el.className = className;
    return el;
  }
  // 离线矢量图标：sprite 定义在 index.html 顶部，辅助函数在 icons.js。
  // 这里不用 <img src="x.svg"> 也不用图标字体 —— file:// 下只保证内嵌 <use> 一定可用。
  // 引用一律写全 '#i-close'：字面量能被 grep 到，也能被 ui_sprite_test.go 静态校验。
  const icoHTML = window.dfoIco.html;
  // 顶栏 toast：普通提示 3 秒后自动收起（有操作在跑时等它跑完），错误保留到点击关闭。
  let statusTimer = 0;
  function hideStatus() {
    if (state.busy) { statusTimer = setTimeout(hideStatus, 1000); return; }
    $('gmStatus').hidden = true;
  }
  function message(text, error = false) {
    const box = $('gmStatus');
    box.textContent = text;
    box.dataset.error = String(error);
    box.hidden = false;
    clearTimeout(statusTimer);
    if (!error) statusTimer = setTimeout(hideStatus, 3000);
  }
  $('gmStatus').onclick = () => { clearTimeout(statusTimer); $('gmStatus').hidden = true; };
	window.__dfol.on('gm.progress', progress => { if (state.busy && progress?.message) message(progress.message); });
  async function call(method, query = {}, body, previewID = '', catalogID = '') {
    const values = {};
    for (const [key, value] of Object.entries(query)) if (value !== '' && value !== undefined) values[key] = [String(value)];
    const result = await window.__dfol.call('gm.call', { method, query: values, body, preview_id: previewID, catalog_id: catalogID });
    if (result && result.error) throw new Error(result.error);
    return result;
  }
  async function run(fn) {
    if (state.busy) return;
    cancelStudioPreview();
    state.busy = true;
    updateCatalogSelection();
    // 只冻结按钮：输入框/下拉一旦 disabled，new FormData(form) 会**跳过**这些控件，
    // 于是"按名称搜索 / 按部位筛选 / 品质 / 等级 / 职业"全部静默失效
    // （左侧分类点了没反应就是这个原因）。
    const controls = [...page.querySelectorAll('button:not([data-preview-control])'), ...$('gmGlobalTarget').querySelectorAll('select, button'), $('gmStudioJob')].map(el => [el, el.disabled]);
    controls.forEach(([el]) => { el.disabled = true; });
    closeCustomSelect();
    page.setAttribute('aria-busy', 'true');
    message('正在读取或保存，请稍候…');
    try { await fn(); } catch (e) { message(e.message, true); $('gmPrepare').hidden = false; }
    finally {
      state.busy = false;
      controls.forEach(([el, disabled]) => { el.disabled = disabled; });
      // 背包刷新会新建角标，它们不在运行前的 controls 快照中，须恢复当前节点。
      for (const control of page.querySelectorAll('.gm-bag-action')) control.disabled = !state.role;
      for (const select of $('gmGlobalTarget').querySelectorAll('select')) syncCustomSelect(select);
      syncCustomSelect($('gmStudioJob'));
      page.removeAttribute('aria-busy');
      updatePager();
      $('gmStudioSend').disabled = !state.role || !state.tryOn.length;
      updateMaterialButtons();
      updateQuestControls();
      updateCatalogSelection();
    }
  }
  function targetText() { return state.role ? `${$('gmAccount').selectedOptions[0].textContent} / ${state.role.name}（角色 ${state.role.id}）` : '请先选择角色'; }
  function requireRole() { if (!state.account || !state.role) throw new Error('请先选择账号和角色'); }
  function syncRoleJobFilter() {
    const profession = state.role?.profession;
    const job = Number.isInteger(profession) ? jobs[profession]?.[0] : '';
    const select = $('gmFilter').elements.job;
    select.value = job ? `[${job}]` : '';
    syncCustomSelect(select);
  }
  function renderRoles() {
    const roleSelect = $('gmStudioRole');
    const placeholder = new Option(state.roles.length ? '请选择角色' : '当前账号暂无角色', '');
    placeholder.disabled = state.roles.length > 0;
    roleSelect.replaceChildren(placeholder);
    for (const role of state.roles) roleSelect.add(new Option(`${role.name} · Lv.${role.level} · ${role.class_name}`, String(role.id)));
    roleSelect.value = state.role ? String(state.role.id) : '';
    syncCustomSelect(roleSelect);
  }
  async function loadRoles() {
    resetCatalogSelection();
    state.appearToken++;
    studioAccepted = null;
    state.tryOn = []; state.avatarSetID = ''; state.appear = null; state.appearRole = '';
    resetStudioView();
    stopStudioTimers();
    $('gmStudioLayers').replaceChildren();
    state.role = null; state.roles = []; state.basket = []; state.history = []; state.historySelected.clear();
    if ($('gmHistoryDialog')?.open) $('gmHistoryDialog').close();
    syncRoleJobFilter();
    resetMaterials();
    resetQuests();
    $('gmTarget').textContent = '尚未选择角色';
    for (const id of ['gmLevelNow', 'gmGoldNow', 'gmCeraNow']) $(id).textContent = '尚未选择角色';
    state.profession = null;
    $('gmProfessionSummary').textContent = '选择角色后显示当前转职分支与觉醒阶段。';
    $('gmEquipmentStatus').textContent = '请先选择角色查看解锁状态。';
    state.rows = []; renderData(); renderBasket(); renderRoles();
    if (!state.account) { message('已连接存储，当前没有账号。'); return; }
    const result = await call('characters', { account: state.account });
    state.roles = result.characters || [];
    state.role = state.roles[0] || null;
    syncRoleJobFilter();
    state.page = 1;
    renderRoles(); renderBasket();
    if (!state.role) { message('当前账号还没有角色，请先在游戏中创建角色。'); return; }
    $('gmTarget').textContent = targetText();
    await showTab();
    message(`已自动选择第一个角色：${state.role.name}。`);
  }
  async function prepareConnection() {
    state.ready = false;
    $('gmPrepare').hidden = true;
    $('gmResourceStatus').textContent = '正在读取当前客户端资源…';
    $('gmResourceStatus').removeAttribute('title');
    message('正在读取当前客户端资源并连接存储，首次准备需要一些时间…');
    await connect(await call('prepare'));
  }
  async function connect(overview) {
    if (!overview) overview = await call('overview');
    state.root = overview.root;
    $('gmResourceStatus').textContent = overview.data_source === 'pvf'
      ? `PVF 直读 · ${Number(overview.items || 0).toLocaleString('zh-CN')} 件物品`
      : '旧目录兼容模式';
    $('gmResourceStatus').title = overview.data_source === 'pvf'
      ? `客户端资源：${overview.pvf_archive || ''}\n校验：${overview.pvf_checksum || ''}`
      : '';
    const select = $('gmAccount'); const old = state.account;
    select.replaceChildren(new Option('请选择账号', ''));
    for (const a of overview.accounts) select.add(new Option(`${a.username} · ${a.id}`, String(a.id)));
    // 把服务端已有的账号名报给启动器，首页「登录账号」的下拉才列得出这些旧账号。
    // 失败不提示：这份清单每次连接都会重报，而主窗口可能正在写同一份设置文件（那种冲突由
    // 后端"盘上基线变了就不写回"拦下，不会覆盖主窗口的改动）。
    window.__dfol.call('account.remember', { accounts: overview.accounts.map(a => a.username) }).catch(() => {});
    state.account = overview.accounts.some(a => a.id === old) ? old : (overview.accounts[0]?.id || 0);
    select.value = state.account ? String(state.account) : '';
    syncCustomSelect(select); // 账号下拉是运行时填充/赋值的，自绘按钮要跟着刷新
    state.types = overview.types || [];
    await loadRoles();
    state.ready = true;
    $('gmPrepare').hidden = true;
  }
  function renderStats(result) {
    const s = result.summary, role = result.character;
    state.role = { ...state.role, ...role };
    state.roles = state.roles.map(r => r.id === role.id ? { ...r, ...role } : r);
    renderRoles();
    $('gmLevelNow').textContent = `当前等级 ${s.level ?? '—'} · 经验 ${s.experience ?? '—'}`;
    $('gmGoldNow').textContent = `当前金币 ${role.gold ?? '—'}`;
    $('gmCeraNow').textContent = `账号点券 ${result.cera ?? '—'}`;
    // 输入框跟随角色当前等级，避免默认停在 1 让人误改。
    $('gmLevel').elements.value.value = String(Math.max(1, Number(s.level) || 1));
    $('gmTarget').textContent = targetText(); renderBasket();
  }
  async function showTab() {
    resetCatalogSelection();
    $('gmQuests').hidden = state.tab !== 'quests';
    $('gmDifficulty').hidden = state.tab !== 'difficulty';
	state.rows = []; renderData();
    for (const button of page.querySelectorAll('[data-gm-tab]')) button.classList.toggle('active', button.dataset.gmTab === state.tab);
    $('gmCharacter').hidden = state.tab !== 'character';
    $('gmCatalog').hidden = !catalogTabs.includes(state.tab);
    $('gmBag').hidden = state.tab !== 'bag';
    $('gmMaterials').hidden = state.tab !== 'materials';
    $('gmData').hidden = state.tab === 'difficulty' || state.tab === 'character' || state.tab === 'bag' || state.tab === 'materials' || state.tab === 'quests' || catalogTabs.includes(state.tab);
    // 发放清单只在用得到它的目录页签出现，其它页签把宽度还给内容。
    const showBasket = catalogTabs.includes(state.tab) && state.tab !== 'avatar';
    $('gmInspector').hidden = !showBasket;
    $('gmLayout').dataset.inspector = showBasket ? 'on' : 'off';
    setStudioVisible(state.tab === 'avatar');
    if (showBasket) setSelectValue($('gmDelivery'), state.tab === 'pets' || state.basket.some(needsPetDelivery) ? 'direct' : 'mail');
    if (state.tab === 'difficulty') { await window.__gmRules.show(); window.__gmDifficultyLive.show(); return; }
    if (catalogTabs.includes(state.tab)) { await loadCatalog(); return; }
    requireRole();
    if (state.tab === 'materials') { await loadMaterialView(); return; }
    if (state.tab === 'character' || state.tab === 'bag') {
      const result = await call('character', { id: state.role.id });
      renderStats(result);
      if (state.tab === 'character') {
        state.profession = null;
        $('gmProfessionSummary').textContent = '正在读取当前职业…';
        $('gmEquipmentStatus').textContent = '正在读取解锁状态…';
        const options = await call('character.options', { account: state.account, id: state.role.id });
        state.profession = { ...options, ...result.summary, account: state.account, character: state.role.id };
        const sp = (result.summary.skill_points || []).join(' / '), tp = (result.summary.technique_points || []).join(' / ');
        $('gmProfessionSummary').textContent = `${options.branch_names?.[result.summary.advancement] || '未转职'} · ${awakeningNames[result.summary.awakening] || '未知阶段'} · SP ${sp || '—'} · TP ${tp || '—'}`;
        $('gmEquipmentStatus').textContent = [[1, '辅助装备'], [2, '魔法石'], [16, '耳环']].map(([flag, label]) => `${label}：${options.equipment_slot_flags & flag ? '已开启' : '未开启'}`).join(' · ');
      }
      if (state.tab === 'bag') {
        const target = `${state.root}:${state.account}:${state.role.id}`;
        const previous = state.bagTarget === target && state.bagPick ? bagItemKey(state.bagPick) : '';
        state.bag = result.bag || [];
        state.bagTarget = target;
        state.bagPick = state.bag.find(it => bagItemKey(it) === previous) || null;
        renderBag();
      }
    } else if (state.tab === 'history') {
      const result = await call('history', { account: state.account });
      setData(['时间', '角色 ID', '原因', '流水号'], result.history.map(h => [new Date(h.at).toLocaleString(), h.character_id, h.reason, h.grant_id]));
    } else if (state.tab === 'quests') {
      await loadQuestView(); return;
    }
    message('数据已刷新。写入操作会检查游戏服务是否已停止。');
  }
  function resetMaterials() {
    state.materialDrafts.clear(); state.materialTarget = '';
    $('gmCrystalCards').replaceChildren(); $('gmSoulCards').replaceChildren();
    $('gmMaterialsStatus').textContent = '请选择角色后读取仓库。';
    $('gmSoulStorage').hidden = true;
  }
  function updateMaterialButtons() {
    for (const form of $('gmMaterials').querySelectorAll('form')) {
      const input = form.elements.amount;
      form.querySelector('button').disabled = state.busy || state.tab !== 'materials' || !input.validity.valid || Number(input.value) === Number(form.dataset.amount) || form.dataset.stale === 'true';
    }
  }
  async function loadMaterialView() {
    requireRole();
    const account = state.account, character = state.role.id, target = `${account}:${character}`;
    if (state.materialTarget !== target) resetMaterials();
    state.materialTarget = target;
    $('gmCrystalCards').replaceChildren(); $('gmSoulCards').replaceChildren();
    $('gmSoulStorage').hidden = true;
    $('gmMaterialsStatus').textContent = '正在读取服务器中的仓库数量…';
    let result;
    try { result = await call('materials', { account, id: character }); }
    catch (error) { $('gmMaterialsStatus').textContent = '读取失败，请点击刷新数量重试。'; throw error; }
    if (state.account !== account || state.role?.id !== character || state.tab !== 'materials') return;
    const items = (result.items || []).sort((a, b) => a.slot - b.slot);
    for (const item of items) {
      const form = node('form', undefined, 'gm-material-card'); form.dataset.amount = String(item.amount);
      const draft = state.materialDrafts.get(item.template), stale = draft && draft.expected !== item.amount;
      form.dataset.stale = String(!!stale);
      const head = node('div', undefined, 'gm-material-title'), icon = node('span', undefined, 'gm-material-icon');
      const image = node('img'); image.alt = ''; image.dataset.iconId = String(item.template);
      const cached = state.icons.get(item.template); if (cached) image.src = cached;
      icon.append(image); head.append(icon, node('h3', item.name));
      const label = node('label', '数量'), input = node('input');
      input.name = 'amount'; input.type = 'number'; input.min = '0'; input.max = '4294967295'; input.step = '1'; input.required = true;
      input.value = draft ? draft.value : String(item.amount);
      input.setAttribute('aria-label', `${item.name}数量`); label.append(input);
      const note = node('p', stale ? `服务器数量已变为 ${item.amount.toLocaleString()}，请刷新后重新修改。` : `当前数量：${item.amount.toLocaleString()}`, 'gm-note');
      const save = node('button', '保存数量', 'btn btn-blue'); save.type = 'submit';
      input.oninput = () => {
        if (input.value !== '' && Number(input.value) === item.amount) state.materialDrafts.delete(item.template);
        else state.materialDrafts.set(item.template, { value: input.value, expected: draft?.expected ?? item.amount });
        updateMaterialButtons();
      };
      form.onsubmit = onMutation(async () => {
        if (state.busy) return;
        if (state.account !== account || state.role?.id !== character) throw new Error('当前角色已切换，请重新读取仓库');
        const amount = Number(input.value);
        if (!input.validity.valid || !Number.isInteger(amount) || amount < 0 || amount > 4294967295) throw new Error('请输入 0 至 4294967295 的整数数量');
        if (amount === item.amount) { message('数量没有变化。'); return; }
        await mutate('manage', { account, character, action: 'materials.set', template: item.template, amount, expected_amount: draft?.expected ?? item.amount, reason: 'GM 修改晶体仓库数量' }, `${item.name}\n当前数量：${item.amount.toLocaleString()}\n修改为：${amount.toLocaleString()}\n\n同账号所有角色共享；这是设置总数，不是追加数量。`);
      });
      form.append(head, label, note, save);
      (item.slot >= 363 && item.slot <= 368 ? $('gmCrystalCards') : $('gmSoulCards')).append(form);
    }
    $('gmSoulStorage').hidden = !$('gmSoulCards').childElementCount;
    $('gmMaterialsStatus').textContent = items.length ? '数量已从服务器读取。每张卡片单独保存，其他未保存的输入会保留。' : '当前仓库没有可显示的材料。';
    updateMaterialButtons();
    void loadRowIcons(items.map(item => ({ id: item.template })));
  }
  $('gmMaterialsRefresh').onclick = () => run(async () => { resetMaterials(); await loadMaterialView(); });
  const questGrades = { '[epic]': '主线', '[normal]': '普通', '[repeat]': '重复', '[daily]': '每日', '[event]': '活动', '[achievement]': '成就', '[urgent]': '紧急', '[limited]': '限定', '[system]': '系统', '[tutorial]': '引导', '[awakening]': '觉醒', '[job]': '转职', '[episode]': '外传', '[title]': '称号', '[side]': '支线', '[automission]': '自动任务', '[mission]': '使命', '[common unique]': '普通特殊任务', '[dungeon and life normal]': '地下城与生活普通任务', '[dungeon and life]': '地下城与生活', '[guide]': '引导', '[hidden]': '隐藏', '[special]': '特殊', '[adventure guide]': '冒险引导', '[lvacc]': '等级成长', '[daily mission]': '每日使命', '[normaly repeat]': '普通重复任务', '[arad odyssey]': '阿拉德奥德赛', '[invisible]': '隐藏记录', '[daily random]': '每日随机', '[proof]': '证明' };
  const questStatuses = { accepted: '进行中', ready: '可交付', completed: '已完成' };
  function resetQuests() {
    state.quests = []; state.questSelected.clear(); state.questPage = 1; state.questTarget = ''; state.questLoaded = false;
    $('gmQuestRows').replaceChildren(); $('gmQuestNotice').textContent = '请选择角色后读取任务。';
    updateQuestControls();
  }
  function filteredQuests() {
    const status = $('gmQuestStatus').value, grade = $('gmQuestGrade').value;
    // 与目录搜索、背包筛选同一套语义（后端 gm/cmd/gmtool/itemquery.go、前端 textMatchesQuery）：
    // 不含 '*' 是子串，含 '*' 时 '*' 匹配任意长度且两端锚定，只有 '*' 等于没筛选。
    const query = $('gmQuestSearch').value;
    return state.quests.filter(q => textMatchesQuery(query, [q.id, q.name]) && (!grade || q.grade === grade) && (status === 'all' || (status === 'active' ? q.status === 'accepted' || q.status === 'ready' : q.status === status)));
  }
  function questPageRows() { return filteredQuests().slice((state.questPage - 1) * 20, state.questPage * 20); }
  function updateQuestControls() {
    const total = filteredQuests().length, pages = Math.max(1, Math.ceil(total / 20));
    const available = !state.busy && state.questLoaded && state.tab === 'quests' && state.questTarget === `${state.account}:${state.role?.id}`;
    const selected = state.quests.filter(q => state.questSelected.has(q.id));
    $('gmQuestPrev').disabled = !available || state.questPage <= 1;
    $('gmQuestNext').disabled = !available || state.questPage >= pages;
    $('gmQuestSelectPage').disabled = !available || !questPageRows().some(q => q.can_modify);
    $('gmQuestClearSelection').disabled = !available || !selected.length;
    for (const id of ['gmQuestBatchReady', 'gmQuestBatchComplete']) $(id).disabled = !available || !selected.length || selected.length > 100 || selected.some(q => !q.can_modify);
    for (const el of $('gmQuestRows').querySelectorAll('[data-quest-enabled]')) el.disabled = !available || el.dataset.questEnabled !== 'true';
    $('gmQuestPage').textContent = `${total} 项 · 第 ${state.questPage} / ${pages} 页 · 已选 ${selected.length} 项（最多 100 项）`;
  }
  async function loadQuestView() {
    requireRole();
    const account = state.account, character = state.role.id, target = `${account}:${character}`;
    if (state.questTarget !== target) {
      resetQuests(); $('gmQuestSearch').value = ''; $('gmQuestStatus').value = 'active'; $('gmQuestGrade').value = '';
    }
    state.questTarget = target; state.questLoaded = false; state.questSelected.clear(); state.quests = [];
    $('gmQuestRows').replaceChildren(); $('gmQuestNotice').textContent = '正在读取角色任务…';
    try {
      const result = await call('quests', { account, id: character });
      if (state.account !== account || state.role?.id !== character || state.tab !== 'quests') return;
      state.quests = result.quests || []; state.questRevision = result.revision; state.questLoaded = true;
      const select = $('gmQuestGrade'), old = select.value;
      select.replaceChildren(new Option('全部类型', ''));
      for (const grade of [...new Set(state.quests.map(q => q.grade))].filter(Boolean).sort()) select.add(new Option(questGrades[grade] || '其他', grade));
      if ([...select.options].some(o => o.value === old)) select.value = old;
      syncCustomSelect(select); syncCustomSelect($('gmQuestStatus'));
      $('gmQuestNotice').textContent = result.warning || '已读取角色任务。勾选支持修改的任务可批量操作，所有修改均记录审计。';
      renderQuests(); message('任务已刷新。');
    } catch (error) { $('gmQuestNotice').textContent = '任务读取失败，请点击刷新任务重试。'; throw error; }
  }
  function renderQuests() {
    state.questPage = Math.min(state.questPage, Math.max(1, Math.ceil(filteredQuests().length / 20)));
    const body = $('gmQuestRows'); body.replaceChildren();
    for (const q of questPageRows()) {
      const row = node('tr'), checkCell = node('td'), check = node('input');
      check.type = 'checkbox'; check.checked = state.questSelected.has(q.id); check.dataset.questEnabled = String(q.can_modify);
      check.setAttribute('aria-label', `选择任务 ${q.name}`);
      check.onchange = () => {
        if (state.busy || !q.can_modify) { check.checked = state.questSelected.has(q.id); return; }
        if (check.checked && state.questSelected.size >= 100) { check.checked = false; message('单次最多选择 100 个任务。', true); return; }
        if (check.checked) state.questSelected.add(q.id); else state.questSelected.delete(q.id);
        updateQuestControls();
      };
      checkCell.append(check);
      const title = node('td'); title.append(node('strong', q.name), node('small', `#${q.id} · Lv.${q.level} · ${questGrades[q.grade] || q.grade || '未标注类型'}`, 'gm-note'));
      const status = node('td'); status.append(node('span', questStatuses[q.status] || q.status, `gm-quest-status ${q.status === 'ready' ? 'is-ready' : ''}`));
      const detailCell = node('td'), details = node('details'); details.append(node('summary', '查看详情'));
      for (const [label, text] of [['任务说明', q.description], ['完成条件', q.condition], ['交付说明', q.solve]]) if (text) details.append(node('p', `${label}：${text}`));
      if (!q.description && !q.condition && !q.solve) details.append(node('p', '当前文本表未提供任务说明。'));
      details.append(node('p', q.prerequisites?.length ? '前置条件：组内全部完成，多组满足其中一组即可。' : '无前置任务。'));
      for (const [index, group] of (q.prerequisites || []).entries()) details.append(node('p', `第 ${index + 1} 组：\n` + group.map(pre => `${pre.completed ? '已完成' : '未完成'} · ${pre.name}（${pre.id}）`).join('\n')));
      if (q.blocked) details.append(node('p', q.blocked, 'gm-quest-warning'));
      detailCell.append(details);
      const actions = node('td'), buttons = node('div', undefined, 'gm-quest-row-actions');
      if (q.status !== 'completed') {
        for (const [action, label, enabled] of [['quests.ready', '标记可交', q.can_modify && q.status !== 'ready'], ['quests.abandon', '放弃', q.can_abandon], ['quests.complete', '完成（无奖励）', q.can_modify], ['quests.prerequisites', '追溯前置完成', q.can_trace]]) {
          const button = node('button', label, 'btn'); button.dataset.questEnabled = String(!!enabled);
          button.onclick = onMutation(() => manageQuests(action, [q.id])); buttons.append(button);
        }
      } else buttons.append(node('span', '已完成', 'gm-note'));
      actions.append(buttons); row.append(checkCell, title, status, node('td', q.progress), detailCell, actions); body.append(row);
    }
    if (!body.childElementCount) emptyRow(body, 6, state.quests.length ? '没有符合筛选条件的任务。' : '该角色暂无任务记录。');
    updateQuestControls();
  }
  async function manageQuests(action, ids) {
    if (state.busy || !state.questLoaded) return;
    requireRole();
    const account = state.account, character = state.role.id;
    if (state.questTarget !== `${account}:${character}`) throw new Error('角色已切换，请刷新任务');
    const quests = [...new Set(ids)], selected = quests.map(id => state.quests.find(q => q.id === id));
    if (!quests.length || quests.length > 100 || selected.some(q => !q)) throw new Error('请选择 1 至 100 个有效任务');
    let plan;
    if (action === 'quests.prerequisites') {
      await run(async () => { plan = await call('quests.prerequisites.preview', { account, id: character, quest: quests[0] }); });
      if (!plan) return;
      if (!plan.quests.length) { message('该任务的前置条件已满足，无需修改。'); return; }
      if (state.account !== account || state.role?.id !== character) throw new Error('角色已切换，请重新预览');
      const names = new Map(state.quests.map(q => [q.id, q.name]));
      for (const q of state.quests) for (const group of q.prerequisites || []) for (const pre of group) names.set(pre.id, pre.name);
      await mutate('manage', { account, character, action, quests, plan: plan.signature, reason: 'GM 追溯完成任务前置' }, `目标：${selected[0].name}\n将完成以下 ${plan.quests.length} 个前置任务：\n${plan.quests.map(id => `${names.get(id) || '任务'}（${id}）`).join('\n')}\n\n不完成目标任务，不发放经验、物品或功能解锁奖励。重新选角后生效。`);
      return;
    }
    const label = { 'quests.ready': '标记可交', 'quests.abandon': '放弃任务', 'quests.complete': '完成（无奖励）' }[action];
    if (!label || selected.some(q => !(action === 'quests.abandon' ? q.can_abandon : q.can_modify))) throw new Error('所选任务不支持此操作，请刷新任务');
    await mutate('manage', { account, character, action, quests, revision: state.questRevision, reason: `GM 任务管理：${label}` }, `${label}\n${selected.map(q => `${q.name}（${q.id}）`).join('\n')}\n\n整组提交，失败时全部撤销。${action === 'quests.ready' ? '不立即发奖；可进入游戏正常交付。' : action === 'quests.abandon' ? '删除接取记录，重新接取需满足游戏条件。' : '不发放经验、物品或功能解锁奖励。'}重新选角后生效。`);
  }
  $('gmQuestsRefresh').onclick = () => run(loadQuestView);
  for (const id of ['gmQuestStatus', 'gmQuestGrade']) $(id).onchange = () => { state.questPage = 1; state.questSelected.clear(); renderQuests(); };
  $('gmQuestSearch').oninput = () => { state.questPage = 1; state.questSelected.clear(); renderQuests(); };
  $('gmQuestSelectPage').onclick = () => { if (state.busy) return; for (const q of questPageRows()) if (q.can_modify && state.questSelected.size < 100) state.questSelected.add(q.id); renderQuests(); };
  $('gmQuestClearSelection').onclick = () => { state.questSelected.clear(); renderQuests(); };
  $('gmQuestPrev').onclick = () => { if (state.questPage > 1) state.questPage--; renderQuests(); };
  $('gmQuestNext').onclick = () => { state.questPage++; renderQuests(); };
  $('gmQuestBatchReady').onclick = onMutation(() => manageQuests('quests.ready', [...state.questSelected]));
  $('gmQuestBatchComplete').onclick = onMutation(() => manageQuests('quests.complete', [...state.questSelected]));
  function setData(headers, rows) { state.headers = headers; state.rows = rows; $('gmDataSearch').value = ''; renderData(); }
  function renderData() {
    const head = node('tr'); state.headers.forEach(h => head.append(node('th', h))); $('gmDataHead').replaceChildren(head);
    const body = $('gmDataBody'); body.replaceChildren();
    // 记录筛选与其它搜索框同一套语义：'*' 通配、大小写不敏感、只有 '*' 等于没筛选
    // （见 textMatchesQuery 与后端 gm/cmd/gmtool/itemquery.go，不另立一套）。
    const search = $('gmDataSearch').value;
    for (const row of state.rows.filter(r => textMatchesQuery(search, r))) {
      const tr = node('tr'); row.forEach(v => tr.append(node('td', v))); body.append(tr);
    }
    if (!body.childElementCount) emptyRow(body, state.headers.length || 1, '没有符合条件的记录');
  }
  // 品质编号沿用源物品数据；史诗（4）为金黄色，传说（6）为橙色。
  // 物品的 rarity 可能是 -1（目录未给出品质），此时不加类名，保持默认色。
  const rarityClasses = ['gm-rar-0', 'gm-rar-1', 'gm-rar-2', 'gm-rar-3', 'gm-rar-4', 'gm-rar-5', 'gm-rar-6', 'gm-rar-7', 'gm-rar-8'];
  function rarityClass(rarity) { return rarityClasses[rarity] || ''; }

  function emptyRow(body, span, text) { const tr = node('tr'), td = node('td', text, 'gm-empty'); td.colSpan = span; tr.append(td); body.append(tr); }
  // ---- 自绘下拉 ----
  // 原生 <select> 的展开列表由浏览器绘制，网页无法自定义（改样式只能改到收起来的那块）。
  // 这里换成「按钮 + listbox」，但**原生 select 仍留在表单里**（只做视觉隐藏），
  // 于是 FormData、form.elements.x.value、change 事件全部照旧——
  // 这一点很关键：被 disabled 或被移出表单的空间会让筛选条件静默消失。
  const customSelects = new Map();
  let openSelectUI = null;

  function selectText(select) { const option = select.selectedOptions[0]; return option ? option.textContent : ''; }

  function syncCustomSelect(select) {
    const ui = customSelects.get(select);
    if (!ui) return;
    const text = selectText(select);
    ui.label.textContent = text;
    ui.button.title = text;
    ui.button.disabled = select.disabled;
    if (ui.panel) {
      for (const item of ui.panel.children) {
        const on = item.dataset.value === select.value;
        item.classList.toggle('selected', on);
        item.setAttribute('aria-selected', String(on));
      }
    }
  }
  function syncAllCustomSelects() { for (const select of customSelects.keys()) syncCustomSelect(select); }
  // 代码里改下拉值时要走这个，否则自绘按钮上的文字不会跟着变。
  function setSelectValue(select, value) { select.value = value; syncCustomSelect(select); }

  function closeCustomSelect() {
    if (!openSelectUI) return;
    const { ui } = openSelectUI;
    ui.panel?.remove();
    ui.panel = null;
    ui.active = -1;
    ui.button.setAttribute('aria-expanded', 'false');
    openSelectUI = null;
  }

  function markActive(ui) {
    for (const [i, item] of [...ui.panel.children].entries()) item.classList.toggle('active', i === ui.active);
    const item = ui.panel.children[ui.active];
    if (item) {
      // 手动算 scrollTop，不用 scrollIntoView：后者会连带滚动外层容器，
      // 触发 window 的 scroll 监听，把面板自己关掉。
      const top = item.offsetTop, bottom = top + item.offsetHeight;
      if (top < ui.panel.scrollTop) ui.panel.scrollTop = top;
      else if (bottom > ui.panel.scrollTop + ui.panel.clientHeight) ui.panel.scrollTop = bottom - ui.panel.clientHeight;
    }
    if (ui.active >= 0) ui.button.setAttribute('aria-activedescendant', ui.panel.children[ui.active]?.id || '');
  }

  function pickCustomOption(select, value) {
    closeCustomSelect();
    if (select.value === value) return;
    const option = [...select.options].find(o => o.value === value);
    if (!option || option.disabled) return; // 技能觉醒那些"等级不够"的选项不许选
    select.value = value;
    syncCustomSelect(select);
    // 让原有的 onchange / onsubmit 逻辑完全不用改。
    select.dispatchEvent(new Event('change', { bubbles: true }));
  }

  function openCustomSelect(select) {
    const ui = customSelects.get(select);
    if (!ui || select.disabled) return;
    closeCustomSelect();
    const rect = ui.button.getBoundingClientRect();
    const width = Math.max(rect.width, 140);
    const panel = node('div', undefined, 'gm-select-panel');
    panel.id = 'gm-select-panel';
    panel.setAttribute('role', 'listbox');
    [...select.options].forEach((option, index) => {
      const item = node('div', option.textContent, 'gm-select-option');
      item.id = `gm-select-option-${ui.seq}-${index}`;
      item.dataset.value = option.value;
      item.setAttribute('role', 'option');
      const on = option.value === select.value;
      item.classList.toggle('selected', on);
      item.classList.toggle('disabled', option.disabled);
      item.setAttribute('aria-selected', String(on));
      item.setAttribute('aria-disabled', String(Boolean(option.disabled)));
      item.onmousedown = event => event.preventDefault(); // 别让焦点离开按钮
      item.onclick = event => { event.stopPropagation(); if (!option.disabled) pickCustomOption(select, option.value); };
      item.onmouseenter = () => { ui.active = index; markActive(ui); };
      panel.append(item);
    });
    panel.style.left = `${Math.max(6, Math.min(rect.left, window.innerWidth - width - 10))}px`;
    panel.style.top = `${rect.bottom + 4}px`;
    panel.style.minWidth = `${width}px`;
    // 对话框（<dialog>）在顶层绘制，面板必须挂进同一个顶层，否则会被对话框盖住。
    (select.closest('dialog[open]') || document.body).append(panel);
    ui.panel = panel;
    ui.active = Math.max(0, [...select.options].findIndex(o => o.value === select.value));
    markActive(ui);
    ui.button.setAttribute('aria-expanded', 'true');
    const height = panel.offsetHeight;
    if (rect.bottom + 4 + height > window.innerHeight && rect.top - 4 - height > 0) {
      panel.style.top = `${rect.top - 4 - height}px`;
    }
    openSelectUI = { select, ui };
  }

  function onCustomSelectKey(event, select) {
    const ui = customSelects.get(select);
    if (!ui) return;
    const count = select.options.length;
    if (event.key === 'Escape') { closeCustomSelect(); return; }
    if (event.key === 'Tab') { closeCustomSelect(); return; } // 焦点移走就收起来（代替原来的 blur 关闭）
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp' && event.key !== 'Enter' && event.key !== ' ') return;
    event.preventDefault();
    if (!ui.panel) { openCustomSelect(select); return; }
    if (event.key === 'Enter' || event.key === ' ') {
      const item = ui.panel.children[ui.active];
      if (item) pickCustomOption(select, item.dataset.value);
      return;
    }
    ui.active = (ui.active + (event.key === 'ArrowUp' ? -1 : 1) + count) % count;
    markActive(ui);
  }

  function initCustomSelects() {
    let seq = 0;
    for (const select of document.querySelectorAll('#page-gm select, #gmGlobalTarget select')) {
      if (customSelects.has(select)) continue;
      // 单个下拉出问题不能拖垮整段初始化：否则后面的（包括筛选监听）全都不会挂上。
      try {
        const wrap = node('span', undefined, 'gm-select');
        wrap.dataset.field = select.name || select.id || '';
        wrap.hidden = select.hidden;
        select.parentNode.insertBefore(wrap, select);
        wrap.append(select);
        select.classList.add('gm-select-native');
        select.tabIndex = -1;
        select.setAttribute('aria-hidden', 'true');
        const button = node('button', undefined, 'gm-select-btn');
        button.type = 'button';
        button.setAttribute('role', 'combobox');
        const accessibleName = select.getAttribute('aria-label') || [...select.labels].map(label => label.textContent.trim()).join(' ');
        if (accessibleName) button.setAttribute('aria-label', accessibleName);
        button.setAttribute('aria-haspopup', 'listbox');
        button.setAttribute('aria-expanded', 'false');
        const label = node('span', undefined, 'gm-select-label');
        button.append(label, node('span', undefined, 'gm-select-caret'));
        wrap.append(button);
        const ui = { wrap, button, label, panel: null, active: -1, seq: seq++ };
        customSelects.set(select, ui);
        button.onclick = event => {
          event.stopPropagation();
          if (openSelectUI && openSelectUI.select === select) closeCustomSelect();
          else openCustomSelect(select);
        };
        button.onkeydown = event => onCustomSelectKey(event, select);
        // 这里**不能**在 blur 时关面板：点选项的顺序是 mousedown → 按钮失焦 → mouseup → click，
        // 一旦在 blur 里把面板移除，mouseup 就落在已消失的元素上，click 根本不会产生，
        // 表现为"选了又回到默认值"。关闭交给：点面板外、Esc、Tab、选中、滚动/缩放。
        syncCustomSelect(select);
      } catch (e) {
        console.warn('自绘下拉初始化失败，该下拉保持原生样式：', select.name || select.id, e);
      }
    }
    document.addEventListener('click', closeCustomSelect);
    // 详情卡：页面/容器滚动后位置会错位，直接收起；卡片自己滚动不算。
    document.addEventListener('click', event => {
      // 点在卡片内部不算"点外面"（卡片现在可交互，比如拖动滚动条）
      if (detailCard && detailCard.contains(event.target)) return;
      hideDetailCard();
    });
    window.addEventListener('scroll', event => { if (!(event.target instanceof Node) || !detailCard?.contains(event.target)) hideDetailCard(); }, true);
    window.addEventListener('resize', closeCustomSelect);
    // 页面/容器滚动时面板会跟着错位，所以要关掉；但**面板自己滚动不算**——
    // scroll 事件在捕获阶段一样会冒到 window，不排除的话列表一长、一滚滚轮就自己关了。
    window.addEventListener('scroll', event => {
      if (openSelectUI && event.target === openSelectUI.ui.panel) return;
      closeCustomSelect();
    }, true);
  }


  // ---- 背包装备：图标网格 / 列表 + 分类筛选 + 详情 ----
  function bagItemKey(it) {
    return `${it.collection}:${it.space}:${it.slot}:${it.group}:${it.template}`;
  }
  function bagSlotText(it) {
    if (it.worn) return `穿戴 ${it.slot}${it.group === 1 ? '（外观层）' : ''}`;
    if (it.space === 1) return `时装 ${it.slot}`;
    if (it.space === 7) return `宠物 ${it.slot}`;
    return `背包 ${it.slot}`;
  }
  // 一件物品可能同时属于多个分类（例如既"穿戴中"又是"装备"）。
  // "其它装备" 是装备部位表不全时的占位分类，直接并入"装备"，免得 chips 里多一个怪名字。
  function bagKeys(it) {
    const keys = [];
    if (it.worn) keys.push('已穿戴');
    if (it.space === 1) keys.push('时装');
    else if (it.space === 7) keys.push('宠物');
    if (it.kind === 'equipment') keys.push('装备');
    if (it.type_label && it.type_label !== '其它装备') keys.push(it.type_label);
    if (!keys.length) keys.push('其它');
    return keys;
  }
  // wildcardMatch / textMatchesQuery 与后端 itemquery.go 是同一套搜索语义（本地筛选用）：
  // 不含 '*' 时是大小写不敏感的子串；含 '*' 时 '*' 匹配任意长度、模式两端锚定；
  // 只有 '*'（或 '**'）等于没给关键字。逐 UTF-16 码元比较，汉字与 emoji 都不会被误配。
  function wildcardMatch(pattern, text) {
    let pi = 0, si = 0, star = -1, mark = 0;
    while (si < text.length) {
      if (pi < pattern.length && pattern[pi] === '*') { star = pi; mark = si; pi++; }
      else if (pi < pattern.length && pattern[pi] === text[si]) { pi++; si++; }
      else if (star >= 0) { mark++; pi = star + 1; si = mark; }
      else return false;
    }
    while (pi < pattern.length && pattern[pi] === '*') pi++;
    return pi === pattern.length;
  }
  function textMatchesQuery(raw, parts) {
    const q = raw.trim();
    if (!q || q.replace(/\*/g, '') === '') return true;
    const wildcard = q.includes('*');
    const needle = q.toLowerCase();
    return parts.some(part => {
      const text = String(part == null ? '' : part).toLowerCase();
      return wildcard ? wildcardMatch(needle, text) : text.includes(needle);
    });
  }
  function bagFiltered() {
    return state.bag.filter(it => {
      if (state.bagKind !== 'all' && !bagKeys(it).includes(state.bagKind)) return false;
      // 背包筛选也支持 '*'：与目录搜索同一套语义，免得同一个星号在两个框里表现不一样。
      return textMatchesQuery(state.bagQuery, [it.name, it.template]);
    });
  }
  function renderBag() {
    renderBagChips();
    renderBagBody();
    renderBagDetail();
    loadBagIcons();
  }
  function renderBagChips() {
    const box = $('gmBagChips'); box.replaceChildren();
    const counts = new Map();
    for (const it of state.bag) for (const k of bagKeys(it)) counts.set(k, (counts.get(k) || 0) + 1);
    const items = [['all', '全部', state.bag.length], ...[...counts.entries()].sort((a, b) => b[1] - a[1]).map(([k, n]) => [k, k, n])];
    for (const [key, label, n] of items) {
      const chip = node('button', `${label} ${n}`, 'gm-chip' + (state.bagKind === key ? ' active' : ''));
      chip.type = 'button';
      chip.onclick = () => { state.bagKind = key; renderBag(); };
      box.append(chip);
    }
  }
  function bagIconBox(it) {
    const box = node('span', undefined, 'gm-tile-icon');
    const img = node('img'); img.alt = ''; img.dataset.iconId = String(it.template);
    const cached = state.icons.get(it.template);
    if (cached) img.src = cached;
    box.append(img);
    if (it.count > 1) box.append(node('span', it.count, 'gm-tile-count'));
    return box;
  }
  function renderBagBody() {
    const box = $('gmBagGrid'); box.replaceChildren();
    // 列表要重建了：先收掉悬停卡，避免卡片挂在已经不在文档里的旧节点上（看起来像"卡住不消失"）。
    hideDetailCard();
    const list = bagFiltered();
    if (!list.length) { box.append(node('p', '没有符合条件的物品', 'gm-note gm-empty')); return; }
    if (state.bagView === 'list') {
      const table = node('table', undefined, 'gm-table');
      const head = node('tr'); ['图标', '位置', '物品 ID', '名称', '分类', '品质', '数量', '操作'].forEach(h => head.append(node('th', h)));
      const thead = node('thead'); thead.append(head); table.append(thead);
      const tbody = node('tbody');
      for (const it of list) {
        const tr = node('tr');
        // 图标列同时充当悬停详情卡的唯一触发点（点击整行仍是选中到右侧面板）。
        tr.append(bindIconDetail(catalogIconCell(it.template), it.template));
        [bagSlotText(it), it.template, it.name, it.type_label || it.kind || '—', it.rarity_label || '—', it.count].forEach(v => tr.append(node('td', v)));
        const actions = node('td'); actions.append(bagItemActions(it)); tr.append(actions);
        tr.onclick = () => { state.bagPick = it; renderBagDetail(); };
        tr.style.cursor = 'pointer';
        tbody.append(tr);
      }
      table.append(tbody);
      box.append(table);
      return;
    }
    const grid = node('div', undefined, 'gm-tiles');
    for (const it of list) {
      const tile = node('div', undefined, 'gm-tile' + (state.bagPick && bagItemKey(state.bagPick) === bagItemKey(it) ? ' active' : ''));
      const select = node('button', undefined, 'gm-tile-select'); select.type = 'button';
      // 不再用原生 title：悬停详情卡信息更全，两个提示会打架。
      // 悬停只绑在图标块上（44×44 的 gm-tile-icon），名字与数量区域不再触发。
      select.append(bindIconDetail(bagIconBox(it), it.template), node('span', it.name, 'gm-tile-name ' + rarityClass(it.rarity)));
      select.onclick = () => { if (!state.busy) { state.bagPick = it; renderBagBody(); renderBagDetail(); } };
      tile.append(select, bagItemActions(it));
      grid.append(tile);
    }
    box.append(grid);
  }
  function renderBagDetail() {
    const box = $('gmBagDetail'); box.replaceChildren();
    const it = state.bagPick;
    if (!it) { box.append(node('p', '选择一件物品查看详情。', 'gm-note')); return; }
    const heading = node('div', undefined, 'gm-bag-detail-heading');
    const img = node('img'); img.className = 'gm-detail-icon'; img.alt = ''; img.dataset.iconId = String(it.template);
    const cached = state.icons.get(it.template);
    if (cached) img.src = cached;
    heading.append(img, node('h2', it.name, rarityClass(it.rarity)));
    box.append(heading);
    const dl = node('dl', undefined, 'gm-detail-list');
    for (const [k, v] of [['物品 ID', it.template], ['数量', it.count], ['位置', bagSlotText(it)], ['分类', it.type_label || it.kind || '—'], ['品质', it.rarity_label || '—'], ['等级', it.level ? it.level : '—']]) dl.append(node('dt', k), node('dd', v));
    box.append(dl);
    const copy = node('button', '复制物品 ID', 'btn gm-copy-item-id');
    copy.type = 'button';
    copy.setAttribute('aria-label', `复制${it.name}的物品 ID：${it.template}`);
    copy.onclick = async () => {
      copy.disabled = true;
      try {
        await navigator.clipboard.writeText(String(it.template));
        copy.textContent = '已复制物品 ID';
        message(`已复制物品 ID：${it.template}`);
      } catch (error) {
        message('复制失败，请选中卡片中的物品 ID 手动复制。', true);
      } finally { copy.disabled = false; }
    };
    box.append(copy);
  }

  function bagItemActions(it) {
    const controls = node('div', undefined, 'gm-bag-actions');
    if (!it.revision || !it.collection) return controls;
    const account = state.account, character = state.role.id, root = state.root;
    const request = action => {
      if (state.account !== account || state.role?.id !== character || state.root !== root) throw new Error('当前角色已切换，请重新读取背包');
      return { account, character, action, collection: it.collection, space: it.space, slot: it.slot, group: it.group, template: it.template, revision: it.revision, expected_amount: it.count, reason: action === 'inventory.amount' ? 'GM 修改背包物品数量' : 'GM 删除背包物品' };
    };
    // Lucide 图标来自 Iconify；只使用固定路径，不注入物品名称或其它动态 HTML。
    const paths = {
      edit: 'M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497zM15 5l4 4',
      delete: 'M10 11v6m4-6v6m5-11v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6M3 6h18M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2'
    };
    const button = (kind, label, action) => {
      const control = node('button', undefined, 'gm-bag-action gm-bag-action-' + kind);
      control.type = 'button'; control.title = label; control.disabled = state.busy;
      control.setAttribute('aria-label', `${label}：${it.name}`);
      const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      svg.setAttribute('viewBox', '0 0 24 24'); svg.setAttribute('aria-hidden', 'true');
      const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
      for (const [key, value] of Object.entries({ d: paths[kind], fill: 'none', stroke: 'currentColor', 'stroke-width': '2', 'stroke-linecap': 'round', 'stroke-linejoin': 'round' })) path.setAttribute(key, value);
      svg.append(path); control.append(svg);
      control.onmouseenter = hideDetailCard;
      control.onfocus = hideDetailCard;
      control.onclick = event => {
        event.stopPropagation(); hideDetailCard();
        return onMutation(async () => {
          if (state.busy) return;
          let status;
          await run(async () => { status = await call('inventory.status'); });
          if (!status) return;
          if (!status.editable) throw new Error(status.message || '当前暂时无法编辑背包，请稍后重试');
          await action();
        })(event);
      };
      controls.append(control);
    };
    if (it.can_edit_count) {
      button('edit', '编辑数量', async () => {
        request('inventory.amount');
        const count = await editBagQuantity(it);
        if (count === null || count === it.count) return;
        const body = request('inventory.amount');
        body.amount = count;
        await mutate('manage', body, '', true);
      });
    }
    button('delete', '删除物品', async () => {
      const body = request('inventory.delete');
      await mutate('manage', body, `删除 ${it.name} × ${it.count}\n物品 ID：${it.template}\n位置：${bagSlotText(it)}${it.worn ? '\n该物品正在穿戴，删除后将卸除。' : ''}\n\n将删除当前整组物品，不会分解或返还材料。删除前记录会保存在操作审计中。`);
    });
    return controls;
  }

  function editBagQuantity(it) {
    return new Promise(resolve => {
      const dialog = node('dialog', undefined, 'gm-bag-edit-dialog');
      dialog.setAttribute('aria-labelledby', 'gmBagEditTitle');
      const title = node('h2', '编辑数量'); title.id = 'gmBagEditTitle';
      const form = node('form', undefined, 'gm-bag-quantity');
      const label = node('label', '物品数量'), input = node('input');
      input.type = 'number'; input.min = '1'; input.max = String(it.stack_limit); input.step = '1'; input.required = true; input.value = String(it.count);
      input.setAttribute('aria-label', `${it.name}的数量`); label.append(input);
      const actions = node('div', undefined, 'gm-actions');
      const cancel = node('button', '取消', 'btn'), save = node('button', '保存', 'btn btn-blue');
      cancel.type = 'button'; cancel.onclick = () => dialog.close();
      save.type = 'submit'; save.disabled = true;
      input.oninput = () => { save.disabled = !input.validity.valid || Number(input.value) === it.count; };
      actions.append(cancel, save);
      form.append(label, node('p', `当前 ${it.count}，单格上限 ${it.stack_limit}。仅修改这一组，保留原期限。`, 'gm-note'), actions);
      let result = null;
      form.onsubmit = event => {
        event.preventDefault();
        const count = Number(input.value);
        if (!form.reportValidity() || !Number.isInteger(count) || count < 1 || count > it.stack_limit || count === it.count) return;
        result = count; dialog.close();
      };
      dialog.append(title, node('p', `${targetText()}\n${it.name} · ${bagSlotText(it)}`, 'gm-bag-edit-target'), form);
      dialog.onclose = () => { dialog.remove(); resolve(result); };
      page.append(dialog); dialog.showModal(); input.focus(); input.select();
    });
  }
  // 图标按需向后端要，拿到一张填一张；只看过的物品才会解，避免批量解包。
  async function loadBagIcons() {
    const token = ++state.iconToken;
    for (const it of bagFiltered()) {
      if (state.iconToken !== token) return;
      if (state.icons.has(it.template)) continue;
      try {
        const res = await call('item.icon', { id: it.template });
        if (res && res.png) state.icons.set(it.template, 'data:image/png;base64,' + res.png);
      } catch (e) { state.icons.set(it.template, ''); }
      for (const img of page.querySelectorAll(`img[data-icon-id="${it.template}"]`)) {
        const src = state.icons.get(it.template);
        if (src) img.src = src;
      }
    }
  }
  // ---- 悬停详情卡 ----
  // 数据来自 item.detail（基础信息取自索引，装备参数取自离线导出的参数表）。
  // 卡片挂在 body、用 fixed 定位，避免被表格的滚动容器裁掉。
  const detailCache = new RecentCache(128);
  let detailTimer = 0, detailCard = null, detailToken = 0;
  let detailAnchor = null, detailPoint = null, detailObserver = null;
  // 加载期间记录最新鼠标位置；展示后保持稳定，方便移入卡片滚动或复制。
  page.addEventListener('mousemove', event => {
    if (!detailCard && detailAnchor?.contains(event.target)) {
      detailPoint = { x: event.clientX, y: event.clientY };
    }
  });
  // 详情卡：允许鼠标移到卡片上（否则移过去就消失），并在框内滚轮滚动。
  // 行与卡片之间留了 12px 间隙，所以离开行不立刻关，给一段时间让鼠标挪到卡片上。
  let detailHover = false, detailHideTimer = 0;
  // 注意：jobs 数组在文件末尾才声明，这里不能立刻求值（否则 const 的暂时性死区会报错）。
  // 所以做成惰性构建，等到第一次真正渲染详情卡时再建表。
  // 交易属性的枚举值 → 中文。这几个是标准 DNF 术语；若要跟客户端逐字一致，改这里即可。
  const attachLabels = { '[free]': '无限制', '[trade]': '可交易', '[sealing]': '封装', '[account]': '账号绑定', '[character]': '角色绑定', '[untradable]': '不可交易' };

  let jobLabels = null;
  function jobLabelOf(key) {
    if (key === '[all]') return '全部职业'; // 通用装备：职业表里没有这个 key
    if (!jobLabels) jobLabels = Object.fromEntries(jobs.map(([k, label]) => [`[${k}]`, label]));
    return jobLabels[key] || key;
  }

  function hideDetailCard() {
    clearTimeout(detailTimer);
    clearTimeout(detailHideTimer);
    detailToken++;
    detailAnchor = null; detailPoint = null;
    detailObserver?.disconnect(); detailObserver = null;
    detailHover = false;
    if (detailCard) { detailCard.remove(); detailCard = null; }
  }

  // 离开行/卡片时延迟关闭：留出把鼠标挪到卡片上的时间（两者之间有 12px 间隙）。
  function scheduleHideDetailCard() {
    clearTimeout(detailHideTimer);
    detailHideTimer = setTimeout(() => { if (!detailHover) hideDetailCard(); }, 220);
  }

  function scheduleDetailCard(id, anchor, event) {
    hideDetailCard();
    detailAnchor = anchor;
    detailPoint = { x: event.clientX, y: event.clientY };
    const token = detailToken;
    detailTimer = setTimeout(async () => {
      let data = detailCache.get(id);
      if (!data) {
        try { data = await call('item.detail', { id }); } catch (e) { return; }
        detailCache.set(id, data);
      }
      if (token !== detailToken || !anchor.isConnected) return;
      renderDetailCard(data, { ...detailPoint });
    }, 220);
  }

  // 悬停详情卡**只认图标**：把 mouseenter/mouseleave 绑在图标元素上。
  //
  // 之前是绑在整行/整张卡片上，于是鼠标扫过列表就会不断弹卡，挡着下面的行没法点，
  // 而移到行内按钮上又会把卡关掉。现在只有指针进入图标才开卡，离开图标（且没移到卡上）
  // 就关；行、文字、按钮、复选框一律不触发，点击行为完全不变。
  // 图标节点用容器元素（gm-tile-icon / gm-col-icon 的 td / 卡片里的 img），
  // 这样即使图片还没按需解出来，容器本身仍有尺寸可以悬停。
  function bindIconDetail(iconNode, id) {
    if (!iconNode) return iconNode;
    iconNode.onmouseenter = event => scheduleDetailCard(id, iconNode, event);
    iconNode.onmouseleave = scheduleHideDetailCard;
    return iconNode;
  }

  // 只识别客户端文本控制符；真正的正文（含尖括号）一律作为文本节点保留。
  function clientDescriptionRuns(value) {
    const text = String(value).replace(/\\+r\\+n|\\+n|\\+r/g, '\n').replace(/\\+t/g, '\t').replace(/%%/g, '%');
    const pattern = /<\/?tst:{1,2}([a-z0-9_]+)>/gi;
    const runs = [];
    let tone = 'default', offset = 0;
    for (const match of text.matchAll(pattern)) {
      if (match.index > offset) runs.push({ text: text.slice(offset, match.index), tone });
      const name = match[1].toLowerCase();
      tone = match[0].startsWith('</') ? 'default' : ({ up_color: 'accent', common_warning1: 'warning', default: 'default' }[name] || 'default');
      offset = match.index + match[0].length;
    }
    if (offset < text.length) runs.push({ text: text.slice(offset), tone });
    return runs;
  }

  function appendClientDescription(element, value) {
    for (const run of clientDescriptionRuns(value)) {
      element.append(node('span', run.text, 'gm-description-run gm-description-' + run.tone));
    }
  }

  async function renderDetailCard(data, point) {
    const equipment = data.kind === 'equipment';
    const card = node('div', undefined, 'gm-card-panel' + (equipment ? ' gm-card-equipment' : ''));
    card.setAttribute('role', 'region');
    card.setAttribute('aria-label', `${data.name}的物品详情`);
    const head = node('div', undefined, 'gm-card-head');
    const img = node('img'); img.alt = ''; img.dataset.iconId = String(data.id);
    const cached = state.icons.get(data.id);
    if (cached) img.src = cached;
    head.append(img, node('span', data.name, 'gm-card-name ' + rarityClass(data.rarity)));
    card.append(head);
    const body = node('div', undefined, 'gm-card-body');
    const appendSection = (parent, section, raw = false) => {
      const group = node('section', undefined, 'gm-card-group');
      group.dataset.section = section.title;
      if (!equipment || raw || section.title !== '穿戴信息') group.append(node('p', section.title, 'gm-card-sec'));
      for (const row of section.rows || []) {
        let value = row.value;
        // 适用职业在数据里是 [swordman] 这样的 key，这里翻成中文，避免两处维护翻译。
        if (row.label === '适用职业') value = (String(value).match(/\[[^\]]+\]/g) || [String(value)]).map(jobLabelOf).join('、');
        if (row.label === '交易属性') value = attachLabels[String(value).replace(/`/g, '').trim()] || value;
        // 技能加成等行里也会出现 [swordman] / [all] 这类 key，统一翻中文
        // （[all] 在这些行里是"全部技能"的意思，不能按职业解释成"全部职业"）
        value = String(value).replace(/\[[a-z ]+\]/g, m => (m === '[all]' ? '全部' : jobLabelOf(m)));
        // 标签为空的行（如「装备效果」的每条词条）按整行渲染。
        const line = node('div', undefined, 'gm-card-row' + (row.label ? '' : ' gm-card-row-wide'));
        if (row.label) line.append(node('span', row.label));
        const content = node('b');
        if (!row.label || /说明|背景/.test(section.title)) appendClientDescription(content, value);
        else content.textContent = value;
        line.append(content);
        group.append(line);
      }
      parent.append(group);
    };
    const attributes = node('div', undefined, 'gm-card-attributes');
    if (equipment && data.pvp_sections?.length) {
      const modes = node('div', undefined, 'gm-card-modes');
      modes.setAttribute('role', 'group');
      modes.setAttribute('aria-label', '装备属性适用场景');
      const buttons = [];
      const showMode = index => {
        attributes.replaceChildren();
        for (const section of (index === 0 ? data.sections : data.pvp_sections) || []) appendSection(attributes, section);
        buttons.forEach((button, i) => button.setAttribute('aria-pressed', String(i === index)));
      };
      for (const [index, label] of ['地下城', '决斗场'].entries()) {
        const button = node('button', label);
        button.type = 'button';
        button.onclick = () => showMode(index);
        buttons.push(button);
        modes.append(button);
      }
      body.append(modes);
      showMode(0);
    } else {
      for (const section of data.sections || []) appendSection(attributes, section);
    }
    body.append(attributes);
    if (equipment) {
      const scriptSections = (data.raw_sections || []).filter(section => section.title === '触发效果' || section.title === '技能加成');
      if (scriptSections.length) {
        const scripts = node('details', undefined, 'gm-card-raw gm-card-script');
        scripts.append(node('summary', '触发条件与脚本参数'));
        for (const section of scriptSections) appendSection(scripts, { ...section, title: section.title === '技能加成' ? '技能脚本参数' : '脚本摘要' }, true);
        body.append(scripts);
      }
      body.append(node('p', '基础模板属性；品级、强化、附魔及角色加成以游戏内实装为准。成长装备另列等级区间。', 'gm-card-template-note'));
      const meta = node('div', undefined, 'gm-card-template-meta');
      meta.append(node('span', `物品 ID ${data.id}`));
      const copy = node('button', '复制 ID', 'gm-card-copy-id');
      copy.type = 'button';
      copy.onclick = async () => {
        try { await navigator.clipboard.writeText(String(data.id)); copy.textContent = '已复制'; }
        catch { copy.textContent = '请选中 ID 复制'; }
      };
      meta.append(copy);
      body.append(meta);
      const raw = node('details', undefined, 'gm-card-raw');
      raw.append(node('summary', '更多物品数据'));
      for (const section of data.raw_sections || []) {
        if (section.title !== '触发效果' && section.title !== '技能加成') appendSection(raw, section, true);
      }
      if (data.definition_text) {
        const source = node('details', undefined, 'gm-card-raw');
        source.append(node('summary', '查看原始定义'), node('pre', data.definition_text));
        raw.append(source);
      }
      body.append(raw);
    }
    if (data.definition_tokens?.length) {
      const raw = node('details', undefined, 'gm-card-raw');
      raw.append(node('summary', '查看完整原始定义'));
      const lines = [];
      for (const token of data.definition_tokens) {
        if (token.type === 3) lines.push(token.text || `[未知字段 ${token.value}]`);
        else {
          const value = token.text || token.reference || String(token.type === 2 ? (token.number ?? 0) : token.value);
          lines.push('  ' + value);
        }
      }
      raw.append(node('pre', lines.join('\n')));
      body.append(raw);
    }
    card.append(body);
    // 鼠标移到卡片上就保持显示，离开再延迟关闭；卡片内部可滚轮滚动看完整内容。
    card.onmouseenter = () => { detailHover = true; clearTimeout(detailHideTimer); };
    card.onmouseleave = () => { detailHover = false; scheduleHideDetailCard(); };
    card.style.visibility = 'hidden';
    document.body.append(card);
    detailCard = card;
    // 优先显示在鼠标右侧；底部空间不足时上移，右边放不下才翻到左边。
    const position = () => {
      const margin = 8, gap = 12;
      const viewportWidth = document.documentElement.clientWidth;
      const viewportHeight = document.documentElement.clientHeight;
      const width = card.offsetWidth, height = card.offsetHeight;
      let left = point.x + gap;
      if (left + width > viewportWidth - margin) left = point.x - width - gap;
      left = Math.max(margin, Math.min(left, viewportWidth - width - margin));
      const top = Math.max(margin, Math.min(point.y, viewportHeight - height - margin));
      card.style.left = `${left}px`;
      card.style.top = `${top}px`;
    };
    position();
    // 展开原始定义等内容改变高度时，再次约束到窗口内。
    detailObserver = new ResizeObserver(position);
    detailObserver.observe(card);
    card.style.visibility = '';
    // 图标可能还没取过，补一张（同样只解看过的物品）。
    if (!cached) {
      try {
        const icon = await call('item.icon', { id: data.id });
        if (icon && icon.png) {
          state.icons.set(data.id, 'data:image/png;base64,' + icon.png);
          const src = state.icons.get(data.id);
          for (const image of page.querySelectorAll(`img[data-icon-id="${data.id}"]`)) image.src = src;
          if (detailCard === card && card.isConnected) img.src = src;
        }
      } catch (e) { /* 没有图标就不显示，不影响卡片其他内容 */ }
    }
  }

  let activeCatalogID = '', catalogSequence = 0;
  async function loadCatalog() {
    resetCatalogSelection();
    $('gmCatalogBulk').hidden = !['equipment', 'items', 'pets'].includes(state.tab);
    // 分类树只需要 filters（部位/分组/品级），不再等 metadata 全量构建，
    // 否则进页面会一直停在"0 件"上等几百毫秒到数秒。
    if (!state.filters) {
      try { state.filters = await call('filters'); } catch (e) { state.filters = null; }
    }
    const form = $('gmFilter');
    const itemsTab = state.tab === 'items';
    $('gmCatalog').dataset.catalog = state.tab;
    form.elements.rarity.disabled = false;
    const q = Object.fromEntries(new FormData(form));
    q.page = state.page;
    q.size = state.pageSize;
    if (state.tab === 'equipment') q.kind = 'equipment';
    if (itemsTab) {
      q.kind = 'stackable'; q.stack_type = state.catKey;
      delete q.type; delete q.job; delete q.level_min; delete q.level_max;
    }
    if (state.tab === 'pets') {
      q.category = 'pet'; q.pet_type = state.catKey;
      delete q.type; delete q.job; delete q.level_min; delete q.level_max;
    }
    if (state.tab === 'avatar') {
      requireRole();
      q.category = 'avatar'; q.account = state.account; q.character = state.role.id;
      q.preview_job = state.appearJob;
      q.preview_profession = state.role.profession;
      q.preview_grow_type = state.role.advancement ?? 0;
      q.avatar_part = state.avatarPart; q.size = 18;
      q.avatar_mode = state.avatarMode;
      q.avatar_member = state.avatarMember?.id;
      delete q.type; delete q.job; delete q.level_min; delete q.level_max;
    }
    const avatarTab = state.tab === 'avatar';
    form.elements.rarity.title = avatarTab ? '按已标注的稀有度筛选；未标注的时装在全部稀有度中显示' : '';
    const catalogID = 'catalog-' + (++catalogSequence);
    activeCatalogID = catalogID;
    const cancel = $('gmCatalogCancel');
    cancel.disabled = false;
    const started = performance.now();
    const updateReadStatus = () => {
      $('gmCatalogCount').textContent = `正在读取本机目录 · ${Math.floor((performance.now() - started) / 1000)}秒（可取消，最长30秒）`;
    };
    updateReadStatus();
    message('正在读取本机目录，不访问云服…');
    const timer = setInterval(updateReadStatus, 1000);
    let result;
    try {
      result = await call('items', q, undefined, '', catalogID);
    } catch (e) {
      $('gmCatalogCount').textContent = e.message;
      throw e;
    } finally {
      clearInterval(timer);
      if (activeCatalogID === catalogID) { activeCatalogID = ''; cancel.disabled = true; }
    }
    if (avatarTab) {
      syncAvatarMode();
      state.total = result.total;
      if (state.avatarMode === 'sets') {
        $('gmItems').replaceChildren();
        const countText = `共 ${result.total.toLocaleString()} 组套装` + (q.q ? ` · 关键字「${q.q}」` : '');
        $('gmCatalogCount').textContent = countText;
        $('gmCatalogCount').title = countText;
        renderAvatarSets(result.sets);
        loadRowIcons(result.sets.map(set => ({ id: set.icon })));
        updatePager();
        return;
      }
    }
    const rarity = form.elements.rarity, previousRarity = rarity.value;
    const options = result.rarities || [];
    rarity.replaceChildren(new Option('全部稀有度', ''));
    for (const option of options) rarity.add(new Option(option.label, option.key));
    rarity.value = options.some(option => option.key === previousRarity) ? previousRarity : '';
    syncCustomSelect(rarity);
    if (previousRarity && !rarity.value) { state.page = 1; await loadCatalog(); return; }
    state.total = result.total;
    // 把生效中的条件显示出来：否则"选了下拉没反应"根本没法判断是没生效还是结果恰好一样。
    const picked = [];
    if (state.catKey) {
      const categories = itemsTab ? state.filters?.stackable_types : state.tab === 'pets' ? state.filters?.pet_types : null;
      picked.push(categories?.find(t => t.key === state.catKey)?.label || state.catKey);
    }
    if (q.rarity !== undefined) picked.push(form.elements.rarity.selectedOptions[0]?.textContent || `品质 ${q.rarity}`);
    if (q.job) picked.push((form.elements.job.selectedOptions[0]?.textContent || q.job) + '（专属装备排在前，通用装备也保留）');
    if (q.level_min || q.level_max) picked.push(`Lv ${q.level_min || '不限'}~${q.level_max || '不限'}`);
    if (q.q) picked.push(`关键字「${q.q}」`);
    if (q.category === 'avatar') picked.push('时装');
    const countText = `共 ${result.total.toLocaleString()} 个匹配` + (picked.length ? ` · 已筛选：${picked.join(' + ')}` : '');
    $('gmCatalogCount').textContent = countText;
    $('gmCatalogCount').title = countText; // 位置不够时会被省略号截断，悬停看全文
    const body = $('gmItems'); body.replaceChildren();
    // 目录重建时先收掉悬停卡：旧图标节点马上就不在文档里了，不主动收会留在屏幕上不消失。
    hideDetailCard();
    $('gmCatalogLevel').textContent = itemsTab ? '单格上限' : 'Lv';
    page.querySelector('.gm-cat-table thead .gm-col-fame').hidden = state.tab !== 'equipment';
    if (avatarTab) {
      renderAvatarCatalog(result.items, result.preview_issues || {});
      loadRowIcons(result.items);
      updatePager();
      return;
    }
    for (const item of result.items) {
      const tr = node('tr');
      const check = node('input'); check.type = 'checkbox'; check.className = 'gm-catalog-check';
      check.setAttribute('aria-label', `选择 ${item.name}（${item.id}）`);
      check.onchange = updateCatalogSelection;
      const selectTd = node('td', undefined, 'gm-col-select'); selectTd.append(check); tr.append(selectTd);
      // 悬停详情卡只从图标列触发（延迟 220ms，避免划过就弹）；离开图标时延迟关闭，便于移到卡片上。
      // 行本身不再挂 mouseenter —— 划过列表不会弹卡，也不会挡着"加入清单 / 发放"按钮。
      tr.append(bindIconDetail(catalogIconCell(item.id), item.id));
      tr.append(node('td', item.id));
      tr.append(node('td', item.name, 'gm-item-name ' + rarityClass(item.rarity)));
      tr.append(node('td', (itemsTab ? item.stack_limit : item.level) || '—'));
      tr.append(node('td', item.rarity_label || '—', rarityClass(item.rarity)));
      tr.append(node('td', (itemsTab ? item.stack_type_label : item.type_label) || item.type || '—'));
      const fame = node('td', item.fame?.base ?? item.fame?.status ?? '未读取', 'gm-col-fame');
      fame.hidden = state.tab !== 'equipment';
      fame.title = '装备基础名望，不含强化、增幅、附魔、融合等加工加成';
      tr.append(fame);
      // 行内发放沿用右侧方式及同一流水号与审计。
      const amount = node('input');
      amount.type = 'number'; amount.min = '1'; amount.value = '1'; amount.className = 'gm-row-amount';
      amount.step = '1'; amount.max = String(item.stack_limit || 4294967295);
      amount.setAttribute('aria-label', `${item.name}的发放数量`);
      state.catalogRows.push({ item, amount, check, tr });
      const amountTd = node('td', undefined, 'gm-col-amount'); amountTd.append(amount); tr.append(amountTd);
      const td = node('td', undefined, 'gm-col-ops'), button = node('button', '加入清单', 'btn');
      button.onclick = onMutation(() => {
        if (state.busy) return;
        addCatalogItems([{ item, amount: catalogAmount(item, amount) }]);
      });
      const send = node('button', '发放', 'btn btn-blue');
      send.onclick = onMutation(async () => {
        requireRole();
        const n = catalogAmount(item, amount);
        if (state.tab === 'equipment' && item.kind === 'equipment' && !needsPetDelivery(item)) {
          openEquipmentInstanceDialog(item, n);
          return;
        }
        const delivery = catalogDelivery([item]);
        const body = { account: state.account, character: state.role.id, items: [{ template: item.id, amount: n }], reason: reason() };
        if (delivery) body.delivery = delivery;
        await mutate('grant', body, `${item.name} × ${n}\n发放方式：${delivery ? '邮箱' : '直接发放（晶体与灵魂自动入晶体仓库）'}`);
      });
      // 「详情」按钮已移除：弹窗内容（名称/ID/类型/等级/品质/堆叠/职业/路径）
      // 完全是行悬停详情卡的子集，留着只是多一次点击。
      // 时装页签多一个「试穿」：套到上方预览上，同部位后选的会替换。
      td.append(send, button); tr.append(td); body.append(tr);
    }
    if (!result.items.length) emptyRow(body, state.tab === 'equipment' ? 10 : 9, '没有符合筛选条件的物品');
    updateCatalogSelection();
    renderCatalogTree();
    loadRowIcons(result.items);
    updatePager();
  }
  function renderAvatarCatalog(items, previewIssues) {
    const parts = $('gmAvatarParts'); parts.replaceChildren();
    for (const [key, label] of avatarParts) {
      const button = node('button', label, key === state.avatarPart ? 'active' : '');
      button.type = 'button'; button.setAttribute('aria-pressed', String(key === state.avatarPart));
      button.onclick = () => run(async () => { state.avatarPart = key; state.page = 1; await loadCatalog(); });
      parts.append(button);
    }
    const label = avatarParts.find(([key]) => key === state.avatarPart)?.[1] || '时装';
    $('gmAvatarCount').textContent = `${label} · ${state.total.toLocaleString()} 件 · ${studioJobLabel()}`;
    const grid = $('gmAvatarGrid'); grid.replaceChildren(); grid.scrollTop = 0;
    // 目录重建时先收掉悬停卡：旧图标节点马上就不在文档里了，不主动收会留在屏幕上不消失。
    hideDetailCard();
    for (const item of items) {
      const card = node('div', undefined, 'gm-avatar-card');
      const pick = node('button', undefined, 'gm-avatar-pick'); pick.type = 'button';
      card.dataset.tryId = String(item.id);
      const issue = previewIssues[item.id] || '';
      card.dataset.previewIssue = issue;
      card.classList.toggle('preview-unavailable', !!issue);
      if (issue) card.title = `${item.name}\n${issue}`;
      const image = node('img'); image.alt = ''; image.dataset.iconId = String(item.id);
      if (state.icons.has(item.id)) image.src = state.icons.get(item.id);
      // 卡片整块不再触发详情卡（会挡着"试穿 / 对应套装"），只有这张图标算悬停目标。
      bindIconDetail(image, item.id);
      const title = node('span', tryOnLabel({ ...item, type: label }), 'gm-avatar-name'); title.title = item.name;
      const meta = node('span', `#${item.id}` + (item.rarity_label ? ` · ${item.rarity_label}` : ''), 'gm-avatar-meta');
      const button = node('span', '试穿', 'gm-btn-try');
      const part = state.avatarPart;
      pick.onclick = () => {
        hideDetailCard();
        toggleTryOn({ ...item, part, type: label });
      };
      const related = node('button', '对应套装', 'gm-avatar-related-link');
      related.type = 'button';
      related.onclick = () => run(async () => {
        hideDetailCard();
        state.avatarMode = 'sets'; state.avatarMember = { id: item.id, name: item.name };
        state.page = 1; $('gmFilter').reset(); syncAllCustomSelects();
        await loadCatalog();
      });
      pick.append(image, title, meta, button); card.append(pick, related); grid.append(card);
    }
    if (!items.length) grid.append(node('p', '当前部位没有符合条件的时装，试试其他名称或部位。', 'gm-avatar-empty'));
    syncTryOnCards();
  }
  function syncTryOnCards() {
    for (const card of $('gmAvatarGrid').querySelectorAll('[data-try-id]')) {
      const selected = state.tryOn.some(t => t.id === Number(card.dataset.tryId));
      card.classList.toggle('selected', selected);
      const button = card.querySelector('.gm-btn-try');
      button.textContent = card.dataset.previewIssue ? (selected ? '取消选择（预览缺图）' : '选择（预览缺图）') : (selected ? '取消试穿' : '试穿');
      card.querySelector('.gm-avatar-pick').setAttribute('aria-pressed', String(selected));
    }
    const selectedIDs = state.tryOn.map(t => t.id).sort((a,b) => a-b).join(',');
    for (const card of $('gmAvatarGrid').querySelectorAll('[data-set-items]')) {
      const selected = card.dataset.setId === state.avatarSetID && card.dataset.setItems === selectedIDs;
      card.classList.toggle('selected', selected);
      card.setAttribute('aria-pressed', String(selected));
      card.querySelector('.gm-set-action').textContent = selected ? '已选择' : '整套试穿';
    }
  }
  function syncAvatarMode() {
    const sets = state.avatarMode === 'sets';
    for (const button of page.querySelectorAll('[data-avatar-mode]')) {
      const active = button.dataset.avatarMode === state.avatarMode;
      button.classList.toggle('active', active); button.setAttribute('aria-pressed', String(active));
    }
    $('gmAvatarParts').hidden = sets;
    $('gmAvatarGrid').classList.toggle('gm-avatar-set-grid', sets);
    // 搜索词支持 '*' 通配（任意长度，两端锚定），占位提示里带上，免得没人知道。
    $('gmFilter').elements.q.placeholder = sets ? '套装名称或礼包 ID，* 作通配（回车搜索）' : '物品名称或 ID，* 作通配（回车搜索）';
    $('gmFilter').elements.rarity.hidden = sets;
    const rarityUI = customSelects.get($('gmFilter').elements.rarity);
    if (rarityUI) rarityUI.wrap.hidden = sets;
    $('gmAvatarRelated').hidden = !sets || !state.avatarMember;
    $('gmAvatarRelated').textContent = state.avatarMember ? `「${state.avatarMember.name}」的对应套装 · 查看全部 ×` : '';
  }
  function renderAvatarSets(sets) {
    $('gmAvatarCount').textContent = `套装 · ${state.total.toLocaleString()} 组（含配色） · ${studioJobLabel()}`;
    const grid = $('gmAvatarGrid'); grid.replaceChildren(); grid.scrollTop = 0;
    // 目录重建时先收掉悬停卡：旧图标节点马上就不在文档里了，不主动收会留在屏幕上不消失。
    hideDetailCard();
    for (const set of sets) {
      const card = node('button', undefined, 'gm-avatar-set'); card.type = 'button';
      card.dataset.setId = set.id;
      card.dataset.setItems = set.items.map(t => t.id).sort((a,b) => a-b).join(',');
      const image = node('img'); image.alt = ''; image.dataset.iconId = String(set.icon);
      if (state.icons.has(set.icon)) image.src = state.icons.get(set.icon);
      const info = node('span', undefined, 'gm-set-info');
      info.append(node('strong', set.name), node('span', `${set.source} · ${set.items.length} 件`), node('span', set.items.map(t => t.type).join(' · ')));
      card.append(image, info, node('span', '整套试穿', 'gm-set-action'));
      card.onclick = () => {
        if (state.busy || !state.role) return;
        hideDetailCard();
        state.avatarSetID = set.id;
        state.tryOn = set.items.map(t => ({ ...t }));
        renderStudioList(); refreshAppearance();
      };
      grid.append(card);
    }
    if (!sets.length) grid.append(node('p', state.avatarMember ? '暂未找到这件时装可用的套装关联，仍可单件搭配；点击上方“查看全部”浏览其他套装。' : '没有符合条件的套装，请更换名称、礼包 ID 或预览职业。', 'gm-avatar-empty'));
    syncTryOnCards();
  }
  // ---- 时装工作室：把试穿的时装合成角色预览 ----
  // 后端返回"每层每帧的 PNG + 坐标 + 延时"，这里按各层自己的节奏播放，
  // 缩放只改 CSS 尺寸，不重新找后端要数据。
  let studioFrame = 0;
  let studioElapsed = 0;
  let studioPlaying = true;
  let studioAccepted = null;
  let studioDrag = null;
  function stopStudioTimers() {
    cancelAnimationFrame(studioFrame);
    studioFrame = 0;
  }
  function toggleTryOn(item) {
    if (state.busy || !state.role) return;
    state.avatarSetID = '';
    const i = state.tryOn.findIndex(t => t.id === item.id);
    if (i >= 0) {
      state.tryOn.splice(i, 1);
    } else {
      state.tryOn = state.tryOn.filter(t => t.part !== item.part);
      state.tryOn.push({ id: item.id, name: item.name, part: item.part, type: item.type || '' });
    }
    renderStudioList();
    refreshAppearance();
  }
  // 时装物品名有时直接是资源路径（客户端名字表里没有），列表里换成"类型 #ID"更好认。
  function tryOnLabel(t) {
    const name = String(t.name || '');
    if (name && !name.includes('/')) return name;
    return (t.type ? t.type + ' ' : '') + '#' + t.id;
  }
  function renderStudioList() {
    const box = $('gmStudioList');
    if (!box) return;
    box.replaceChildren();
    $('gmStudioCount').textContent = `${state.tryOn.length} / ${avatarParts.length}`;
    $('gmStudioRecipient').textContent = state.role ? `收件角色：${state.role.name} · 已搭配 ${state.tryOn.length} 件` : '尚未选择角色';
    $('gmStudioSend').textContent = `邮件发送搭配（${state.tryOn.length} 件）`;
    $('gmStudioSend').disabled = state.busy || !state.role || !state.tryOn.length;
    syncTryOnCards();
    if (!state.tryOn.length) {
      box.append(node('p', '职业默认装扮 · 从右侧选择时装开始搭配', 'gm-studio-hint'));
      return;
    }
    for (const t of state.tryOn) {
      const row = node('div', undefined, 'gm-studio-chip');
      row.append(node('span', tryOnLabel(t)));
      const x = node('button', undefined, 'gm-studio-x');
      x.innerHTML = icoHTML('#i-close');
      x.type = 'button';
      x.title = '取消试穿';
      x.onclick = () => {
        state.avatarSetID = '';
        const i = state.tryOn.findIndex(v => v.id === t.id);
        if (i >= 0) state.tryOn.splice(i, 1);
        renderStudioList();
        refreshAppearance();
      };
      row.append(x);
      box.append(row);
    }
  }
  let previewQueued = false, previewRunning = false, previewTimer = 0, activePreviewID = '';
  let previewStage = '';
  window.__dfol.on('gm.previewProgress', progress => { if(activePreviewID)previewStage=progress.message||''; });
  function cancelStudioPreview() {
    const id = activePreviewID;
    previewQueued = false;
    clearTimeout(previewTimer);
    state.appearToken++;
    if(id) {
      $('gmStudioHint').textContent='正在取消试穿预览，已选时装保留…';
      window.__dfol.call('cancelPreview',{id}).catch(e=>message(e.message,true));
    }
  }
  function refreshAppearance() {
    state.appearToken++;
    if(state.tab!=='avatar')return;
    previewQueued=true;
    clearTimeout(previewTimer);
    if(previewRunning){$('gmStudioHint').textContent='正在合成；完成后只预览最新搭配，可点击“取消预览”。';return;}
    previewTimer=setTimeout(drainStudioPreview,180);
  }
  async function drainStudioPreview() {
    if(previewRunning||!previewQueued||state.tab!=='avatar')return;
    if(state.busy){previewTimer=setTimeout(drainStudioPreview,100);return;}
    previewQueued=false;previewRunning=true;
    const token=state.appearToken;
    const id='preview-'+Date.now()+'-'+token;
    activePreviewID=id;previewStage='读取本机PVF/NPK';
    const cancel=$('gmStudioCancel');if(cancel)cancel.disabled=false;
    const started=performance.now();
    const tick=setInterval(()=>{
      if(token===state.appearToken)$('gmStudioHint').textContent=`${previewStage} · ${Math.floor((performance.now()-started)/1000)}秒（可取消，最长60秒）`;
    },1000);
    try{await renderAppearance(token,id);}
    finally{
      clearInterval(tick);activePreviewID='';previewRunning=false;
      if(cancel)cancel.disabled=true;
      if(previewQueued&&state.tab==='avatar')previewTimer=setTimeout(drainStudioPreview,180);
      else if(token!==state.appearToken)$('gmStudioHint').textContent='预览已取消，已选时装保留。';
    }
  }
  async function renderAppearance(token, previewID) {
    if (state.tab !== 'avatar') return;
    const host = $('gmStudioLayers');
    const empty = $('gmStudioEmpty');
    const context = `${state.root}:${state.account}:${state.role?.id || 0}:${state.appearJob}:${state.appearAction}`;
    const previous = studioAccepted?.context === context ? studioAccepted : null;
    const requestedItems = state.tryOn.map(item => ({ ...item }));
    if (empty) { empty.hidden = !!previous; empty.textContent = '正在合成…'; }
    state.appear = previous?.appearance || null;
    studioElapsed = 0;
    stopStudioTimers();
    if (previous) paintAppearance(); else host.replaceChildren();
    // 预览只负责外观展示；发放始终以已选物品为准，不依赖贴图解码。
    state.appear = null;
    let res = null;
    try {
      if (!state.role) throw new Error('请先在上方选择角色');
      // 留空跟随收件角色；指定职业时，图鉴与模型使用同一个选择。
      res = await call('appearance.preview', {}, {
        character: state.role.id,
        account: state.account,
        job: state.appearJob,
        profession: state.role.profession,
        grow_type: state.role.advancement ?? 0,
        items: requestedItems.map(t => t.id),
        action: state.appearAction,
      }, previewID);
    } catch (e) {
      if (token !== state.appearToken) return;
      if (previous) {
        state.appear = previous.appearance;
        paintAppearance(); renderStudioList();
        $('gmStudioHint').textContent = '当前选择预览失败，画面保留上次预览；已选物品仍可发送。';
        message('预览失败，不影响发送已选物品。' + e.message, true);
        return;
      }
      state.appear = null;
      stopStudioTimers();
      host.replaceChildren();
      if (empty) { empty.hidden = false; empty.textContent = '合成失败：' + e.message; }
      $('gmStudioHint').textContent = '预览暂不可用，已选物品仍可发送。';
      renderStudioList();
      return;
    }
    if (token !== state.appearToken) return;
    state.appear = res;
    if (res && !res.skipped?.length) studioAccepted = { context, appearance: res };
    if (res && res.skipped && res.skipped.length) {
      $('gmStudioHint').textContent = '已合成 ' + res.layers.length + ' 层；跳过：' + res.skipped.join('；');
    } else if (res && res.note) {
      $('gmStudioHint').textContent = res.note;
    } else {
      $('gmStudioHint').textContent = state.tryOn.length ? '预览已就绪' : '默认外观已就绪';
    }
    paintAppearance();
    renderStudioList();
  }
  function endStudioDrag() {
    const stage = $('gmStudioLayers').parentElement;
    const drag = studioDrag;
    studioDrag = null;
    stage.classList.remove('dragging');
    if (drag && stage.hasPointerCapture(drag.id)) stage.releasePointerCapture(drag.id);
  }
  function resetStudioView() {
    endStudioDrag();
    state.appearFit = true;
    state.appearPanX = 0; state.appearPanY = 0;
    applyStudioView();
  }
  function applyStudioView() {
    const host = $('gmStudioLayers'), res = state.appear;
    if (!res?.width || !res?.height) return;
    const viewKey = `${state.root}:${state.account}:${state.role?.id || 0}:${state.appearJob}`;
    if (state.appearViewKey !== viewKey) {
      state.appearViewKey = viewKey;
      // 只在更换预览角色时确定本体锚点，不随装备外框或当前动画帧改变。
      const frames = res.layers.filter(layer => layer.part === 'body').flatMap(layer => layer.frames || []).filter(frame => frame.w > 0 && frame.h > 0);
      state.appearAnchor = frames.length ? {
        x: (Math.min(...frames.map(frame => frame.x)) + Math.max(...frames.map(frame => frame.x + frame.w))) / 2,
        y: (Math.min(...frames.map(frame => frame.y)) + Math.max(...frames.map(frame => frame.y + frame.h))) / 2,
      } : { x: 0, y: 0 };
      state.appearPanX = 0; state.appearPanY = 0;
      state.appearFit = true;
    }
    const anchorX = res.origin_x + state.appearAnchor.x;
    const anchorY = res.origin_y + state.appearAnchor.y;
    if (state.appearFit) {
      const stage = host.parentElement;
      if (!stage.clientWidth || !stage.clientHeight) return;
      const halfWidth = Math.max(1, Math.abs(anchorX), Math.abs(res.width - anchorX));
      const halfHeight = Math.max(1, Math.abs(anchorY), Math.abs(res.height - anchorY));
      state.appearZoom = Math.max(0.25, Math.min(2, (stage.clientWidth - 48) / (2 * halfWidth), (stage.clientHeight - 48) / (2 * halfHeight)));
      state.appearFit = false;
    }
    // 使用角色原始坐标定位每层；不变换父容器，避免隔断发光层与背景的混合。
    const stage = host.parentElement;
    const x = stage.clientWidth / 2 + state.appearPanX - state.appearAnchor.x * state.appearZoom;
    const y = stage.clientHeight / 2 + state.appearPanY - state.appearAnchor.y * state.appearZoom;
    host.style.setProperty('--studio-x', `${x}px`);
    host.style.setProperty('--studio-y', `${y}px`);
    host.style.setProperty('--studio-zoom', String(state.appearZoom));
  }
  function zoomStudio(next, clientX, clientY) {
    if (!state.appear) return;
    const old = state.appearZoom;
    next = Math.max(0.25, Math.min(6, next));
    const stage = $('gmStudioLayers').parentElement, rect = stage.getBoundingClientRect();
    const x = clientX === undefined ? 0 : clientX - rect.left - stage.clientWidth / 2;
    const y = clientY === undefined ? 0 : clientY - rect.top - stage.clientHeight / 2;
    state.appearPanX = x - (x - state.appearPanX) * next / old;
    state.appearPanY = y - (y - state.appearPanY) * next / old;
    state.appearFit = false; state.appearZoom = next;
    applyStudioView();
  }
  function paintAppearance() {
    const host = $('gmStudioLayers');
    const empty = $('gmStudioEmpty');
    stopStudioTimers();
    host.replaceChildren();
    const res = state.appear;
    if (!res || !res.layers) {
      if (empty) empty.hidden = false;
      return;
    }
    if (empty) empty.hidden = true;
    applyStudioView();
    const tracks = [];
    for (const layer of res.layers) {
      if (!layer.frames?.length) continue;
      const img = node('img'); img.className = 'gm-studio-layer'; img.alt = '';
      host.append(img);
      const frames = layer.frames.map(f => ({ ...f, delay: Math.max(1, Number(f.delay) || 120) }));
      tracks.push({ img, frames, duration: frames.reduce((sum, f) => sum + f.delay, 0), start: layer.start_ms || 0, cycle: layer.cycle_ms || 0, index: -1 });
    }
    let last = performance.now();
    const draw = now => {
      if (studioPlaying) studioElapsed += now - last;
      last = now;
      for (const track of tracks) {
        let at = studioElapsed % (track.cycle || track.duration) - track.start, index = 0;
        if (at < 0 || track.cycle && at >= track.duration) { track.img.hidden = true; track.index = -1; continue; }
        while (index < track.frames.length - 1 && at >= track.frames[index].delay) at -= track.frames[index++].delay;
        if (track.index === index) continue;
        track.index = index;
        const f = track.frames[index], img = track.img;
        img.hidden = !f.png || !f.w || !f.h;
        img.style.mixBlendMode = /LINEARDODGE/.test(f.effect || '') ? 'plus-lighter' : f.effect === 'DARK' ? 'multiply' : 'normal';
        img.style.filter = /MONOCHROME/.test(f.effect || '') ? 'grayscale(1)' : '';
        img.src = 'data:image/png;base64,' + f.png;
        img.style.setProperty('--frame-x', `${f.x}px`);
        img.style.setProperty('--frame-y', `${f.y}px`);
        img.style.width = f.w + 'px';
        img.style.height = f.h + 'px';
      }
      if (studioPlaying) studioFrame = requestAnimationFrame(draw);
    };
    draw(last);
  }
  function setStudioVisible(on) {
    page.classList.toggle('gm-studio-page', on);
    page.querySelector('.gm-heading h1').textContent = on ? '角色工具' : 'GM 管理工作区';
    const catBody = page.querySelector('#gmCatalog .gm-cat-body');
    catBody.dataset.studio = on ? 'on' : 'off';
    for (const id of ['gmStudio', 'gmStudioBar', 'gmAvatarHeader', 'gmAvatarParts', 'gmAvatarGrid']) $(id).hidden = !on;
    if (!on) {
      cancelStudioPreview();
      endStudioDrag();
      $('gmAvatarRelated').hidden = true;
      $('gmFilter').elements.rarity.hidden = false;
      const rarityUI = customSelects.get($('gmFilter').elements.rarity);
      if (rarityUI) rarityUI.wrap.hidden = false;
      $('gmFilter').elements.q.placeholder = '物品名称或 ID（回车搜索）';
      state.appearToken++; stopStudioTimers(); return;
    }
    const roleKey = `${state.account}:${state.role?.id || 0}:${state.role?.profession ?? ''}`;
    if (state.appearRole !== roleKey) {
      studioAccepted = null;
      state.appearRole = roleKey; state.tryOn = []; state.appear = null; state.appearFit = true;
      state.avatarSetID = ''; resetStudioView();
      state.appearJob = '';
      state.avatarMember = null;
    }
    const select = $('gmStudioJob');
    select.options[0].textContent = `当前职业 · ${jobs[state.role?.profession]?.[1] || '未选择角色'}`;
    select.value = state.appearJob;
    syncCustomSelect(select);
    syncAvatarMode();
    renderStudioList();
    refreshAppearance();
  }
  function studioJobLabel() {
    return jobs.find(([key]) => key === state.appearJob)?.[1] || jobs[state.role?.profession]?.[1] || '当前职业';
  }
  function initStudio() {
    const cancelCatalog = node('button', '取消读取', 'btn btn-mini');
    cancelCatalog.id = 'gmCatalogCancel'; cancelCatalog.type = 'button';
    cancelCatalog.dataset.previewControl = 'true'; cancelCatalog.disabled = true;
    cancelCatalog.onclick = () => {
      if (!activeCatalogID) return;
      window.__dfol.call('cancelCatalog', {id: activeCatalogID}).catch(e => message(e.message, true));
    };
    $('gmCatalogCount').after(cancelCatalog);
    const cancel=node('button','取消预览','btn btn-mini');
    cancel.id='gmStudioCancel';cancel.type='button';cancel.dataset.previewControl='true';cancel.disabled=true;
    cancel.onclick=cancelStudioPreview;$('gmStudioPlay').after(cancel);
    for (const button of page.querySelectorAll('[data-avatar-mode]')) button.onclick = () => run(async () => {
      state.avatarMode = button.dataset.avatarMode; state.avatarMember = null; state.page = 1;
      $('gmFilter').reset(); syncAllCustomSelects(); await loadCatalog();
    });
    $('gmAvatarRelated').onclick = () => run(async () => { state.avatarMember = null; state.page = 1; await loadCatalog(); });
    const catBody = page.querySelector('#gmCatalog .gm-cat-body');
    catBody.insertBefore($('gmStudio'), catBody.firstChild);
    const jobSelect = $('gmStudioJob');
    jobSelect.add(new Option('当前职业', ''));
    for (const [key, label] of jobs) jobSelect.add(new Option(label, key));
    jobSelect.onchange = () => run(async () => {
      state.appearJob = jobSelect.value;
      state.avatarMember = null;
      state.tryOn = []; state.appear = null; state.appearFit = true;
      state.avatarSetID = ''; resetStudioView();
      state.page = 1;
      $('gmFilter').reset();
      syncAllCustomSelects();
      $('gmAvatarGrid').replaceChildren();
      renderStudioList();
      await loadCatalog();
      refreshAppearance();
    });
    $('gmStudioRole').onchange = () => run(async () => {
      state.role = state.roles.find(r => r.id === Number($('gmStudioRole').value)) || null;
      syncRoleJobFilter();
      state.page = 1; state.basket = []; renderBasket(); renderRoles();
      $('gmTarget').textContent = targetText();
      await showTab();
    });
    $('gmStudioAction').onchange = () => {
      state.appearAction = $('gmStudioAction').value;
      refreshAppearance();
    };
    $('gmStudioPlay').onclick = () => {
      studioPlaying = !studioPlaying;
      $('gmStudioPlay').textContent = studioPlaying ? '暂停' : '播放';
      paintAppearance();
    };
    $('gmStudioZoomIn').onclick = () => zoomStudio(state.appearZoom + 0.5);
    $('gmStudioZoomOut').onclick = () => zoomStudio(state.appearZoom - 0.5);
    $('gmStudioFit').onclick = resetStudioView;
    const stage = $('gmStudioLayers').parentElement;
    stage.addEventListener('wheel', event => {
      if (!state.appear || !event.deltaY) return;
      event.preventDefault();
      const unit = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? stage.clientHeight : 1;
      const delta = Math.max(-300, Math.min(300, event.deltaY * unit));
      zoomStudio(state.appearZoom * Math.exp(-delta * 0.002), event.clientX, event.clientY);
    }, { passive: false });
    stage.addEventListener('pointerdown', event => {
      if (event.button !== 0 || !event.isPrimary || !state.appear || studioDrag) return;
      event.preventDefault();
      studioDrag = { id: event.pointerId, x: event.clientX, y: event.clientY };
      stage.setPointerCapture(event.pointerId);
      stage.classList.add('dragging');
    });
    stage.addEventListener('pointermove', event => {
      if (!studioDrag || studioDrag.id !== event.pointerId) return;
      if (!(event.buttons & 1)) { endStudioDrag(); return; }
      state.appearFit = false;
      state.appearPanX += event.clientX - studioDrag.x;
      state.appearPanY += event.clientY - studioDrag.y;
      studioDrag.x = event.clientX; studioDrag.y = event.clientY;
      applyStudioView();
    });
    for (const type of ['pointerup', 'pointercancel', 'lostpointercapture']) stage.addEventListener(type, event => {
      if (studioDrag?.id === event.pointerId) endStudioDrag();
    });
    window.addEventListener('blur', endStudioDrag);
    $('gmStudioSmooth').onchange = () => $('gmStudioLayers').classList.toggle('smooth', $('gmStudioSmooth').checked);
    const background = $('gmStudioBackground');
    const backgroundKey = 'dfo-gm-studio-background';
    try {
      const saved = localStorage.getItem(backgroundKey);
      if ([...background.options].some(option => option.value === saved)) background.value = saved;
    } catch { /* 偏好存储不可用时沿用默认背景。 */ }
    stage.dataset.background = background.value;
    background.onchange = () => {
      stage.dataset.background = background.value;
      try { localStorage.setItem(backgroundKey, background.value); }
      catch { /* 背景切换不依赖偏好存储成功。 */ }
    };
    $('gmStudioFocus').onclick = () => {
      const focus = page.classList.toggle('gm-studio-focus');
      $('gmStudioFocus').textContent = focus ? '退出专注' : '专注预览';
    };
    new ResizeObserver(() => { if (state.tab === 'avatar' && state.appear) applyStudioView(); }).observe(stage);
    $('gmStudioClear').onclick = () => { state.tryOn = []; state.avatarSetID = ''; state.appear = null; studioAccepted = null; resetStudioView(); renderStudioList(); refreshAppearance(); };
    const key = () => { requireRole(); return `dfo-gm-outfit:${state.root}:${state.account}:${state.role.id}` + (state.appearJob ? `:job:${state.appearJob}` : ''); };
    $('gmStudioSave').onclick = onMutation(async () => {
      localStorage.setItem(key(), JSON.stringify(state.tryOn)); message(`${studioJobLabel()}的搭配草稿已保存。`);
    });
    $('gmStudioLoad').onclick = onMutation(async () => {
      const raw = localStorage.getItem(key()); if (!raw) throw new Error('当前预览职业没有搭配草稿');
      const items = JSON.parse(raw);
      if (!Array.isArray(items) || items.length > avatarParts.length || items.some(t => !t || !Number.isInteger(t.id) || t.id <= 0 || t.id > 4294967295 || !avatarParts.some(([part]) => part === t.part)) || new Set(items.map(t => t.part)).size !== items.length) throw new Error('搭配草稿无效');
      state.tryOn = items; state.avatarSetID = ''; renderStudioList(); await refreshAppearance();
    });
    $('gmStudioSend').onclick = onMutation(async () => {
      requireRole();
      if (!state.tryOn.length) throw new Error('请先选择要发送的时装');
      await mutate('grant', { account: state.account, character: state.role.id, delivery: 'mail', items: state.tryOn.map(t => ({ template: t.id, amount: 1 })), reason: 'GM 时装搭配' }, state.tryOn.map(t => `${tryOnLabel(t)} × 1`).join('\n') + '\n发放方式：发送到角色邮箱，领取后进入时装栏。');
    });
    // 搭配分享码：把当前这套时装的模板 ID 交给后端编成一个短码（格式、差分、校验都在
    // 后端的 avatar_share.go 里，前端只负责显示与复制）；把别人的码粘进来点「载入搭配」
    // 就整替换试穿列表，并走与单件试穿同一条预览/发送路径。
    $('gmShareMake').onclick = onMutation(async () => {
      if (!state.tryOn.length) throw new Error('先搭配几件时装，再生成分享码');
      const res = await call('appearance.share', {}, { ids: state.tryOn.map(t => t.id) });
      $('gmShareCode').value = res.code || '';
      message(`已生成分享码（${res.count} 件）：${res.code}　点「复制」发给别人，对方粘进输入框点「载入搭配」即可。`);
    });
    $('gmShareCopy').onclick = async () => {
      const code = $('gmShareCode').value.trim();
      if (!code) { message('先点「生成」得到分享码，或把别人的码粘进输入框。', true); return; }
      try {
        await navigator.clipboard.writeText(code);
        message('分享码已复制到剪贴板：' + code);
      } catch (e) {
        message('复制失败，请手动选中输入框里的分享码复制：' + e.message, true);
      }
    };
    $('gmShareApply').onclick = onMutation(async () => {
      const code = $('gmShareCode').value.trim();
      if (!code) throw new Error('把分享码粘进输入框，再点「载入搭配」');
      const res = await call('appearance.share.apply', {}, { code });
      const items = (res.items || []).map(t => ({ id: t.id, name: t.name, part: t.part, type: t.type || '' }));
      if (!items.length) throw new Error('这串分享码里没有本机能识别的时装（本机时装目录与对方不一致？）');
      state.tryOn = items;
      state.avatarSetID = '';
      renderStudioList();
      await refreshAppearance();
      const skipped = res.skipped || [];
      message(skipped.length
        ? `已载入 ${items.length} 件；有 ${skipped.length} 件本机时装目录里没有，已跳过：${skipped.map(s => '#' + s.id).join('、')}`
        : `已载入 ${items.length} 件搭配。`);
    });
  }

  // ---- 目录页：左侧分类树 ----
  function catalogIconCell(id) {
    const td = node('td', undefined, 'gm-col-icon');
    const img = node('img'); img.alt = ''; img.className = 'gm-row-icon'; img.dataset.iconId = String(id);
    const cached = state.icons.get(id);
    if (cached) img.src = cached;
    td.append(img);
    return td;
  }
  function pickCategory(key) {
    state.catKey = key;
    state.page = 1;
    $('gmFilterType').value = key;
    run(async () => { await loadCatalog(); });
  }
  function renderCatalogTree() {
    const box = $('gmCatTree'); box.replaceChildren();
    const total = state.tab === 'equipment' ? (state.filters ? state.filters.equipment : state.total) : state.tab === 'items' ? (state.filters?.stackable ?? state.total) : state.tab === 'pets' ? (state.filters?.pets ?? state.total) : state.total;
    const all = node('button', undefined, 'gm-tree-item gm-tree-all' + (state.catKey === '' ? ' active' : ''));
    all.type = 'button';
    all.append(node('span', state.tab === 'equipment' ? '全部装备' : state.tab === 'items' ? '全部类型' : state.tab === 'pets' ? '全部宠物相关' : '全部物品'), node('em', total || ''));
    all.onclick = () => pickCategory('');
    box.append(all);
    if (state.tab === 'pets') {
      for (const t of state.filters?.pet_types || []) {
        const b = node('button', undefined, 'gm-tree-item' + (state.catKey === t.key ? ' active' : ''));
        b.type = 'button';
        b.append(node('span', t.label), node('em', t.count));
        b.onclick = () => pickCategory(t.key);
        box.append(b);
      }
      return;
    }
    if (state.tab === 'items') {
      for (const t of state.filters?.stackable_types || []) {
        const b = node('button', undefined, 'gm-tree-item' + (state.catKey === t.key ? ' active' : ''));
        b.type = 'button'; b.title = t.label;
        b.append(node('span', t.label), node('em', t.count));
        b.onclick = () => pickCategory(t.key);
        box.append(b);
      }
      return;
    }
    if (state.tab === 'equipment') {
      // 装备：按大类分组，组内是具体部位（与筛选接口的 Group/Slot 对齐）。
      const groups = new Map();
      for (const s of (state.filters && state.filters.slots) || []) {
        const g = s.group || '其它';
        if (!groups.has(g)) groups.set(g, []);
        groups.get(g).push(s);
      }
      for (const [group, list] of groups) {
        const shown = list.filter(s => s.count > 0);
        if (!shown.length) continue; // 空分组不显示（例如时装在本目录里是 0 件）
        box.append(node('p', group, 'gm-tree-group'));
        for (const s of shown) {
          const b = node('button', undefined, 'gm-tree-item' + (state.catKey === s.key ? ' active' : ''));
          b.type = 'button';
          b.append(node('span', s.label), node('em', s.count));
          b.onclick = () => pickCategory(s.key);
          box.append(b);
        }
      }
      return;
    }
    // 非装备页签：直接用物品类型树。
    for (const t of state.types) {
      if (!t.count) continue;
      const b = node('button', undefined, 'gm-tree-item' + (state.catKey === t.key ? ' active' : ''));
      b.type = 'button';
      b.append(node('span', t.label || t.key), node('em', t.count));
      b.onclick = () => pickCategory(t.key);
      box.append(b);
      for (const child of t.children || []) {
        if (!child.count) continue;
        const c = node('button', undefined, 'gm-tree-item gm-tree-child' + (state.catKey === child.key ? ' active' : ''));
        c.type = 'button';
        c.append(node('span', child.label || child.key), node('em', child.count));
        c.onclick = () => pickCategory(child.key);
        box.append(c);
      }
    }
  }
  // 目录行图标同样按需取，只看过的才解。
  async function loadRowIcons(items) {
    const token = ++state.iconToken;
    for (const item of items) {
      if (state.iconToken !== token) return;
      if (state.icons.has(item.id)) continue;
      try {
        const res = await call('item.icon', { id: item.id });
        if (res && res.png) state.icons.set(item.id, 'data:image/png;base64,' + res.png);
      } catch (e) { state.icons.set(item.id, ''); }
      const src = state.icons.get(item.id);
      if (src) for (const img of page.querySelectorAll(`img[data-icon-id="${item.id}"]`)) img.src = src;
    }
  }
  function catalogPageCount() {
    return Math.max(1, Math.ceil(state.total / (state.tab === 'avatar' ? 18 : state.pageSize)));
  }
  function updatePager() {
    const pages = catalogPageCount();
    const unit = state.tab === 'avatar' && state.avatarMode === 'sets' ? '组' : '件';
    $('gmPage').textContent = `第 ${state.page} / ${pages} 页 · 共 ${state.total.toLocaleString()} ${unit}`;
    for (const id of ['gmFirst', 'gmPrev']) $(id).disabled = state.busy || state.page <= 1 || !state.total;
    for (const id of ['gmLast', 'gmNext']) $(id).disabled = state.busy || state.page >= pages || !state.total;
    const jump = $('gmPageJump');
    jump.max = String(pages);
    jump.disabled = $('gmPageGo').disabled = state.busy || !state.total;
    if (document.activeElement !== jump) jump.value = String(state.page);
    if ($('gmPageSize').value !== String(state.pageSize)) setSelectValue($('gmPageSize'), String(state.pageSize));
  }
  function changeCatalogPage(n) {
    return run(async () => {
      const pages = catalogPageCount();
      if (!Number.isInteger(n) || n < 1 || n > pages) throw new Error(`请输入 1 至 ${pages} 之间的整数页码`);
      if (n === state.page || !state.total) return;
      const previous = state.page;
      state.page = n;
      $('gmPageJump').disabled = true;
      try { await loadCatalog(); } catch (e) { state.page = previous; throw e; }
    });
  }
  function resetCatalogSelection() {
    for (const row of state.catalogRows) {
      row.check.checked = false; row.check.disabled = true; delete row.tr.dataset.selected;
    }
    state.catalogRows = [];
    updateCatalogSelection();
  }
  function updateCatalogSelection() {
    const rows = state.catalogRows;
    const count = rows.filter(row => row.check.checked).length;
    const all = $('gmCatalogSelectAll');
    all.checked = rows.length > 0 && count === rows.length;
    all.indeterminate = count > 0 && count < rows.length;
    all.disabled = state.busy || !rows.length;
    $('gmCatalogSelected').textContent = `当前页已选 ${count} 项`;
    $('gmCatalogAddSelected').disabled = state.busy || !state.role || !count;
    for (const row of rows) {
      row.check.disabled = state.busy;
      row.tr.dataset.selected = String(row.check.checked);
    }
  }
  $('gmCatalogSelectAll').onchange = () => {
    if (state.busy) return;
    for (const row of state.catalogRows) row.check.checked = $('gmCatalogSelectAll').checked;
    updateCatalogSelection();
  };
  $('gmCatalogAddSelected').onclick = onMutation(() => {
    if (state.busy) return;
    const rows = state.catalogRows.filter(row => row.check.checked);
    if (!rows.length) return;
    addCatalogItems(rows.map(row => ({ item: row.item, amount: catalogAmount(row.item, row.amount) })));
    for (const row of rows) row.check.checked = false;
    updateCatalogSelection();
  });
  function catalogAmount(item, input) {
    const amount = Number(input.value);
    if (!Number.isInteger(amount) || amount < 1 || amount > 4294967295) throw new Error(`${item.name}：请填写 1 至 4294967295 之间的整数数量`);
    if (item.stack_limit && amount > item.stack_limit) throw new Error(`${item.name}：超过单组堆叠上限 ${item.stack_limit}`);
    return amount;
  }
  function addCatalogItems(entries) {
    requireRole();
    // 先检查整批，全部有效后一次替换，避免超限或数量错误时只加入一部分。
    const basket = state.basket.map(item => ({ ...item }));
    for (const { item, amount } of entries) {
      const old = basket.find(entry => entry.template === item.id);
      const total = (old?.amount || 0) + amount;
      if (!Number.isInteger(total) || total < 1 || total > 4294967295) throw new Error(`${item.name}：清单累计数量超出允许范围`);
      if (old) old.amount = total;
      // type 是装备目录里原始的 `[equipment type]`（例如 `[weapon]`），只为「锻造只对武器开放」
      // 这条规则做前置禁用；真正写库前仍由后端逐行核对（见 admin.checkRefineTarget）。
      // 老草稿里没有这个字段，那时保持可填，由后端拒绝并指出行号。
      else basket.push({ template: item.id, amount, name: item.name, limit: item.stack_limit, pet_category: item.pet_category, kind: item.kind, type: item.type });
    }
    if (basket.length > 100) throw new Error('发放清单单次最多 100 种物品，请减少勾选或将每页条数改为 100；本次未加入任何物品');
    state.basket = basket;
    if (basket.some(needsPetDelivery)) setSelectValue($('gmDelivery'), 'direct');
    renderBasket(); message(`已将 ${entries.length} 项加入发放清单，请在右侧核对并发放。`);
  }
  function needsPetDelivery(item) { return ['creature', 'equipment', 'skin'].includes(item.pet_category); }
  function catalogDelivery(items) {
    const delivery = $('gmDelivery').value === 'mail' ? 'mail' : '';
    if (delivery && items.some(needsPetDelivery)) throw new Error('宠物及宠物装备暂不支持邮件，请选择“直接写入背包”。');
    return delivery;
  }

  // ---- 清单里的强化 / 增幅 / 锻造（逐行就地改，一次发一批） ----
  // 为什么放在清单里：以前每件强化装备都要开一次弹窗、发一次，想发 6 件就得重复 6 遍。
  // 现在每行自带「方式 / 等级 / 属性」外加一个**独立的**锻造等级，一次提交走 equipment.send.batch
  // 一笔事务。只有普通装备开放实例加工：宠物/时装走各自的发放路径（服务端会拒绝直接写实例属性）。
  //
  // ★ 业主要求：「强化锻造是可以共存的，增幅和强化不可以共存」
  //    - 锻造写在装备行的**另一格**（服务端 configs/refine.json 的 record_offset，本服 76），
  //      与强化/增幅共用的偏移 10 低五位无关，所以它不是一个"方式"，而是和方式并列的可选字段 ——
  //      一行可以是「方式=强化, 等级=12, 锻造=8」。服务端也允许增幅 + 锻造
  //      （internal/inventory/refine.go 不检查红字、amplify.go 不检查锻造）。
  //    - 强化与增幅共用同一个等级字节，一行只能选一个：界面上两者是同一个下拉里的两个选项，
  //      前端提交前还会再挡一次（见 equipmentInstanceRow 与弹窗的 refreshEquipmentInstanceHint）。
  const instanceTypes = { 1: '体力', 2: '精神', 3: '力量', 4: '智力' };
  // 锻造上限与增幅红字数值的推导都来自服务端（gm/internal/servercompat/admin）：
  //  - 锻造上限 = configs/refine.json 的 max_level（服务端 internal/inventory/refine.go:86-92），本服 = 8；
  //  - 红字数值 = 增幅等级（服务端「摇值即等级」，internal/inventory/amplify.go:303-313/411-413）。
  // 这里只做**显示与前置校验**，真正落库的数和偏移一律以后端为准。
  const refineMaxLevel = 8;
  function basketInstance(item) {
    if (item.kind !== 'equipment' || needsPetDelivery(item)) return null;
    if (!item.instance) item.instance = { mode: '', level: 1, refine: '', amplify_type: 3 };
    // 旧草稿/旧界面把锻造当成第三种"方式"（mode=refine）。迁到新的正交字段上：
    // 「方式=不加工 + 锻造=N」—— 服务端两种写法都认，但界面只有一种显示方式。
    if (item.instance.refine === undefined || item.instance.refine === null) item.instance.refine = '';
    if (item.instance.mode === 'refine') { item.instance.mode = ''; item.instance.refine = Number(item.instance.level); }
    return item.instance;
  }

  // weaponness 在**类型已知**时回答"是不是武器"；未知（老草稿没有 type 字段）返回 null。
  // 锻造只对武器开放（服务端 internal/inventory/refine.go:226-229）；类型未知时不猜、不禁用，
  // 交给后端逐行拒绝 —— 前端猜错会把能发的行挡住，猜漏会让用户白发一次。
  function weaponness(item) {
    if (!item || !item.type) return null;
    return item.type === '[weapon]';
  }

  // refineText 是行说明里的锻造片段；''/undefined 表示这一行不锻造。
  function refineText(refine) {
    const value = Number(refine);
    return Number.isInteger(value) ? `锻造 +${value}` : '';
  }

  // instanceActive 报告这一行到底要不要写实例字段：方式（强化/增幅）与锻造是正交的，
  // 只要其中一个有值，这一行就是"实例行"（走进 equipment.send.batch 而不是普通发放）。
  function instanceActive(instance) {
    if (!instance) return false;
    return !!instance.mode || (instance.refine !== '' && instance.refine !== undefined && instance.refine !== null);
  }

  // instanceDescription 是确认框里的一行说明；增幅的红字初始值按等级自动派生，不需要人填。
  // 锻造读的是正交字段（basketInstance 已把旧的 mode=refine 迁到 refine 上），
  // 所以「强化 +12 且 锻造 +8」在这种一行写两件事的行上会两段都出现。
  function instanceDescription(instance) {
    const parts = [];
    if (instance.mode === 'amplify') parts.push(`增幅 +${instance.level} ${instanceTypes[instance.amplify_type] || ''} · ${amplifyValueText(instance.level)}`);
    else if (instance.mode === 'reinforce') parts.push(`强化 +${instance.level}`);
    const refine = refineText(instance.refine);
    if (refine) parts.push(refine);
    return parts.join(' 且 ');
  }

  // amplifyValueText 说明红字初始值（记录偏移 20）这一次会被写成什么。
  // 0 表示客户端按"没有次元属性数值"渲染（纯净增幅书的行为），不是"没写"。
  function amplifyValueText(level) {
    return level > 0 ? `红字初始值 ${level}（按等级自动写入）` : '红字初始值 0（纯净增幅：不显示次元属性数值）';
  }

  // equipmentInstanceRow 组装后端要的一行：方式（强化/增幅，共用等级字节）与锻造（另一格）**正交**。
  // label 只用于报错定位（清单里显示的名字），不提交给后端。
  // 等级/属性/锻造都做同一套范围校验，规则与 admin.validateEquipmentInstanceItem 一一对应。
  function equipmentInstanceRow(template, instance, label) {
    const where = label ? `${label}：` : '';
    const row = { template: Number(template) };
    if (!Number.isInteger(row.template) || row.template <= 0) throw new Error(`${where}装备模板无效`);
    if (instance.mode && !['reinforce', 'amplify'].includes(instance.mode)) {
      // 锻造不是一种"方式"：它有自己的字段（refine_level），不再是 instance_mode 的取值。
      throw new Error(`${where}发放方式只能是强化或增幅（锻造是独立的可选字段，请填「锻造」一栏）`);
    }
    // 锻造：独立的可选字段，可以与强化/增幅同时给（服务端两边写不同的格子）。
    const rawRefine = instance.refine;
    if (rawRefine !== '' && rawRefine !== undefined && rawRefine !== null) {
      const refine = Number(rawRefine);
      if (!Number.isInteger(refine) || refine < 0 || refine > refineMaxLevel) throw new Error(`${where}锻造等级必须在 0 到 ${refineMaxLevel} 之间（只有武器能锻造）`);
      row.refine_level = refine;
    }
    if (!instance.mode) {
      // 方式留空：这一行只能是"纯锻造"（后端同样要求至少给一个实例字段）。
      if (row.refine_level === undefined) throw new Error(`${where}没有选择发放方式，也没有填写锻造等级；请至少填一个，或把这一行改成普通发放`);
      row.instance_mode = '';
      return row;
    }
    row.instance_mode = instance.mode;
    row.level = Number(instance.level);
    if (!Number.isInteger(row.level) || row.level < 0 || row.level > 31) throw new Error(`${where}强化/增幅等级必须在 0 到 31 之间`);
    if (instance.mode === 'amplify') {
      row.amplify_type = Number(instance.amplify_type);
      if (![1, 2, 3, 4].includes(row.amplify_type)) throw new Error(`${where}增幅属性无效`);
      // 红字初始值不提交：后端按服务端的「摇值即等级」规则由等级派生（见 admin/equipment_instance.go）。
    }
    return row;
  }

  // instanceControls 渲染一行的「方式 / 等级 / 属性」+ 独立的「锻造」。
  // 方式与锻造任一有值就锁定数量为 1：服务端一行只发一件（装备实例记录挂在唯一槽位上）。
  function instanceControls(item, instance, amountInput) {
    const box = node('div', undefined, 'gm-basket-instance');
    const mode = node('select'); mode.setAttribute('aria-label', `${item.name}的加工方式`);
    // 锻造不再是这里的选项：它共用一个下拉会和"强化/增幅共用等级字节"这件事混在一起。
    for (const [value, label] of [['', '不加工'], ['reinforce', '强化'], ['amplify', '增幅']]) mode.add(new Option(label, value));
    mode.value = instance.mode;
    const level = node('input'); level.type = 'number'; level.min = '0'; level.max = '31'; level.step = '1'; level.value = String(instance.level);
    level.setAttribute('aria-label', `${item.name}的等级`);
    level.title = '强化 / 增幅等级（0..31，与增幅共用同一个等级字段）';
    const type = node('select'); type.setAttribute('aria-label', `${item.name}的增幅属性`);
    for (const [value, label] of [['1', '体力'], ['2', '精神'], ['3', '力量'], ['4', '智力']]) type.add(new Option(label, value));
    type.value = String(instance.amplify_type);
    // 锻造：与方式并列的可选字段，可以和强化/增幅同时填（业主核定：强化锻造可以共存）。
    const refine = node('input'); refine.type = 'number'; refine.min = '0'; refine.max = String(refineMaxLevel); refine.step = '1';
    refine.value = instance.refine === '' || instance.refine === undefined || instance.refine === null ? '' : String(instance.refine);
    refine.placeholder = `锻造 0-${refineMaxLevel}`;
    refine.setAttribute('aria-label', `${item.name}的锻造等级`);
    refine.title = `锻造（Refine）：只对武器开放，上限 +${refineMaxLevel}；可与强化/增幅同时填，留空 = 不锻造`;
    // 红字初始值是只读展示：用户不填，数值由后端按等级派生（服务端「摇值即等级」）。
    const derived = node('span', '', 'gm-note');
    const weapon = weaponness(item);
    const sync = () => {
      const on = instance.mode !== '';
      level.hidden = !on;
      level.max = '31';
      type.hidden = instance.mode !== 'amplify';
      derived.hidden = instance.mode !== 'amplify';
      derived.textContent = instance.mode === 'amplify' ? amplifyValueText(instance.level) : '';
      // 已知不是武器就禁用锻造（服务端只允许武器）；类型未知的老草稿保持可填，由后端拒绝。
      refine.disabled = weapon === false;
      if (refine.disabled) { refine.value = ''; instance.refine = ''; }
      // 数量锁：方式或锻造任一有值 ⇒ 这一行只能发 1 件。
      const active = instanceActive(instance);
      amountInput.disabled = active;
      if (active) { amountInput.value = '1'; item.amount = 1; }
    };
    mode.onchange = () => { instance.mode = mode.value; sync(); };
    level.onchange = () => {
      const v = Number(level.value);
      if (Number.isInteger(v) && v >= 0 && v <= 31) instance.level = v; else level.value = String(instance.level);
      sync();
    };
    refine.onchange = () => {
      const raw = refine.value.trim();
      if (raw === '') { instance.refine = ''; sync(); return; }
      const v = Number(raw);
      if (Number.isInteger(v) && v >= 0 && v <= refineMaxLevel) instance.refine = v;
      else refine.value = instance.refine === '' ? '' : String(instance.refine);
      sync();
    };
    type.onchange = () => { instance.amplify_type = Number(type.value); };
    box.append(mode, level, type, derived, refine);
    // 这里不新建 CSS：样式沿用 #page-gm 的通用控件规则，只把宽度收窄，
    // 免得几个控件在清单行里各占满一行（gm.css 不属本次改动范围）。
    mode.style.width = 'auto';
    type.style.width = 'auto';
    level.style.width = '68px';
    refine.style.width = '96px';
    box.style.flexWrap = 'wrap';
    sync();
    return box;
  }

  function renderBasket() {
    $('gmBasketTarget').textContent = targetText();
    const box = $('gmBasket'); box.replaceChildren();
    for (const item of state.basket) {
      const row = node('div', `${item.name} · ${item.template}`, 'gm-basket-item');
      const controls = node('div'), input = node('input'); input.type = 'number'; input.min = '1'; input.max = '4294967295'; input.step = '1'; input.value = item.amount; input.setAttribute('aria-label', item.name + '数量');
      input.onchange = () => { const v = Number(input.value); if (Number.isInteger(v) && v >= 1 && v <= 4294967295) item.amount = v; else input.value = item.amount; };
      const remove = node('button', '移除', 'btn'); remove.onclick = () => { state.basket = state.basket.filter(i => i !== item); renderBasket(); };
      controls.append(input, remove);
      // 装备行多一行就地编辑：这样"同时添加多个强化后的装备"不必逐件开弹窗。
      const instance = basketInstance(item);
      if (instance) row.append(instanceControls(item, instance, input));
      row.append(controls); box.append(row);
    }
    if (!state.basket.length) box.append(node('p', '尚未添加物品', 'gm-note'));
  }
  function historyRequest(record) { return record?.request && typeof record.request === 'object' ? record.request : {}; }
  function historyReceipt(record) { return record?.receipt && typeof record.receipt === 'object' ? record.receipt : {}; }
  function historyItems(record) {
    const request = historyRequest(record);
    return Array.isArray(request.items) ? request.items.filter(item => item && Number(item.template) > 0 && Number(item.amount) > 0) : [];
  }
  function replayableHistory(record) {
    const request = historyRequest(record), receipt = historyReceipt(record);
    if (!historyItems(record).length || Number(request.gold) || Number(request.cera)) return false;
    // 新记录：方式为空但写了锻造（纯锻造）也是一笔可复制的实例发放。
    return !receipt.mode || receipt.mode === 'reinforce' || receipt.mode === 'amplify' || receipt.mode === 'refine' || receipt.refine_state_written;
  }
  function historyItemText(record) {
    const items = Array.isArray(record.items) && record.items.length ? record.items : historyItems(record);
    return items.map(item => `${item.name || `模板 ${item.template}`} × ${Number(item.amount || 0).toLocaleString()}`).join('、');
  }
  // historyModeText 把回执翻成一行说明。锻造是**正交字段**：mode=reinforce/amplify 的回执里
  // 也可能带 refine_level（强化 +12 且锻造 +8），所以它在方式之外单独拼一段。
  function historyModeText(record) {
    const receipt = historyReceipt(record);
    const parts = [];
    if (receipt.mode === 'amplify') {
      const types = ['', '体力', '精神', '力量', '智力'];
      // 旧记录里 amplify_value 只有真的写过才会出现；新记录用 amplify_value_written 明确标记。
      // 没写过就显示"未写红字初始值"，不要把一个看着像数值的东西当成结果。
      let value = '未写红字初始值';
      if (receipt.amplify_value_written) {
        value = `红字初始值 ${receipt.amplify_value}${receipt.amplify_value_derived ? '（按等级自动写入）' : '（显式指定）'}`;
      }
      parts.push(`增幅 +${receipt.level}`, types[Number(receipt.amplify_type)] || '未知属性', value);
    } else if (receipt.mode === 'reinforce') {
      parts.push(`强化 +${receipt.level}`);
    } else if (receipt.mode === 'refine') {
      parts.push(`锻造 +${receipt.level}`);
    }
    // mode=refine 的旧记录：锻造等级就在 level 上，不再重复拼一段。
    if (receipt.mode !== 'refine' && receipt.refine_state_written && receipt.refine_level !== undefined && receipt.refine_level !== null) {
      parts.push(`锻造 +${receipt.refine_level}`);
    }
    if (parts.length) return parts.join(' · ');
    return historyRequest(record).delivery === 'mail' ? '普通邮件发放' : '直接发放';
  }
  function historySourceRole(record) {
    return state.roles.find(role => role.id === Number(record.character_id))?.name || `角色 ${record.character_id || '账号'}`;
  }
  function renderHistoryTargets() {
    const select = $('gmHistoryTarget');
    if (!select) return;
    const targets = state.roles.filter(role => role.id !== state.role?.id);
    select.replaceChildren(new Option(targets.length ? '请选择目标角色' : '没有可用的其他角色', ''));
    for (const role of targets) select.add(new Option(`${role.name} · Lv.${role.level} · ${role.class_name}`, String(role.id)));
    select.disabled = !targets.length || state.busy;
  }
  function renderHistoryRows() {
    const box = $('gmHistoryRows');
    if (!box) return;
    box.replaceChildren();
    if (!state.history.length) {
      box.append(node('p', '当前账号没有可复制的装备、物品或宠物发放记录。', 'gm-empty'));
      $('gmHistoryReplay').disabled = true;
      $('gmHistorySelectAll').disabled = true;
      $('gmHistoryClear').disabled = true;
      $('gmHistorySummary').textContent = '只显示包含物品附件的发放记录；金币、点券和角色属性操作不会进入这里。';
      return;
    }
    for (const record of state.history) {
      const row = node('label', undefined, 'gm-history-row');
      const check = node('input'); check.type = 'checkbox'; check.checked = state.historySelected.has(record.grant_id); check.disabled = state.busy;
      check.setAttribute('aria-label', `选择历史发放 ${record.grant_id}`);
      check.onchange = () => { if (check.checked) state.historySelected.add(record.grant_id); else state.historySelected.delete(record.grant_id); updateHistoryActions(); };
      const body = node('div');
      const heading = node('div', undefined, 'gm-history-title');
      heading.append(node('strong', historyItemText(record) || record.reason || record.grant_id));
      heading.append(node('time', new Date(record.at).toLocaleString()));
      const meta = node('div', `${historyModeText(record)} · 原角色：${historySourceRole(record)} · ${record.reason || '无原因'} · ${record.grant_id}`, 'gm-history-meta');
      body.append(heading, meta); row.append(check, body); box.append(row);
    }
    $('gmHistorySummary').textContent = `可复制 ${state.history.length} 条，已选择 ${state.historySelected.size} 条。目标角色只能选择当前账号下的其他角色。`;
    updateHistoryActions();
  }
  function updateHistoryActions() {
    const total = state.history.length, selected = state.historySelected.size;
    if ($('gmHistoryReplay')) $('gmHistoryReplay').disabled = state.busy || !selected || !Number($('gmHistoryTarget')?.value);
    if ($('gmHistorySelectAll')) $('gmHistorySelectAll').disabled = state.busy || !total;
    if ($('gmHistoryClear')) $('gmHistoryClear').disabled = state.busy || !selected;
    if ($('gmHistorySummary') && total) $('gmHistorySummary').textContent = `可复制 ${total} 条，已选择 ${selected} 条。目标角色只能选择当前账号下的其他角色。`;
  }
  async function loadHistoryDialog() {
    requireRole();
    const result = await call('history', { account: state.account });
    state.history = (result.history || []).filter(replayableHistory);
    state.historySelected.clear();
    renderHistoryTargets(); renderHistoryRows();
    if (!$('gmHistoryDialog').open) $('gmHistoryDialog').showModal();
  }
  async function replayHistory() {
    const target = Number($('gmHistoryTarget').value), selected = state.history.filter(record => state.historySelected.has(record.grant_id));
    if (!target || !selected.length) throw new Error('请选择目标角色和至少一条历史记录');
    const targetRole = state.roles.find(role => role.id === target);
    if (!targetRole || target === state.role?.id) throw new Error('历史发放只能复制到当前账号的其他角色');
    const replayAccount = state.account, replayRoot = state.root;
    const preview = selected.map(record => `${historyItemText(record)} · ${historyModeText(record)}`).join('\n');
    if (!await confirm(`目标角色：${targetRole.name}\n\n${preview}\n\n原记录保留，确认复制发放？`)) return;
    await run(async () => {
      if(state.account !== replayAccount || state.root !== replayRoot) throw new Error('账号已切换，请重新选择历史记录');
      let completed = 0;
      for (const record of selected) {
        const request = historyRequest(record), receipt = historyReceipt(record), items = historyItems(record);
        const replayKey = 'dfo-gm-replay:' + state.root + ':' + state.account + ':' + target + ':' + record.grant_id;
        let id = localStorage.getItem(replayKey);
        if(!id){id = 'launcher-' + crypto.randomUUID();localStorage.setItem(replayKey,id);}
        const reason = `历史复制：${record.grant_id}`;
        // 复制路径与界面提交走同一套字段：方式（instance_mode + level）与锻造（refine_level）正交，
        // 所以这里要分别还原，而不是假设"有 mode 就没有锻造"。
        if (receipt.mode === 'reinforce' || receipt.mode === 'amplify' || receipt.mode === 'refine' || receipt.refine_state_written) {
          const item = items[0];
          const body = { id, account: state.account, character: target, template: receipt.template || item.template, reason };
          if (receipt.mode === 'refine') {
            // 旧记录（本次改动前把锻造当成第三种方式）：等级在 level 上，原样重放。
            body.instance_mode = 'refine';
            body.level = Number(receipt.level);
          } else if (receipt.mode) {
            body.instance_mode = receipt.mode;
            body.level = Number(receipt.level);
            if (receipt.mode === 'amplify') {
              body.amplify_type = Number(receipt.amplify_type);
              // 原记录里出现过 amplify_value 就原样复制（0 也复制，它是有意义的值）；
              // 完全没有就继续不写 —— 新记录由后端按等级派生（服务端「摇值即等级」），
              // 旧记录保持"当时到底写没写"的原样，不替它编一个数。
              if (receipt.amplify_value !== undefined && receipt.amplify_value !== null) body.amplify_value = Number(receipt.amplify_value);
            }
          }
          // 锻造：旧记录写在 mode/level 上（上面已还原），新记录写在 refine_level 上。
          if (receipt.mode !== 'refine' && receipt.refine_state_written && receipt.refine_level !== undefined && receipt.refine_level !== null) {
            body.refine_level = Number(receipt.refine_level);
          }
          await call('equipment.send', {}, body);
        } else {
          const body = { id, account: state.account, character: target, items: items.map(item => ({ template: Number(item.template), amount: Number(item.amount) })), reason };
          if (request.delivery === 'mail') body.delivery = 'mail';
          await call('grant', {}, body);
        }
        localStorage.removeItem(replayKey);
        state.historySelected.delete(record.grant_id);
        completed++;
        message(`正在复制历史发放：${completed}/${selected.length}`);
      }
      state.historySelected.clear();
      await loadHistoryDialog();
      message(`已复制 ${completed} 条历史发放到 ${targetRole.name}，原角色记录未删除。`);
    });
  }
  function confirm(text) {
    $('gmConfirmText').textContent = text;
    return new Promise(resolve => {
      const dialog = $('gmConfirm');
      dialog.returnValue = '';
      dialog.onclose = () => resolve(dialog.returnValue === 'yes');
      $('gmAccept').onclick = () => dialog.close('yes');
      $('gmCancel').onclick = () => dialog.close('no');
      dialog.showModal();
    });
  }
  async function mutate(method, body, description, confirmed = false) {
    if (state.busy) return;
    requireRole();
    const target = targetText();
    const targetRoot = state.root;
    if (!confirmed && !await confirm(`${target}\n\n${description}\n\n确认后立即保存。`)) return false;
    if (state.account !== body.account || state.role?.id !== body.character || state.root !== targetRoot) throw new Error('当前角色已切换，请重新核对操作目标');
    let saved = false;
    await run(async () => {
      const clearBasket = body.clear_basket !== false;
      const request = { ...body };
      delete request.clear_basket;
      const result = await callWithPendingId(method, request);
      saved = true;
      if (method === 'grant' && clearBasket) { state.basket = []; renderBasket(); }
      if (body.action === 'materials.set') state.materialDrafts.delete(body.template);
      try { if (body.action === 'characters.archive') await loadRoles(); else await showTab(); } catch (e) { message('操作已保存，但刷新失败：' + e.message, true); return; }
      message([result.message || '操作已保存', result.note].filter(Boolean).join(' '));
    });
    return saved;
  }

  // callWithPendingId 断线和超时保留流水号：再次提交相同内容不会重复发放。
  // 内容一样（含清单里逐行改好的强化/增幅参数）就用同一个 grant id，服务端把它当同一笔。
  // 失败时**故意不删** localStorage 里的流水号 —— 下次重试必须复用同一个 id，否则重试会变成第二笔。
  async function callWithPendingId(method, body, query) {
    const key = 'dfo-gm-pending:' + state.root + ':' + method + ':' + JSON.stringify(body);
    let id = localStorage.getItem(key);
    if (!id) { id = 'launcher-' + crypto.randomUUID(); localStorage.setItem(key, id); }
    const result = await call(method, query || {}, { ...body, id });
    localStorage.removeItem(key);
    return result;
  }
  function reason() { const value = $('gmReason').value.trim(); if (!value) throw new Error('请填写操作原因'); return value; }
  function onMutation(fn) { return async event => { event?.preventDefault(); try { await fn(); } catch (e) { message(e.message, true); } }; }
  $('gmHistoryOpen').onclick = onMutation(loadHistoryDialog);
  $('gmHistoryClose').onclick = () => $('gmHistoryDialog').close();
  $('gmHistoryDialog').oncancel = event => { event.preventDefault(); $('gmHistoryDialog').close(); };
  $('gmHistoryTarget').onchange = updateHistoryActions;
  $('gmHistorySelectAll').onclick = () => { for (const record of state.history) state.historySelected.add(record.grant_id); renderHistoryRows(); };
  $('gmHistoryClear').onclick = () => { state.historySelected.clear(); renderHistoryRows(); };
  $('gmHistoryRefresh').onclick = onMutation(loadHistoryDialog);
  $('gmHistoryReplay').onclick = onMutation(replayHistory);
  let equipmentInstanceTarget = null;
  // refreshEquipmentInstanceHint 校验弹窗里的三个格子：强化等级 / 增幅等级 / 锻造等级。
  //
  // ★ 业主要求：「强化锻造是可以共存的，增幅和强化不可以共存」——
  //    - 强化与增幅**互斥**：两者共用装备行偏移 10 的低五位，所以这里只允许填一个
  //      （两个都填直接报错，不做"取其中一个"的静默推断）；
  //    - 锻造是**独立的另一格**（服务端 configs/refine.json 的 record_offset），
  //      可以和上面任一个同时填（也可以只填它 ⇒ 纯锻造），不参与上面的互斥计数；
  //    - 服务端同样允许增幅 + 锻造（internal/inventory/refine.go 不检查红字、
  //      amplify.go:364-384 不检查锻造），所以这里不额外禁止。
  //
  // 红字初始值（装备行偏移 20）不让用户填：服务端的落库规则是"摇值即等级"
  // （internal/inventory/amplify.go:303-313、411-413），新装备上它恒等于增幅等级，
  // 所以由后端按等级派生并写进回执；只有"打完书之后升级过"的装备拿不到那个数，
  // 需要显式给 amplify_value（界面不给这个入口，走接口的行仍支持）。
  function refreshEquipmentInstanceHint() {
    const form = $('gmEquipmentForm');
    if (!form) return;
    const reinforce = form.elements.reinforce_level.value.trim();
    const amplify = form.elements.amplify_level.value.trim();
    const refine = form.elements.refine_level.value.trim();
    const error = $('gmEquipmentError');
    const hint = $('gmEquipmentHint');
    if (reinforce && amplify) {
      error.textContent = '强化与增幅不能共存：两者共用装备的同一个等级字段（偏移 10 的低五位），一件装备只能是其中之一。锻造是另一个字段，可以和上面任一个同时填。';
      error.hidden = false;
      hint.textContent = '请清空「强化等级」或「增幅等级」其中之一后再发送。';
      return;
    }
    error.hidden = true;
    const parts = [];
    if (amplify) {
      const level = Number(amplify);
      const derived = Number.isInteger(level) && level >= 0 && level <= 31 ? amplifyValueText(level) : '增幅等级必须在 0 到 31 之间。';
      parts.push(`增幅 +${amplify}（红字初始值自动派生：${derived}）`);
    } else if (reinforce) {
      parts.push(`强化 +${reinforce}`);
    }
    if (refine) {
      parts.push(`锻造 +${refine}（写入服务端权威字段 refine 与装备行内偏移，上限 +${refineMaxLevel}，只对武器开放）`);
    }
    if (!parts.length) {
      hint.textContent = '强化 / 增幅 / 锻造都留空：发送普通邮件。';
      return;
    }
    hint.textContent = `${parts.join('，')}；发送时直接写入角色背包，完成后请在游戏内重新选择角色或小退重进。`;
  }
  function openEquipmentInstanceDialog(item, amount) {
    if (amount !== 1) throw new Error('带强化/增幅/锻造的装备只能单件发送');
    equipmentInstanceTarget = { item, amount };
    const form = $('gmEquipmentForm');
    form.reset();
    // 锻造只对武器开放（服务端 internal/inventory/refine.go:226-229）：类型已知且不是武器就禁用这一栏；
    // 类型未知时保持可填，由后端在写库前整批拒绝。
    const weapon = weaponness(item);
    const refineField = form.elements.refine_level;
    refineField.disabled = weapon === false;
    refineField.title = weapon === false
      ? '只有武器可以锻造（服务端 internal/inventory/refine.go:226-229）'
      : `锻造（Refine）：上限 +${refineMaxLevel}，可与强化/增幅同时填；只有武器能锻造`;
    $('gmEquipmentTarget').textContent = `${targetText()}\n${item.name} × 1`;
    $('gmEquipmentError').hidden = true;
    refreshEquipmentInstanceHint();
    $('gmEquipmentDialog').showModal();
  }
  function closeEquipmentInstanceDialog() {
    if ($('gmEquipmentDialog').open) $('gmEquipmentDialog').close();
    equipmentInstanceTarget = null;
  }
  $('gmEquipmentForm').elements.reinforce_level.oninput = refreshEquipmentInstanceHint;
  $('gmEquipmentForm').elements.amplify_level.oninput = refreshEquipmentInstanceHint;
  $('gmEquipmentForm').elements.refine_level.oninput = refreshEquipmentInstanceHint;
  $('gmEquipmentForm').elements.amplify_type.onchange = refreshEquipmentInstanceHint;
  $('gmEquipmentClose').onclick = closeEquipmentInstanceDialog;
  $('gmEquipmentCancel').onclick = closeEquipmentInstanceDialog;
  $('gmEquipmentDialog').oncancel = event => { event.preventDefault(); closeEquipmentInstanceDialog(); };
  $('gmEquipmentForm').onsubmit = onMutation(async () => {
    if (!equipmentInstanceTarget) return;
    requireRole();
    const form = $('gmEquipmentForm');
    const reinforceRaw = form.elements.reinforce_level.value.trim();
    const amplifyRaw = form.elements.amplify_level.value.trim();
    const refineRaw = form.elements.refine_level.value.trim();
    // 强化与增幅互斥（共用偏移 10 的低五位）；锻造是独立的另一格，可以和任一个同时填。
    if (reinforceRaw && amplifyRaw) throw new Error('强化与增幅不能共存：两者共用同一个等级字段，一件装备只能是其中之一（锻造是另一个字段，可以和任一方式同时填）');
    let refineLevel = null;
    if (refineRaw !== '') {
      refineLevel = Number(refineRaw);
      if (!Number.isInteger(refineLevel) || refineLevel < 0 || refineLevel > refineMaxLevel) throw new Error(`锻造等级必须在 0 到 ${refineMaxLevel} 之间（只有武器能锻造）`);
    }
    const body = {
      account: state.account, character: state.role.id,
      template: equipmentInstanceTarget.item.id, amount: 1,
      reason: 'GM 装备邮件发放', clear_basket: false,
    };
    let method = 'grant';
    let description = `${equipmentInstanceTarget.item.name} × 1\n发放方式：普通邮件`;
    // 方式（强化/增幅）与锻造是正交的两件事：只要其中一个有值，这一行就走实例写入路径。
    const mode = reinforceRaw ? 'reinforce' : (amplifyRaw ? 'amplify' : '');
    if (mode || refineLevel !== null) {
      body.reason = 'GM 装备实例发放';
      const what = [];
      if (mode) {
        body.instance_mode = mode;
        body.level = Number(reinforceRaw || amplifyRaw);
        if (!Number.isInteger(body.level) || body.level < 0 || body.level > 31) throw new Error('强化/增幅等级必须在 0 到 31 之间');
        // 红字初始值不提交：后端按服务端的「摇值即等级」规则从等级派生（见 admin/equipment_instance.go）。
        if (mode === 'amplify') {
          body.amplify_type = Number(form.elements.amplify_type.value);
          what.push(`增幅 +${body.level} ${instanceTypes[body.amplify_type] || ''} · ${amplifyValueText(body.level)}`);
        } else {
          what.push(`强化 +${body.level}`);
        }
      }
      if (refineLevel !== null) {
        body.refine_level = refineLevel;
        what.push(`锻造 +${refineLevel}`);
      }
      method = 'equipment.send';
      description = `${equipmentInstanceTarget.item.name} × 1\n发放方式：直接写入背包\n${what.join(' 且 ')}`;
    } else {
      body.delivery = 'mail';
      body.items = [{ template: equipmentInstanceTarget.item.id, amount: 1 }];
    }
    const saved = await mutate(method, body, description);
    if (saved) closeEquipmentInstanceDialog();
  });
  // sendBasket 发放整份清单：
  //   - 写了方式（强化/增幅）或锻造的行 -> equipment.send.batch（**一笔**事务，逐行各自的等级/属性/锻造）；
  //   - 其余行                          -> grant（沿用原来的邮件/直接发放语义）。
  // 两段都在成功后才会把对应的行从清单里移除：失败时清单原样保留，不会"东西没发出去却消失了"。
  // 先做实例行、再做普通行，出错信息里能直接看出是哪一段失败。
  async function sendBasket() {
    requireRole();
    if (!state.basket.length) throw new Error('发放清单为空');
    const instanceItems = [], plainItems = [];
    // 锻造与方式是正交的：只要方式或锻造任一有值，这一行就是"实例行"（数量锁为 1 件）。
    for (const item of state.basket) (instanceActive(item.instance) ? instanceItems : plainItems).push(item);
    const rows = instanceItems.map(item => {
      if (Number(item.amount) !== 1) throw new Error(`${item.name}：带强化/增幅/锻造的装备只能单件发放，请把数量改为 1 或改成“不加工”`);
      return equipmentInstanceRow(item.template, item.instance, item.name);
    });
    const delivery = plainItems.length ? catalogDelivery(plainItems) : '';
    const lines = [
      ...instanceItems.map(item => `${item.name} × 1 · ${instanceDescription(item.instance)}`),
      ...plainItems.map(item => `${item.name} × ${item.amount}`),
    ];
    const how = [
      instanceItems.length ? '强化/增幅与锻造的行：直接写入背包（整笔事务，失败整批撤销）' : '',
      plainItems.length ? `其余：${delivery ? '发送到角色邮箱' : '直接发放（晶体与灵魂自动入晶体仓库）'}` : '',
    ].filter(Boolean).join('；');
    const targetAccount = state.account, targetCharacter = state.role.id, targetRoot = state.root;
    if (!await confirm(`${targetText()}\n\n${lines.join('\n')}\n\n发放方式：${how}\n\n确认后立即保存。`)) return;
    // 提交前核对打开确认框时的目标。
    await run(async () => {
      if (state.account !== targetAccount || state.role?.id !== targetCharacter || state.root !== targetRoot) {
        throw new Error('当前角色已切换，请重新读取清单');
      }
      let text = '';
      if (instanceItems.length) {
        const result = await callWithPendingId('equipment.send.batch', {
          account: state.account, character: state.role.id, reason: reason(), items: rows,
        });
        // 成功才把这批行移出清单（失败会抛错，清单原样保留，便于改完再发）。
        state.basket = state.basket.filter(item => !instanceActive(item.instance));
        renderBasket();
        text = [result.message, result.note].filter(Boolean).join(' ');
      }
      if (plainItems.length) {
        const body = {
          account: state.account, character: state.role.id, reason: reason(),
          items: plainItems.map(({ template, amount }) => ({ template, amount })),
        };
        if (delivery) body.delivery = delivery;
        const result = await callWithPendingId('grant', body);
        state.basket = [];
        renderBasket();
        text = [text, result.message, result.note].filter(Boolean).join(' ');
      }
      try { await showTab(); } catch (e) { message('操作已保存，但刷新失败：' + e.message, true); return; }
      message(text || '操作已保存');
    });
  }
  $('gmSend').onclick = onMutation(sendBasket);
  $('gmLevel').onsubmit = onMutation(async () => {
    requireRole(); const value = Number($('gmLevel').elements.value.value);
    if (!Number.isInteger(value) || value < 1 || value > 65535) throw new Error('请输入 1 至 65535 之间的等级');
    await mutate('character.edit', { account: state.account, character: state.role.id, action: 'level', value, reason: reason() }, `调整等级：${value}`);
  });
  $('gmGold').onsubmit = onMutation(async () => {
    requireRole(); const gold = Number($('gmGold').elements.gold.value);
    if (!Number.isSafeInteger(gold) || gold < 0 || gold > 4294967295 || gold === 0) throw new Error('请输入有效的金币数量');
    await mutate('grant', { account: state.account, character: state.role.id, gold, cera: 0, items: [], reason: reason() }, `增加金币：${gold}`);
  });
  $('gmCera').onsubmit = onMutation(async () => {
    requireRole(); const cera = Number($('gmCera').elements.cera.value);
    if (!Number.isSafeInteger(cera) || cera < 0 || cera > 9007199254740991 || cera === 0) throw new Error('请输入有效的点券数量');
    await mutate('grant', { account: state.account, character: state.role.id, gold: 0, cera, items: [], reason: reason() }, `增加账号点券：${cera}`);
  });
  const professionDialog = $('gmProfessionDialog'), professionForm = $('gmProfessionForm');
  let professionTarget = null;
  function refreshAwakeningOptions() {
    if (!professionTarget) return;
    const branch = Number(professionForm.elements.branch.value), select = professionForm.elements.stage;
    const allowed = professionTarget.awakening_stages?.[branch] || [0];
    const minimum = branch === professionTarget.advancement ? professionTarget.awakening : 0;
    for (const option of select.options) {
      const stage = Number(option.value), level = [0, 50, 75, 100][stage];
      option.disabled = stage < minimum || level > professionTarget.level || !allowed.includes(stage);
      option.textContent = awakeningNames[stage];
    }
    if (!select.selectedOptions.length || select.selectedOptions[0].disabled) select.value = [...select.options].find(o => !o.disabled)?.value ?? '';
    syncCustomSelect(select); // 选项被动态改写（禁用/换文案）后，自绘按钮要跟着变
  }
  async function openProfession() {
    if (state.busy) return;
    requireRole();
    state.profession = null;
    await run(showTab);
    if (!state.profession) return;
    professionTarget = { ...state.profession };
    if (!professionTarget.branches.length) throw new Error('当前职业没有可用转职分支');
    const branch = professionForm.elements.branch;
    branch.replaceChildren();
    for (const value of professionTarget.branches) branch.add(new Option(professionTarget.branch_names?.[value] || '分支', String(value)));
    branch.value = String(professionTarget.advancement || professionTarget.branches[0]);
    professionForm.elements.stage.value = String(professionTarget.awakening);
    refreshAwakeningOptions();
    syncAllCustomSelects();
    $('gmProfessionTarget').textContent = `${state.role.name} · ${professionTarget.branch_names?.[professionTarget.advancement] || '未转职'} · Lv.${professionTarget.level}`;
    $('gmProfessionError').hidden = true;
    professionDialog.showModal();
  }
  professionForm.elements.branch.onchange = refreshAwakeningOptions;
  const closeProfession = () => { if (!state.busy) professionDialog.close(); };
  $('gmProfessionClose').onclick = closeProfession;
  $('gmProfessionCancel').onclick = closeProfession;
  professionDialog.oncancel = event => { if (state.busy) event.preventDefault(); };
  professionDialog.onclose = () => { professionTarget = null; };
  professionForm.onsubmit = async event => {
    event.preventDefault();
    if (state.busy || !professionTarget) return;
    const error = $('gmProfessionError'); error.hidden = true;
    try {
      const value = Number(professionForm.elements.branch.value), stage = Number(professionForm.elements.stage.value);
      if (!value || !professionForm.elements.stage.selectedOptions.length || professionForm.elements.stage.selectedOptions[0].disabled) throw new Error('请选择角色可用的转职分支和觉醒阶段');
      const saved = await mutate('character.edit', { account: professionTarget.account, character: professionTarget.character, action: 'profession', value, stage, reason: reason() }, '', true);
      if (saved) professionDialog.close();
      else { error.textContent = $('gmStatus').textContent; error.hidden = false; }
    } catch (e) { error.textContent = e.message; error.hidden = false; }
  };
  // 角色进阶：4 个按钮共用一个参数窗口，字段按操作类型动态生成。
  const advanceDialog = $('gmAdvanceDialog'), advanceForm = $('gmAdvanceForm'), advanceFields = $('gmAdvanceFields');
  let advanceKind = '';
  function field(text, control) { const label = node('label'); label.append(text, control); return label; }
  function numberField(name, text, value, max) {
    const input = node('input'); input.name = name; input.type = 'number'; input.min = '1'; input.max = String(max); input.step = '1'; input.value = String(value); input.required = true;
    return field(text, input);
  }
  const advanceSpecs = {
    sp: {
      title: '增加 SP',
      help: '为两套技能树同时增加技能点，也可在这里增加 TP。等级、经验、装备与已添加的技能点保留。',
      build: () => {
        const select = node('select'); select.name = 'kind';
        select.add(new Option('增加 SP', 'sp'));
        select.add(new Option('增加 TP', 'tp'));
        return [field('成长类型', select), numberField('value', '增加数值', 100, 65535)];
      },
      run: async () => {
        const value = Number(advanceForm.elements.value.value), kind = advanceForm.elements.kind.value;
        if (!Number.isInteger(value) || value < 1 || value > 65535) throw new Error('请输入 1 至 65535 之间的整数');
        const label = kind === 'tp' ? 'TP' : 'SP';
        return mutate('character.edit', { account: state.account, character: state.role.id, action: kind, value, reason: reason() }, `增加 ${label}：${value}（两套技能树）`);
      }
    },
    equipment: {
      title: '开启特殊装备槽',
      help: '永久解除所选栏位的锁定；装备自身的穿戴等级和职业限制仍然有效。',
      build: () => {
        const select = node('select'); select.name = 'slots';
        for (const [value, text] of [['19', '全部特殊装备槽'], ['1', '辅助装备'], ['2', '魔法石'], ['16', '耳环']]) select.add(new Option(text, value));
        return [field('开启范围', select)];
      },
      run: async () => {
        const select = advanceForm.elements.slots;
        return mutate('character.edit', { account: state.account, character: state.role.id, action: 'equipment.unlock', value: Number(select.value), reason: reason() }, `永久开启：${select.selectedOptions[0].textContent}\n保留其他已开启栏位；不绕过装备自身的穿戴等级和职业限制。`);
      }
    },
    mainline: {
      title: '一键完成主线任务',
      help: '包含尚未接取的主线，最高到角色当前等级。先预览范围再保存，不发放经验或物品奖励，不改变奥德赛通关进度。',
      build: () => {
        const level = Number(state.profession?.level ?? state.role?.level ?? 1);
        return [numberField('level', '完成到等级', level, level)];
      },
      run: async () => {
        const input = advanceForm.elements.level, level = Number(input.value);
        if (!Number.isInteger(level) || level < 1 || level > Number(input.max)) throw new Error('目标等级不能超过角色当前等级');
        const account = state.account, character = state.role.id, operationReason = reason();
        let plan;
        await run(async () => { plan = await call('quests.mainline.preview', { account, id: character, level }); });
        if (!plan) return false;
        const blocked = plan.blocked.length ? `\n保留 ${plan.blocked.length} 个任务：前置未满足或配置待核实。\n保留的任务 ID：${plan.blocked.join('、')}` : '';
        if (!plan.quests.length) { message('此等级范围没有可批量完成的主线任务。' + blocked); return false; }
        return mutate('manage', { account, character, action: 'quests.mainline', level, plan: plan.signature, reason: operationReason }, `完成至 ${level} 级的 ${plan.quests.length} 个主线任务（包含未接任务）。\n任务 ID：${plan.quests.join('、')}${blocked}\n不发放任务奖励，不改变奥德赛通关、毕业和剧情已读状态。`);
      }
    }
  };
  async function openAdvance(kind) {
    const spec = advanceSpecs[kind];
    if (!spec) return;
    if (!state.profession) await run(showTab);
    advanceKind = kind;
    $('gmAdvanceTitle').textContent = spec.title;
    $('gmAdvanceTarget').textContent = `${state.role.name} · Lv.${state.profession?.level ?? state.role.level}`;
    advanceFields.replaceChildren(...spec.build());
    $('gmEquipmentStatus').hidden = kind !== 'equipment';
    $('gmAdvanceHelp').textContent = spec.help;
    $('gmAdvanceError').hidden = true;
    syncAllCustomSelects(); // 对话框里的下拉可能是运行时填充的，打开前刷新一次按钮文字
    advanceDialog.showModal();
  }
  for (const button of page.querySelectorAll('[data-advance]')) button.onclick = onMutation(async () => {
    if (state.busy) return;
    requireRole();
    if (button.dataset.advance === 'profession') await openProfession();
    else await openAdvance(button.dataset.advance);
  });
  const closeAdvance = () => { if (!state.busy) advanceDialog.close(); };
  $('gmAdvanceClose').onclick = closeAdvance;
  $('gmAdvanceCancel').onclick = closeAdvance;
  advanceDialog.oncancel = event => { if (state.busy) event.preventDefault(); };
  advanceDialog.onclose = () => { advanceKind = ''; $('gmEquipmentStatus').hidden = true; };
  advanceForm.onsubmit = async event => {
    event.preventDefault();
    if (state.busy || !advanceKind) return;
    const error = $('gmAdvanceError'); error.hidden = true;
    try {
      const saved = await advanceSpecs[advanceKind].run();
      if (saved) advanceDialog.close();
      else { error.textContent = $('gmStatus').textContent; error.hidden = false; }
    } catch (e) { error.textContent = e.message; error.hidden = false; }
  };
  $('gmArchive').onsubmit = onMutation(async () => {
    requireRole(); const name = $('gmArchive').elements.name.value;
    if (name !== state.role.name) throw new Error('输入的角色名不匹配');
    await mutate('manage', { account: state.account, character: state.role.id, action: 'characters.archive', name, reason: reason() }, `删除角色：${name}\n角色将从选角列表移除，原存档保留归档。`);
  });
  $('gmRefresh').onclick = () => run(async () => { if (!state.ready) await prepareConnection(); else if (!state.role) await connect(); else await showTab(); });
  $('gmPrepare').onclick = () => run(prepareConnection);
  $('gmAccount').onchange = () => run(async () => { state.account = Number($('gmAccount').value); await loadRoles(); });
  $('gmDataSearch').oninput = renderData;
  $('gmBagSearch').oninput = () => { state.bagQuery = $('gmBagSearch').value; renderBagBody(); loadBagIcons(); };
  for (const button of page.querySelectorAll('[data-bag-view]')) button.onclick = () => {
    state.bagView = button.dataset.bagView;
    for (const other of page.querySelectorAll('[data-bag-view]')) other.classList.toggle('active', other === button);
    renderBagBody();
  };
  $('gmClear').onclick = () => { state.basket = []; renderBasket(); };
  function draftKey() { requireRole(); return `dfo-gm-draft:${state.root}:${state.account}:${state.role.id}`; }
  $('gmDraftSave').onclick = onMutation(async () => { localStorage.setItem(draftKey(), JSON.stringify(state.basket)); message('当前角色的发放清单草稿已保存。'); });
  $('gmDraftLoad').onclick = onMutation(async () => {
    const raw = localStorage.getItem(draftKey()); if (!raw) throw new Error('当前角色没有清单草稿');
    const items = JSON.parse(raw);
    if (!Array.isArray(items) || items.length > 100 || items.some(i => !i || !Number.isInteger(i.template) || i.template <= 0 || i.template > 4294967295 || !Number.isInteger(i.amount) || i.amount <= 0 || i.amount > 4294967295)) throw new Error('草稿数据无效，已拒绝载入');
    state.basket = items; renderBasket(); message('已读取草稿，尚未发放。');
  });
  $('gmFilter').onsubmit = event => { event.preventDefault(); run(async () => { state.page = 1; await loadCatalog(); }); };
  $('gmFilterReset').onclick = () => run(async () => {
    $('gmFilter').reset();
    if (state.tab === 'equipment') syncRoleJobFilter();
    $('gmFilterType').value = '';
    if (state.tab === 'avatar') { state.avatarPart = 'hair'; state.avatarMember = null; }
    syncAllCustomSelects();
    state.catKey = '';
    state.page = 1;
    await loadCatalog();
  });
  $('gmFirst').onclick = () => changeCatalogPage(1);
  $('gmPrev').onclick = () => changeCatalogPage(state.page - 1);
  $('gmNext').onclick = () => changeCatalogPage(state.page + 1);
  $('gmLast').onclick = () => changeCatalogPage(catalogPageCount());
  $('gmPageSize').onchange = () => run(async () => { state.pageSize = Number($('gmPageSize').value) || 60; state.page = 1; await loadCatalog(); });
  $('gmPageGo').onclick = () => changeCatalogPage(Number($('gmPageJump').value));
  $('gmPageJump').onkeydown = event => {
    if (event.key === 'Enter') { event.preventDefault(); $('gmPageGo').click(); }
  };
  for (const button of page.querySelectorAll('[data-gm-tab]')) button.onclick = () => run(async () => { state.tab = button.dataset.gmTab; state.page = 1; state.catKey = ''; $('gmFilter').reset(); if (state.tab === 'equipment') syncRoleJobFilter(); if ($('gmFilterType')) $('gmFilterType').value = ''; syncAllCustomSelects(); await showTab(); });
  // 按 characterRow.profession 的基础职业编号 0～16 排列；转职和觉醒不改变该编号。
  // fighter/mage 为女性，at fighter/at mage 为男性。
  const jobs = [['swordman','男鬼剑士'],['fighter','女格斗家'],['gunner','男神枪手'],['mage','女魔法师'],['priest','男圣职者'],['at gunner','女神枪手'],['thief','暗夜使者'],['at fighter','男格斗家'],['at mage','男魔法师'],['demonic swordman','黑暗武士'],['creator mage','缔造者'],['at swordman','女鬼剑士'],['knight','守护者'],['demonic lancer','魔枪士'],['at priest','女圣职者'],['gun blader','枪剑士'],['archer','弓箭手']];
  const jobSelect = node('select'); jobSelect.name = 'job'; jobSelect.setAttribute('aria-label', '适用职业'); jobSelect.add(new Option('全部职业', ''));
  for (const [key, label] of jobs) jobSelect.add(new Option(label, `[${key}]`));
  const raritySelect = $('gmFilter').elements.rarity;
  $('gmFilter').insertBefore(jobSelect, raritySelect.closest('.gm-select') || raritySelect);
  // 时装工作室的预览职业下拉也用同一份职业表。
  initStudio();
  // 所有下拉都建好后再初始化自绘控件（包含上面刚插入的职业下拉）。
  initCustomSelects();
  // 品质/职业属于"选完就该生效"的筛选，不用再点一次「搜索」。
  // 用事件委托挂在表单上，而不是逐个 select 挂——这样即使某个下拉的自绘初始化失败、
  // 或者下拉被重建，过滤依然会触发（自绘控件选中时会派发真实 change 事件）。
  $('gmFilter').addEventListener('change', event => {
    const name = event.target && event.target.name;
    if (name !== 'rarity' && name !== 'job') return;
    run(async () => { state.page = 1; await loadCatalog(); });
  });
  void run(prepareConnection);
})();
