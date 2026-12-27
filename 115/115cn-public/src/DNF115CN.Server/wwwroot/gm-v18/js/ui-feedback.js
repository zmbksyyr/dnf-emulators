// Shared feedback stays in view even when the result table is long.
const feedback = document.createElement('aside');
feedback.className = 'gm-feedback'; feedback.hidden = true;
feedback.innerHTML = '<div class="gm-feedback-copy" role="status" aria-live="polite" aria-atomic="true"><strong></strong><p></p></div><div class="gm-feedback-actions"><button type="button" class="secondary" hidden>查看邮件</button><button type="button" class="secondary" aria-label="关闭操作提示">×</button></div>';
document.body.append(feedback);
let feedbackTimer;
const feedbackAction = feedback.querySelector('button');
feedback.querySelector('[aria-label="关闭操作提示"]').onclick = () => { clearTimeout(feedbackTimer); feedback.hidden = true; };
function notifyMessage(text, tone = 'success', title, action) {
  if (!text) return;
  clearTimeout(feedbackTimer); feedback.hidden = false; feedback.dataset.tone = tone;
  feedback.querySelector('strong').textContent = title || (tone === 'error' ? '操作未完成' : tone === 'warning' ? '请注意' : '操作完成');
  feedback.querySelector('p').textContent = text;
  feedbackAction.hidden = !action; feedbackAction.onclick = action || null;
  if (tone === 'success') feedbackTimer = setTimeout(() => { feedback.hidden = true; }, 3500);
}
async function openMailForRecipient(recipient) {
  const character = rows.find(c => c.id === recipient.id);
  if (!character) return message('角色列表已变化，请刷新后查看邮件。', 'warning');
  if (selected?.id !== character.id) await select(character);
  document.querySelector('[data-tab="mail"]').click();
  await loadMail();
}
async function afterMailDelivery(recipient, itemName, count) {
  message(`已发送给「${recipient.name}」：${itemName} × ${count}。请在游戏邮箱领取。`, 'success', '邮件已发送',
    () => openMailForRecipient(recipient));
  if (selected?.id !== recipient.id) return;
  // Mail IDs participate in the CN optimistic snapshot, so the character revision must advance as well.
  await refresh();
  if (selected?.id === recipient.id && (mailView.error || inventoryView.error))
    message(`邮件已发送给「${recipient.name}」，但列表刷新失败。请点击刷新核对，无需重复发送。`, 'warning', '已发送，刷新待重试');
}
