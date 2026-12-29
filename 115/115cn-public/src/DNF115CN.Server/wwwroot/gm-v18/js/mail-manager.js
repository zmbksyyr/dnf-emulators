const mailView = {owner: null, rows: [], selected: new Set(), filter: 'all', sequence: 0, loading: false, error: '', deletion: null};
const mailEl = id => document.getElementById(id);
function mailNode(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}
function filteredMail() {
  const query = mailEl('mail-query').value.trim().toLowerCase();
  return mailView.rows.filter(m => (mailView.filter === 'all' || Boolean(m.claimed||m.cancelled) === (mailView.filter === 'claimed')) && `${m.id} ${m.itemId} ${m.display?.name||''}`.toLowerCase().includes(query));
}
window.updateMailControls = function () {
  const disabled = busy || !onlineAdminReady || mailView.loading || Boolean(mailView.error) || mailView.owner !== selected?.id;
  mailEl('mail-delete-selected').disabled = disabled || !mailView.selected.size;
  document.querySelectorAll('[data-mail-delete]').forEach(b => b.disabled = disabled);
  mailEl('mail-delete-confirm').disabled = disabled;
  mailEl('mail-refresh').disabled = busy || mailView.loading;
  const visible = filteredMail();
  const count = visible.filter(m => mailView.selected.has(m.id)).length;
  const all = mailEl('mail-select-all');
  all.checked = visible.length > 0 && count === visible.length;
  all.indeterminate = count > 0 && count < visible.length;
  all.disabled = !visible.length || mailView.loading;
  mailEl('mail-selection').textContent = mailView.selected.size ? `已选择 ${mailView.selected.size} 封邮件 · 当前显示 ${visible.length} 封` : `当前显示 ${visible.length} 封 · 尚未选择邮件`;
};
function renderMail() {
  const root = mailEl('mail-records');
  root.replaceChildren();
  mailEl('mail-owner').textContent = `${selected?.name ?? '未选择角色'} · 角色 ${selected?.id ?? '—'} 的邮件`;
  const pending = mailView.rows.filter(m => !m.claimed&&!m.cancelled).length;
  mailEl('mail-total-count').textContent = mailView.rows.length;
  mailEl('mail-pending-count').textContent = pending;
  mailEl('mail-claimed-count').textContent = mailView.rows.length - pending;
  const visible = filteredMail();
  if (mailView.loading || mailView.error || !visible.length) {
    const row = mailNode('tr'), cell = mailNode('td', undefined, 'mail-empty');
    cell.colSpan = 6;
    cell.append(mailNode('strong', mailView.loading ? '正在读取邮件…' : mailView.error ? '邮件读取失败' : mailView.rows.length ? '没有匹配的邮件' : '暂无邮件'));
    cell.append(mailNode('p', mailView.error || (mailView.loading ? '请稍候' : mailView.rows.length ? '试试其他状态或清空搜索条件。' : '从发放物品或时装实验室发送后，可在这里查看。')));
    row.append(cell); root.append(row);
  } else for (const m of visible) {
    const row = mailNode('tr');
    row.classList.toggle('mail-row-selected', mailView.selected.has(m.id));
    const pick = mailNode('td'), checkbox = mailNode('input');
    checkbox.type = 'checkbox'; checkbox.checked = mailView.selected.has(m.id);
    checkbox.setAttribute('aria-label', `选择邮件 ${m.id}`);
    checkbox.onchange = () => { checkbox.checked ? mailView.selected.add(m.id) : mailView.selected.delete(m.id); row.classList.toggle('mail-row-selected', checkbox.checked); window.updateMailControls(); };
    pick.append(checkbox);
    const attachment = mailNode('td'), item = mailNode('div', undefined, 'mail-attachment');
    const icon = createItemIcon(m.itemId, m.listType);
    const detail = mailNode('div');
    detail.append(mailNode('strong', m.display?.name || `物品 #${m.itemId}`), mailNode('small', `#${m.itemId} · 数量 × ${m.count}`));
    item.append(icon, detail); attachment.append(item);
    const timestamp = new Date(Number(m.createdAt) * 1000);
    const state = mailNode('td'); state.append(mailNode('span', m.cancelled ? '已撤销' : m.claimed ? '已领取' : '待领取', `mail-badge ${m.claimed ? 'claimed' : 'pending'}`));
    const action = mailNode('td'), remove = mailNode('button', '删除', 'mail-delete-link');
    remove.type = 'button'; remove.dataset.mailDelete = m.id;
    remove.onclick = () => confirmMailDelete([m.id]); action.append(remove);
    row.append(pick, attachment, mailNode('td', `#${m.id}`, 'mail-id'), mailNode('td', Number.isNaN(timestamp.getTime()) ? '—' : timestamp.toLocaleString('zh-CN', {hour12:false}), 'mail-date'), state, action);
    root.append(row);
  }
  window.updateMailControls();
}
async function loadMail() {
  const id = selected?.id; if (id == null) return;
  const sequence = ++mailView.sequence;
  if (mailView.owner !== id) {
    mailView.owner = id; mailView.rows = []; mailView.filter = 'all'; mailEl('mail-query').value = '';
    document.querySelectorAll('[data-mail-filter]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.mailFilter === 'all')));
    mailEl('mail-delete-dialog').close(); mailView.deletion = null;
  }
  mailView.selected.clear(); mailView.loading = true; mailView.error = ''; renderMail();
  try {
    const mails = await api(`characters/${id}/mail`);
    if (selected?.id !== id || sequence !== mailView.sequence) return;
    mailView.rows = mails;
    mailView.loading=false;renderMail();
    await Promise.allSettled(mails.map(async m=>{m.display=await getItemDisplay(m.itemId);}));
  } catch (e) {
    if (selected?.id !== id || sequence !== mailView.sequence) return;
    mailView.rows = []; mailView.error = e.message;
  } finally {
    if (selected?.id === id && sequence === mailView.sequence) { mailView.loading = false; renderMail(); }
  }
}
function confirmMailDelete(ids) {
  if (busy || !onlineAdminReady || mailView.loading || mailView.owner !== selected?.id) return;
  const mails = mailView.rows.filter(m => ids.includes(m.id));
  if (!mails.length) return;
  mailView.deletion = {owner: selected.id, ids: mails.map(m => m.id)};
  mailEl('mail-delete-dialog').returnValue = '';
  const pending = mails.filter(m => !m.claimed&&!m.cancelled).length;
  mailEl('mail-delete-description').textContent = `将删除「${selected.name}」的 ${mails.length} 封邮件。${pending ? `其中 ${pending} 封尚未领取，附件也将删除。` : '这些邮件均已领取，背包中的物品会保留。'}`;
  mailEl('mail-delete-dialog').showModal();
}
mailEl('mail-delete-dialog').addEventListener('close', async () => {
  const deletion = mailView.deletion; mailView.deletion = null;
  if (mailEl('mail-delete-dialog').returnValue !== 'confirm' || !deletion || selected?.id !== deletion.owner) return;
  await manage('delete-mail', {mailIds: deletion.ids.sort((a,b) => a-b)});
});
mailEl('mail-delete-selected').onclick = () => confirmMailDelete([...mailView.selected]);
mailEl('mail-query').oninput = () => {mailView.selected.clear(); renderMail();};
document.querySelectorAll('[data-mail-filter]').forEach(b => b.onclick = () => {
  mailView.filter = b.dataset.mailFilter; mailView.selected.clear();
  document.querySelectorAll('[data-mail-filter]').forEach(t => t.setAttribute('aria-pressed', String(t === b)));
  renderMail();
});
mailEl('mail-select-all').onchange = e => { mailView.selected.clear(); if (e.target.checked) filteredMail().forEach(m => mailView.selected.add(m.id)); renderMail(); };
