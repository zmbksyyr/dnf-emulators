// Tab 7 (Quests) & Tab 8 (Mail)
window.GM_QUESTS_MAIL = (function () {
  const { state, byId, uuid, toast, req, makeIcon, clearEl, needChar, refreshRevision } = window.GM;

  async function loadQuests() {
    if (!state.selectedAccountId || !state.selectedCharacterId) return;
    const tbody = byId('quests-tbody');
    clearEl(tbody);
    try {
      const data = await req('GET', '/gm/tool/characters/' + state.selectedCharacterId + '/quests?accountId=' + state.selectedAccountId);
      const rawList = (data && (data.active || data.quests || [])) || [];
      const list = rawList.filter(function (q) {
        return !q.status || q.status === 'active' || q.status === 'ready' || q.status === 'in_progress';
      }).slice(0, 120);
      if (!list.length) {
        const tr = document.createElement('tr');
        const td = document.createElement('td');
        td.colSpan = 4; td.className = 'card-desc';
        td.textContent = '当前角色没有进行中的任务。可输入任务 ID 接受，或点击右上角「一键清当前等级主线」。';
        tr.appendChild(td);
        tbody.appendChild(tr);
        return;
      }
      list.forEach(function (q) {
        const qid = q.id !== undefined ? q.id : q.questId;
        const tr = document.createElement('tr');
        const c1 = document.createElement('td'); c1.textContent = String(qid);
        const c2 = document.createElement('td'); c2.textContent = q.name || ('任务 #' + qid);
        const remVal = q.trigger !== undefined && q.trigger !== null ? q.trigger : (q.remaining !== undefined && q.remaining !== null ? q.remaining : 0);
        const c3 = document.createElement('td'); c3.textContent = q.status === 'ready' ? '可交付（剩余 0）' : ('剩余目标：' + remVal);
        const c4 = document.createElement('td');
        const ops = document.createElement('div'); ops.className = 'inline-controls';

        const btnReady = document.createElement('button');
        btnReady.type = 'button'; btnReady.className = 'btn btn-xs btn-primary'; btnReady.textContent = '标为可交';
        btnReady.addEventListener('click', function () { editQuest('ready', [qid]); });

        const btnComp = document.createElement('button');
        btnComp.type = 'button'; btnComp.className = 'btn btn-xs btn-gold'; btnComp.textContent = '直接完成';
        btnComp.addEventListener('click', function () { editQuest('complete', [qid]); });

        const btnDrop = document.createElement('button');
        btnDrop.type = 'button'; btnDrop.className = 'btn btn-xs btn-danger'; btnDrop.textContent = '放弃';
        btnDrop.addEventListener('click', function () { editQuest('give-up', [qid]); });

        ops.append(btnReady, btnComp, btnDrop);
        c4.appendChild(ops);
        tr.append(c1, c2, c3, c4);
        tbody.appendChild(tr);
      });
    } catch (e) {
      toast('读取任务失败：' + e.message, 'err');
    }
  }

  async function editQuest(action, ids) {
    if (!needChar()) return;
    try {
      const rev = await refreshRevision();
      const res = await req('POST', '/gm/tool/characters/' + state.selectedCharacterId + '/quests', {
        accountId: state.selectedAccountId,
        requestId: uuid(),
        revision: rev,
        action: action,
        questIds: ids
      });
      toast((res && res.message) || '任务状态已更新。', 'ok');
      await loadQuests();
      await window.GM_APP.refreshSelected();
    } catch (e) { toast(e.message, 'err'); }
  }

  async function loadMail() {
    if (!state.selectedAccountId || !state.selectedCharacterId) return;
    const tbody = byId('mail-tbody');
    clearEl(tbody);
    try {
      const list = await req('GET', '/gm/mail?accountId=' + state.selectedAccountId + '&characterId=' + state.selectedCharacterId);
      if (!list || !list.length) {
        const tr = document.createElement('tr');
        const td = document.createElement('td');
        td.colSpan = 8; td.className = 'card-desc';
        td.textContent = '当前角色邮箱为空。';
        tr.appendChild(td);
        tbody.appendChild(tr);
        return;
      }
      list.forEach(function (m) {
        const tr = document.createElement('tr');
        const c1 = document.createElement('td'); c1.textContent = String(m.id);
        const c2 = document.createElement('td'); c2.appendChild(makeIcon(m.item));
        const c3 = document.createElement('td'); c3.textContent = (m.name || ('#' + m.item)) + ' (#' + m.item + ')';
        const c4 = document.createElement('td'); c4.textContent = '×' + m.quantity;
        const c5 = document.createElement('td'); c5.textContent = m.sender || 'GM';
        const c6 = document.createElement('td');
        const stText = m.status === 0 ? '待领取' : (m.status === 1 ? '已领取' : '已撤回');
        c6.innerHTML = '<span class="chip ' + (m.status === 0 ? 'chip-gold' : (m.status === 1 ? 'chip-green' : 'chip-red')) + '">' + stText + '</span>';
        const c7 = document.createElement('td'); c7.textContent = (m.createdAt || '').replace('T', ' ').slice(0, 19);
        const c8 = document.createElement('td');
        if (m.status === 0) {
          const btn = document.createElement('button');
          btn.type = 'button'; btn.className = 'btn btn-xs btn-danger'; btn.textContent = '撤回';
          btn.addEventListener('click', async function () {
            try {
              await req('POST', '/gm/mail/cancel', {
                accountId: state.selectedAccountId,
                characterId: state.selectedCharacterId,
                mailId: m.id
              });
              toast('已撤回邮件 #' + m.id, 'ok');
              await loadMail();
            } catch (e) { toast(e.message, 'err'); }
          });
          c8.appendChild(btn);
        } else {
          c8.textContent = '—';
        }
        tr.append(c1, c2, c3, c4, c5, c6, c7, c8);
        tbody.appendChild(tr);
      });
    } catch (e) {
      toast('读取邮件失败：' + e.message, 'err');
    }
  }

  function bind() {
    byId('btn-q-accept').addEventListener('click', async function () {
      if (!needChar()) return;
      const qid = Number(byId('q-input-id').value);
      if (!qid) { toast('请输入有效任务 ID。', 'warn'); return; }
      try {
        const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/quests/' + qid + '/accept', {
          accountId: state.selectedAccountId
        });
        toast((res && res.notice) || ('已接受任务 #' + qid), 'ok');
        await loadQuests();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-q-complete').addEventListener('click', async function () {
      if (!needChar()) return;
      const qid = Number(byId('q-input-id').value);
      if (!qid) { toast('请输入有效任务 ID。', 'warn'); return; }
      try {
        const rev = await refreshRevision();
        const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/complete-quest', {
          accountId: state.selectedAccountId,
          requestId: uuid(),
          revision: rev,
          value: qid
        });
        toast((res && res.notice) || ('已完成任务 #' + qid), 'ok');
        await loadQuests();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-q-clear-main').addEventListener('click', async function () {
      if (!needChar()) return;
      if (!window.confirm('确认一键清理当前角色等级段的所有历史主线任务吗？（请先退回选角界面）')) return;
      try {
        const rev = await refreshRevision();
        const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/complete-main-quests', {
          accountId: state.selectedAccountId,
          requestId: uuid(),
          revision: rev
        });
        toast((res && res.notice) || '已清理历史主线任务！', 'ok');
        await loadQuests();
        await window.GM_APP.refreshSelected();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-mail-refresh').addEventListener('click', loadMail);
    byId('btn-mail-cancel-all').addEventListener('click', async function () {
      if (!needChar()) return;
      if (!window.confirm('确认一键撤回该角色所有未领取邮件吗？')) return;
      try {
        const res = await req('POST', '/gm/mail/cancel-batch', {
          accountId: state.selectedAccountId,
          characterId: state.selectedCharacterId,
          allPending: true
        });
        toast((res && res.notice) || '已撤回全部待领邮件。', 'ok');
        await loadMail();
      } catch (e) { toast(e.message, 'err'); }
    });
  }

  return { bind, loadQuests, loadMail };
})();
