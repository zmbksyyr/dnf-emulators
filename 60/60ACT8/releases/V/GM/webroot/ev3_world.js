/* ==========================================================================
   EV5-WORLD · 全服事件（#events/world）· 卷轴版
   只做中区六舟热点（位置 / 光晕色 / 字号）；外框、页头、背景全用默认
   ========================================================================== */
(function () {
  'use strict';

  /* 六色（用于 hover 光晕） */
  var GEMS = {
    '13': ['#2f7bff', '#7fb0ff'], '66': ['#14c08e', '#6ff0c4'], '67': ['#f0304f', '#ff8397'],
    '69': ['#ffa62b', '#ffc86e'], '70': ['#a05cff', '#c9a3ff'], '76': ['#e8eeff', '#ffffff']
  };

  /* 六舟在 2048 原图中的位置（%，热点左上角；行尺寸 22% × 16.5%） */
  var POS = {
    '13': [14.8, 30.2], '66': [38.7, 32.0], '67': [62.4, 31.0],
    '69': [14.8, 54.8], '70': [39.0, 56.4], '76': [62.8, 54.2]
  };

  function decorate() {
    var dlg = document.querySelector('.ev3-dlg[data-cat="world"]');
    if (!dlg) return;
    var sheet = dlg.querySelector('.ev3-sheet[data-cat="world"]');
    if (!sheet) return;
    var rows = sheet.querySelectorAll('.ev3-sec[data-cat="world"] .ev3-sec-rows > .ev2-row');
    Array.prototype.forEach.call(rows, function (row) {
      var id = String(row.getAttribute('data-id') || '');
      var g = GEMS[id];
      if (g) { row.style.setProperty('--gem', g[0]); row.style.setProperty('--gemGlow', g[1]); }
      var pos = POS[id];
      if (pos) { row.style.setProperty('--x', pos[0] + '%'); row.style.setProperty('--y', pos[1] + '%'); }
      row.style.setProperty('--nfs', '4.7cqw');
      row.setAttribute('data-xw', '2');
    });
  }

  var timer = 0;
  function schedule() {
    if (timer) return;
    timer = setTimeout(function () { timer = 0; try { decorate(); } catch (e) { /* ignore */ } }, 60);
  }

  function boot() {
    try { new MutationObserver(schedule).observe(document.body, { childList: true, subtree: true }); } catch (e) { /* ignore */ }
    window.addEventListener('hashchange', schedule);
    window.addEventListener('resize', schedule);
    schedule();
    setTimeout(schedule, 400);
    setTimeout(schedule, 1200);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot);
  else boot();
})();
