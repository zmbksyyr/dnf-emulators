// Tab 2: Inventory / Equipment / Storage + V1.8 Bulk Safe Delete
window.GM_INVENTORY = (function () {
  const { state, byId, uuid, toast, req, fmtNum, SPACE_NAMES, makeIcon, clearEl, needChar, refreshRevision } = window.GM;

  let allRows = [];
  let activeSpace = 'all';
  let bulkMode = false;
  let cargoRevision = '';
  const selectedInstances = new Set();

  function canDelete(row) {
    // Server inventory-delete allows spaces 0, 1, 3, 7 and excludes shared materials
    return row && row.instance > 0 && (row.space === 0 || row.space === 1 || row.space === 3 || row.space === 7);
  }

  function filteredRows() {
    const q = (byId('inv-search').value || '').trim().toLowerCase();
    return allRows.filter(function (row) {
      if (activeSpace !== 'all' && String(row.space) !== activeSpace) return false;
      if (q && !(String(row.item).includes(q) || (row.name || '').toLowerCase().includes(q))) return false;
      return true;
    });
  }

  function updateBulkBar() {
    const bar = byId('inv-bulk-bar');
    if (bulkMode) bar.classList.remove('hidden');
    else bar.classList.add('hidden');
    byId('inv-bulk-count').textContent = '已勾选 ' + selectedInstances.size + ' 件物品（最多单次 1024 件）';
    byId('btn-inv-bulk-toggle').textContent = bulkMode ? '退出批量删除' : '批量删除模式';
  }

  function renderGrid() {
    const grid = byId('inv-grid');
    clearEl(grid);
    const rows = filteredRows();
    if (!rows.length) {
      const empty = document.createElement('div');
      empty.className = 'card-desc';
      empty.textContent = '当前筛选条件下没有物品。';
      grid.appendChild(empty);
      return;
    }

    rows.forEach(function (row) {
      const card = document.createElement('div');
      const deletable = canDelete(row);
      card.className = 'item-card' + (bulkMode && deletable ? ' selectable' : '') + (selectedInstances.has(row.instance) ? ' selected' : '');
      card.appendChild(makeIcon(row.item));

      const meta = document.createElement('div');
      meta.className = 'item-meta';
      const nameEl = document.createElement('div');
      nameEl.className = 'item-name';
      const prefix = row.reinforce > 0 ? ('+' + row.reinforce + ' ') : '';
      nameEl.textContent = prefix + (row.name || ('#' + row.item));
      const subEl = document.createElement('div');
      subEl.className = 'item-sub';
      subEl.textContent = (SPACE_NAMES[row.space] || ('空间' + row.space)) + ' #' + row.slot + ' · ID:' + row.item + (row.quantity > 1 ? (' ×' + row.quantity) : '');
      meta.append(nameEl, subEl);
      card.appendChild(meta);

      if (!bulkMode && deletable) {
        const delBtn = document.createElement('button');
        delBtn.type = 'button';
        delBtn.className = 'btn btn-xs btn-ghost';
        delBtn.textContent = '删';
        delBtn.title = '删除此物品（需角色退回选角界面）';
        delBtn.addEventListener('click', function (ev) {
          ev.stopPropagation();
          deleteInstances([row.instance], [row.name || ('#' + row.item)]);
        });
        card.appendChild(delBtn);
      }

      if (bulkMode) {
        card.addEventListener('click', function () {
          if (!deletable) {
            toast('金库槽位或共享材料不支持直接批量删除。', 'warn');
            return;
          }
          if (selectedInstances.has(row.instance)) selectedInstances.delete(row.instance);
          else selectedInstances.add(row.instance);
          updateBulkBar();
          renderGrid();
        });
      }
      grid.appendChild(card);
    });
  }

  async function deleteInstances(instances, labels) {
    if (!needChar() || !instances.length) return;
    const preview = labels.slice(0, 6).join('、') + (labels.length > 6 ? (' 等共 ' + labels.length + ' 件') : '');
    if (!window.confirm('确认从角色「' + state.selectedChar.name + '」删除以下物品？\n' + preview + '\n\n（要求角色已退回选角界面）')) return;
    try {
      const rev = await refreshRevision();
      const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/inventory-delete', {
        accountId: state.selectedAccountId,
        requestId: uuid(),
        revision: rev,
        instances: instances
      });
      toast((res && res.notice) || ('已删除 ' + instances.length + ' 件物品。'), 'ok');
      selectedInstances.clear();
      updateBulkBar();
      await loadInventory();
    } catch (e) {
      toast(e.message, 'err');
    }
  }

  async function loadInventory() {
    if (!state.selectedAccountId || !state.selectedCharacterId) return;
    const data = await req('GET', '/gm/characters/' + state.selectedCharacterId + '/inventory?accountId=' + state.selectedAccountId);
    allRows = (data && data.rows) || [];
    selectedInstances.clear();
    updateBulkBar();
    renderGrid();

    try {
      const cargo = await req('GET', '/gm/accounts/' + state.selectedAccountId + '/cargo?characterId=' + state.selectedCharacterId);
      cargoRevision = (cargo && cargo.revision) || '';
      const info = byId('cargo-info');
      if (cargo && cargo.firstCapacity !== undefined) {
        const parts = [
          '个人金库：' + cargo.firstCapacity + ' 格',
          '个人金库2：' + (cargo.secondCapacity || 0) + ' 格',
          '账号金库：' + (cargo.accountCapacity || 0) + ' 格 · 存金 ' + fmtNum(cargo.accountGold || 0)
        ];
        info.textContent = parts.join('   |   ');
      } else if (cargo && cargo.spaces) {
        const parts = cargo.spaces.map(function (s) {
          return (SPACE_NAMES[s.space] || ('空间' + s.space)) + '：容量 ' + s.capacity + ' 格 · 存金 ' + fmtNum(s.gold);
        });
        info.textContent = parts.join('   |   ');
      } else {
        info.textContent = '金库数据已加载。';
      }
    } catch (_) {
      cargoRevision = '';
      byId('cargo-info').textContent = '';
    }
  }

  async function cargoAction(action, extra) {
    if (!needChar()) return;
    try {
      const cargo = await req('GET', '/gm/accounts/' + state.selectedAccountId + '/cargo?characterId=' + state.selectedCharacterId);
      const rev = (cargo && cargo.revision) || cargoRevision || '';
      cargoRevision = rev;
      const payload = Object.assign({
        characterId: state.selectedCharacterId,
        requestId: uuid(),
        revision: rev,
        space: Number(byId('cargo-space').value)
      }, extra || {});
      const res = await req('POST', '/gm/accounts/' + state.selectedAccountId + '/cargo/' + action, payload);
      toast((res && res.notice) || '金库操作完成。', 'ok');
      await loadInventory();
      await window.GM_APP.refreshSelected();
    } catch (e) {
      toast(e.message, 'err');
    }
  }

  function bind() {
    byId('inv-space-pills').addEventListener('click', function (ev) {
      const btn = ev.target.closest('.pill');
      if (!btn) return;
      activeSpace = btn.dataset.space;
      byId('inv-space-pills').querySelectorAll('.pill').forEach(function (p) {
        p.classList.toggle('active', p === btn);
      });
      renderGrid();
    });

    byId('inv-search').addEventListener('input', renderGrid);
    byId('btn-inv-refresh').addEventListener('click', loadInventory);

    byId('btn-inv-bulk-toggle').addEventListener('click', function () {
      bulkMode = !bulkMode;
      if (!bulkMode) selectedInstances.clear();
      updateBulkBar();
      renderGrid();
    });

    byId('btn-inv-bulk-exit').addEventListener('click', function () {
      bulkMode = false;
      selectedInstances.clear();
      updateBulkBar();
      renderGrid();
    });

    byId('btn-inv-sel-all').addEventListener('click', function () {
      filteredRows().forEach(function (r) { if (canDelete(r)) selectedInstances.add(r.instance); });
      updateBulkBar();
      renderGrid();
    });

    byId('btn-inv-sel-clear').addEventListener('click', function () {
      selectedInstances.clear();
      updateBulkBar();
      renderGrid();
    });

    byId('btn-inv-bulk-exec').addEventListener('click', function () {
      const ids = Array.from(selectedInstances);
      if (!ids.length) { toast('请先勾选要删除的物品。', 'warn'); return; }
      const labels = ids.map(function (inst) {
        const f = allRows.find(function (r) { return r.instance === inst; });
        return f ? (f.name || ('#' + f.item)) : ('#' + inst);
      });
      deleteInstances(ids, labels);
    });

    byId('btn-cargo-cap').addEventListener('click', function () {
      cargoAction('capacity', { capacity: Number(byId('cargo-cap').value) });
    });
    byId('btn-cargo-deposit').addEventListener('click', function () {
      cargoAction('gold', { amount: Number(byId('cargo-gold').value), deposit: true });
    });
    byId('btn-cargo-withdraw').addEventListener('click', function () {
      cargoAction('gold', { amount: Number(byId('cargo-gold').value), deposit: false });
    });
    byId('btn-cargo-sort').addEventListener('click', function () {
      cargoAction('sort');
    });
  }

  return { bind, load: loadInventory };
})();
