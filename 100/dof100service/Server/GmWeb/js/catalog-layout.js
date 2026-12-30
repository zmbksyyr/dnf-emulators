"use strict";
window.GmCatalogLayout = (() => {
    const gap = 6;
    // 一页放多少件由可用面积决定：铺满即可，多出来的翻页，不在列表里滚动。
    function capacity(box, minWidth, rowHeight) {
        const style = getComputedStyle(box);
        const width = box.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
        const height = box.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
        const columns = Math.max(1, Math.floor((width + gap) / (minWidth + gap)));
        const rows = Math.max(3, Math.floor((height + gap) / (rowHeight + gap)));
        box.style.setProperty("--columns", columns);
        // 余下的高度摊到每一行，底部不留空。
        box.style.setProperty("--row-height", Math.max(rowHeight, Math.floor((height + gap) / rows) - gap) + "px");
        return Math.min(200, columns * rows);
    }
    // 窗口、账号栏或日志高度变化后，按新的面积重新取一页。
    function onResize(box, changed) {
        let last = "";
        const resize = GmUI.debounce(changed,120);
        new ResizeObserver(() => {
            const now = box.clientWidth + "x" + box.clientHeight;
            if (!box.clientWidth || now === last) return;
            last = now;
            resize();
        }).observe(box);
    }
    const tableOf = prefix => document.getElementById(prefix === "mail" ? "mail-records" : prefix + "-results");
    const boxOf = prefix => tableOf(prefix).closest(".inventory-table-wrap,.mail-table-wrap");
    // 按实际表头和行高分页，拖动账号栏时重新计算。
    function size(prefix) {
        const box = boxOf(prefix), table = tableOf(prefix);
        const height = box.clientHeight - (table.querySelector(".vxe-table--header-wrapper")?.offsetHeight || 34) -
            [...box.children].reduce((sum, node) => sum + (node === table ? 0 : node.offsetHeight), 0);
        const rowVar = prefix === "mail" ? "--gm-mail-row-height" : "--gm-catalog-row-height";
        const style = getComputedStyle(table);
        const minimum = parseFloat(style.getPropertyValue(rowVar)) || (prefix === "mail" ? 60 : 42);
        const rows = Math.max(1, Math.floor(height / minimum));
        box.style.setProperty("--row-height", Math.max(minimum, Math.floor(height / rows)) + "px");
        return Math.min(200, rows);
    }

    function pager(prefix, loadOffset) {
        const scroller = boxOf(prefix);
        const stack = prefix === "stack";
        const footer = stack ? scroller.querySelector(".mail-manager-footer") : GmUI.el("div");
        if (stack) scroller.closest(".inventory-layout").after(footer);
        else scroller.closest("[data-panel=mail]").querySelector(".mail-manager-footer").prepend(footer);
        footer.classList.add("gm-catalog-footer");
        const pages = GmUI.pager(footer, {
            label:stack ? "物品" : "邮件", prefix, edges:true, always:true, showCount:false, onPage:loadOffset
        });
        const count = GmUI.el("span", "gm-page-count");
        if (stack) footer.append(count);

        // 保留首件位置。改变窗口、账号栏或行高后，以新的可见行数对齐页首。
        let start = 0, pageSize = 0;
        function fit() {
            if (!pageSize || !scroller.clientWidth || !scroller.clientHeight) return;
            const wanted = size(prefix);
            if (wanted !== pageSize) loadOffset(Math.floor(start / wanted) * wanted);
        }
        onResize(scroller, fit);
        return (offset, capacity, total, query) => {
            start = offset;
            pageSize = capacity;
            pages.update(total,offset,capacity);
            if (stack) {
                count.textContent = (query ? "已筛选 · " : "") + total.toLocaleString() + " 件";
                count.title = query ? `已按“${query}”筛选，点“重置”查看全部` : "";
            }
            if (total && scroller.clientHeight) requestAnimationFrame(fit);
        };
    }

    function syncBatch(snapshot = window.GmBatch?.snapshot()) {
        if (!snapshot) return;
        for (const button of document.querySelectorAll("#stack-results .gm-add-item:not([aria-busy])")) {
            const row = snapshot.items.find(entry => entry.itemId === Number(button.dataset.itemId));
            button.title = row ? "清单数量 × " + row.count + "，点击继续添加" : "加入清单";
            button.classList.toggle("in-batch", !!row);
            button.querySelector("span").textContent = row ? "追加" : "清单";
        }
    }
    document.addEventListener("gm:batch-changed", e => syncBatch(e.detail));
    function addToBatch(item, getCount) {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "gm-add-item secondary";
        const label = document.createElement("span");
        label.textContent = "清单";
        button.append(label);
        button.title = "加入清单";
        button.setAttribute("aria-label", item.name + " 加入清单");
        button.dataset.itemId = item.id;
        let pending = 0;
        button.onclick = async () => {
            const count = getCount();
            pending++;
            label.textContent = "…";
            button.title = "正在校验，仍可继续添加";
            button.setAttribute("aria-busy","true");
            try {
                await window.GmBatch.add(item.id, count, item.name);
            } finally {
                if (--pending === 0) {
                    button.removeAttribute("aria-busy");
                    syncBatch();
                }
            }
        };
        return button;
    }
    return { pager, addToBatch, size, capacity, onResize, syncBatch };
})();
