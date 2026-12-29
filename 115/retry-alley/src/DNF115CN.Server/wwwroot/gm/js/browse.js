// 分类浏览：分类树、筛选、分页、图标、整套发放。
// 分类与品质都来自服务端派生索引；品质名是客户端 common_rarity 表，不是本地写死的档位。
'use strict';

// 类型标签中文名。只翻确认过的；没有把握的保留原始标签，鼠标悬浮能看到原文。
const TYPE_LABELS = {
  '[weapon]': '武器', '[coat]': '上衣', '[shoulder]': '头肩', '[pants]': '下装', '[shoes]': '鞋',
  '[waist]': '腰带', '[amulet]': '项链', '[wrist]': '手镯', '[ring]': '戒指', '[support]': '辅助装备',
  '[magic stone]': '魔法石', '[earring]': '耳环', '[title name]': '称号', '[name tag]': '名称装饰卡',
  '[flag]': '公会勋章', '[charm]': '护符', '[talisman]': '护石', '[primer]': '引导石',
  '[amalgamation stone]': '融合石', '[oath]': '誓约', '[odd]': '其他装备',
  '[creature]': '宠物', '[artifact red]': '宠物装备·红', '[artifact blue]': '宠物装备·蓝',
  '[artifact green]': '宠物装备·绿', '[support weapon]': '副武器',
  '[hat avatar]': '帽子装扮', '[hair avatar]': '头发装扮', '[face avatar]': '脸部装扮',
  '[coat avatar]': '上衣装扮', '[breast avatar]': '胸部装扮', '[waist avatar]': '腰部装扮',
  '[pants avatar]': '下装装扮', '[shoes avatar]': '鞋装扮', '[skin avatar]': '皮肤装扮',
  '[aurora avatar]': '光环装扮', '[weapon avatar]': '武器装扮',
  '[material]': '材料', '[quest]': '任务品', '[material expert job]': '副职业材料',
  '[avatar emblem]': '徽章', '[recipe]': '设计图', '[dye]': '染色剂', '[throw]': '投掷物',
  '[enchant waste]': '附魔宝珠', '[waste]': '消耗品', '[rune]': '符文',
  '[cera package]': '点券礼包', '[usable cera package]': '点券礼包', '[cera booster]': '福包',
  '[booster]': '礼盒', '[booster selection]': '自选礼盒', '[booster random]': '随机礼盒',
  '[town and dungeon]': '城镇副本道具', '[expert town potion]': '副职业药水',
  '[contract]': '契约', '[coupon]': '优惠券', '[disguise]': '变身', '[etc]': '其他',
};

// 装备分组，与背包入格语义一致；未列出的类型落进「其他」。
const TYPE_GROUPS = [
  { title: '装备', types: ['[weapon]', '[coat]', '[shoulder]', '[pants]', '[shoes]', '[waist]',
    '[amulet]', '[wrist]', '[ring]', '[support]', '[magic stone]', '[earring]',
    '[title name]', '[name tag]', '[flag]', '[charm]', '[talisman]', '[primer]',
    '[amalgamation stone]', '[support weapon]', '[oath]', '[odd]'] },
  { title: '装扮', types: ['[hat avatar]', '[hair avatar]', '[face avatar]', '[coat avatar]',
    '[breast avatar]', '[waist avatar]', '[pants avatar]', '[shoes avatar]',
    '[skin avatar]', '[aurora avatar]', '[weapon avatar]'] },
  { title: '宠物', types: ['[creature]', '[artifact red]', '[artifact blue]', '[artifact green]'] },
];

const typeLabel = (type) => TYPE_LABELS[type] || type || '(无类型)';

const browseState = {
  categories: null,
  filter: { kind: null, type: null, rarity: null, minLevel: 0, maxLevel: 0, q: '', setIndex: null, job: null },
  page: { rows: [], total: 0, offset: 0, limit: 50 },
  expanded: new Set(),
  setLabel: '',
};

