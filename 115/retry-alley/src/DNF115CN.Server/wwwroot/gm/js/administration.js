// 写入口。每一项都由服务端的所属用例执行；这里只收集输入并把结果显示出来。
// 所有写入都是绝对赋值或幂等迁移，唯一累加的是点券充值（带请求 ID，重发不重复到账）。
'use strict';

function writeResult(message, isError) {
  const el = $('#write-message');
  el.textContent = message;
  el.className = 'message' + (isError ? '' : ' ok');
}

/** 写完刷新受影响的视图：角色行、背包、邮件都可能变。 */
async function afterWrite(detail) {
  writeResult(detail);
  await loadAccounts();
  if (state.account) {
    const account = state.accounts.find((a) => a.accountId === state.account.accountId);
    if (account) state.account = account;
  }
  await reloadSelectedCharacter();
  await Promise.all([loadInventory(state.epoch), loadQuests(state.epoch), loadMailbox(state.epoch), loadProgression(state.epoch)]);
}

function requireCharacter() {
  if (!state.character) throw new Error('请先选择角色');
  return state.character;
}

async function setLevel() {
  const character = requireCharacter();
  const level = Number($('#write-level').value);
  const max = (state.runtime && state.runtime.maximumLevel) || 150;
  if (!Number.isInteger(level) || level < 1 || level > max) throw new Error(`等级必须在 1 到 ${max} 之间`);
  if (!confirm(`把 ${character.name} 设为 ${level} 级？经验会一并写成该等级的最低值，不发任何奖励。`)) return;
  const result = await post(`/characters/${character.characterId}/level`, {
    accountId: character.accountId, level,
  });
  await afterWrite(`已设为 ${result.detail.level} 级，经验 ${number(result.detail.experience)}。${result.notice}`);
}

async function setGold() {
  const character = requireCharacter();
  const gold = Number($('#write-gold').value);
  if (!Number.isInteger(gold) || gold < 0 || gold > 4294967295) throw new Error('金币必须在 0 到 4294967295 之间');
  if (!confirm(`把 ${character.name} 的金币覆写为 ${number(gold)}？原有数值会被替换。`)) return;
  const result = await post(`/characters/${character.characterId}/gold`, {
    accountId: character.accountId, gold,
  });
  await afterWrite(`金币已设为 ${number(result.detail.gold)}。${result.notice}`);
}

// 充值是累加：同一笔请求重发必须复用请求 ID，否则会到账两次。
let pendingCash = null;

async function creditCash() {
  if (!state.account) throw new Error('请先选择账号');
  const amount = Number($('#write-cash').value);
  if (!Number.isInteger(amount) || amount < 1) throw new Error('充值点券必须是正整数');
  const signature = `${state.account.accountId}:${amount}`;
  if (!pendingCash || pendingCash.signature !== signature) {
    pendingCash = { signature, id: crypto.randomUUID() };
  }
  if (!confirm(`给账号 ${state.account.accountName} 充值 ${number(amount)} 点券？这是累加，不是覆写。`)) return;
  const result = await post(`/accounts/${state.account.accountId}/cash`, { amount, requestId: pendingCash.id });
  pendingCash = null;
  await afterWrite(result.detail.replayed
    ? `这笔充值此前已入账，余额仍为 ${number(result.detail.balance)}。`
    : `已充值，余额 ${number(result.detail.balance)}。${result.notice}`);
}

async function setMaterial(item, count) {
  if (!state.account) throw new Error('请先选择账号');
  const value = Number(count);
  if (!Number.isInteger(value) || value < 0 || value > 2147483647) throw new Error('数量必须在 0 到 2147483647 之间');
  const result = await post(`/accounts/${state.account.accountId}/material`, { item: Number(item), count: value });
  await afterWrite(`物品 ${result.detail.item} 的共享余额已设为 ${number(result.detail.count)}。${result.notice}`);
}

async function cancelPendingMail() {
  const character = requireCharacter();
  if (!confirm(`撤销 ${character.name} 全部未领取附件？已领取的不受影响。`)) return;
  const result = await post('/mail/cancel-batch', {
    accountId: character.accountId, characterId: character.characterId, allPending: true,
  });
  await afterWrite(`已撤销 ${result.detail.cancelled} / ${result.detail.requested} 封待领取附件。`);
}

async function questAction(quest, action) {
  const character = requireCharacter();
  const result = await post(`/characters/${character.characterId}/quests/${quest}/${action}`, {
    accountId: character.accountId,
  });
  await afterWrite(action === 'accept'
    ? `已接受任务 ${result.detail.quest}。${result.notice}`
    : `任务 ${result.detail.quest} 已标记为可交付，回城找 NPC 交付即可拿到真实奖励。${result.notice}`);
}

async function acceptQuestFromInput() {
  const quest = Number($('#write-quest').value);
  if (!Number.isInteger(quest) || quest < 1 || quest > 65534) throw new Error('任务 ID 必须在 1 到 65534 之间');
  await questAction(quest, 'accept');
}

function renderMaterialEditors() {
  const view = inventoryView;
  const rows = (view && view.shared) || [];
  fillTable('#shared-table', rows.map((material) => {
    const input = document.createElement('input');
    input.type = 'number';
    input.min = '0';
    input.max = '2147483647';
    input.value = material.amount;
    input.className = 'narrow';
    input.dataset.materialItem = material.item;

    const apply = document.createElement('button');
    apply.type = 'button';
    apply.className = 'mini';
    apply.dataset.materialApply = material.item;
    apply.textContent = '覆写';

    const actions = document.createElement('td');
    actions.append(apply);
    const holder = document.createElement('td');
    holder.append(input);
    return row([material.slot, cell(material.name, 'wrap'), material.item, number(material.amount), holder, actions]);
  }), '没有共享材料');
}
