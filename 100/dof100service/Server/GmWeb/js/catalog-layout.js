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
        let timer = 0, last = "";
        new ResizeObserver(() => {
            const now = box.clientWidth + "x" + box.clientHeight;
            if (!box.clientWidth || now === last) return;
            last = now;
            clearTimeout(timer);
            timer = setTimeout(changed, 120);
        }).observe(box);
    }
    const tableOf = prefix => document.getElementById(prefix === "mail" ? "mail-records" : prefix + "-results").closest("table");
    const boxOf = prefix => tableOf(prefix).closest(".inventory-table-wrap,.mail-table-wrap");
    // 物品列表一行一件，扣掉表头后能放几行就取几件。
    function size(prefix) {
        const box = boxOf(prefix), table = tableOf(prefix);
        const height = box.clientHeight - table.tHead.offsetHeight -
            [...box.children].reduce((sum, node) => sum + (node === table ? 0 : node.offsetHeight), 0);
        const rowVar = prefix === "mail" ? "--gm-mail-row-height" : "--gm-catalog-row-height";
        const minimum = parseFloat(getComputedStyle(table).getPropertyValue(rowVar)) || (prefix === "mail" ? 60 : 42);
        const rows = Math.max(prefix === "mail" ? 1 : 3, Math.floor(height / minimum));
        box.style.setProperty("--row-height", Math.max(minimum, Math.floor(height / rows)) + "px");
        return Math.min(200, rows);
    }

    // 分类放不下时先收起件数少的，点“更多”再全部展开。
    function fitNav(nav) {
        const fit = () => {
            nav.querySelector(".cat-more")?.remove();
            const all = [...nav.querySelectorAll(".cat")];
            all.forEach(button => button.hidden = false);
            if (nav.dataset.open || !nav.clientHeight || nav.scrollHeight <= nav.clientHeight + 1) {
                if (!nav.dataset.open) return;
            }
            const more = document.createElement("button");
            more.type = "button";
            more.className = "cat-more";
            nav.append(more);
            if (nav.dataset.open) more.textContent = "收起";
            else {
                // 按可见数量二分，避免分类很多时每隐藏一个按钮就强制重新排版。
                const choices = all.filter(button => !button.classList.contains("active"));
                let low = 0, high = choices.length;
                more.textContent = "更多（99）";
                while (low < high) {
                    const visible = Math.ceil((low + high) / 2);
                    choices.forEach((button, i) => button.hidden = i >= visible);
                    if (nav.scrollHeight <= nav.clientHeight + 1) low = visible;
                    else high = visible - 1;
                }
                choices.forEach((button, i) => button.hidden = i >= low);
                more.textContent = `更多（${choices.length - low}）`;
            }
            more.onclick = () => {
                if (nav.dataset.open) delete nav.dataset.open;
                else nav.dataset.open = "1";
                fit();
                nav.scrollTop = 0;
            };
        };
        if (!nav.dataset.fitted) {
            nav.dataset.fitted = "1";
            onResize(nav, () => fitNav(nav));
        }
        fit();
    }

    function pager(prefix, loadOffset) {
        const byId = suffix => document.getElementById(prefix + "-" + suffix);
        const prev = byId("prev"), next = byId("next"), status = byId("page");
        const footer = status.parentElement;
        const scroller = boxOf(prefix);
        if (prefix === "stack") scroller.closest(".inventory-layout").after(footer);
        footer.classList.add("gm-catalog-footer");

        const form = document.createElement("form");
        form.className = "gm-catalog-pager";
        const label = prefix === "item" ? "装备" : prefix === "mail" ? "邮件" : "物品";
        form.setAttribute("aria-label", label + "翻页");
        form.innerHTML = `
            <button type="button" class="gm-page-edge">首页</button>
            <input type="number" inputmode="numeric" min="1" step="1" required
                id="${prefix}-page-input" data-no-slider aria-label="${label}页码">
            <button type="submit">跳转</button>
            <button type="button" class="gm-page-edge">末页</button>`;
        const [first, last] = form.querySelectorAll(".gm-page-edge");
        const input = form.querySelector("input");
        first.after(prev);
        input.after(status);
        last.before(next);
        footer.prepend(form);
        const count = document.createElement("span");
        count.className = "gm-page-count";
        if (prefix === "stack") footer.append(count);

        let current, pages, pageSize;
        function jump(page) {
            if (page < 1 || page > pages || page === current) return;
            loadOffset((page - 1) * pageSize);
        }
        first.onclick = () => jump(1);
        prev.onclick = () => jump(current - 1);
        next.onclick = () => jump(current + 1);
        last.onclick = () => jump(pages);
        input.onfocus = () => input.select();
        form.onsubmit = event => {
            event.preventDefault();
            jump(input.valueAsNumber);
        };
        function render(offset, size, total, query) {
            pageSize = size;
            current = Math.floor(offset / size) + 1;
            pages = Math.max(1, Math.ceil(total / size));
            input.max = String(pages);
            input.value = String(current);
            status.textContent = "/ " + pages + " 页";
            status.setAttribute("aria-label", `第 ${current} 页，共 ${pages} 页`);
            prev.disabled = first.disabled = current <= 1;
            next.disabled = last.disabled = current >= pages;
            input.disabled = form.querySelector("[type=submit]").disabled = pages <= 1;
            if (prefix === "stack") {
                count.textContent = (query ? "已筛选 · " : "") + total.toLocaleString() + " 件";
                count.title = query ? `已按“${query}”筛选，点“重置”查看全部` : "";
            }
            // 刚打开页面时布局可能还没定，取回来再核对一次。
            if (total && scroller.clientHeight) requestAnimationFrame(fit);
        }
        const fit = () => {
            if (!scroller.clientWidth || !scroller.clientHeight) return;
            const wanted = size(prefix);
            if (pageSize && wanted !== pageSize) loadOffset(Math.floor((current - 1) * pageSize / wanted) * wanted);
        };
        onResize(scroller, fit);
        render(0, 1, 0);
        pageSize = 0;
        return render;
    }

    function syncBatch(snapshot = window.GmBatch?.snapshot()) {
        if (!snapshot) return;
        for (const button of document.querySelectorAll("#stack-results .gm-add-item:not([aria-busy])")) {
            const row = snapshot.items.find(entry => entry.itemId === Number(button.dataset.itemId));
            button.title = row ? "清单数量 × " + row.count + "，点击继续添加" : "加入清单";
            button.textContent = row ? "✓" : "＋";
        }
    }
    document.addEventListener("gm:batch-changed", e => syncBatch(e.detail));
    function addToBatch(item, quantity) {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "gm-add-item secondary";
        button.textContent = "＋";
        button.title = "加入清单";
        button.setAttribute("aria-label", item.name + " 加入清单");
        button.dataset.itemId = item.id;
        let pending = 0;
        button.onclick = async () => {
            if (!quantity.reportValidity()) return;
            const count = Number(quantity.value);
            pending++;
            button.textContent = "…";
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
    return { pager, addToBatch, size, capacity, onResize, fitNav, syncBatch };
})();
