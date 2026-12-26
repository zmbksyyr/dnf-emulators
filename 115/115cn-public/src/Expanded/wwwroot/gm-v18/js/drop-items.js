(() => {
  'use strict';
  const node = (tag, text, className) => { const e = document.createElement(tag); if (text != null) e.textContent = text; if (className) e.className = className; return e; };
  function percent(value) {
    if (value == null) return '条件';
    if (value > 0 && value < 0.0001) return '<0.0001%';
    return Number(value.toFixed(4)).toLocaleString('zh-CN', { maximumFractionDigits: 4 }) + '%';
  }
  function tile(item, probabilityLabel) {
    const tile = node('div', null, 'drop-item-tile'), visual = node('div', null, 'drop-item-visual');
    const icon = createItemIcon(item.itemId, 0); icon.tabIndex = 0;
    const probability = node('span', probabilityLabel ?? percent(item.chancePercent), 'drop-item-probability');
    const count = node('span', '×' + (item.countMin === item.countMax ? item.countMin : item.countMin + '–' + item.countMax), 'drop-item-count');
    visual.append(icon, probability, count);
    const name = node('span', item.name || '#' + item.itemId, 'drop-item-name');
    tile.append(visual, name);
    tile.dataset.itemId = item.itemId;
    tile.title = (item.note || '') + ' · 物品 #' + item.itemId + (item.rolls > 1 ? ' · ' + item.rolls + ' 次独立判定' : '');
    if (item.itemId > 0 && !item.name) getItemDisplay(item.itemId).then(info => { if (tile.isConnected) { name.textContent = info.name || '#' + item.itemId; } }).catch(() => {});
    return tile;
  }
  function group(group, index) {
    const section = node('details', null, 'drop-item-group');
    section.append(node('summary', group.title + '（' + group.items.length + ' 项）'), node('p', group.note, 'hint'));
    const filter = node('input'); filter.type = 'search'; filter.placeholder = '按物品 ID 筛选'; filter.setAttribute('aria-label', group.title + '筛选');
    const grid = node('div', null, 'drop-item-grid'), more = node('button', '显示更多', 'secondary'); more.type = 'button';
    let maximum = 48, initialized = false;
    function render() { const q = filter.value.trim(); const rows = group.items.filter(i => !q || String(i.itemId).includes(q) || (i.name || '').includes(q)); grid.replaceChildren(...rows.slice(0, maximum).map(i => tile(i))); more.hidden = rows.length <= maximum; more.textContent = '显示更多（' + Math.min(maximum, rows.length) + ' / ' + rows.length + '）'; if (!rows.length) grid.append(node('p', '没有符合条件的物品。', 'hint')); }
    filter.addEventListener('input', () => { maximum = 48; render(); }); more.addEventListener('click', () => { maximum += 48; render(); });
    filter.addEventListener('keydown', event => { if (event.key === 'Enter') event.preventDefault(); });
    section.addEventListener('toggle', () => { if (section.open && !initialized) { initialized = true; render(); } });
    section.append(filter, grid, more); section.open = index === 0; if (section.open) { initialized = true; render(); } return section;
  }
  function renderGroups(target, groups) { target.replaceChildren(...groups.map(group)); if (!groups.length) target.append(node('p', '此入口没有独立掉落表；按实际战斗副本或奖励阶段查看。', 'hint')); }
  let probabilityDialog, editing;
  function editProbability(entry) {
    if (!entry.valid()) return;
    if (!probabilityDialog) {
      probabilityDialog = node('dialog', null, 'arad-number-dialog drop-probability-dialog');
      probabilityDialog.setAttribute('aria-labelledby', 'drop-probability-title');
      probabilityDialog.innerHTML = '<form><header class="arad-dialog-head"><h2 id="drop-probability-title">调整掉落概率</h2><button type="button" data-cancel aria-label="关闭概率编辑">×</button></header><div class="drop-probability-item"></div><p class="hint">调整此物品在装备池内的概率，应用后仍需保存配置。</p><label>池内概率 %<input type="number" min="0" max="100" step="any" required aria-label="池内概率 %"></label><p class="drop-probability-total" role="status"></p><footer class="arad-dialog-actions"><button type="button" class="secondary drop-probability-remove">移出物品池</button><button type="button" class="secondary" data-cancel>取消</button><button type="submit">应用概率</button></footer></form>';
      document.body.append(probabilityDialog);
      const input = probabilityDialog.querySelector('input');
      input.addEventListener('input', () => {
        if (!editing) return;
        const total = editing.otherTotal + Number(input.value);
        const status = probabilityDialog.querySelector('[role=status]');
        status.textContent = input.value === '' ? '请输入 0–100 的概率。' : `应用后池内合计 ${Number(total.toFixed(6))}%` + (Math.abs(total - 100) < 1e-8 ? '' : ' · 保存前需调整为 100%');
        status.classList.toggle('is-unbalanced', input.value === '' || Math.abs(total - 100) >= 1e-8);
      });
      probabilityDialog.querySelectorAll('[data-cancel]').forEach(button => button.onclick = () => probabilityDialog.close());
      probabilityDialog.querySelector('form').onsubmit = event => {
        event.preventDefault();
        if (!editing?.valid()) { probabilityDialog.close(); return; }
        if (!input.reportValidity()) return;
        editing.apply(Number(input.value)); probabilityDialog.close();
      };
      probabilityDialog.querySelector('.drop-probability-remove').onclick = () => {
        const focusTarget = editing?.valid() ? editing.remove() : null;
        probabilityDialog.close();
        focusTarget?.focus();
      };
      probabilityDialog.addEventListener('close', () => { editing = null; });
      document.addEventListener('dnf110:character-selected', () => probabilityDialog.close());
    }
    editing = entry;
    if (typeof hideItemTooltip === 'function') hideItemTooltip();
    const preview = tile(entry.item), input = probabilityDialog.querySelector('input');
    preview.querySelector('.gm-item-icon').tabIndex = -1;
    probabilityDialog.querySelector('.drop-probability-item').replaceChildren(preview);
    input.value = entry.item.chancePercent;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    window.GmNumeric?.enhance(input);
    probabilityDialog.showModal(); input.focus();
  }
  let materialDialog, materialEditing, materialSequence = 0;
  const materialKeys = ['itemId', 'rolls', 'chancePercent', 'countMin', 'countMax'];
  function editMaterial(entry) {
    if (!entry.valid()) return;
    if (!materialDialog) {
      materialDialog = node('dialog', null, 'arad-number-dialog drop-material-dialog');
      materialDialog.setAttribute('aria-labelledby', 'drop-material-title');
      materialDialog.innerHTML = '<form><header class="arad-dialog-head"><h2 id="drop-material-title">调整材料掉落</h2><button type="button" data-cancel aria-label="关闭材料编辑">×</button></header><div class="drop-material-body"><div class="drop-probability-item"></div><p class="hint">每次判定独立计算概率，成功后在数量范围内掉落。应用后仍需保存配置。</p><div class="drop-material-probability"></div><div class="drop-material-quantity"></div><details class="drop-material-advanced"><summary>判定次数与物品选择</summary><div class="drop-material-rolls"></div><div class="drop-material-id"></div><div class="drop-item-lookup"><input type="search" aria-label="搜索掉落材料" placeholder="材料名称或 ID"><button type="button" class="secondary" data-search>查找材料</button><div class="drop-item-results" hidden></div></div></details><p class="drop-material-summary hint" role="status"></p></div><footer class="arad-dialog-actions"><button type="button" class="secondary drop-probability-remove">移出材料表</button><button type="button" class="secondary" data-cancel>取消</button><button type="submit">应用材料</button></footer></form>';
      document.body.append(materialDialog);
      for (const [key, label, place] of [['chancePercent', '每次概率 %', 'probability'], ['countMin', '最少数量', 'quantity'], ['countMax', '最多数量', 'quantity'], ['rolls', '判定次数', 'rolls'], ['itemId', '物品 ID', 'id']]) {
        const control = node('div', null, 'drop-material-control'), wrap = node('label', label), input = node('input'); input.type = key === 'itemId' ? 'text' : 'number'; input.dataset.key = key; input.required = true;
        input.min = key === 'chancePercent' ? '0' : '1'; input.max = key === 'itemId' ? '2147483647' : '100'; input.step = key === 'chancePercent' ? 'any' : '1'; input.setAttribute('aria-label', label);
        if (key === 'itemId') { input.inputMode = 'numeric'; input.pattern = '[1-9][0-9]*'; }
        wrap.append(input); control.append(wrap); materialDialog.querySelector('.drop-material-' + place).append(control);
        if (key !== 'itemId') window.GmNumeric?.enhance(input);
      }
      const input = key => materialDialog.querySelector(`[data-key="${key}"]`);
      const results = materialDialog.querySelector('.drop-item-results'), search = materialDialog.querySelector('[type=search]');
      const refresh = () => {
        const rule = Object.fromEntries(materialKeys.map(key => [key, Number(input(key).value)]));
        input('countMax').setCustomValidity(rule.countMax < rule.countMin ? '最多数量不能小于最少数量。' : '');
        input('itemId').setCustomValidity(Number.isInteger(rule.itemId) && rule.itemId > 0 && rule.itemId <= 2147483647 ? '' : '请输入有效的物品 ID。');
        const preview = rule.itemId > 0 ? tile(rule) : node('p', '选择或输入要添加的材料', 'hint');
        preview.querySelector('.gm-item-icon')?.setAttribute('tabindex', '-1');
        materialDialog.querySelector('.drop-probability-item').replaceChildren(preview);
        materialDialog.querySelector('[role=status]').textContent = `${rule.rolls} 次独立判定 · 每次 ${percent(rule.chancePercent)} · 数量 ${rule.countMin}–${rule.countMax}`;
      };
      materialDialog.addEventListener('input', event => { if (event.target.dataset.key) refresh(); });
      materialDialog.addEventListener('invalid', event => { if (event.target.closest('.drop-material-advanced')) materialDialog.querySelector('.drop-material-advanced').open = true; }, true);
      materialDialog.querySelectorAll('[data-cancel]').forEach(button => button.onclick = () => materialDialog.close());
      materialDialog.querySelector('form').onsubmit = event => {
        event.preventDefault(); if (!materialEditing?.valid()) { materialDialog.close(); return; }
        if (!materialDialog.querySelector('form').reportValidity()) return;
        const target = materialEditing.apply(Object.fromEntries(materialKeys.map(key => [key, Number(input(key).value)])));
        materialDialog.close(); target?.focus();
      };
      materialDialog.querySelector('.drop-probability-remove').onclick = () => {
        const target = materialEditing?.valid() ? materialEditing.remove() : null;
        materialDialog.close(); target?.focus();
      };
      materialDialog.querySelector('[data-search]').onclick = async () => {
        const sequence = ++materialSequence; results.hidden = false; results.textContent = '正在查找…';
        try {
          const response = await fetch('/api/stackables?q=' + encodeURIComponent(search.value)), data = await response.json();
          if (sequence !== materialSequence || !materialDialog.open) return;
          if (!response.ok) throw Error(data.error || '材料查询失败');
          results.replaceChildren(...(data.items || []).slice(0, 20).map(item => {
            const choose = node('button', null, 'drop-item-choice'); choose.type = 'button'; choose.append(createItemIcon(item.id, 0), node('span', item.name + ' · #' + item.id));
            choose.onclick = () => { input('itemId').value = item.id; results.hidden = true; refresh(); }; return choose;
          }));
          if (!results.children.length) results.textContent = '没有找到材料，可直接输入已注册的物品 ID。';
        } catch (error) { if (sequence === materialSequence) results.textContent = error.message; }
      };
      search.onkeydown = event => { if (event.key === 'Enter') { event.preventDefault(); materialDialog.querySelector('[data-search]').click(); } };
      materialDialog.addEventListener('close', () => { materialEditing = null; materialSequence++; });
      document.addEventListener('dnf110:character-selected', () => materialDialog.close());
    }
    materialEditing = entry; materialSequence++; if (typeof hideItemTooltip === 'function') hideItemTooltip();
    for (const key of materialKeys) {
      const input = materialDialog.querySelector(`[data-key="${key}"]`); input.value = entry.item[key];
      if (key !== 'itemId') window.GmNumeric?.enhance(input);
    }
    materialDialog.querySelector('h2').textContent = entry.adding ? '添加掉落材料' : '调整材料掉落';
    materialDialog.querySelector('.drop-material-advanced').open = entry.adding;
    materialDialog.querySelector('.drop-probability-remove').hidden = entry.adding;
    materialDialog.querySelector('[type=search]').value = ''; materialDialog.querySelector('.drop-item-results').replaceChildren(); materialDialog.querySelector('.drop-item-results').hidden = true;
    const first = materialDialog.querySelector(`[data-key="${entry.adding ? 'itemId' : 'chancePercent'}"]`);
    first.dispatchEvent(new Event('input', { bubbles: true })); materialDialog.showModal(); first.focus();
  }
  function materialEditor(rule, onChange) {
    let current = { ...rule }; const row = node('button', null, 'drop-material-tile'); row.type = 'button'; row.setAttribute('aria-haspopup', 'dialog');
    const redraw = () => {
      row.dataset.itemId = current.itemId; const preview = tile(current); preview.querySelector('.gm-item-icon').tabIndex = -1;
      row.replaceChildren(preview); if (current.rolls > 1) row.append(node('span', current.rolls + ' 次判定', 'drop-material-roll-count'));
      row.setAttribute('aria-label', `材料 #${current.itemId} · ${percent(current.chancePercent)} · 数量 ${current.countMin}–${current.countMax}，调整掉落`);
    };
    row.read = () => ({ ...current });
    row.edit = (target = row.parentElement, adding = false, trigger = row) => editMaterial({
      item: current, adding, valid: () => target.isConnected && !target.closest('[hidden],fieldset:disabled') && !trigger.matches(':disabled') && (adding || row.isConnected),
      apply: next => { current = next; if (adding) target.append(row); redraw(); onChange(); return row; },
      remove: () => { const focus = row.nextElementSibling || row.previousElementSibling || target.nextElementSibling; row.remove(); onChange(); return focus; }
    });
    row.onclick = () => row.edit(); redraw(); return row;
  }
  function addMaterial(target, onChange, trigger) {
    const row = materialEditor({ itemId: '', rolls: 1, chancePercent: 100, countMin: 1, countMax: 1 }, onChange);
    row.edit(target, true, trigger);
  }
  function equipmentEditor(title, groups, configured, onChange) {
    const section = node('details', null, 'drop-equipment-editor drop-item-group'); section.open = true;
    const items = [...new Map(groups.flatMap(g => g.items).filter(i => i.equipment).map(i => [i.itemId, i])).values()];
    const summary = node('summary', title); section.append(summary);
    const mode = node('select'); mode.setAttribute('aria-label', title + '来源');
    for (const [value, label] of [['pvf', 'PVF 原装备池'], ['custom', '自定义装备物品池']]) { const option = node('option', label); option.value = value; mode.append(option); } mode.value = configured == null ? 'pvf' : 'custom';
    const body = node('div'), rows = node('div', null, 'drop-equipment-rows drop-item-grid'), sum = node('p', null, 'hint');
    const inherited = node('div', null, 'drop-inherited-items'); renderGroups(inherited, groups);
    const addPanel = node('details', null, 'drop-add-equipment'); addPanel.append(node('summary', '添加 / 查找装备'));
    const search = node('input'); search.type = 'search'; search.placeholder = '输入装备名称或 ID 查找'; search.setAttribute('aria-label', title + '搜索');
    const results = node('div', null, 'drop-item-results'), find = node('button', '查找可用装备', 'secondary'); find.type = 'button';
    search.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); find.click(); } });
    const choice = node('select'); choice.setAttribute('aria-label', title + '可用物品');
    for (const item of items) { const option = node('option', '#' + item.itemId); option.value = item.itemId; choice.append(option); }
    const add = node('button', '添加所选装备', 'secondary'); add.type = 'button';
    function read() { return mode.value === 'pvf' ? null : Object.fromEntries([...rows.children].map(row => [row.dataset.equipmentId, Number(row.dataset.probability)])); }
    function update() { const value = read(); summary.textContent = title + '（' + (value == null ? items.length : Object.keys(value).length) + ' 项）'; sum.textContent = value == null ? '沿用PVF原物品池。' : '当前合计 ' + Object.values(value).reduce((a, b) => a + b, 0) + '%；非空配置须合计100%，空表不出装备。'; }
    function append(id, value = 0, notify = true) {
      if ([...rows.children].some(row => Number(row.dataset.equipmentId) === Number(id))) return;
      const row = node('button', null, 'drop-equipment-tile'); row.type = 'button'; row.dataset.equipmentId = id; row.dataset.itemId = id; row.dataset.probability = value; row.setAttribute('aria-haspopup', 'dialog');
      const native = groups.flatMap(g => g.items).filter(i => i.itemId === Number(id));
      const item = () => ({ itemId: Number(id), name: native[0]?.name, chancePercent: Number(row.dataset.probability), countMin: native.length ? Math.min(...native.map(i => i.countMin)) : 1, countMax: native.length ? Math.max(...native.map(i => i.countMax)) : 1, note: '数量沿用命中的原生奖励槽。' });
      const redraw = () => { const preview = tile(item()); preview.querySelector('.gm-item-icon').tabIndex = -1; row.replaceChildren(preview); row.setAttribute('aria-label', `${title} · ${native[0]?.name || '#' + id} · ${percent(Number(row.dataset.probability))}，调整概率`); };
      row.onclick = () => editProbability({
        item: item(), otherTotal: [...rows.children].filter(other => other !== row).reduce((total, other) => total + Number(other.dataset.probability), 0),
        valid: () => row.isConnected && !row.matches(':disabled') && mode.value === 'custom',
        apply: probability => { row.dataset.probability = probability; redraw(); update(); onChange(); },
        remove: () => { row.remove(); update(); onChange(); return mode; }
      });
      rows.append(row); redraw(); update(); if (notify) onChange();
    }
    for (const [id, value] of Object.entries(configured || {})) append(id, value, false);
    add.onclick = () => { if (choice.value) append(choice.value, rows.children.length ? 0 : 100); };
    find.onclick = async () => { results.textContent = '正在查找…'; try { const response = await fetch('/api/equipment?q=' + encodeURIComponent(search.value) + '&limit=100&maxLevel=200'); const data = await response.json(); if (!response.ok) throw Error(data.error || '装备查询失败'); const allowed = new Set(items.map(i => i.itemId)); const found = (data.items || []).filter(i => allowed.has(i.id)); results.replaceChildren(...found.map(item => { const button = node('button', null, 'drop-item-choice'); button.type = 'button'; button.append(createItemIcon(item.id, 0), node('span', item.name + ' · #' + item.id)); button.onclick = () => append(item.id, rows.children.length ? 0 : 100); return button; })); if (!found.length) results.textContent = '当前搜索结果不在本副本的有效装备池中，可用下方 ID 列表选择。'; } catch (error) { results.textContent = error.message; } };
    mode.onchange = () => { body.hidden = mode.value === 'pvf'; inherited.hidden = !body.hidden; update(); onChange(); }; body.hidden = mode.value === 'pvf'; inherited.hidden = !body.hidden;
    addPanel.append(search, find, results, choice, add);
    body.append(sum, node('p', '悬停查看属性 · 点击物品调整概率或移出物品池', 'hint drop-equipment-help'), rows, addPanel, node('p', '仅选择本副本有效装备；在原生奖励槽触发后使用当前概率。条件子池按交集归一，数量沿用原奖励槽。', 'hint'));
    section.append(mode, inherited, body); update(); section.read = read; return section;
  }
  globalThis.GmDropItems = Object.freeze({ tile, renderGroups, materialEditor, addMaterial, equipmentEditor, percent });
})();
