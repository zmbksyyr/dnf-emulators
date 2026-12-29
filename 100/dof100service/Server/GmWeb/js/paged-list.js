"use strict";
// 新页面共用的列表：按面积铺满，一页放不下就翻页，不在列表里滚动。
window.GmPages = (() => {
    const {el,button,debounce} = window.GmUI;
    // 普通目录返回元素，指定 grid 时返回 VXE 行。两者共用页容量、偏移和过期响应处理。
    function list(host, {label, minWidth = 10000, rowHeight = 50, empty = "没有符合条件的内容", load, render, header, grid}) {
        host.classList.add("gm-paged");
        const box = el("div", grid ? "gm-paged-grid" : "gm-paged-rows");
        if (grid) box.append(grid);
        else box.setAttribute("role", "list");
        (grid || box).setAttribute("aria-label", label);
        if (header) host.append(header);
        host.append(box);
        const pager = GmUI.pager(host,{label,compact:true,onPage:go});
        let offset = 0, size = 0, total = 0, sequence = 0;
        function display(records, text) {
            if (grid) return GmUI.setRows(grid,records,text);
            box.replaceChildren(...records);
            if (!records.length) box.append(el("p", "gm-paged-empty", text));
        }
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
                box.style.setProperty("--gm-row-offset", offset);
                display(reply.items.map(render), reply.empty || empty);
            } catch (error) {
                if (current !== sequence) return;
                total = 0;
                display([], error.message);
            }
            pager.update(total,offset,size);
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
                display([], text);
                pager.clear();
            }
        };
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