// 职业标签的中文名。标签与件数来自服务端索引，这里只翻译显示；没收录的标签原样显示。
const JOB_LABELS = {
  '[swordman]': '男鬼剑士', '[at swordman]': '女鬼剑士', '[fighter]': '女格斗家', '[at fighter]': '男格斗家',
  '[gunner]': '男神枪手', '[at gunner]': '女神枪手', '[mage]': '女魔法师', '[at mage]': '男魔法师',
  '[priest]': '男圣职者', '[at priest]': '女圣职者', '[thief]': '暗夜使者', '[demonic swordman]': '黑暗武士',
  '[creator mage]': '缔造者', '[knight]': '守护者', '[demonic lancer]': '魔枪士', '[gun blader]': '枪剑士',
  '[archer]': '弓箭手',
};

const jobLabel = (job) => JOB_LABELS[job] || job;

async function loadCategories() {
  const data = await api('/items/categories');
  browseState.categories = data;
  renderCategoryNav();
  renderRarityOptions();
  renderJobOptions();
}

/** 职业列表来自索引里真实出现的 [usable job] 标签，不在前端写死一份职业表。 */
function renderJobOptions() {
  const select = $('#browse-job');
  const current = select.value;
  select.replaceChildren();
  const any = document.createElement('option');
  any.value = '';
  any.textContent = '全部职业';
  select.append(any);
  for (const entry of (browseState.categories && browseState.categories.jobs) || []) {
    const option = document.createElement('option');
    option.value = entry.job;
    option.textContent = `${jobLabel(entry.job)}（${number(entry.count)}）`;
    select.append(option);
  }
  select.value = current;
}

function renderRarityOptions() {
  const select = $('#browse-rarity');
  const current = select.value;
  select.replaceChildren();
  const any = document.createElement('option');
  any.value = '';
  any.textContent = '全部品质';
  select.append(any);
  for (const rarity of (browseState.categories && browseState.categories.rarities) || []) {
    const option = document.createElement('option');
    option.value = rarity.value;
    option.textContent = `${rarity.name}（${rarity.value}）`;
    select.append(option);
  }
  select.value = current;
}

function categoryNode(label, count, active, title, dataset) {
  const el = document.createElement('div');
  el.className = 'cat' + (active ? ' active' : '');
  if (title) el.title = title;
  Object.assign(el.dataset, dataset);
  el.innerHTML = `<span>${escapeHtml(label)}</span>` + (count == null ? '' : `<span class="cnt">${number(count)}</span>`);
  return el;
}

function renderCategoryNav() {
  const nav = $('#browse-nav');
  nav.replaceChildren();
  const data = browseState.categories;
  if (!data || !data.categories.length) {
    nav.innerHTML = '<div class="hint">物品索引未加载</div>';
    return;
  }
  const { kind, type } = browseState.filter;
  nav.append(categoryNode('全部', data.total, !kind && !type, null, { browseKind: '', browseType: '' }));

  const counts = new Map(data.categories.map((c) => [c.kind + '|' + c.type, c.count]));
  const listed = new Set();

  const addGroup = (title, entries) => {
    const present = entries.filter((e) => e.count != null);
    if (!present.length) return;
    const total = present.reduce((sum, e) => sum + e.count, 0);
    const open = browseState.expanded.has(title);
    const head = document.createElement('div');
    head.className = 'cat group-toggle';
    head.dataset.browseGroup = title;
    head.innerHTML = `<span><span class="toggle">${open ? '▾' : '▸'}</span>${escapeHtml(title)}</span>`
      + `<span class="cnt">${number(total)}</span>`;
    nav.append(head);
    if (!open) return;
    for (const entry of present) {
      nav.append(categoryNode(typeLabel(entry.type), entry.count,
        type === entry.type, entry.type, { browseKind: entry.kind, browseType: entry.type }));
    }
  };

  for (const group of TYPE_GROUPS) {
    addGroup(group.title, group.types.map((t) => {
      listed.add('equipment|' + t);
      return { kind: 'equipment', type: t, count: counts.get('equipment|' + t) };
    }));
  }
  const otherEquipment = data.categories.filter((c) => c.kind === 'equipment' && !listed.has(c.kind + '|' + c.type));
  addGroup('其他装备', otherEquipment.map((c) => ({ kind: c.kind, type: c.type, count: c.count })));
  addGroup('消耗品 / 材料', data.categories.filter((c) => c.kind === 'stackable')
    .map((c) => ({ kind: c.kind, type: c.type, count: c.count })));
}

