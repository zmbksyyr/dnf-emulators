// 背包只读视图。分类与服务端 Cn115GmConsole 的入格分类同一套 key。
'use strict';

const CATEGORY_LABELS = {
  'worn': '穿戴装备',
  'worn-avatar': '穿戴时装',
  'worn-creature': '宠物 / 宠物装备',
  'bag-equipment': '装备背包',
  'bag-avatar': '时装背包',
  'bag-creature': '宠物背包',
  'bag-consumable': '消耗品',
  'bag-material': '材料 / 设计图',
  'bag-quest': '任务品',
  'bag-emblem': '徽章',
  'bag-waste': '快捷栏 (3-8)',
  'shared': '账号共享',
  'other': '其他',
};

const SPACE_LABELS = { 0: '角色背包 0', 1: '时装 1', 2: '个人金库 1', 3: '穿戴 3', 7: '宠物 7', 12: '账号金库', 36: '共享 36', 49: '个人金库 2' };

let inventoryView = null;
let inventoryCategory = null;

async function loadInventory(epoch) {
  const character = state.character;
  if (!character) return;
  const view = await api(`/characters/${character.characterId}/inventory?accountId=${character.accountId}`);
  if (epoch !== state.epoch) return;
  inventoryView = view;
  renderSharedMaterials();
  renderInventoryNav();
  renderInventoryRows();
}

// 共享材料表带覆写入口，渲染在 administration.js 里（写入口集中在那边）。
function renderSharedMaterials() {
  renderMaterialEditors();
}

function renderInventoryNav() {
  const nav = $('#inventory-nav');
  nav.replaceChildren();
  const rows = (inventoryView && inventoryView.rows) || [];
  const counts = new Map();
  for (const item of rows) counts.set(item.category, (counts.get(item.category) || 0) + 1);

  const add = (key, label, count) => {
    const el = document.createElement('div');
    el.className = 'cat' + (inventoryCategory === key ? ' active' : '');
    el.dataset.category = key === null ? '' : key;
    el.innerHTML = `<span>${escapeHtml(label)}</span><span class="cnt">${count}</span>`;
    nav.append(el);
  };
  add(null, '全部', rows.length);
  for (const key of Object.keys(CATEGORY_LABELS)) {
    if (!counts.has(key)) continue;
    add(key, CATEGORY_LABELS[key], counts.get(key));
  }
}

function renderInventoryRows() {
  const view = inventoryView;
  if (!view) return;
  const rows = view.rows.filter((item) => !inventoryCategory || item.category === inventoryCategory);
  $('#inventory-summary').textContent =
    `${rows.length} / ${view.rows.length} 件 · 金币 ${number(view.gold)} · 扩展 ${view.expansion}`;
  fillTable('#inventory-table', rows.map((item) => {
    const actions = document.createElement('td');
    const remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'mini';
    remove.dataset.deleteInstance = item.instance;
    remove.textContent = '删除';
    actions.append(remove);
    if (item.item) {
      const options = document.createElement('button');
      options.type = 'button'; options.className = 'mini'; options.textContent = '词条';
      options.addEventListener('click', () => run(() => gmOperations.customOptions(item.item, item.name)));
      actions.append(options);
    }
    const name = cell(item.name, 'wrap');
    if (item.appearanceItem) name.title = '幻化外观来自物品 ' + item.appearanceItem;
    return row([
      iconCell(item.item),
      SPACE_LABELS[item.space] || item.space,
      item.slot,
      name,
      item.item,
      item.type || '—',
      item.kind === 'stackable' ? number(item.quantity) : '—',
      item.kind === 'stackable' ? '—' : number(item.quality),
      item.reinforce || 0,
      formatTime(item.expiresAt),
      actions,
    ]);
  }), inventoryCategory ? '该分类没有物品' : '背包是空的');
}

function selectInventoryCategory(key) {
  inventoryCategory = key || null;
  renderInventoryNav();
  renderInventoryRows();
}
