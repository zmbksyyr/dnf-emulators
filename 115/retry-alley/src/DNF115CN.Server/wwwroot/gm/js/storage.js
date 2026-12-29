'use strict';
let storageView = null;
let storagePending = null;
const storageLabels = {0: '背包', 7: '宠物背包', 2: '个人金库 1', 49: '个人金库 2', 12: '账号金库'};

async function loadStorage(epoch) {
  const c = state.character;
  if (!c) return;
  const view = await api(`/accounts/${c.accountId}/cargo?characterId=${c.characterId}`);
  if (epoch !== state.epoch) return;
  storageView = view;
  renderStorage();
}
function renderStorage() {
  const v = storageView;
  if (!v) return;
  $('#storage-summary').textContent = `个人金库 ${v.firstCapacity} / ${v.secondCapacity} 格 · 账号金库 ${v.accountCapacity} 格 · 金库金币 ${number(v.accountGold)} · 角色金币 ${number(v.characterGold)}`;
  const space = Number($('#storage-space').value);
  const tiers = space === 12 ? [0, ...(v.accountTiers || []).map(t => t.capacity)] : v.personalTiers;
  const select = $('#storage-capacity');
  select.replaceChildren(...tiers.map(n => new Option(n + ' 格', n)));
  select.value = space === 2 ? v.firstCapacity : space === 49 ? v.secondCapacity : v.accountCapacity;
  fillTable('#storage-table', v.rows.filter(i => i.space === space).map(i => row([i.instance, storageLabels[i.space], i.slot, i.name, i.item, i.count ?? '未解析'])), '金库为空');
  const current = $('#storage-item').value;
  $('#storage-item').replaceChildren(...v.rows.map(i => new Option(`${storageLabels[i.space]} / ${i.slot} · ${i.name} (#${i.instance})`, i.instance)));
  if (v.rows.some(i => String(i.instance) === current)) $('#storage-item').value = current;
}
async function mutateStorage(action, data) {
  const c = state.character;
  const v = storageView;
  if (!c || !v || v.character !== c.characterId || v.account !== c.accountId) throw new Error('请先刷新当前角色仓库');
  const signature = JSON.stringify({account: c.accountId, character: c.characterId, action, data, revision: v.revision});
  // A transport failure keeps the same receipt for a retry; an actual new request gets a new GUID.
  if (!storagePending || storagePending.signature !== signature) storagePending = {signature, id: crypto.randomUUID()};
  const epoch = state.epoch;
  await post(`/accounts/${c.accountId}/cargo/${action}`, {characterId: c.characterId, requestId: storagePending.id, revision: v.revision, ...data});
  storagePending = null;
  if (epoch !== state.epoch) return;
  await Promise.all([loadStorage(epoch), loadInventory(epoch)]);
  toast('仓库操作已保存，重入角色恢复');
}
async function sortStorage() {
  const space = Number($('#storage-space').value), v = storageView;
  if (!v) return;
  const capacity = space === 2 ? v.firstCapacity : space === 49 ? v.secondCapacity : v.accountCapacity;
  const occupied = v.rows.filter(i => i.space === space).sort((a,b) => a.item-b.item || a.slot-b.slot).map(i => i.slot);
  const used = new Set(occupied);
  await mutateStorage('sort', {space, permutation: [...occupied, ...Array.from({length: capacity}, (_,i)=>i).filter(i=>!used.has(i))]});
}
async function moveStorage() {
  const source = storageView?.rows.find(i => String(i.instance) === $('#storage-item').value);
  if (!source) throw new Error('请选择物品');
  const bag = Number($('#storage-target').value), slot = Number($('#storage-slot').value);
  const target = storageView.rows.find(i => i.space === bag && i.slot === slot);
  await mutateStorage('move', {move: {bag: source.space, slot: source.slot, item: source.item, count: Number($('#storage-count').value), otherBag: bag, otherSlot: slot, otherItem: target?.item || 0, appearanceFlag: 0}});
}