async function loadBrowse(offset) {
  const filter = browseState.filter;
  const params = new URLSearchParams();
  if (filter.q) params.set('q', filter.q);
  if (filter.kind) params.set('kind', filter.kind);
  if (filter.type) params.set('type', filter.type);
  if (filter.rarity != null) params.set('rarity', filter.rarity);
  if (filter.minLevel) params.set('minLevel', filter.minLevel);
  if (filter.maxLevel) params.set('maxLevel', filter.maxLevel);
  if (filter.setIndex != null) params.set('setIndex', filter.setIndex);
  if (filter.job) params.set('job', filter.job);
  params.set('limit', browseState.page.limit);
  params.set('offset', Math.max(0, offset || 0));
  const page = await api('/items/browse?' + params.toString());
  browseState.page = page;
  renderBrowseRows();
}

/** 图标格；客户端缺这张图时接口返回 204，浏览器触发 error，留空位不显示破图。 */
function iconCell(itemId) {
  const holder = document.createElement('td');
  if (!itemId) return holder;
  holder.dataset.previewItem = itemId;
  if (!state.runtime || !state.runtime.icons) return holder;
  const img = document.createElement('img');
  img.className = 'icon';
  img.loading = 'lazy';
  img.alt = '';
  img.src = `/gm/items/${itemId}/icon`;
  img.onerror = () => img.remove();
  holder.append(img);
  return holder;
}

function renderBrowseRows() {
  const { rows, total, offset, limit } = browseState.page;
  const shown = rows.length ? `${offset + 1}-${offset + rows.length}` : '0';
  $('#browse-summary').textContent = `${shown} / 共 ${number(total)} 件`
    + (browseState.setLabel ? ' · ' + browseState.setLabel : '');
  $('#browse-page').textContent = `第 ${Math.floor(offset / limit) + 1} / ${Math.max(1, Math.ceil(total / limit))} 页`;
  $('#browse-prev').disabled = offset <= 0;
  $('#browse-next').disabled = offset + rows.length >= total;

  fillTable('#browse-table', rows.map((item) => {
    const name = cell(item.name, 'wrap');
    name.title = item.reference;
    name.dataset.previewItem = item.id;
    if (item.reject) name.classList.add('muted');

    const actions = document.createElement('td');
    // 主按钮打开发放对话框：数量、强化 / 增幅都在那里填，确认即发。
    const send = document.createElement('button');
    send.type = 'button';
    send.className = 'mini';
    send.dataset.sendItem = item.id;
    send.textContent = '发放';
    send.disabled = !!item.reject;
    if (item.reject) send.title = item.reject;
    actions.append(send);
    if (item.isContainer) {
      const pack = document.createElement('button');
      pack.type = 'button';
      pack.className = 'mini';
      pack.dataset.packageItem = item.id;
      pack.textContent = '礼包组成';
      pack.title = '这个礼包的真实组成，一组就是游戏里能选的一整套';
      actions.append(pack);
    }
    if (item.inPackage) {
      const from = document.createElement('button');
      from.type = 'button';
      from.className = 'mini';
      from.dataset.containerItem = item.id;
      from.textContent = '所属礼包';
      actions.append(from);
    }
    if (item.setIndex != null) {
      const set = document.createElement('button');
      set.type = 'button';
      set.className = 'mini';
      set.dataset.setItem = item.id;
      set.textContent = '同组';
      set.title = '按 [part set index] 与同一适用职业列出同组部件（主题家族，不是一套）';
      actions.append(set);
    }

    const status = document.createElement('td');
    const pill = document.createElement('span');
    pill.className = 'pill ' + (item.reject ? 'no' : 'ok');
    pill.textContent = item.reject ? '不可发放' : '可发放';
    if (item.reject) pill.title = item.reject;
    status.append(pill);

    return row([
      iconCell(item.id), name, item.id, typeLabel(item.type),
      item.rarity == null ? '—' : item.rarityName,
      item.level || '—', status, actions,
    ]);
  }), '没有符合条件的物品');
}

