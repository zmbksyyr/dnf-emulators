// Session-only feedback: no player data is persisted in the browser.
(() => {
  const records = [];
  const names = {level:'调整等级',gold:'调整金币',cera:'调整点券','weapon-mail':'发送武器邮件',
    'equipment-mail':'发送装备邮件','stackable-mail':'发送物品邮件','black-diamond':'开通 / 续期黑钻',
    'avatar-mail':'发送时装邮件','weiyang-mail':'发送未央物品','send-multi':'批量发送物品','paradox-main-tickets':'增加迷宫中心次数',delete:'删除角色',mail:'管理邮件',inventory:'管理背包'};
  const bar = document.createElement('section'); bar.className = 'operation-context';
  bar.setAttribute('aria-label', '当前操作对象');
  bar.innerHTML = '<div><strong></strong><span role="status" aria-live="polite"></span></div><button type="button" class="secondary">最近操作</button>';
  document.querySelector('.tool-header').after(bar);
  const dialog = document.createElement('dialog'); dialog.className = 'operation-history';
  dialog.setAttribute('aria-labelledby', 'operation-history-title');
  dialog.innerHTML = '<form method="dialog"><h2 id="operation-history-title">最近操作</h2><button aria-label="关闭操作记录">关闭</button></form><p class="hint">仅显示本次窗口中的操作。结果未确认时，先刷新核对，再重试相同操作。</p><ol></ol>';
  document.body.append(dialog);
  bar.querySelector('button').onclick = () => dialog.showModal();
  const pending = () => records.filter(r => r.state === 'pending').length;
  function renderContext() {
    const context = window.DNF110GMContext, character = context?.getCharacter(), status = context?.getStatus();
    bar.querySelector('strong').textContent = character ? character.name + ' · 账号 ' + character.accountId : '请先选择角色';
    const text = pending() ? '操作正在提交，请等待结果' : !status?.connected ? '等待连接本地服务' :
      !character ? '连接就绪，选择角色后开始操作' : status.busy ? '正在更新角色数据' :
      !status.adminReady ? '部分操作暂不可用，请稍后重试' : '已就绪 · 所有操作均针对当前角色';
    const label = bar.querySelector('span');
    if (label.textContent !== text) label.textContent = text;
    bar.dataset.state = pending() || status?.busy ? 'pending' : status?.connected ? 'ready' : 'offline';
    bar.querySelector('button').textContent = records.length ? '最近操作（' + records.length + '）' : '最近操作';
  }
  function renderHistory() {
    const list = dialog.querySelector('ol'); list.replaceChildren();
    if (!records.length) { const empty = document.createElement('li'); empty.textContent = '暂时没有操作记录。'; list.append(empty); }
    for (const record of [...records].reverse()) {
      const row = document.createElement('li'); row.dataset.state = record.state;
      const heading = document.createElement('strong'); heading.textContent = record.target + ' · ' + record.title;
      const detail = document.createElement('p'); detail.textContent = record.message;
      const time = document.createElement('small');
      time.textContent = record.time.toLocaleTimeString('zh-CN', {hour12:false}) + ' · ' +
        ({pending:'处理中',success:'已完成',error:'未完成',unknown:'结果未确认'}[record.state]);
      row.append(heading, detail, time); list.append(row);
    }
    renderContext();
  }
  window.GmOperationActivity = {
    pending,
    begin(path) {
      const parts = path.split('/'), id = parts[0] === 'characters' ? parts[1] : null;
      const target = window.DNF110GMContext?.getCharacters().find(c => String(c.id) === id);
      const record = {id:crypto.randomUUID(),time:new Date(),state:'pending',path,
        target:target ? target.name + '（账号 ' + target.accountId + '）' : '角色工具',
        title:names[parts[2]] || '提交操作',message:'正在等待服务端确认…'};
      records.push(record); renderHistory(); return record.id;
    },
    finish(id, state, message) {
      const record = records.find(r => r.id === id); if (!record) return;
      Object.assign(record, {state,message});
      document.dispatchEvent(new CustomEvent('dnf110:operation-finished', {detail:{path:record.path,state,message}}));
      while (records.length > 30) { const index = records.findIndex(r => r.state !== 'pending'); if (index < 0) break; records.splice(index,1); }
      renderHistory();
    }
  };
  for (const event of ['dnf110:character-selected','dnf110:characters-updated','dnf110:state-changed'])
    document.addEventListener(event, renderContext);
  renderHistory();
})();
