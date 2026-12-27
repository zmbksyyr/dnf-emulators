// Tab 1: Overview, Character Attributes, V1.8 Enhanced Graduation & Danger Zone
window.GM_OVERVIEW = (function () {
  const { state, byId, uuid, toast, req, fmtNum, AWAKEN_NAMES, clearEl, needChar, refreshRevision } = window.GM;

  const MODE_DESCRIPTIONS = {
    all: '一键起号 + 全套毕业礼盒：\n• Lv115 + 服务端三次觉醒 + 解锁左/右/耳环三槽 + 自动清历史主线\n• 金币补至 3 亿 + 点券 +50 万 + 账号共享晶块/灵魂拉满\n• 个人金库 240 格 + 账号金库 240 格 + 365 天黑钻\n• 邮箱发放：毕业神器/克隆装扮礼盒 + 宠物/宝珠 + 光环 + 史诗辟邪玉 + 毕业称号 + 事件视界',
    'quick-start': '一键满级起号（不发时装礼盒）：\n• 修复序章状态 + 升至 Lv115 + 服务端三次觉醒 + 解锁三槽 + 清主线\n• 金币 3 亿 + 点券 +50 万 + 共享晶块/灵魂拉满 + 双金库扩容 240 格',
    resources: '资源大礼包：金币覆写 3 亿 + 账号充值 50 万点券 + 全色小晶块与灵魂拉满。',
    expand: '金库扩容：个人金库扩容至 240 格 + 账号金库扩容至 240 格。',
    contracts: '特权契约：为当前账号开通 365 天黑钻特权。',
    repair: '一键存档修复：自动补齐 tutorial_completed=1（解决赛丽亚房间出不了门）、解锁三槽、确保角色状态正常。'
  };

  function updateGradPreview() {
    const mode = byId('grad-mode').value;
    const role = byId('grad-role').value;
    const box = byId('grad-preview');
    if (MODE_DESCRIPTIONS[mode]) {
      box.textContent = MODE_DESCRIPTIONS[mode];
      return;
    }
    const kits = state.presets && state.presets.kits;
    if (!kits || !kits[mode]) {
      box.textContent = '选择模式后点击「立即执行」。';
      return;
    }
    const items = kits[mode].filter(function (x) { return x.role === 'both' || x.role === role; });
    const lines = items.map(function (x) {
      return (x.available ? '✓ ' : '✕ [当前PVF未收录] ') + x.pvfName + ' ×' + x.count + ' (#' + x.id + ')';
    });
    box.textContent = '将通过游戏邮件发放（支持角色在线直接领取）：\n' + lines.join('\n');
  }

  async function loadOverview() {
    if (!state.selectedAccountId || !state.selectedCharacterId) return;
    const accId = state.selectedAccountId;
    const charId = state.selectedCharacterId;

    const prog = await req('GET', '/gm/characters/' + charId + '/progression?accountId=' + accId);
    state.progression = prog;
    if (prog && prog.revision) state.revision = prog.revision;

    const ch = state.selectedChar || {};
    const pChar = prog.character || {};
    const curLv = pChar.level || ch.level || 1;
    const curGrowth = pChar.growth !== undefined ? pChar.growth : (ch.growth || 0);
    const curAwaken = pChar.awakening !== undefined ? pChar.awakening : 0;
    const curExp = pChar.experience !== undefined ? pChar.experience : (ch.experience || 0);

    byId('ov-level').value = curLv;
    byId('ov-gold').value = ch.gold !== undefined ? ch.gold : 0;

    // Populate growth options from PVF progression
    const growthSel = byId('ov-growth');
    clearEl(growthSel);
    const growths = (prog.growths && prog.growths.length)
      ? prog.growths
      : [{ value: curGrowth, name: '转职 #' + curGrowth }];
    growths.forEach(function (g) {
      const val = g.value !== undefined ? g.value : g.growth;
      const opt = document.createElement('option');
      opt.value = String(val);
      opt.textContent = (g.name || ('转职 ' + val)) + ' (' + val + ')';
      if (Number(val) === Number(curGrowth)) opt.selected = true;
      growthSel.appendChild(opt);
    });
    byId('ov-awakening').value = String(curAwaken);

    // Update banner badges
    byId('banner-awaken').textContent = AWAKEN_NAMES[curAwaken] || ('觉醒 ' + curAwaken);

    // Render KV snapshot
    const kv = byId('ov-kv');
    clearEl(kv);
    const rows = [
      ['角色 ID', charId],
      ['账号 ID', accId],
      ['职业 ID / 转职', (pChar.job !== undefined ? pChar.job : ch.job) + ' / ' + curGrowth],
      ['当前等级', 'Lv.' + curLv],
      ['累计经验', fmtNum(curExp)],
      ['觉醒阶段', AWAKEN_NAMES[curAwaken] || String(curAwaken)],
      ['基础 / 额外 SP', fmtNum(prog.baseSp || 0) + ' / +' + fmtNum(prog.spBonus || 0)],
      ['额外定制点', fmtNum(prog.customizationBonus || 0)],
      ['序章状态', (pChar.tutorialCompleted || ch.tutorialCompleted) ? '已完成' : '未完成（可点一键修复）'],
      ['进行中 / 已完成任务', (ch.activeQuests || 0) + ' / ' + (ch.finishedQuests || 0)],
      ['背包物品数', ch.items || 0],
      ['待领邮件', ch.pendingMail || 0]
    ];
    rows.forEach(function (pair) {
      const cell = document.createElement('div');
      cell.className = 'kv-cell';
      const k = document.createElement('div'); k.className = 'kv-k'; k.textContent = pair[0];
      const v = document.createElement('div'); v.className = 'kv-v'; v.textContent = String(pair[1]);
      cell.append(k, v);
      kv.appendChild(cell);
    });

    updateGradPreview();
  }

  async function runGraduate() {
    if (!needChar()) return;
    const mode = byId('grad-mode').value;
    const role = byId('grad-role').value;
    const label = byId('grad-mode').options[byId('grad-mode').selectedIndex].textContent;
    if (!window.confirm('确认对角色「' + state.selectedChar.name + '」执行：\n' + label + '？')) return;

    const btn = byId('btn-grad-run');
    const logBox = byId('grad-log');
    btn.disabled = true;
    logBox.classList.remove('hidden');
    logBox.textContent = '正在执行中，请稍候…';
    try {
      const res = await req('POST', '/gm/local/graduate', {
        accountId: state.selectedAccountId,
        characterId: state.selectedCharacterId,
        mode: mode,
        role: role
      });
      const lines = ['✓ ' + (res.notice || '执行完成')];
      if (res.actions && res.actions.length) {
        lines.push('\n【角色与账号变更】');
        res.actions.forEach(function (a) { lines.push('  • ' + a); });
      }
      if (res.sentItems && res.sentItems.length) {
        lines.push('\n【已发邮箱礼盒】');
        res.sentItems.forEach(function (it) { lines.push('  ✉ ' + it.name + ' ×' + it.count + ' (#' + it.id + ')'); });
      }
      if (res.skipped && res.skipped.length) {
        lines.push('\n【跳过/提示】');
        res.skipped.forEach(function (s) { lines.push('  ⚠ ' + s); });
      }
      logBox.textContent = lines.join('\n');
      toast('一键毕业/发放执行成功！', 'ok');
      await window.GM_APP.refreshSelected();
    } catch (e) {
      logBox.textContent = '✕ 执行失败：' + e.message;
      toast(e.message, 'err');
    } finally {
      btn.disabled = false;
    }
  }

  async function callProgAction(action, extra) {
    if (!needChar()) return;
    try {
      const rev = await refreshRevision();
      const payload = Object.assign({
        accountId: state.selectedAccountId,
        requestId: uuid(),
        revision: rev
      }, extra || {});
      const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/' + action, payload);
      toast((res && res.notice) || '操作成功！', 'ok');
      await window.GM_APP.refreshSelected();
    } catch (e) {
      toast(e.message, 'err');
    }
  }

  async function callToolAction(action, value) {
    if (!needChar()) return;
    try {
      const rev = await refreshRevision();
      const res = await req('POST', '/gm/tool/characters/' + state.selectedCharacterId + '/' + action, {
        accountId: state.selectedAccountId,
        requestId: uuid(),
        revision: rev,
        value: Number(value)
      });
      toast((res && res.message) || '操作成功！', 'ok');
      await window.GM_APP.refreshSelected();
    } catch (e) {
      toast(e.message, 'err');
    }
  }

  function bind() {
    byId('grad-mode').addEventListener('change', updateGradPreview);
    byId('grad-role').addEventListener('change', updateGradPreview);
    byId('btn-grad-run').addEventListener('click', runGraduate);

    byId('btn-ov-level').addEventListener('click', async function () {
      if (!needChar()) return;
      try {
        const lv = Number(byId('ov-level').value);
        const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/level', { accountId: state.selectedAccountId, level: lv });
        toast(res.notice || '等级已更新。', 'ok');
        await window.GM_APP.refreshSelected();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-ov-gold').addEventListener('click', async function () {
      if (!needChar()) return;
      try {
        const gold = Number(byId('ov-gold').value);
        const res = await req('POST', '/gm/characters/' + state.selectedCharacterId + '/gold', { accountId: state.selectedAccountId, gold: gold });
        toast(res.notice || '金币已更新。', 'ok');
        await window.GM_APP.refreshSelected();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-ov-cash').addEventListener('click', async function () {
      if (!needChar()) return;
      try {
        const amount = Number(byId('ov-cash').value);
        const res = await req('POST', '/gm/accounts/' + state.selectedAccountId + '/cash', { amount: amount, requestId: uuid() });
        toast(res.notice || '点券充值成功。', 'ok');
        await window.GM_APP.refreshAll();
      } catch (e) { toast(e.message, 'err'); }
    });

    byId('btn-ov-bd').addEventListener('click', function () {
      callToolAction('black-diamond', byId('ov-bd').value);
    });

    byId('btn-ov-grow').addEventListener('click', function () {
      callProgAction('growtype', {
        value: Number(byId('ov-growth').value),
        awakening: Number(byId('ov-awakening').value)
      });
    });

    byId('btn-ov-unlock-slots').addEventListener('click', function () {
      callProgAction('unlock-special-slots');
    });

    byId('btn-ov-sp').addEventListener('click', function () {
      callProgAction('add-sp', { value: Number(byId('ov-sp').value) });
    });

    byId('btn-ov-custom').addEventListener('click', function () {
      callProgAction('add-customization', { value: Number(byId('ov-custom').value) });
    });

    byId('btn-ov-pass').addEventListener('click', function () { callToolAction('pass-exp', byId('ov-act-val').value); });
    byId('btn-ov-band').addEventListener('click', function () { callToolAction('band-energy', byId('ov-act-val').value); });
    byId('btn-ov-seals').addEventListener('click', function () { callToolAction('egs-seals', byId('ov-act-val').value); });
    byId('btn-ov-box').addEventListener('click', function () { callToolAction('egs-box', Math.min(20, Math.max(1, Number(byId('ov-act-val').value)))); });

    byId('btn-ov-delete').addEventListener('click', async function () {
      if (!needChar()) return;
      const typed = byId('ov-delete-confirm').value.trim();
      if (typed !== state.selectedChar.name) {
        toast('请输入完整的角色名称「' + state.selectedChar.name + '」以确认删除。', 'warn');
        return;
      }
      if (!window.confirm('最后确认：确定永久删除角色「' + typed + '」吗？此操作不可撤销！')) return;
      try {
        const res = await req('POST', '/gm/tool/characters/' + state.selectedCharacterId + '/delete', {
          accountId: state.selectedAccountId,
          name: typed
        });
        toast((res && res.message) || '角色已删除。', 'ok');
        byId('ov-delete-confirm').value = '';
        state.selectedCharacterId = null;
        state.selectedChar = null;
        await window.GM_APP.refreshAll();
      } catch (e) { toast(e.message, 'err'); }
    });
  }

  return { bind, load: loadOverview, updateGradPreview };
})();
