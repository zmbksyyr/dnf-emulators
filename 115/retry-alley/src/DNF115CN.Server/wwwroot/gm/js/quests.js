// 任务只读视图。标记可交 / 强制完成 / 整链完成都还没有服务端用例。
'use strict';

const QUEST_STATES = { active: '进行中', ready: '可交付', finished: '已完成' };

async function loadQuests(epoch) {
  const character = state.character;
  if (!character) return;
  const rows = await api(`/characters/${character.characterId}/quests?accountId=${character.accountId}`);
  if (epoch !== state.epoch) return;
  const counts = rows.reduce((all, item) => {
    all[item.state] = (all[item.state] || 0) + 1;
    return all;
  }, {});
  $('#quest-summary').textContent = `进行中 ${counts.active || 0} · 可交付 ${counts.ready || 0} · 已完成 ${counts.finished || 0}`;
  fillTable('#quest-table', rows.map((item) => {
    const actions = document.createElement('td');
    if (item.state === 'active') {
      const ready = document.createElement('button');
      ready.type = 'button';
      ready.className = 'mini';
      ready.dataset.questReady = item.quest;
      ready.textContent = '标记可交';
      ready.title = '清零目标计数；回城正常交付拿真实奖励';
      actions.append(ready);
    }
    if (item.state !== 'finished') {
      const force = document.createElement('button');
      force.type = 'button';
      force.className = 'mini';
      force.dataset.completeQuest = item.quest;
      force.textContent = '强制完成';
      actions.append(force);
    }
    return row([cell(item.name, 'wrap'), item.quest, QUEST_STATES[item.state] || item.state,
      item.state === 'active' ? number(item.remaining) : '—', actions]);
  }), '这个角色还没有任务记录');
}