function applyBrowseFilter(patch) {
  browseState.setLabel = '';
  closeGive(true);
  Object.assign(browseState.filter, patch);
  renderCategoryNav();
  run(() => loadBrowse(0));
}

/**
 * 同组装扮：PVF 的 [part set index] 是主题家族（多职业 × 多款式），不是一套九件。
 * 这里只把它和源物品的适用职业一起带出来，由操作者自己挑，不替他猜"一套"是哪几件。
 */
async function loadSet(itemId) {
  const page = await api(`/items/${itemId}/set?limit=200`);
  browseState.filter = { kind: null, type: null, rarity: null, minLevel: 0, maxLevel: 0, q: '', setIndex: null, job: null };
  browseState.page = page;
  browseState.setLabel = `同组装扮（[part set index] ${page.rows.length ? page.rows[0].setIndex : '?'}，同一适用职业）`;
  renderCategoryNav();
  renderBrowseRows();
  switchTab('browse');
  toast(`${page.total} 件同组部件；这是主题家族，不是一套九件，请自行挑选`);
}


/** 礼包组成：一组 = 游戏里能选的一整套，「整套发放」把这一组可发放的成员一次性发出。 */
async function loadPackage(itemId) {
  const groups = await api(`/items/${itemId}/package`);
  const host = $('#package-groups');
  host.replaceChildren();
  const title = groups.length === 1 && groups[0].source === 'package'
    ? '固定内容' : `${groups.length} 组可选搭配`;
  $('#package-summary').textContent = `物品 ${itemId} · ${title}`;
  for (const group of groups) {
    const card = document.createElement('div');
    card.className = 'package-group';
    const head = document.createElement('div');
    head.className = 'card-title';
    const label = document.createElement('span');
    label.textContent = group.source === 'package'
      ? '固定内容'
      : `搭配 ${group.groupIndex}${group.jobs ? '（' + group.jobs + '）' : ''}`;
    const meta = document.createElement('span');
    meta.className = 'hint';
    meta.textContent = `${group.members.length} 件，可发放 ${group.deliverable}`;
    const fill = document.createElement('button');
    fill.type = 'button';
    fill.className = 'mini';
    fill.dataset.packageFill = `${itemId}:${group.source}:${group.groupIndex}`;
    fill.textContent = '整套发放';
    fill.disabled = group.deliverable === 0;
    head.append(label, meta, fill);
    card.append(head);

    const list = document.createElement('div');
    list.className = 'package-members';
    for (const member of group.members) {
      const line = document.createElement('div');
      line.className = 'package-member' + (member.reject ? ' muted' : '');
      if (member.reject) line.title = member.reject;
      const icon = document.createElement('img');
      icon.className = 'icon';
      icon.loading = 'lazy';
      icon.alt = '';
      icon.src = `/gm/items/${member.item}/icon`;
      icon.onerror = () => icon.remove();
      const text = document.createElement('span');
      text.textContent = `${member.name} ×${member.count}`;
      line.append(icon, text);
      list.append(line);
    }
    card.append(list);
    host.append(card);
  }
  packageCache = { itemId, groups };
  switchTab('package');
}

let packageCache = null;

async function sendPackage(key) {
  if (!packageCache) return;
  const [, source, groupIndex] = key.split(':');
  const group = packageCache.groups.find((g) => g.source === source && String(g.groupIndex) === groupIndex);
  if (!group) return;
  await sendPackageGroup(group.members);
}

async function loadContainers(itemId) {
  const rows = await api(`/items/${itemId}/containers`);
  if (!rows.length) throw new Error('没有礼包收录这件物品');
  browseState.filter = { kind: null, type: null, rarity: null, minLevel: 0, maxLevel: 0, q: '', setIndex: null, job: null };
  browseState.page = { rows, total: rows.length, offset: 0, limit: rows.length };
  browseState.setLabel = `收录物品 ${itemId} 的礼包`;
  renderCategoryNav();
  renderBrowseRows();
  switchTab('browse');
}
