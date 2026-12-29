// 悬停说明。内容全部来自服务端 /items/{id}/preview：索引里的分类信息，
// 加上 PVF 脚本里确有的说明段落。这里不计算任何属性数值。
'use strict';

const TEXT_LABELS = {
  '[basic explain]': '说明',
  '[explain]': '说明',
  '[detail explain]': '详细',
  '[flavor text]': '风味',
  '[level section explain]': '等级段说明',
};

const previewCache = new Map();
let previewTimer = null;

function previewCard() {
  let card = document.getElementById('preview-card');
  if (!card) {
    card = document.createElement('div');
    card.id = 'preview-card';
    card.className = 'preview-card hidden';
    document.body.append(card);
  }
  return card;
}

function hidePreview() {
  clearTimeout(previewTimer);
  previewCard().classList.add('hidden');
}

function renderPreview(data, x, y) {
  const card = previewCard();
  card.replaceChildren();

  const head = document.createElement('div');
  head.className = 'preview-head';
  if (state.runtime && state.runtime.icons) {
    const img = document.createElement('img');
    img.className = 'icon';
    img.alt = '';
    img.src = `/gm/items/${data.item}/icon`;
    img.onerror = () => img.remove();
    head.append(img);
  }
  const title = document.createElement('span');
  title.className = 'preview-name';
  title.textContent = data.name;
  head.append(title);
  card.append(head);

  const facts = [
    ['ID', data.item],
    ['类型', typeLabel(data.type)],
    ['品质', data.rarity == null ? '—' : `${data.rarityName}（${data.rarity}）`],
    ['需求等级', data.level || '—'],
    ['适用职业', data.jobs || '—'],
  ];
  if (data.stackLimit) facts.push(['堆叠上限', number(data.stackLimit)]);
  const grid = document.createElement('div');
  grid.className = 'preview-facts';
  for (const [label, value] of facts) {
    const line = document.createElement('div');
    const left = document.createElement('span');
    left.textContent = label;
    const right = document.createElement('span');
    right.textContent = value;
    line.append(left, right);
    grid.append(line);
  }
  card.append(grid);

  for (const entry of data.texts || []) {
    const block = document.createElement('div');
    block.className = 'preview-text';
    const label = document.createElement('div');
    label.className = 'hint';
    label.textContent = TEXT_LABELS[entry.key] || entry.key;
    const body = document.createElement('div');
    // PVF 的 \n 是字面量两个字符，按行还原；不解析其中的颜色/控制标记。
    body.textContent = String(entry.value).replace(/\n/g, '\n');
    block.append(label, body);
    card.append(block);
  }

  if (data.reject) {
    const warn = document.createElement('div');
    warn.className = 'preview-reject';
    warn.textContent = '不可发放：' + data.reject;
    card.append(warn);
  }

  card.classList.remove('hidden');
  // 贴着指针放，但不越出视口。
  const width = card.offsetWidth;
  const height = card.offsetHeight;
  const left = Math.min(x + 16, window.innerWidth - width - 8);
  const top = Math.min(y + 16, window.innerHeight - height - 8);
  card.style.left = Math.max(8, left) + 'px';
  card.style.top = Math.max(8, top) + 'px';
}

function showPreview(itemId, x, y) {
  clearTimeout(previewTimer);
  previewTimer = setTimeout(async () => {
    try {
      if (!previewCache.has(itemId)) previewCache.set(itemId, await api(`/items/${itemId}/preview`));
      renderPreview(previewCache.get(itemId), x, y);
    } catch {
      // 查不到说明就不弹卡片，不显示一个空壳。
      hidePreview();
    }
  }, 180);
}
