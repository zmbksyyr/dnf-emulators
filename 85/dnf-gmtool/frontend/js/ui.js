/**
 * ui.js —— 公共界面组件（替代 Element Plus；Miniblink / Blink 60 下又小又快）
 *
 * app.js 里 GmUI.install(app) 一次注册，所有页面模板直接用：
 *
 *   <gm-table :data="rows" height="100%" row-key="id" empty-text="空" highlight-current-row
 *             :row-class-name="({ row, rowIndex }) => 'cls'"
 *             @row-click="(row, col, ev) => …" @row-dblclick @row-contextmenu
 *             @selection-change="(rows) => …" ref="table">
 *     <gm-col type="selection" width="36" />                勾选列（表头全选）
 *     <gm-col type="index" label="序号" width="56" />        序号列（从 1 开始）
 *     <gm-col prop="name" label="名称" min-width="160" show-overflow-tooltip sortable align="right" />
 *     <gm-col label="操作" width="90"><template #default="{ row, $index }">…</template></gm-col>
 *   </gm-table>
 *     ref 方法：clearSelection() / toggleRowSelection(row, on?) / setCurrentRow(row) / getSelection()
 *     行数 > 200 自动只渲染看得见的行（虚拟滚动），所以单元格一律单行（.mt 行高 26px）。
 *     表头始终固定在顶部：Miniblink 不认 position: sticky，由 stickHead() 随滚动平移表头。
 *     对齐默认居中（.mt 全局样式），align="left" / "right" 可改。
 *
 *   v-loading="flag"                         加载遮罩（150ms 内结束就不出现，避免闪）
 *   GmUI.toast(type, text)                   轻提示，type = success | warning | error | info
 *   await GmUI.confirm(text, title, type)    确认框，返回 true / false；type = "error" 时确定按钮是红色
 *   <gm-dialog v-model="show" title="标题" width="420px" :close-on-mask="false">
 *     内容 <template #footer>按钮</template>
 *   </gm-dialog>
 *   右键菜单：mixins: [GmUI.ctxMixin] → data.ctx { visible, kind, x, y, row }、openCtx(ev, kind, row)、hideCtx()
 *     模板：<div v-show="ctx.visible" class="acct-ctx" :style="ctxStyle" @click.stop>…</div>
 *     全局只挂一个 document 点击监听，点别处 / 按 Esc / 窗口失焦 / 切页签都会自动收起，同一时刻只开一个菜单。
 *
 * 页面层的通用函数在 util.js（window.gmUtil，页面里简写 U）。模块清单见项目根目录 共用函数.md。
 */
