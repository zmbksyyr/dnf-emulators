(() => {
  'use strict';
  const panel = document.querySelector('[data-panel="drop-rates"]');
  const tab = document.createElement('button'); tab.className = 'tab'; tab.dataset.tab = 'drop-rates'; tab.textContent = '全局掉落';
  document.querySelector('[data-tab="dungeon-rules"]').after(tab);
  const option = document.createElement('option'); option.value = 'drop-rates'; option.textContent = '全局掉落'; document.getElementById('tool-page').append(option);
  const el = name => panel.querySelector('.drop-' + name), status = panel.querySelector('[role="status"]');
  const qualities = [['common', '普通'], ['uncommon', '高级'], ['rare', '稀有'], ['unique', '神器'], ['epic', '史诗（SS）'], ['chronicle', '勇者'], ['legendary', '传说'], ['mythic', '神话'], ['primeval', '太初']];
  let state, catalog = [], names = {}, active, profile, native, fingerprint, busy = false, changed = false, touched = false;
  let confirmedAccess = {}, confirmedEarlySkill = false, writeQueue = Promise.resolve();
  function enqueueWrite(task) {
    const next = writeQueue.then(task, task);
    writeQueue = next.catch(() => {});
    return next;
  }
  let itemEditors = {};
  const comparison = document.createElement('div'); comparison.className = 'drop-comparisons'; el('columns').after(comparison);
  const sourceDetails = document.createElement('details'); sourceDetails.className = 'drop-source-details'; const sourceTitle = document.createElement('summary'); sourceTitle.textContent = 'PVF来源与配置说明'; sourceDetails.append(sourceTitle, el('native-source'), el('special-note')); comparison.after(sourceDetails);
  const triggerHost = document.createElement('fieldset'); triggerHost.className = 'drop-trigger-host'; triggerHost.append(el('triggers')); sourceDetails.before(triggerHost);
  const label = scope => names[scope.members[0].dungeonId]?.name || scope.name;
  function options(select, rows, selected) {
    select.replaceChildren(...rows.map(([value, text]) => { const o = document.createElement('option'); o.value = value; o.textContent = text; return o; }));
    if (rows.some(([value]) => String(value) === String(selected))) select.value = selected;
  }
  function field(name, key, value, integer = false) {
    const wrap = document.createElement('label'); wrap.textContent = name;
    const input = document.createElement('input'); input.type = 'number'; input.dataset.key = key;
    input.min = integer ? '1' : '0'; input.max = key === 'itemId' ? '2147483647' : '100'; input.step = integer ? '1' : 'any';
    input.value = value ?? ''; input.placeholder = '沿用原规则'; if (integer) input.required = true;
    wrap.append(input); return wrap;
  }
  const values = parent => Object.fromEntries([...parent.querySelectorAll('[data-key]')].map(input => [input.dataset.key, input.value === '' ? null : Number(input.value)]));
  const rateValues = channel => Object.fromEntries([...el('rate-table').querySelectorAll(`[data-rate-channel="${channel}"] input`)].map(input => [input.dataset.key, input.value === '' ? null : Number(input.value)]));
  function rateTable(hell = false) {
    const table = document.createElement('table'), head = table.createTHead().insertRow(), body = table.createTBody();
    table.className = 'drop-probability-table'; table.setAttribute('aria-label', '当前自定义品阶概率');
    for (const title of ['品阶', hell ? '深渊 %' : '地面 %', ...(hell ? [] : [native?.clearEquipmentConfigurable ? '结算 %' : '翻牌 %（免费 / 付费共用）'])]) {
      const cell = document.createElement('th'); cell.scope = 'col'; cell.textContent = title; head.append(cell);
    }
    for (const [index, [key, name]] of qualities.entries()) {
      const row = body.insertRow(), title = document.createElement('th'); title.scope = 'row'; title.textContent = name; title.className = 'drop-quality-' + key; row.append(title);
      for (const channel of hell ? ['ground'] : ['ground', 'cards']) {
        const cell = row.insertCell(), lbl = field(`${name} · ${channel === 'ground' ? (hell ? '深渊' : '地面') : '翻牌 / 结算'}概率 %`, key, profile[channel][key]);
        const input = lbl.querySelector('input'); input.setAttribute('aria-label', lbl.firstChild.textContent);
        lbl.firstChild.remove(); lbl.className = 'drop-rate-field'; lbl.dataset.rateChannel = channel;
        // The placeholder is a reference only; blank must remain null in the saved configuration.
        const reference = channel === 'ground' ? native?.percentages?.[index] : native?.cardPercentages?.[index] === native?.paidCardPercentages?.[index] ? native?.cardPercentages?.[index] : null;
        input.placeholder = reference == null ? '沿用' : String(reference);
        const unavailable = document.createElement('span'); unavailable.className = 'drop-rate-unavailable'; unavailable.textContent = '不适用';
        cell.append(lbl, unavailable);
      }
    }
    el('rate-table').replaceChildren(table);
  }
  function dirty() { changed = true; status.textContent = '有未保存的配置'; }
  async function requestPath(path, body) {
    const response = await fetch(path, { method: body ? 'POST' : 'GET', headers: body ? { 'Content-Type': 'application/json', 'X-GM-Request': '1' } : {}, body: body ? JSON.stringify(body) : undefined });
    const text = await response.text();
    let result = {};
    if (text) { try { result = JSON.parse(text); } catch { result = { error: text }; } }
    if (!response.ok) {
      const error = Error(result.error || ('服务端未接受配置（HTTP ' + response.status + '）'));
      error.status = response.status;
      throw error;
    }
    return result;
  }
  const request = (resource, body) => requestPath('/api/dungeon-rules/' + resource, body);
  async function run(action) {
    if (busy) return; busy = true; panel.setAttribute('aria-busy', 'true');
    panel.querySelectorAll('button,select,input').forEach(e => e.disabled = true);
    try { await action(); status.classList.remove('error'); }
    catch (error) { status.textContent = error.message; status.classList.add('error'); }
    finally { busy = false; panel.removeAttribute('aria-busy'); panel.querySelectorAll('button,select,input').forEach(e => e.disabled = false); applyMode(); }
  }
  function applyMode() {
    const available = active?.configurable !== false && native?.configurable !== false;
    el('mode').disabled = !state;
    el('mode').querySelector('option[value="custom"]').disabled = !available;
    const custom = available && el('mode').value === 'custom'; el('custom').disabled = !state || !custom; el('special').disabled = !state || !custom;
    panel.querySelectorAll('.drop-compare-editor').forEach(editor => editor.disabled = !state || !custom); triggerHost.disabled = !state || !custom;
    const groundDisabled = native?.groundDisabled === true || native?.groundRatesDisabled === true;
    const cardsDisabled = native?.cardsDisabled === true && !native?.specialCards;
    const hell = active?.special === 'hell';
    el('rate-table').hidden = el('rate-help').hidden = groundDisabled && cardsDisabled;
    for (const [name, hidden] of [['ground-trigger', hell || groundDisabled || native?.groundTriggerDisabled === true], ['card-trigger', hell || cardsDisabled]]) {
      const section = el(name); section.hidden = hidden; section.previousElementSibling.hidden = hidden;
    }
    el('triggers').hidden = el('ground-trigger').hidden && el('card-trigger').hidden;
    triggerHost.hidden = el('triggers').hidden;
    el('card-trigger').previousElementSibling.textContent = native?.clearEquipmentConfigurable ? '结算装备触发概率' : '翻牌触发概率';
    panel.querySelectorAll('.drop-ground-trigger input').forEach(e => e.disabled = !custom || groundDisabled || native?.groundTriggerDisabled === true);
    panel.querySelectorAll('.drop-card-trigger input').forEach(e => e.disabled = !custom || cardsDisabled);
    el('rate-table').querySelectorAll('[data-rate-channel]').forEach(lbl => {
      const blocked = lbl.dataset.rateChannel === 'ground' ? groundDisabled : cardsDisabled;
      lbl.closest('td')?.classList?.toggle('is-unavailable', blocked); lbl.querySelector('input').disabled = !custom || blocked;
    });
    const currentState = el('current-state');
    if (currentState) currentState.textContent = !available ? '此副本暂不支持自定义，请查看左侧规则。' : custom ? '正在编辑当前配置 · 空白沿用原规则，保存后生效。' : '当前沿用原规则 · 切换为“自定义”后可编辑右侧。';
    el('current')?.classList?.toggle('is-inherited', !custom);
    panel.querySelectorAll('[data-material-table]').forEach(section => section.querySelectorAll('.drop-material-table button').forEach(button => button.disabled = !custom || section.querySelector('select').value !== 'custom'));
    const arbMode = el('special-values').querySelector('.drop-arbitrator-material-mode');
    if (arbMode) { el('materials').hidden = el('material-add').hidden = arbMode.value !== 'custom'; el('materials').querySelectorAll('button').forEach(button => button.disabled = !custom || arbMode.value !== 'custom'); }
  }
  function remember() {
    if (!profile || !touched) return;
    if (active?.special === 'hell') {
      // Global ordinary Abyss quality weights; a dungeon's own custom profile still takes precedence on the server.
      state.traditionalHell = el('mode').value === 'custom' ? rateValues('ground') : {}; touched = false; return;
    }
    for (const [key, editor] of Object.entries(itemEditors)) profile[key] = editor.read();
    profile.custom = el('mode').value === 'custom'; profile.ground = { ...rateValues('ground'), ...values(el('ground-trigger')) }; profile.cards = { ...rateValues('cards'), ...values(el('card-trigger')) };
    if (native?.groundDisabled || native?.groundRatesDisabled) profile.ground = {};
    else if (native?.groundTriggerDisabled) { delete profile.ground.equipment; delete profile.ground.material; }
    if (native?.cardsDisabled && !native?.specialCards) profile.cards = {};
    if (['wisdom', 'watcher', 'cosmo', 'arbitrator'].includes(active.special)) {
      const key = active.special === 'arbitrator' ? 'arbitrator' : active.special === 'cosmo' ? 'cosmo' : 'wisdom';
      profile[key] = { ...values(el('special-values')), materials: [...el('materials').children].map(row => row.read()) };
      if (key === 'arbitrator' && el('special-values').querySelector('.drop-arbitrator-material-mode')?.value === 'pvf') profile[key].materials = null;
      if (active.special === 'watcher' || native?.wishDisabled) profile[key].wishEpicPercent = 0;
    }
    for (const key of ['specialGroundMaterials', 'specialClearMaterials']) {
      const section = panel.querySelector('[data-material-table="' + key + '"]');
      if (section) profile[key] = section.querySelector('select').value === 'pvf' ? null : [...section.querySelector('.drop-material-table').children].map(row => row.read());
    }
    const security = el('special-values').querySelector('[data-gaebolg-security]');
    if (security) profile.gaebolgSecurityWeights = security.querySelector('select').value === 'default' ? null :
      Object.fromEntries([...security.querySelectorAll('[data-device]')].map(input => [input.dataset.device, Number(input.value)]));
    state.profiles = state.profiles.filter(p => p.dungeonId !== profile.dungeonId || p.difficulty !== profile.difficulty); state.profiles.push(structuredClone(profile)); touched = false;
  }
  function material(rule) {
    return GmDropItems.materialEditor(rule, () => { touched = true; dirty(); });
  }
  function materialTable(key, title) {
    const section = document.createElement('section'); section.dataset.materialTable = key; section.className = 'drop-special-table';
    const heading = document.createElement('h3'); heading.textContent = title;
    const mode = document.createElement('select'); options(mode, [['pvf', 'PVF / 原规则'], ['custom', '自定义材料表']], profile[key] == null ? 'pvf' : 'custom'); mode.setAttribute('aria-label', title + '来源');
    const table = document.createElement('div'); table.className = 'drop-material-table drop-item-grid'; table.replaceChildren(...(profile[key] || []).map(material));
    const add = document.createElement('button'); add.type = 'button'; add.textContent = '添加材料'; add.className = 'secondary';
    add.addEventListener('click', () => GmDropItems.addMaterial(table, () => { touched = true; dirty(); }, add));
    const set = () => { table.hidden = add.hidden = mode.value !== 'custom'; table.querySelectorAll('button').forEach(button => button.disabled = table.hidden); }; mode.addEventListener('change', () => { set(); touched = true; dirty(); }); set();
    section.append(heading, mode, table, add); return section;
  }
  function resetComparison() {
    // Keep the original special controls alive while the previous paired rows are discarded.
    const special = el('special'); special.append(el('materials'), el('material-add'));
    el('custom').append(special); comparison.replaceChildren(); itemEditors = {};
  }
  function compareRow(key, title, groups, editor, emptyNote) {
    const row = document.createElement('section'); row.className = 'drop-compare-row'; row.dataset.compare = key;
    const heading = document.createElement('h3'); heading.textContent = title;
    const sides = document.createElement('div'); sides.className = 'drop-compare-sides';
    const left = document.createElement('div'); left.className = 'drop-compare-preview';
    const right = document.createElement('fieldset'); right.className = 'drop-compare-editor'; right.setAttribute('aria-label', title + '当前自定义');
    for (const [side, text] of [[left, 'PVF 原始掉落 · 只读'], [right, '当前自定义']]) { const caption = document.createElement('p'); caption.className = 'drop-compare-caption'; caption.textContent = text; side.append(caption); }
    const preview = document.createElement('div'); preview.className = 'drop-compare-items';
    if (groups.length) GmDropItems.renderGroups(preview, groups);
    else { const note = document.createElement('p'); note.className = 'hint drop-empty-preview'; note.textContent = emptyNote || '当前PVF预览未提供此类独立物品表；请以原始规则为准。'; preview.append(note); }
    left.append(preview); right.append(editor); sides.append(left, right); row.append(heading, sides); comparison.append(row); return row;
  }
  function buildComparison(dedicated) {
    const groups = native.itemGroups || [], used = new Set();
    const selectItems = predicate => groups.map(group => {
      const items = group.items.filter(item => predicate(group, item));
      if (items.length) items.forEach(item => used.add(item));
      return { ...group, items };
    }).filter(group => group.items.length);
    for (const [channel, key, title] of [['ground', 'groundEquipmentItems', '地面装备'], ['cards', 'cardEquipmentItems', '翻牌 / 结算装备']]) {
      const selected = selectItems((group, item) => group.equipmentChannel === channel && item.equipment);
      if (selected.length) {
        const editor = GmDropItems.equipmentEditor(title + '物品池', selected, profile[key], () => { touched = true; dirty(); });
        itemEditors[key] = editor; compareRow(key, title, selected, editor);
      }
    }
    const materialGroups = groups.flatMap(group => { const items = group.items.filter(item => !item.equipment); return items.length ? [{ ...group, items }] : []; });
    if (dedicated) {
      const controls = document.createElement('div'); controls.className = 'drop-dedicated-materials'; controls.append(el('materials'), el('material-add'));
      materialGroups.forEach(group => group.items.forEach(item => used.add(item)));
      compareRow('dedicatedMaterials', '专属材料', materialGroups, controls);
    } else {
      for (const [key, title, channel] of [['specialGroundMaterials', '首领地面材料', 'ground'], ['specialClearMaterials', '通关 / 阶段结算材料', 'cards']]) {
        const editor = panel.querySelector('[data-material-table="' + key + '"]'); if (!editor) continue;
        const selected = materialGroups.filter(group => {
          // Paid rewards are independent of the free-clear material replacement.
          if (/付费/.test(group.title)) return false;
          if (group.equipmentChannel) return group.equipmentChannel === channel;
          if (channel === 'cards' && native.groundDisabled) return true;
          if (channel === 'ground' && native.clearMaterialsDisabled) return true;
          return channel === 'ground' ? /地面|首领/.test(group.title) : /通关|结算|材料牌/.test(group.title);
        }).map(group => ({ ...group, items: group.items.filter(item => !used.has(item)) })).filter(group => group.items.length);
        selected.forEach(group => group.items.forEach(item => used.add(item)));
        compareRow(key, title, selected, editor);
      }
    }
    const remaining = groups.map(group => ({ ...group, items: group.items.filter(item => !used.has(item)) })).filter(group => group.items.length);
    if (remaining.length) {
      const details = document.createElement('details'); details.className = 'drop-source-details drop-extra-preview';
      const summary = document.createElement('summary'); summary.textContent = '其他PVF原始奖励（保留独立规则）'; const preview = document.createElement('div'); GmDropItems.renderGroups(preview, remaining); details.append(summary, preview); comparison.append(details);
    }
    const special = el('special');
    if (el('special-values').children.length) {
      const holder = document.createElement('div'); holder.className = 'drop-special-controls'; holder.append(special); comparison.append(holder);
    } else special.hidden = true;
  }
  function securityTable() {
    const section = document.createElement('section'); section.dataset.gaebolgSecurity = ''; section.className = 'drop-special-table';
    const heading = document.createElement('h3'); heading.textContent = '安全装置抽取权重';
    const note = document.createElement('p'); note.textContent = native.gaebolgSecurity.source + ' 当前预览难度激活 ' + native.gaebolgSecurity.count + ' 个装置。';
    const mode = document.createElement('select'); mode.setAttribute('aria-label', '安全装置权重来源');
    options(mode, [['default', '服务端等权默认（PVF无权重）'], ['custom', '自定义权重']], profile.gaebolgSecurityWeights == null ? 'default' : 'custom');
    const rows = document.createElement('div'); rows.className = 'drop-security-weights';
    for (const device of native.gaebolgSecurity.devices) {
      const lbl = document.createElement('label'); lbl.textContent = '装置 ID ' + device.id + ' 权重 ';
      const input = document.createElement('input'); input.type = 'number'; input.min = '0'; input.max = '1000000'; input.step = '1'; input.required = true; input.dataset.device = device.id;
      input.value = profile.gaebolgSecurityWeights?.[device.id] ?? device.defaultWeight;
      input.addEventListener('input', () => { touched = true; dirty(); }); lbl.append(input); rows.append(lbl);
    }
    const set = () => { rows.hidden = mode.value === 'default'; }; mode.addEventListener('change', () => { set(); touched = true; dirty(); }); set();
    section.append(heading, note, mode, rows); return section;
  }
  async function displayHell() {
    el('special-note').textContent = '';
    const configured = state.traditionalHell || {};
    profile = { custom: qualities.some(([key]) => configured[key] != null), ground: structuredClone(configured), cards: {} };
    touched = false; el('mode').value = profile.custom ? 'custom' : 'pvf';
    el('members').textContent = '深渊（全局）· 当前DOF 115 台改深渊的追加装备按此品阶抽取；已有副本自定义配置优先。触发次数、基础奖励和进度沿用当前版本规则。';
    native = await request('drop-preview', { scope: 'hell', dungeonId: 0, difficulty: 0, mode: Number(el('difficulty').value) || 1, includeItems: false });
    el('ground-trigger').replaceChildren(); el('card-trigger').replaceChildren(); rateTable(true);
    const table = document.createElement('table'), head = document.createElement('tr');
    for (const text of ['品阶', '深渊 %']) { const cell = document.createElement('th'); cell.textContent = text; head.append(cell); } table.append(head);
    qualities.forEach(([, name], i) => { const row = document.createElement('tr'); for (const text of [name, native.percentages[i] ?? '无此装备池']) { const cell = document.createElement('td'); cell.textContent = text; row.append(cell); } table.append(row); });
    el('native').replaceChildren(table); el('native-source').textContent = native.source + '。';
    el('special').hidden = true;
    applyMode();
  }
  async function display() {
    active = catalog.find(s => s.key === el('scope').value); if (!active) return;
    resetComparison();
    if (active.special === 'hell') return displayHell();
    const id = active.members[0].dungeonId, difficulty = el('difficulty').value === 'all' ? null : Number(el('difficulty').value);
    const existing = state.profiles.find(p => p.dungeonId === id && p.difficulty === difficulty);
    const inherited = difficulty == null ? null : state.profiles.find(p => p.dungeonId === id && p.difficulty == null);
    const exact = state.overrides.find(p => p.dungeonId === id && p.difficulty === difficulty)?.rates;
    const fallback = state.overrides.find(p => p.dungeonId === id && p.difficulty == null)?.rates;
    // Old trigger fields were inert. Migrate only effective quality probabilities.
    const legacy = Object.fromEntries(qualities.map(([key]) => [key, active.normal105
      ? state.normal105?.[key] ?? null : exact?.[key] ?? fallback?.[key] ?? state.defaults?.[key] ?? null]));
    profile = existing ? structuredClone(existing) : inherited ? { ...structuredClone(inherited), difficulty } : { dungeonId: id, difficulty, custom: qualities.some(([key]) => legacy[key] != null), ground: structuredClone(legacy), cards: structuredClone(legacy) };
    touched = false; el('mode').value = profile.custom ? 'custom' : 'pvf';
    el('members').textContent = label(active) + ' · ID ' + id + (difficulty == null ? ' · 全难度默认，已有单独难度配置优先' : ' · 仅修改此难度') + (existing ? '' : ' · 尚未单独保存，沿用现有服务器配置');
    native = await request('drop-preview', { scope: active.key, dungeonId: id, difficulty: difficulty ?? active.difficulties[0], includeItems: true });
    el('ground-trigger').replaceChildren(field('装备掉落 %', 'equipment', profile.ground.equipment), field('材料掉落 %', 'material', profile.ground.material));
    el('card-trigger').replaceChildren(field(native.clearEquipmentConfigurable ? '结算装备触发 %' : '翻牌装备触发 %', 'equipment', profile.cards.equipment));
    rateTable();
    const table = document.createElement('table'), head = document.createElement('tr');
    for (const text of ['品阶', '地面 %', '翻牌 %（免费 / 付费）']) { const cell = document.createElement('th'); cell.textContent = text; head.append(cell); } table.append(head);
    qualities.forEach(([, name], i) => { const row = document.createElement('tr'); for (const text of [name, native.percentages[i] ?? '无此装备池', `${native.cardPercentages[i] ?? '不适用'} / ${native.paidCardPercentages?.[i] ?? '不适用'}`]) { const cell = document.createElement('td'); cell.textContent = text; row.append(cell); } table.append(row); }); el('native').replaceChildren(table);
    const facts = (native.groundTriggers || []).map(r => ['普通怪', '精英怪', '绿名怪', '首领'][r.monsterType] + '：装备 ' + r.equipment + '% / 材料 ' + r.material + '%').join('；');
    el('native-source').textContent = native.source + '。基准等级 ' + native.basisLevel + ' 的通用触发示例：' + facts + '。' + (native.cardsDisabled ? '此副本 PVF 禁止普通翻牌。' : '免费翻牌基准 ' + native.freeCardTrigger + '%，付费 ' + native.paidCardTrigger + '%；免费结果还受探索率影响。') + '特殊奖励使用该副本独立规则。';
    if (native.configurable === false) { el('native').replaceChildren(); el('native-source').textContent = native.source; }
    else if (native.dedicated) { el('native').replaceChildren(); el('native-source').textContent = native.source + '。' + native.specialSource; }
    else if (native.specialCards && !native.groundTriggers?.length) el('native-source').textContent = native.source + '。' + native.specialSource;
    else if (native.specialCards) el('native-source').textContent += ' 上表仅为通用表；专属结算按其 PVF 奖励组逐次抽取，装备触发参数作用于其中的装备抽取。';
    el('special').hidden = false;
    const dedicated = ['wisdom', 'watcher', 'cosmo', 'arbitrator'].includes(active.special); el('material-add').hidden = !dedicated; el('materials').hidden = false;
    el('special-values').replaceChildren(); el('materials').replaceChildren(); el('special-note').textContent = (native.specialSource || '本副本使用独立奖励规则；通用地面与普通翻牌参数在上方分别配置。') + ' ' + (native.configurationNote || '');
    if (dedicated) {
      const key = active.special === 'arbitrator' ? 'arbitrator' : active.special === 'cosmo' ? 'cosmo' : 'wisdom', special = structuredClone(profile.custom ? profile[key] || native.specialDefaults || state[key] : native.specialDefaults || state[key]);
      if (active.special === 'watcher' && !profile.wisdom) special.materials = [];
      const fields = key === 'arbitrator' ? [['equipmentPercent', '首领装备触发 %'], ['materialPercent', 'PVF材料触发 %'], ['energyEquipmentCount', '满能量史诗数量（0暂停兑换）'], ['safetyTwoPercent', '完全均衡二有效权重 %'], ['safetyThreePercent', '完全均衡三有效权重 %'], ['safetyFourPercent', '完全均衡四有效权重 %'], ['energyType', '能量表现'], ['safetyTwoType', '二有效表现'], ['safetyThreeType', '三有效表现'], ['safetyFourType', '四有效表现']] : key === 'cosmo' ? [['harlemPercent', '哈林史诗 %'], ['tayberrsPercent', '泰波尔斯史诗 %']] : [['epicPercent', '史诗 %'], ['mythicPercent', '神话 %'], ...(active.special === 'watcher' || native?.wishDisabled ? [] : [['wishEpicPercent', '史诗命中后许愿 %']])];
      if (key === 'arbitrator') for (const [k] of fields) special[k] ??= native.specialDefaults[k];
      el('special-values').replaceChildren(...fields.map(([k, name]) => { if (['energyType', 'safetyTwoType', 'safetyThreeType', 'safetyFourType'].includes(k)) { const f = document.createElement('label'); f.textContent = name + '（GM映射）'; const select = document.createElement('select'); select.dataset.key = k; options(select, (native.presentationTypes || []).map(p => [p.value, p.label]), special[k]); f.append(select); return f; } const f = field(name, k, special[k]), input = f.querySelector('input'); input.required = true; if (k === 'energyEquipmentCount') { input.step = '1'; input.max = '4'; } return f; })); el('materials').replaceChildren(...(special.materials || []).map(material));
      if (key === 'arbitrator') { const mode = document.createElement('select'); mode.className = 'drop-arbitrator-material-mode'; mode.setAttribute('aria-label', '仲裁者材料来源'); options(mode, [['pvf', 'PVF材料池'], ['custom', '自定义材料表（空表禁用）']], special.materials == null ? 'pvf' : 'custom'); mode.addEventListener('change', () => { touched = true; dirty(); applyMode(); }); el('special-values').append(mode); }
      if (native.specialDefaults) el('special-note').textContent += ' 原规则：' + fields.map(([k, name]) => name + ' ' + native.specialDefaults[k]).join('，') + '。';
    } else if (native.configurable !== false) {
      el('special-values').replaceChildren(...(native.groundDisabled ? [] : [materialTable('specialGroundMaterials', '首领地面材料')]), ...(native.clearMaterialsDisabled ? [] : [materialTable('specialClearMaterials', '通关 / 阶段结算材料')]));
      el('special-note').textContent += ' 自定义材料表替换对应材料，保留装备和任务掉落；空表禁用材料。无地面奖励的玩法只配置结算表。';
      if (native.groundDisabled) el('special-note').textContent += ' 此副本没有首领地面奖励，地面配置已禁用。';
    }
    if (native.gaebolgSecurity) el('special-values').append(securityTable());
    buildComparison(dedicated);
    applyMode();
  }
  async function chooseScope() {
    active = catalog.find(s => s.key === el('scope').value);
    if (active?.special === 'hell') { options(el('difficulty'), [[1, '当前DOF 115 台改深渊']], '1'); await display(); return; }
    options(el('difficulty'), [['all', '全难度默认'], ...(active?.difficulties || []).map(d => [d, ['普通', '冒险', '勇士', '王者', '噩梦'][d] || '难度 ' + d])], 'all'); await display();
  }
  async function chooseRegion() {
    const old = el('scope').value, region = Number(el('region').value);
    options(el('scope'), catalog.filter(s => s.regions.some(r => r.id === region)).map(s => [s.key, label(s) + (s.configurable === false ? ' · 配置未接入' : s.special ? ' · 特殊' : '') + ' [' + s.members[0].dungeonId + ']']), old); await chooseScope();
  }
  function access() {
    state.access = Object.fromEntries([...panel.querySelectorAll('[data-access]')].filter(e => e.dataset.access !== 'earlySkillCustomization').map(e => [e.dataset.access, e.checked]));
  }
  function showAccess() {
    panel.querySelectorAll('[data-access]').forEach(e => {
      e.checked = e.dataset.access === 'earlySkillCustomization'
        ? state.earlySkillCustomization === true
        : state.access?.[e.dataset.access] === true;
    });
  }
  function restoreConfirmedAccess() {
    panel.querySelectorAll('[data-access]').forEach(e => {
      e.checked = e.dataset.access === 'earlySkillCustomization'
        ? confirmedEarlySkill === true
        : confirmedAccess?.[e.dataset.access] === true;
    });
    if (state) {
      state.access = structuredClone(confirmedAccess || {});
      state.earlySkillCustomization = confirmedEarlySkill === true;
    }
  }
  async function reload() {
    if (changed && !confirm('重新读取会放弃未保存的草稿，是否继续？')) return;
    const results = await Promise.all([request('drop-rates'), request('drop-regions'), request('names')]);
    state = results[0]; state.profiles ||= []; state.access ||= {}; confirmedAccess = structuredClone(state.access); confirmedEarlySkill = state.earlySkillCustomization === true; catalog = results[1].scopes; fingerprint = results[1].pvfFingerprint; names = results[2].dungeons || results[2];
    // The 09-26 per-dungeon editor dropped the global ordinary Abyss weights (traditionalHell) the server still applies.
    if (!catalog.some(s => s.key === 'hell')) catalog = [{ key: 'hell', name: '深渊（全局）', members: [{ dungeonId: 0, difficulties: 1 }], regions: [{ id: -200, name: '全局玩法' }], special: 'hell', difficulties: [] }, ...catalog];
    const regions = [...new Map(catalog.flatMap(s => s.regions).map(r => [r.id, r])).values()].sort((a, b) => a.id - b.id);
    options(el('region'), regions.map(r => [r.id, r.name + ' [' + r.id + ']']), el('region').value); showAccess(); el('pvf-warning').hidden = true; el('pvf-warning').querySelector('input').checked = false;
    await chooseRegion(); changed = false; status.textContent = '已读取服务端配置';
  }
  el('reload').addEventListener('click', () => run(reload));
  el('region').addEventListener('change', () => run(async () => { remember(); await chooseRegion(); }));
  el('scope').addEventListener('change', () => run(async () => { remember(); await chooseScope(); }));
  el('difficulty').addEventListener('change', () => run(async () => { remember(); await display(); }));
  // Switching edit mode must not rebuild the inputs or discard a blank, not-yet-edited draft.
  el('mode').addEventListener('change', () => { touched = true; dirty(); applyMode(); });
  function saveAccessImmediate(changedKey, changedValue) {
    if (!state) return Promise.resolve();
    status.textContent = changedKey === 'earlySkillCustomization' ? '正在保存技能进化开关…' : '正在保存全局开关…';
    status.classList.remove('error');
    return enqueueWrite(async () => {
      try {
        if (changedKey === 'earlySkillCustomization') {
          const saved = await requestPath('/api/dungeon-rules/early-skill-customization', { enabled: changedValue, revision: state.revision });
          state.revision = saved.revision;
          state.earlySkillCustomization = saved.enabled === true;
          confirmedEarlySkill = state.earlySkillCustomization;
          showAccess();
          status.classList.remove('error');
          status.textContent = changed ? '技能进化开关已保存；其他配置仍有未保存的草稿' : '技能进化开关已保存到服务端文件并生效';
          return;
        }
        const latest = await request('drop-rates');
        if (latest.revision !== state.revision) {
          restoreConfirmedAccess();
          status.textContent = '配置冲突：服务端配置已被其他窗口修改，已保留当前草稿并恢复原开关。请导出草稿或“重新读取”后再修改。';
          status.classList.add('error');
          return;
        }
        const targetAccess = { ...(latest.access || {}), [changedKey]: changedValue };
        const payload = { ...latest, access: targetAccess };
        const saved = await request('drop-rates', payload);
        state.revision = saved.revision;
        state.access = structuredClone(saved.access || {});
        confirmedAccess = structuredClone(state.access);
        if (typeof saved.earlySkillCustomization === 'boolean') {
          state.earlySkillCustomization = saved.earlySkillCustomization;
          confirmedEarlySkill = saved.earlySkillCustomization;
        }
        showAccess();
        status.classList.remove('error');
        status.textContent = changed ? '全局开关已保存；其他配置仍有未保存的草稿' : '全局开关已保存到服务端文件并生效';
      } catch (error) {
        restoreConfirmedAccess();
        status.textContent = (error.status === 409 ? '配置冲突（409）：' : '全局开关保存失败（已恢复原状态，可重试）：') + error.message;
        status.classList.add('error');
      }
    });
  }
  panel.querySelectorAll('[data-access]').forEach(e => e.addEventListener('change', event => saveAccessImmediate(event.target.dataset.access, event.target.checked))); panel.addEventListener('input', event => { if (event.target.dataset.key) { touched = true; dirty(); } });
  el('materials').classList.add('drop-item-grid');
  el('material-add').addEventListener('click', () => GmDropItems.addMaterial(el('materials'), () => { touched = true; dirty(); }, el('material-add')));
  panel.querySelector('form').addEventListener('submit', event => { event.preventDefault(); run(() => enqueueWrite(async () => {
    if (!state) throw Error('请先读取服务端配置。'); if (!el('pvf-warning').hidden && !el('pvf-warning').querySelector('input').checked) throw Error('请先核对不同 PVF 来源的导入配置。');
    remember(); access(); GmDropTransfer.validate(state); state = await request('drop-rates', state); confirmedAccess = structuredClone(state.access || {}); confirmedEarlySkill = state.earlySkillCustomization === true; showAccess(); changed = false; await display(); status.textContent = '已保存到服务端文件并生效';
  })); });
  el('export').addEventListener('click', () => run(async () => {
    if (!state) throw Error('请先读取服务端配置。'); remember(); access();
    const data = GmDropTransfer.exportSettings(state, { pvfFingerprint: fingerprint });
    const url = URL.createObjectURL(new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' }));
    const previous = el('download'); if (previous) { URL.revokeObjectURL(previous.href); previous.remove(); }
    const a = document.createElement('a'); a.className = 'drop-download'; a.href = url; a.download = '全局掉落-' + new Date().toISOString().slice(0, 10) + '.json'; a.textContent = '再次下载配置文件'; status.after(a); a.click();
    status.textContent = '已生成配置文件；若未开始下载，请点击下载链接。文件不含角色数据或本机路径';
  }));
  el('import').addEventListener('click', () => { if (!state) { status.textContent = '请先读取服务端配置。'; return; } el('file').click(); });
  el('file').addEventListener('change', () => run(async () => {
    const file = el('file').files[0]; el('file').value = ''; if (!file) return; if (file.size > GmDropTransfer.maximumBytes) throw Error('配置文件不能超过 2MB。');
    const raw = await file.text(), text = raw.charCodeAt(0) === 0xFEFF ? raw.slice(1) : raw, imported = GmDropTransfer.importSettings(text, state.revision);
    if (changed && !confirm('导入会替换当前未保存的草稿，是否继续？')) return;
    state = imported; state.profiles ||= []; state.access ||= {}; state.earlySkillCustomization = confirmedEarlySkill; touched = false; changed = true; showAccess(); el('pvf-warning').hidden = JSON.parse(text).metadata?.pvfFingerprint === fingerprint; el('pvf-warning').querySelector('input').checked = false;
    await display(); status.textContent = '已导入草稿，检查后点击“保存并生效”';
  }));
  const observer = new MutationObserver(() => { if (!panel.hidden && !state && !busy) run(reload); }); observer.observe(panel, { attributes: true, attributeFilter: ['hidden'] });
  tab.onclick = () => {
    document.querySelectorAll('[data-panel]').forEach(p => p.hidden = p !== panel);
    document.querySelectorAll('[data-tab]').forEach(button => { button.classList.toggle('active', button === tab); button.removeAttribute('aria-current'); });
    tab.setAttribute('aria-current', 'page'); document.getElementById('tool-page').value = 'drop-rates';
    document.body.classList.remove('studio-mode'); history.replaceState(null, '', '#drop-rates');
    if (!state && !busy) run(reload);
  };
  if (location.hash === '#drop-rates') tab.click();
  window.addEventListener('beforeunload', event => { if (changed) { event.preventDefault(); event.returnValue = ''; } });
})();
