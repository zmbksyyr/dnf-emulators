/* s271 / EV2-SKIN：ACT8 GM 活动开关台 · 美术/逻辑增强层（纯前端装饰，不改接口、不改 app.js、不改开关逻辑）
 * 做的事：
 *   1) 按模块名给 .ev2-panel 打 data-cat → CSS 上每模块主题色（成长金 / 商城珊瑚 / 掉落冰蓝 / 社交翡翠 / 全服紫 / 副本琥珀 / PVP 绯红）
 *   2) 读每个模块头「x/y 生效」，在面板头下插一条进度光带 .ev2x-gauge
 *   3) 工具条补四色灯图例 .ev2x-legend；把易误读的提示「灯亮 = 已勾选」校正为「灯色 = 当前生效状态」
 *   4) 统计行下插一条状态占比谱 .ev2x-spectrum（生效 / 待生效 / 缺配置 / 未启用 四段按实际项数分宽）
 *   5) 「/」聚焦搜索、「Esc」清空搜索
 * 与 app.js / activity.html 的反复重渲染共存：MutationObserver 监听 .ev2-shell，全部操作幂等。
 */
(function () {
  'use strict';
  if (window.__EV2_SKIN__) return;
  window.__EV2_SKIN__ = true;

  var LEGEND_HTML = '<span class="ev2x-legend">' +
    '<i class="lg on"></i>生效' +
    '<i class="lg wait"></i>待生效' +
    '<i class="lg red"></i>缺配置' +
    '<i class="lg off"></i>未启用</span>';
  var NOTE_FIXED = '灯色 = 生效状态（见图例）· 点板块插图卡展开该模块活动 · 右侧开关 = 启用 / 停用（原校验热生效）';
  var NOTE_TREE = '点圆章 / 树心 → 展开板块弹窗 · 再点纹章 → 详细设置 · 开关 = 启用 / 停用（热生效）';

  function metaModules() {
    var m = window.EV2_META && window.EV2_META.modules;
    return Array.isArray(m) ? m : [];
  }
  function keyOfName(name) {
    var ms = metaModules();
    for (var i = 0; i < ms.length; i++) {
      if (ms[i] && ms[i].name === name) return ms[i].key;
    }
    return '';
  }

  function decoratePanels(root) {
    var panels = root.querySelectorAll('.ev2-panel');
    for (var i = 0; i < panels.length; i++) {
      var p = panels[i];
      var nm = p.querySelector('.ev2-ph .nm');
      if (nm) {
        var key = keyOfName(String(nm.textContent || '').trim());
        if (key && p.getAttribute('data-cat') !== key) p.setAttribute('data-cat', key);
      }
      var rt = p.querySelector('.ev2-ph .rt');
      if (!rt) continue;
      var m = String(rt.textContent || '').match(/(\d+)\s*\/\s*(\d+)/);
      if (!m) continue;
      var on = Number(m[1]), total = Number(m[2]);
      var pct = total > 0 ? Math.max(0, Math.min(100, Math.round(on * 100 / total))) : 0;
      var gauge = null;
      var kids = p.children;
      for (var k = 0; k < kids.length; k++) {
        if (kids[k].classList && kids[k].classList.contains('ev2x-gauge')) { gauge = kids[k]; break; }
      }
      if (!gauge) {
        gauge = document.createElement('div');
        gauge.className = 'ev2x-gauge';
        gauge.setAttribute('aria-hidden', 'true');
        var ph = p.querySelector('.ev2-ph');
        if (ph && ph.parentNode === p) ph.insertAdjacentElement('afterend', gauge);
        else p.insertBefore(gauge, p.firstChild);
      }
      var fill = gauge.firstElementChild;
      if (!fill) { fill = document.createElement('i'); gauge.appendChild(fill); }
      if (fill.style.width !== pct + '%') fill.style.width = pct + '%';
      gauge.title = on + ' / ' + total + ' 生效（' + pct + '%）';
      if (p.style.getPropertyValue('--pct') !== String(pct)) p.style.setProperty('--pct', String(pct));
      p.setAttribute('data-on', on > 0 ? '1' : '0');
    }
  }

  function decorateLegend(root) {
    var tools = root.querySelector('.ev2-tools');
    if (!tools) return;
    var note = tools.querySelector('.ev2-tool-note');
    if (note) {
      var want = root.classList.contains('ev3-tree') ? NOTE_TREE : NOTE_FIXED;
      if (note.textContent !== want && (/灯亮\s*=\s*已勾选/.test(note.textContent || '') || /灯色\s*=\s*生效状态/.test(note.textContent || ''))) note.textContent = want;
    }
    if (!tools.querySelector('.ev2x-legend')) {
      var box = document.createElement('span');
      box.innerHTML = LEGEND_HTML;
      var lg = box.firstChild;
      if (note && note.parentNode === tools) tools.insertBefore(lg, note);
      else tools.appendChild(lg);
    }
  }

  function decorateSpectrum(root) {
    var stats = root.querySelector('.ev2-stats');
    if (!stats) return;
    var map = { on: 0, wait: 0, red: 0, off: 0 };
    var sts = stats.querySelectorAll('.ev2-stat');
    for (var i = 0; i < sts.length; i++) {
      var t = String(sts[i].textContent || '');
      var b = sts[i].querySelector('b');
      var n = b ? Number(String(b.textContent || '').replace(/[^\d]/g, '')) : NaN;
      if (!isFinite(n)) continue;
      if (/未启用/.test(t)) map.off = n;
      else if (/生效中/.test(t)) map.on = n;
      else if (/待生效/.test(t)) map.wait = n;
      else if (/缺配置/.test(t)) map.red = n;
    }
    var total = map.on + map.wait + map.red + map.off;
    var wrap = stats.nextElementSibling;
    if (!wrap || !wrap.classList || !wrap.classList.contains('ev2x-specwrap')) {
      wrap = document.createElement('div');
      wrap.className = 'ev2x-specwrap';
      stats.insertAdjacentElement('afterend', wrap);
    }
    var sig = map.on + '/' + map.wait + '/' + map.red + '/' + map.off;
    if (wrap.getAttribute('data-sig') === sig) return;
    wrap.setAttribute('data-sig', sig);
    var order = [['on', '生效中'], ['wait', '待生效'], ['red', '缺配置'], ['off', '未启用']];
    var segs = '';
    for (var j = 0; j < order.length; j++) {
      var key = order[j][0], v = map[key];
      if (!v) continue;
      var pct = Math.round(v * 1000 / total) / 10;
      segs += '<i class="seg ' + key + '" style="flex:' + v + ' 1 0" title="' + order[j][1] + ' ' + v + ' 项 · ' + pct + '%"></i>';
    }
    wrap.innerHTML = '<div class="ev2x-spectrum' + (total > 0 ? '' : ' empty') + '" role="img" aria-label="状态占比：生效 ' +
      map.on + '，待生效 ' + map.wait + '，缺配置 ' + map.red + '，未启用 ' + map.off + '">' + segs + '</div>';
  }

  /* ---------- s272 板块化卡片墙：7 模块插图卡（默认折叠）+ 点开看活动行 ----------
   * 折叠/展开状态存在 localStorage（ev2x_panel_open_v1）里；app.js 重渲染后由 decorate 幂等恢复。
   * 搜索 / 状态筛选 / 模块筛选生效时，自动展开命中板块（不丢用户手动收起）。
   */
  var OPEN_KEY = 'ev2x_panel_open_v1';
  var openMap = (function () {
    try {
      var raw = window.localStorage && window.localStorage.getItem(OPEN_KEY);
      if (raw) { var o = JSON.parse(raw); if (o && typeof o === 'object') return o; }
    } catch (e) { /* 隐私模式忽略 */ }
    return {};
  })();
  function saveOpen() { try { if (window.localStorage) window.localStorage.setItem(OPEN_KEY, JSON.stringify(openMap)); } catch (e) { /* ignore */ } }

  function filterState(root) {
    var qEl = root.querySelector('#ev2Search') || root.querySelector('#evcSearch');
    var q = qEl ? String(qEl.value || '').replace(/^\s+|\s+$/g, '') : '';
    var st = 'all', sel = root.querySelector('#ev2Status');
    if (sel) st = sel.value || 'all';
    else { var p = root.querySelector('.evc-pill.on'); if (p) st = p.getAttribute('data-evc-status') || 'all'; }
    var cat = 'all', c = root.querySelector('.evc-cat.on');
    if (c) cat = c.getAttribute('data-evc-cat') || 'all';
    return { active: !!q || st !== 'all' || cat !== 'all', sig: q + '\u0001' + st + '\u0001' + cat };
  }
  var lastFilterSig = null;
  function setText(el, txt) { if (el && el.textContent !== txt) el.textContent = txt; }

  function buildFoot(p, cat) {
    var foot = document.createElement('div');
    foot.className = 'ev2x-cardfoot';
    foot.innerHTML = '<span class="ev2x-cnt"><b>0</b> 项活动</span>' +
      '<button type="button" class="ev2x-openbtn" data-ev2x-panel="' + cat + '" aria-expanded="false">' +
      '<span class="tx">展开此板块</span><i class="ar" aria-hidden="true"></i></button>';
    var gauge = null, kids = p.children;
    for (var k = 0; k < kids.length; k++) { if (kids[k].classList && kids[k].classList.contains('ev2x-gauge')) { gauge = kids[k]; break; } }
    if (gauge) gauge.insertAdjacentElement('afterend', foot); else p.appendChild(foot);
    return foot;
  }
  function buildAllCard() {
    var b = document.createElement('button');
    b.type = 'button';
    b.className = 'ev2x-allcard';
    b.setAttribute('data-ev2x-all', '1');
    b.innerHTML = '<img src="/ev2_img/ic_switch.jpg" alt="" loading="lazy">' +
      '<span class="ev2x-allt">全部展开</span>' +
      '<span class="ev2x-alls">一键查看全部活动</span>' +
      '<span class="ev2x-openbtn"><span class="tx">一键展开</span><i class="ar" aria-hidden="true"></i></span>';
    return b;
  }
  function childByClass(p, cls) {
    var kids = p.children;
    for (var k = 0; k < kids.length; k++) { if (kids[k].classList && kids[k].classList.contains(cls)) return kids[k]; }
    return null;
  }

  function applyOpen(root) {
    var cols = root.querySelector('.ev2-cols');
    if (!cols) return;
    var panels = cols.querySelectorAll('.ev2-panel');
    var n = 0, opened = 0, i;
    for (i = 0; i < panels.length; i++) {
      var p = panels[i];
      var cat = p.getAttribute('data-cat');
      if (!cat) continue;
      n++;
      var isOpen = !!openMap[cat];
      if (isOpen) opened++;
      var v = isOpen ? '1' : '0';
      if (p.getAttribute('data-ev2x-open') !== v) p.setAttribute('data-ev2x-open', v);
      var foot = childByClass(p, 'ev2x-cardfoot');
      if (!foot) foot = buildFoot(p, cat);
      var rn = 0, kids = p.children;
      for (var j = 0; j < kids.length; j++) { if (kids[j].classList && kids[j].classList.contains('ev2-row')) rn++; }
      setText(foot.querySelector('.ev2x-cnt b'), String(rn));
      setText(foot.querySelector('.ev2x-openbtn .tx'), isOpen ? '收起此板块' : '展开此板块');
      var btn = foot.querySelector('.ev2x-openbtn');
      if (btn && btn.getAttribute('aria-expanded') !== String(isOpen)) btn.setAttribute('aria-expanded', String(isOpen));
    }
    var all = childByClass(cols, 'ev2x-allcard');
    if (!all && n > 0) { all = buildAllCard(); cols.appendChild(all); }
    if (all) {
      var allOpen = n > 0 && opened >= n;
      var ap = allOpen ? '1' : '0';
      if (all.getAttribute('data-ev2x-allopen') !== ap) all.setAttribute('data-ev2x-allopen', ap);
      setText(all.querySelector('.ev2x-allt'), allOpen ? '全部收起' : '全部展开');
      var totalRows = cols.querySelectorAll('.ev2-row').length;
      setText(all.querySelector('.ev2x-alls'), '已展开 ' + opened + ' / ' + n + ' 个板块 · 共 ' + totalRows + ' 项活动');
      setText(all.querySelector('.ev2x-openbtn .tx'), allOpen ? '一键收起' : '一键展开');
    }
  }

  function decorateBoard(root) {
    var fs = filterState(root);
    var f = fs.active ? '1' : '0';
    if (root.getAttribute('data-ev2x-filtering') !== f) root.setAttribute('data-ev2x-filtering', f);
    if (fs.sig !== lastFilterSig) {
      lastFilterSig = fs.sig;
      if (fs.active) {
        var ps = root.querySelectorAll('.ev2-cols .ev2-panel');
        var changed = false;
        for (var i = 0; i < ps.length; i++) {
          var c = ps[i].getAttribute('data-cat');
          if (c && !openMap[c]) { openMap[c] = true; changed = true; }
        }
        if (changed) saveOpen();
      }
    }
    applyOpen(root);
  }

  function toggleCat(root, cat, force) {
    if (!cat) return;
    var want = force === undefined ? !openMap[cat] : !!force;
    if (!!openMap[cat] === want) return;
    openMap[cat] = want; saveOpen(); applyOpen(root);
    if (want) {
      var p = root.querySelector('.ev2-cols .ev2-panel[data-cat="' + cat + '"]');
      if (p && p.getBoundingClientRect) {
        var r = p.getBoundingClientRect();
        if (r.top < -8 || r.top > window.innerHeight - 160) {
          window.scrollBy(0, r.top - 96);
        }
      }
    }
  }

  /* ==========================================================================
     s274 / EV3-TREE：活动灵树（仅 GM 控制台「活动开关」，/activity.html 仍走原卡片墙）
     - 7 个板块 = 树冠上 7 枚并列圆章（不再是长方形卡片），树干在树心汇合
     - 树心金印 = 全部展开 / 收起（原第 8 格控制卡）
     - 点圆章 / 明细页签 → 下方「板块明细」展示该模块活动行；行节点直接从面板搬入，
       开关 / 参数 / 展开说明仍由 app.js 原逻辑处理，此层只做布局与美术
     ========================================================================== */
  var TREE_NODES = {
    growth: { x: 540, y: 128 }, drop: { x: 298, y: 224 }, cash: { x: 782, y: 224 },
    social: { x: 124, y: 428 }, world: { x: 956, y: 428 }, dungeon: { x: 302, y: 636 }, pvp: { x: 778, y: 636 }
  };
  var TREE_HEART = { x: 540, y: 765, r: 78 };
  var TREE_ACC = {
    growth: [240, 195, 107], cash: [255, 157, 122], drop: [111, 195, 255], social: [88, 214, 164],
    world: [176, 140, 255], dungeon: [255, 176, 86], pvp: [255, 111, 134]
  };
  var treeState = { sel: null, view: null, row: 0 };
  var lastDetId = '';   /* s280：已自动滚出过的详解卷轴（同一详情不重复抢滚动） */

  function escHtml(s) {
    return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c];
    });
  }
  function f1(n) { return Math.round(n * 10) / 10; }
  function rnd(seed) { var x = Math.sin(seed * 127.1 + 311.7) * 43758.5453; return x - Math.floor(x); }
  function modInfo(cat) {
    var ms = metaModules();
    for (var i = 0; i < ms.length; i++) if (ms[i] && ms[i].key === cat) return ms[i];
    return { key: cat, name: cat, desc: '', img: '' };
  }
  function readStatsCounts(root) {
    var map = { on: 0, wait: 0, red: 0, off: 0 };
    var sts = root.querySelectorAll('.ev2-stats .ev2-stat');
    for (var i = 0; i < sts.length; i++) {
      var t = String(sts[i].textContent || '');
      var bEl = sts[i].querySelector('b');
      var n = bEl ? Number(String(bEl.textContent || '').replace(/[^\d]/g, '')) : NaN;
      if (!isFinite(n)) continue;
      if (/未启用/.test(t)) map.off = n;
      else if (/生效中/.test(t)) map.on = n;
      else if (/待生效/.test(t)) map.wait = n;
      else if (/缺配置/.test(t)) map.red = n;
    }
    return map;
  }
  function cubicAt(t, S, c1, c2, E) {
    var u = 1 - t;
    return {
      x: u * u * u * S.x + 3 * u * u * t * c1.x + 3 * u * t * t * c2.x + t * t * t * E.x,
      y: u * u * u * S.y + 3 * u * u * t * c1.y + 3 * u * t * t * c2.y + t * t * t * E.y
    };
  }

  /* s276：树根草地 —— 沿舞台底部（y≈922~950）簇生的草叶 + 露珠 + 灵火小花，微风轻摆 */
  function grassMarkup() {
    var pal = ['#9bf0c0', '#5ed39a', '#3fae7e', '#2c8a66', '#6fe0b0', '#48c290'];
    var clusters = [
      { x: 168, n: 5, h: 14 }, { x: 196, n: 6, h: 17 }, { x: 240, n: 9, h: 24 }, { x: 292, n: 11, h: 29 },
      { x: 344, n: 12, h: 32 }, { x: 396, n: 11, h: 29 }, { x: 440, n: 8, h: 22 },
      { x: 478, n: 7, h: 18 }, { x: 540, n: 11, h: 15 }, { x: 600, n: 7, h: 18 },
      { x: 640, n: 8, h: 22 }, { x: 684, n: 11, h: 29 }, { x: 740, n: 12, h: 33 },
      { x: 792, n: 11, h: 29 }, { x: 842, n: 9, h: 24 }, { x: 888, n: 6, h: 16 }, { x: 918, n: 4, h: 13 }
    ];
    var blades = '', dews = '', seed = 1;
    clusters.forEach(function (c, ci) {
      for (var k = 0; k < c.n; k++) {
        var r1 = rnd(seed++), r2 = rnd(seed++), r3 = rnd(seed++), r4 = rnd(seed++);
        var x = c.x + (r1 - 0.5) * (c.n * 8.6);
        var h = c.h * (0.52 + r2 * 0.66);
        var bend = (r3 - 0.5) * h * 1.05;
        var baseY = 948.4 + r4 * 1.8;
        var c1x = x + bend * 0.2, c1y = baseY - h * 0.56;
        var ex = x + bend, ey = baseY - h;
        var d = 'M ' + f1(x) + ' ' + f1(baseY) + ' Q ' + f1(c1x) + ' ' + f1(c1y) + ', ' + f1(ex) + ' ' + f1(ey);
        var col = pal[Math.floor(r4 * pal.length) % pal.length];
        var sw = (1.35 + r2 * 1.35).toFixed(2);
        blades += '<path class="ev3-gblade" d="' + d + '" stroke="' + col + '" stroke-width="' + sw + '" opacity="' + (0.55 + r3 * 0.42).toFixed(2) + '" style="animation-delay:-' + (ci * 0.24 + r1 * 1.8).toFixed(2) + 's;animation-duration:' + (4 + r4 * 2.6).toFixed(2) + 's"/>';
        if (r2 > 0.68) dews += '<circle class="ev3-dew" cx="' + f1(ex) + '" cy="' + f1(ey) + '" r="' + (1.15 + r1 * 1.05).toFixed(2) + '" style="animation-delay:-' + (r3 * 3).toFixed(2) + 's"/>';
      }
    });
    /* 灵火小花：极小四瓣光点，青 / 金交替 */
    var flowers = '', fpos = [[224, 943], [392, 940], [500, 946], [586, 944], [704, 941], [858, 944]];
    fpos.forEach(function (p, i) {
      var col = i % 2 ? '#ffe6a8' : '#9be8ff';
      flowers += '<g class="ev3-flower" style="animation-delay:-' + (i * 0.7).toFixed(2) + 's" transform="translate(' + p[0] + ' ' + p[1] + ')"><circle r="3.6" fill="' + col + '" opacity=".16"/><circle r="1.3" fill="' + col + '"/><path d="M0 -4.2V-1.9M0 4.2V1.9M-4.2 0H-1.9M4.2 0H1.9" stroke="' + col + '" stroke-width=".95" stroke-linecap="round" opacity=".85"/></g>';
    });
    return '<g class="ev3-grass">'
      + '<ellipse class="ev3-grass-bed" cx="540" cy="947" rx="452" ry="21"/>'
      + '<g class="ev3-gblades">' + blades + '</g>'
      + dews + flowers + '</g>';
  }

  function treeSvgMarkup(order, counts) {
    var W = 1080, H = 950, cx = 540, cy = 400;
    var defs = '<defs>'
      + '<linearGradient id="ev3TrunkG" gradientUnits="userSpaceOnUse" x1="0" y1="838" x2="0" y2="952">'
      + '<stop offset="0" stop-color="#ffe8b2" stop-opacity=".85"/><stop offset=".34" stop-color="#dcab5c" stop-opacity=".46"/>'
      + '<stop offset=".74" stop-color="#8b642c" stop-opacity=".24"/><stop offset="1" stop-color="#3f2c10" stop-opacity=".1"/></linearGradient>'
      + '<linearGradient id="ev3BranchG" gradientUnits="userSpaceOnUse" x1="540" y1="765" x2="540" y2="60">'
      + '<stop offset="0" stop-color="#ffe6ac"/><stop offset="1" stop-color="#c79245"/></linearGradient>'
      + '<radialGradient id="ev3HeartAura" cx="50%" cy="50%" r="50%">'
      + '<stop offset="0" stop-color="#ffd98f" stop-opacity=".34"/><stop offset=".55" stop-color="#f0c36b" stop-opacity=".10"/>'
      + '<stop offset="1" stop-color="#f0c36b" stop-opacity="0"/></radialGradient>'
      /* s276：树根草地 —— 底部青绿灵光 + 草叶渐变 */
      + '<radialGradient id="ev3GrassBed" cx="50%" cy="50%" r="50%">'
      + '<stop offset="0" stop-color="#3fd39a" stop-opacity=".3"/><stop offset=".5" stop-color="#1f8f6b" stop-opacity=".14"/>'
      + '<stop offset="1" stop-color="#0c3b2e" stop-opacity="0"/></radialGradient>'
      + '</defs>';

    var orbits = '<g class="ev3-orbits">'
      + '<ellipse cx="540" cy="400" rx="486" ry="366" class="ev3-orbit o1" transform="rotate(-8 540 400)"/>'
      + '<ellipse cx="540" cy="400" rx="420" ry="318" class="ev3-orbit o2" transform="rotate(11 540 400)"/>'
      + '<ellipse cx="540" cy="400" rx="352" ry="272" class="ev3-orbit o3"/>'
      + '<g class="ev3-spin s1"><ellipse cx="540" cy="400" rx="486" ry="366" transform="rotate(-8 540 400)" class="ev3-comet c1"/></g>'
      + '<g class="ev3-spin s2"><ellipse cx="540" cy="400" rx="420" ry="318" transform="rotate(11 540 400)" class="ev3-comet c2"/></g>'
      + '</g>';

    /* 51 颗星火：按 生效/待生效/缺配置/未启用 实际数量落在三条星轨上 */
    var seedHtml = '';
    var total = counts.on + counts.wait + counts.red + counts.off;
    if (total > 0) {
      var rings = [{ rx: 500, ry: 378, rot: -8 }, { rx: 434, ry: 328, rot: 11 }, { rx: 368, ry: 282, rot: 0 }];
      var pal = { on: ['#79f0c4', 2.3, .92], wait: ['#ffc56e', 2.0, .86], red: ['#ff8495', 2.0, .86], off: ['#66748f', 1.5, .55] };
      var offs = { on: 0, wait: 7, red: 19, off: 31 };
      ['on', 'wait', 'red', 'off'].forEach(function (st) {
        var n = counts[st], c = pal[st];
        for (var k = 0; k < n; k++) {
          var pos = (offs[st] + k * 19) % total;
          var ring = rings[pos % 3];
          var ang = (pos / total) * Math.PI * 2 + (pos % 3) * 0.21;
          var rot = ring.rot * Math.PI / 180, ca = Math.cos(rot), sa = Math.sin(rot);
          var ex = ring.rx * Math.cos(ang), ey = ring.ry * Math.sin(ang);
          var X = cx + ex * ca - ey * sa, Y = cy + ex * sa + ey * ca;
          seedHtml += '<circle class="ev3-seed" cx="' + f1(X) + '" cy="' + f1(Y) + '" r="' + c[1] + '" fill="' + c[0] + '" opacity="' + c[2] + '" style="animation-delay:-' + (k * 0.37).toFixed(2) + 's"/>';
        }
      });
    }

    var heartAura = '<circle cx="540" cy="765" r="215" fill="url(#ev3HeartAura)"/>';

    var trunkD = 'M 510 838 C 506 866, 492 890, 462 912 C 440 928, 410 938, 372 942 C 400 948, 438 950, 470 944 C 486 950, 508 952, 530 952 L 550 952 C 572 952, 594 950, 610 944 C 642 950, 680 948, 708 942 C 670 938, 640 928, 618 912 C 588 890, 574 866, 570 838 Z';
    var trunk = '<g class="ev3-trunk" transform="translate(0 -7)">'
      + '<path class="ev3-trunk-glow" d="' + trunkD + '"/>'
      + '<path class="ev3-trunk-body" d="' + trunkD + '"/>'
      + '<g class="ev3-sap">'
      + '<path d="M 528 950 C 538 908, 534 880, 538 842"/>'
      + '<path d="M 552 950 C 546 910, 552 878, 546 842"/>'
      + '<path d="M 508 944 C 494 914, 512 892, 520 868 C 524 856, 526 848, 528 842"/>'
      + '<path d="M 572 944 C 590 916, 570 892, 560 870 C 556 858, 554 850, 552 842"/>'
      + '</g>'
      + '<g class="ev3-roots">'
      + '<path d="M 492 918 C 452 932, 410 940, 356 944 C 340 945, 326 948, 314 952"/>'
      + '<path d="M 486 932 C 448 942, 414 948, 380 950"/>'
      + '<path d="M 470 906 C 436 916, 394 926, 330 934 C 312 936, 298 940, 286 946"/>'
      + '<path d="M 588 918 C 628 932, 670 940, 724 944 C 740 945, 754 948, 766 952"/>'
      + '<path d="M 594 932 C 632 942, 666 948, 700 950"/>'
      + '<path d="M 610 906 C 644 916, 686 926, 750 934 C 768 936, 782 940, 794 946"/>'
      + '</g>'
      + '<g class="ev3-spiral">'
      + '<path d="M 514 946 C 492 920, 574 906, 540 880 C 522 866, 560 856, 548 840"/>'
      + '<path d="M 566 946 C 588 922, 510 906, 540 882 C 556 870, 524 858, 536 842"/>'
      + '</g>'
      + '</g>';

    var branches = '';
    order.forEach(function (cat, idx) {
      var n = TREE_NODES[cat]; if (!n) return;
      var acc = TREE_ACC[cat] || [240, 195, 107];
      var accStr = 'rgb(' + acc.join(',') + ')';
      var dx = n.x - TREE_HEART.x, dy = n.y - TREE_HEART.y;
      var L = Math.sqrt(dx * dx + dy * dy) || 1;
      var ux = dx / L, uy = dy / L, px = -uy, py = ux;
      var S = { x: TREE_HEART.x + ux * (TREE_HEART.r + 4), y: TREE_HEART.y + uy * (TREE_HEART.r + 4) };
      var E = { x: n.x - ux * 109, y: n.y - uy * 109 };
      var span = Math.sqrt((E.x - S.x) * (E.x - S.x) + (E.y - S.y) * (E.y - S.y));
      var bend = Math.min(60, span * 0.56) * ((idx % 2) ? -1 : 1);
      var c1 = { x: S.x + ux * span * 0.3 + px * bend, y: S.y + uy * span * 0.3 + py * bend };
      var c2 = { x: E.x - ux * span * 0.28 + px * bend * 0.8, y: E.y - uy * span * 0.28 + py * bend * 0.8 };
      var d = 'M ' + f1(S.x) + ' ' + f1(S.y) + ' C ' + f1(c1.x) + ' ' + f1(c1.y) + ' ' + f1(c2.x) + ' ' + f1(c2.y) + ' ' + f1(E.x) + ' ' + f1(E.y);
      var buds = '';
      [0.34, 0.56, 0.77].forEach(function (t, i) {
        var p = cubicAt(t, S, c1, c2, E);
        buds += '<circle class="ev3-bud" cx="' + f1(p.x) + '" cy="' + f1(p.y) + '" r="' + (2.9 - i * 0.5) + '" fill="' + accStr + '" style="animation-delay:-' + (idx * 0.4 + i * 0.55).toFixed(2) + 's"/>';
      });
      branches += '<g class="ev3-branch" data-cat="' + cat + '">'
        + '<path class="ev3-br-glow" d="' + d + '" stroke="' + accStr + '"/>'
        + '<path class="ev3-br-main" d="' + d + '"/>'
        + '<path class="ev3-br-flow" d="' + d + '" stroke="' + accStr + '" style="animation-delay:-' + (idx * 0.55).toFixed(2) + 's"/>'
        + buds + '</g>';
    });

    var dust = '';
    for (var i = 0; i < 30; i++) {
      var dxp = 36 + rnd(i * 3 + 1) * 1008, dyp = 34 + rnd(i * 7 + 5) * 760, rr = rnd(i * 11 + 2);
      dust += '<circle class="ev3-dust" cx="' + f1(dxp) + '" cy="' + f1(dyp) + '" r="' + (0.7 + rr * 1.1).toFixed(2) + '" style="animation-delay:-' + (rr * 4).toFixed(2) + 's;opacity:' + (0.22 + rr * 0.34).toFixed(2) + '"/>';
    }

    return defs + orbits + seedHtml + heartAura + trunk + branches + grassMarkup() + dust;
  }

  function ensureTreeArt(cols, order, counts) {
    var sig = order.join(',') + '|' + counts.on + '/' + counts.wait + '/' + counts.red + '/' + counts.off;
    var svg = null, kids = cols.children;
    for (var i = 0; i < kids.length; i++) if (kids[i].classList && kids[i].classList.contains('ev3-treeart')) { svg = kids[i]; break; }
    if (svg && svg.getAttribute('data-sig') === sig) return;
    if (!svg) {
      svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      svg.setAttribute('class', 'ev3-treeart');
      svg.setAttribute('viewBox', '0 0 1080 950');
      svg.setAttribute('preserveAspectRatio', 'none');
      svg.setAttribute('aria-hidden', 'true');
      cols.insertBefore(svg, cols.firstChild);
    }
    svg.setAttribute('data-sig', sig);
    svg.innerHTML = treeSvgMarkup(order, counts);
  }

  function ensureHeart(cols, selAll, view, totalRows, totalOn) {
    var heart = null, kids = cols.children;
    for (var i = 0; i < kids.length; i++) if (kids[i].classList && kids[i].classList.contains('ev3-heart')) { heart = kids[i]; break; }
    if (!heart) {
      heart = document.createElement('button');
      heart.type = 'button';
      heart.className = 'ev3-heart';
      heart.setAttribute('data-ev3-all', '1');
      heart.setAttribute('aria-haspopup', 'dialog');
      heart.innerHTML = '<span class="ev3-halo" aria-hidden="true"></span>'
        + '<svg class="ev3-h-ico" viewBox="0 0 40 40" aria-hidden="true"><circle cx="20" cy="20" r="15.5" fill="none" stroke="currentColor" stroke-opacity=".5" stroke-width="1" stroke-dasharray="2 4"/><path d="M20 7.5l3 9.5 9.5 3-9.5 3-3 9.5-3-9.5L7.5 20l9.5-3z" fill="currentColor" fill-opacity=".18" stroke="currentColor" stroke-width="1.3" stroke-linejoin="round"/><circle cx="20" cy="20" r="2.1" fill="currentColor"/></svg>'
        + '<span class="ev3-heart-t"></span><span class="ev3-heart-s"></span>';
      cols.appendChild(heart);
    }
    var t, sub, aria;
    if (!selAll) {
      t = '全部展开'; sub = '7 板块 · ' + totalRows + ' 项';
      aria = '展开全部板块的活动明细弹窗';
    } else if (view === 'set') {
      t = '收起弹窗'; sub = '总控 · 专属配置';
      aria = '当前为全部板块的详细设置，再次点击收起弹窗';
    } else {
      t = '全部明细'; sub = '再点 · 详细设置';
      aria = '已展开全部 ' + totalRows + ' 项明细，再次点击进入详细设置';
    }
    setText(heart.querySelector('.ev3-heart-t'), t);
    setText(heart.querySelector('.ev3-heart-s'), sub);
    heart.setAttribute('aria-expanded', selAll ? 'true' : 'false');
    heart.setAttribute('aria-label', aria);
    heart.setAttribute('title', aria);
    if (heart.getAttribute('data-ev3-on') !== (selAll ? '1' : '0')) heart.setAttribute('data-ev3-on', selAll ? '1' : '0');
    var stg = selAll ? (view === 'set' ? 'set' : 'sheet') : '';
    if ((heart.getAttribute('data-ev3-stage') || '') !== stg) { if (stg) heart.setAttribute('data-ev3-stage', stg); else heart.removeAttribute('data-ev3-stage'); }
  }

  function buildSheet(root, wrap, byCat, order, display, fs) {
    var oldSheet = wrap.querySelector('.ev3-sheet');
    /* 1) 收出各板块的活动行节点：优先面板里新渲染的，其次旧明细表里已有的（节点搬家不丢） */
    var pools = {}, stats = {}, totalRows = 0, totalOn = 0;
    order.forEach(function (cat) {
      var p = byCat[cat], rows = [], kids = p.children, i;
      for (i = 0; i < kids.length; i++) {
        var k = kids[i];
        if (k.classList && (k.classList.contains('ev2-row') || k.classList.contains('ev2-detail'))) rows.push(k);
      }
      if (!rows.length && oldSheet) {
        var oldSec = oldSheet.querySelector('.ev3-sec[data-cat="' + cat + '"] .ev3-sec-rows');
        /* 从旧明细表取出节点（必须同时摘下来，否则死循环）；s280：只认领活动行与详解，核心/灵脉装饰留给新段重建；
           s283：成长板块的行/详解嵌在 .ev3-ring 画环里，要连画环里的节点一起收，旧画环就地清掉 */
        if (oldSec) {
          var oldPick = oldSec.querySelectorAll('.ev2-row, .ev2-detail');
          for (var oi = 0; oi < oldPick.length; oi++) {
            var oldCh = oldPick[oi];
            if (oldCh.parentNode) oldCh.parentNode.removeChild(oldCh);
            rows.push(oldCh);
          }
          var oldRings = oldSec.querySelectorAll('.ev3-ring');
          for (var ori = 0; ori < oldRings.length; ori++) {
            if (oldRings[ori].parentNode) oldRings[ori].parentNode.removeChild(oldRings[ori]);
          }
        }
      }
      pools[cat] = rows;
      var rn = 0;
      rows.forEach(function (r) { if (r.classList.contains('ev2-row')) rn++; });
      var rt = p.querySelector('.ev2-ph .rt');
      var m = String((rt && rt.textContent) || '').match(/(\d+)\s*\/\s*(\d+)/);
      stats[cat] = { rows: rn, on: m ? Number(m[1]) : 0, total: m ? Number(m[2]) : rn };
      totalRows += rn; totalOn += stats[cat].on;
    });

    /* 2) 页签 */
    var tabs = '<button type="button" class="ev3-tab ev3-tab-all' + (display === 'all' ? ' on' : '') + '" data-ev3-tab="all" role="tab" aria-selected="' + (display === 'all') + '"><span class="star" aria-hidden="true">✦</span>全部<b>' + totalRows + '</b></button>';
    order.forEach(function (cat) {
      var mm = modInfo(cat), st = stats[cat];
      tabs += '<button type="button" class="ev3-tab' + (display === cat ? ' on' : '') + '" data-ev3-tab="' + cat + '" data-cat="' + cat + '" role="tab" aria-selected="' + (display === cat) + '"><i aria-hidden="true"></i>' + escHtml(mm.name) + '<b>' + st.rows + '</b></button>';
    });

    /* 3) 明细页头 */
    var head;
    if (display === 'all') {
      head = '<div class="ev3-sh-id"><button type="button" class="ev3-sh-thumb ev3-sh-allico" data-ev3-entry="1" title="再点进入详细设置" aria-label="再点进入详细设置">✦</button>'
        + '<div><div class="ev3-sh-nm">全部板块<em>' + totalRows + ' 项活动 · ' + totalOn + ' 生效 · ' + order.length + ' 个模块并列</em></div>'
        + '<div class="ev3-sh-desc">' + (fs.active ? '筛选命中结果已自动展开；清空搜索 / 状态筛选后回到各板块独立视图' : '7 个模块并列展示 · 按模块分组列出活动，点任意活动卡进入「详细设置」，开关走卡片右侧') + '</div></div></div>';
    } else {
      var mm = modInfo(display), st = stats[display] || { rows: 0, on: 0, total: 0 };
      head = '<div class="ev3-sh-id"><button type="button" class="ev3-sh-thumb" data-ev3-entry="1" title="再点进入详细设置" aria-label="再点进入详细设置"><img src="' + escHtml(mm.img) + '" alt=""></button>'
        + '<div><div class="ev3-sh-nm">' + escHtml(mm.name) + '<em>' + st.rows + ' 项活动 · ' + st.on + ' 生效</em></div>'
        + '<div class="ev3-sh-desc">' + escHtml(mm.desc) + '</div></div></div>';
    }

    /* 4) 各板块明细段（全部构造，非当前选中段 hidden —— 行节点始终有家可归）
       s280：段内改为「模块星阵」：一枚板块核心插画 + 灵脉 SVG + 行卡片（阵型由 CSS 按 data-cat 排） */
    var secHtml = '';
    order.forEach(function (cat) {
      var mm = modInfo(cat), st = stats[cat];
      var show = display === 'all' || display === cat;
      var pct = st.total > 0 ? Math.round(st.on * 100 / st.total) : 0;
      var sigUri = 'data:image/svg+xml,' + encodeURIComponent(sigilSvg(cat));
      secHtml += '<section class="ev3-sec" data-cat="' + cat + '"' + (show ? '' : ' hidden') + '>'
        + '<header class="ev3-sec-hd" data-idx="' + (ROMAN[order.indexOf(cat)] || '') + '" data-sigil="' + cat + '">'
        + '<span class="ev3-sec-art"><img src="' + escHtml(mm.img) + '" alt="" loading="lazy"></span>'
        + '<div class="ev3-sec-t"><h4>' + escHtml(mm.name) + '<em>' + st.rows + ' 项活动 · ' + st.on + ' 生效</em></h4><p>' + escHtml(mm.desc) + '</p></div>'
        + '<span class="ev3-sec-gauge" aria-hidden="true"><i style="width:' + pct + '%"></i></span>'
        + '<span class="ev3-sec-sigil" aria-hidden="true">' + sigilSvg(cat) + '</span>'
        + '</header>'
        + '<div class="ev3-sec-rows" style="--sig:url(&quot;' + sigUri + '&quot;)">'
        + modCoreHtml(cat, st, mm)
        + '<svg class="ev3-mod-vines" aria-hidden="true" focusable="false"></svg>'
        + '</div>'
        + '</section>';
    });

    wrap.innerHTML = '<div class="ev3-sheet" data-mode="' + escHtml(display) + '" data-cat="' + (display === 'all' ? 'all' : escHtml(display)) + '">'
      + '<div class="ev3-sh"><div class="ev3-tabs" role="tablist" aria-label="活动板块">' + tabs + '</div>'
      + '<div class="ev3-sh-row">' + head
      + '<div class="ev3-sh-ops"><div class="ev3-steps" role="group" aria-label="弹窗层级">'
      + '<button type="button" class="ev3-step" data-ev3-step="sheet"><i>1</i>活动明细</button>'
      + '<span class="ev3-step-link" aria-hidden="true"></span>'
      + '<button type="button" class="ev3-step" data-ev3-step="set"><i>2</i>详细设置</button></div>'
      + '<button type="button" class="ev3-close" data-ev3-close aria-label="收起弹窗">收起 ✕</button></div>'
      + '</div>'
      + '<div class="ev3-rule" aria-hidden="true"><i></i><span class="ev3-rule-x">' + CROSS_SVG + '</span><i></i></div>'
      + '</div>'
      + '<div class="ev3-sheet-body"></div>'
      + '</div>';

    var sheet = wrap.firstChild;
    var bodyEl = sheet.querySelector('.ev3-sheet-body');
    if (!order.length) {
      bodyEl.innerHTML = '<div class="ev3-empty">没有匹配的活动（试试清空搜索或切换状态筛选）</div>';
    } else {
      var holder = document.createElement('div');
      holder.innerHTML = secHtml;
      order.forEach(function (cat) {
        var rowsEl = holder.querySelector('.ev3-sec[data-cat="' + cat + '"] .ev3-sec-rows');
        if (!rowsEl) return;
        pools[cat].forEach(function (r) { rowsEl.appendChild(r); });
      });
      while (holder.firstChild) bodyEl.appendChild(holder.firstChild);
      try { dressGrowth(sheet); } catch (eG) { /* ignore */ }
    }
    return sheet;
  }

  /* s297 / EV3-STARFOUNTAIN：掉落装备「八星叠泉」—— 超宽整幅星泉插画版（仿《七叠星泉》图版）
     底图 ev2_img/drop_star_fountain_wide.jpg（3000×1000，3:1 超宽：2350 原画 + 两侧星空/四角金饰延展）；
     FNT_SLOTS 按 3456×1152 源画幅实测（%）：l/t/w/h = 泉碗外框（热点），il/it/iw/ih = 碗内小世界椭圆（虚景罩）；
     画幅在弹窗可用区内一屏铺满：清晰原画整幅等比居中（不裁切不变形），四周由同画柔焦星夜补满；
     8 张活动卡叠回各泉碗：碗内小世界磨成虚景（backdrop blur），#id 名称 / 状态 / 开关做进碗里。 */
  var FNT_ART = { w: 3456, h: 1152 };
  /* s300：碗内虚景罩改回「只罩原碗玻璃世界内沿」（逐碗实测内沿椭圆：6 碗阈值射线拟合 + 金麦/晨曦手量叠图校验），
     碗沿鎏金与底座保持原画清晰；模块文字/状态/开关按内沿椭圆中心落座碗内 */
  var FNT_SLOTS = [
    { l: 15.95, t: 51.25, w: 7.85, h: 16.35, il: 16.24, it: 50.89, iw: 7.30, ih: 13.09 },  /* 0 雪境泉（最左） */
    { l: 23.88, t: 40.40, w: 7.50, h: 18.00, il: 24.06, it: 39.78, iw: 7.20, ih: 13.05 },  /* 1 玫瑰园 */
    { l: 31.90, t: 31.50, w: 7.75, h: 17.80, il: 32.12, it: 30.86, iw: 7.14, ih: 13.61 },  /* 2 星夜银河 */
    { l: 40.10, t: 24.65, w: 7.95, h: 18.80, il: 40.46, it: 24.65, iw: 7.23, ih: 12.97 },  /* 3 金麦田（顶左） */
    { l: 50.87, t: 24.80, w: 7.66, h: 20.20, il: 51.08, it: 24.93, iw: 7.26, ih: 13.53 },  /* 4 月湖（顶右） */
    { l: 59.12, t: 32.77, w: 8.05, h: 15.73, il: 59.59, it: 31.35, iw: 7.11, ih: 13.42 },  /* 5 翡翠林 */
    { l: 67.58, t: 40.23, w: 7.62, h: 16.74, il: 67.92, it: 40.68, iw: 6.97, ih: 11.60 },  /* 6 晨曦霞 */
    { l: 75.23, t: 52.20, w: 7.70, h: 15.30, il: 75.54, it: 51.01, iw: 7.27, ih: 13.08 }   /* 7 碧海（最右） */
  ];
  function layoutFountain(sheet) {
    if (!sheet) return;
    var secs = sheet.querySelectorAll('.ev3-sec[data-cat="drop"]');
    for (var s = 0; s < secs.length; s++) {
      var sec = secs[s];
      if (sec.hidden || sec.offsetParent === null) continue;
      var field = sec.querySelector('.ev3-sec-rows');
      if (!field) continue;
      var dlg = sec.closest ? sec.closest('.ev3-dlg') : null;
      var rows = [], kids = field.children, i;
      for (i = 0; i < kids.length; i++) if (kids[i].classList && kids[i].classList.contains('ev2-row')) rows.push(kids[i]);
      var contEl = field.parentElement;
      var contW = contEl ? contEl.clientWidth : field.clientWidth;
      var narrow = (dlg && dlg.getAttribute('data-narrow') === '2') || (contW && contW < 760);
      if (narrow || rows.length !== 8) {
        for (i = 0; i < rows.length; i++) {
          var cr = rows[i];
          cr.style.position = ''; cr.style.left = ''; cr.style.top = ''; cr.style.width = ''; cr.style.height = '';
          cr.removeAttribute('data-fnt-i');
          cr.removeAttribute('data-fnt-long');
          cr.style.removeProperty('--fnt-bl'); cr.style.removeProperty('--fnt-br');
          cr.style.removeProperty('--fnt-bt'); cr.style.removeProperty('--fnt-bb');
          cr.style.removeProperty('--fnt-pt'); cr.style.removeProperty('--fnt-pb');
          cr.style.removeProperty('--fnt-pl'); cr.style.removeProperty('--fnt-pr');
          var cn = cr.querySelector('.ev2-name'); if (cn) { cn.style.fontSize = ''; cn.style.letterSpacing = ''; }
          var cc = cr.querySelector('.ev2-chip'); if (cc) cc.style.fontSize = '';
        }
        field.setAttribute('data-fnt', 'off');
        field.removeAttribute('data-fnt-sig');
        field.style.width = '';
        field.style.height = '';
        continue;
      }
      field.setAttribute('data-fnt', 'on');
      /* 可用区 = 弹窗内容层去掉页头与底部画框留边（12px 内边距 + 4px 余量）；一屏放下、内部零滚动 */
      var bodyEl = field.closest ? field.closest('.ev3-dlg-body') : null;
      var availH = 0;
      if (bodyEl) {
        var br = bodyEl.getBoundingClientRect();
        var fTopIn = field.getBoundingClientRect().top - br.top + bodyEl.scrollTop;
        availH = bodyEl.clientHeight - fTopIn - 16;
      }
      if (!(contW > 200)) contW = field.clientWidth;
      if (!(availH > 120)) availH = contW * FNT_ART.h / FNT_ART.w;
      availH = Math.round(availH);
      var fw = Math.round(contW) + 'px', fh = availH + 'px';
      if (field.style.width !== fw) field.style.width = fw;
      if (field.style.height !== fh) field.style.height = fh;
      /* 清晰原画按 contain 居中铺在可用区（CSS ::before）；这里把 8 只碗从源画幅百分比换算到可用区百分比 */
      var scale = Math.min(contW / FNT_ART.w, availH / FNT_ART.h);
      var offX = (contW - FNT_ART.w * scale) / 2, offY = (availH - FNT_ART.h * scale) / 2;
      for (i = 0; i < 8; i++) {
        var r = rows[i], sl = FNT_SLOTS[i];
        if (r.style.position !== 'absolute') r.style.position = 'absolute';
        var ls = ((sl.l / 100 * FNT_ART.w * scale + offX) / contW * 100).toFixed(2) + '%';
        var ts = ((sl.t / 100 * FNT_ART.h * scale + offY) / availH * 100).toFixed(2) + '%';
        var ws = (sl.w / 100 * FNT_ART.w * scale / contW * 100).toFixed(2) + '%';
        var hs = (sl.h / 100 * FNT_ART.h * scale / availH * 100).toFixed(2) + '%';
        if (r.style.left !== ls) r.style.left = ls;
        if (r.style.top !== ts) r.style.top = ts;
        if (r.style.width !== ws) r.style.width = ws;
        if (r.style.height !== hs) r.style.height = hs;
        if (r.getAttribute('data-fnt-i') !== String(i)) r.setAttribute('data-fnt-i', String(i));
        /* 碗内虚景罩：相对本卡的百分比内缩（左/右按卡宽，上/下按卡高） */
        r.style.setProperty('--fnt-bl', ((sl.il - sl.l) / sl.w * 100).toFixed(1) + '%');
        r.style.setProperty('--fnt-br', (((sl.l + sl.w) - (sl.il + sl.iw)) / sl.w * 100).toFixed(1) + '%');
        r.style.setProperty('--fnt-bt', ((sl.it - sl.t) / sl.h * 100).toFixed(1) + '%');
        r.style.setProperty('--fnt-bb', (((sl.t + sl.h) - (sl.it + sl.ih)) / sl.h * 100).toFixed(1) + '%');
        /* 文字块居中落在碗内椭圆里：按内沿椭圆中心换算上下/左右非负内边距（cqw = 板块宽 1%） */
        var boxHcqw = sl.h / 100 * FNT_ART.h * scale / contW * 100;
        var boxWcqw = sl.w / 100 * FNT_ART.w * scale / contW * 100;
        var cyFrac = ((sl.it + sl.ih / 2) - sl.t) / sl.h;
        var slack = 2 * cyFrac - 1;
        r.style.setProperty('--fnt-pt', (slack >= 0 ? slack * boxHcqw : 0).toFixed(2) + 'cqw');
        r.style.setProperty('--fnt-pb', (slack < 0 ? -slack * boxHcqw : 0).toFixed(2) + 'cqw');
        r.style.setProperty('--fnt-pl', ((sl.il - sl.l) / sl.w * boxWcqw + 0.12).toFixed(2) + 'cqw');
        r.style.setProperty('--fnt-pr', (((sl.l + sl.w) - (sl.il + sl.iw)) / sl.w * boxWcqw + 0.12).toFixed(2) + 'cqw');
        /* 长活动名（≥8 字）略缩字号，尽量在碗里完整显示 */
        var nmEl = r.querySelector('.ev2-name');
        if (nmEl) {
          var idEl = nmEl.querySelector('.id');
          var pure = (nmEl.textContent || '').replace(idEl ? idEl.textContent : '', '').trim();
          if (pure.length >= 8) r.setAttribute('data-fnt-long', '1'); else r.removeAttribute('data-fnt-long');
          /* 名称自适应：从基准字号逐级缩小，尽量在碗口内完整显示（极限仍由 CSS 省略号兜底） */
          nmEl.style.fontSize = '';
          var rcs = getComputedStyle(r);
          var availW = r.clientWidth - parseFloat(rcs.paddingLeft || 0) - parseFloat(rcs.paddingRight || 0);
          var nfs = parseFloat(getComputedStyle(nmEl).fontSize) || 10;
          var nguard = 0;
          if (availW > 20) {
            while (nmEl.scrollWidth > nmEl.clientWidth + 0.5 && nfs > 6.2 && nguard++ < 24) {
              nfs -= 0.4;
              nmEl.style.fontSize = nfs.toFixed(1) + 'px';
            }
          }
          /* 状态标签自适应：被碗宽挤到省略时略缩字号 */
          var chipEl = r.querySelector('.ev2-chip');
          if (chipEl) {
            chipEl.style.fontSize = '';
            var cfs = parseFloat(getComputedStyle(chipEl).fontSize) || 8;
            var cguard = 0;
            while (chipEl.scrollWidth > chipEl.clientWidth + 0.5 && cfs > 5.8 && cguard++ < 12) {
              cfs -= 0.3;
              chipEl.style.fontSize = cfs.toFixed(1) + 'px';
            }
          }
        }
      }
      field.setAttribute('data-fnt-sig', 'art8');
    }
  }

  /* s299s / EV7-BUTTERFLY：社交组队「蝶衣星图」双蝶八翼（整蝶彩窗 + 四翼轮廓卡）—— 一只蝴蝶四翅（上左/上右/下左/下右），
     两只 = 八翼承载 8 个社交活动卡；每翼按整片翅膀外框定位（轮廓裁剪 + 贴翼描金玻璃罩），文字牌落在各自圆窗处；背景场整幅铺满星云。 */
  var BFY_WINGS = [
    { key: 'ul', l: 4.9316, t: 13.7207, w: 44.0918, h: 38.5742 },  /* 上左翼精确轮廓（蓝月雪林） */
    { key: 'ur', l: 49.7559, t: 13.7207, w: 45.3125, h: 38.6719 }, /* 上右翼精确轮廓（紫霞城堡） */
    { key: 'll', l: 13.8184, t: 47.9492, w: 35.9863, h: 43.2617 }, /* 下左翼精确轮廓（翡翠林泉） */
    { key: 'lr', l: 50.2441, t: 47.9492, w: 35.791, h: 43.2129 }   /* 下右翼精确轮廓（金麦暖阳） */
  ];
  var BFY_MIN_W = 860;
  function resetBfyRow(r) {
    if (!r) return;
    r.style.position = ''; r.style.left = ''; r.style.top = ''; r.style.width = ''; r.style.height = '';
    var nm = r.querySelector('.ev2-name'); if (nm) nm.style.fontSize = '';
    var on = r.querySelector('.ev2-one'); if (on) on.style.fontSize = '';
    var ch = r.querySelector('.ev2-chip'); if (ch) ch.style.fontSize = '';
    r.removeAttribute('data-bf-wing'); r.removeAttribute('data-bfly-i');
  }
  function layoutButterflies(sheet) {
    if (!sheet) return;
    var secs = sheet.querySelectorAll('.ev3-sec[data-cat="social"]');
    for (var s = 0; s < secs.length; s++) {
      var sec = secs[s];
      if (sec.hidden || sec.offsetParent === null) continue;
      var field = sec.querySelector('.ev3-sec-rows');
      if (!field) continue;
      var rows = [].slice.call(field.querySelectorAll('.ev2-row'));
      var b0 = field.querySelector(':scope > .ev3-bfly[data-bfly="0"]');
      var b1 = field.querySelector(':scope > .ev3-bfly[data-bfly="1"]');
      var dlg = sec.closest ? sec.closest('.ev3-dlg') : null;
      var contEl = field.parentElement;
      var contW = contEl ? contEl.clientWidth : field.clientWidth;
      var narrow = (dlg && dlg.getAttribute('data-narrow') === '2') || !(contW >= BFY_MIN_W);
      if (narrow || rows.length !== 8) {
        if (field.getAttribute('data-bf') === 'on' || b0 || b1) {
          var core = field.querySelector(':scope > .ev3-mod-core');
          for (var ri = 0; ri < rows.length; ri++) {
            var rr = rows[ri];
            resetBfyRow(rr);
            if (rr.parentNode !== field) { if (core) field.insertBefore(rr, core); else field.appendChild(rr); }
          }
          if (b0 && b0.parentNode) b0.parentNode.removeChild(b0);
          if (b1 && b1.parentNode) b1.parentNode.removeChild(b1);
          field.setAttribute('data-bf', 'off');
          field.style.removeProperty('--bf-s');
          field.style.removeProperty('--bf-h');
          field.style.removeProperty('--bf-gap');
        }
        continue;
      }
      if (!b0) { b0 = document.createElement('div'); b0.className = 'ev3-bfly'; b0.setAttribute('data-bfly', '0'); field.appendChild(b0); }
      if (!b1) { b1 = document.createElement('div'); b1.className = 'ev3-bfly'; b1.setAttribute('data-bfly', '1'); field.appendChild(b1); }
      for (var i = 0; i < 8; i++) {
        var r = rows[i], target = i < 4 ? b0 : b1, wg = BFY_WINGS[i % 4];
        if (r.parentNode !== target) target.appendChild(r);
        if (r.getAttribute('data-bf-wing') !== wg.key) r.setAttribute('data-bf-wing', wg.key);
        if (r.style.position !== 'absolute') r.style.position = 'absolute';
        var ls = wg.l + '%', ts = wg.t + '%', ws = wg.w + '%', hs = wg.h + '%';
        if (r.style.left !== ls) r.style.left = ls;
        if (r.style.top !== ts) r.style.top = ts;
        if (r.style.width !== ws) r.style.width = ws;
        if (r.style.height !== hs) r.style.height = hs;
      }
      field.setAttribute('data-bf', 'on');
    }
  }
  function fitSocialButterflies(modal) {
    if (!modal) return;
    var sheet = modal.querySelector('.ev3-sheet');
    if (!sheet || sheet.offsetParent === null) return;
    var sec = sheet.querySelector('.ev3-sec[data-cat="social"]');
    var field = sec && sec.querySelector('.ev3-sec-rows');
    if (!field) return;
    if (field.getAttribute('data-bf') !== 'on') {
      field.style.removeProperty('--bf-s'); field.style.removeProperty('--bf-h'); field.style.removeProperty('--bf-gap');
      return;
    }
    var body = modal.querySelector('.ev3-dlg-body');
    if (!body) return;
    var br = body.getBoundingClientRect();
    var fr = field.getBoundingClientRect();
    var topIn = fr.top - br.top + body.scrollTop;
    var avail = Math.floor(body.clientHeight - topIn - 8);
    if (!(avail > 120)) avail = 420;
    var fw = field.clientWidth || 1200;
    var gap = Math.max(20, Math.min(90, Math.round(fw * 0.03)));
    var H = Math.max(220, avail);
    var S = Math.max(200, Math.min(H, Math.floor((fw - gap) / 2)));
    field.style.setProperty('--bf-gap', gap + 'px');
    field.style.setProperty('--bf-h', H + 'px');
    field.style.setProperty('--bf-s', S + 'px');
    var over = body.scrollHeight - body.clientHeight;
    if (over > 0) {
      H = Math.max(200, H - over - 2);
      S = Math.max(200, Math.min(H, Math.floor((fw - gap) / 2)));
      field.style.setProperty('--bf-h', H + 'px');
      field.style.setProperty('--bf-s', S + 'px');
    }
  }

  /* s297：星泉改走插画底图后，灵脉 SVG 不再画手绘弧线 / 珠串 / 星芒（清空并记幂等签名） */
  function clearStarFountain(svg) {
    if (!svg) return;
    if (svg.getAttribute('data-sig') !== 'art8') { svg.innerHTML = ''; svg.setAttribute('data-sig', 'art8'); }
  }

  /* s280：模块灵脉 —— 量出板块核心与各卡片位置，画发光枝脉把模块连成十字 / 星阵 */
  var _vineRaf = 0;
  function paintModuleField(sheet) {
    if (!sheet || !document.contains(sheet)) return;
    try { layoutFountain(sheet); } catch (eFnt) { /* s294：叠泉分层 */ }
    try { layoutButterflies(sheet); } catch (eBfy) { /* s299：社交双蝶八翼 */ }
    try { dressGrowth(sheet); } catch (eG) { /* ignore */ }
    try { dressLanterns(sheet); } catch (eL) { /* ignore */ }
    var secs = sheet.querySelectorAll('.ev3-sec');
    for (var s = 0; s < secs.length; s++) {
      var sec = secs[s];
      if (sec.hidden || sec.offsetParent === null) continue;
      if (sec.getAttribute('data-cat') === 'growth' || sec.getAttribute('data-cat') === 'cash') continue;
      var field = sec.querySelector('.ev3-sec-rows');
      var core = field && field.querySelector('.ev3-mod-core');
      var svg = field && field.querySelector('.ev3-mod-vines');
      if (!core || !svg) continue;
      if (sec.getAttribute('data-cat') === 'drop') { try { clearStarFountain(svg); } catch (eSF) { /* s297：整幅插画版，不再画手绘弧线 */ } continue; }
      if (sec.getAttribute('data-cat') === 'social' && field.getAttribute('data-bf') === 'on') {
        try { svg.innerHTML = ''; svg.removeAttribute('data-sig'); } catch (eSV) { /* s299：双蝶版不画灵脉 */ }
        continue;
      }
      var fr = field.getBoundingClientRect();
      if (!(fr.width > 10) || !(fr.height > 10)) continue;
      var cr = core.getBoundingClientRect();
      var ccx = cr.left + cr.width / 2 - fr.left, ccy = cr.top + cr.height / 2 - fr.top;
      var rows = field.querySelectorAll(':scope > .ev2-row');
      var out = '', dots = '';
      for (var i = 0; i < rows.length; i++) {
        var rr = rows[i].getBoundingClientRect();
        if (!(rr.width > 4) || !(rr.height > 4)) continue;
        var rl = rr.left - fr.left, rt = rr.top - fr.top, rw = rr.width, rh = rr.height;
        var cx = rl + rw / 2, cy = rt + rh / 2;
        var dx = ccx - cx, dy = ccy - cy, ax, ay, horiz;
        if (Math.abs(dx) * rh > Math.abs(dy) * rw) { horiz = true; ax = dx > 0 ? rl + rw : rl; ay = cy; }
        else { horiz = false; ax = cx; ay = dy > 0 ? rt + rh : rt; }
        var vx = ax - ccx, vy = ay - ccy, vl = Math.sqrt(vx * vx + vy * vy) || 1;
        var ux = vx / vl, uy = vy / vl;
        var ex = Math.max(0.001, Math.abs(ux)), ey = Math.max(0.001, Math.abs(uy));
        var reach = Math.min((cr.width / 2) / ex, (cr.height / 2) / ey) - 3;
        if (!(reach > 0)) reach = Math.min(cr.width, cr.height) * 0.3;
        var sx = ccx + ux * reach, sy = ccy + uy * reach;
        var mx = horiz ? ax : sx, my = horiz ? sy : ay;
        var d = 'M' + f1(sx) + ' ' + f1(sy) + ' C' + f1(mx) + ' ' + f1(my) + ' ' + f1(mx) + ' ' + f1(my) + ' ' + f1(ax) + ' ' + f1(ay);
        out += '<path class="ev3-mod-vine-glow" d="' + d + '"/><path class="ev3-mod-vine" d="' + d + '"/><path class="ev3-mod-vine-flow" d="' + d + '" style="animation-delay:-' + (i * 0.37).toFixed(2) + 's"/>';
        dots += '<circle class="ev3-mod-vine-dot" cx="' + f1(ax) + '" cy="' + f1(ay) + '" r="2.3"/>';
      }
      var vw = Math.round(fr.width), vh = Math.round(fr.height);
      var vb = '0 0 ' + vw + ' ' + vh;
      if (svg.getAttribute('viewBox') !== vb) { svg.setAttribute('viewBox', vb); svg.setAttribute('width', vw); svg.setAttribute('height', vh); }
      var html = out + dots;
      if (svg.getAttribute('data-sig') !== html) { svg.innerHTML = html; svg.setAttribute('data-sig', html); }
    }
  }
  function queueVines(sheet) {
    if (_vineRaf) return;
    var run = function () {
      _vineRaf = 0;
      var sh = sheet || document.querySelector('.ev3-modal .ev3-sheet');
      try { paintModuleField(sh); } catch (e) { /* ignore */ }
      try { if (sh && sh.closest) fitGrowthRings(sh.closest('.ev3-modal')); } catch (eR) { /* ignore */ }
      try { if (sh && sh.closest) fitSocialButterflies(sh.closest('.ev3-modal')); } catch (eB) { /* ignore */ }
    };
    _vineRaf = (window.requestAnimationFrame || function (fn) { return setTimeout(fn, 16); })(run);
  }

  /* s275：按视口高度等比缩放整棵灵树 —— 保证进入页面不滚动即可看全 7 枚圆章 + 树心
     舞台本身 1080x950；圆章/枝脉画到约 90.5% 高度处（下方根系渐隐），宽度按此反推 */
  var TREE_FIT = { w: 1080, h: 950, visibleBottom: 0.985, gap: 10, minW: 320 };
  function fitTreeStage(root, cols) {
    if (!root || !cols) return;
    var maxW = root.clientWidth
      - (parseFloat(getComputedStyle(root).paddingLeft) || 0)
      - (parseFloat(getComputedStyle(root).paddingRight) || 0);
    if (!(maxW > 120)) return;
    var rect = cols.getBoundingClientRect();
    var docTop = rect.top + (window.pageYOffset || document.documentElement.scrollTop || 0);
    var vh = window.innerHeight || document.documentElement.clientHeight || 0;
    /* s279 全屏控制台（body.ev3-live）：舞台不越过控制台底边（预留底部内边距 + 草地垂出 12px），整页零滚动 */
    var live = !!(document.body && document.body.classList.contains('ev3-live'));
    var limit = vh, over = 0;
    if (live && root.getBoundingClientRect) {
      var rb = root.getBoundingClientRect();
      var padB = parseFloat(getComputedStyle(root).paddingBottom) || 0;
      if (rb.height > 0) { limit = Math.min(vh, rb.bottom - padB); over = 12; }
    }
    var avail = limit - docTop - TREE_FIT.gap - over;
    var fitW = avail > 0 ? (avail / TREE_FIT.visibleBottom) * (TREE_FIT.w / TREE_FIT.h) : maxW;
    var w = Math.min(maxW, Math.floor(fitW));
    if (w < TREE_FIT.minW) w = Math.min(maxW, TREE_FIT.minW);
    if (w >= maxW - 1) {
      if (cols.style.width) { cols.style.width = ''; cols.style.maxWidth = ''; }
      if (cols.hasAttribute('data-ev3-fit')) cols.removeAttribute('data-ev3-fit');
    } else {
      cols.style.width = w + 'px';
      cols.style.maxWidth = maxW + 'px';
      if (cols.getAttribute('data-ev3-fit') !== '1') cols.setAttribute('data-ev3-fit', '1');
    }
  }

  /* ==========================================================================
     s276 / EV3-MODAL：8 个入口（7 圆章 + 树心）点击 → 自入口圆心「展开」的弹窗
       · 第一次点：板块明细弹窗（活动行照旧搬家进来，开关 / 说明 / 快改参数走原逻辑）
       · 再点同一入口：同一弹窗切到「详细设置」页（原「详细配置」：总闸 / 时段 / 批量 / 说明
         + 专属配置；「活动列表」不再整表铺开，只在「专属配置」里按活动调出原行）
       · 第三次点：收起弹窗；Esc / 收起按钮 / 点树面空白同样收起
       · 弹窗定位始终避开被点的入口，入口 z-index 抬到弹窗之上保持可再点
     ========================================================================== */
  /* s277：弹窗再放大到视口边界 + 右沿「卷轴」可拖动拉伸（右半幅从中轴线向右展开）
     - 左沿固定在视口左留边；穿过树心的中轴线 = 卷轴卷起线（右沿可收到中轴线上）
     - 右沿挂卷轴手柄：右沿在中轴线 ↔ 视口右界之间滑动（默认拉到右界 = 满宽），右侧内容随宽度展开/卷入
     - 拉伸比例存 localStorage（ev3DlgFrac），窗口缩放按比例重算；双击手柄 / End 恢复最大 */
  var DIALOG = { margin: 10, pendant: 40, minW: 720, narrowW: 1040, narrow2W: 820, storeKey: 'ev3DlgFrac' };
  var dlgFrac = -1;
  function readDlgFrac() {
    if (dlgFrac >= 0) return dlgFrac;
    var v = 1;
    try {
      var raw = window.localStorage ? window.localStorage.getItem(DIALOG.storeKey) : null;
      if (raw !== null && raw !== '' && isFinite(Number(raw))) v = Math.max(0, Math.min(1, Number(raw)));
    } catch (e) { /* 无 storage：用默认最大 */ }
    dlgFrac = v;
    return v;
  }
  function writeDlgFrac(v) {
    dlgFrac = Math.max(0, Math.min(1, v));
    try { if (window.localStorage) window.localStorage.setItem(DIALOG.storeKey, String(Math.round(dlgFrac * 1000) / 1000)); } catch (e) { /* ignore */ }
  }
  function dlgAxisX(cols, vw) {
    var r = cols && cols.getBoundingClientRect ? cols.getBoundingClientRect() : null;
    var c = r && r.width > 0 ? r.left + r.width / 2 : vw / 2;
    return Math.round(Math.max(vw * 0.34, Math.min(vw * 0.66, c)));
  }
  function dlgMetrics(cols) {
    var vw = window.innerWidth || document.documentElement.clientWidth || 1280;
    var vh = window.innerHeight || document.documentElement.clientHeight || 800;
    var M = DIALOG.margin;
    var axis = dlgAxisX(cols, vw);
    var left = M, rightMax = vw - M;
    var rightMin = Math.min(rightMax, Math.max(axis, left + 440, Math.min(DIALOG.minW, rightMax - left)));
    rightMin = Math.max(left + 320, Math.min(rightMax, rightMin));
    var maxW = Math.max(300, rightMax - left), minW = Math.max(300, rightMin - left);
    return { vw: vw, vh: vh, M: M, left: left, axis: axis, rightMin: rightMin, rightMax: rightMax, maxW: maxW, minW: minW };
  }
  function dlgWidthFor(frac, mt) {
    return Math.max(mt.minW, Math.min(mt.maxW, Math.round(mt.minW + (mt.maxW - mt.minW) * frac)));
  }
  function modalOf(root) {
    var k = root && root.children ? root.children : [], i;
    for (i = 0; i < k.length; i++) if (k[i].classList && k[i].classList.contains('ev3-modal')) return k[i];
    return null;
  }
  var ROMAN = ['I', 'II', 'III', 'IV', 'V', 'VI', 'VII', 'VIII', 'IX', 'X'];

  var CROSS_SVG = '<svg viewBox="0 0 32 32" aria-hidden="true"><circle cx="16" cy="16" r="14.1" fill="rgba(8,12,24,.9)" stroke="rgba(240,195,107,.82)" stroke-width="1.1"/><circle cx="16" cy="16" r="10.6" fill="none" stroke="rgba(240,195,107,.32)" stroke-width=".6" stroke-dasharray="1.4 2.6"/><g fill="#ffe6ae"><rect x="14.7" y="5.4" width="2.6" height="21.4" rx="1.2"/><rect x="7.6" y="10.5" width="16.8" height="2.6" rx="1.2"/><circle cx="16" cy="11.8" r="2.1" fill="#fff6dc"/><circle cx="16" cy="5.8" r="1.55"/><circle cx="7.8" cy="11.8" r="1.55"/><circle cx="24.2" cy="11.8" r="1.55"/><circle cx="16" cy="26.2" r="1.55"/></g></svg>';

  var ROSARY_SVG = '<svg viewBox="0 0 74 48" aria-hidden="true"><defs>'
    + '<linearGradient id="ev3PendBead" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#fff4d6"/><stop offset=".5" stop-color="#f0c36b"/><stop offset="1" stop-color="#8f6226"/></linearGradient>'
    + '<linearGradient id="ev3PendCross" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#fff8e4"/><stop offset=".45" stop-color="#f6cf7e"/><stop offset="1" stop-color="#a4732e"/></linearGradient>'
    + '<radialGradient id="ev3PendGem" cx="38%" cy="34%" r="72%"><stop offset="0" stop-color="#fff"/><stop offset=".45" stop-color="#ffd27a"/><stop offset="1" stop-color="#b8452f"/></radialGradient>'
    + '</defs>'
    + '<path d="M37 0 V 10.5" fill="none" stroke="url(#ev3PendBead)" stroke-width="6.2" stroke-linecap="round" stroke-dasharray="0.1 6.4"/>'
    + '<g fill="none" stroke="url(#ev3PendCross)" stroke-linecap="round">'
    + '<path d="M37 13.5 V 41.5" stroke-width="5.4"/><path d="M28.6 21.4 H45.4" stroke-width="4.8"/>'
    + '</g>'
    + '<g fill="#ffe9b6" stroke="#9a6a2a" stroke-width=".5">'
    + '<circle cx="37" cy="12.6" r="3.1"/><circle cx="27.6" cy="21.4" r="2.9"/><circle cx="46.4" cy="21.4" r="2.9"/><circle cx="37" cy="42.2" r="3.1"/>'
    + '</g>'
    + '<circle cx="37" cy="21.4" r="3" fill="url(#ev3PendGem)" stroke="#fff3d2" stroke-width=".8"/>'
    + '</svg>';

  /* 各板块纹章：一枚金环 + 十字轴 + 该板块专属的图形（星芒 / 剑晶 / 方孔钱 / 双环 / 星轨 / 门钥 / 双刃）
     颜色由所在板块的 --acc 决定（currentColor），用在明细段头与设置页「专属配置」 */
  var SIGILS = {
    all: '<path d="M16 5.6l2.7 7.7 7.7 2.7-7.7 2.7L16 26.4l-2.7-7.7L5.6 16l7.7-2.7z"/>',
    growth: '<path d="M16 7.6l2 6.2 6.2 2-6.2 2-2 6.2-2-6.2-6.2-2 6.2-2z"/><circle cx="16" cy="15.8" r="2" fill="#0a1120"/>',
    drop: '<path d="M16 7.2l6.8 6.5L16 24.9l-6.8-11.2z" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/><path d="M16 10.9l2.8 2.8-2.8 4.7-2.8-4.7z"/>',
    cash: '<circle cx="16" cy="16" r="6.3" fill="rgba(8,12,24,.9)" stroke="currentColor" stroke-width="1.9"/><rect x="14.1" y="14.1" width="3.8" height="3.8" rx=".4"/>',
    social: '<circle cx="12.6" cy="16" r="4.8" fill="none" stroke="currentColor" stroke-width="1.9"/><circle cx="19.4" cy="16" r="4.8" fill="none" stroke="currentColor" stroke-width="1.9"/>',
    world: '<ellipse cx="16" cy="16" rx="8.8" ry="3.9" transform="rotate(-28 16 16)" fill="none" stroke="currentColor" stroke-width="1.7"/><circle cx="16" cy="16" r="2.6"/>',
    dungeon: '<path d="M11.2 20.8v-4.5a4.8 4.8 0 0 1 9.6 0v4.5" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"/><circle cx="16" cy="15.9" r="2"/><path d="M16 16.7v3.5" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/>',
    pvp: '<path d="M9.4 9.4l13.2 13.2M22.6 9.4L9.4 22.6" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/><circle cx="9.4" cy="9.4" r="1.7"/><circle cx="22.6" cy="9.4" r="1.7"/>'
  };
  function sigilSvg(cat) {
    var g = SIGILS[cat] || SIGILS.all;
    return '<svg viewBox="0 0 32 32" aria-hidden="true" focusable="false">'
      + '<circle cx="16" cy="16" r="15" fill="rgba(7,11,22,.7)" stroke="currentColor" stroke-opacity=".8" stroke-width="1.1"/>'
      + '<circle cx="16" cy="16" r="12.6" fill="none" stroke="currentColor" stroke-opacity=".32" stroke-width=".6" stroke-dasharray="1.3 2.4"/>'
      + '<path d="M16 3.2v2.6M16 26.2v2.6M3.2 16h2.6M26.2 16h2.6" fill="none" stroke="currentColor" stroke-opacity=".62" stroke-width="1.1" stroke-linecap="round"/>'
      + '<g fill="currentColor">' + g + '</g>'
      + '</svg>';
  }

  /* ==========================================================================
     s280 / EV3-MODULES：第三级「详情展开页」模块化
       - 每个板块的详情展开页不再是平铺长表：行 → 徽章卡片模块；中间立一枚「板块核心」插画纹章，
         各卡片按板块性格排成不同阵型（成长=十字灵阵 / 商城=市集双廊 / 掉落=九宫星阵 /
         社交=围炉双环 / 全服=天幕星座 / 副本=拱门 / 竞技=对垒三才）
       - 灵脉：JS 量出核心与各卡片位置，在 .ev3-mod-vines 里画发光枝脉把模块连成一棵树/一枚十字
       - 展开详情仍是原 .ev2-detail（app.js 原逻辑），只换成全宽「详解卷轴卡」分区呈现
     ========================================================================== */
  var MOD_ART = {
    growth: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<circle cx="60" cy="60" r="45" fill="none" stroke="currentColor" stroke-opacity=".2" stroke-width="1"/>'
      + '<path d="M60 98V30M60 44l-15-11M60 44l15-11M60 61l-21-15M60 61l21-15M60 78l-25-16M60 78l25-16" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-opacity=".9"/>'
      + '<g fill="currentColor"><circle cx="60" cy="26" r="3.6"/><circle cx="45" cy="33" r="2.6"/><circle cx="75" cy="33" r="2.6"/><circle cx="39" cy="46" r="2.8"/><circle cx="81" cy="46" r="2.8"/><circle cx="35" cy="62" r="2.5"/><circle cx="85" cy="62" r="2.5"/><circle cx="60" cy="98" r="3.2"/></g>'
      + '<path d="M60 8l2.4 5.6L68 16l-5.6 2.4L60 24l-2.4-5.6L52 16l5.6-2.4z" fill="currentColor" fill-opacity=".3" stroke="currentColor" stroke-width="1"/>'
      + '</svg>',
    cash: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<g fill="none" stroke="currentColor"><circle cx="60" cy="60" r="31" stroke-width="2.8"/><circle cx="60" cy="60" r="22" stroke-width="1.2" stroke-opacity=".55"/><rect x="51.6" y="51.6" width="16.8" height="16.8" rx="1.8" stroke-width="2.6" fill="rgba(8,12,24,.45)"/></g>'
      + '<g fill="currentColor"><circle cx="60" cy="17" r="3"/><circle cx="99" cy="38" r="2.4"/><circle cx="101" cy="83" r="2.6"/><circle cx="21" cy="36" r="2.4"/><circle cx="19" cy="82" r="3"/><circle cx="50" cy="104" r="2.2"/><circle cx="72" cy="104" r="2.6"/></g>'
      + '<path d="M30 104h60" stroke="currentColor" stroke-width="1.4" stroke-dasharray="3 4" fill="none" stroke-opacity=".6"/>'
      + '</svg>',
    drop: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<g fill="none" stroke="currentColor" stroke-linecap="round"><path d="M36 32l44 50M84 32L40 82" stroke-width="3"/><path d="M30 38l9 9M81 38l9 9" stroke-width="2.2"/><path d="M46 16l9 12M74 16l-9 12" stroke-width="1.3" stroke-opacity=".5"/></g>'
      + '<path d="M60 42l12 12-12 20-12-20z" fill="currentColor" fill-opacity=".24" stroke="currentColor" stroke-width="1.6"/>'
      + '<g fill="currentColor"><circle cx="60" cy="24" r="2.4"/><circle cx="24" cy="64" r="2"/><circle cx="96" cy="64" r="2"/><circle cx="60" cy="100" r="3"/></g>'
      + '</svg>',
    social: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<g fill="none" stroke="currentColor" stroke-width="2.8"><circle cx="47" cy="60" r="22"/><circle cx="73" cy="60" r="22"/></g>'
      + '<g fill="currentColor"><circle cx="60" cy="26" r="3.2"/><circle cx="37" cy="37" r="2.4"/><circle cx="83" cy="37" r="2.4"/><circle cx="60" cy="94" r="3.2"/><circle cx="37" cy="83" r="2.4"/><circle cx="83" cy="83" r="2.4"/></g>'
      + '</svg>',
    world: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<ellipse cx="60" cy="62" rx="44" ry="18" fill="none" stroke="currentColor" stroke-width="1.6" transform="rotate(-22 60 62)"/>'
      + '<ellipse cx="60" cy="62" rx="44" ry="18" fill="none" stroke="currentColor" stroke-width="1" stroke-opacity=".5" transform="rotate(28 60 62)"/>'
      + '<circle cx="60" cy="62" r="15" fill="currentColor" fill-opacity=".2" stroke="currentColor" stroke-width="2"/>'
      + '<g fill="currentColor"><circle cx="60" cy="62" r="4.6"/><circle cx="97" cy="42" r="3.2"/><circle cx="24" cy="80" r="2.6"/><circle cx="88" cy="86" r="2.2"/></g>'
      + '</svg>',
    dungeon: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<path d="M34 98V58a26 26 0 0 1 52 0v40" fill="none" stroke="currentColor" stroke-width="3"/>'
      + '<path d="M44 98V60a16 16 0 0 1 32 0v38" fill="none" stroke="currentColor" stroke-width="1.3" stroke-opacity=".6"/>'
      + '<circle cx="60" cy="64" r="5.4" fill="currentColor"/><path d="M60 68v14" stroke="currentColor" stroke-width="3.2" stroke-linecap="round"/>'
      + '<path d="M26 98h68" stroke="currentColor" stroke-width="2" stroke-linecap="round"/>'
      + '<g fill="currentColor"><circle cx="24" cy="38" r="2.6"/><circle cx="96" cy="38" r="2.6"/><circle cx="60" cy="20" r="2.2"/></g>'
      + '</svg>',
    pvp: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<path d="M60 22l27 10v27c0 18-12 31-27 39-15-8-27-21-27-39V32z" fill="currentColor" fill-opacity=".14" stroke="currentColor" stroke-width="2"/>'
      + '<path d="M44 46l32 32M76 46L44 78" stroke="currentColor" stroke-width="2.8" stroke-linecap="round" fill="none"/>'
      + '<g fill="currentColor"><circle cx="44" cy="46" r="3"/><circle cx="76" cy="46" r="3"/><circle cx="60" cy="62" r="3"/></g>'
      + '</svg>',
    all: '<svg viewBox="0 0 120 120" aria-hidden="true" focusable="false">'
      + '<circle cx="60" cy="60" r="54" fill="none" stroke="currentColor" stroke-opacity=".3" stroke-width="1" stroke-dasharray="2 5"/>'
      + '<circle cx="60" cy="60" r="35" fill="none" stroke="currentColor" stroke-width="1.4" stroke-opacity=".7"/>'
      + '<path d="M60 20l7.6 24.4L92 52l-24.4 7.6L60 84l-7.6-24.4L28 52l24.4-7.6z" fill="currentColor" fill-opacity=".2" stroke="currentColor" stroke-width="1.6"/>'
      + '</svg>'
  };

  /* s281：成长经验 · 双门圣所 —— 中心圆章改用 DNF 主视觉插画（其余板块仍用矢量纹章） */
  var MOD_IMG = { growth: '/ev2_img/dnf_growth.jpg?v=s281' };

  /* s281：12 扇鎏金门的「门画」—— 按每项活动的中心内容手绘（viewBox 56×64） */
  function gateSky(id, top, bot, glow) {
    return '<defs>'
      + '<linearGradient id="' + id + 'bg" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="' + top + '"/><stop offset="1" stop-color="' + bot + '"/></linearGradient>'
      + '<radialGradient id="' + id + 'gl" cx="50%" cy="46%" r="64%"><stop offset="0" stop-color="' + glow + '" stop-opacity=".6"/><stop offset="1" stop-color="' + glow + '" stop-opacity="0"/></radialGradient>'
      + '</defs>'
      + '<rect x="-4" y="-4" width="64" height="72" fill="url(#' + id + 'bg)"/>'
      + '<rect x="-4" y="-4" width="64" height="72" fill="url(#' + id + 'gl)"/>';
  }
  var GATE_ART = {
    /* #2 最大疲劳值 · 疲劳药瓶 + 闪电 */
    2: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga2', '#12233f', '#070d1c', '#7fd4ff')
      + '<circle cx="28" cy="42" r="13.2" fill="#0e1e36" stroke="#f0c36b" stroke-width="2"/>'
      + '<path d="M16.9 44.5c3.4-2.4 6.2 1.6 9 0s4.4 1 6.2 0 4 .4 6.9-1.4v9.4a11.2 11.2 0 0 1-22.1 0z" fill="#2f8fd6" opacity=".9"/>'
      + '<ellipse cx="22.5" cy="39" rx="3.4" ry="4.8" fill="#bfe9ff" opacity=".28" transform="rotate(-22 22.5 39)"/>'
      + '<path d="M30.8 26.2l-9.4 14.6h5.4l-3 11 10.2-15.8h-5.6l4.2-9.8z" fill="#ffe6ae" stroke="#fff8e2" stroke-width=".7"/>'
      + '<rect x="23.6" y="12.5" width="8.8" height="9" rx="1.6" fill="#bcd9f2" stroke="#eaf6ff" stroke-width=".9"/>'
      + '<rect x="22.4" y="9.4" width="11.2" height="4.2" rx="1.6" fill="#f0c36b"/>'
      + '<circle cx="21.5" cy="47.5" r="1.5" fill="#d8f1ff" opacity=".8"/><circle cx="34.5" cy="49" r="1" fill="#d8f1ff" opacity=".7"/>'
      + '<g fill="#fff3d0"><circle cx="11" cy="17" r="1"/><circle cx="46" cy="13" r="1.2"/><circle cx="45" cy="56" r=".9"/></g>'
      + '</svg>',
    /* #3 加倍经验值 · 双芒星 + 双升箭 */
    3: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga3', '#241a2e', '#0b0814', '#ffcf6e')
      + '<g stroke="#ffe6ae" stroke-width="1.1" opacity=".55" stroke-linecap="round"><path d="M9 21h5M42 21h5M13 11l3.6 3.6M43 11l-3.6 3.6"/></g>'
      + '<path d="M28 7l3.4 10 10 3.4-10 3.4L28 34l-3.4-10.2-10-3.4 10-3.4z" fill="#ffe6ae"/>'
      + '<path d="M28 15l1.7 4.8 4.8 1.7-4.8 1.7L28 28l-1.7-4.8-4.8-1.7 4.8-1.7z" fill="#fffbe9"/>'
      + '<g fill="none" stroke="#f0c36b" stroke-width="3.2" stroke-linecap="round" stroke-linejoin="round"><path d="M15 45l13-8 13 8"/><path d="M15 54l13-8 13 8" opacity=".62"/></g>'
      + '<g fill="#ffe6ae"><circle cx="11" cy="33" r="1.2"/><circle cx="45" cy="36" r="1.4"/><circle cx="46" cy="50" r="1"/><circle cx="10" cy="54" r=".9"/></g>'
      + '</svg>',
    /* #4 复活币每日赠送 · 带翼金币 + 光环 */
    4: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga4', '#13203c', '#070c19', '#ffe08a')
      + '<g fill="#bfe0ff" opacity=".85"><path d="M17 37c-4.5-5.5-9-7.4-13-7.6 2.6 2.8 3.4 5.8 4.4 8.8 1.8-.8 3.6.2 5.4 2.6z"/><path d="M17 42c-3.6-2-7-2.4-10-1.8 1.8 1.8 2.2 3.8 2.6 5.8 1.6-.6 3 .2 4.6 1.8z" opacity=".7"/></g>'
      + '<g transform="translate(56,0) scale(-1,1)" fill="#bfe0ff" opacity=".85"><path d="M17 37c-4.5-5.5-9-7.4-13-7.6 2.6 2.8 3.4 5.8 4.4 8.8 1.8-.8 3.6.2 5.4 2.6z"/><path d="M17 42c-3.6-2-7-2.4-10-1.8 1.8 1.8 2.2 3.8 2.6 5.8 1.6-.6 3 .2 4.6 1.8z" opacity=".7"/></g>'
      + '<ellipse cx="28" cy="22.5" rx="7.2" ry="2.4" fill="none" stroke="#ffe6ae" stroke-width="1.6"/>'
      + '<circle cx="28" cy="40.5" r="12" fill="#b8862f" stroke="#ffe6ae" stroke-width="1.8"/>'
      + '<circle cx="28" cy="40.5" r="9.4" fill="#f0c36b" stroke="#8a5a1e" stroke-width=".9"/>'
      + '<path d="M28 34l1.9 4.7 4.7 1.8-4.7 1.8-1.9 4.7-1.9-4.7-4.7-1.8 4.7-1.8z" fill="#fff6dc"/>'
      + '<g fill="#fff3d0"><circle cx="12" cy="15" r="1.1"/><circle cx="45" cy="13" r="1.3"/><circle cx="46" cy="54" r="1"/><circle cx="10" cy="53" r=".9"/></g>'
      + '</svg>',
    /* #5 新建角色赠送物品 · 礼盒 + 缎带 */
    5: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga5', '#152544', '#080d1b', '#8fc2ff')
      + '<path d="M28 26c-6.5-7-13-5.4-11.6.2 3.2 1.8 7.6 1.4 11.6-.2z" fill="#f0c36b"/>'
      + '<path d="M28 26c6.5-7 13-5.4 11.6.2-3.2 1.8-7.6 1.4-11.6-.2z" fill="#f0c36b"/>'
      + '<rect x="13.5" y="30" width="29" height="23" rx="3" fill="#1d3a6a" stroke="#f0c36b" stroke-width="1.6"/>'
      + '<rect x="10.5" y="23.5" width="35" height="8" rx="2.6" fill="#2c5ba8" stroke="#ffe6ae" stroke-width="1.5"/>'
      + '<rect x="25.2" y="23.5" width="5.6" height="29.5" fill="#f0c36b"/>'
      + '<path d="M28 32l3 6.5-3 6.5-3-6.5z" fill="#fff3d0" opacity=".85"/>'
      + '<g fill="#fff3d0"><circle cx="12" cy="44" r="1"/><circle cx="45" cy="17" r="1.3"/><circle cx="45" cy="49" r="1.1"/><circle cx="10" cy="19" r=".9"/></g>'
      + '</svg>',
    /* #6 引导频道 · 传送拱门 + 指向箭 */
    6: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga6', '#0f243d', '#060b17', '#7fd4ff')
      + '<path d="M12 57V29a16 16 0 0 1 32 0v28z" fill="#101d36" stroke="#f0c36b" stroke-width="2"/>'
      + '<path d="M17.5 57V30a10.5 10.5 0 0 1 21 0v27z" fill="#16466b" stroke="#7fd4ff" stroke-width="1.2"/>'
      + '<ellipse cx="28" cy="39" rx="7" ry="13" fill="#7fd4ff" opacity=".26"/>'
      + '<g fill="none" stroke="#eaf7ff" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M22.5 31l5 4.5-5 4.5"/><path d="M28.5 41l5 4.5-5 4.5" opacity=".82"/></g>'
      + '<path d="M28 5.5l2.8 4.8-2.8 4.8-2.8-4.8z" fill="#7fd4ff" stroke="#ffe6ae" stroke-width="1"/>'
      + '<g fill="#fff3d0"><circle cx="9" cy="22" r="1"/><circle cx="48" cy="18" r="1.2"/><circle cx="47" cy="46" r=".9"/></g>'
      + '</svg>',
    /* #15 疯狂疲劳（燃烧疲劳） · 炽焰 */
    15: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga15', '#2d1116', '#0c0710', '#ff8a4c')
      + '<path d="M28 7c4.6 8.4 12.4 12.6 12.4 23 0 9.4-6 15.6-12.4 15.6S15.6 39.4 15.6 30c0-4.8 1.8-8.4 4.2-11.6.8 3.2 2.6 4.6 4 4.6-1.2-6 .8-11.4 4.2-16z" fill="#ff7a3c"/>'
      + '<path d="M28 21.6c2.8 4.8 6.4 7.6 6.4 13 0 5.2-2.8 8.6-6.4 8.6s-6.4-3.4-6.4-8.6c0-4 1.8-6.4 3.4-8.4.8 2.2 2 2.8 3 2.8-.8-3 .4-5.6 0-7.4z" fill="#ffd166"/>'
      + '<path d="M28 33c1.4 2.6 3.2 4 3.2 6.8 0 2.8-1.4 4.6-3.2 4.6s-3.2-1.8-3.2-4.6c0-2.2 1.8-3.6 3.2-6.8z" fill="#fff6dc"/>'
      + '<g fill="#ffb066"><circle cx="12.5" cy="18" r="1.4"/><circle cx="44" cy="22" r="1.1"/><circle cx="42" cy="45" r="1.3"/><circle cx="15" cy="47" r="1"/><circle cx="46" cy="55" r=".8"/></g>'
      + '</svg>',
    /* #30 升级成长有礼 · 阶梯 + 上升箭 + 星 */
    30: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga30', '#14233f', '#080d1a', '#ffd98a')
      + '<g fill="#233f6b" stroke="#f0c36b" stroke-width="1.3"><rect x="10" y="47" width="12" height="10" rx="1.5"/><rect x="22" y="41" width="12" height="16" rx="1.5"/><rect x="34" y="34" width="12" height="23" rx="1.5"/></g>'
      + '<path d="M13 43l11-9 5 4 11-12" fill="none" stroke="#ffe6ae" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>'
      + '<path d="M40 26l-6 1M40 26l-.8 6" fill="none" stroke="#ffe6ae" stroke-width="2.4" stroke-linecap="round"/>'
      + '<path d="M45 8l1.9 4.4 4.4 1.9-4.4 1.9L45 20.6l-1.9-4.4L38.7 14.3l4.4-1.9z" fill="#fff3d0"/>'
      + '<g fill="#fff3d0"><circle cx="11" cy="21" r="1.1"/><circle cx="25" cy="12" r=".9"/><circle cx="49" cy="41" r="1"/><circle cx="8" cy="35" r=".8"/></g>'
      + '</svg>',
    /* #40 COF 指数活动 · 盾 + 向下双箭 */
    40: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga40', '#112038', '#070c18', '#7fd4ff')
      + '<path d="M28 9l15 6v14c0 10.4-7 17.6-15 21.6-8-4-15-11.2-15-21.6V15z" fill="#12253f" stroke="#f0c36b" stroke-width="2"/>'
      + '<path d="M28 14.5l10 4v10.6c0 7.4-5 12.8-10 15.8-5-3-10-8.4-10-15.8V18.5z" fill="none" stroke="#f0c36b" stroke-opacity=".45" stroke-width="1"/>'
      + '<path d="M21 23l7 7 7-7M21 31l7 7 7-7" fill="none" stroke="#7fd4ff" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"/>'
      + '<g fill="#fff3d0"><circle cx="11" cy="14" r="1.1"/><circle cx="46" cy="12" r="1.3"/><circle cx="47" cy="50" r="1"/><circle cx="8" cy="49" r=".9"/></g>'
      + '</svg>',
    /* #41 角色活动 · 日历 + 太阳 */
    41: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga41', '#16233f', '#080d1a', '#ffd166')
      + '<rect x="18" y="10" width="3.6" height="10" rx="1.8" fill="#ffe6ae"/><rect x="34.4" y="10" width="3.6" height="10" rx="1.8" fill="#ffe6ae"/>'
      + '<rect x="11" y="15.5" width="34" height="37" rx="4" fill="#13233d" stroke="#f0c36b" stroke-width="1.8"/>'
      + '<path d="M11 19.5a4 4 0 0 1 4-4h26a4 4 0 0 1 4 4V26H11z" fill="#f0c36b"/>'
      + '<circle cx="28" cy="41" r="6" fill="#ffd166"/>'
      + '<g stroke="#ffd166" stroke-width="1.6" stroke-linecap="round"><path d="M28 30v3M28 49v3M17 41h3M36 41h3M20 33l2.2 2.2M33.8 46.8L36 49M36 33l-2.2 2.2M22.2 46.8L20 49"/></g>'
      + '<g fill="#fff3d0"><circle cx="7" cy="26" r="1"/><circle cx="49" cy="20" r="1.2"/><circle cx="48" cy="48" r=".9"/></g>'
      + '</svg>',
    /* #43 暗夜使者 · 残月 + 交叉双匕 */
    43: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga43', '#1c1438', '#090714', '#b98cff')
      + '<defs><mask id="ga43m"><rect width="56" height="64" fill="#fff"/><circle cx="32" cy="20" r="12.5" fill="#000"/></mask></defs>'
      + '<circle cx="25" cy="26" r="15" fill="#e2d3ff" mask="url(#ga43m)"/>'
      + '<g stroke-linecap="round"><path d="M15 54L41 20" stroke="#dcefff" stroke-width="3"/><path d="M41 54L15 20" stroke="#dcefff" stroke-width="3"/>'
      + '<path d="M14 47l10 5.5M42 47l-10 5.5" stroke="#f0c36b" stroke-width="3"/></g>'
      + '<circle cx="14" cy="55" r="2.6" fill="#f0c36b"/><circle cx="42" cy="55" r="2.6" fill="#f0c36b"/>'
      + '<g fill="#f4ecff"><circle cx="11" cy="13" r="1.2"/><circle cx="47" cy="14" r="1"/><circle cx="45" cy="34" r=".9"/><circle cx="8" cy="36" r=".8"/></g>'
      + '</svg>',
    /* #73 勤劳的你 · 任务卷轴 + 金币 */
    73: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga73', '#1e2136', '#0b0e1a', '#ffd88a')
      + '<rect x="10.5" y="11" width="35" height="7" rx="3.5" fill="#e4cd9c" stroke="#a97a3a" stroke-width="1"/>'
      + '<rect x="13" y="16" width="30" height="32" fill="#f2e2bd" stroke="#a97a3a" stroke-width="1"/>'
      + '<rect x="10.5" y="46" width="35" height="7" rx="3.5" fill="#e4cd9c" stroke="#a97a3a" stroke-width="1"/>'
      + '<g fill="none" stroke="#3f7a4e" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M18 24l2.6 2.6L25.5 22"/><path d="M18 33l2.6 2.6L25.5 31"/><path d="M18 42l2.6 2.6L25.5 40"/></g>'
      + '<g stroke="#9b7a45" stroke-width="1.8" stroke-linecap="round"><path d="M29 25.5h9M29 34.5h9M29 43.5h6"/></g>'
      + '<g><circle cx="42" cy="49" r="5" fill="#f6d488" stroke="#a97a3a" stroke-width="1.2"/><circle cx="42" cy="49" r="2.2" fill="#fff3d0"/><circle cx="35" cy="54.5" r="3.5" fill="#e8b95f" stroke="#a97a3a" stroke-width="1"/></g>'
      + '<g fill="#fff3d0"><circle cx="8" cy="20" r="1"/><circle cx="49" cy="16" r="1.2"/><circle cx="8" cy="41" r=".9"/></g>'
      + '</svg>',
    /* #102 抑制经验道具 · 封印药瓶（锁 + 下沉箭） */
    102: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('ga102', '#1d1838', '#080614', '#b98cff')
      + '<circle cx="28" cy="41" r="13.2" fill="#241a46" stroke="#f0c36b" stroke-width="2"/>'
      + '<path d="M16.8 43.5c3.4-2.4 6.2 1.6 9 0s4.4 1 6.2 0 4 .4 6.9-1.4v9.4a11.2 11.2 0 0 1-22.1 0z" fill="#7a4fd0" opacity=".85"/>'
      + '<rect x="23.6" y="12.5" width="8.8" height="9" rx="1.6" fill="#cbd9ef"/>'
      + '<rect x="22.4" y="9.4" width="11.2" height="4.2" rx="1.6" fill="#f0c36b"/>'
      + '<rect x="23.4" y="33.4" width="9.2" height="8.6" rx="2" fill="#ffd166" stroke="#fff2cf" stroke-width=".9"/>'
      + '<path d="M25 33.6v-3a3 3 0 0 1 6 0v3" fill="none" stroke="#ffd166" stroke-width="1.8"/>'
      + '<path d="M24.2 46.6l3.8 4 3.8-4" fill="none" stroke="#c9a8ff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>'
      + '<g fill="#c9a8ff"><circle cx="20.5" cy="49.5" r="1.2"/><circle cx="35.5" cy="50" r="1"/></g>'
      + '<g fill="#fff3d0"><circle cx="10" cy="16" r="1"/><circle cx="46" cy="13" r="1.2"/><circle cx="47" cy="54" r=".9"/></g>'
      + '</svg>',
    /* 未知活动兜底 */
    all: '<svg viewBox="0 0 56 64" aria-hidden="true" focusable="false">' + gateSky('gaall', '#16233f', '#080d1a', '#ffd98a')
      + '<path d="M28 14l4 12 12 4-12 4-4 12-4-12-12-4 12-4z" fill="#ffe6ae"/>'
      + '<circle cx="28" cy="30" r="3.4" fill="#fffbe9"/>'
      + '<g fill="#fff3d0"><circle cx="12" cy="50" r="1.1"/><circle cx="45" cy="49" r="1.3"/></g>'
      + '</svg>'
  };
  function gateArtHtml(id) {
    var svg = (GATE_ART[String(id)] || GATE_ART.all).replace('<svg ', '<svg preserveAspectRatio="xMidYMid slice" ');
    return '<span class="ev3-gate-art" aria-hidden="true">'
      + '<span class="ev3-gate-pic">' + svg + '</span>'
      + '<i class="ev3-gate-keystone"></i></span>';
  }
  /* s286d：两画环正中间的血球 —— 只放在两环之间的正中（两圆章连线中点），不占两侧
     球体：深血红球面 + 旋转血纹 + 夜色暗角 + 暖金高光；外圈金线星盘环（珠点圈 + 主金环 + 发丝内环 + 四向金菱 + 斜向金珠 + 细金弧）
     四周：血/金/暗红三档血气粒子自球面冒出飘散 + 环外金色四芒星闪烁，呼应背景星点与金藤鎏金画风 */
  function ensureBloodColumn(field) {
    var col = field.querySelector(':scope > .ev3-blood');
    if (col) return col;
    col = document.createElement('div');
    col.className = 'ev3-blood';
    col.setAttribute('aria-hidden', 'true');
    var html = '<span class="ev3-blood-aura"></span>'
      + '<span class="ev3-blood-halo"></span>'
      + '<span class="ev3-blood-ripple"></span><span class="ev3-blood-ripple d2"></span>'
      + '<span class="ev3-blood-ball"><i class="ev3-blood-swirl"></i><i class="ev3-blood-shade"></i><i class="ev3-blood-shine"></i></span>'
      + '<svg class="ev3-blood-crest" viewBox="0 0 100 100" aria-hidden="true" focusable="false">'
      +   '<circle cx="50" cy="50" r="49.3" fill="none" stroke="#ffe6ae" stroke-width=".55" stroke-linecap="round" stroke-dasharray=".15 2.55" opacity=".78"/>'
      +   '<circle cx="50" cy="50" r="46.9" fill="none" stroke="#f0c36b" stroke-width=".95" opacity=".95"/>'
      +   '<circle cx="50" cy="50" r="45.2" fill="none" stroke="#ffe6ae" stroke-width=".32" opacity=".6"/>'
      +   '<g fill="#ffe6ae" stroke="#8a5a1c" stroke-width=".28" stroke-linejoin="round">'
      +     '<path d="M50 1.6l2.3 2.9L50 7.4 47.7 4.5z"/>'
      +     '<path d="M98.4 50l-2.9 2.3L92.6 50l2.9-2.3z"/>'
      +     '<path d="M50 98.4l-2.3-2.9 2.3-2.9 2.3 2.9z"/>'
      +     '<path d="M1.6 50l2.9-2.3L7.4 50l-2.9 2.3z"/>'
      +   '</g>'
      +   '<g fill="#f0c36b" opacity=".9">'
      +     '<circle cx="83.2" cy="16.8" r="1.05"/><circle cx="83.2" cy="83.2" r="1.05"/>'
      +     '<circle cx="16.8" cy="83.2" r="1.05"/><circle cx="16.8" cy="16.8" r="1.05"/>'
      +   '</g>'
      + '</svg>';
    var seed = 11, rnd = function () { seed = (seed * 9301 + 49297) % 233280; return seed / 233280; };
    var TAU = Math.PI * 2, i;
    /* 环外 7 枚金色四芒星（呼应背景星点，错峰闪烁） */
    for (i = 0; i < 7; i++) {
      var sa = (i * 360 / 7 + 14) * Math.PI / 180;
      var sr = 57 + (i % 3) * 3.2;
      var sx = 50 + Math.cos(sa) * sr, sy = 50 + Math.sin(sa) * sr;
      html += '<b class="ev3-blood-star' + (i % 3 === 1 ? ' hi' : '') + '" style="left:' + sx.toFixed(1) + '%;top:' + sy.toFixed(1) + '%;--tw:' + (-i * 0.55).toFixed(2) + 's;--ss:' + (0.62 + (i % 3) * 0.26).toFixed(2) + '"></b>';
    }
    /* 血/金/暗红三档血气粒子：自球面向四周冒出飘散（CSS 按 nth-of-type 4n+1 金色、4n+3 暗红） */
    for (i = 0; i < 30; i++) {
      var ang = rnd() * TAU;
      var r0 = 3.4 + rnd() * 4.6;             /* 起始离球心（em）：球半径约 8em，从球面内/边缘冒出 */
      var dist = 1.8 + rnd() * 2.8;           /* 向外飘散距离（em），收在中央走廊内不压到两侧门卡 */
      var px = Math.cos(ang) * r0, py = Math.sin(ang) * r0;
      var dx = Math.cos(ang) * dist, dy = Math.sin(ang) * dist;
      var d = (2.0 + rnd() * 2.4).toFixed(2), t = (-rnd() * 4.4).toFixed(2), sz = (0.55 + rnd() * 0.95).toFixed(2);
      html += '<i class="ev3-blood-mist" style="--px:' + px.toFixed(2) + 'em;--py:' + py.toFixed(2) + 'em;--dx:' + dx.toFixed(2) + 'em;--dy:' + dy.toFixed(2) + 'em;--d:' + d + 's;--t:' + t + 's;--s:' + sz + '"></i>';
    }
    col.innerHTML = html;
    field.appendChild(col);
    return col;
  }
  /* ==========================================================================
     s287 / EV3-LANTERNS：商城消费（9 项）—— 星夜金绳 · 九盏灯笼灯廊
     - 参考「星夜金绳挂灯笼」：夜空星河 + 一根金绳 + 9 枚金框灯宫（每盏窗格透出不同琉璃光）+ 红流苏
     - 灯笼金框 / 宝顶 / 底座 / 流苏：lantFrameHtml() 手绘 SVG（幂等注入到 .ev2-row 前部）
     - 椭圆弧金绳（左右上角接好、一笔弧线）/ 星结 / 长短不一的吊绳 / 垂珠：9 盏大小一致，沿弧线切线倾斜并错落下垂，全画进 .ev3-lant-rope（SVG，随尺寸重绘）
     - 灯笼窗内的文字与交互仍用原 .ev2-row 子节点（灯点 / 名 / 一句 / 便签 / 展开详情 / 开关）
     - 仅 data-narrow="0" 全宽生效；窄窗走原横条/单列样式
     ========================================================================== */
  function lantRR(x, y, w, h, r) {
    return 'M' + (x + r) + ' ' + y + ' H' + (x + w - r) + ' Q' + (x + w) + ' ' + y + ' ' + (x + w) + ' ' + (y + r) +
      ' V' + (y + h - r) + ' Q' + (x + w) + ' ' + (y + h) + ' ' + (x + w - r) + ' ' + (y + h) +
      ' H' + (x + r) + ' Q' + x + ' ' + (y + h) + ' ' + x + ' ' + (y + h - r) +
      ' V' + (y + r) + ' Q' + x + ' ' + y + ' ' + (x + r) + ' ' + y + ' Z';
  }
  function lantFrameHtml(idx) {
    var u = 'lg287_' + idx, band = '', ribs = '', x;
    for (x = 34; x <= 110; x += 9.5) band += '<circle cx="' + x.toFixed(1) + '" cy="50.2" r="1.05"/>';
    for (x = 42; x <= 102; x += 7.5) ribs += '<path d="M' + (72 + (x - 72) * 0.74).toFixed(1) + ' 37.4 L' + x.toFixed(1) + ' 46.4" stroke="#a36a20" stroke-width=".5" opacity=".5"/>';
    var frameD = lantRR(18, 52, 108, 196, 13) + ' ' + lantRR(23, 59, 98, 182, 8);
    return '<svg class="ev3-lant-frame" viewBox="0 0 144 340" aria-hidden="true" focusable="false">'
      + '<defs>'
      +   '<linearGradient id="' + u + 'R" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#fff4c8"/><stop offset=".26" stop-color="#f9d284"/><stop offset=".6" stop-color="#d99b3e"/><stop offset="1" stop-color="#8f5d1d"/></linearGradient>'
      +   '<linearGradient id="' + u + 'B" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#ffedb4"/><stop offset=".38" stop-color="#eab75c"/><stop offset=".72" stop-color="#b97c2a"/><stop offset="1" stop-color="#f0c36b"/></linearGradient>'
      +   '<linearGradient id="' + u + 'T" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#ff7f68"/><stop offset=".3" stop-color="#e2282c"/><stop offset="1" stop-color="#8c0c16"/></linearGradient>'
      +   '<radialGradient id="' + u + 'S" cx=".38" cy=".32" r=".7"><stop offset="0" stop-color="#fff9e8"/><stop offset=".55" stop-color="#ffd98a"/><stop offset="1" stop-color="#c98a2e"/></radialGradient>'
      + '</defs>'
      /* 两侧小流苏：从主檐翘角垂下的红穗（CSS 轻摆，与主穗错相） */
      + '<g class="ev3-lant-tassel2" style="transform-origin:15px 36px">'
      +   '<path d="M15 36 V46.4" stroke="#e7b357" stroke-width="1" stroke-linecap="round"/>'
      +   '<circle cx="15" cy="47.4" r="1.8" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".3"/>'
      +   '<path d="M13.3 49.2 H16.7 L17.5 52.6 H12.5 Z" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".3" stroke-linejoin="round"/>'
      +   '<path d="M13.4 52.6 Q11.6 62 11.4 69 Q14 63.4 14.6 54.4 Z" fill="#c91d27"/>'
      +   '<path d="M14.9 52.6 Q14.7 64 15.1 71 Q16.5 64 16.4 52.6 Z" fill="url(#' + u + 'T)"/>'
      +   '<path d="M16.4 52.6 Q18.2 62 18.6 69 Q16.8 63.4 15.9 54.4 Z" fill="#b31420"/>'
      + '</g>'
      + '<g class="ev3-lant-tassel2" style="transform-origin:129px 36px">'
      +   '<path d="M129 36 V46.4" stroke="#e7b357" stroke-width="1" stroke-linecap="round"/>'
      +   '<circle cx="129" cy="47.4" r="1.8" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".3"/>'
      +   '<path d="M127.3 49.2 H130.7 L131.5 52.6 H126.5 Z" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".3" stroke-linejoin="round"/>'
      +   '<path d="M127.4 52.6 Q125.6 62 125.4 69 Q128 63.4 128.6 54.4 Z" fill="#c91d27"/>'
      +   '<path d="M128.9 52.6 Q128.7 64 129.1 71 Q130.5 64 130.4 52.6 Z" fill="url(#' + u + 'T)"/>'
      +   '<path d="M130.4 52.6 Q132.2 62 132.6 69 Q130.8 63.4 129.9 54.4 Z" fill="#b31420"/>'
      + '</g>'
      /* 吊环 + 挂绳 */
      + '<circle cx="72" cy="7" r="5" fill="none" stroke="url(#' + u + 'B)" stroke-width="1.9"/>'
      + '<circle cx="72" cy="7" r="2" fill="url(#' + u + 'S)"/>'
      + '<path d="M72 12 V18" stroke="#c8892f" stroke-width="1.8" stroke-linecap="round"/>'
      /* 宝顶金菱 */
      + '<path d="M72 14.4 l4.4 6.4 -4.4 6.4 -4.4 -6.4 z" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".6" stroke-linejoin="round"/>'
      + '<path d="M72 16.8 l2.2 4 -2.2 4 -2.2 -4 z" fill="none" stroke="#fff3c8" stroke-width=".5" opacity=".8"/>'
      /* 上层小檐 */
      + '<path d="M45 31 Q72 20 99 31 L92 39 Q72 32 52 39 Z" fill="url(#' + u + 'R)" stroke="#7a4f18" stroke-width=".7" stroke-linejoin="round"/>'
      + '<path d="M55 29.6 Q72 25.4 89 29.6" fill="none" stroke="#fff3c8" stroke-width=".7" opacity=".7"/>'
      /* 主檐（翘角飞檐） */
      + '<path d="M52 36.5 Q72 31 92 36.5 L112 42.5 Q122 41.5 131 32 Q130 45.5 118 48.5 Q113 49.6 108 47.5 L36 47.5 Q31 49.6 26 48.5 Q14 45.5 13 32 Q22 41.5 32 42.5 Z" fill="url(#' + u + 'R)" stroke="#7a4f18" stroke-width=".75" stroke-linejoin="round"/>'
      /* 瓦垄 + 檐口高光 + 翘角金珠 */
      + ribs
      + '<path d="M23 39.6 Q29 43.4 36 42.4" fill="none" stroke="#fff4c8" stroke-width=".9" stroke-linecap="round" opacity=".8"/>'
      + '<path d="M121 39.6 Q115 43.4 108 42.4" fill="none" stroke="#fff4c8" stroke-width=".9" stroke-linecap="round" opacity=".8"/>'
      + '<circle cx="14.2" cy="34.4" r="1.5" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".4"/>'
      + '<circle cx="129.8" cy="34.4" r="1.5" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".4"/>'
      /* 檐下金箍 + 珠点 */
      + '<rect x="27" y="46.6" width="90" height="7.2" rx="2.6" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".6"/>'
      + '<g fill="#6b4416" opacity=".62">' + band + '</g>'
      /* 镂空金框（窗格透出琉璃光） */
      + '<path d="' + frameD + '" fill="url(#' + u + 'B)" fill-rule="evenodd" stroke="#7a4f18" stroke-width=".9" stroke-linejoin="round"/>'
      /* 内金丝 + 铆钉 + 侧徽 */
      + '<rect x="24.8" y="60.6" width="94.4" height="178.8" rx="7.4" fill="none" stroke="#fff0c0" stroke-width=".55" opacity=".62"/>'
      + '<g fill="#fff3c8" stroke="#7a4f18" stroke-width=".3">'
      +   '<circle cx="21.6" cy="57.4" r="1.7"/><circle cx="122.4" cy="57.4" r="1.7"/><circle cx="21.6" cy="242.6" r="1.7"/><circle cx="122.4" cy="242.6" r="1.7"/>'
      +   '<circle cx="72" cy="55.6" r="2.2"/><circle cx="72" cy="244.4" r="2.2"/>'
      + '</g>'
      + '<path d="M21 150 l3.2 4 -3.2 4 -3.2 -4 z" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".4"/>'
      + '<path d="M123 150 l3.2 4 -3.2 4 -3.2 -4 z" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".4"/>'
      /* 底座 + 如意云纹 */
      + '<rect x="31" y="248" width="82" height="6.6" rx="2.8" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".6"/>'
      + '<path d="M37 254.6 H107 L119 266.4 Q121.6 270.8 115.6 272.4 H28.4 Q22.4 270.8 25 266.4 Z" fill="url(#' + u + 'R)" stroke="#7a4f18" stroke-width=".65" stroke-linejoin="round"/>'
      + '<path d="M30 267.2 H114" stroke="#fff0c0" stroke-width=".8" opacity=".55"/>'
      + '<path d="M39 262.6 Q45 259.4 51 262.6 M93 262.6 Q99 259.4 105 262.6" fill="none" stroke="#7a4f18" stroke-width=".55" opacity=".6"/>'
      + '<circle cx="72" cy="273.4" r="4" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".5"/>'
      /* 红流苏（CSS 轻摆） */
      + '<g class="ev3-lant-tassel">'
      +   '<circle cx="72" cy="281" r="5.2" fill="url(#' + u + 'S)" stroke="#7a4f18" stroke-width=".5"/>'
      +   '<path d="M66 285.6 H78 L80 292 H64 Z" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".5" stroke-linejoin="round"/>'
      +   '<path d="M67 292 Q59 312 53 336 Q61 333 66 307 Q68 299 69 292 Z" fill="#b31420"/>'
      +   '<path d="M68.4 292 Q63 316 60 340 Q67 335 70 308 Q71 299 70.6 292 Z" fill="url(#' + u + 'T)"/>'
      +   '<path d="M73.4 292 Q77 316 80 340 Q73 335 71 308 Q70.4 299 70.6 292 Z" fill="#c91d27"/>'
      +   '<path d="M77 292 Q85 312 91 336 Q83 333 78 307 Q76 299 75 292 Z" fill="url(#' + u + 'T)"/>'
      +   '<path d="M70.6 293 Q70 312 71 334 M73.4 293 Q75 313 76.6 332" fill="none" stroke="#ff9a84" stroke-width=".65" opacity=".55"/>'
      +   '<rect x="64.4" y="296.4" width="15.2" height="3" rx="1.5" fill="url(#' + u + 'B)" stroke="#7a4f18" stroke-width=".35"/>'
      + '</g>'
      + '</svg>';
  }
  function lantPath(pts) {
    var d = 'M ' + f1(pts[0].x) + ' ' + f1(pts[0].y), i, n = pts.length;
    for (i = 0; i < n - 1; i++) {
      var p0 = pts[i - 1] || pts[i], p1 = pts[i], p2 = pts[i + 1], p3 = pts[i + 2] || p2;
      var c1x = p1.x + (p2.x - p0.x) / 6, c1y = p1.y + (p2.y - p0.y) / 6;
      var c2x = p2.x - (p3.x - p1.x) / 6, c2y = p2.y - (p3.y - p1.y) / 6;
      d += ' C ' + f1(c1x) + ' ' + f1(c1y) + ' ' + f1(c2x) + ' ' + f1(c2y) + ' ' + f1(p2.x) + ' ' + f1(p2.y);
    }
    return d;
  }
  function lantStar(x, y, r) {
    var q = r * 0.22;
    return 'M' + f1(x) + ' ' + f1(y - r) + ' Q' + f1(x + q) + ' ' + f1(y - q) + ' ' + f1(x + r) + ' ' + f1(y) +
      ' Q' + f1(x + q) + ' ' + f1(y + q) + ' ' + f1(x) + ' ' + f1(y + r) +
      ' Q' + f1(x - q) + ' ' + f1(y + q) + ' ' + f1(x - r) + ' ' + f1(y) +
      ' Q' + f1(x - q) + ' ' + f1(y - q) + ' ' + f1(x) + ' ' + f1(y - r) + ' Z';
  }
  function dressLanterns(sheet) {
    if (!sheet || !sheet.querySelector) return;
    var secs = sheet.querySelectorAll('.ev3-sec[data-cat="cash"]');
    for (var s = 0; s < secs.length; s++) {
      var sec = secs[s];
      var field = sec.querySelector('.ev3-sec-rows');
      if (!field) continue;
      var rows = field.querySelectorAll(':scope > .ev2-row');
      if (!rows.length) continue;
      var i, r;

      /* 1) 场景底图（星河 / 远山 / 雾） */
      var scene = field.querySelector(':scope > .ev3-lant-scene');
      if (!scene) {
        scene = document.createElement('div');
        scene.className = 'ev3-lant-scene';
        scene.setAttribute('aria-hidden', 'true');
        scene.innerHTML = '<i class="v1"></i><i class="v2"></i><i class="mist"></i>';
        field.insertBefore(scene, field.firstChild);
      }
      /* 灵脉不在商城消费绘制 */
      var vines = field.querySelector(':scope > .ev3-mod-vines');
      if (vines && vines.firstChild) { vines.innerHTML = ''; vines.removeAttribute('data-sig'); }

      /* 2) 每盏灯笼：琉璃窗 + 金框 SVG（幂等） */
      for (i = 0; i < rows.length; i++) {
        r = rows[i];
        if (r.getAttribute('data-lant-idx') !== String(i)) r.setAttribute('data-lant-idx', String(i));
        var win = r.querySelector(':scope > .ev3-lant-win');
        if (!win) {
          win = document.createElement('span');
          win.className = 'ev3-lant-win';
          win.setAttribute('aria-hidden', 'true');
          r.insertBefore(win, r.firstChild);
        }
        if (!r.querySelector(':scope > .ev3-lant-frame')) {
          var tmp = document.createElement('span');
          tmp.innerHTML = lantFrameHtml(i);
          r.insertBefore(tmp.firstChild, win.nextSibling);
        }
        /* 左上角金签：复制原 .id 文案（原 .id 在窗内隐藏，避免占标题行宽） */
        var nmEl = r.querySelector(':scope > .ev2-name');
        if (nmEl && nmEl.title !== '点击进入详细设定') nmEl.title = '点击进入详细设定';
        var idEl = r.querySelector(':scope > .ev2-name .id');
        var noEl = r.querySelector(':scope > .ev3-lant-no');
        if (idEl) {
          if (!noEl) { noEl = document.createElement('span'); noEl.className = 'ev3-lant-no'; noEl.setAttribute('aria-hidden', 'true'); r.insertBefore(noEl, win.nextSibling); }
          var noTxt = String(idEl.textContent || '').replace(/\s+/g, '');
          if (noTxt && noEl.textContent !== noTxt) noEl.textContent = noTxt;
        }
      }

      /* 3) 全宽才量位（窄窗走原样式，不设变量） */
      var dlg = sheet.closest ? sheet.closest('.ev3-dlg') : null;
      var narrow = dlg ? dlg.getAttribute('data-narrow') : '0';
      if (narrow !== '0' || sec.hidden || field.offsetParent === null) {
        if (field.style.getPropertyValue('--ls')) field.style.removeProperty('--ls');
        if (field.style.minHeight) field.style.minHeight = '';
        continue;
      }
      var Wc = field.clientWidth;
      if (!(Wc > 100)) continue;
      var ls = Math.max(0.72, Math.min(1.22, (Wc - 56) / 1310));
      var lsStr = ls.toFixed(4);
      if (field.getAttribute('data-ls') !== lsStr) { field.style.setProperty('--ls', lsStr); field.setAttribute('data-ls', lsStr); }

      /* 单板块（商城消费）时把星空场撑到弹窗可用底部，构图如夜景画幅；全部板块视图保持自然高度 */
      var mode = sheet.getAttribute('data-mode');
      if (mode === 'cash' && dlg) {
        var body = dlg.querySelector('.ev3-dlg-body');
        if (body) {
          var fr0 = field.getBoundingClientRect(), br0 = body.getBoundingClientRect();
          var kw = rows[0].offsetWidth / (144 * ls);
          if (!(kw > 0.05)) kw = 1;
          var topIn = (fr0.top - br0.top) / kw + body.scrollTop;
          var avail = Math.floor(body.clientHeight - topIn - 40);
          var hStr = Math.max(300, avail) + 'px';
          if (field.style.minHeight !== hStr) field.style.minHeight = hStr;
        }
      } else if (field.style.minHeight) {
        field.style.minHeight = '';
      }

      /* 4) 金绳吊灯构图：一根「椭圆弧」金绳从左上角起笔、垂成圆润椭圆弧度再挑回右上角（一笔弧线，不分段、不折弯）；
            九盏灯笼大小一致，各自用长短不一的吊绳挂在金绳上（高低错落 + 沿椭圆切线倾斜，不平行）
            - 椭圆弧：x=xc+a*cosθ, y=yc+b*sinθ 的下半弧；取 a=xc/0.9（左右各探出画面外一点），
              弧顶(左右边)在 edgeY、中心最大垂度 sagVis（em）；边界处自然带 25° 左右斜切，和画面左右上角接好
            - 吊绳：DROP9 逐盏不同（em），随场地高度按预算缩放，保证不压底、不出场
            - 每盏：--ly 让吊环落到「绳弧 + 吊绳长度」位置；--lr 取椭圆切线角 × 0.82，再反算旋转后吊环横移 */
      var fEm = field.clientHeight / (10 * ls);
      var nR = rows.length;
      var H_LANT = 34, RING_Y = 0.7;          /* 灯笼高 / 吊环局部 y（em） */
      var edgeY = 1.5;                        /* 金绳在左右边线处的高度（em，贴近左右上角） */
      var DROP9 = [1.5, 2.8, 1.9, 3.4, 2.3, 3.1, 1.6, 2.6, 1.4]; /* 九盏吊绳长短（em）：各不相同 */
      var emPx = 10 * ls;
      var half = (nR - 1) / 2;
      var dropArr = [], dropMax = 0, dv;
      for (i = 0; i < nR; i++) {
        dv = nR === 9 ? DROP9[i] : 1.2 + ((i * 37 + 11) % 23) / 23 * 2.2;
        dropArr.push(dv);
        if (dv > dropMax) dropMax = dv;
      }
      var avail = fEm - edgeY - (H_LANT - RING_Y) - 2.2;   /* 弧垂 + 最长吊绳 的可用高度 */
      var sagVis = Math.max(3.2, Math.min(10.2, fEm * 0.155));
      if (avail > 1 && sagVis > avail * 0.72) sagVis = Math.max(2.2, avail * 0.72);
      var kd = dropMax > 0 ? Math.max(0, Math.min(1, (avail - sagVis) / dropMax)) : 0;
      for (i = 0; i < nR; i++) dropArr[i] *= kd;

      var fr = field.getBoundingClientRect();
      var W = Math.round(fr.width), H = Math.round(fr.height);
      var xc = W / 2;
      var K90 = 0.90;                                    /* xc/a：<1 让椭圆弧与左右边斜切相交 */
      var q90 = Math.sqrt(1 - K90 * K90);
      var aPx = xc / K90;
      var sagPx = sagVis * emPx;
      var bPx = sagPx / (1 - q90);
      var ycPx = edgeY * emPx + sagPx - bPx;
      var ropeYAt = function (x) {
        var u = (x - xc) / aPx;
        if (u < -0.999) u = -0.999; else if (u > 0.999) u = 0.999;
        return ycPx + bPx * Math.sqrt(1 - u * u);
      };
      var slopeFn = function (x) {
        var u = (x - xc) / aPx;
        if (u < -0.999) u = -0.999; else if (u > 0.999) u = 0.999;
        return bPx * (xc - x) / (aPx * aPx * Math.sqrt(1 - u * u));
      };

      /* 先归零再量各列几何中心（绕中心旋转不改变中心点） */
      for (i = 0; i < nR; i++) { rows[i].style.setProperty('--ly', '0em'); rows[i].style.setProperty('--lr', '0deg'); }
      var cArr = [];
      for (i = 0; i < nR; i++) {
        var rb = rows[i].getBoundingClientRect();
        cArr.push({ x: rb.left + rb.width / 2 - fr.left, y: rb.top + rb.height / 2 - fr.top });
      }
      var hookOff = (0.5 - RING_Y / H_LANT) * H_LANT * emPx; /* 中心 → 吊环（px） */
      var att = [], ring = [];
      for (i = 0; i < nR; i++) {
        var cx = cArr[i].x, hax = cx, tDeg = 0, tRad = 0, slp;
        for (var it = 0; it < 3; it++) {
          slp = slopeFn(hax);
          tDeg = Math.atan(slp) * 180 / Math.PI * 0.82;
          tDeg = Math.max(-14, Math.min(14, tDeg));
          tRad = tDeg * Math.PI / 180;
          hax = cx + hookOff * Math.sin(tRad);
        }
        var ropeY = ropeYAt(hax);
        var ringY = ropeY + dropArr[i] * emPx;
        var ctrY = ringY + hookOff * Math.cos(tRad);
        rows[i].style.setProperty('--ly', ((ctrY - cArr[i].y) / emPx).toFixed(3) + 'em');
        rows[i].style.setProperty('--lr', tDeg.toFixed(2) + 'deg');
        att.push({ x: hax, y: ropeY });
        ring.push({ x: hax, y: ringY });
      }

      /* 5) 金绳（椭圆弧一笔画成）/ 星结 / 吊绳 / 垂珠：弧线过每个挂点，两端贴左右上角出画 */
      if (nR < 2) continue;
      var sK = ls;
      var xs = [-3, W + 3], si;
      for (si = 1; si <= 72; si++) xs.push(W * si / 73);
      for (i = 0; i < att.length; i++) xs.push(att[i].x);
      xs.sort(function (p, q) { return p - q; });
      var pts = [], lastX = -1e9;
      for (i = 0; i < xs.length; i++) {
        if (xs[i] - lastX < 0.05) continue;
        lastX = xs[i];
        pts.push({ x: xs[i], y: ropeYAt(xs[i]) });
      }
      var d = lantPath(pts);
      var html = '<path class="ev3-lr-glow" d="' + d + '"/>'
        + '<path class="ev3-lr-dark" d="' + d + '"/>'
        + '<path class="ev3-lr-main" d="' + d + '"/>'
        + '<path class="ev3-lr-hi" d="' + d + '"/>';
      for (i = 0; i < att.length - 1; i++) {
        var a0 = att[i], a1 = att[i + 1];
        var mx = (a0.x + a1.x) / 2, my = ropeYAt(mx) + 1.2 * sK;
        html += '<path class="ev3-lr-string" d="M' + f1(mx) + ' ' + f1(my) + ' v' + f1(7 * sK) + '"/>'
          + '<circle class="ev3-lr-drop" cx="' + f1(mx) + '" cy="' + f1(my + 8.2 * sK) + '" r="' + f1(2.2 * sK) + '"/>'
          + '<circle class="ev3-lr-drop2" cx="' + f1(mx) + '" cy="' + f1(my + 12.4 * sK) + '" r="' + f1(1.25 * sK) + '"/>'
          + '<circle class="ev3-lr-spark" cx="' + f1(mx + ((i % 2) ? 3.4 : -3.4) * sK) + '" cy="' + f1(my - (7 + (i % 3) * 2.4) * sK) + '" r="' + f1(1.1 * sK) + '" style="animation-delay:-' + (i * 0.47).toFixed(2) + 's"/>';
      }
      for (i = 0; i < att.length; i++) {
        var ax = att[i].x, ay = att[i].y;
        var cy2 = Math.max(ay + 2 * sK, ring[i].y - 4.6 * sK);
        html += '<path class="ev3-lr-cordD" d="M' + f1(ax) + ' ' + f1(ay) + ' V' + f1(cy2) + '"/>'
          + '<path class="ev3-lr-cord" d="M' + f1(ax) + ' ' + f1(ay) + ' V' + f1(cy2) + '"/>'
          + '<g class="ev3-lr-knotg">'
          + '<path class="ev3-lr-knot" d="' + lantStar(ax, ay, 6.6 * sK) + '"/>'
          + '<circle class="ev3-lr-core" cx="' + f1(ax) + '" cy="' + f1(ay) + '" r="' + f1(1.8 * sK) + '"/>'
          + '</g>'
          + '<circle class="ev3-lr-bead" cx="' + f1(ax) + '" cy="' + f1(cy2) + '" r="' + f1(1.9 * sK) + '"/>';
      }
      var vb = '0 0 ' + W + ' ' + H;
      var ropeEl = field.querySelector(':scope > .ev3-lant-rope');
      if (!ropeEl) {
        var tmpR = document.createElement('span');
        tmpR.innerHTML = '<svg class="ev3-lant-rope" aria-hidden="true" focusable="false"></svg>';
        ropeEl = tmpR.firstChild;
        field.appendChild(ropeEl);
      }
      if (ropeEl.getAttribute('viewBox') !== vb) { ropeEl.setAttribute('viewBox', vb); ropeEl.setAttribute('width', W); ropeEl.setAttribute('height', H); }
      if (ropeEl.getAttribute('data-sig') !== html) { ropeEl.innerHTML = html; ropeEl.setAttribute('data-sig', html); }
    }
  }
  /* s286：门名拆行规则 —— 带括号副题的断在「（」前（疯狂疲劳值 /（燃烧疲劳））；带 " / " 的长名断在斜杠前 */
  function splitGateTitle(raw) {
    var m = /^(.+?)(（[^（）]+）)$/.exec(raw);
    if (m) return [m[1].replace(/\s+$/, ''), m[2]];
    var k = raw.indexOf(' / ');
    if (k > 0) return [raw.slice(0, k), '/ ' + raw.slice(k + 3)];
    return [raw];
  }
  /* s283：成长经验 · 双鎏金画环 —— 直接铺两张一模一样的参考图画环（/ev2_img/growth_ring.jpg）：
       每张画环 = 6 扇门框（顶中 / 左上 / 右上 / 左下 / 右下 / 底中）+ 中心圆（DNF 圆章，左右各一份完全相同）；
       门框里只替换内容：门画 / 活动名 / 介绍 / 参数徽章 / 展开键 / 开关。 */
  function dressGrowth(sheet) {
    if (!sheet || !sheet.querySelector) return;
    var secs = sheet.querySelectorAll('.ev3-sec[data-cat="growth"]');
    for (var s = 0; s < secs.length; s++) {
      var field = secs[s].querySelector('.ev3-sec-rows');
      if (!field) continue;
      var core = field.querySelector('.ev3-mod-core');
      /* 1) 两个画环容器（左环 / 右环） */
      var ring0 = field.querySelector(':scope > .ev3-ring[data-ring="0"]');
      var ring1 = field.querySelector(':scope > .ev3-ring[data-ring="1"]');
      if (!ring0) { ring0 = document.createElement('div'); ring0.className = 'ev3-ring'; ring0.setAttribute('data-ring', '0'); field.insertBefore(ring0, field.firstChild); }
      if (!ring1) { ring1 = document.createElement('div'); ring1.className = 'ev3-ring'; ring1.setAttribute('data-ring', '1'); field.insertBefore(ring1, ring0.nextSibling); }
      /* 2) 中心 DNF 圆章：原件放左环，右环放一份一模一样的副本 */
      if (core) {
        if (core.parentNode !== ring0) ring0.appendChild(core);
        var oldClone = ring1.querySelector(':scope > .ev3-mod-core');
        if (!oldClone || oldClone.innerHTML !== core.innerHTML) {
          if (oldClone && oldClone.parentNode) oldClone.parentNode.removeChild(oldClone);
          ring1.appendChild(core.cloneNode(true));
        }
      }
      ensureBloodColumn(field);
      /* 3) 12 扇门（活动行）按 6 + 6 放进两个画环，槽位 data-slot 0..5 对齐参考图门框 */
      var rows = [].slice.call(field.querySelectorAll('.ev2-row'));
      for (var i = 0; i < rows.length; i++) {
        var r = rows[i], left = i < 6, j = left ? i : i - 6;
        var nc = String(left ? 1 : 3), nr = String(j + 1);
        if (r.style.gridColumn) r.style.gridColumn = '';
        if (r.style.gridRow) r.style.gridRow = '';
        if (r.style.getPropertyValue('--nc') !== nc) r.style.setProperty('--nc', nc);
        if (r.style.getPropertyValue('--nr') !== nr) r.style.setProperty('--nr', nr);
        var slot = String(i % 6);
        if (r.getAttribute('data-slot') !== slot) r.setAttribute('data-slot', slot);
        var target = left ? ring0 : ring1;
        if (r.parentNode !== target) target.appendChild(r);
        var id = r.getAttribute('data-id') || '';
        var ga = r.querySelector(':scope > .ev3-gate-art');
        if (!ga || !ga.querySelector(':scope > .ev3-gate-pic')) {
          if (ga && ga.parentNode) ga.parentNode.removeChild(ga);
          var box = document.createElement('div');
          box.innerHTML = gateArtHtml(id);
          if (box.firstChild) r.insertBefore(box.firstChild, r.firstChild);
        }
        /* s286：门名标题 —— 一行放不下拆成两行（居中显示：疯狂疲劳值 /（燃烧疲劳）、暗夜使者升级活动 / / 越战越勇） */
        var nm = r.querySelector(':scope > .ev2-name');
        if (nm) {
          var raw = '', ncs = [].slice.call(nm.childNodes), ni;
          for (ni = 0; ni < ncs.length; ni++) if (ncs[ni].nodeType === 3) raw += ncs[ni].nodeValue;
          raw = raw.replace(/\s+/g, ' ').trim();
          if (raw && nm.getAttribute('data-ev3-raw') !== raw) {
            nm.setAttribute('data-ev3-raw', raw);
            for (ni = ncs.length - 1; ni >= 0; ni--) if (ncs[ni].nodeType === 3) nm.removeChild(ncs[ni]);
            var oldP = nm.querySelectorAll(':scope > .ev3-nm'), pi;
            for (pi = 0; pi < oldP.length; pi++) oldP[pi].parentNode.removeChild(oldP[pi]);
            var parts = splitGateTitle(raw);
            for (pi = 0; pi < parts.length; pi++) {
              var sp = document.createElement('span');
              sp.className = 'ev3-nm';
              sp.textContent = parts[pi];
              nm.appendChild(sp);
            }
            nm.classList.toggle('ev3-nm-multi', parts.length > 1);
            r.classList.toggle('ev3-nm-multi-row', parts.length > 1);
          }
        }
        /* s286：参数便签过长（如「2 任务 · 100 金」）自动收一档，避免被省略号截断 */
        var chip = r.querySelector(':scope > .ev2-chip');
        if (chip && chip.clientWidth > 0) {
          chip.classList.remove('ev3-chip-fit');
          if (chip.scrollWidth > chip.clientWidth + 1) chip.classList.add('ev3-chip-fit');
        }
      }
      /* 4) 展开的详解卷轴移到场地末尾（全宽），并给对应门打 .ev3-open（代替相邻选择器） */
      var openIds = {}, dets = field.querySelectorAll('.ev2-detail');
      for (var d = 0; d < dets.length; d++) {
        openIds[dets[d].getAttribute('data-ev2-detail') || ''] = 1;
        if (dets[d].parentNode !== field) field.appendChild(dets[d]);
      }
      var allRows = field.querySelectorAll('.ev2-row');
      for (var k = 0; k < allRows.length; k++) {
        var on = !!openIds[allRows[k].getAttribute('data-id') || ''];
        if (allRows[k].classList.contains('ev3-open') !== on) allRows[k].classList.toggle('ev3-open', on);
      }
    }
  }

  function modCoreHtml(cat, st, mm) {
    var img = MOD_IMG[cat];
    var art = img
      ? '<img src="' + img + '" alt="" loading="lazy" draggable="false">'
      : (MOD_ART[cat] || MOD_ART.all);
    return '<span class="ev3-mod-core" aria-hidden="true"><span class="ev3-mod-core-halo"></span>'
      + '<span class="ev3-mod-core-art' + (img ? ' ev3-core-img' : '') + '">' + art + '</span>'
      + '<span class="ev3-mod-core-t"><b>' + escHtml(mm.name) + '</b><em>' + st.rows + ' 项 · ' + st.on + ' 生效</em></span></span>';
  }

  /* 弹窗背景星盘：外圈刻度 + 十二月珠 + 双正方八芒 + 二十四芒 + 内星 + 十字轴；三层反向慢转 */
  function astroMarkup() {
    var t = '', i, a, r1, r2, beads = '', rays = '';
    for (i = 0; i < 120; i++) {
      a = i * 3 * Math.PI / 180;
      r1 = 288; r2 = 288 - (i % 10 === 0 ? 24 : i % 5 === 0 ? 15 : 7);
      t += '<path d="M' + f1(300 + Math.sin(a) * r1) + ' ' + f1(300 - Math.cos(a) * r1) + 'L' + f1(300 + Math.sin(a) * r2) + ' ' + f1(300 - Math.cos(a) * r2) + '"/>';
    }
    for (i = 0; i < 12; i++) {
      a = i * Math.PI / 6;
      beads += '<circle cx="' + f1(300 + Math.sin(a) * 238) + '" cy="' + f1(300 - Math.cos(a) * 238) + '" r="' + (i % 3 === 0 ? 5.4 : 3) + '"/>';
    }
    for (i = 0; i < 24; i++) {
      a = (i * 15 + 7.5) * Math.PI / 180;
      rays += '<path d="M' + f1(300 + Math.sin(a) * 150) + ' ' + f1(300 - Math.cos(a) * 150) + 'L' + f1(300 + Math.sin(a) * 204) + ' ' + f1(300 - Math.cos(a) * 204) + '"/>';
    }
    var sq = function (deg, r) {
      var p = [], k, an;
      for (k = 0; k < 4; k++) { an = (deg + k * 90) * Math.PI / 180; p.push(f1(300 + Math.sin(an) * r) + ',' + f1(300 - Math.cos(an) * r)); }
      return p.join(' ');
    };
    var star = [], k, ang, rr;
    for (k = 0; k < 16; k++) { ang = (k * 22.5 + 11.25) * Math.PI / 180; rr = k % 2 ? 44 : 120; star.push(f1(300 + Math.sin(ang) * rr) + ',' + f1(300 - Math.cos(ang) * rr)); }
    return '<svg viewBox="0 0 600 600" aria-hidden="true" focusable="false">'
      + '<g class="ev3-astro-g ev3-astro-g1">'
      + '<circle cx="300" cy="300" r="290"/><circle cx="300" cy="300" r="268" class="dash"/>'
      + '<g class="tick">' + t + '</g>'
      + '<g class="bead">' + beads + '</g>'
      + '</g>'
      + '<g class="ev3-astro-g ev3-astro-g2">'
      + '<circle cx="300" cy="300" r="214" class="dash"/>'
      + '<polygon points="' + sq(0, 204) + '"/><polygon points="' + sq(45, 204) + '"/>'
      + '<g class="ray">' + rays + '</g>'
      + '</g>'
      + '<g class="ev3-astro-g ev3-astro-g3">'
      + '<circle cx="300" cy="300" r="128" class="dash"/>'
      + '<polygon class="star" points="' + star.join(' ') + '"/>'
      + '<path class="ax" d="M300 196V404M196 300H404"/>'
      + '<path class="ax" d="M236 236L364 364M364 236L236 364"/>'
      + '<circle cx="300" cy="300" r="34" class="dash"/><circle cx="300" cy="300" r="7" class="core"/>'
      + '</g></svg>';
  }

  var SET_SKELETON = '<div class="ev3-set-top">'
    + '<button type="button" class="ev3-set-crest" data-ev3-entry="1" title="再点收起弹窗" aria-label="再点收起弹窗">' + CROSS_SVG + '</button>'
    + '<div class="ev3-set-tt"><h3 class="ev3-set-h3"><b class="ev3-set-nm">详细设置</b><em class="ev3-set-sub2">逐活动专属配置 · 时段 / 频道 / 奖励 / 概率</em></h3>'
    + '<p class="ev3-set-sub">点上方活动徽章切换专属面板；常规活动（仅开关 / 数值）回上层活动明细直接调节</p></div>'
    + '<button type="button" class="ev3-back" data-ev3-step="sheet" title="返回上层菜单 · 活动明细" aria-label="返回上层菜单"><svg class="ev3-back-ico" viewBox="0 0 24 24" aria-hidden="true"><path d="M19 12H6"/><path d="M11.6 6.4 6 12l5.6 5.6"/></svg><span>返回上层菜单</span></button>'
    + '<span class="ev3-set-beads" aria-hidden="true"></span>'
    + '</div>'
    + '<div class="ev3-set-orig"></div>'
    + '<section class="ev3-set-x">'
    + '<span class="ev3-x-wm" aria-hidden="true"></span>'
    + '<header class="ev3-xhd"><span class="ev3-xhd-ico" aria-hidden="true">' + CROSS_SVG + '</span>'
    + '<h4>专属配置<em class="ev3-xcount"></em></h4>'
    + '<span class="ev3-xhd-tip">点选活动 → 调出该行的时段 / 频道 / 奖励 / 概率面板</span></header>'
    + '<div class="ev3-xchips" role="group" aria-label="专属配置活动"></div>'
    + '<div class="ev3-xempty"></div>'
    + '<div class="ev3-xview" hidden></div>'
    + '</section>';

  var animTimer = 0;

  function ensureModal(root) {
    var modal = null, kids = root.children, i;
    for (i = 0; i < kids.length; i++) if (kids[i].classList && kids[i].classList.contains('ev3-modal')) { modal = kids[i]; break; }
    if (modal) return modal;
    modal = document.createElement('div');
    modal.className = 'ev3-modal';
    modal.hidden = true;
    modal.setAttribute('data-view', 'sheet');
    modal.innerHTML = '<div class="ev3-dlg" role="dialog" aria-label="活动板块弹窗">'
      + '<div class="ev3-dlg-astro" aria-hidden="true">' + astroMarkup() + '</div>'
      + '<div class="ev3-dlg-rays" aria-hidden="true"></div>'
      + '<div class="ev3-dlg-bezel" aria-hidden="true"></div>'
      + '<span class="ev3-seal" aria-hidden="true">' + CROSS_SVG + '</span>'
      + '<span class="ev3-orn ev3-orn-tl" aria-hidden="true">' + CROSS_SVG + '</span>'
      + '<span class="ev3-orn ev3-orn-tr" aria-hidden="true">' + CROSS_SVG + '</span>'
      + '<span class="ev3-orn ev3-orn-bl" aria-hidden="true">' + CROSS_SVG + '</span>'
      + '<span class="ev3-orn ev3-orn-br" aria-hidden="true">' + CROSS_SVG + '</span>'
      + '<div class="ev3-rosary" aria-hidden="true">' + ROSARY_SVG + '</div>'
      + '<button type="button" class="ev3-xbtn" data-ev3-close aria-label="收起弹窗" title="收起弹窗（Esc）">✕</button>'
      + '<div class="ev3-scroll" role="separator" aria-orientation="vertical" aria-label="卷轴拉伸：拖动调整弹窗宽度（中轴线 ↔ 右侧边界），双击恢复最大" aria-valuemin="0" aria-valuemax="100" aria-valuenow="100" tabindex="0" data-ev3-scroll="1" title="卷轴拉伸：按住拖动 · 双击恢复最大 · ←/→ 微调">'
      + '<i class="ev3-sc-cap ev3-sc-cap-t" aria-hidden="true"></i><i class="ev3-sc-rod" aria-hidden="true"></i><i class="ev3-sc-beads" aria-hidden="true"></i><span class="ev3-sc-grip" aria-hidden="true">' + CROSS_SVG + '</span><i class="ev3-sc-cap ev3-sc-cap-b" aria-hidden="true"></i>'
      + '</div>'
      + '<div class="ev3-dlg-body">'
      + '<div class="ev3-sheet-host"><div class="ev3-sheet-wrap"></div></div>'
      + '<div class="ev3-set" hidden></div>'
      + '</div>'
      + '</div>'
      + '<div class="ev3-axis" aria-hidden="true"></div>'   /* 仅作中轴 x 坐标锚（无视觉：虚线已去掉） */
      + '<svg class="ev3-tether" aria-hidden="true"><path class="ev3-tether-line"/></svg>';
    root.appendChild(modal);
    return modal;
  }

  /* 原「详细配置」面板整体搬进弹窗：panel1（运营活动开关）原样保留；panel2（活动列表）只取表格
     —— 表格元素本身搬家（#eventsTable 上挂的委托监听不丢），平时整表隐藏，只在「专属配置」聚焦行时显示该行 */
  function ensureSetView(root, modal) {
    var set = modal.querySelector('.ev3-set');
    if (!set) return null;
    if (set.getAttribute('data-ready') === '1') return set;
    var legacy = document.getElementById('ev2Legacy');
    if (!legacy) return null;
    set.innerHTML = SET_SKELETON;
    var panels = legacy.querySelectorAll(':scope > .panel');
    if (panels[0]) {
      set.querySelector('.ev3-set-orig').appendChild(panels[0]);
      /* 原来那大段「说明」收进可展开折叠条：默认收起、内容原样保留（点开即见全文） */
      var hint = panels[0].querySelector(':scope > .hint');
      if (hint && !hint.parentNode.classList.contains('ev3-fold')) {
        var fold = document.createElement('details');
        fold.className = 'ev3-fold';
        var sum = document.createElement('summary');
        sum.textContent = '原说明全文 · 总开关 / 参数怎么改 / 活动 5 · 6 · 12 · 66 细节（点开查看）';
        fold.appendChild(sum);
        hint.parentNode.insertBefore(fold, hint);
        fold.appendChild(hint);
      }
    }
    var tw = panels[1] ? panels[1].querySelector('.table-wrap') : null;
    if (tw) set.querySelector('.ev3-xview').appendChild(tw);
    set.setAttribute('data-ready', '1');
    return set;
  }

  /* 有专属配置面板的活动行：说明列里有专属控件，或参数列不是标准「数值 + 应用」行 */
  function rowIsSpecial(r) {
    if (!r) return false;
    var w = r.querySelector('td.wrap');
    /* s288c：说明列被 .ev3-wm-body 包过一层 —— 忽略这层包装，其余元素判定保持原样 */
    if (w && w.querySelector('*:not(.ev3-wm-body)')) return true;
    var p = r.querySelector('.ev-param-cell');
    if (!p) return false;
    return !!(p.querySelector('.ev-gift-box, .ev-guide-box, .ev-pot-box') || p.querySelector('input:not(.ev-param), select, textarea'));
  }

  function refreshSet(root, modal, display) {
    var set = modal.querySelector('.ev3-set');
    if (!set || set.getAttribute('data-ready') !== '1') return;
    var table = set.querySelector('#eventsTable');
    if (!table) return;
    var rows = table.querySelectorAll('tbody tr[data-id]');
    var list = [], i, r;
    for (i = 0; i < rows.length; i++) {
      r = rows[i];
      if (!rowIsSpecial(r)) continue;
      var id = Number(r.getAttribute('data-id'));
      var meta = (window.EV2_META && window.EV2_META.events && window.EV2_META.events[id]) || {};
      if (display && display !== 'all' && meta.cat && meta.cat !== display) continue;
      var nmEl = r.querySelector('.ev-name b');
      list.push({ id: id, cat: meta.cat || '', name: String((nmEl && nmEl.textContent) || ('#' + id)).replace(/^\s+|\s+$/g, '') });
    }
    var rowId = Number(treeState.row) || 0, found = false;
    for (i = 0; i < list.length; i++) if (list[i].id === rowId) { found = true; break; }
    /* s283c：成长门卡点开的行若不在专属配置名单里（标准数值参数活动），只要活动列表里有这一行也照样聚焦展示 */
    if (!found && rowId && table.querySelector('tbody tr[data-id="' + rowId + '"]')) found = true;
    if (!found) { rowId = 0; treeState.row = 0; }

    /* 专属配置纹章：聚焦行所属板块（无聚焦则当前板块 / 全部） */
    var xCat = display || 'all';
    for (i = 0; i < list.length; i++) if (list[i].id === rowId) { xCat = list[i].cat || xCat; break; }
    var xsec = set.querySelector('.ev3-set-x');
    if (xsec) {
      if (xsec.getAttribute('data-cat') !== xCat) xsec.setAttribute('data-cat', xCat);
      if (xsec.getAttribute('data-sigil') !== xCat) {
        xsec.setAttribute('data-sigil', xCat);
        var xico = xsec.querySelector('.ev3-xhd-ico');
        if (xico) xico.innerHTML = sigilSvg(xCat);
        var xwm = xsec.querySelector('.ev3-x-wm');
        if (xwm) xwm.innerHTML = sigilSvg(xCat);
      }
    }

    var sig = display + '|' + rowId + '|' + list.map(function (x) { return x.id; }).join(',');
    if (set.getAttribute('data-sig') !== sig) {
      set.setAttribute('data-sig', sig);
      var chips = '';
      list.forEach(function (x) {
        chips += '<button type="button" class="ev3-xchip' + (x.id === rowId ? ' on' : '') + '" data-ev3-row="' + x.id + '" data-cat="' + escHtml(x.cat) + '" aria-pressed="' + (x.id === rowId) + '"><i aria-hidden="true"></i><b>#' + x.id + '</b><span>' + escHtml(x.name) + '</span></button>';
      });
      var chipsBox = set.querySelector('.ev3-xchips');
      if (chipsBox && chipsBox.innerHTML !== chips) chipsBox.innerHTML = chips;
      if (chipsBox) chipsBox.hidden = !list.length;
      var cnt = set.querySelector('.ev3-xcount');
      if (cnt) cnt.textContent = list.length ? '· ' + list.length + ' 项' : '· 本板块无专属面板';
      var empty = set.querySelector('.ev3-xempty');
      if (empty) {
        empty.hidden = !!rowId;   /* 无聚焦行时常驻提示：有列表=引导选一项，无列表=说明本板块无专属面板 */
        empty.textContent = list.length ? '从上方选一项活动调出它的专属面板（时段 / 频道 / 奖励 / 概率）' : '本板块的活动只需开关与数值参数，在上层「活动明细」里直接调节即可';
      }
      var nmEl2 = set.querySelector('.ev3-set-nm');
      if (nmEl2) nmEl2.textContent = display === 'all' ? '详细设置 · 全部板块' : ('详细设置 · ' + modInfo(display).name);
    }

    /* 聚焦行标记：表格每次被原逻辑重渲染后都要重新打上 */
    var shown = null;
    for (i = 0; i < rows.length; i++) {
      r = rows[i];
      var want = rowId && Number(r.getAttribute('data-id')) === rowId ? '1' : '0';
      if ((r.getAttribute('data-ev3-show') || '0') !== want) r.setAttribute('data-ev3-show', want);
      if (want === '1') shown = r;
    }
    /* s288c：把聚焦行说明列包一层 .ev3-wm-body，保持 <b>/<br> 行内混排并在中段垂直居中 */
    if (shown) {
      var wm = shown.querySelector('td.wrap');
      if (wm && !wm.querySelector(':scope > .ev3-wm-body')) {
        var wb = document.createElement('div');
        wb.className = 'ev3-wm-body';
        while (wm.firstChild) wb.appendChild(wm.firstChild);
        wm.appendChild(wb);
      }
    }
    var xview = set.querySelector('.ev3-xview');
    if (xview) xview.hidden = !(rowId && shown);
  }

  function syncModalView(root, modal, view) {
    var isSet = view === 'set';
    var host = modal.querySelector('.ev3-sheet-host');
    var set = modal.querySelector('.ev3-set');
    if (host) host.hidden = isSet;
    if (set) set.hidden = !isSet;
    var sheet = modal.querySelector('.ev3-sheet');
    if (sheet) {
      var steps = sheet.querySelectorAll('.ev3-step');
      for (var i = 0; i < steps.length; i++) {
        var on = steps[i].getAttribute('data-ev3-step') === view;
        if (steps[i].classList.contains('on') !== on) steps[i].classList.toggle('on', on);
        if (on) steps[i].setAttribute('aria-current', 'step');
        else if (steps[i].hasAttribute('aria-current')) steps[i].removeAttribute('aria-current');
      }
    }
    var body = modal.querySelector('.ev3-dlg-body');
    if (body && body.getAttribute('data-view') !== view) { body.setAttribute('data-view', view); body.scrollTop = 0; }
  }

  function entryRect(cols, cat) {
    var el = cat === 'all' ? cols.querySelector('.ev3-heart') : cols.querySelector('.ev2-panel[data-cat="' + cat + '"]');
    if (!el || !el.getBoundingClientRect) return null;
    var r = el.getBoundingClientRect();
    if (!(r.width > 0)) return null;
    return { x: r.left + r.width / 2, y: r.top + r.height / 2, r: r.width / 2 };
  }
  function rectHitsCircle(l, t, w, h, c, pad) {
    var nx = Math.max(l, Math.min(c.x, l + w));
    var ny = Math.max(t, Math.min(c.y, t + h));
    var dx = c.x - nx, dy = c.y - ny, rr = c.r + (pad || 0);
    return dx * dx + dy * dy < rr * rr;
  }

  /* s283b：成长经验双画环 —— 撑满弹窗可用高度、构图贴底。
     以画环参考图比例（832:830）为基准：能按高撑满就高度撑满（宽按比例略放宽至不超场地），
     宽受限时按比例定高；量取用 offsetTop/offsetHeight（不受入场 transform 动画影响），
     若仍会顶出纵向滚动条则自动回收超出量。画环变量写在场地 --ring-w / --ring-h 上。 */
  function fitGrowthRings(modal) {
    if (!modal) return;
    var sheet = modal.querySelector('.ev3-sheet');
    if (!sheet || sheet.offsetParent === null) return;
    var sec = sheet.querySelector('.ev3-sec[data-cat="growth"]');
    var field = sec && sec.querySelector('.ev3-sec-rows');
    var dlg = modal.querySelector('.ev3-dlg');
    if (!sec || sec.hidden || sec.offsetParent === null || !field || !dlg) {
      if (sheet.hasAttribute('data-ringfit')) sheet.removeAttribute('data-ringfit');
      return;
    }
    if (sheet.getAttribute('data-mode') !== 'growth' || dlg.getAttribute('data-narrow') !== '0') {
      if (sheet.hasAttribute('data-ringfit')) sheet.removeAttribute('data-ringfit');
      if (field.style.getPropertyValue('--ring-w')) field.style.removeProperty('--ring-w');
      if (field.style.getPropertyValue('--ring-h')) field.style.removeProperty('--ring-h');
      if (field.style.getPropertyValue('--u')) field.style.removeProperty('--u');
      return;
    }
    var body = modal.querySelector('.ev3-dlg-body');
    if (!body) return;
    function offTop(el, stop) { var y = 0, n = el, k = 0; while (n && n !== stop && k++ < 24) { y += n.offsetTop || 0; n = n.offsetParent; } return y; }
    var RATIO = 830 / 832, GAP = 12, BREAK = 1.32, BOT = 8;
    var dets = field.querySelectorAll(':scope > .ev2-detail'), keep = [], st = body.scrollTop, i;
    for (i = 0; i < dets.length; i++) { keep.push([dets[i], dets[i].style.display]); dets[i].style.display = 'none'; }
    if (!sheet.hasAttribute('data-ringfit')) sheet.setAttribute('data-ringfit', '1');
    var topIn = offTop(field, body);
    if (field.clientWidth > 120) {
      var SAFE = 6;   /* 两环 + 间距留 6px 余量，避免亚像素取整挤出横向滚动 */
      var avail = Math.max(240, body.clientHeight - topIn - BOT);
      var size = function (hh) {
        /* 尽量铺满：环宽 = 场地对半（铺到左右边），环高 = 可用高度；参考图随环拉宽（圆形略呈椭圆，按用户要求可接受）；
           超宽屏（宽/高 > 1.32）才收窄，避免拉成细长条 */
        var maxW = Math.floor((field.clientWidth - GAP - SAFE) / 2);
        var w = maxW, h = hh;
        if (w > hh * BREAK) w = Math.floor(hh * BREAK);
        return [w, h];
      };
      var sz = size(avail), w = sz[0], h = sz[1];
      field.style.setProperty('--ring-w', w + 'px');
      field.style.setProperty('--ring-h', h + 'px');
      var over = body.scrollHeight - body.clientHeight;
      if (over > 0) {
        /* 顶出滚动条：高度回收超出量；滚动条消失后场地变宽，按新宽度重算环宽 */
        h = Math.max(260, h - over - 2);
        field.style.setProperty('--ring-h', h + 'px');
        w = Math.min(Math.floor(h * BREAK), Math.floor((field.clientWidth - GAP - SAFE) / 2));
        field.style.setProperty('--ring-w', w + 'px');
        var over2 = body.scrollHeight - body.clientHeight;
        if (over2 > 0) field.style.setProperty('--ring-h', Math.max(260, h - over2 - 2) + 'px');
      }
      /* 字号/间距基准 --u：随环宽走，但环被压扁（宽高比过大）时按高度收敛，保证门内文字不挤不裁 */
      var wFinal = parseFloat(field.style.getPropertyValue('--ring-w')) || w;
      var hFinal = parseFloat(field.style.getPropertyValue('--ring-h')) || h;
      field.style.setProperty('--u', (Math.min(wFinal, hFinal * 1.06) / 100).toFixed(3) + 'px');
    }
    for (i = 0; i < keep.length; i++) keep[i][0].style.display = keep[i][1];
    if (body.scrollTop !== st) body.scrollTop = st;
  }

  /* 摆位（s277）：左沿钉在左留边；右沿由卷轴决定 —— 默认拉到右边界（满宽），可向左卷回到中轴线；
     高度恒占满可用高（留出底部垂挂念珠） */
  function placeDialog(root, cols, modal) {
    var dlg = modal.querySelector('.ev3-dlg');
    if (!dlg) return;
    var mt = dlgMetrics(cols);
    /* s293：详细设置视图（data-view=set）→ 全页面铺满视口（100vw×100vh），无暗幕无留边 */
    if (modal.getAttribute('data-view') === 'set') {
      dlg.style.width = mt.vw + 'px'; dlg.style.maxWidth = mt.vw + 'px';
      dlg.style.height = mt.vh + 'px'; dlg.style.maxHeight = mt.vh + 'px';
      dlg.style.left = '0px'; dlg.style.top = '0px';
      dlg.style.transformOrigin = '50% 50%';
      dlg.setAttribute('data-narrow', '0');
      dlg.setAttribute('data-w', String(mt.vw));
      dlg.setAttribute('data-pos', '0,0,' + mt.vw + ',' + mt.vh);
      return;
    }
    var vw = mt.vw, vh = mt.vh, M = mt.M, P = DIALOG.pendant, axis = mt.axis;
    var w = dlgWidthFor(readDlgFrac(), mt);
    var maxH = Math.max(220, vh - M * 2 - P);
    var x = mt.left;
    var y = M, h = maxH;
    dlg.style.width = w + 'px';
    dlg.style.maxWidth = Math.max(300, vw - M * 2) + 'px';
    dlg.style.height = h + 'px';
    dlg.style.maxHeight = maxH + 'px';
    dlg.style.left = x + 'px';
    dlg.style.top = y + 'px';
    dlg.setAttribute('data-narrow', w < DIALOG.narrow2W ? '2' : (w < DIALOG.narrowW ? '1' : '0'));
    dlg.setAttribute('data-w', String(w));
    var c = entryRect(cols, treeState.sel) || { x: axis, y: vh / 2, r: 40 };
    dlg.style.transformOrigin = Math.round(Math.max(x, Math.min(x + w, c.x)) - x) + 'px ' + Math.round(Math.max(y, Math.min(y + h, c.y)) - y) + 'px';
    dlg.setAttribute('data-pos', x + ',' + y + ',' + w + ',' + h);

    /* 卷轴把手：aria 反映拉伸比例；最右 = max，卷到中轴 = axis */
    var sc = modal.querySelector('.ev3-scroll');
    if (sc) {
      var ratio = mt.maxW > mt.minW ? Math.round((w - mt.minW) / (mt.maxW - mt.minW) * 100) : 100;
      if (sc.getAttribute('aria-valuenow') !== String(ratio)) sc.setAttribute('aria-valuenow', String(ratio));
      var edge = (x + w) >= (mt.rightMax - 1) ? 'max' : ((x + w) <= (mt.rightMin + 2) ? 'axis' : 'mid');
      if (sc.getAttribute('data-edge') !== edge) sc.setAttribute('data-edge', edge);
    }
    /* 中轴线（穿过树心）= 卷轴卷起线：标出右沿可收拢的位置，拖动时高亮 */
    var ax = modal.querySelector('.ev3-axis');
    if (ax) ax.style.left = axis + 'px';

    /* 牵引灵脉：入口 → 弹窗最近点（虚线流光） */
    var tether = modal.querySelector('.ev3-tether');
    if (tether) {
      var vb = '0 0 ' + vw + ' ' + vh;
      if (tether.getAttribute('viewBox') !== vb) { tether.setAttribute('viewBox', vb); tether.setAttribute('width', vw); tether.setAttribute('height', vh); }
      var tx = Math.max(x + 22, Math.min(c.x, x + w - 22));
      var ty = Math.max(y + 22, Math.min(c.y, y + h - 22));
      var dx = tx - c.x, dy = ty - c.y, dl = Math.sqrt(dx * dx + dy * dy) || 1;
      var sx = c.x + dx / dl * (c.r + 4), sy = c.y + dy / dl * (c.r + 4);
      var nx = -dy / dl, ny = dx / dl, bend = Math.min(44, dl * 0.2) * (c.x < vw / 2 ? 1 : -1);
      var line = tether.querySelector('.ev3-tether-line');
      if (line) line.setAttribute('d', 'M ' + f1(sx) + ' ' + f1(sy) + ' Q ' + f1((sx + tx) / 2 + nx * bend) + ' ' + f1((sy + ty) / 2 + ny * bend) + ' ' + f1(tx) + ' ' + f1(ty));
    }
    try { fitGrowthRings(modal); } catch (eFR) { /* ignore */ }
  }

  /* 卷轴拉伸：指针 x（扣住把手时的抓取偏移）→ 右沿位置 → 宽；夹在 [中轴线, 右边界] 内，写比例即时重排 */
  function dragScrollTo(root, modal, clientX, grab) {
    var cols = root.querySelector('.ev2-cols');
    var mt = dlgMetrics(cols);
    var right = clientX - (grab || 0);
    var w = Math.max(mt.minW, Math.min(mt.maxW, Math.round(right - mt.left)));
    writeDlgFrac(mt.maxW > mt.minW ? (w - mt.minW) / (mt.maxW - mt.minW) : 1);
    placeDialog(root, cols, modal);
  }

  function decorateTree(root) {
    var cols = root.querySelector('.ev2-cols');
    if (!cols) return;
    var fs = filterState(root);
    var panels = [], kids = cols.children, i;
    for (i = 0; i < kids.length; i++) {
      var k = kids[i];
      if (k.classList && k.classList.contains('ev2-panel') && k.getAttribute('data-cat')) panels.push(k);
    }
    var byCat = {};
    panels.forEach(function (p) { byCat[p.getAttribute('data-cat')] = p; });
    var order = metaModules().map(function (m) { return m.key; }).filter(function (key) { return !!byCat[key]; });

    var sel = treeState.sel;
    if (sel && sel !== 'all' && !byCat[sel]) { sel = null; treeState.sel = null; treeState.row = 0; }
    var display = (sel === 'all' || (sel && byCat[sel])) ? sel : null;
    var view = display ? (treeState.view === 'set' ? 'set' : 'sheet') : null;
    treeState.view = view;

    var counts = readStatsCounts(root);
    ensureTreeArt(cols, order, counts);

    /* 圆章状态：选中入口亮 + 抬到弹窗之上；设置态换「金环刻线」 */
    order.forEach(function (cat) {
      var p = byCat[cat];
      var active = display === cat;
      var s = active ? '1' : '0';
      var lv = (display && display !== 'all' && !active) ? '1' : '0';
      var stg = active ? view : '';
      if (p.getAttribute('data-ev3-sel') !== s) p.setAttribute('data-ev3-sel', s);
      if (p.getAttribute('data-ev3-dim') !== lv) p.setAttribute('data-ev3-dim', lv);
      if ((p.getAttribute('data-ev3-stage') || '') !== stg) { if (stg) p.setAttribute('data-ev3-stage', stg); else p.removeAttribute('data-ev3-stage'); }
      if (p.getAttribute('tabindex') !== '0') { p.setAttribute('tabindex', '0'); p.setAttribute('role', 'button'); p.setAttribute('aria-haspopup', 'dialog'); }
      var nmEl = p.querySelector('.ev2-ph .nm');
      var nm = String((nmEl && nmEl.textContent) || cat).replace(/^\s+|\s+$/g, '');
      var lab = nm + ' 板块：' + (!active ? '点击展开活动明细弹窗' : (view === 'sheet' ? '已展开明细，再次点击进入详细设置' : '详细设置已打开，再次点击收起弹窗'));
      if (p.getAttribute('aria-label') !== lab) p.setAttribute('aria-label', lab);
      var ex = active ? 'true' : 'false';
      if (p.getAttribute('aria-expanded') !== ex) p.setAttribute('aria-expanded', ex);
    });
    var focus = (display && display !== 'all') ? 'one' : (display === 'all' ? 'all' : '0');
    if (cols.getAttribute('data-ev3-focus') !== focus) cols.setAttribute('data-ev3-focus', focus);

    /* 总数（面板 .rt 恒在），供树心与页头用 */
    var totalRows = 0, totalOn = 0;
    order.forEach(function (cat) {
      var rt = byCat[cat].querySelector('.ev2-ph .rt');
      var m = String((rt && rt.textContent) || '').match(/(\d+)\s*\/\s*(\d+)/);
      if (m) { totalOn += Number(m[1]); totalRows += Number(m[2]); }
      else { totalRows += byCat[cat].querySelectorAll(':scope > .ev2-row').length; }
    });

    ensureHeart(cols, display === 'all', view, totalRows, totalOn);

    var modal = ensureModal(root);
    var wrap = modal.querySelector('.ev3-sheet-wrap');
    var oldSheet = wrap.querySelector('.ev3-sheet');
    var wasHidden = modal.hidden;

    if (display) {
      modal.hidden = false;
      modal.setAttribute('data-view', view);
      var dlg = modal.querySelector('.ev3-dlg');
      if (dlg && dlg.getAttribute('data-cat') !== display) dlg.setAttribute('data-cat', display);
      if (view === 'set') ensureSetView(root, modal);

      var fresh = panels.some(function (p) { return !!p.querySelector(':scope > .ev2-row'); });
      var need = !oldSheet || fresh
        || oldSheet.getAttribute('data-mode') !== display
        || oldSheet.getAttribute('data-order') !== order.join(',')
        || oldSheet.getAttribute('data-fs') !== (fs.active ? '1' : '0');
      if (need) {
        var sheet = buildSheet(root, wrap, byCat, order, display, fs);
        sheet.setAttribute('data-order', order.join(','));
        sheet.setAttribute('data-fs', fs.active ? '1' : '0');
        if (wasHidden) sheet.classList.remove('ev3-pop');
      }
      if (view === 'set') refreshSet(root, modal, display);
      syncModalView(root, modal, view);
      try { fitTreeStage(root, cols); } catch (e) { /* ignore */ }
      try { placeDialog(root, cols, modal); } catch (e2) { /* ignore */ }
      if (view === 'sheet') {
        var shNow = wrap.querySelector('.ev3-sheet');
        if (shNow) {
          queueVines(shNow);
          setTimeout(function () { if (shNow && shNow.parentNode) { try { paintModuleField(shNow); } catch (eV) { /* ignore */ } } }, 280);
          /* s280：点「展开详情」后自动把全宽详解卷轴滚进视野（不越出弹窗可滚区） */
          var detEl = shNow.querySelector('.ev2-detail');
          var detId = detEl ? (detEl.getAttribute('data-ev2-detail') || 'd') : '';
          if (detId !== lastDetId) {
            lastDetId = detId;
            if (detEl) setTimeout(function () {
              if (!detEl.parentNode || !modal || modal.hidden) return;
              var bodyEl = modal.querySelector('.ev3-dlg-body');
              if (!bodyEl) return;
              var db = bodyEl.getBoundingClientRect(), dr = detEl.getBoundingClientRect();
              if (dr.top < db.top + 8 || dr.bottom > db.bottom - 8) bodyEl.scrollTop += (dr.top - db.top) - 64;
            }, 70);
          }
        }
      } else if (view === 'set') { lastDetId = ''; }
      if (wasHidden && dlg) {
        dlg.removeAttribute('data-anim');
        void dlg.offsetWidth;
        dlg.setAttribute('data-anim', 'in');
        clearTimeout(animTimer);
        animTimer = setTimeout(function () { dlg.removeAttribute('data-anim'); }, 640);
      }
    } else {
      /* 收起：弹窗隐藏但明细 DOM 留在原地（活动行节点休眠，下次打开不丢行） */
      modal.hidden = true;
      modal.setAttribute('data-view', 'sheet');
      try { fitTreeStage(root, cols); } catch (e3) { /* ignore */ }
    }
    /* s295：所有活动卡都是进入键 —— 统一活动名 tooltip（替换 app.js 旧「点击展开完整说明」文案），去掉展开详情按钮后的提示 */
    try {
      var cRows = modal.querySelectorAll('.ev3-sheet .ev2-row');
      for (var cRi = 0; cRi < cRows.length; cRi++) {
        var cRow = cRows[cRi], cNm = cRow.querySelector('.ev2-name'), cId = cRow.getAttribute('data-id') || '';
        if (!cNm) continue;
        var cTip = '点击卡片 → 进入「详细设置」聚焦 #' + cId;
        if (cNm.getAttribute('title') !== cTip) cNm.setAttribute('title', cTip);
        if (cRow.getAttribute('data-ev3-click') !== '1') cRow.setAttribute('data-ev3-click', '1');
      }
    } catch (eTip) { /* ignore */ }
    try { rtWrite(); } catch (eRtW) { /* s291：状态 → 地址栏 */ }
  }

  /* 点入口（圆章 / 树心）：明细 → 详细设置 → 收起 三态循环 */
  function treeHit(root, cat) {
    if (!cat) return;
    if (treeState.sel !== cat) { treeState.sel = cat; treeState.view = 'sheet'; treeState.row = 0; }
    else if (treeState.view !== 'set') { treeState.view = 'set'; }
    else { treeState.sel = null; treeState.view = null; treeState.row = 0; }
    decorateTree(root);
  }
  function selectTree(root, cat) {
    if (!cat) { treeState.sel = null; treeState.view = null; treeState.row = 0; decorateTree(root); return; }
    if (treeState.sel === cat && treeState.view === 'sheet') return;
    treeState.sel = cat; treeState.view = 'sheet'; treeState.row = 0;
    decorateTree(root);
  }
  function closeTree(root) {
    if (!treeState.sel && treeState.view === null) return;
    treeState.sel = null; treeState.view = null; treeState.row = 0;
    decorateTree(root);
  }
  function setTreeView(root, view) {
    if (!treeState.sel || treeState.view === view) return;
    treeState.view = view;
    if (view === 'sheet') treeState.row = 0;
    decorateTree(root);
  }
  function focusSetRow(root, id) {
    if (!treeState.sel) return;
    treeState.row = Number(id) || 0;
    treeState.view = 'set';
    decorateTree(root);
    scrollSetRowIntoView(root, true);
  }
  function scrollSetRowIntoView(root, flash) {
    var xv = root.querySelector('.ev3-modal .ev3-xview');
    if (!xv || xv.hidden) return;
    /* s288c：设置页锁高，说明卡在 .ev3-xview 内滚动 —— 每次聚焦从卡片顶端看起 */
    if (xv.scrollHeight > xv.clientHeight + 2) xv.scrollTop = 0;
    var body = root.querySelector('.ev3-modal .ev3-dlg-body');
    if (body && body.scrollHeight > body.clientHeight + 2) {
      var xr = xv.getBoundingClientRect(), br = body.getBoundingClientRect();
      if (xr.top < br.top + 6 || xr.bottom > br.bottom - 6) body.scrollTop += (xr.top - br.top) - 10;
    }
    if (flash) {
      var set = root.querySelector('.ev3-modal .ev3-set');
      if (set) { set.classList.remove('ev3-xflash'); void set.offsetWidth; set.classList.add('ev3-xflash'); }
    }
  }

  /* s284 / s287i / s295：GM 所有活动卡「整张卡」都是进入键（右上角绿色开关除外）——
     「展开详情」按钮已全部取消（.ev2-more 由 s295 CSS 隐藏），点卡面 / 模块图像 → 切到弹窗「详细设置」并聚焦该活动。
     必须在捕获阶段截住：活动名 / 展开键带 data-ev2-open，app.js 委托在 #ev2Board 上的点击会先同步整板重渲，
     导致气泡阶段旧节点失效、点击上半区变成 app.js 的内联展开 / 收起。 */
  document.addEventListener('click', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    if (!document.contains(t)) return;
    var root = document.querySelector('.ev2-shell');
    if (!root || !root.classList.contains('ev3-tree') || !root.contains(t)) return;
    var row = t.closest('.ev3-modal .ev2-row');
    if (!row) return;
    if (t.closest('.ev2-tg')) return;   /* 绿色开关：留给原逻辑 */
    if (t.closest('a, select, textarea')) return;
    if (t.closest('input, button') && !t.closest('.ev2-more')) return;   /* 开关输入 / 其它按钮：留给原逻辑 */
    if (e.preventDefault) e.preventDefault();
    if (e.stopPropagation) e.stopPropagation();
    var gid = Number(row.getAttribute('data-id')) || 0;
    if (gid) focusSetRow(root, gid);
  }, true);

  /* 「在详细配置中调整 ›」：截住 app.js 的 ev2GotoLegacy，改为打开「详细设置」并聚焦该活动的专属配置行 */
  document.addEventListener('click', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    var g = t.closest('[data-ev2-goto]');
    if (!g) return;
    var root = document.querySelector('.ev2-shell');
    if (!root || !root.classList.contains('ev3-tree') || !root.contains(t)) return;
    if (e.preventDefault) e.preventDefault();
    if (e.stopPropagation) e.stopPropagation();
    var id = Number(g.getAttribute('data-ev2-goto')) || 0;
    if (!id) return;
    var meta = (window.EV2_META && window.EV2_META.events && window.EV2_META.events[id]) || {};
    if (!treeState.sel) treeState.sel = meta.cat || 'all';
    treeState.view = 'set';
    treeState.row = id;
    decorateTree(root);
    scrollSetRowIntoView(root, true);
  }, true);

  document.addEventListener('click', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    if (!document.contains(t)) return;            /* app.js 重渲染后旧节点：不处理 */
    var root = document.querySelector('.ev2-shell');
    if (!root || !root.contains(t)) return;

    /* ---- s276 活动灵树：弹窗交互 ---- */
    if (root.classList.contains('ev3-tree')) {
      var modal = null, rk = root.children;
      for (var mi = 0; mi < rk.length; mi++) if (rk[mi].classList && rk[mi].classList.contains('ev3-modal')) { modal = rk[mi]; break; }
      if (modal && !modal.hidden && modal.contains(t)) {
        var stp = t.closest('[data-ev3-step]');
        if (stp) { if (e.preventDefault) e.preventDefault(); setTreeView(root, stp.getAttribute('data-ev3-step')); return; }
        var chip = t.closest('[data-ev3-row]');
        if (chip) { if (e.preventDefault) e.preventDefault(); focusSetRow(root, Number(chip.getAttribute('data-ev3-row'))); return; }
        var tabM = t.closest('[data-ev3-tab]');
        if (tabM) { if (e.preventDefault) e.preventDefault(); selectTree(root, tabM.getAttribute('data-ev3-tab')); return; }
        if (t.closest('[data-ev3-close]')) { if (e.preventDefault) e.preventDefault(); closeTree(root); return; }
        /* 弹窗内纹章（页头缩略章 / 设置页冠冕）= 原入口：再点一次 → 明细进设置 / 设置收起 */
        if (t.closest('[data-ev3-entry]')) { if (e.preventDefault) e.preventDefault(); treeHit(root, treeState.sel); return; }
        /* s283c：成长经验门卡 —— 点门（除右上角开关外）不再展开下方详解卷轴，直接切到弹窗「详细设置」并聚焦该活动 */
        var gateRow = t.closest('.ev3-ring > .ev2-row');
        if (gateRow && !t.closest('.ev2-tg') && !t.closest('.ev2-more')) {
          if (e.preventDefault) e.preventDefault();
          var gid = Number(gateRow.getAttribute('data-id')) || 0;
          if (gid) focusSetRow(root, gid);
          return;
        }
        return;   /* 弹窗内的活动行 / 开关 / 配置控件：交给 app.js 原逻辑 */
      }
      var allBtn = t.closest('[data-ev3-all]');
      if (allBtn) {
        if (e.preventDefault) e.preventDefault();
        treeHit(root, 'all');
        return;
      }
      if (t.closest('[data-ev3-close]')) {
        if (e.preventDefault) e.preventDefault();
        closeTree(root);
        return;
      }
      var tab = t.closest('[data-ev3-tab]');
      if (tab) {
        if (e.preventDefault) e.preventDefault();
        selectTree(root, tab.getAttribute('data-ev3-tab'));
        return;
      }
      if (t.closest('a,button,input,select,textarea,label')) return;
      var node = t.closest('.ev2-cols > .ev2-panel[data-cat]');
      if (node) {
        if (e.preventDefault) e.preventDefault();
        treeHit(root, node.getAttribute('data-cat'));
        return;
      }
      if (treeState.sel && t.closest('.ev2-cols')) { closeTree(root); return; }
      return;
    }

    var allBtn = t.closest('[data-ev2x-all]');
    if (allBtn) {
      if (e.preventDefault) e.preventDefault();
      var ps = root.querySelectorAll('.ev2-cols .ev2-panel');
      var opened = 0, n = 0, i;
      for (i = 0; i < ps.length; i++) { var c = ps[i].getAttribute('data-cat'); if (!c) continue; n++; if (openMap[c]) opened++; }
      var target = !(n > 0 && opened >= n);
      for (i = 0; i < ps.length; i++) { var c2 = ps[i].getAttribute('data-cat'); if (c2) openMap[c2] = target; }
      saveOpen(); applyOpen(root);
      return;
    }
    var pbtn = t.closest('[data-ev2x-panel]');
    if (pbtn) {
      if (e.preventDefault) e.preventDefault();
      toggleCat(root, pbtn.getAttribute('data-ev2x-panel'));
      return;
    }
    if (t.closest('[data-ev2-open],[data-evc-open],a,button,input,select,textarea,label')) return;
    var card = t.closest('.ev2-cols .ev2-panel[data-ev2x-open="0"]');
    if (card) toggleCat(root, card.getAttribute('data-cat'), true);
  }, false);

  /* 卷轴把手：按住拖动拉伸弹窗；双击复位到最大宽 */
  document.addEventListener('pointerdown', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    var sc = t.closest('[data-ev3-scroll]');
    if (!sc) return;
    var root = document.querySelector('.ev2-shell');
    if (!root || !root.classList.contains('ev3-tree')) return;
    var modal = sc.closest('.ev3-modal');
    if (!modal || modal.hidden) return;
    if (e.button !== undefined && e.button !== 0) return;
    if (e.preventDefault) e.preventDefault();
    if (e.stopPropagation) e.stopPropagation();
    var pid = e.pointerId, dlg = modal.querySelector('.ev3-dlg');
    var grab = 0;
    if (dlg) {
      var dr0 = dlg.getBoundingClientRect();
      var scR = sc.getBoundingClientRect();
      /* 抓取点相对「把手中心」的偏移：指针在把手中心时落点正好等于当前右沿 */
      grab = (e.clientX - scR.left - scR.width / 2);
    }
    modal.setAttribute('data-ev3-drag', '1');
    root.setAttribute('data-ev3-scroll-drag', '1');
    if (dlg) dlg.setAttribute('data-resizing', '1');
    try { if (sc.setPointerCapture && pid !== undefined) sc.setPointerCapture(pid); } catch (err) { /* ignore */ }
    function mv(ev) {
      if (pid !== undefined && ev.pointerId !== pid) return;
      if (ev.preventDefault) ev.preventDefault();
      dragScrollTo(root, modal, ev.clientX, grab);
    }
    function up(ev) {
      if (ev && pid !== undefined && ev.pointerId !== undefined && ev.pointerId !== pid) return;
      window.removeEventListener('pointermove', mv, true);
      window.removeEventListener('pointerup', up, true);
      window.removeEventListener('pointercancel', up, true);
      modal.removeAttribute('data-ev3-drag');
      root.removeAttribute('data-ev3-scroll-drag');
      if (dlg) dlg.removeAttribute('data-resizing');
      try { queueVines(modal.querySelector('.ev3-sheet')); } catch (eV) { /* ignore */ }
      try { if (sc.releasePointerCapture && pid !== undefined && sc.hasPointerCapture && sc.hasPointerCapture(pid)) sc.releasePointerCapture(pid); } catch (err2) { /* ignore */ }
    }
    window.addEventListener('pointermove', mv, true);
    window.addEventListener('pointerup', up, true);
    window.addEventListener('pointercancel', up, true);
  }, true);
  document.addEventListener('dblclick', function (e) {
    var t = e.target;
    if (!t || !t.closest || !t.closest('[data-ev3-scroll]')) return;
    var root = document.querySelector('.ev2-shell');
    if (!root || !root.classList.contains('ev3-tree')) return;
    var modal = modalOf(root);
    if (!modal || modal.hidden) return;
    if (e.preventDefault) e.preventDefault();
    writeDlgFrac(1);
    placeDialog(root, root.querySelector('.ev2-cols'), modal);
  }, false);

  /* s279 控制台全屏（仅 GM 活动开关页）：页头标题/副题删掉不占位；右上状态胶囊（服务端在线 / 在线 / 目录 / 刷新）
     移下来嵌进控制台页头（总闸左侧）；离开本页自动放回原顶栏。 */
  var pillsEl = null;
  function syncShell() {
    var live = false;
    var root = document.querySelector('.ev2-shell');
    var view = document.getElementById('view-events');
    if (root && root.id === 'ev2Board' && view && view.classList && view.classList.contains('active')) {
      live = document.body && !!(root.querySelector('.ev2-cols') || root.querySelector('.ev2-hd'));
    }
    if (document.body && document.body.classList.contains('ev3-live') !== live) document.body.classList.toggle('ev3-live', live);
    var tb = document.querySelector('.topbar');
    if (!pillsEl || !pillsEl.className || pillsEl.className.indexOf('pills') < 0) pillsEl = (tb && tb.querySelector('.pills')) || document.querySelector('.pills');
    if (!pillsEl || !tb) return;
    var hd = root && root.querySelector('.ev2-hd');
    var master = hd && hd.querySelector('.ev2-master');
    var host = live && hd ? hd : tb;
    if (pillsEl.parentNode !== host) {
      if (host === hd) {
        if (master && master.parentNode === hd) hd.insertBefore(pillsEl, master);
        else hd.appendChild(pillsEl);
      } else tb.appendChild(pillsEl);
    }
  }

  function decorate() {
    var root = document.querySelector('.ev2-shell');
    if (!root) return;
    try { syncShell(); } catch (eShell) { /* ignore */ }
    var h = root.querySelector('.ev2-h1');
    if (h && !h.getAttribute('data-kicker')) {
      var isConsole = !!document.querySelector('.sidebar') || /控制台/.test(document.title || '');
      h.setAttribute('data-kicker', isConsole ? 'ACT8 · EVENT SWITCHBOARD' : 'ACT8 · EVENT CENTER');
    }
    var isTree = root.id === 'ev2Board';
    if (isTree) { if (!root.classList.contains('ev3-tree')) root.classList.add('ev3-tree'); }
    try { decoratePanels(root); } catch (e) { /* 单块失败不影响其余 */ }
    try { decorateLegend(root); } catch (e) { /* ignore */ }
    try { decorateSpectrum(root); } catch (e) { /* ignore */ }
    if (isTree) {
      try { decorateTree(root); } catch (e) { /* 灵树装饰失败不影响开关操作 */ }
      try { rtFlush(root); } catch (eRtF) { /* s291：深链恢复 */ }
    } else {
      try { decorateBoard(root); } catch (e) { /* ignore */ }
    }
  }

  var scheduled = false, busy = false;
  function schedule() {
    if (scheduled || busy) return;
    scheduled = true;
    var run = function () {
      scheduled = false; busy = true;
      try { decorate(); } finally { setTimeout(function () { busy = false; }, 0); }
    };
    if (window.requestAnimationFrame) requestAnimationFrame(run); else setTimeout(run, 16);
  }
  function watch() {
    var root = document.querySelector('.ev2-shell');
    if (!root) return;
    if (window.MutationObserver) {
      var mo = new MutationObserver(function () { if (!busy) schedule(); });
      mo.observe(root, { childList: true, subtree: true, characterData: true });
      /* 视图切换（左侧导航 active 类变化）也要重排外壳：进入活动开关 → 全屏；离开 → 恢复顶栏 */
      var view = document.getElementById('view-events');
      if (view) {
        try {
          var moV = new MutationObserver(function () { if (!busy) schedule(); });
          moV.observe(view, { attributes: true, attributeFilter: ['class'] });
        } catch (eM) { /* ignore */ }
      }
    }
    schedule();
  }

  document.addEventListener('keydown', function (e) {
    if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey) return;
    var t = e.target || {};
    var tag = String(t.tagName || '').toLowerCase();
    var typing = tag === 'input' || tag === 'textarea' || tag === 'select' || t.isContentEditable;
    var root = document.querySelector('.ev2-shell');
    if (!root) return;
    var scKey = t.closest ? t.closest('[data-ev3-scroll]') : null;
    if (scKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight' || e.key === 'Home' || e.key === 'End')) {
      e.preventDefault();
      var km = modalOf(root);
      if (km && !km.hidden) {
        if (e.key === 'Home') writeDlgFrac(0);
        else if (e.key === 'End') writeDlgFrac(1);
        else writeDlgFrac(readDlgFrac() + (e.key === 'ArrowRight' ? 1 : -1) * (e.shiftKey ? 0.12 : 0.04));
        try { placeDialog(root, root.querySelector('.ev2-cols'), km); } catch (errK) { /* ignore */ }
      }
      return;
    }
    if (e.key === '/' && !typing) {
      var s = root.querySelector('input[type=search]');
      if (s && s.offsetParent !== null) {
        e.preventDefault();
        s.focus();
        if (s.select) s.select();
      }
    } else if (e.key === 'Escape' && tag === 'input' && t.type === 'search' && t.value) {
      t.value = '';
      t.dispatchEvent(new Event('input', { bubbles: true }));
    } else if (root.classList.contains('ev3-tree')) {
      if ((e.key === 'Enter' || e.key === ' ') && t.classList && t.classList.contains('ev2-panel') && t.closest && t.closest('.ev2-cols')) {
        e.preventDefault();
        var kc = t.getAttribute('data-cat');
        if (kc) treeHit(root, kc);
      } else if (e.key === 'Escape' && !typing && treeState.sel) {
        e.preventDefault();
        closeTree(root);
      }
    }
  });

  /* 视口尺寸变化（窗口缩放 / 旋转）时只重算灵树舞台缩放与弹窗摆位，不重渲染页面 */
  var fitRaf = 0;
  window.addEventListener('resize', function () {
    var raf = window.requestAnimationFrame || function (fn) { return setTimeout(fn, 16); };
    if (fitRaf && window.cancelAnimationFrame) cancelAnimationFrame(fitRaf);
    fitRaf = raf(function () {
      fitRaf = 0;
      var root = document.querySelector('.ev2-shell');
      if (!root || !root.classList.contains('ev3-tree')) return;
      var cols = root.querySelector('.ev2-cols');
      try { if (cols) fitTreeStage(root, cols); } catch (e) { /* ignore */ }
      try {
        var modal = root.querySelector(':scope > .ev3-modal');
        if (cols && modal && !modal.hidden) {
          placeDialog(root, cols, modal);
          var shR = modal.querySelector('.ev3-sheet');
          if (shR && modal.getAttribute('data-view') === 'sheet') queueVines(shR);
        }
      } catch (e2) { /* ignore */ }
    });
  });

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', watch);
  else watch();
  window.addEventListener('load', function () { schedule(); });
  setTimeout(schedule, 500);
  setTimeout(schedule, 1800);

  /* ==========================================================================
     s293 / EV4-REMOVED：活动行「展开详情」→ 直接进入「详细设置」全页面（专属配置页）
     - 原 s290 的活动详情小弹窗（.ev4-*）整套设计已删除
     - 点 .ev2-more 不再内联展开 .ev2-detail，而是切到详细设置视图并聚焦该活动的时段/频道/奖励/概率面板
     ========================================================================== */
  document.addEventListener('click', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    var more = t.closest('.ev2-more[data-ev2-open]');
    if (!more) return;
    if (!document.contains(more)) return;
    var root = document.querySelector('.ev2-shell');
    if (!root || !root.classList.contains('ev3-tree') || !root.contains(more)) return;
    var modal = root.querySelector(':scope > .ev3-modal');
    if (!modal || modal.hidden || !modal.contains(more)) return;
    if (more.offsetParent === null) return;   /* 成长门卡 / 宽版商城灯笼：隐藏的详情键不拦 */
    var row = more.closest('.ev2-row');
    var id = Number(more.getAttribute('data-ev2-open')) || Number(row && row.getAttribute('data-id')) || 0;
    if (!id) return;
    if (e.preventDefault) e.preventDefault();
    if (e.stopPropagation) e.stopPropagation();
    var meta = (window.EV2_META && window.EV2_META.events && window.EV2_META.events[id]) || {};
    if (!treeState.sel) treeState.sel = meta.cat || (modal.querySelector('.ev3-sheet') && modal.querySelector('.ev3-sheet').getAttribute('data-mode')) || 'all';
    treeState.view = 'set';
    treeState.row = id;
    decorateTree(root);
    setTimeout(function () { try { scrollSetRowIntoView(root, true); } catch (eS) { /* ignore */ } }, 70);
  }, true);

  /* ==========================================================================
     s291 / EV5-ROUTE：地址栏深链 —— GM 控制台 #events ↔ 灵树 / 板块全页面 / 详细设置（s293 起 <活动号> 直链也落到详细设置聚焦）
       #events                       活动开关台总览（灵树：7 圆章 + 树心）
       #events/<板块>                板块全页面（活动明细）；板块 = all | growth | cash | drop | social | world | dungeon | pvp，也认中文模块名
       #events/<板块>/set            该板块「详细设置」全页面
       #events/<板块>/set/<活动号>    详细设置并聚焦该活动的专属配置
       #events/<板块>/<活动号>       详细设置并聚焦该活动（等价于 /set/<活动号>）
     前进/后退 / 刷新 / 直接改地址栏 / 分享链接都能回到同一画面；只读地址，不改接口与开关逻辑
     ========================================================================== */
  var rtBoot = null, rtBootPending = false, rtMute = false, rtLast = '';

  function rtCatKey(seg) {
    var s = String(seg == null ? '' : seg);
    try { s = decodeURIComponent(s); } catch (eDC) { /* ignore */ }
    s = s.replace(/^\s+|\s+$/g, '');
    if (!s) return '';
    if (s === 'all' || s === '全部') return 'all';
    var ms = metaModules();
    for (var i = 0; i < ms.length; i++) {
      if (ms[i] && (ms[i].key === s || ms[i].name === s)) return ms[i].key;
    }
    return '';
  }

  function rtParse(hash) {
    var h = String(hash == null ? '' : hash).replace(/^#/, '');
    var p = h.split('/');
    if (p[0] !== 'events') return null;
    var out = { cat: null, view: 'sheet', row: 0 };
    if (p.length < 2 || !p[1]) return out;
    var cat = rtCatKey(p[1]);
    if (!cat) return out;
    out.cat = cat;
    var s2 = p[2] || '', s3 = p[3] || '';
    if (s2 === 'set') {
      out.view = 'set';
      out.row = Number(s3) > 0 ? Math.floor(Number(s3)) : 0;
    } else if (/^\d+$/.test(s2) && Number(s2) > 0) {
      /* s293：活动号直链 (#events/<板块>/<号>) 统一落到详细设置并聚焦该活动 */
      out.view = 'set';
      out.row = Math.floor(Number(s2));
    }
    return out;
  }

  function rtHashOf() {
    var h = '#events';
    if (!treeState.sel) return h;
    h += '/' + treeState.sel;
    if (treeState.view === 'set') {
      h += '/set';
      if (Number(treeState.row) > 0) h += '/' + Math.floor(Number(treeState.row));
    }
    return h;
  }

  function rtWrite(mode) {
    if (rtMute) return;
    try {
      var root = document.querySelector('.ev2-shell');
      if (!root || root.id !== 'ev2Board' || !root.classList.contains('ev3-tree')) return;
      var view = document.getElementById('view-events');
      if (!view || !view.classList.contains('active')) return;
      var h = rtHashOf();
      rtLast = h;
      if (location.hash === h) return;
      if (mode === 'replace' || !window.history || !history.pushState) history.replaceState(null, '', h);
      else history.pushState(null, '', h);
    } catch (e) { /* ignore */ }
  }

  function rtApply(route, root) {
    if (!route || !root || root.id !== 'ev2Board') return false;
    if (!root.querySelector('.ev2-cols .ev2-panel[data-cat]')) return false;
    var cat = route.cat || null;
    if (cat && cat !== 'all' && !root.querySelector('.ev2-cols .ev2-panel[data-cat="' + cat + '"]')) cat = null;
    treeState.sel = cat;
    treeState.view = cat ? (route.view === 'set' ? 'set' : 'sheet') : null;
    treeState.row = (cat && route.view === 'set') ? (Number(route.row) || 0) : 0;
    decorateTree(root);
    if (treeState.view === 'set' && treeState.row) { try { scrollSetRowIntoView(root, false); } catch (e2) { /* ignore */ } }
    rtLast = location.hash;
    return true;
  }

  function rtFlush(root) {
    if (!root || root.id !== 'ev2Board') return;
    var view = document.getElementById('view-events');
    if (view && !view.classList.contains('active')) return;
    if (rtBootPending && rtBoot) {
      if (rtApply(rtBoot, root)) { rtBootPending = false; rtBoot = null; }
    }
  }

  function rtReset(root) {
    rtMute = true;
    try {
      treeState.sel = null; treeState.view = null; treeState.row = 0;
      if (root && root.id === 'ev2Board' && root.classList.contains('ev3-tree')) decorateTree(root);
      rtBoot = null; rtBootPending = false;
    } catch (e) { /* ignore */ } finally { rtMute = false; rtLast = location.hash; }
  }

  function rtOnHash() {
    var h = location.hash || '';
    /* 深链恢复途中 app.js 的 switchView 会把地址临时改写成 #events（浏览器随后还可能补发一次 hashchange）：恢复完成前忽略它 */
    if (rtBootPending && rtBoot && rtBoot.cat && h === '#events') return;
    if (h === rtLast) return;
    rtLast = h;
    if (!document.getElementById('view-events')) return;   /* 只处理 GM 控制台 */
    var head = h.replace(/^#/, '').split('/')[0];
    var viewEl = document.getElementById('view-events');
    var active = !!(viewEl && viewEl.classList.contains('active'));
    var root = document.querySelector('.ev2-shell');
    if (head !== 'events') {
      if (active && root && root.id === 'ev2Board') rtReset(root);
      if (head && typeof VIEW_META !== 'undefined' && VIEW_META[head] && typeof switchView === 'function') {
        var cur = document.querySelector('.view.active');
        if (!cur || cur.id !== 'view-' + head) {
          try { rtMute = true; switchView(head); } catch (e1) { /* ignore */ } finally { rtMute = false; }
        }
      }
      return;
    }
    var r = rtParse(h) || { cat: null, view: 'sheet', row: 0 };
    if (!active) {
      rtBoot = r; rtBootPending = !!r.cat;
      if (typeof switchView === 'function') {
        try { rtMute = true; switchView('events'); } catch (e2) { /* ignore */ } finally { rtMute = false; }
      }
      return;
    }
    if (!r.cat) {
      rtBootPending = false; rtBoot = null;
      if (root && root.id === 'ev2Board') rtReset(root);
      if (location.hash && location.hash !== '#events') { try { history.replaceState(null, '', '#events'); } catch (e3) { /* ignore */ } }
      rtLast = location.hash || '#events';
      return;
    }
    rtBoot = r; rtBootPending = true;
    if (root && root.id === 'ev2Board') rtFlush(root);
  }

  /* 侧栏导航点击 / 页内跳转按钮：离开或重进活动开关时把板块状态复位到总览（随后由 app.js 原逻辑切视图） */
  document.addEventListener('click', function (e) {
    var t = e.target;
    if (!t || !t.closest) return;
    var b = t.closest('.nav-item[data-view], [data-goto]');
    if (!b) return;
    var root = document.querySelector('.ev2-shell');
    if (!root || root.id !== 'ev2Board') return;
    var viewEl = document.getElementById('view-events');
    if (!viewEl || !viewEl.classList.contains('active')) return;
    rtReset(root);
  }, true);

  window.addEventListener('hashchange', rtOnHash);
  window.addEventListener('popstate', rtOnHash);
  (function initRt() {
    rtLast = location.hash || '';
    var r = rtParse(rtLast);
    if (r && r.cat) { rtBoot = r; rtBootPending = true; }
  })();

  window.EV2_SKIN = { refresh: schedule };
})();
