(function () {
  'use strict';
  const $ = id => document.getElementById(id);
  let busy = false, refreshing = false, messageUntil = 0;
  const call = async (method, body) => {
    const result = await window.__dfol.call('gm.call', { method, body });
    if (result.error) throw new Error(result.error);
    return result;
  };
  const message = (text, error = false) => {
    $('tpLiveMsg').textContent = text;
    $('tpLiveMsg').className = 'tp-patch-msg' + (error ? ' error' : '');
  };
  async function refresh() {
    if (refreshing) return;
    refreshing = true;
    try {
      const s = await call('patch.liveStatus');
      $('tpLiveState').textContent = s.attached ? '运行中' : (s.autoLoad ? (s.configEnabled ? '自动加载已启用' : 'DLL 已停用') : (s.gameRunning ? '游戏已启动' : '尚未安装 DLL'));
      $('tpLiveState').className = 'tp-chip' + (s.attached ? ' ok' : '');
      $('tpLiveStart').disabled = busy || s.attached || !!s.conflict;
      $('tpLiveStop').disabled = busy || (!s.configEnabled && !s.attached);
      $('tpDLLRemove').disabled = busy || s.gameRunning || !s.autoLoad;

      if (Date.now() >= messageUntil) {
        if (s.lastError || s.conflict) message(s.lastError || s.conflict, true);
        else if (s.attached) message(!s.dungeonId
          ? 'DLL 正在运行，等待进入副本；进入规则范围内的副本后自动应用规则。'
          : (s.ruleName
            ? `当前规则：${s.ruleName}。关闭 GM 后继续生效。`
            : 'DLL 正在运行，当前副本未命中启用规则，保持原版属性。'));
        else message(s.gameRunning ? '点击「安装并加载 DLL」后，按唯一启用的规则调整怪物。' : '可在游戏启动前安装 DLL；下次启动自动加载。');
      }
      return s;
    } catch (e) {
      $('tpLiveState').textContent = '状态读取失败';
      message(e.message, true);
    } finally { refreshing = false; }
  }
  async function action(method, success) {
    if (busy) return;
    busy = true;
    $('tpLiveStart').disabled = true;
    $('tpLiveStop').disabled = true;
    $('tpDLLRemove').disabled = true;
    try {
      await call(method, {});
      message(success);
      messageUntil = Date.now() + 3500;
      if (window.__tpShell) await window.__tpShell.refresh();
    } catch (e) {
      message(e.message, true);
      messageUntil = Date.now() + 6500;
    } finally { busy = false; await refresh(); }
  }
  window.addEventListener('DOMContentLoaded', () => {
    $('tpLiveStart').onclick = () => action('patch.liveStart', 'DLL 已启用。关闭 GM 后继续执行，下次游戏启动自动加载。');
    $('tpLiveStop').onclick = () => action('patch.liveStop', '执行已停止，存活怪物属性已恢复。');
    $('tpDLLRemove').onclick = () => action('patch.dllRemove', 'DLL 已卸载，保存的规则仍保留。');
    let timer;
    window.__gmDifficultyLive = { show() { refresh(); if (!timer) timer = setInterval(() => { if (!document.getElementById('gmDifficulty').hidden) refresh(); }, 1500); } };
  });
})();
