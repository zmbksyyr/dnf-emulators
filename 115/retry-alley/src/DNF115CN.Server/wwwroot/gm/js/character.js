// 角色与账号概览；职业名称来自同一份当前PVF。
'use strict';

function jobName(job, growth) {
  const base = state.runtime?.professions?.find(p => p.job === job)?.name || '职业 ' + job;
  return `${base} / 转职 ${growth}`;
}

let collectionReadSerial = 0;
function clearCollectionViews() {
  ++collectionReadSerial;
  fillTable('#title-read', [], '未查询');
  fillTable('#achievement-read', [], '未查询');
  $('#title-summary').textContent = '点击只读查询查看当前角色称号簿。';
  $('#achievement-summary').textContent = '成就按账号共享，未启用时不创建数据。';
  $('#collection-read').disabled = !state.character;
}

async function readCollections() {
  clearCollectionViews();
  const owner = state.character;
  if (!owner) return;
  const { characterId, accountId } = owner;
  const epoch = state.epoch, serial = collectionReadSerial;
  const current = () => serial === collectionReadSerial && epoch === state.epoch &&
    state.character?.characterId === characterId && state.character?.accountId === accountId;
  $('#collection-read').disabled = true;
  async function query(key, path, format) {
    const status = $('#' + key + '-summary');
    status.textContent = '查询中…';
    try {
      const data = await api(`/characters/${characterId}/${path}?accountId=${accountId}`);
      if (!current()) return;
      const { summary, rows } = format(data);
      fillTable('#' + key + '-read', rows.map(values => row(values.map(value => cell(String(value))))), '暂无记录');
      status.textContent = summary;
    } catch (err) {
      if (!current()) return;
      fillTable('#' + key + '-read', [], '不可用');
      status.textContent = err.status === 503 ? '此存档未启用该模块，未初始化。' : '本次查询失败，请重新选择角色后重试。';
    }
  }
  await query('title', 'titlebook', data => ({
    summary: `角色称号簿：${data.filter(x => x.bookSlot != null).length} 件实物，${data.filter(x => x.registered && x.bookSlot == null).length} 条仅登记。`,
    rows: data.map(x => [x.itemId, x.bookSlot ?? '无', x.registered ? '是' : '否'])
  }));
  if (!current()) return;
  await query('achievement', 'achievements', data => ({
    summary: `账号成就：${data.items.length} 项，声望 ${data.reputation}。`,
    rows: data.items.map(x => [x.achievementId, x.progressValue ?? '无记录', x.claimedLevels, x.claimedPoints])
  }));
  if (current()) $('#collection-read').disabled = false;
}

function renderCharacterHeader() {
  clearCollectionViews();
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
