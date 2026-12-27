// Tab 5 (Weiyang) & Tab 6 (Shared Cubes / Souls)
window.GM_WEIYANG_CUBES = (function () {
  const { state, byId, uuid, toast, req, fmtNum, makeIcon, clearEl, needChar } = window.GM;

  let oddSelected = [];

  async function loadWeiyang(force) {
    if (!force && state.weiyangCatalog) {
      renderWeiyangItems();
      return;
    }
    try {
      const cat = await req('GET', '/gm/tool/weiyang/catalog');
      state.weiyangCatalog = cat;
      renderWeiyangItems();
    } catch (e) {
      const box = byId('wy-options-box');
      clearEl(box);
      const p = document.createElement('p');
      p.className = 'card-desc';
      p.textContent = '未央目录暂不可用：' + e.message;
      box.appendChild(p);
    }
  }

  function renderWeiyangItems() {
    const cat = state.weiyangCatalog;
    if (!cat) return;
    const kind = byId('wy-kind').value;
    const sel = byId('wy-item');
    clearEl(sel);
    const isOdd = kind === 'jade' || kind === 'soul';
    const items = (isOdd
      ? (cat.odds || cat.oddItems || []).filter(function (o) { return !o.kind || o.kind === kind; })
      : (cat.compasses || cat.compassItems || [])) || [];
    items.forEach(function (it) {
      const id = it.item !== undefined ? it.item : (it.id !== undefined ? it.id : it.itemId);
      const opt = document.createElement('option');
      opt.value = String(id);
      opt.textContent = (it.name || ('#' + id)) + ' (#' + id + ')';
      sel.appendChild(opt);
    });

    const box = byId('wy-options-box');
    clearEl(box);
    oddSelected = [];
    const optList = (isOdd ? (cat.oddOptions || cat.options || []) : (cat.compassOptions || [])) || [];
    if (!optList.length) {
      const p = document.createElement('p');
      p.className = 'card-desc';
      p.textContent = '当前类型无额外词条选项，可直接发送到游戏邮箱。';
      box.appendChild(p);
      return;
    }

    optList.slice(0, 60).forEach(function (o) {
      const card = document.createElement('div');
      card.className = 'wy-opt-card';
      const lbl = document.createElement('label');
      lbl.className = 'toggle-lbl';
      const cb = document.createElement('input');
      cb.type = 'checkbox';
      const sp = document.createElement('span');
      sp.textContent = '[' + o.id + '] ' + (o.label || o.name || ('词条 ' + o.id));
      lbl.append(cb, sp);
      card.appendChild(lbl);

      let valInput = null;
      if (isOdd) {
        const maxVal = o.maximum !== undefined ? o.maximum : 100;
        const minVal = o.minimum !== undefined ? o.minimum : 1;
        valInput = document.createElement('input');
        valInput.type = 'number';
        valInput.className = 'input input-sm';
        valInput.value = String(maxVal);
        valInput.min = String(minVal);
        valInput.max = String(maxVal);
        valInput.title = '范围：' + minVal + ' ~ ' + maxVal;
        card.appendChild(valInput);
      }

      cb.addEventListener('change', function () {
        if (cb.checked) {
          if (oddSelected.length >= 4) {
            cb.checked = false;
            toast('最多勾选 4 条未央词条。', 'warn');
            return;
          }
          oddSelected.push({ id: o.id, input: valInput });
        } else {
          oddSelected = oddSelected.filter(function (x) { return x.id !== o.id; });
        }
      });
      box.appendChild(card);
    });
  }

  async function sendWeiyang() {
    if (!needChar()) return;
    const kind = byId('wy-kind').value;
    const itemId = Number(byId('wy-item').value);
    if (!itemId) { toast('请选择未央物品。', 'warn'); return; }
    const trade = byId('wy-trade').value;
    const count = Math.max(1, Math.min(20, Number(byId('wy-count').value) || 1));

    const isOdd = kind === 'jade' || kind === 'soul';
    const itemPayload = { kind: kind, item: itemId, trade: kind === 'compass' ? '' : trade, count: count };
    if (isOdd && oddSelected.length) {
      itemPayload.oddOptions = oddSelected.map(function (x) {
        return { id: x.id, value: Number(x.input ? x.input.value : 0) };
      });
    } else if (kind === 'compass' && oddSelected.length) {
      itemPayload.compassOptions = oddSelected.map(function (x) { return x.id; });
    }

    try {
      const res = await req('POST', '/gm/tool/weiyang-mail', {
        accountId: state.selectedAccountId,
        characterId: state.selectedCharacterId,
        requestId: uuid(),
        item: itemPayload
      });
      toast((res && res.message) || '未央物品已发送至游戏邮箱！', 'ok');
    } catch (e) {
      toast(e.message, 'err');
    }
  }

  async function loadCubes() {
    if (!state.selectedAccountId || !state.selectedCharacterId) return;
    const tbody = byId('cubes-tbody');
    clearEl(tbody);
    try {
      const data = await req('GET', '/gm/tool/characters/' + state.selectedCharacterId + '/cubes?accountId=' + state.selectedAccountId);
      const items = (data && data.items) || [];
      items.forEach(function (row) {
        const tr = document.createElement('tr');
        const c1 = document.createElement('td'); c1.appendChild(makeIcon(row.itemId));
        const c2 = document.createElement('td'); c2.textContent = String(row.itemId);
        const c3 = document.createElement('td'); c3.textContent = row.name || ('#' + row.itemId);
        const c4 = document.createElement('td'); c4.textContent = fmtNum(row.count);
        const c5 = document.createElement('td');
        const inp = document.createElement('input');
        inp.type = 'number'; inp.min = '0'; inp.max = '9999999';
        inp.value = String(row.count);
        inp.className = 'input input-sm';
        c5.appendChild(inp);
        const c6 = document.createElement('td');
        const btn = document.createElement('button');
        btn.type = 'button'; btn.className = 'btn btn-xs btn-primary'; btn.textContent = '覆写';
        btn.addEventListener('click', async function () {
          try {
            const res = await req('POST', '/gm/accounts/' + state.selectedAccountId + '/material', {
              item: row.itemId,
              count: Number(inp.value) || 0
            });
            toast((res && res.notice) || '已更新共享材料数量。', 'ok');
            await loadCubes();
          } catch (e) { toast(e.message, 'err'); }
        });
        c6.appendChild(btn);
        tr.append(c1, c2, c3, c4, c5, c6);
        tbody.appendChild(tr);
      });
    } catch (e) {
      toast('读取晶体仓库失败：' + e.message, 'err');
    }
  }

  function bind() {
    byId('wy-kind').addEventListener('change', renderWeiyangItems);
    byId('btn-wy-reload').addEventListener('click', function () { loadWeiyang(true); });
    byId('btn-wy-send').addEventListener('click', sendWeiyang);

    byId('btn-cubes-max').addEventListener('click', async function () {
      if (!needChar()) return;
      try {
        const res = await req('POST', '/gm/local/cubes-max', {
          accountId: state.selectedAccountId,
          clearAmount: Number(byId('cube-max-clear').value) || 10000,
          coloredAmount: Number(byId('cube-max-color').value) || 2000,
          soulAmount: Number(byId('cube-max-soul').value) || 500
        });
        toast((res && res.message) || '已一键补满全部晶块与灵魂！', 'ok');
        await loadCubes();
      } catch (e) { toast(e.message, 'err'); }
    });
  }

  return { bind, loadWeiyang: function () { return loadWeiyang(false); }, loadCubes };
})();
