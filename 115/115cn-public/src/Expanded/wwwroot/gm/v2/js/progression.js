(() => {
  const root = document.createElement('section');
  root.className = 'gm-progression';
  root.innerHTML = `<h3>角色进阶</h3><div class="progression-actions">
    <button class="write" type="button" data-progress-action="grow">转职 / 觉醒</button>
    <button class="write" type="button" data-progress-action="complete-quests">一键完成主线任务</button>
    <button class="write" type="button" data-progress-action="unlock-special-slots">开启特殊装备槽</button>
    <button class="write" type="button" data-progress-action="set-sp">设置当前 SP</button>
    <button class="write" type="button" data-progress-action="set-tp">设置额外技能定制点</button>
    <button class="write" type="button" data-progress-action="black-diamond">开通 / 续期黑钻</button>
  </div>`;
  document.querySelector('[data-panel="overview"]').prepend(root);
  const dialog = document.createElement('dialog');
  dialog.className = 'progression-dialog';
  dialog.innerHTML = `<form><div class="progression-heading"><h3 id="progression-title"></h3>
    <button type="button" data-close aria-label="关闭">×</button></div>
    <p id="progression-owner"></p><div id="progression-fields"></div>
    <p id="progression-summary"></p><p id="progression-status" role="status"></p>
    <div class="progression-footer"><button type="button" data-close class="secondary">取消</button>
    <button type="submit" id="progression-submit" disabled>确认</button></div></form>`;
  dialog.setAttribute('aria-labelledby', 'progression-title');
  document.body.append(dialog);
  const field = id => dialog.querySelector(`#progression-${id}`);
  const requests = new Map();
  let target = null, operation = '', snapshot = null, version = 0, sending = false;
  const close = () => { if (!sending) { version++; dialog.close(); } };
  dialog.querySelectorAll('[data-close]').forEach(button => button.onclick = close);
  dialog.addEventListener('cancel', event => { if (sending) event.preventDefault(); else version++; });
  document.addEventListener('dnf110:character-selected', () => {
    if (target && target.id !== selected?.id) close();
  });
  function blockedReason() {
    if (!snapshot) return '读取角色状态…';
    if (snapshot.requiresReselect) return '请先返回选择角色页面，再重新打开此窗口。';
    if (operation === 'set-tp' && !snapshot.customizationUnlocked) return '需要先完成三次觉醒，才能设置额外技能定制点。';
    if (operation === 'complete-quests' && !snapshot.questCount) return '暂无待完成的主线任务。';
    if (operation === 'grow' && !snapshot.branches?.length) return '当前职业没有可用的转职分支。';
    if (operation === 'unlock-special-slots' && (snapshot.specialSlotFlags & 19) === 19) return '三个槽位均已开启。';
    return '';
  }
  function branchFields() {
    const branches = snapshot.branches;
    field('fields').innerHTML = `<div class="progression-selects"><label>转职分支<select id="progression-branch"></select></label>
      <label>觉醒阶段<select id="progression-awakening"></select></label></div>`;
    for (const branch of branches) {
      const name = branch.name.startsWith('<') ? (branch.id === 0 ? characterJob(target) : `转职 ${branch.id}`) : branch.name;
      field('branch').add(new Option(`${name} (${branch.id})`, branch.id));
    }
    field('branch').value = String(snapshot.growType);
    if (!field('branch').value && branches.length) field('branch').value = String(branches[0].id);
    function stages() {
      field('awakening').replaceChildren();
      const branch = branches.find(row => row.id === Number(field('branch').value));
      for (const value of branch?.awakenings || []) field('awakening').add(new Option(['未觉醒', '一次觉醒', '二次觉醒', '三次觉醒'][value] || String(value), value));
      field('awakening').value = String(branch?.awakenings.includes(snapshot.subGrowType) ? snapshot.subGrowType : 0);
    }
    field('branch').onchange = stages;
    stages();
  }
  async function open(action, preset = null) {
    if (!selected || busy || !onlineAdminReady) return;
    target = {...selected}; operation = action; snapshot = null;
    const ticket = ++version;
    field('title').textContent = {'black-diamond':'开通 / 续期黑钻',grow:'转职 / 觉醒', level:'设置等级', 'complete-quests':'一键完成主线任务', 'unlock-special-slots':'开启特殊装备槽', 'set-sp':'设置当前 SP', 'set-tp':'设置额外技能定制点'}[action];
    field('owner').textContent = `${target.name} · ${characterJob(target)} · Lv.${target.level}`;
    field('fields').replaceChildren(); field('summary').textContent = '';
    field('status').textContent = '读取角色状态…'; field('submit').disabled = true;
    dialog.showModal();
    try {
      const result = await api(`characters/${target.id}/progress`);
      if (ticket !== version || !dialog.open) return;
      snapshot = result;
      if (action === 'grow') {
        branchFields();
        field('summary').textContent = '更换转职或觉醒阶段将重置已学技能及技能栏，SP / 技能定制点 按新分支重新计算。等级、经验和装备保留。';
      } else if (action === 'set-sp' || action === 'set-tp') {
        const tp = action === 'set-tp';
        const maximum = tp ? result.maximumBonusTp : result.maximumRemainingSp;
        field('summary').textContent = tp
          ? `基础点数 ${result.totalTp - result.bonusTp}；当前额外 ${result.bonusTp}；当前第${result.activeSkillPage + 1}页剩余 ${result.remainingTp}。设置值替换原有额外加成，填0可清除。保留两页方案至少需要 ${result.minimumBonusTp} 额外点数。`
          : `当前启用第${result.activeSkillPage + 1}页，剩余SP ${result.remainingSp}。填写保存后的可用点数，已学技能保留；另一页共享总额度。为保留另一页配点，本页最低可设为 ${result.minimumRemainingSp}。`;
        field('fields').innerHTML = `<label class="progression-sp">${tp ? '额外技能定制点' : '当前可用SP（剩余点数）'}<input id="progression-sp" type="number" min="0" step="1" required></label>`;
        field('sp').max = String(maximum);
        field('sp').value = String(preset ?? (tp ? result.bonusTp : result.remainingSp));
      } else if (action === 'black-diamond') {
        field('fields').innerHTML = '<label class="progression-sp">增加天数<input id="progression-sp" type="number" min="1" max="3650" step="1" value="30" required></label>';
        const until = result.blackDiamondUntil ? new Date(result.blackDiamondUntil * 1000).toLocaleString('zh-CN') : '未开通';
        field('summary').textContent = `账号黑钻：${result.blackDiamondActive ? '生效中' : '未生效'}；到期时间：${until}。账号下全部角色共享期限，已开通则从原到期时间续期。重新进入角色后获得额外疲劳额度并可使用黑钻售货机。`;
      } else if (action === 'level') {
        field('fields').innerHTML = '<label class="progression-sp">目标等级<input id="progression-sp" type="number" min="1" step="1" required></label>';
        field('sp').max = String(result.maximumLevel);
        field('sp').value = String(Math.min(preset ?? result.maximumLevel, result.maximumLevel));
        field('summary').textContent = '等级及累计经验按当前115CN经验表设置；主线任务、转职觉醒、物品奖励保留原状。';
      } else if (action === 'complete-quests') {
        field('summary').textContent = `将完成 ${result.questCount} 个 Lv.${result.level} 及以下、符合本职业与前置条件的主线任务。跳过经验、金币和物品奖励。`;
        const details = document.createElement('details'), title = document.createElement('summary'), ids = document.createElement('p');
        title.textContent = '任务编号'; ids.className = 'progression-ids'; ids.textContent = result.questIds.join(', ') || '暂无待完成任务';
        details.append(title, ids); field('fields').append(details);
      } else {
        field('summary').textContent = '开启辅助装备、魔法石和耳环槽；保留已开启槽位及穿戴物品。';
        field('fields').textContent = (result.specialSlotFlags & 19) === 19 ? '三个槽位均已开启' : '待开启特殊装备槽';
      }
      const reason = blockedReason();
      field('status').textContent = reason || '重新进入角色后生效。';
      field('submit').disabled = !!reason;
    } catch(error) { if (ticket === version) field('status').textContent = error.message; }
  }
  root.querySelectorAll('[data-progress-action]').forEach(button => button.onclick = () => open(button.dataset.progressAction));
  window.GmProgression = { open };
  dialog.querySelector('form').onsubmit = async event => {
    event.preventDefault();
    if (!snapshot || sending || busy || field('submit').disabled || target.id !== selected?.id) return;
    const data = operation === 'grow' ? {value:Number(field('branch').value),slot:Number(field('awakening').value)} : ['set-sp','set-tp','level','black-diamond'].includes(operation) ? {value:Number(field('sp').value)} : {};
    if (operation === 'black-diamond' && (!Number.isInteger(data.value) || data.value < 1 || data.value > 3650)) return;
    if (operation === 'level' && (!Number.isInteger(data.value) || data.value < 1 || data.value > snapshot.maximumLevel)) return;
    if (['set-sp','set-tp'].includes(operation)) {
      const maximum = operation === 'set-tp' ? snapshot.maximumBonusTp : snapshot.maximumRemainingSp;
      if (!Number.isInteger(data.value) || data.value < 0 || data.value > maximum) {
        field('status').textContent = `请输入 0 至 ${maximum} 之间的整数。`;
        field('sp').reportValidity(); return;
      }
      const minimum = operation === 'set-tp' ? snapshot.minimumBonusTp : snapshot.minimumRemainingSp;
      if (data.value < minimum) {
        field('status').textContent = `保留另一页配点或现有定制至少需要 ${minimum} 点，请先在游戏中调整方案。`; return;
      }
    }
    const key = JSON.stringify([target.id, operation, data]);
    if (!requests.has(key)) requests.set(key, {...data,revision:snapshot.revision,requestId:crypto.randomUUID()});
    sending = true; busy = true; lock(); field('submit').disabled = true;
    dialog.querySelectorAll('button,select,input').forEach(control => control.disabled = true);
    try {
      const result = await api(`characters/${target.id}/${operation}`, requests.get(key));
      requests.delete(key); message(result.message); sending = false; dialog.close(); await refresh();
    } catch(error) { if(error.confirmed&&error.httpStatus<500&&error.httpStatus!==408)requests.delete(key);field('status').textContent = error.message; }
    finally {
      sending = false; busy = false; lock();
      dialog.querySelectorAll('button,select,input').forEach(control => control.disabled = false);
      field('submit').disabled = !!blockedReason();
    }
  };
  lock();
})();
