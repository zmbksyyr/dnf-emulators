// Tab 3 (Equipment + Upgrade/Custom Options + Basket) & Tab 4 (Stackables + Package Preview)
window.GM_ITEMS = (function () {
  const { state, byId, uuid, toast, req, RARITY_NAMES, makeIcon, clearEl, showModalDetail, closeModalDetail, needChar } = window.GM;

  const PAGE_SIZE = 30;

  async function loadCategories() {
    if (state.categories) return;
    try {
      const cats = await req('GET', '/gm/items/categories');
      state.categories = cats;
      const sel = byId('eq-type');
      clearEl(sel);
      const allOpt = document.createElement('option');
      allOpt.value = '';
      allOpt.textContent = '全部部位';
      sel.appendChild(allOpt);
      const list = ((cats && cats.categories) || []).filter(function (c) { return c.kind === 'equipment'; });
      list.forEach(function (t) {
        const val = t.type || '';
        if (!val) return;
        const opt = document.createElement('option');
        opt.value = val;
        opt.textContent = val + ' (' + (t.count || 0) + ')';
        sel.appendChild(opt);
      });
    } catch (_) {}
  }

  function renderBasket() {
    const strip = byId('eq-basket-list');
    byId('eq-basket-count').textContent = '待发篮 ' + state.eqBasket.length + ' / 9';
    clearEl(strip);
    if (!state.eqBasket.length) {
      strip.classList.add('hidden');
      return;
    }
    strip.classList.remove('hidden');
    state.eqBasket.forEach(function (item, idx) {
      const tag = document.createElement('span');
      tag.className = 'basket-tag';
      tag.textContent = item.name + ' (#' + item.id + ') ';
      const rm = document.createElement('button');
      rm.type = 'button';
      rm.className = 'btn btn-xs btn-ghost';
      rm.textContent = '×';
      rm.addEventListener('click', function () {
        state.eqBasket.splice(idx, 1);
        renderBasket();
      });
      tag.appendChild(rm);
      strip.appendChild(tag);
    });
  }

  async function sendEquipmentIds(ids, customOpts) {
    if (!needChar()) return;
    try {
      const upgrade = Math.max(0, Math.min(31, Number(byId('eq-upgrade').value) || 0));
      const amp = Math.max(0, Math.min(4, Number(byId('eq-amp').value) || 0));
      const forge = Math.max(0, Math.min(8, Number(byId('eq-forge').value) || 0));
      const res = await req('POST', '/gm/tool/mail', {
        accountId: state.selectedAccountId,
        characterId: state.selectedCharacterId,
        requestId: uuid(),
        itemIds: ids,
        equipment: {
          upgradeLevel: upgrade,
          amplifyType: amp,
          forgingLevel: forge,
          customOptionIds: customOpts && customOpts.length ? customOpts : null
        }
      });
      toast((res && res.message) || ('已发送 ' + ids.length + ' 件装备至游戏邮箱！'), 'ok');
    } catch (e) {
      toast(e.message, 'err');
    }
  }

  async function openCustomModal(item) {
    try {
      const data = await req('GET', '/gm/items/' + item.id + '/custom-options');
      const pool = (data && (data.options || data.pool || data.items || (Array.isArray(data) ? data : []))) || [];
      const chosen = new Set();
      showModalDetail('自定义词条 & 预览 · ' + item.name + ' (#' + item.id + ')', function (body) {
        if (!pool.length) {
          const p = document.createElement('p');
          p.className = 'card-desc';
          p.textContent = '该装备没有可选的自定义词条池，可直接按当前强化/增幅/锻造参数发送。';
          body.appendChild(p);
        } else {
          const hint = document.createElement('p');
          hint.className = 'card-desc';
          hint.textContent = '最多勾选 4 条自定义词条，然后点击下方发送：';
          body.appendChild(hint);

          const list = document.createElement('div');
          list.className = 'rules-list';
          pool.slice(0, 120).forEach(function (opt) {
            const oid = opt.id !== undefined ? opt.id : opt.optionId;
            const row = document.createElement('label');
            row.className = 'toggle-lbl';
            const cb = document.createElement('input');
            cb.type = 'checkbox';
            cb.addEventListener('change', function () {
              if (cb.checked) {
                if (chosen.size >= 4) { cb.checked = false; toast('最多选择 4 条词条。', 'warn'); return; }
                chosen.add(Number(oid));
              } else {
                chosen.delete(Number(oid));
              }
            });
            const sp = document.createElement('span');
            sp.textContent = '[' + oid + '] ' + (opt.name || opt.description || opt.text || '词条');
            row.append(cb, sp);
            list.appendChild(row);
          });
          body.appendChild(list);
        }

        const foot = document.createElement('div');
        foot.className = 'modal-foot';
        const sendBtn = document.createElement('button');
        sendBtn.type = 'button';
        sendBtn.className = 'btn btn-gold';
        sendBtn.textContent = '带所选词条发送到邮箱';
        sendBtn.addEventListener('click', async function () {
          await sendEquipmentIds([item.id], Array.from(chosen));
          closeModalDetail();
        });
        foot.appendChild(sendBtn);
        body.appendChild(foot);
      });
    } catch (e) {
      toast('读取词条失败：' + e.message, 'warn');
    }
  }

  async function searchEquipment(page) {
    await loadCategories();
    state.eqPage = Math.max(0, page || 0);
    const params = new URLSearchParams();
    params.set('kind', 'equipment');
    params.set('limit', String(PAGE_SIZE));
    params.set('offset', String(state.eqPage * PAGE_SIZE));
    const q = byId('eq-q').value.trim();
    if (q) params.set('q', q);
    const tp = byId('eq-type').value;
    if (tp) params.set('type', tp);
    const rar = byId('eq-rarity').value;
    if (rar !== '') params.set('rarity', rar);
    const minLv = byId('eq-minlv').value;
    if (minLv) params.set('minLevel', minLv);
    const maxLv = byId('eq-maxlv').value;
    if (maxLv) params.set('maxLevel', maxLv);

    const tbody = byId('eq-tbody');
    clearEl(tbody);
    try {
      const pageData = await req('GET', '/gm/items/browse?' + params.toString());
      const items = (pageData && (pageData.rows || pageData.items)) || [];
      const total = (pageData && pageData.total) || 0;
      const totalPages = Math.max(1, Math.ceil(total / PAGE_SIZE));
      byId('eq-page-info').textContent = '第 ' + (state.eqPage + 1) + ' / ' + totalPages + ' 页（共 ' + total + ' 件）';

      items.forEach(function (item) {
        const tr = document.createElement('tr');
        const tdIcon = document.createElement('td'); tdIcon.appendChild(makeIcon(item.id));
        const tdId = document.createElement('td'); tdId.textContent = String(item.id);
        const tdName = document.createElement('td');
        tdName.className = 'rarity-' + Math.min(6, item.rarity || 0);
        tdName.textContent = item.name || ('#' + item.id);
        const tdType = document.createElement('td');
        tdType.textContent = (item.type || '-') + ' · ' + (item.rarityName || RARITY_NAMES[item.rarity] || item.rarity);
        const tdLv = document.createElement('td'); tdLv.textContent = 'Lv.' + (item.level || 0);
        const tdOp = document.createElement('td');
        const ops = document.createElement('div'); ops.className = 'inline-controls';

        const btnSend = document.createElement('button');
        btnSend.type = 'button'; btnSend.className = 'btn btn-xs btn-gold'; btnSend.textContent = '直接发';
        btnSend.addEventListener('click', function () { sendEquipmentIds([item.id]); });

        const btnAdd = document.createElement('button');
        btnAdd.type = 'button'; btnAdd.className = 'btn btn-xs btn-primary'; btnAdd.textContent = '+篮';
        btnAdd.addEventListener('click', function () {
          if (state.eqBasket.length >= 9) { toast('待发篮最多 9 件装备。', 'warn'); return; }
          state.eqBasket.push({ id: item.id, name: item.name || ('#' + item.id) });
          renderBasket();
        });

        const btnCustom = document.createElement('button');
        btnCustom.type = 'button'; btnCustom.className = 'btn btn-xs btn-ghost'; btnCustom.textContent = '词条';
        btnCustom.addEventListener('click', function () { openCustomModal(item); });

        ops.append(btnSend, btnAdd, btnCustom);
        tdOp.appendChild(ops);
        tr.append(tdIcon, tdId, tdName, tdType, tdLv, tdOp);
        tbody.appendChild(tr);
      });
    } catch (e) {
      toast('搜索装备失败：' + e.message, 'err');
    }
  }

  async function openPackagePreview(item) {
    try {
      const data = await req('GET', '/gm/items/' + item.id + '/package');
      showModalDetail('礼包组成透视 · ' + item.name + ' (#' + item.id + ')', function (body) {
        const list = (data && (data.items || data.entries || data.contents || [])) || [];
        if (!list.length) {
          const p = document.createElement('p');
          p.className = 'card-desc';
          p.textContent = '该物品不含嵌套礼包内容，或为普通消耗品/材料。';
          body.appendChild(p);
          return;
        }
        const tbl = document.createElement('table');
        tbl.className = 'data-table';
        tbl.innerHTML = '<thead><tr><th>图标</th><th>子物品 ID</th><th>名称</th><th>数量</th></tr></thead><tbody></tbody>';
        const tb = tbl.querySelector('tbody');
        list.forEach(function (sub) {
          const sid = sub.item || sub.itemId || sub.id;
          const tr = document.createElement('tr');
          const c1 = document.createElement('td'); c1.appendChild(makeIcon(sid));
          const c2 = document.createElement('td'); c2.textContent = String(sid);
          const c3 = document.createElement('td'); c3.textContent = sub.name || ('#' + sid);
          const c4 = document.createElement('td'); c4.textContent = '×' + (sub.count || sub.quantity || 1);
          tr.append(c1, c2, c3, c4);
          tb.appendChild(tr);
        });
        body.appendChild(tbl);
      });
    } catch (e) {
      toast(e.message, 'warn');
    }
  }

  async function searchStackables(page) {
    state.stPage = Math.max(0, page || 0);
    const params = new URLSearchParams();
    const kind = byId('st-kind').value;
    if (kind) params.set('kind', kind);
    params.set('limit', String(PAGE_SIZE));
    params.set('offset', String(state.stPage * PAGE_SIZE));
    const q = byId('st-q').value.trim();
    if (q) params.set('q', q);
    const rar = byId('st-rarity').value;
    if (rar !== '') params.set('rarity', rar);

    const tbody = byId('st-tbody');
    clearEl(tbody);
    try {
      const pageData = await req('GET', '/gm/items/browse?' + params.toString());
      const items = (pageData && (pageData.rows || pageData.items)) || [];
      const total = (pageData && pageData.total) || 0;
      const totalPages = Math.max(1, Math.ceil(total / PAGE_SIZE));
      byId('st-page-info').textContent = '第 ' + (state.stPage + 1) + ' / ' + totalPages + ' 页（共 ' + total + ' 件）';

      items.forEach(function (item) {
        const tr = document.createElement('tr');
        const tdIcon = document.createElement('td'); tdIcon.appendChild(makeIcon(item.id));
        const tdId = document.createElement('td'); tdId.textContent = String(item.id);
        const tdName = document.createElement('td');
        tdName.className = 'rarity-' + Math.min(6, item.rarity || 0);
        tdName.textContent = item.name || ('#' + item.id);
        const tdKind = document.createElement('td');
        tdKind.textContent = (item.type || item.kind || '-') + ' · ' + (item.rarityName || RARITY_NAMES[item.rarity] || item.rarity);
        const tdOp = document.createElement('td');
        const ops = document.createElement('div'); ops.className = 'inline-controls';

        const qtyInput = document.createElement('input');
        qtyInput.type = 'number'; qtyInput.min = '1'; qtyInput.max = '99999';
        qtyInput.value = byId('st-qty').value || '1';
        qtyInput.className = 'input input-xs';

        const btnSend = document.createElement('button');
        btnSend.type = 'button'; btnSend.className = 'btn btn-xs btn-gold'; btnSend.textContent = '发邮件';
        btnSend.addEventListener('click', async function () {
          if (!needChar()) return;
          try {
            const cnt = Math.max(1, Number(qtyInput.value) || 1);
            await req('POST', '/gm/tool/stackable-mail', {
              accountId: state.selectedAccountId,
              characterId: state.selectedCharacterId,
              requestId: uuid(),
              itemId: item.id,
              count: cnt
            });
            toast('已发送 ' + (item.name || ('#' + item.id)) + ' ×' + cnt + ' 至游戏邮箱！', 'ok');
          } catch (e) { toast(e.message, 'err'); }
        });

        const btnPkg = document.createElement('button');
        btnPkg.type = 'button'; btnPkg.className = 'btn btn-xs btn-ghost'; btnPkg.textContent = '礼包';
        btnPkg.addEventListener('click', function () { openPackagePreview(item); });

        ops.append(qtyInput, btnSend, btnPkg);
        tdOp.appendChild(ops);
        tr.append(tdIcon, tdId, tdName, tdKind, tdOp);
        tbody.appendChild(tr);
      });
    } catch (e) {
      toast('搜索物品失败：' + e.message, 'err');
    }
  }

  function bind() {
    byId('btn-eq-search').addEventListener('click', function () { searchEquipment(0); });
    byId('eq-q').addEventListener('keydown', function (ev) { if (ev.key === 'Enter') searchEquipment(0); });
    byId('btn-eq-prev').addEventListener('click', function () { searchEquipment(state.eqPage - 1); });
    byId('btn-eq-next').addEventListener('click', function () { searchEquipment(state.eqPage + 1); });
    byId('btn-eq-clear-basket').addEventListener('click', function () { state.eqBasket = []; renderBasket(); });
    byId('btn-eq-send-basket').addEventListener('click', async function () {
      if (!state.eqBasket.length) { toast('待发篮为空。', 'warn'); return; }
      await sendEquipmentIds(state.eqBasket.map(function (x) { return x.id; }));
      state.eqBasket = [];
      renderBasket();
    });

    byId('btn-st-search').addEventListener('click', function () { searchStackables(0); });
    byId('st-q').addEventListener('keydown', function (ev) { if (ev.key === 'Enter') searchStackables(0); });
    byId('btn-st-prev').addEventListener('click', function () { searchStackables(state.stPage - 1); });
    byId('btn-st-next').addEventListener('click', function () { searchStackables(state.stPage + 1); });
  }

  return { bind, loadEquipment: function () { return searchEquipment(state.eqPage); }, loadStackables: function () { return searchStackables(state.stPage); } };
})();
