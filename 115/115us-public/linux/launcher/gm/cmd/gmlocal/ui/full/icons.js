/* 离线矢量图标的共享辅助。
 *
 * 图标本体（<symbol> sprite）内嵌在 index.html 顶部，见那里的说明；这里只提供"取用"的
 * 两种形式，避免 app.js / gm.js / gm-difficulty.js 各写一遍：
 *
 *   const svg = dfoIco.node('#i-close');            // 需要 DOM 节点时
 *   el.innerHTML = dfoIco.html('#i-close', 'ico-14'); // 需要拼字符串时
 *
 * ref 可以写全 '#i-close'，也可以只写 'close'。**建议写全**：字面量能被 grep 到，也能被
 * internal/appui/ui_sprite_test.go 静态校验（拼错名字不会报错，只是图标静默消失）。
 * 名字只接受内置的图标标识符，不要把用户输入拼进来。
 */
(function () {
  'use strict';
  const SVG_NS = 'http://www.w3.org/2000/svg';

  function href(ref) {
    return ref.startsWith('#') ? ref : '#i-' + ref;
  }

  function html(ref, cls) {
    return '<svg class="' + (cls ? 'ico ' + cls : 'ico') +
      '" aria-hidden="true"><use href="' + href(ref) + '"></use></svg>';
  }

  function node(ref, cls) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('class', cls ? 'ico ' + cls : 'ico');
    svg.setAttribute('aria-hidden', 'true');
    const use = document.createElementNS(SVG_NS, 'use');
    use.setAttribute('href', href(ref));
    svg.appendChild(use);
    return svg;
  }

  window.dfoIco = { href: href, html: html, node: node };
})();
