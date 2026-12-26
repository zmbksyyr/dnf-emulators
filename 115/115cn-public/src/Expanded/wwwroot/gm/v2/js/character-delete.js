(() => {
  const section = document.createElement('section');
  section.className = 'character-danger';
  section.innerHTML = '<div><h3>删除角色</h3><p class="hint">永久删除当前角色及其物品、邮件和进度。账号点券、晶体等共享数据保留。</p></div><button type="button" class="write danger">删除角色</button>';
  document.querySelector('[data-panel="overview"]').append(section);
  const dialog = document.createElement('dialog');
  dialog.className = 'progression-dialog character-delete-dialog';
  dialog.setAttribute('aria-labelledby', 'character-delete-title');
  dialog.innerHTML = `<form><h2 id="character-delete-title">确认删除角色</h2>
    <p class="delete-target"></p><p class="hint">此操作不可撤销。请先退出该账号的游戏客户端，选角界面也需退出。</p>
    <label>输入完整角色名确认<input name="confirmation" autocomplete="off" spellcheck="false" required></label>
    <p class="delete-error" role="alert"></p><footer class="progression-footer"><button type="button" class="secondary">取消</button><button type="submit" class="danger" disabled>永久删除</button></footer></form>`;
  document.body.append(dialog);
  const input = dialog.querySelector('input'), submit = dialog.querySelector('[type="submit"]'), cancel = dialog.querySelector('[type="button"]');
  let target = null, sending = false;
  function update() { submit.disabled = sending || !onlineAdminReady || !target || input.value !== target.name; }
  section.querySelector('button').onclick = () => {
    if (!selected || busy || !onlineAdminReady) return;
    target = { id: selected.id, accountId: selected.accountId, name: selected.name };
    dialog.querySelector('.delete-target').textContent = `${target.name} · 账号 ${target.accountId} · 角色 ${target.id}`;
    input.value = ''; dialog.querySelector('.delete-error').textContent = ''; update(); dialog.showModal(); input.focus();
  };
  input.oninput = update;
  cancel.onclick = () => { if (!sending) dialog.close(); };
  dialog.addEventListener('cancel', e => { if (sending) e.preventDefault(); });
  document.addEventListener('dnf110:character-selected', () => { if (!sending && dialog.open) dialog.close(); });
  dialog.querySelector('form').onsubmit = async e => {
    e.preventDefault();
    if (sending || busy || !onlineAdminReady || !target || input.value !== target.name) return;
    sending = true; busy = true; input.disabled = cancel.disabled = true; update(); lock();
    try {
      const result = await api(`characters/${target.id}/delete`, { accountId: target.accountId, name: input.value });
      if (selected?.id === target.id) selected = null;
      dialog.close(); await refresh(); message(result.message);
    } catch (error) { dialog.querySelector('.delete-error').textContent = error.message; }
    finally { sending = false; busy = false; input.disabled = cancel.disabled = false; update(); lock(); }
  };
  lock();
})();
