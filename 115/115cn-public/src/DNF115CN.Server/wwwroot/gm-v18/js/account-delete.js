(() => {
  const section = document.createElement('section');
  section.className = 'character-danger';
  section.innerHTML = '<div><h3>删除账号</h3><p class="hint">永久删除整个账号：点券、晶体、仓库、收集箱、皮肤，以及该账号下全部角色（含物品、邮件、进度）。</p></div><button type="button" class="write danger">删除账号</button>';
  document.querySelector('[data-panel="overview"]').append(section);
  const dialog = document.createElement('dialog');
  dialog.className = 'progression-dialog character-delete-dialog';
  dialog.setAttribute('aria-labelledby', 'account-delete-title');
  dialog.innerHTML = `<form><h2 id="account-delete-title">确认删除账号</h2>
    <label>选择要删除的账号<select name="account" class="account-delete-select" required>
      <option value="">— 请选择账号 —</option>
    </select></label>
    <p class="delete-target" role="status"></p>
    <p class="hint">此操作不可撤销，将删除该账号及其全部角色的所有数据。请先退出该账号的所有游戏客户端。</p>
    <p class="delete-error" role="alert"></p><footer class="progression-footer"><button type="button" class="secondary">取消</button><button type="submit" class="danger" disabled>永久删除</button></footer></form>`;
  document.body.append(dialog);
  const select = dialog.querySelector('select'), submit = dialog.querySelector('[type="submit"]'), cancel = dialog.querySelector('[type="button"]');
  let accounts = [], target = null, sending = false;
  function update() { submit.disabled = sending || !onlineAdminReady || !target; }
  function showTarget() {
    const a = accounts.find(x => String(x.accountId) === select.value);
    target = a || null;
    dialog.querySelector('.delete-target').textContent = a
      ? `账号 ${a.accountName}（ID ${a.accountId}）· 该账号角色 ${a.characterCount} 个：${a.characters.join('、') || '（无）'}`
      : '';
    dialog.querySelector('.delete-error').textContent = '';
    update();
  }
  section.querySelector('button').onclick = async () => {
    if (!onlineAdminReady || busy) return;
    try {
      const res = await fetch('/api/accounts/list', { headers: { 'X-GM-Request': '1' } });
      const data = await res.json();
      if (!data.ok) throw new Error(data.message || '读取账号失败');
      accounts = data.accounts || [];
      if (!accounts.length) { message('数据库中没有账号', true); return; }
      accounts.sort((a, b) => (a.accountId || 0) - (b.accountId || 0));
      select.innerHTML = '<option value="">— 请选择账号 —</option>' + accounts.map((a, i) =>
        `<option value="${a.accountId}">账号 ${i + 1} (${a.accountName}) · ${a.characterCount} 个角色</option>`).join('');
      target = null; update(); dialog.showModal();
    } catch (error) { message(error.message, true); }
  };
  select.onchange = showTarget;
  cancel.onclick = () => { if (!sending) dialog.close(); };
  dialog.addEventListener('cancel', e => { if (sending) e.preventDefault(); });
  document.addEventListener('dnf110:character-selected', () => { if (!sending && dialog.open) dialog.close(); });
  dialog.querySelector('form').onsubmit = async e => {
    e.preventDefault();
    if (sending || busy || !onlineAdminReady || !target) return;
    sending = true; busy = true; select.disabled = cancel.disabled = true; update(); lock();
    try {
      const result = await api(`accounts/${target.accountId}/delete`, { confirm: true });
      dialog.close(); selected = null; await refresh(); message(result.message);
    } catch (error) { dialog.querySelector('.delete-error').textContent = error.message; }
    finally { sending = false; busy = false; select.disabled = cancel.disabled = false; update(); lock(); }
  };
  lock();
})();
