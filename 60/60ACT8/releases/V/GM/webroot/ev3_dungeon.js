/* ==========================================================================
   EV5-DUNGEON · 副本玩法（#events/dungeon）· 白泽云阙双联
   五个六边形画窗热点定位（--x/--y/--w/--h）+ 标题字号（--nfs）+ 描述行数槽位（--nt/--ot/--ct）
   ========================================================================== */
(function () {
  'use strict';

  /* 画窗热点（1822×646 内的 % 左上角 + 宽高）：左幅原图 A/B/C，右幅镜像 A'/B'；右幅城堡窗 C' 留原画 */
  var POS = {
    '10': [26.29, 11.76, 8.56, 21.36],   /* 左 · 月神殿窗 */
    '39': [36.64, 24.80, 8.19, 22.00],   /* 左 · 书窗 */
    '36': [65.75, 66.28, 7.15, 20.91],   /* 右 · 城堡窗（镜像）正中 */
    '1':  [65.15, 11.76, 8.56, 21.36],   /* 右 · 月神殿窗（镜像） */
    '74': [55.17, 24.80, 8.19, 22.00]    /* 右 · 书窗（镜像） */
  };
  function decorate() {
    var dlg = document.querySelector('.ev3-dlg[data-cat="dungeon"]');
    if (!dlg) return;
    var sheet = dlg.querySelector('.ev3-sheet[data-cat="dungeon"]');
    if (!sheet) return;
    var rows = sheet.querySelectorAll('.ev3-sec[data-cat="dungeon"] .ev3-sec-rows > .ev2-row');
    Array.prototype.forEach.call(rows, function (row) {
      var id = String(row.getAttribute('data-id') || '');
      var pos = POS[id];
      if (pos) {
        row.style.setProperty('--x', pos[0] + '%');
        row.style.setProperty('--y', pos[1] + '%');
        row.style.setProperty('--w', pos[2] + '%');
        row.style.setProperty('--h', pos[3] + '%');
      }
      /* 个别画窗文字整体微调（cqw）：左上月神殿窗（#10）右移一点，避开左上金框 */
      var DX = { '10': 2.4 };
      row.style.setProperty('--dx', (DX[id] || 0) + 'cqw');
      var nm = row.querySelector('.ev2-name');
      var t = nm ? String(nm.textContent || '').replace(/#\d+/g, '').replace(/\s+/g, '') : '';
      var nfs = 0;
      if (t.length) {
        nfs = (id === '10') ? Math.min(11.0, 69 / t.length) : Math.min(11.0, 82 / t.length);
        row.style.setProperty('--nfs', nfs.toFixed(2) + 'cqw');
      } else {
        nfs = 11.0;
      }
      var nameH = nfs * 1.1;                                   /* 标题块高 cqw */
      var one = row.querySelector('.ev2-one');
      var d = one ? String(one.textContent || '').replace(/\s+/g, '') : '';
      var lines = Math.max(1, Math.ceil(d.length * 8.2 / 94)); /* 8.2cqw 字号，一行约 94cqw → 11 字 */
      var dh = 8.2 * 1.2 * lines;                              /* 描述块高 cqw */
      var total = nameH + 0.45 + dh + 0.9 + 13.4;              /* 标题 + 间隙 + 描述 + 间隙 + 控件 */
      var nt = -total / 2;
      var ot = nt + nameH + 0.45;
      var ct = ot + dh + 0.9;
      row.style.setProperty('--nt', nt.toFixed(2) + 'cqw');
      row.style.setProperty('--ot', ot.toFixed(2) + 'cqw');
      row.style.setProperty('--ct', ct.toFixed(2) + 'cqw');
      /* 控件组（徽章 + 开关）整体水平居中：按徽章实测宽度算左右偏移 */
      var chip = row.querySelector('.ev2-chip');
      var rowW = row.clientWidth || 0;
      var cw = (chip && rowW) ? (chip.getBoundingClientRect().width / rowW * 100) : 36;
      if (!cw || cw < 5 || cw > 92) cw = 36;
      var tgw = 25.6, gap = 1.3;
      var tw = cw + gap * 2 + tgw;
      row.style.setProperty('--cr', (tw / 2 - cw).toFixed(2) + 'cqw');
      row.style.setProperty('--tl', (tw / 2 - tgw).toFixed(2) + 'cqw');
      row.setAttribute('data-xd', '1');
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
