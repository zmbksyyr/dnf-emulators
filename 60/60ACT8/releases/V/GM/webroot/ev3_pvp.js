/* ==========================================================================
   EV5-PVP · PVP 竞技（#events/pvp）· 宝莲云阙
   三幅小画热点定位（--x / --y）+ 标题字号（--nfs）；其余全走默认
   ========================================================================== */
(function () {
  'use strict';

  /* 三幅下方金框小画（打钩处）在 1822×646 中的热点左上角（行宽 188 / 高 155） */
  var POS = { '8': [11.50, 62.70], '32': [44.83, 62.70], '42': [78.16, 62.70] };

  function decorate() {
    var dlg = document.querySelector('.ev3-dlg[data-cat="pvp"]');
    if (!dlg) return;
    var sheet = dlg.querySelector('.ev3-sheet[data-cat="pvp"]');
    if (!sheet) return;
    var rows = sheet.querySelectorAll('.ev3-sec[data-cat="pvp"] .ev3-sec-rows > .ev2-row');
    Array.prototype.forEach.call(rows, function (row) {
      var id = String(row.getAttribute('data-id') || '');
      var pos = POS[id];
      if (pos) { row.style.setProperty('--x', pos[0] + '%'); row.style.setProperty('--y', pos[1] + '%'); }
      var nm = row.querySelector('.ev2-name');
      var t = nm ? String(nm.textContent || '').replace(/#\d+/g, '').replace(/\s+/g, '') : '';
      if (t.length) row.style.setProperty('--nfs', Math.min(8.2, 94 / t.length).toFixed(2) + 'cqw');
      row.setAttribute('data-xp', '1');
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
