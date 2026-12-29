(() => {
  'use strict';
  const byId = id => document.getElementById(id);
  const $ = sel => document.querySelector(sel);

  // ========== 首次使用红字提醒（未配置服务端/客户端路径时显示） ==========
  let _hintAt = 0;
  async function ensureFirstRunHint() {
    const el = byId('first-run-hint');
    if (!el) return;
    const now = Date.now();
    if (now - _hintAt < 3000) return;
    _hintAt = now;
    try {
      const st = await (await fetch('/api/status', { cache: 'no-store' })).json();
      el.hidden = !!(st && st.databaseAvailable && st.clientDirectory);
    } catch (e) {
      el.hidden = false;
    }
  }

  // ========== 背包 / 装备页签：批量删除 ==========
  const inventoryBulk = { active: false, sel: new Set(), busy: false, online: false };

  async function refreshBulkOnline() {
    const c = selected;
    if (!c) { inventoryBulk.online = false; renderBulkBar(); return; }
    try {
      const j = await (await fetch(`/gmtool/online?cid=${c.id}`)).json();
      inventoryBulk.online = !!(j && j.online);
    } catch (e) {
      inventoryBulk.online = false;
    }
    renderBulkBar();
  }

  function ensureBulkStyles() {
    if (document.getElementById('gmtool-bulk-style')) return;
    const st = document.createElement('style');
    st.id = 'gmtool-bulk-style';
    st.textContent = `
      .inventory-toolbar .gmtool-bulk-btn { margin-left: 6px; }
      .inventory-tile.bulk-selected { outline: 2px solid #ff3344 !important; outline-offset: -2px; box-shadow: 0 0 0 4px rgba(255,51,68,.25); }
      .inventory-bulk-bar { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; margin: 8px 0 4px; padding: 6px 10px; border: 1px solid rgba(255,51,68,.5); border-radius: 6px; background: rgba(255,51,68,.08); }
      .inventory-bulk-bar b { color: #ff5566; }
      .inventory-bulk-bar button { padding: 4px 10px; }
      .inventory-bulk-bar button[disabled] { opacity: .5; }
      .inventory-tile.bulk-selected .inventory-visual::after { content: '✓'; position: absolute; top: 2px; right: 2px; width: 18px; height: 18px; line-height: 18px; text-align: center; border-radius: 50%; background: #ff3344; color: #fff; font-size: 12px; font-weight: 700; }
    `;
    document.head.append(st);
  }

  function bulkRows() {
    const keys = [...inventoryBulk.sel];
    return inventoryView.rows.filter(r => keys.includes(inventoryKey(r)) && inventoryCanDelete(r));
  }

  function renderBulkBar() {
    const bar = document.getElementById('gmtool-bulk-bar');
    if (!bar) return;
    const n = bulkRows().length;
    bar.querySelector('.gmtool-bulk-count').textContent = `已选 ${inventoryBulk.sel.size} 格 · 可删除 ${n} 件`;
    const doBtn = bar.querySelector('.gmtool-bulk-do');
    doBtn.disabled = inventoryBulk.busy || n === 0;
    doBtn.title = '点击后校验角色在线状态，角色在线将不执行删除';
    bar.querySelector('.gmtool-bulk-all').disabled = inventoryBulk.busy;
  }

  function exitBulk() {
    inventoryBulk.active = false;
    inventoryBulk.sel.clear();
    inventoryBulk.busy = false;
    const bar = document.getElementById('gmtool-bulk-bar');
    if (bar) bar.hidden = true;
    const enter = document.getElementById('gmtool-bulk-enter');
    if (enter) enter.hidden = false;
    if (typeof renderInventory === 'function') renderInventory();
  }

  async function runBulkDelete() {
    if (inventoryBulk.busy) return;
    // 在线校验交给服务端逐格事务（角色级 409 权威判定），不再用不可靠的 quests 预检
    const rows = bulkRows();
    if (!rows.length) return;
    const c = selected;
    if (!c || !onlineAdminReady) { message('请先选择角色并确认 GM 在线接口就绪。', 'error'); return; }
    const shown = rows.slice(0, 6).map(r => `  · ${inventoryName(r)} × ${r.count}（${inventoryLabel(r)} ${r.slot}）`).join('\n');
    const more = rows.length > 6 ? `\n  …… 另有 ${rows.length - 6} 件` : '';
    if (!window.confirm(`⚠ 批量删除 ${rows.length} 件物品：\n\n${shown}${more}\n\n将从「${c.name}」的背包/仓库中删除这些整格物品（金币/复活币/胜点不受影响）。\n删除走服务端事务，失败项会保留并提示。确认删除？`)) return;
    inventoryBulk.busy = true;
    renderBulkBar();
    let ok = 0, fail = 0;
    const failed = [];
    try {
      // 在线删除走服务端事务（/api → /gm/characters/{id}/inventory-delete），不再直改库
      const resp = await fetch(`/api/characters/${c.id}/delete-items`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ items: rows.map(r => ({ listType: r.listType, slot: r.slot, itemId: r.itemId, revision: r.revision, instance: r.instance })) }),
      });
      const j = await resp.json();
      if (j && j.online) {
        alert('⚠ 当前有角色在线，无法删除物品。\n\n请将角色退出到选角界面后，刷新本页再删除。');
        return;
      }
      if (!resp.ok || !j || !j.message) throw new Error((j && j.error) || '删除接口无响应');
      if (j.ok === false) { message(j.message || '删除失败', 'error'); return; }
      // 按服务端实际 done/failed 计数（部分失败也要如实展示，不再全算成功）
      if (typeof j.done === 'number' && typeof j.failed === 'number') {
        ok = j.done;
        fail = j.failed;
        if (fail && j.message) failed.push(j.message);
        if (ok) for (const row of rows) inventoryBulk.sel.delete(inventoryKey(row));
      } else {
        ok = rows.length;
        for (const row of rows) inventoryBulk.sel.delete(inventoryKey(row));
      }
    } catch (e) {
      fail = rows.length;
      for (const row of rows) failed.push(`${inventoryName(row)}：${e.message}`);
    }
    inventoryBulk.busy = false;
    if (ok) await loadInventory();
    if (fail) {
      message(`批量删除完成：成功 ${ok} 件，失败 ${fail} 件。\n${failed.slice(0, 5).join('\n')}`, 'warning');
    } else {
      message(`批量删除完成：成功删除 ${ok} 件。`);
    }
    if (!inventoryBulk.sel.size) exitBulk();
    else renderBulkBar();
  }

  function ensureBulkDelete() {
    const toolbar = document.querySelector('.inventory-toolbar');
    const grid = document.getElementById('inventory-grid');
    if (!toolbar || !grid || document.getElementById('gmtool-bulk-enter')) return;
    ensureBulkStyles();
    // 进入按钮
    const enter = document.createElement('button');
    enter.id = 'gmtool-bulk-enter';
    enter.type = 'button';
    enter.className = 'gmtool-bulk-btn';
    enter.textContent = '批量删除';
    enter.title = '进入选择模式：勾选多个物品后批量删除';
    toolbar.append(enter);
    // 选择模式操作栏
    const bar = document.createElement('div');
    bar.id = 'gmtool-bulk-bar';
    bar.className = 'inventory-bulk-bar';
    bar.hidden = true;
    const count = document.createElement('b');
    count.className = 'gmtool-bulk-count';
    bar.append(count);
    const allBtn = document.createElement('button');
    allBtn.type = 'button';
    allBtn.className = 'gmtool-bulk-all secondary';
    allBtn.textContent = '全选当前';
    const clearBtn = document.createElement('button');
    clearBtn.type = 'button';
    clearBtn.className = 'secondary';
    clearBtn.textContent = '清空选择';
    const doBtn = document.createElement('button');
    doBtn.type = 'button';
    doBtn.className = 'gmtool-bulk-do write';
    doBtn.textContent = '删除所选';
    doBtn.style.background = '#c33';
    doBtn.style.borderColor = '#c33';
    const exitBtn = document.createElement('button');
    exitBtn.type = 'button';
    exitBtn.className = 'secondary';
    exitBtn.textContent = '退出';
    bar.append(allBtn, clearBtn, doBtn, exitBtn);
    toolbar.after(bar);  // 插到工具栏之后、.inventory-board 之外（board 是 2 列 grid，内部不能多插元素）

    enter.addEventListener('click', () => {
      inventoryBulk.active = true;
      inventoryBulk.sel.clear();
      enter.hidden = true;
      bar.hidden = false;
      renderBulkBar();
      renderInventory();
      message('已进入批量删除模式：点击物品格子勾选，可点「全选当前」选当前筛选结果。');
    });
    allBtn.addEventListener('click', () => {
      if (inventoryBulk.busy) return;
      const query = byId('inventory-query').value.trim().toLowerCase();
      for (const row of inventoryView.rows) {
        if (inventoryView.group !== 'all' && inventoryGroup(row) !== inventoryView.group) continue;
        if (query && !`${inventoryName(row)} ${row.itemId}`.toLowerCase().includes(query)) continue;
        if (inventoryCanDelete(row)) inventoryBulk.sel.add(inventoryKey(row));
      }
      renderBulkBar();
      renderInventory();
    });
    clearBtn.addEventListener('click', () => {
      if (inventoryBulk.busy) return;
      inventoryBulk.sel.clear();
      renderBulkBar();
      renderInventory();
    });
    doBtn.addEventListener('click', runBulkDelete);
    exitBtn.addEventListener('click', exitBulk);

    // 选择模式下拦截格子点击（勾选而非看详情）
    document.addEventListener('click', e => {
      if (!inventoryBulk.active) return;
      const tile = e.target.closest('.inventory-tile');
      if (!tile) return;
      e.preventDefault();
      e.stopPropagation();
      if (inventoryBulk.busy) return;
      const key = tile.dataset.inventoryKey;
      const row = inventoryView.rows.find(r => inventoryKey(r) === key);
      if (!row) return;
      if (!inventoryCanDelete(row)) { message('该格不可删除（已穿戴或空槽/官方不支持）。', 'warning'); return; }
      if (inventoryBulk.sel.has(key)) inventoryBulk.sel.delete(key);
      else inventoryBulk.sel.add(key);
      renderBulkBar();
      renderInventory();
    }, true);
  }

  // renderInventory 之后叠加勾选标记（monkey-patch 官方渲染）
  const _origRenderInventory = window.renderInventory;
  if (typeof _origRenderInventory === 'function') {
    window.renderInventory = function () {
      _origRenderInventory();
      if (!inventoryBulk.active) return;
      for (const tile of document.querySelectorAll('.inventory-tile')) {
        const key = tile.dataset.inventoryKey;
        if (inventoryBulk.sel.has(key)) tile.classList.add('bulk-selected');
        else tile.classList.remove('bulk-selected');
      }
    };
  }

  // ========== 单件删除：拦截官方 delete-item，改走 1.0.5 服务端事务（角色级在线校验，不再直改库） ==========
  const __origManage = window.manage || (typeof manage !== 'undefined' ? manage : null);
  if (typeof __origManage === 'function') {
    window.manage = async function (action, data) {
      if (action === 'delete-item' && selected && data) {
        const listType = Number(data.listType), slot = Number(data.slot);
        if (Number.isInteger(listType) && Number.isInteger(slot)) {
          try {
            const resp = await fetch(`/api/characters/${selected.id}/delete-item`, {
              method: 'POST',
              headers: { 'Content-Type': 'application/json' },
              body: JSON.stringify({
                listType, slot,
                expectedItemId: data.expectedItemId,
                expectedRevision: data.expectedRevision,
              }),
            });
            const j = await resp.json();
            if (j && j.online) {
              alert('⚠ 当前有角色在线，无法删除物品。\n\n请将角色退出到选角界面后，刷新本页再删除。');
              return;
            }
            if (!resp.ok || !j) throw new Error((j && j.error) || '删除接口无响应');
            if (j.ok === false) { message(j.message || '删除失败', 'error'); return; }
            message(j.message || '已删除该格物品。');
            if (typeof refresh === 'function') refresh();
          } catch (e) {
            message(`删除失败：${e.message}`, 'error');
          }
          return;
        }
      }
      return __origManage(action, data);
    };
  }

  // ========== 一键毕业（角色属性页 · 删除角色下方） ==========
  const gmtoolState = { db: '', dbOk: false, sets: [], defaultSet: '', premiumDays: 14, goldTarget: 0, cashTarget: 0, rosterMax: 105, forgeMax: 8 };

  // 单独发放勾选项定义（key → 名称 + 物品预览清单）；buildPatchPanel 渲染勾选框，
  // runGmTool 的确认提示与物品预览都引用这里
  const GITEM_DEFS = [
    { key: 'clothes', label: '毕业装扮', items: '海御灵神器装扮套装礼盒×1 #490719662、神器克隆皮肤装扮礼盒×1 #490719909、神器克隆装扮套装自选礼盒×1 #490720304、神器克隆武器装扮礼盒×1 #490719908；光翼天使×1 #490719258、机甲×1 #490719259、神兽×1 #490719257' },
    { key: 'pet', label: '宠物和宝珠', items: '宁芙仙女×1 #400991307 / 星际追踪者×1 #400991337、宠物宝珠礼盒×1 #490718496' },
    { key: 'aura', label: '光环', items: '童话之森林幻境×1 #401590491 / 梦幻森林之清晨×1 #401590489' },
    { key: 'wy', label: '辟邪玉', items: '史诗辟邪玉·玉玺×1 #400410174' },
    { key: 'title', label: '毕业称号', items: '大奥秘库之主宰×1 #400330814' },
    { key: 'charm', label: '快捷栏装备', items: '事件视界×1 #400360043' },
    { key: 'unlock', label: '扩容', items: '背包 56 格、个人金库 1/2→264 格、账号金库→PVF 最大档位' },
    { key: 'bag-expand', label: '背包扩容', items: '背包 56 格' },
    { key: 'storage-expand', label: '仓库扩容', items: '个人金库 1/2→264 格、账号金库→PVF 最大档位' },
    { key: 'resource', label: '资源', items: '金币×3亿、点券+50万、无色小晶块×10000、有色小晶块各×2000、灵魂各×500' },
    { key: 'contract', label: '黑钻与商城契约', items: '黑钻 365 天 + 全套商城契约（霸王 / 达人 / 成长 / 晶体契约）365 天' },
  ];

  function buildPatchPanel() {
    if (document.querySelector('.gmtool-root')) return;
    const anchor = document.querySelector('[data-panel="overview"] .character-danger');
    if (!anchor) return;
    const root = document.createElement('div');
    root.className = 'gmtool-root character-danger';
    root.innerHTML = `
      <style>
        .gmtool-root.character-danger { flex-wrap: wrap; }
        .gmtool-root .hint { font-size: 15px; color: #d6e6f5; line-height: 1.8; flex-basis: 100%; }
        .gmtool-root .gmtool-credit { color: #b8c8da; font-size: 13px; margin-top: 2px; }
        .gmtool-root label { font-size: 14px; }
        .gmtool-root button { font-size: 14px; }
        .gmtool-root .gmtool-ops { display: flex; align-items: center; gap: 12px; flex-shrink: 0; }
        .gmtool-root .gmtool-ops .write { background: #2f6fb3; border-color: #2f6fb3; }
        .gmtool-root #gmtool-set { min-width: 240px; }
        .gmtool-root .gmtool-log { flex-basis: 100%; max-width: 100%; white-space: pre-wrap; word-break: break-all; overflow-wrap: anywhere; }
        .gmtool-root .gmtool-fill-block { max-width: 100%; box-sizing: border-box; overflow-wrap: anywhere; }
        .gmtool-root .gmtool-fill-block .hint { max-width: 100%; overflow-wrap: anywhere; word-break: break-word; }
      </style>
      <div>
        <h3>一键毕业</h3>
      </div>
      <div class="gmtool-ops">
        <select id="gmtool-set"></select>
        <select id="gmtool-mode" title="发放模式">
          <option value="full">毕业装备 + 其他全部</option>
          <option value="no-gear">不发毕业装备（其他照发）</option>
          <option value="gear-only">只发毕业装备（其他不发）</option>
          <optgroup label="—— 单独发放 ——">
            <option value="items:clothes">单独：毕业装扮</option>
            <option value="items:pet">单独：宠物和宝珠</option>
            <option value="items:aura">单独：光环</option>
            <option value="items:wy">单独：辟邪玉</option>
            <option value="items:title">单独：毕业称号</option>
            <option value="items:charm">单独：快捷栏装备</option>
            <option value="items:unlock">单独：背包与金库扩容</option>
            <option value="items:bag-expand">单独：背包扩容（56格）</option>
            <option value="items:storage-expand">单独：金库扩容</option>
            <option value="items:resource">单独：资源（金币/点券/晶块/灵魂）</option>
            <option value="items:contract">单独：黑钻与商城契约（365天）</option>
          </optgroup>
        </select>
        <select id="gmtool-amp" title="毕业装备强化/增幅等级（0~31，默认 18）">
          <option value="auto">增幅等级：默认 18</option>
        </select>
        <button id="gmtool-grad" type="button" class="write">发放</button>
      </div>
      <pre id="gmtool-mode-preview" class="gmtool-log" style="flex-basis:100%; margin-top:8px; font-size:12px; color:#cfe3f7;" aria-live="polite"></pre>
      <p class="hint">发送毕业全套：换装 / 毕业装备 / 扩容 / 换装称号（月华遮蔽者） / 毕业装扮礼盒邮件（神器装扮+克隆礼盒，不再穿身上） / 宠物 / 光环 / 辟邪玉 / 称号 / 快捷栏装备「事件视界」 / 金币点券小晶块补足 / 星辉共鸣一键满级 / 装扮栏642格·预设10页·收集箱放满（已发项目自动跳过）。</p>
      <p class="hint gmtool-credit">感谢 JO佬 提供</p>
      <pre id="gmtool-log" class="gmtool-log" aria-live="polite"></pre>
      <div class="gmtool-fill-block" style="flex-basis:100%; margin-top:10px; padding:10px 12px; border:1px solid rgba(255,51,68,.55); border-radius:6px; background:rgba(255,51,68,.10);">
        <b style="color:#ff4455; font-size:15px;">⚠ 一键建满账号（高危操作）</b>
        <p class="hint" style="margin:6px 0 8px; color:#ffd9de; font-size:13px;">将<strong>清空该账号全部角色与账号数据</strong>（角色/背包/邮件/时装/技能/点券/材料仓/皮肤仓库/金库/契约等），按 71 职业清单重建角色（剑魂/鬼泣/狂战士…），满级模式发放除毕业装备外全部物品，并<strong>通过服务端完成三次觉醒</strong>（直写觉醒会缺技能数据导致坏档，已改为服务端觉醒）。执行前自动备份；执行后必须<b>重启服务端</b>才生效。账号内任一角色在线将拒绝执行。</p>
        <div style="display:flex; align-items:center; gap:10px; flex-wrap:wrap;">
          <label for="gmtool-fill-account" style="font-size:14px; color:#ffd9de;">选择账号</label>
          <select id="gmtool-fill-account" style="min-width:220px;">
            <option value="">— 请选择账号 —</option>
          </select>
          <label for="gmtool-fill-level" style="font-size:14px; color:#ffd9de;">角色等级</label>
          <select id="gmtool-fill-level" style="min-width:120px;">
            <option value="full">满级 Lv115</option>
            <option value="lvl1">1级（从零练起）</option>
          </select>
          <button id="gmtool-fill" type="button" style="background:#c33; border-color:#c33; font-size:14px;">一键建满账号</button>
          <button id="gmtool-fill-refresh" type="button" style="font-size:13px;" title="重新加载账号列表（角色数刷新）">刷新账号列表</button>
          <button id="gmtool-awaken" type="button" style="font-size:13px;" title="对所选账号全部角色通过服务端完成三次觉醒（可修复已坏档角色）">一键三次觉醒</button>
          <button id="gmtool-fix-archive" type="button" style="font-size:13px;" title="修复打不了本/进训练场/任务冲突等坏档：115级三觉满经验 + 卡门解锁 + 补全1026条剧情任务 + 清任务冲突 + 清奇迹加速训练残留">存档修复</button>
        </div>
        <pre id="gmtool-fill-log" class="gmtool-log" style="margin-top:6px;" aria-live="polite"></pre>
      </div>
    `;
    anchor.before(root);  // 一键毕业插在删除角色之前（2026-10-17 调换顺序）

    (function () {
      const ampSel = byId('gmtool-amp');
      for (let lv = 0; lv <= 31; lv++) {
        const opt = document.createElement('option');
        opt.value = String(lv);
        opt.textContent = lv === 0 ? '增幅等级：0（无强化）' : `增幅等级：${lv}`;
        ampSel.appendChild(opt);
      }
    })();

    // ===== 下拉发放模式：物品同步预览 + 发送分发 =====
    const MODE_PREVIEW = {
      full: '换装12部位各×1、毕业装备10套（武器锻造8、星蕴石×8、誓约×8）、扩容（装扮栏642格/预设10页/背包56格/金库1/2→264/账号金库→240/皮肤仓库1503件）、换装称号×1、海御灵神器装扮礼盒×1、克隆礼盒×3、光翼/机甲/神兽×各1、宠物×1、宠物宝珠礼盒×1、宠物装备×3、光环×1、星徽26孔、辟邪玉×1、毕业称号×1、复活币×100、事件视界×1、金币×3亿、点券×50万、无色×10000+5色各×2000、7种灵魂、星辉共鸣满级、契约4种×365天',
      'no-gear': '换装12部位各×1、扩容（装扮栏642格/预设10页/背包56格/金库1/2→264/账号金库→240/皮肤仓库1503件）、换装称号×1、海御灵神器装扮礼盒×1、克隆礼盒×3、光翼/机甲/神兽×各1、宠物×1、宠物宝珠礼盒×1、宠物装备×3、光环×1、星徽26孔、辟邪玉×1、毕业称号×1、复活币×100、事件视界×1、金币×3亿、点券×50万、无色×10000+5色各×2000、7种灵魂、星辉共鸣满级、契约4种×365天',
      'gear-only': '毕业装备10套（武器锻造8、星蕴石×8、誓约×8）'
    };
    const modeSel = byId('gmtool-mode');
    const modePreview = byId('gmtool-mode-preview');
    function updateModePreview() {
      const v = modeSel.value;
      if (v.startsWith('items:')) {
        const d = GITEM_DEFS.find(x => x.key === v.slice(6));
        modePreview.textContent = d ? `单独发放「${d.label}」：${d.items}` : '';
      } else {
        modePreview.textContent = MODE_PREVIEW[v] || '';
      }
    }
    modeSel.addEventListener('change', updateModePreview);
    updateModePreview();

    byId('gmtool-grad').addEventListener('click', () => {
      const mode = byId('gmtool-mode').value;
      if (mode.startsWith('items:')) {
        // 单独发放单项：走 grad-items（下拉单选单项，直接发该项）
        runGmTool('grad-items', { set: byId('gmtool-set').value, items: mode.slice(6), ampLevel: byId('gmtool-amp').value });
      } else {
        runGmTool('grad', { set: byId('gmtool-set').value, mode, ampLevel: byId('gmtool-amp').value });
      }
    });
    byId('gmtool-fill').addEventListener('click', runFillFull);
    const awakenBtn = byId('gmtool-awaken');
    if (awakenBtn) awakenBtn.addEventListener('click', runAwakenAccount);
    const fixBtn = byId('gmtool-fix-archive');
    if (fixBtn) fixBtn.addEventListener('click', runFixArchive);
    const refreshBtn = byId('gmtool-fill-refresh');
    if (refreshBtn) refreshBtn.addEventListener('click', () => {
      loadFillAccounts();
      const logEl = byId('gmtool-fill-log');
      if (logEl) logEl.textContent = '已刷新账号列表。';
    });

    fetch('/gmtool/status').then(r => r.json()).then(s => {
      gmtoolState.db = s.db || '';
      gmtoolState.dbOk = !!s.dbOk;
      gmtoolState.sets = s.sets || [];
      gmtoolState.defaultSet = s.defaultSet || '';
      gmtoolState.premiumDays = s.premiumDays || 14;
      gmtoolState.goldTarget = s.goldTarget || 0;
      gmtoolState.cashTarget = s.cashTarget || 0;
      gmtoolState.rosterMax = s.rosterMax || 105;
      gmtoolState.forgeMax = s.forgeMax || 8;
      const hint = byId('gmtool-db-hint');
      if (hint) {
        hint.textContent = gmtoolState.dbOk
          ? `数据库：${gmtoolState.db}`
          : `⚠ 未找到 dnf115cn.db（${gmtoolState.db || '无匹配路径'}）——请点击上方「选择角色库」按钮手动指定：服务端根目录 \\Server\\data\\dnf115cn.db`;
        hint.className = 'hint' + (gmtoolState.dbOk ? '' : ' gmtool-warn');
      }
      for (const setSel of [byId('gmtool-set')]) {
        if (setSel) {
          setSel.replaceChildren();
          for (const s of gmtoolState.sets) {
            const o = document.createElement('option');
            o.value = s; o.textContent = s;
            if (s === gmtoolState.defaultSet) o.selected = true;
            setSel.append(o);
          }
        }
      }
      // 一键建满账号下拉：账号列表（ID · 名字 · 角色数）；成功/手动可重复调用
      loadFillAccounts();
    }).catch(() => {
      const hint = byId('gmtool-db-hint');
      if (hint) hint.textContent = '⚠ 无法连接本地 GM 服务（/gmtool/status 失败）';
    });
  }

  function gmtoolLog(text, append) {
    const log = byId('gmtool-log');
    if (!log) return;
    if (append && log.textContent) log.textContent += '\n' + text;
    else log.textContent = text;
  }

  function selectedChar() {
    const ctx = window.DNF110GMContext;
    if (ctx && typeof ctx.getCharacter === 'function') {
      const c = ctx.getCharacter();
      if (c && (c.character_id !== undefined || c.id !== undefined)) return c;
    }
    const sel = byId('tool-character');
    if (sel && sel.value) return { id: sel.value, name: sel.selectedOptions[0]?.textContent || sel.value };
    const selected = byId('selected');
    if (selected && selected.dataset && selected.dataset.characterId) return { id: selected.dataset.characterId, name: selected.textContent };
    return null;
  }

  function loadFillAccounts() {
    const sel = byId('gmtool-fill-account');
    if (!sel) return;
    const keep = sel.value;
    fetch('/api/accounts/list', { cache: 'no-store' })
      .then(r => r.json())
      .then(j => {
        if (!j.ok) {
          sel.replaceChildren();
          const o = document.createElement('option'); o.value = ''; o.textContent = '— 账号列表加载失败 —'; sel.append(o);
          return;
        }
        const list = (j.accounts || []).sort((x, y) => x.accountId - y.accountId);
        sel.replaceChildren();
        const ph = document.createElement('option');
        ph.value = ''; ph.textContent = '— 请选择账号 —'; sel.append(ph);
        for (const a of list) {
          const o = document.createElement('option');
          o.value = String(a.accountId);
          o.textContent = `账号 ${a.accountId} (${a.accountName ?? a.accountId}) · ${a.characterCount} 个角色`;
          sel.append(o);
        }
        if (keep && [...sel.options].some(o => o.value === keep)) sel.value = keep;
      })
      .catch(() => {
        sel.replaceChildren();
        const o = document.createElement('option'); o.value = ''; o.textContent = '— 账号列表加载失败 —'; sel.append(o);
      });
  }

  function runFillFull() {
    const logEl = byId('gmtool-fill-log');
    const acctSel = byId('gmtool-fill-account');
    const aidRaw = acctSel ? acctSel.value.trim() : '';
    if (!aidRaw || !/^\d+$/.test(aidRaw)) {
      if (logEl) logEl.textContent = '⚠ 请先选择要建满的账号';
      return;
    }
    const aid = Number(aidRaw);
    const acctName = acctSel.selectedOptions[0]?.textContent || String(aid);
    const levelSel = byId('gmtool-fill-level');
    const level = levelSel ? levelSel.value : 'full';
    const lvlDesc = level === 'lvl1' ? '1级（从零练起）' : '满级 Lv115';
    const autoDesc = level === 'lvl1'
      ? ''
      : `\n建满后将【通过服务端完成三次觉醒 + 发放除毕业装备外全部物品】：
  三次觉醒（服务端觉醒，不会坏档）· 换装/扩容/换装称号/耐久/锻造/克隆装扮/宠物/宠物装备/光环/星徽/辟邪玉/皮肤武器装扮/称号/快捷栏装备/复活币/钱包/小晶块/星辉共鸣一键满级`;
    const warn = `⚠ 确认执行「一键建满账号 ${aid}」？

将【清空该账号全部角色与账号数据】：
  · 全部角色（角色/背包/邮件/时装/技能/任务/装扮/共鸣…）
  · 账号级数据（点券/材料仓/皮肤仓库/金库/契约…）
  · 冒险团名保留

然后按 71 职业清单重建角色：
  剑魂/鬼泣/狂战士/阿修罗/剑影/女气功师/… 共 71 个（${lvlDesc}）
  · 与其他账号重名的角色将自动加数字后缀（剑魂→剑魂1）${autoDesc}

前置条件：
  · 该账号全部角色必须已退出游戏（在线将拒绝执行）
  · 执行前自动备份数据库
  · 执行后必须【重启服务端】才生效
  · 三次觉醒需游戏服务端在运行（选角界面/游戏内均可）；失败可稍后点「一键三次觉醒」重试

目标账号: ${aid}（${acctName}）

此操作不可撤销（备份除外），确认继续？`;
    if (!window.confirm(warn)) return;
    if (logEl) logEl.textContent = `一键建满账号 ${aid}（${lvlDesc}）…（清空账号 → 建 71 个转职角色，可能耗时数秒）`;
    fetch(`/gmtool/fill?accountId=${aid}&level=${encodeURIComponent(level)}`, { cache: 'no-store' })
      .then(r => r.json())
      .then(j => {
        loadFillAccounts();  // 建满后刷新账号列表（角色数立即更新）
        if (!j.ok) { if (logEl) logEl.textContent = '✗ ' + (j.message || '操作失败'); return; }
        if (logEl) logEl.textContent = '✓ ' + (j.message || '完成') + (j.sample ? `\n新建角色：${j.sample}` : '') + (j.backup ? `\n备份: ${j.backup}` : '');
      })
      .catch(e => { if (logEl) logEl.textContent = '✗ 请求失败: ' + e; });
  }

  function runAwakenAccount() {
    const logEl = byId('gmtool-fill-log');
    const acctSel = byId('gmtool-fill-account');
    const aidRaw = acctSel ? acctSel.value.trim() : '';
    if (!aidRaw || !/^\d+$/.test(aidRaw)) {
      if (logEl) logEl.textContent = '⚠ 请先选择账号';
      return;
    }
    const aid = Number(aidRaw);
    const acctName = acctSel.selectedOptions[0]?.textContent || String(aid);
    if (!window.confirm(`确认对账号 ${aid}（${acctName}）下全部角色执行「一键三次觉醒」？\n\n通过服务端官方 grow API 完成三次觉醒（服务端自动重置并补全三觉技能栏，不会坏档）；已坏档角色（觉醒3但技能栏不完整）会先重置再重做。\n\n要求：游戏服务端正在运行（选角界面/游戏内均可），该账号无角色在线。`)) return;
    if (logEl) logEl.textContent = `一键三次觉醒账号 ${aid}…（逐个角色请求服务端，71 个角色可能耗时 1-2 分钟）`;
    fetch(`/gmtool/awaken?accountId=${aid}`, { method: 'POST', headers: { 'X-GM-Request': '1' }, cache: 'no-store' })
      .then(r => r.json())
      .then(j => {
        if (logEl) logEl.textContent = (j.ok ? '✓ ' : '✗ ') + (j.message || '操作完成');
      })
      .catch(e => { if (logEl) logEl.textContent = '✗ 请求失败: ' + e; });
  }

  function runFixArchive() {
    const acctSel = byId('gmtool-fill-account');
    const logEl = byId('gmtool-fill-log');
    const aidRaw = acctSel ? acctSel.value.trim() : '';
    if (!aidRaw || !/^\d+$/.test(aidRaw)) {
      if (logEl) logEl.textContent = '⚠ 请先选择账号';
      return;
    }
    const aid = Number(aidRaw);
    const acctName = acctSel.selectedOptions[0]?.textContent || String(aid);
    if (!window.confirm(`确认对账号 ${aid}（${acctName}）下全部角色执行「存档修复」？\n\n含卡门解锁：115级三觉满经验 + 卡门解锁 + 补全1026条剧情任务 + 清任务冲突 + 清奇迹加速训练残留。\n执行前自动备份数据库；执行后请重启服务端再进游戏。`)) return;
    if (logEl) logEl.textContent = `存档修复账号 ${aid}…（逐个角色处理中）`;
    fetch(`/gmtool/fix-archive?accountId=${aid}`, { method: 'POST', headers: { 'X-GM-Request': '1' }, cache: 'no-store' })
      .then(r => r.json())
      .then(j => {
        if (logEl) {
          if (j.ok) {
            logEl.textContent = '✓ 存档修复完成：' + (j.fixed ?? 0) + ' 个角色已修复' + (j.failed && j.failed.length ? '；' + j.failed.length + ' 个失败' : '');
          } else {
            logEl.textContent = '✗ ' + (j.message || '操作失败');
          }
          if (j.logs && j.logs.length) {
            logEl.textContent += '\n' + j.logs.slice(0, 30).join('\n') + (j.logs.length > 30 ? `\n…（其余 ${j.logs.length - 30} 条）` : '');
          }
        }
      })
      .catch(e => { if (logEl) logEl.textContent = '✗ 请求失败: ' + e; });
  }

  function buildDeleteAllChars() {
    if (document.querySelector('.gmtool-delall')) return;
    const section = document.querySelector('[data-panel="overview"] .character-danger');
    if (!section) return;
    const officialBtn = section.querySelector('button.write.danger');
    if (!officialBtn) return;
    const nb = document.createElement('button');
    nb.type = 'button';
    nb.className = 'write danger gmtool-delall';
    nb.style.cssText = 'margin-left:10px; flex-shrink:0;';
    nb.textContent = '删除账号全部角色';
    officialBtn.after(nb);
    const dialog = document.createElement('dialog');
    dialog.className = 'progression-dialog character-delete-dialog';
    dialog.innerHTML = `<form><h2>删除账号全部角色</h2>
      <label>选择账号<select name="gmtool-delall-account" class="character-delete-select" required>
        <option value="">— 请选择账号 —</option>
      </select></label>
      <p class="delete-target" role="status"></p>
      <p class="hint">将删除该账号下的<b>全部角色</b>（角色/背包/邮件/时装/技能/任务/装扮/共鸣等），
        <b>账号本身保留</b>（登录行/冒险团名/点券/晶体等共享数据保留）。
        此操作不可撤销，请先将该账号全部角色退出游戏（在线将拒绝执行）。执行前自动备份。</p>
      <p class="delete-error" role="alert"></p>
      <footer class="progression-footer"><button type="button" class="secondary">取消</button><button type="submit" class="danger" disabled>永久删除全部角色</button></footer></form>`;
    document.body.append(dialog);
    const sel = dialog.querySelector('select');
    const submit = dialog.querySelector('[type="submit"]');
    const cancel = dialog.querySelector('[type="button"]');
    let accounts = [], sending = false;
    nb.onclick = async () => {
      if (sending) return;
      try {
        const j = await fetch('/api/accounts/list', { cache: 'no-store' }).then(r => r.json());
        if (!j.ok) { message(j.message || '读取账号列表失败', 'error'); return; }
        accounts = (j.accounts || []).sort((a, b) => a.accountId - b.accountId);
        if (!accounts.length) { message('数据库中没有账号', 'error'); return; }
        sel.innerHTML = '<option value="">— 请选择账号 —</option>' + accounts.map(a =>
          `<option value="${a.accountId}">账号 ${a.accountId} (${a.accountName ?? a.accountId}) · ${a.characterCount} 个角色</option>`).join('');
        sel.value = '';
        submit.disabled = true;
        dialog.querySelector('.delete-target').textContent = '';
        dialog.querySelector('.delete-error').textContent = '';
        dialog.showModal();
      } catch (e) { message('读取账号列表失败: ' + e.message, 'error'); }
    };
    sel.onchange = () => {
      const a = accounts.find(x => String(x.accountId) === sel.value);
      dialog.querySelector('.delete-target').textContent = a
        ? `将删除账号 ${a.accountId}（${a.accountName ?? ''}）下全部 ${a.characterCount} 个角色，账号本身保留。`
        : '';
      submit.disabled = !a || sending;
    };
    cancel.onclick = () => { if (!sending) dialog.close(); };
    dialog.addEventListener('cancel', e => { if (sending) e.preventDefault(); });
    dialog.querySelector('form').onsubmit = async e => {
      e.preventDefault();
      if (sending || !sel.value) return;
      const a = accounts.find(x => String(x.accountId) === sel.value);
      if (!a) return;
      sending = true; submit.disabled = true; cancel.disabled = true;
      try {
        const resp = await fetch('/gmtool/delete_account_chars?accountId=' + a.accountId, { method: 'POST', headers: { 'X-GM-Request': '1' }, cache: 'no-store' });
        const j = await resp.json();
        if (!j.ok) { dialog.querySelector('.delete-error').textContent = j.message || '操作失败'; return; }
        dialog.close();
        message(j.message || '已删除');
        loadFillAccounts();  // 删除后刷新账号列表（角色数立即更新）
        try { if (typeof refresh === 'function') refresh(); } catch (_) {}
        try { if (window.DNF110GMContext && typeof window.DNF110GMContext.refresh === 'function') window.DNF110GMContext.refresh(); } catch (_) {}
      } catch (err) { dialog.querySelector('.delete-error').textContent = err.message; }
      finally { sending = false; submit.disabled = !sel.value; cancel.disabled = false; }
    };
  }

  function runGmTool(operation, params) {
    const c = selectedChar();
    if (!c) { gmtoolLog('⚠ 请先选择角色', true); return; }
    const cid = c.character_id !== undefined ? c.character_id : c.id;
    const names = { grad: '发放全套', 'grad-items': '发放单项' };
    const isNoGear = params.mode === 'no-gear';
    const isGearOnly = params.mode === 'gear-only';
    const tips = {
      grad: (isGearOnly
        ? '仅发放毕业装备邮件（换装/扩容/宠物/钱包等全部不发）。角色必须已退出游戏。执行前自动备份。'
        : isNoGear
        ? 'v57 全家桶（不含毕业装备）：换装+扩容[装扮栏642格·预设10页·收集箱放满]+换装称号(月华遮蔽者)+耐久+锻造8+毕业装扮礼盒邮件+宠物/宝珠+宠物装备+光环+星徽+辟邪玉+称号+复活币+快捷栏装备「事件视界」+钱包+小晶块+星辉共鸣一键满级。'
        : 'v57 全家桶：换装+毕业装备+扩容[装扮栏642格·预设10页·收集箱放满]+换装称号(月华遮蔽者)+耐久+锻造8+毕业装扮礼盒邮件+宠物/宝珠+宠物装备+光环+星徽+辟邪玉+称号+复活币+快捷栏装备「事件视界」+钱包+小晶块+星辉共鸣一键满级。') + '\n角色必须已退出游戏。执行前自动备份。',
      'grad-items': (() => {
        const keys = (params.items || '').split(',').filter(Boolean);
        const labels = keys.map(k => { const d = GITEM_DEFS.find(x => x.key === k); return d ? d.label : k; }).join(' / ');
        return `单独发放（${keys.length} 项）：${labels || '（空）'}。\n角色必须已退出游戏。执行前自动备份。`;
      })()
    };
    if ((operation === 'grad' || operation === 'grad-items') && !window.confirm(`确认执行「${names[operation]}」？\n\n${tips[operation]}\n\n角色: ${c.name || cid} (ID ${cid})`)) {
      return;
    }
    const q = new URLSearchParams({ characterId: String(cid) });
    for (const [k, v] of Object.entries(params || {})) {
      if (v !== '' && v !== undefined && v !== null) q.set(k, String(v));
    }
    gmtoolLog(`${names[operation]}…（角色 ${cid}）`);
    fetch('/gmtool/' + operation + '?' + q.toString(), { method: 'POST', headers: { 'X-GM-Request': '1' }, cache: 'no-store' })
      .then(r => r.json())
      .then(j => {
        if (!j.ok) { gmtoolLog('✗ ' + (j.message || '操作失败'), true); return; }
        gmtoolLog('✓ ' + (j.message || '完成') + (j.backup ? '\n备份: ' + j.backup : ''), true);
      })
      .catch(e => gmtoolLog('✗ 请求失败: ' + e, true));
  }

  function init() {
    // 角色属性面板每次渲染后补齐动态面板；启动与 DOM 变化时检查首次使用提醒
    const ensure = () => {
      ensureFirstRunHint();
      ensureBulkDelete();
      buildPatchPanel();
      buildDeleteAllChars();
    };
    const obs = new MutationObserver(() => { ensure(); });
    obs.observe(document.body, { childList: true, subtree: true });
    ensure();
    // 切到一键毕业页签时也确保面板已构建
    document.addEventListener('dnf110:state-changed', ensure);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
