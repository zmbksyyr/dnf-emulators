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
  displayProfile(view);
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
  const scope = ['progress','honor'].includes(action) ? '/accounts/' + character.accountId : '/characters/' + character.characterId;
  const result = await post(scope + '/' + action, pendingProgression.body);
  pendingProgression = null;
  await afterWrite(`${result.detail.replayed ? '原操作已经完成，未重复执行。' : '操作完成。'}${result.notice}`);
}
async function deleteInventory(instances) {
  if (!instances.length) throw new Error('当前分类为空');
  await mutateProgression('inventory-delete', {instances}, `删除当前选择的 ${instances.length} 件物品？此操作不可撤销。`);
}

function displayProfile(v) {
  const p = v.profile;
  if (!p) return;
  $('#profile-name').value = v.character.name;
  $('#profile-job').value = p.job;
  $('#profile-expertjob').value = p.expertLevel || 1;
  $('#profile-expertjob').max = v.expertMax || 1;
  $('#profile-progress').value = v.explorerLevel;
  $('#profile-progress').min = v.explorerFloor;
  $('#profile-progress').max = v.explorerMax;
  $('#profile-honor').value = p.honor;
  $('#profile-guild-honor').value = p.points;
  const choices = v.oathOptions || [], select = $('#profile-oath');
  select.replaceChildren();
  for (const id of choices) select.add(new Option('节点 ' + id, id));
  if (!choices.length) select.add(new Option('需 115 级并装备对应誓约', ''));
  else select.value = p.oathChoice || v.oathDefault;
  $('#set-oath').disabled = select.disabled = !choices.length;
  $('#set-expertjob').disabled = p.shopOpen || !v.expertMax;
  $('#profile-note').textContent = '冒险团可调 ' + v.explorerFloor + '–' + v.explorerMax + ' 级，保留自然贡献，不补发货币。副职业上限 ' + v.expertMax + ' 级。' + (p.shopOpen ? '请先关闭副职业店铺。' : '') + (choices.length ? '誓约装备：' + p.oathItem : '');
}
function applyProfile(key) {
  const c = requireCharacter(), v = progressionView;
  if (!v?.profile || v.characterId !== c.characterId) throw new Error('请刷新 PVF 角色规则');
  const input = $('#profile-' + key);
  if (!input.value.trim() || !input.checkValidity()) throw new Error('请检查新值及允许范围');
  const args = { value: Number(input.value) };
  let label = {progress:'冒险团等级', honor:'账号荣誉等级', 'guild-honor':'公会荣誉点数', expertjob:'副职业等级', oath:'迷雾誓约节点', name:'角色名'}[key];
  if (key === 'name') { delete args.value; args.name = input.value; }
  if (key === 'expertjob') {
    const job = $('#profile-job'); args.job = Number(job.value);
    if (!args.job) throw new Error('请选择副职业');
    label = job.selectedOptions[0].text + '等级（变更时按该级起始经验设置）';
  }
  if (key === 'oath') { args.item = v.profile.oathItem; args.choice = args.value; delete args.value; }
  if (key === 'progress' || key === 'honor') args.characterId = c.characterId;
  return mutateProgression(key, args, '确认将「' + v.character.name + '」的' + label + '设为 ' + input.value + '？');
}
