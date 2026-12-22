"use strict";
// 新页面共用的列表：按面积铺满，一页放不下就翻页，不在列表里滚动。
window.GmPages = (() => {
    function el(tag, className = "", text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined) node.textContent = text;
        return node;
    }
    function button(text, onclick, className = "secondary") {
        const node = el("button", className, text);
        node.type = "button";
        node.onclick = onclick;
        return node;
    }
    // load(offset, limit) 返回 {total, items}；render(item) 返回一个元素。
    function list(host, {label, minWidth = 10000, rowHeight = 50, empty = "没有符合条件的内容", load, render, header}) {
        host.classList.add("gm-paged");
        const box = el("div", "gm-paged-rows"), foot = el("div", "gm-paged-foot");
        box.setAttribute("role", "list");
        box.setAttribute("aria-label", label);
        if (header) host.append(header);
        host.append(box, foot);
        const count = el("span", "gm-paged-count"), input = el("input");
        input.type = "number";
        input.min = "1";
        input.dataset.noSlider = "";
        input.setAttribute("aria-label", label + "页码");
        const pages = el("span"), prev = button("‹", () => go(offset - size)), next = button("›", () => go(offset + size));
        prev.setAttribute("aria-label", label + "上一页");
        next.setAttribute("aria-label", label + "下一页");
        input.onchange = () => go((Math.min(Math.max(1, input.valueAsNumber || 1), Math.max(1, Math.ceil(total / size))) - 1) * size);
        foot.append(count, prev, input, pages, next);
        let offset = 0, size = 0, total = 0, sequence = 0;
        async function go(position = offset) {
            if (!box.clientWidth) return;
            size = window.GmCatalogLayout.capacity(box, minWidth, rowHeight);
            offset = Math.max(0, Math.floor(position / size) * size);
            const current = ++sequence;
            try {
                const reply = await load(offset, size);
                if (current !== sequence || !reply) return;
                total = reply.total;
                if (offset && offset >= total) return go((Math.ceil(total / size) - 1) * size);
                box.replaceChildren(...reply.items.map(render));
                if (!reply.items.length) box.append(el("p", "gm-paged-empty", reply.empty || empty));
            } catch (error) {
                if (current !== sequence) return;
                total = 0;
                box.replaceChildren(el("p", "gm-paged-empty", error.message));
            }
            const last = Math.max(1, Math.ceil(total / size));
            count.textContent = `共 ${total.toLocaleString("zh-CN")}`;
            input.value = String(offset / size + 1);
            input.max = String(last);
            pages.textContent = "/ " + last;
            prev.disabled = offset <= 0;
            next.disabled = offset + size >= total;
            input.disabled = last <= 1;
        }
        window.GmCatalogLayout.onResize(box, () => {
            if (window.GmCatalogLayout.capacity(box, minWidth, rowHeight) !== size) go();
        });
        return {
            reset: () => go(0),
            refresh: () => go(),
            clear(text) {
                ++sequence;
                total = 0;
                box.replaceChildren(el("p", "gm-paged-empty", text));
                count.textContent = pages.textContent = input.value = "";
                prev.disabled = next.disabled = input.disabled = true;
            }
        };
    }
    function debounce(work, wait = 250) {
        let timer = 0;
        return () => { clearTimeout(timer); timer = setTimeout(work, wait); };
    }
    function select(label, options) {
        const node = el("select");
        node.setAttribute("aria-label", label);
        for (const [value, text] of options) node.append(new Option(text, value));
        return node;
    }
    function search(placeholder, changed) {
        const node = el("input");
        node.type = "search";
        node.placeholder = placeholder;
        node.setAttribute("aria-label", placeholder);
        node.oninput = debounce(changed);
        return node;
    }
    const difficulties = ["普通级", "冒险级", "勇士级", "王者级", "地狱级"];
    // 数据库里是标准时间，页面一律用本机时间。
    const time = value => value ? new Date(value).toLocaleString("zh-CN", {hour12:false}) : "";
    const local = value => {
        if (!value) return "";
        const date = new Date(value);
        return new Date(date - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
    };
    const onOpen = (tab, work) => document.querySelector(`[data-tab="${tab}"]`).addEventListener("click", work);
    return {el, button, list, debounce, select, search, difficulties, time, local, onOpen};
})();
