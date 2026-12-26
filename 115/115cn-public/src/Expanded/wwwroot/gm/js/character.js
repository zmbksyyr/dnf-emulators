// 角色与账号概览；职业名称来自同一份当前PVF。
'use strict';

function jobName(job, growth) {
  const base = state.runtime?.professions?.find(p => p.job === job)?.name || '职业 ' + job;
  return `${base} / 转职 ${growth}`;
}

function renderCharacterHeader() {
  const character = state.character;
  const host = $('#character-header');
  host.replaceChildren();
  if (!character) return;
  const name = document.createElement('span');
  name.className = 'name';
  name.textContent = character.name;
  const meta = document.createElement('span');
  meta.className = 'hint';
  meta.textContent = `#${character.characterId} · 账号 ${character.accountName} (#${character.accountId})`
    + ` · ${jobName(character.job, character.growth)} · Lv${character.level}`;
  host.append(name, meta);

  keyValues('#overview-character', [
    ['角色 ID', character.characterId],
    ['槽位', character.slot],
    ['职业 / 转职', jobName(character.job, character.growth)],
    ['等级', character.level],
    ['经验', number(character.experience)],
    ['金币', number(character.gold)],
    ['物品栏扩展', character.expansion],
    ['物品实例', number(character.items)],
    ['待领取邮件', number(character.pendingMail)],
    ['进行中任务', number(character.activeQuests)],
    ['已完成任务', number(character.finishedQuests)],
    ['序章完成', character.tutorialCompleted ? '是' : '否'],
  ]);

  const account = state.account;
  keyValues('#overview-account', account ? [
    ['账号 ID', account.accountId],
    ['账号名', account.accountName],
    ['角色数', account.characters],
    ['点券余额', number(account.cashBalance)],
    ['创建时间', formatStamp(account.createdAt)],
    ['最近登录', formatStamp(account.lastLogin)],
    ['状态', account.disabled ? '已停用' : '正常'],
  ] : []);
}
