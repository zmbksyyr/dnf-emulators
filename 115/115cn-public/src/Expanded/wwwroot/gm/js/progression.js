'use strict';
let progressionView = null;
let pendingProgression = null;

async function loadProgression(epoch) {
  const character = state.character;
  if (!character) return;
  const view = await api(`/characters/${character.characterId}/progression?accountId=${character.accountId}`);
  if (epoch !== state.epoch) return;
  progressionView = { ...view, characterId: character.characterId };
  const growth = $('#write-growth'); growth.replaceChildren();
  for (const branch of view.growths || []) {
    const option = new Option(branch.name, branch.value);
    option.selected = branch.value === view.character.growth; growth.add(option);
  }
  renderAwakening();
  $('#skill-preferences').textContent = (view.skillPreferences || []).map(p =>
    '第 ' + (p.page + 1) + ' 页：技能改键 ' + (p.commands || []).length + ' 条；连招 ' +
    (p.preset ? p.preset.skills.map(id => id < 0 ? '空' : id).join(' → ') + '（延迟值 ' + p.preset.delay + '）' : '未保存')).join(' / ');
  $('#progression-summary').textContent = `PVF基础SP ${view.baseSp} · GM额外SP ${view.spBonus} · 额外定制点 ${view.customizationBonus} · 可跳过主线 ${view.mainQuests.length}`;
  $('#base-stats').textContent = 'PVF基础属性（不含装备与被动）\n' + view.baseStats.map(row => row.name + '：' + row.value.toLocaleString()).join(' / ');
}
function renderAwakening() {
  const selector = $('#write-awakening'); selector.replaceChildren();
  const branch = progressionView?.growths.find(g => g.value === Number($('#write-growth').value));
  for (const stage of branch?.awakenings || []) {
    const option = new Option(stage === 0 ? '未觉醒' : `${stage}觉`, stage);
    option.selected = stage === progressionView.character.awakening; selector.add(option);
  }
}
async function mutateProgression(action, arguments_, message) {
  const character = requireCharacter();
  if (!progressionView || progressionView.characterId !== character.characterId) throw new Error('请先刷新PVF角色规则');
  const signature = JSON.stringify([character.accountId, character.characterId, action, arguments_]);
  if (!pendingProgression || pendingProgression.signature !== signature) {
    pendingProgression = { signature, body: { accountId: character.accountId, requestId: crypto.randomUUID(), revision: progressionView.revision, ...arguments_ } };
  }
  if (!confirm(message)) return;
  const result = await post(`/characters/${character.characterId}/${action}`, pendingProgression.body);
  pendingProgression = null;
  await afterWrite(`${result.detail.replayed ? '原操作已经完成，未重复执行。' : '操作完成。'}${result.notice}`);
}
async function deleteInventory(instances) {
  if (!instances.length) throw new Error('当前分类为空');
  await mutateProgression('inventory-delete', {instances}, `删除当前选择的 ${instances.length} 件物品？此操作不可撤销。`);
}
