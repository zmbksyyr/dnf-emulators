(() => {
  const SHELL_BUILD = false;  // 开放称号簿一键填满按钮
  const root = document.createElement('section');
  root.className = 'gm-progression';
  root.innerHTML = `<h3>角色进阶</h3><div class="progression-actions">
    <button class="write" type="button" data-progress-action="grow">转职 / 觉醒</button>
    <button class="write" type="button" data-progress-action="complete-quests">一键完成主线任务</button>
    <button class="write" type="button" data-progress-action="unlock-special-slots">开启特殊装备槽</button>
    <button class="write" type="button" data-progress-action="set-sp">设置当前 SP</button>
    <button class="write" type="button" data-progress-action="set-tp">设置额外技能定制点</button>
    <button class="write" type="button" data-progress-action="add-sp">增减 SP</button>
    <button class="write" type="button" data-progress-action="add-tp">增减技能定制点</button>
    <button class="write" type="button" data-progress-action="repair-tutorial" hidden>修复序章</button>
    <button class="write" type="button" data-progress-action="expert-job">更改副职业</button>
    <button class="write" type="button" data-progress-action="black-diamond">开通 / 续期黑钻</button>
    ${SHELL_BUILD ? '' : '<button class="write" type="button" id="progression-fill-titles">称号簿一键填满</button>'}
    <button class="write" type="button" id="progression-duplicate">复制角色</button>
    <button class="write" type="button" id="progression-rename">修改角色名</button>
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
  // 复制角色弹窗
  const dupDialog = document.createElement('dialog');
  dupDialog.className = 'progression-dialog';
  dupDialog.innerHTML = `<form id="dup-form"><div class="progression-heading"><h3>复制角色</h3>
    <button type="button" data-dup-close aria-label="关闭">×</button></div>
    <p id="dup-owner"></p>
    <label class="progression-sp">新角色名<input id="dup-name" type="text" maxlength="6" required placeholder="最多 6 个汉字或字符"></label>
    <p id="dup-summary">将复制当前角色的全部数据（等级、背包、时装、邮件、任务、钱包、技能等），生成一个全新角色，原角色不受影响。</p>
    <p id="dup-status" role="status"></p>
    <div class="progression-footer"><button type="button" data-dup-close class="secondary">取消</button>
    <button type="submit" id="dup-submit" disabled>确认复制</button></div></form>`;
  document.body.append(dupDialog);
  const df = id => dupDialog.querySelector(`#dup-${id}`);
  let dupSending = false;
  dupDialog.querySelectorAll('[data-dup-close]').forEach(button => button.onclick = () => { if (!dupSending) dupDialog.close(); });
  dupDialog.addEventListener('cancel', event => { if (dupSending) event.preventDefault(); });
  df('name').addEventListener('input', () => { df('submit').disabled = !df('name').value.trim(); });
  df('name').addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); if (!df('submit').disabled) df('form').requestSubmit(); } });
  df('form').addEventListener('submit', async event => {
    event.preventDefault();
    if (dupSending) return;
    const name = df('name').value.trim();
    if (!name) return;
    dupSending = true; df('submit').disabled = true;
    df('status').textContent = '正在复制…';
    try {
      const res = await fetch(`/api/characters/${target.id}/duplicate`, {
        method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify({name}),
      });
      const data = await res.json();
      const ok = res.ok && data.message && !data.message.startsWith('✗');
      df('status').textContent = data.message || JSON.stringify(data);
      if (ok) {
        df('name').value = '';
        document.dispatchEvent(new Event('dnf110:characters-updated'));
        setTimeout(() => dupDialog.close(), 2200);
      }
    } catch (err) {
      df('status').textContent = '✗ 复制失败: ' + err;
    } finally {
      dupSending = false;
    }
  });
  document.getElementById('progression-duplicate').onclick = () => {
    if (!selected || busy || !onlineAdminReady) return;
    target = {...selected};
    df('owner').textContent = `${target.name} · ${characterJob(target)} · Lv.${target.level}`;
    df('name').value = ''; df('status').textContent = ''; df('submit').disabled = true;
    dupDialog.showModal();
    df('name').focus();
  };
  // 修改角色名弹窗
  const rnDialog = document.createElement('dialog');
  rnDialog.className = 'progression-dialog';
  rnDialog.innerHTML = `<form id="rn-form"><div class="progression-heading"><h3>修改角色名</h3>
    <button type="button" data-rn-close aria-label="关闭">×</button></div>
    <p id="rn-owner"></p>
    <label class="progression-sp">新角色名<input id="rn-name" type="text" maxlength="6" required placeholder="最多 6 个汉字或字符"></label>
    <label class="progression-check"><input id="rn-force" type="checkbox"> 角色已退出到选择角色界面，强制修改（跳过在线检测）</label>
    <p id="rn-summary">将直接修改服务端角色库中的角色名，旧名进入 7 天释放冷却；角色必须已退出到选择角色界面（在线时拒绝，若界面误报在线可勾选强制）。</p>
    <p id="rn-status" role="status"></p>
    <div class="progression-footer"><button type="button" data-rn-close class="secondary">取消</button>
    <button type="submit" id="rn-submit" disabled>确认修改</button></div></form>`;
  document.body.append(rnDialog);
  const rnf = id => rnDialog.querySelector(`#rn-${id}`);
  let rnSending = false;
  rnDialog.querySelectorAll('[data-rn-close]').forEach(button => button.onclick = () => { if (!rnSending) rnDialog.close(); });
  rnDialog.addEventListener('cancel', event => { if (rnSending) event.preventDefault(); });
  rnf('name').addEventListener('input', () => { rnf('submit').disabled = !rnf('name').value.trim(); });
  rnf('name').addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); if (!rnf('submit').disabled) rnf('form').requestSubmit(); } });
  rnf('form').addEventListener('submit', async event => {
    event.preventDefault();
    if (rnSending) return;
    const name = rnf('name').value.trim();
    if (!name) return;
    rnSending = true; rnf('submit').disabled = true;
    rnf('status').textContent = '正在修改…';
    try {
      const res = await fetch(`/api/characters/${target.id}/rename`, {
        method: 'POST', headers: {'Content-Type': 'application/json'}, body: JSON.stringify({name, force: rnf('force').checked}),
      });
      const data = await res.json();
      const ok = res.ok && data.message && !data.message.startsWith('✗');
      rnf('status').textContent = data.message || JSON.stringify(data);
      if (ok) {
        document.dispatchEvent(new Event('dnf110:characters-updated'));
        setTimeout(() => { rnDialog.close(); refresh(); }, 1800);
      }
    } catch (err) {
      rnf('status').textContent = '✗ 修改角色名失败: ' + err;
    } finally {
      rnSending = false;
    }
  });
  document.getElementById('progression-rename').onclick = () => {
    if (!selected || busy || !onlineAdminReady) return;
    target = {...selected};
    rnf('owner').textContent = `${target.name} · ${characterJob(target)} · Lv.${target.level}`;
    rnf('name').value = ''; rnf('status').textContent = ''; rnf('submit').disabled = true;
    rnf('force').checked = false;
    rnDialog.showModal();
    rnf('name').focus();
  };
  const field = id => dialog.querySelector(`#progression-${id}`);
  const requests = new Map();
  let target = null, operation = '', snapshot = null, version = 0, sending = false;
  const close = () => { if (!sending) { version++; dialog.close(); } };
  dialog.querySelectorAll('[data-close]').forEach(button => button.onclick = close);
  dialog.addEventListener('cancel', event => { if (sending) event.preventDefault(); else version++; });
  document.addEventListener('dnf110:character-selected', () => {
    root.querySelector('[data-progress-action="repair-tutorial"]').hidden = !selected?.needsTutorialRepair;
    if (target && target.id !== selected?.id) close();
  });
  function blockedReason() {
    if (!snapshot) return '读取角色状态…';
    if (snapshot.requiresReselect) return '请先返回选择角色页面，再重新打开此窗口。';
    if (operation === 'repair-tutorial' && (!target.needsTutorialRepair || snapshot.level <= 2)) return '当前角色无需修复序章。';
    if (operation === 'set-tp' && !snapshot.customizationUnlocked) return '需要先完成三次觉醒，才能设置额外技能定制点。';
    if (operation === 'set-sp' && !snapshot.absoluteSpAvailable || operation === 'set-tp' && !snapshot.absoluteTpAvailable)
      return '当前服务端未加载技能点数据，暂时无法设置。';
    if (operation === 'add-tp' && field('sp-mode')?.value === 'sub') {
      if (!(Number(snapshot.bonusTp || 0) > 0)) return '技能定制点额外部分为 0，无法减少。';
    } else if (operation === 'add-tp') {
      if (!snapshot.customizationUnlocked) return '需要先完成三次觉醒，才能修改技能定制点。';
      if (!(snapshot.maxAdditionalTp > 0)) return '技能定制点已达到可保存的上限。';
    }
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
    field('title').textContent = {'black-diamond':'开通 / 续期黑钻',grow:'转职 / 觉醒', level:'设置等级', 'complete-quests':'一键完成主线任务', 'unlock-special-slots':'开启特殊装备槽', 'add-sp':'增减 SP', 'add-tp':'增减技能定制点', 'expert-job':'更改副职业',
      'set-sp':'设置当前 SP', 'set-tp':'设置额外技能定制点', 'repair-tutorial':'修复序章'}[action];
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
        const minimum = tp ? result.minimumBonusTp : result.minimumRemainingSp;
        const maximum = tp ? result.maximumBonusTp : result.maximumRemainingSp;
        field('summary').textContent = tp
          ? `当前额外 ${result.bonusTp} 点，第 1 页剩余 ${result.remainingTp} 点。填写新的额外点数，保留两页方案可设 ${minimum} 至 ${maximum} 点。`
          : `第 1 页剩余 SP ${result.remainingSp}。填写保存后的可用点数，已学技能保留。两页共享总额度，可设 ${minimum} 至 ${maximum} 点。`;
        field('fields').innerHTML = `<label class="progression-sp">${tp ? '额外技能定制点' : '当前可用 SP'}<input id="progression-sp" type="number" step="1" required></label>`;
        field('sp').min = String(minimum);
        field('sp').max = String(maximum);
        field('sp').value = String(preset ?? (tp ? result.bonusTp : result.remainingSp));
      } else if (action === 'repair-tutorial') {
        field('summary').textContent = '角色已超过 2 级但序章仍未完成。若改级后无法进城，确认后仅将序章标记为已完成。不会改动等级、经验、任务或装备槽。';
      } else if (action === 'add-sp') {
        const total = Number(result.totalSp || 0);
        const bonus = Number(result.bonusSp || 0);
        const base = Math.max(0, total - bonus);
        const rem = result.remainingSp !== undefined ? Number(result.remainingSp) : total;
        field('summary').textContent = `当前总 SP：${total}（基础 ${base} + 额外 ${bonus}，当前剩余 ${rem}）。增加：在额外 SP 基础上 +输入值；减少：额外 SP -输入值。`;
        field('fields').innerHTML = `<div class="progression-selects"><label>方式<select id="progression-sp-mode">
          <option value="add">增加</option><option value="sub">减少</option>
        </select></label></div><label class="progression-sp">点数<input id="progression-sp" type="number" min="0" step="1" required></label>`;
        const modeSel = field('sp-mode'), spIn = field('sp');
        const refreshSP = () => {
          const mode = modeSel.value;
          if (mode === 'add') { spIn.min = 1; spIn.max = Math.max(result.maxAdditionalSp || 0, 1); spIn.placeholder = `本次最多可增加 ${result.maxAdditionalSp || 0}`; }
          else { spIn.min = 1; spIn.max = Math.max(result.bonusSp || 0, 1); spIn.placeholder = `最多可减少 ${result.bonusSp || 0}`; }
          if (Number(spIn.value) > spIn.max) spIn.value = String(spIn.max);
          if (!spIn.value) spIn.value = '';
        };
        modeSel.addEventListener('change', refreshSP);
        refreshSP();
      } else if (action === 'add-tp') {
        const label = '技能定制点';
        field('summary').textContent = `剩余 ${label}：${result.remainingTp} / ${result.totalTp}；累计额外 ${label}：${result.bonusTp}。增加：在额外 ${label} 基础上 +输入值；减少：额外 ${label} -输入值。`;
        field('fields').innerHTML = `<div class="progression-selects"><label>方式<select id="progression-sp-mode">
          <option value="add">增加</option><option value="sub">减少</option>
        </select></label></div><label class="progression-sp">点数<input id="progression-sp" type="number" min="0" step="1" required></label>`;
        const modeSel = field('sp-mode'), tpIn = field('sp');
        const refreshTP = () => {
          const mode = modeSel.value;
          if (mode === 'add') { tpIn.min = 1; tpIn.max = Math.max(result.maxAdditionalTp || 0, 1); tpIn.placeholder = `本次最多可增加 ${result.maxAdditionalTp || 0}`; }
          else { tpIn.min = 1; tpIn.max = Math.max(result.bonusTp || 0, 1); tpIn.placeholder = `最多可减少 ${result.bonusTp || 0}`; }
          if (Number(tpIn.value) > tpIn.max) tpIn.value = String(tpIn.max);
          if (!tpIn.value) tpIn.value = '';
          const reason = blockedReason();
          field('status').textContent = reason || '重新进入角色后生效。';
          field('submit').disabled = !!reason;
        };
        modeSel.addEventListener('change', refreshTP);
        refreshTP();
      } else if (action === 'expert-job') {
        let jv;
        try {
          jv = await api(`characters/${target.id}/expert-job`);
        } catch (error) {
          if (ticket === version) { field('status').textContent = error.message; field('submit').disabled = true; }
          return;
        }
        if (!jv || !jv.ok) {
          if (ticket === version) { field('status').textContent = (jv && jv.message) || '读取副职业失败。'; field('submit').disabled = true; }
          return;
        }
        const jobs = jv.jobs || {};
        const current = jv.jobName || '未选择';
        const currentGrade = jv.grade ? `（Lv.${jv.grade}）` : '';
        field('summary').textContent = `当前副职业：${current}${currentGrade}。选择新副职业后将自动满级（${jv.maxGrade} 级），执行前自动备份数据库。`;
        field('fields').innerHTML = `<div class="progression-selects"><label>更换为<select id="progression-sp-mode"></select></label></div>`;
        const jobSel = field('sp-mode');
        for (const [id, nm] of Object.entries(jobs)) {
          jobSel.add(new Option(`${nm}（${id}）`, id));
        }
        if (jv.job && jobs[jv.job]) jobSel.value = String(jv.job);
      } else if (action === 'black-diamond') {
        field('fields').innerHTML = '<label class="progression-sp">增加天数<input id="progression-sp" type="number" min="1" max="3650" step="1" value="30" required></label>';
        const until = result.blackDiamondUntil ? new Date(result.blackDiamondUntil * 1000).toLocaleString('zh-CN') : '未开通';
        field('summary').textContent = `账号黑钻：${result.blackDiamondActive ? '生效中' : '未生效'}；到期时间：${until}。账号下全部角色共享期限，已开通则从原到期时间续期。重新进入角色后获得额外疲劳额度并可使用黑钻售货机。`;
      } else if (action === 'level') {
        field('fields').innerHTML = '<label class="progression-sp">目标等级<input id="progression-sp" type="number" min="1" step="1" required></label>';
        field('sp').max = String(result.maximumLevel);
        field('sp').value = String(Math.min(preset ?? result.maximumLevel, result.maximumLevel));
        field('summary').textContent = '等级及累计经验按当前DOF 115 台改经验表设置；主线任务、转职觉醒、物品奖励保留原状。';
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
  // ★ 称号簿一键填满：全部 grade=title 任务以 remaining=0 写入称号成就表（角色需离线）
  const fillTitlesBtn = document.getElementById('progression-fill-titles');
  if (fillTitlesBtn) fillTitlesBtn.onclick = async () => {
    if (!selected || busy || !onlineAdminReady) return;
    const who = `${selected.name} · ${characterJob(selected)} · Lv.${selected.level}`;
    try {
      const st = await api(`characters/${selected.id}/online-state`);
      if (st && st.online) { message(`「${selected.name}」当前在线，称号簿填满需要直写角色数据。请先将角色退出到选择角色界面再执行。`, 'error'); return; }
    } catch (e) { /* 后端提交时仍有在线校验兜底 */ }
    if (!confirm(`将对「${who}」一键填满称号簿：全部称号任务（353 个）标记为已完成，游戏内称号簿全亮。\n\n执行前自动备份数据库；角色必须已退出到选择角色界面。确认执行？`)) return;
    busy = true; lock();
    try {
      const result = await api(`characters/${selected.id}/titles/fill`, {});
      message(result.message || '称号簿已填满。');
    } catch (error) {
      message(error.message || '称号簿填满失败。', 'error');
    } finally {
      busy = false; lock();
    }
  };
  window.GmProgression = { open };
  dialog.querySelector('form').onsubmit = async event => {
    event.preventDefault();
    if (!snapshot || sending || busy || field('submit').disabled || target.id !== selected?.id) return;
    const data = operation === 'grow' ? {value:Number(field('branch').value),slot:Number(field('awakening').value)} : operation === 'add-sp' ? {value:Number(field('sp').value), mode:field('sp-mode').value, baseSp:Number(snapshot.totalSp || 0)} : operation === 'add-tp' ? {value:Number(field('sp').value), mode:field('sp-mode').value, baseTp:Number(snapshot.totalTp || 0)} : operation === 'expert-job' ? {job:Number(field('sp-mode').value)} : ['set-sp','set-tp','level','black-diamond'].includes(operation) ? {value:Number(field('sp').value)} : {};
    if (operation === 'set-sp' || operation === 'set-tp') {
      const input = field('sp');
      if (!Number.isInteger(data.value) || !input.checkValidity()) {
        field('status').textContent = `请输入 ${input.min} 至 ${input.max} 之间的整数。`;
        input.reportValidity(); return;
      }
    }
    if (operation === 'black-diamond' && (!Number.isInteger(data.value) || data.value < 1 || data.value > 3650)) return;
    if (operation === 'level' && (!Number.isInteger(data.value) || data.value < 1 || data.value > snapshot.maximumLevel)) return;
    if (operation === 'add-tp') {
      const mode = field('sp-mode').value, bonus = Number(snapshot.bonusTp || 0);
      const ok = Number.isInteger(data.value) &&
        ((mode === 'add' && data.value >= 1 && data.value <= Math.max(snapshot.maxAdditionalTp || 0, 1)) ||
         (mode === 'sub' && data.value >= 1 && data.value <= bonus));
      if (!ok) {
        field('status').textContent = mode === 'add' ? `请输入 1 至 ${Math.max(snapshot.maxAdditionalTp || 0, 1)} 之间的整数。`
          : `额外技能定制点为 ${bonus}，最多可减少 ${bonus}。`;
        field('sp').reportValidity(); return;
      }
    }
    if (operation === 'add-sp') {
      const mode = data.mode, bonus = Number(snapshot.bonusSp || 0);
      const ok = Number.isInteger(data.value) &&
        ((mode === 'add' && data.value >= 1 && data.value <= Math.max(snapshot.maxAdditionalSp || 0, 1)) ||
         (mode === 'sub' && data.value >= 1 && data.value <= bonus));
      if (!ok) {
        field('status').textContent = mode === 'add' ? `请输入 1 至 ${Math.max(snapshot.maxAdditionalSp || 0, 1)} 之间的整数。`
          : `额外 SP 为 ${bonus}，最多可减少 ${bonus}（低于基础 SP 的部分无法设置）。`;
        field('sp').reportValidity(); return;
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
