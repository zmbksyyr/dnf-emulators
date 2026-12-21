// 用 vue.global.prod.js 的 Vue.compile 检查前端所有组件模板（含 components: 里嵌套的）。
// 用法：node tplcheck.js <frontend 目录>
const fs = require("fs"), path = require("path"), vm = require("vm");
const root = process.argv[2];
const ents = { "&lt;": "<", "&gt;": ">", "&amp;": "&", "&quot;": '"', "&#39;": "'", "&nbsp;": " " };
function fakeEl() {
  const el = { style: {}, classList: { add() {}, remove() {}, contains() { return false; } }, childNodes: [],
    setAttribute() {}, getAttribute() { return null; }, appendChild(c) { return c; }, removeChild() {}, insertBefore() {},
    addEventListener() {}, removeEventListener() {}, querySelector() { return null; }, querySelectorAll() { return []; } };
  let html = "";
  Object.defineProperty(el, "innerHTML", { get() { return html; }, set(v) { html = String(v); } });
  const dec = (t) => t.replace(/&[a-z#0-9]+;/g, (m) => ents[m] || m);
  Object.defineProperty(el, "textContent", { get() { return dec(html); }, set(v) { html = String(v); } });
  Object.defineProperty(el, "children", { get() { const m = html.match(/^<div foo="([\s\S]*)">$/); return m ? [{ getAttribute() { return dec(m[1]); } }] : []; } });
  return el;
}
const document = { readyState: "complete", documentElement: fakeEl(), body: fakeEl(), head: fakeEl(),
  createElement: fakeEl, createElementNS: fakeEl, createTextNode: fakeEl, createComment: fakeEl, getElementById() { return null; },
  querySelector() { return null; }, querySelectorAll() { return []; }, addEventListener() {}, removeEventListener() {}, hidden: false };
const storage = { getItem() { return null; }, setItem() {}, removeItem() {} };
const win = { document, localStorage: storage, sessionStorage: storage, navigator: { userAgent: "node", platform: "node" },
  location: { href: "file:///index.html", search: "", hash: "" }, addEventListener() {}, removeEventListener() {},
  setTimeout, clearTimeout, setInterval() { return 0; }, clearInterval() {}, requestAnimationFrame() { return 0; },
  cancelAnimationFrame() {}, getComputedStyle() { return {}; }, console, innerWidth: 1600, innerHeight: 900, devicePixelRatio: 1,
  matchMedia() { return { matches: false, addListener() {} }; }, open() {}, Promise, Map, Set, JSON, Math, Date };
win.window = win; win.self = win; win.globalThis = win;
const ctx = vm.createContext(win);
const order = ["assets/vendor/vue.global.prod.js", "js/polyfill.js", "js/ui.js", "js/api.js", "js/util.js", "js/menu.js", "js/pvf-pick.js", "js/pages.js", "js/pages-ops.js", "js/pages-server.js", "js/shell.js"];
for (const f of order) {
  const p = path.join(root, f);
  if (!fs.existsSync(p)) continue;
  try { vm.runInContext(fs.readFileSync(p, "utf8"), ctx, { filename: f }); }
  catch (e) { console.log("LOAD ERROR", f, e && e.stack ? e.stack.split("\n").slice(0, 3).join(" | ") : e); }
}
const Vue = win.Vue;
const seen = new Set();
let count = 0, bad = 0;
function check(name, comp) {
  if (!comp || typeof comp !== "object" || seen.has(comp)) return;
  seen.add(comp);
  (comp.mixins || []).forEach((m, i) => check(name + ".mixin" + i, m));
  if (comp.components) Object.keys(comp.components).forEach((k) => check(name + ">" + k, comp.components[k]));
  if (typeof comp.template !== "string") return;
  count++;
  const errs = [];
  try { Vue.compile(comp.template, { onError: (e) => errs.push(e), onWarn: (e) => errs.push(e) }); }
  catch (e) { errs.push(e); }
  if (errs.length) { bad++; errs.forEach((e) => console.log("TEMPLATE", name, "-", e.message || e, e.loc ? "@" + JSON.stringify(e.loc.start) : "")); }
}
const pages = win.GM_PAGE_COMPONENTS || {};
Object.keys(pages).forEach((k) => check(k, pages[k]));
["AccountPicker", "ConnBar", "CharBar", "ItemName", "ItemIcon", "ItemSearcher", "GmUI"].forEach((k) => {
  const v = win[k];
  if (k === "GmUI" && v) { check("gm-dialog", v.GmDialog); return; }
  check(k, v);
});
// 也扫一遍 window 上其它带 template 的对象（防漏）
Object.keys(win).forEach((k) => { const v = win[k]; if (v && typeof v === "object" && typeof v.template === "string") check(k, v); });
// 根组件模板（index.html #app 的内容）
try {
  const html = fs.readFileSync(path.join(root, "index.html"), "utf8");
  const m = html.match(/<div id="app">([\s\S]*?)<\/div>\s*<script/);
  if (m) { count++; const errs = []; Vue.compile(m[1], { onError: (e) => errs.push(e) }); errs.forEach((e) => { bad++; console.log("TEMPLATE root -", e.message); }); }
} catch (e) { console.log("ROOT", e.message); }
console.log("templates checked:", count, "with errors:", bad);
