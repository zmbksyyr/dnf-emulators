/* 独立 GM 窗口的标题栏与窗口操作。 */
(function () {
  'use strict';
  if (location.hash !== '#gm') return;
  // 标记"这是 GM 独立窗口"。打在 <html> 上而不是 body：gm.css 里那两条既有规则
  // （`.gm-window body { background:#111820 }` 与 `.gm-window #gmGlobalTarget { display:flex }`）
  // 写的都是"祖先带这个类"，挂在 body 上时 `.gm-window body` 永远匹配不到 —— 那两条规则
  // 从写下起就没生效过。顶栏的启动器版本胶囊、「工具」「首页」「动态背景」开关也都挂在
  // .page 之外，靠这条标记才有一处地方能把它们一起收掉（见 app.css 的 .gm-window 规则）。
  document.documentElement.classList.add('gm-window');
  const $ = id => document.getElementById(id);
  document.title = 'DFO 115us · GM 工具';
  document.querySelector('.tb-title').textContent = 'DFO 115us · GM 工具';
  $('tbSub').textContent = '独立管理窗口';
  document.querySelectorAll('.page').forEach(p => p.classList.toggle('active', p.id === 'page-gm'));
  async function call(method, params) {
    try { return await window.__dfol.call(method, params); }
    catch (e) { $('gmStatus').textContent = e.message; $('gmStatus').dataset.error = 'true'; }
  }
  async function maximize() {
    const result = await call('win.maximize');
    if (result) $('btnMax').textContent = result.maximized ? '\u2750' : '\u25A1';
  }
  $('btnMin').onclick = () => call('win.minimize');
  $('btnMax').onclick = maximize;
  $('btnClose').onclick = () => call('win.close');
  let last = { t: 0, x: 0, y: 0 };
  $('tbDrag').onmousedown = event => {
    if (event.button !== 0) return;
    const now = Date.now();
    const doubleClick = now - last.t < 420 && Math.abs(event.screenX - last.x) < 6 && Math.abs(event.screenY - last.y) < 6;
    last = { t: now, x: event.screenX, y: event.screenY };
    if (doubleClick) { last.t = 0; maximize(); }
    else call('win.drag');
  };
  document.querySelectorAll('.rz').forEach(el => {
    el.onmousedown = event => {
      if (event.button !== 0) return;
      event.preventDefault();
      call('win.resize', { edge: el.dataset.edge });
    };
  });
})();
