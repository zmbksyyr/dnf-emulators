(() => {
  const section = document.createElement('section');
  section.className = 'character-danger';
  section.innerHTML = '<div><h3>删除角色</h3><p class="hint">选择账号及其下的角色永久删除：物品、邮件、进度。账号点券、晶体等共享数据保留。</p></div><button type="button" class="write danger">删除角色</button>';
  document.querySelector('[data-panel="overview"]').append(section);
  const dialog = document.createElement('dialog');
  dialog.className = 'progression-dialog character-delete-dialog';
  dialog.setAttribute('aria-labelledby', 'character-delete-title');
  dialog.innerHTML = `<form><h2 id="character-delete-title">删除角色</h2>
    <label>选择账号<select name="account" class="character-delete-select" required>
      <option value="">— 请选择账号 —</option>
    </select></label>
    <label>选择角色<select name="character" class="character-delete-select" required disabled>
      <option value="">— 请先选择账号 —</option>
    </select></label>
    <p class="delete-target" role="status"></p>
    <p class="hint">此操作不可撤销。请先退出该账号的游戏客户端，选角界面也需退出。</p>
    <p class="delete-error" role="alert"></p><footer class="progression-footer"><button type="button" class="secondary">取消</button><button type="button" class="danger del-all-chars" disabled>删除该账号全部角色</button><button type="submit" class="danger" disabled>永久删除</button></footer></form>`;
  document.body.append(dialog);
  const acctSel = dialog.querySelector('[name="account"]'), charSel = dialog.querySelector('[name="character"]');
  const submit = dialog.querySelector('[type="submit"]'), cancel = dialog.querySelector('[type="button"]');
  const delAll = dialog.querySelector('.del-all-chars');
  let accounts = [], target = null, sending = false;
  function update() { submit.disabled = sending || !onlineAdminReady || !target; delAll.disabled = sending || !onlineAdminReady || !acctSel.value; }
  function refreshTarget() {
    target = null;
    const char = charSel.selectedOptions[0]?.dataset;
    if (char) target = { id: Number(char.id), accountId: Number(char.accountId), name: char.name };
    dialog.querySelector('.delete-target').textContent = target
      ? `将删除：${target.name} · 账号 ${acctSel.selectedOptions[0].textContent} · 角色 ID ${target.id}`
      : '';
    dialog.querySelector('.delete-error').textContent = '';
    update();
  }
  function fillAccounts() {
    const sorted = accounts.map((a, i) => ({ a, no: i + 1 }));
    acctSel.innerHTML = '<option value="">— 请选择账号 —</option>' + sorted.map(({ a, no }) =>
      `<option value="${a.accountId}">账号 ${no} (${a.accountName ?? a.accountId}) · ${a.characters.length} 个角色</option>`).join('');
    charSel.innerHTML = '<option value="">— 请先选择账号 —</option>';
    charSel.disabled = true;
    target = null; update();
  }
  section.querySelector('button').onclick = () => {
    if (!onlineAdminReady || busy) return;
    const map = new Map();
    for (const c of rows || []) {
      if (c.accountId === undefined) continue;
      if (!map.has(c.accountId)) map.set(c.accountId, { accountId: c.accountId, accountName: c.accountName ?? c.accountId, accountPassword: c.accountPassword, characters: [] });
      map.get(c.accountId).characters.push(c);
    }
    accounts = [...map.values()].sort((x, y) => x.accountId - y.accountId);
    if (!accounts.length) { message('数据库中没有角色', true); return; }
    fillAccounts();
    dialog.querySelector('.delete-error').textContent = '';
    dialog.showModal();
    acctSel.focus();
  };
  acctSel.onchange = () => {
    const a = accounts.find(x => String(x.accountId) === acctSel.value);
    charSel.innerHTML = '<option value="">— 请选择角色 —</option>' + (a ? a.characters.map(c =>
      `<option value="${c.id}" data-id="${c.id}" data-account-id="${c.accountId}" data-name="${c.name}">${c.name} · ${characterJob(c)} · Lv.${c.level}（ID ${c.id}）</option>`).join('') : '');
    charSel.disabled = !a;
    refreshTarget();
  };
  charSel.onchange = refreshTarget;
  delAll.onclick = async () => {
    if (sending || busy || !onlineAdminReady || !acctSel.value) return;
    const a = accounts.find(x => String(x.accountId) === acctSel.value);
    if (!a) return;
    if (!window.confirm(`确认删除账号 ${a.accountId}（${a.accountName ?? a.accountId}）下全部 ${a.characters.length} 个角色？\n\n角色/背包/邮件/时装/技能/任务/装扮/共鸣等将全部删除，账号本身保留（点券/晶体/冒险团名）。\n此操作不可撤销！请先将该账号全部角色退出游戏。`)) return;
    sending = true; busy = true; acctSel.disabled = charSel.disabled = delAll.disabled = cancel.disabled = true; update(); lock();
    try {
      const resp = await fetch('/gmtool/delete_account_chars?accountId=' + a.accountId, { method: 'POST', headers: { 'X-GM-Request': '1' }, cache: 'no-store' });
      const j = await resp.json();
      if (!j.ok) { dialog.querySelector('.delete-error').textContent = j.message || '操作失败'; return; }
      dialog.close(); await refresh(); message(j.message || '已删除该账号全部角色');
    } catch (error) { dialog.querySelector('.delete-error').textContent = error.message; }
    finally { sending = false; busy = false; acctSel.disabled = charSel.disabled = cancel.disabled = false; update(); lock(); }
  };
  cancel.onclick = () => { if (!sending) dialog.close(); };
  dialog.addEventListener('cancel', e => { if (sending) e.preventDefault(); });
  document.addEventListener('dnf110:character-selected', () => { if (!sending && dialog.open) dialog.close(); });
  dialog.querySelector('form').onsubmit = async e => {
    e.preventDefault();
    if (sending || busy || !onlineAdminReady || !target) return;
    sending = true; busy = true; acctSel.disabled = charSel.disabled = cancel.disabled = true; update(); lock();
    try {
      const resp = await fetch(`/gmtool/delete_character?characterId=${target.id}&accountId=${target.accountId}`, { method: 'POST', headers: { 'X-GM-Request': '1' }, cache: 'no-store' });
      const j = await resp.json();
      if (!j.ok) { dialog.querySelector('.delete-error').textContent = j.message || '操作失败'; return; }
      if (selected?.id === target.id) selected = null;
      dialog.close(); await refresh(); message(j.message);
    } catch (error) { dialog.querySelector('.delete-error').textContent = error.message; }
    finally { sending = false; busy = false; acctSel.disabled = charSel.disabled = cancel.disabled = false; update(); lock(); }
  };
  lock();
})();