(function () {
  "use strict";

  var Vue = window.Vue;
  var h = Vue.h;
  var toRaw = Vue.toRaw;
  var raf = window.requestAnimationFrame || function (fn) { return window.setTimeout(fn, 16); };
  var caf = window.cancelAnimationFrame || window.clearTimeout;

  /* ======================================================================
   * 表格：<gm-table> + <gm-col>
   * ==================================================================== */

  var VIRTUAL_MIN = 200; // 超过这么多行才开虚拟滚动
  var OVERSCAN = 10; // 可见区上下各多渲染几行
  var STEP = 8; // 起始行按 8 行取整：滚 8 行才重绘一次（必须是偶数，隔行底色才不跳）

  /** 列定义标签：本身不渲染，<gm-table> 读它的属性和插槽。 */
  var GmCol = {
    name: "gm-col",
    props: ["type", "prop", "label", "width", "minWidth", "align", "showOverflowTooltip", "sortable", "className"],
    render: function () { return null; },
  };

  function camel(key) {
    return key.replace(/-(\w)/g, function (_, c) { return c.toUpperCase(); });
  }

  function isOn(v) {
    return v !== undefined && v !== null && v !== false;
  }

  function toPx(v) {
    var n = parseInt(v, 10);
    return n > 0 ? n : 0;
  }

  /** 从默认插槽的 vnode 里摘出列定义（支持 v-if / v-for / template 包裹）。 */
  function collectCols(nodes, out) {
    for (var i = 0; i < nodes.length; i++) {
      var vn = nodes[i];
      if (!vn || typeof vn !== "object") continue;
      if (Array.isArray(vn)) {
        collectCols(vn, out);
        continue;
      }
      if (vn.type === Vue.Fragment) {
        if (Array.isArray(vn.children)) collectCols(vn.children, out);
        continue;
      }
      if (vn.type !== GmCol) continue;
      var raw = vn.props || {};
      var p = {};
      Object.keys(raw).forEach(function (k) { p[camel(k)] = raw[k]; });
      var slots = vn.children && typeof vn.children === "object" && !Array.isArray(vn.children) ? vn.children : null;
      out.push({
        type: p.type || "",
        prop: p.prop || "",
        label: p.label == null ? "" : String(p.label),
        width: toPx(p.width),
        minWidth: toPx(p.minWidth),
        align: p.align || "",
        tip: isOn(p.showOverflowTooltip),
        sortable: isOn(p.sortable),
        cls: p.className || "",
        cell: slots && typeof slots.default === "function" ? slots.default : null,
        head: slots && typeof slots.header === "function" ? slots.header : null,
      });
    }
    return out;
  }

  function compareValues(a, b) {
    var na = typeof a === "number" ? a : a !== "" && a != null && !isNaN(a) ? Number(a) : NaN;
    var nb = typeof b === "number" ? b : b !== "" && b != null && !isNaN(b) ? Number(b) : NaN;
    if (!isNaN(na) && !isNaN(nb)) return na - nb;
    return String(a == null ? "" : a).localeCompare(String(b == null ? "" : b), "zh-CN");
  }

  var GmTable = {
    name: "gm-table",
    props: {
      data: { type: Array, default: function () { return []; } },
      height: [String, Number],
      rowKey: String,
      emptyText: { type: String, default: "暂无数据" },
      highlightCurrentRow: Boolean,
      rowClassName: [String, Function],
      size: String,
    },
    emits: ["selection-change", "row-click", "row-dblclick", "row-contextmenu", "current-change"],
    data: function () {
      return { selVer: 0, curVer: 0, sortProp: "", sortOrder: 0, vStart: 0, viewH: 0, rowH: 26 };
    },
    computed: {
      /** 排过序的行（没点排序时就是原数组）。 */
      rows: function () {
        var list = this.data || [];
        var prop = this.sortProp;
        var dir = this.sortOrder;
        if (!prop || !dir) return list;
        return list.slice().sort(function (a, b) { return dir * compareValues(a && a[prop], b && b[prop]); });
      },
    },
    watch: {
      data: function () { this.pruneState(); },
      "data.length": function () { this.pruneState(); },
    },
    created: function () {
      this._sel = new Map(); // key → row（勾选）
      this._cur = null; // 当前行 key
      this._cols = [];
      this._st = 0; // 最近一次滚动位置（keep-alive 切回时还原）
      this._raf = 0;
    },
    mounted: function () {
      var self = this;
      if (typeof window.ResizeObserver === "function") {
        this._ro = new window.ResizeObserver(function () { self.measure(); });
        this._ro.observe(this.$el);
      }
      this.measure();
    },
    activated: function () {
      // keep-alive 切回来：DOM 重新挂上后浏览器会把 scrollTop 清零，还原到离开时的位置
      var el = this.$el;
      if (el && this._st && el.scrollTop !== this._st) el.scrollTop = this._st;
      this.stickHead(true);
      this.measure();
    },
    updated: function () {
      if ((this.data || []).length > VIRTUAL_MIN) this.measureRow();
      this.stickHead(true);
    },
    beforeUnmount: function () {
      if (this._ro) this._ro.disconnect();
      if (this._raf) caf(this._raf);
      this._raf = 0;
    },
    methods: {
      keyOf: function (row) {
        if (this.rowKey && row && row[this.rowKey] != null) return row[this.rowKey];
        return toRaw(row);
      },
      isSelected: function (row) {
        return this._sel.has(this.keyOf(row));
      },
      /** 勾选行；on 不传就是反选。 */
      toggleRowSelection: function (row, on) {
        if (!row) return;
        var k = this.keyOf(row);
        var has = this._sel.has(k);
        var want = on === undefined ? !has : !!on;
        if (want === has) return;
        if (want) this._sel.set(k, row);
        else this._sel.delete(k);
        this.selVer++;
        this.emitSelection();
      },
      clearSelection: function () {
        if (!this._sel.size) return;
        this._sel.clear();
        this.selVer++;
        this.emitSelection();
      },
      toggleAll: function (on) {
        var self = this;
        if (on) (this.data || []).forEach(function (r) { self._sel.set(self.keyOf(r), r); });
        else this._sel.clear();
        this.selVer++;
        this.emitSelection();
      },
      /** 当前勾选的行（按数据原顺序）。 */
      getSelection: function () {
        var self = this;
        if (!this._sel.size) return [];
        return (this.data || []).filter(function (r) { return self._sel.has(self.keyOf(r)); });
      },
      emitSelection: function () {
        this.$emit("selection-change", this.getSelection());
      },
      setCurrentRow: function (row) {
        var k = row ? this.keyOf(row) : null;
        if (k === this._cur) return;
        this._cur = k;
        this.curVer++;
        this.$emit("current-change", row || null);
      },
      /** 数据换了：勾选 / 当前行只留还在新数据里的。 */
      pruneState: function () {
        var self = this;
        var list = this.data || [];
        if (this._sel.size) {
          var keep = new Map();
          list.forEach(function (r) {
            var k = self.keyOf(r);
            if (self._sel.has(k)) keep.set(k, r);
          });
          var changed = keep.size !== this._sel.size;
          this._sel = keep;
          if (changed) {
            this.selVer++;
            this.emitSelection();
          }
        }
        if (this._cur !== null) {
          var cur = this._cur;
          var alive = list.some(function (r) { return self.keyOf(r) === cur; });
          if (!alive) {
            this._cur = null;
            this.curVer++;
          }
        }
      },
      toggleSort: function (col) {
        if (this.sortProp !== col.prop) {
          this.sortProp = col.prop;
          this.sortOrder = 1;
        } else if (this.sortOrder === 1) {
          this.sortOrder = -1;
        } else {
          this.sortProp = "";
          this.sortOrder = 0;
        }
      },
      measure: function () {
        var el = this.$el;
        if (!el || !el.clientHeight) return;
        if (el.clientHeight !== this.viewH) this.viewH = el.clientHeight;
        this.measureRow();
        this.syncScroll();
      },
      measureRow: function () {
        var el = this.$el;
        if (!el || !el.querySelector) return;
        var tr = el.querySelector("tbody.gm-body > tr");
        var rh = tr ? tr.offsetHeight : 0;
        if (rh > 0 && rh !== this.rowH) this.rowH = rh;
      },
      onScroll: function () {
        var self = this;
        this.stickHead(false);
        if (this._raf) return;
        this._raf = raf(function () {
          self._raf = 0;
          self.syncScroll();
        });
      },
      /**
       * 固定表头：Miniblink（Blink 60）不认 position: sticky，滚动时把表头单元格平移回可视区顶部。
       * force：重绘 / keep-alive 切回后表头格子可能是新建的，强制重设一遍。
       */
      stickHead: function (force) {
        var el = this.$el;
        if (!el || !el.querySelector) return;
        var y = el.scrollTop || 0;
        if (!force && y === this._headY) return;
        this._headY = y;
        var tr = el.querySelector("thead > tr");
        if (!tr) return;
        var v = y > 0 ? "translateY(" + y + "px)" : "";
        for (var i = 0; i < tr.cells.length; i++) tr.cells[i].style.transform = v;
      },
      /** 滚动位置 → 虚拟滚动起始行（按 STEP 取整，滚一点点不重绘）。 */
      syncScroll: function () {
        var el = this.$el;
        if (!el) return;
        this._st = el.scrollTop;
        if ((this.data || []).length <= VIRTUAL_MIN) {
          if (this.vStart) this.vStart = 0;
          return;
        }
        var first = Math.floor(this._st / (this.rowH || 26));
        var start = Math.max(0, Math.floor((first - OVERSCAN) / STEP) * STEP);
        if (start !== this.vStart) this.vStart = start;
      },
      rowClass: function (row, i) {
        var out = "";
        var rc = this.rowClassName;
        if (typeof rc === "function") out = rc({ row: row, rowIndex: i }) || "";
        else if (rc) out = rc;
        if (this.highlightCurrentRow && this._cur !== null && this.keyOf(row) === this._cur) out += " on";
        return out;
      },
      onBody: function (ev) {
        var t = ev.target;
        var tr = t && t.closest ? t.closest("tr[data-i]") : null;
        if (!tr) return;
        var row = this.rows[Number(tr.getAttribute("data-i"))];
        if (!row) return;
        var td = t.closest("td");
        var col = td ? this._cols[td.cellIndex] || null : null;
        if (ev.type === "click") {
          if (col && col.type === "selection") {
            this.toggleRowSelection(row);
            return;
          }
          if (this.highlightCurrentRow) this.setCurrentRow(row);
          this.$emit("row-click", row, col, ev);
        } else if (ev.type === "dblclick") {
          if (col && col.type === "selection") return;
          this.$emit("row-dblclick", row, col, ev);
        } else {
          this.$emit("row-contextmenu", row, col, ev);
        }
      },
      /** 虚拟滚动的上下占位（单独一个 tbody，不影响 nth-child 隔行底色）。 */
      renderPad: function (key, px, span) {
        return h("tbody", { key: "pad-" + key, class: "gm-pad" }, [
          h("tr", null, [h("td", { colspan: span || 1, style: "height:" + px + "px" })]),
        ]);
      },
      renderHead: function (c, i, total, selCount) {
        var self = this;
        if (c.type === "selection") {
          return h("th", { key: i, class: "gm-sel" }, [
            h("input", {
              type: "checkbox",
              checked: total > 0 && selCount === total,
              indeterminate: selCount > 0 && selCount < total,
              disabled: total === 0,
              onChange: function (ev) { self.toggleAll(ev.target.checked); },
            }),
          ]);
        }
        var cls = [c.cls, c.align ? "is-" + c.align : "", c.type === "index" ? "no" : "", c.sortable ? "th-sort" : ""];
        var label = c.head ? c.head({ column: c, $index: i }) : c.label;
        if (c.sortable && this.sortOrder && this.sortProp === c.prop) {
          label = [label, h("span", { class: "gm-sort" }, this.sortOrder > 0 ? "▲" : "▼")];
        }
        return h(
          "th",
          { key: i, class: cls, onClick: c.sortable ? function () { self.toggleSort(c); } : undefined },
          label
        );
      },
      renderCell: function (row, i, c, ci) {
        if (c.type === "selection") {
          return h("td", { key: ci, class: "gm-sel" }, [h("input", { type: "checkbox", checked: this.isSelected(row) })]);
        }
        if (c.type === "index") return h("td", { key: ci, class: "no" }, String(i + 1));
        var cls = c.align || c.cls ? [c.cls, c.align ? "is-" + c.align : ""] : undefined;
        if (c.cell) return h("td", { key: ci, class: cls }, c.cell({ row: row, $index: i, column: c }));
        var v = c.prop ? row[c.prop] : "";
        var text = v == null ? "" : String(v);
        return h("td", { key: ci, class: cls, title: c.tip && text ? text : undefined }, text);
      },
    },
    render: function () {
      var self = this;
      var cols = collectCols(this.$slots.default ? this.$slots.default() : [], []);
      this._cols = cols;
      var rows = this.rows;
      var n = rows.length;
      void this.selVer; // 勾选变化 → 重绘
      void this.curVer; // 当前行变化 → 重绘
      var selCount = this._sel.size;

      var rh = this.rowH || 26;
      var start = 0;
      var end = n;
      if (n > VIRTUAL_MIN) {
        start = Math.min(this.vStart, Math.max(0, n - 1));
        start -= start % 2;
        var visible = Math.ceil((this.viewH || 900) / rh) + 1;
        end = Math.min(n, start + visible + OVERSCAN * 2 + STEP);
      }

      var minW = 0;
      var colEls = cols.map(function (c, i) {
        minW += c.width || c.minWidth || 80;
        return h("col", { key: i, style: c.width ? "width:" + c.width + "px" : undefined });
      });
      var heads = cols.map(function (c, i) { return self.renderHead(c, i, n, selCount); });

      var body = [];
      for (var i = start; i < end; i++) {
        var row = rows[i];
        body.push(
          h(
            "tr",
            { key: this.rowKey && row && row[this.rowKey] != null ? "k" + row[this.rowKey] : i, class: this.rowClass(row, i), "data-i": i },
            cols.map(function (c, ci) { return self.renderCell(row, i, c, ci); })
          )
        );
      }

      var parts = [h("colgroup", null, colEls), h("thead", null, [h("tr", null, heads)])];
      if (start > 0) parts.push(this.renderPad("t", start * rh, cols.length));
      parts.push(
        h("tbody", { class: "gm-body", onClick: this.onBody, onDblclick: this.onBody, onContextmenu: this.onBody }, body)
      );
      if (end < n) parts.push(this.renderPad("b", (n - end) * rh, cols.length));

      var hgt = this.height;
      var style = hgt == null || hgt === "" ? undefined : "height:" + (/^\d+$/.test(String(hgt)) ? hgt + "px" : hgt);
      return h("div", { class: "mt-wrap gm-table", style: style, onScroll: this.onScroll }, [
        h("table", { class: "mt", style: "min-width:" + minW + "px" }, parts),
        n ? null : h("div", { class: "mt-empty" }, this.emptyText),
      ]);
    },
  };

  /* ======================================================================
   * v-loading：加载遮罩
   * ==================================================================== */

  function setLoading(el, on) {
    var st = el.__gmLoading || (el.__gmLoading = { timer: 0, mask: null });
    if (on) {
      if (st.mask || st.timer) return;
      st.timer = window.setTimeout(function () {
        st.timer = 0;
        if (window.getComputedStyle(el).position === "static") el.classList.add("gm-loading-host");
        var mask = document.createElement("div");
        mask.className = "gm-loading-mask";
        mask.innerHTML = '<i class="gm-spin"></i>';
        el.appendChild(mask);
        st.mask = mask;
      }, 150);
      return;
    }
    if (st.timer) {
      window.clearTimeout(st.timer);
      st.timer = 0;
    }
    if (st.mask) {
      if (st.mask.parentNode) st.mask.parentNode.removeChild(st.mask);
      st.mask = null;
      el.classList.remove("gm-loading-host");
    }
  }

  var loadingDirective = {
    mounted: function (el, binding) { setLoading(el, !!binding.value); },
    updated: function (el, binding) {
      if (!!binding.value !== !!binding.oldValue) setLoading(el, !!binding.value);
    },
    beforeUnmount: function (el) { setLoading(el, false); },
  };

  /* ======================================================================
   * 轻提示 toast
   * ==================================================================== */

  function toast(type, message) {
    var text = String(message == null ? "" : message);
    if (!text || !document.body) return;
    var box = document.getElementById("gm-toast");
    if (!box) {
      box = document.createElement("div");
      box.id = "gm-toast";
      document.body.appendChild(box);
    }
    var kind = type === "success" || type === "warning" || type === "error" ? type : "info";
    var last = box.lastChild;
    var item;
    if (last && last.__text === text && last.__kind === kind) {
      item = last; // 同一句连着弹：只续时间，不叠一排
      window.clearTimeout(item.__timer);
    } else {
      item = document.createElement("div");
      item.className = "gm-toast-item " + kind;
      item.textContent = text;
      item.__text = text;
      item.__kind = kind;
      box.appendChild(item);
      while (box.childNodes.length > 4) box.removeChild(box.firstChild);
    }
    item.__timer = window.setTimeout(function () {
      if (item.parentNode) item.parentNode.removeChild(item);
    }, kind === "error" ? 4000 : 2200);
  }

  /* ======================================================================
   * 确认框 confirm → Promise<boolean>
   * ==================================================================== */

  function confirm(message, title, type) {
    return new Promise(function (resolve) {
      if (!document.body) {
        resolve(window.confirm(String(message || "")));
        return;
      }
      var mask = document.createElement("div");
      mask.className = "dlg-mask gm-confirm";
      mask.innerHTML =
        '<div class="dlg gm-confirm-box"><h3></h3><p class="gm-confirm-text"></p>' +
        '<div class="dlg-actions"><button class="btn primary" type="button" data-ok>确定</button>' +
        '<button class="btn" type="button" data-cancel>取消</button></div></div>';
      mask.querySelector("h3").textContent = title || "确认";
      mask.querySelector("p").textContent = String(message == null ? "" : message);
      var okBtn = mask.querySelector("[data-ok]");
      if (type === "error") okBtn.className = "btn danger";
      var finished = false;
      function done(value) {
        if (finished) return;
        finished = true;
        document.removeEventListener("keydown", onKey, true);
        if (mask.parentNode) mask.parentNode.removeChild(mask);
        resolve(value);
      }
      function onKey(ev) {
        var k = ev.key || "";
        if (k === "Escape" || ev.keyCode === 27) {
          ev.preventDefault();
          ev.stopPropagation();
          done(false);
        } else if (k === "Enter" || ev.keyCode === 13) {
          ev.preventDefault();
          ev.stopPropagation();
          done(true);
        }
      }
      okBtn.onclick = function () { done(true); };
      mask.querySelector("[data-cancel]").onclick = function () { done(false); };
      mask.addEventListener("mousedown", function (ev) {
        if (ev.target === mask) done(false);
      });
      document.addEventListener("keydown", onKey, true);
      document.body.appendChild(mask);
      okBtn.focus();
    });
  }

  /* ======================================================================
   * 对话框 <gm-dialog v-model>
   * ==================================================================== */

  var GmDialog = {
    name: "gm-dialog",
    props: {
      modelValue: Boolean,
      title: String,
      width: { type: [String, Number], default: "420px" },
      closeOnMask: { type: Boolean, default: true },
    },
    emits: ["update:modelValue", "close"],
    computed: {
      boxStyle: function () {
        var w = this.width;
        return { width: typeof w === "number" || /^\d+$/.test(String(w)) ? w + "px" : w };
      },
    },
    watch: {
      modelValue: function (v) {
        if (v) document.addEventListener("keydown", this.onKey, true);
        else document.removeEventListener("keydown", this.onKey, true);
      },
    },
    mounted: function () {
      if (this.modelValue) document.addEventListener("keydown", this.onKey, true);
    },
    deactivated: function () {
      if (this.modelValue) this.close();
    },
    beforeUnmount: function () {
      document.removeEventListener("keydown", this.onKey, true);
    },
    methods: {
      close: function () {
        this.$emit("update:modelValue", false);
        this.$emit("close");
      },
      onKey: function (ev) {
        if (ev.key === "Escape" || ev.keyCode === 27) {
          ev.preventDefault();
          this.close();
        }
      },
      onMask: function () {
        if (this.closeOnMask) this.close();
      },
    },
    template:
      '<div v-if="modelValue" class="dlg-mask" @mousedown.self="onMask">' +
      '<div class="dlg gm-dialog" :style="boxStyle">' +
      '<h3 v-if="title">{{ title }}</h3>' +
      "<slot></slot>" +
      '<div v-if="$slots.footer" class="dlg-actions"><slot name="footer"></slot></div>' +
      "</div></div>",
  };

  /* ======================================================================
   * 右键菜单 mixin
   * ==================================================================== */

  var openMenus = [];
  var menuListening = false;

  function closeAllMenus() {
    var list = openMenus.slice();
    for (var i = 0; i < list.length; i++) list[i].hideCtx();
  }

  function listenMenus() {
    if (menuListening) return;
    menuListening = true;
    document.addEventListener("click", closeAllMenus);
    window.addEventListener("blur", closeAllMenus);
    window.addEventListener("resize", closeAllMenus);
    document.addEventListener("keydown", function (ev) {
      if (openMenus.length && (ev.key === "Escape" || ev.keyCode === 27)) closeAllMenus();
    });
  }

  var ctxMixin = {
    data: function () {
      return { ctx: { visible: false, kind: "", x: 0, y: 0, row: null, flip: false } };
    },
    computed: {
      ctxStyle: function () {
        return { left: this.ctx.x + "px", top: this.ctx.y + "px" };
      },
    },
    methods: {
      /** 在鼠标处打开菜单；kind 区分同一页的多个菜单，row 是右键的那一行。 */
      openCtx: function (ev, kind, row) {
        if (ev && ev.preventDefault) ev.preventDefault();
        closeAllMenus();
        listenMenus();
        this.ctx.kind = kind || "";
        this.ctx.row = row === undefined ? null : row;
        this.ctx.x = ev ? ev.clientX : 0;
        this.ctx.y = ev ? ev.clientY : 0;
        this.ctx.flip = false;
        this.ctx.visible = true;
        if (openMenus.indexOf(this) < 0) openMenus.push(this);
        this.$nextTick(this.fitCtx);
      },
      hideCtx: function () {
        if (this.ctx.visible) this.ctx.visible = false;
        var idx = openMenus.indexOf(this);
        if (idx >= 0) openMenus.splice(idx, 1);
      },
      /** 菜单贴边时往回挪，别出窗口（同一时刻只开一个菜单，所以直接找页面上可见的 .acct-ctx）。 */
      fitCtx: function () {
        if (!this.ctx.visible) return;
        var menus = document.querySelectorAll(".acct-ctx");
        for (var i = 0; i < menus.length; i++) {
          var m = menus[i];
          if (!m.offsetWidth) continue;
          var w = m.offsetWidth;
          var hh = m.offsetHeight;
          var vw = window.innerWidth;
          var vh = window.innerHeight;
          if (this.ctx.x + w > vw - 4) this.ctx.x = Math.max(4, vw - w - 4);
          if (this.ctx.y + hh > vh - 4) this.ctx.y = Math.max(4, vh - hh - 4);
          this.ctx.flip = this.ctx.x + w + 180 > vw; // 二级菜单往左弹
          break;
        }
      },
    },
    deactivated: function () {
      this.hideCtx();
    },
    beforeUnmount: function () {
      this.hideCtx();
    },
  };

  /* ====================================================================== */

  function install(app) {
    app.component("gm-table", GmTable);
    app.component("gm-col", GmCol);
    app.component("gm-dialog", GmDialog);
    app.directive("loading", loadingDirective);
  }

  window.GmUI = {
    install: install,
    toast: toast,
    confirm: confirm,
    ctxMixin: ctxMixin,
    closeAllMenus: closeAllMenus,
    GmTable: GmTable,
    GmCol: GmCol,
    GmDialog: GmDialog,
  };
})();
