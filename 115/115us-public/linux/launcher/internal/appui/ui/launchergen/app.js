/* [115US-NEW:launchergen] 二开新增（上游基线无此文件） */
/* DFOplayer 登录器配置生成器 · 界面逻辑

   与宿主只走一条通道（2026-10-18 实测结论）：

     JS → Go： window.__dfolRpc(JSON.stringify({id, method:'jslog', params:{msg}}))
               msg 形如 "ui|<op>|<rid>|<json载荷>"，宿主按 op 分派。
               这条 method=jslog、params 只有一个字符串字段的通道被反复验证从不丢；
               而携带多字段参数的普通 RPC（generate）会整条到不了宿主，
               所以界面不再使用普通 RPC。

     Go → JS： window.__dfol.dispatch({event:'ui.state'|'ui.reply'|'ui.notice', payload:{…}})。 */

(function () {
  'use strict';

  const $ = (sel) => document.querySelector(sel);

  /* ---------- 工具 ---------- */
  function toast(msg, isErr) {
    const el = $('#toast');
    el.textContent = msg;
    el.className = 'toast' + (isErr ? ' err' : ' ok');
    el.hidden = false;
    clearTimeout(toast._timer);
    toast._timer = setTimeout(() => { el.hidden = true; }, 4000);
  }

  function hint(elId, text, isErr) {
    const el = $(elId);
    if (!el) return;
    el.textContent = text;
    el.className = 'hint' + (isErr ? ' err' : '') + (isErr === false ? ' ok' : '');
  }

  function toggle(elId, show) { $(elId).hidden = !show; }

  /* ---------- 与宿主通信 ---------- */
  let seq = 0;

  // sendRaw 是唯一出口：形如 JS→Go 的稳定通道
  function sendRaw(msg) {
    try {
      window.__dfolRpc(JSON.stringify({ id: ++seq, method: 'jslog', params: { msg: String(msg) } }));
    } catch (e) { /* 桥未就绪：静默丢弃 */ }
  }

  function uiSend(op, payload, rid) {
    sendRaw('ui|' + op + '|' + (rid || 0) + '|' + JSON.stringify(payload || {}));
  }

  function uiLog(text) { sendRaw(text); }

  window.addEventListener('error', (e) => {
    uiLog('window.onerror: ' + e.message + ' @ ' + (e.filename || '') + ':' + (e.lineno || 0));
  });
  window.addEventListener('unhandledrejection', (e) => {
    const r = e.reason;
    uiLog('unhandledrejection: ' + (r && (r.stack || r.message) || r));
  });

  // rid → { timer }：等待宿主回执的生成请求
  const waiting = new Map();

  window.__dfol = {
    dispatch(msg) {
      if (!msg || !msg.event) return;
      const p = msg.payload || {};
      if (msg.event === 'ui.state') { restoreForm(p); return; }
      if (msg.event === 'ui.reply') { resolveReply(p); return; }
      if (msg.event === 'ui.notice') { if (p.error) toast(p.error, true); return; }
    }
  };

  /* ---------- 表单值 ---------- */
  function formValues() {
    return {
      host: $('#iptHost').value.trim(),
      port: $('#iptPort').value.trim(),
      name: $('#iptName').value.trim(),
    };
  }

  // 回填上次填写的内容（宿主在收到 hello 后推 ui.state）
  function restoreForm(st) {
    if (st.host) $('#iptHost').value = st.host;
    if (st.port) $('#iptPort').value = st.port;
    if (st.name) $('#iptName').value = st.name;
    uiLog('已回填上次填写内容 host="' + $('#iptHost').value + '" port="' + $('#iptPort').value + '"');
  }

  // 输入变化后自动记住（防抖 600ms，避免每敲一个键就写一次盘）
  let saveTimer = 0;
  function scheduleSave() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => uiSend('save', formValues()), 600);
  }

  /* ---------- 生成 ---------- */
  let lastOutPath = '';

  function resolveReply(p) {
    if (p.op !== 'gen') return;
    const w = waiting.get(p.rid);
    if (w) {
      waiting.delete(p.rid);
      clearTimeout(w.timer);
    }
    $('#btnGen').disabled = false;
    if (p.ok) {
      lastOutPath = p.path || '';
      $('#outPath').textContent = p.path;
      $('#outAddr').textContent = p.serverAddr;
      $('#outSize').textContent = p.sizeBytes + ' 字节';
      toggle('resultCard', true);
      hint('genHint', '生成成功', false);
      toast('已生成 dfoconfig.dll', false);
      $('#resultCard').scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    } else {
      hint('genHint', p.error || '生成失败', true);
      toast(p.error || '生成失败', true);
    }
  }

  function doGenerate() {
    const v = formValues();
    if (!v.host) {
      hint('genHint', '请输入服务器 IP 或域名', true);
      $('#iptHost').focus();
      return;
    }
    hint('genHint', '正在生成…');
    $('#btnGen').disabled = true;

    uiSend('save', v); // 先把这次填写内容记住

    const rid = ++seq;
    const timer = setTimeout(() => {
      // 宿主没回执也不能让界面卡死：把请求已交出去这件事如实说明
      waiting.delete(rid);
      $('#btnGen').disabled = false;
      hint('genHint', '已把生成请求交给后台，但未收到回执；请查看输出目录里的 dfoconfig.dll 与 launchergen.log', false);
    }, 6000);
    waiting.set(rid, { timer });

    uiSend('gen', v, rid);
  }

  /* ---------- 事件绑定 ---------- */
  document.addEventListener('DOMContentLoaded', () => {
    uiLog('DOMContentLoaded，开始绑定事件');
    $('#btnGen').addEventListener('click', doGenerate);

    // 三个输入框：回车即生成；输入变化即记住
    for (const id of ['#iptHost', '#iptPort', '#iptName']) {
      const el = $(id);
      el.addEventListener('keydown', (e) => { if (e.key === 'Enter') doGenerate(); });
      el.addEventListener('input', scheduleSave);
      el.addEventListener('change', scheduleSave);
    }

    $('#btnOpenDir').addEventListener('click', () => uiSend('opendir', { path: lastOutPath }));
    $('#btnMin').addEventListener('click', () => uiSend('min'));
    $('#btnClose').addEventListener('click', () => uiSend('close'));

    // 请宿主把上次填写的内容回填过来
    uiSend('hello');

    $('#iptHost').focus();
  });

})();
