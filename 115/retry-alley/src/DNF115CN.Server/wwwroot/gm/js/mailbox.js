// 邮件记录。撤销只对未领取附件有效，并保留发放凭据（重试不会重新发货）。
'use strict';

const MAIL_STATES = ['待领取', '已领取', '已撤销'];

async function loadMailbox(epoch) {
  const character = state.character;
  if (!character) return;
  const rows = await api(`/mail?accountId=${character.accountId}&characterId=${character.characterId}`);
  if (epoch !== state.epoch) return;
  const pending = rows.filter((item) => item.status === 0).length;
  $('#mail-summary').textContent = `${rows.length} 封 · 待领取 ${pending}`;
  fillTable('#mail-table', rows.map((item) => {
    const actions = document.createElement('td');
    if (item.status === 0) {
      const cancel = document.createElement('button');
      cancel.type = 'button';
      cancel.className = 'mini';
      cancel.dataset.cancelMail = item.id;
      cancel.textContent = '撤销';
      actions.append(cancel);
    }
    const remove = document.createElement('button');
    remove.type = 'button'; remove.className = 'mini'; remove.dataset.deleteMail = item.id;
    remove.textContent = '删除记录'; actions.append(remove);
    return row([item.id, cell(item.name, 'wrap'), item.item, number(item.quantity), item.sender,
      formatTime(item.createdAt), formatTime(item.expiresAt),
      MAIL_STATES[item.status] || item.status, actions]);
  }), '这个角色还没有邮件记录');
}

async function cancelMail(mailId) {
  const character = state.character;
  if (!character) return;
  await post('/mail/cancel', {
    accountId: character.accountId,
    characterId: character.characterId,
    mailId: Number(mailId),
  });
  toast('已撤销未领取附件');
  await Promise.all([loadMailbox(state.epoch), reloadSelectedCharacter()]);
}
