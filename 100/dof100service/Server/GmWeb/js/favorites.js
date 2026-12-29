(() => {
    "use strict";
    const store = window.GmPresets, context = window.DNF100GMContext;
    function node(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text != null) el.textContent = text;
        return el;
    }
    function action(label, fn, cls) {
        const el = node("button", cls, label);
        el.type = "button";
        el.onclick = fn;
        return el;
    }
    // 原生 dialog[open] 表示正在编辑存档，会暂停角色列表刷新和 Alt+K。
    const dialog = node("div");
    dialog.id = "gm-favorites";
    dialog.setAttribute("role","dialog");
    dialog.setAttribute("aria-modal","false");
    dialog.setAttribute("aria-labelledby","gm-favorites-title");
    dialog.innerHTML = `
      <div class="gf-head">
        <h2 id="gm-favorites-title">收藏</h2><span class="gf-target"></span>
        <button type="button" class="gf-close" aria-label="关闭收藏">关闭</button>
      </div>
      <div class="gf-tools">
        <input type="search" placeholder="搜名称、物品代码或功能" aria-label="搜索收藏">
        <button type="button" class="gf-library" id="batch-presets">组合库</button>
        <button type="button" class="gf-import">导入收藏</button>
      </div>
      <div class="gf-feedback" role="status"></div>
      <div class="gf-body"></div>`;
    const find = selector => dialog.querySelector(selector);
    const body = find(".gf-body"), search = find("input"), feedback = find(".gf-feedback");
    document.body.append(dialog);
    const isOpen = () => dialog.hasAttribute("open");
    const trigger = action("收藏", () => isOpen() ? close() : open());
    trigger.id = "gm-favorites-open";
    trigger.setAttribute("aria-haspopup", "dialog");
    trigger.setAttribute("aria-controls", dialog.id);
    trigger.setAttribute("aria-expanded", "false");
    document.querySelector(".header-actions").prepend(trigger);
    function close() {
        dialog.removeAttribute("open");
        trigger.setAttribute("aria-expanded", "false");
        if (dialog.contains(document.activeElement)) trigger.focus({preventScroll:true});
    }
    find(".gf-close").onclick = close;
    document.addEventListener("pointerdown", event => {
        if (isOpen() && !dialog.contains(event.target) && !trigger.contains(event.target) &&
            !event.target.closest("#gm-targets, .arad-character-dialog, .arad-character-open")) close();
    });
    document.addEventListener("keydown", event => {
        if (event.key === "Escape" && isOpen() && !document.querySelector("dialog:modal, #mail-overlay:not(.hidden)")) {
            close();
        }
    });
    function leave(fn) {
        close();
        return fn();
    }
    find(".gf-library").onclick = () => leave(() => window.GmBatch.openLibrary());
    find(".gf-import").onclick = () => leave(() => window.GmBatch.openLibrary(true));
    search.oninput = render;
    const saved = id => store.singles().find(row => row.id === Number(id));
    function syncStar(star) {
        const active = !!saved(star.dataset.itemId);
        star.textContent = active ? "取消收藏" : "收藏物品";
        star.title = (active ? "取消收藏 " : "收藏 ") + star.dataset.itemName;
        star.setAttribute("aria-label", star.title);
        star.setAttribute("aria-pressed", String(active));
    }
    function syncStars(id) {
        for (const star of document.querySelectorAll(".gm-item-star"))
            if (id == null || Number(star.dataset.itemId) === id) syncStar(star);
    }
    function change(fn) {
        try {
            fn();
            feedback.textContent = "";
            return true;
        } catch (error) {
            if (isOpen()) feedback.textContent = error.message;
            else message(error.message, "warning", "未保存收藏");
            return false;
        }
    }
    function button({id, name, kind}, getCount) {
        id = Number(id);
        const star = action("", event => {
            event.stopPropagation();
            const remove = !!saved(id);
            if (!change(() => store.setSingle(id, remove ? null : {id, name, kind, count:getCount?.() ?? 1}))) return;
            syncStars(id);
            if (isOpen()) render();
        }, "gm-item-star");
        star.dataset.itemId = id;
        star.dataset.itemName = name || "#" + id;
        syncStar(star);
        return star;
    }
    function menu(event, item, getCount) {
        document.getElementById("gm-favorite-menu")?.remove();
        const popup = node("div");
        popup.id = "gm-favorite-menu";
        popup.popover = "auto";
        popup.setAttribute("role","menu");
        const choice = button(item, getCount);
        choice.setAttribute("role","menuitem");
        choice.addEventListener("click", () => popup.hidePopover());
        popup.append(choice);
        popup.ontoggle = e => { if (e.newState === "closed") popup.remove(); };
        (event.target.closest("dialog") || document.body).append(popup);
        popup.showPopover();
        popup.style.left = Math.min(event.clientX, innerWidth - popup.offsetWidth - 8) + "px";
        popup.style.top = Math.min(event.clientY, innerHeight - popup.offsetHeight - 8) + "px";
        choice.focus({preventScroll:true});
    }
    function updateTarget() {
        const who = context.getCharacter(), info = context.getStatus();
        const target = find(".gf-target");
        target.textContent = who ? "收件人  " + who.name + " · " + (who.cid != null ? "CID " + who.cid :
            "账号 " + (who.accountName || who.accountId)) : "尚未选择角色";
        target.title = target.textContent;
        const bag = window.GmSend.autoBag();
        const issue = !who ? "请先选择角色" : !(bag ? info.adminReady : info.mailReady) ? "服务尚未就绪" : info.busy ? "操作处理中" : "";
        for (const send of body.querySelectorAll(".gf-send")) {
            send.textContent = "发送";
            send.disabled = !!issue;
            send.title = issue || "发给 " + who.name;
        }
    }
    function singleRow(item) {
        const {id, name, kind} = item;
        const row = node("div","gf-row");
        const count = node("input");
        count.type = "number";
        count.min = 1;
        count.max = kind === "equipment" ? 9 : 1000000;
        count.required = true;
        count.dataset.noSlider = "";
        count.value = item.count;
        count.title = "常用数量，修改后自动保存";
        count.setAttribute("aria-label", (name || "#" + id) + " 常用数量");
        count.onchange = () => {
            if (!count.validity.valid) return;
            if (!change(() => store.setSingle(id, {id, name, kind, count:count.valueAsNumber})))
                count.value = saved(id).count;
        };
        const locate = () => {
            if (count.reportValidity()) leave(() => window.GmSend.openItem(id, kind, count.valueAsNumber));
        };
        const pick = action("", locate, "gf-pick");
        pick.title = "在发放页打开 " + (name || "#" + id);
        pick.append(node("strong","",name || "#" + id), node("small","",(kind === "equipment" ? "装备" : "物品") + " · #" + id));
        const send = kind === "equipment" ? action("配置", locate) : action("发送", () => {
            if (count.reportValidity()) window.GmSend.sendStackable({id,name},count.valueAsNumber);
        }, "primary gf-send");
        row.append(button(item), createItemIcon(id,item.rarity,pick.querySelector("strong")), pick, count, send);
        return row;
    }
    function collectionRow(preset) {
        const row = node("div","gf-row");
        const star = action(preset.star ? "取消收藏" : "收藏", () => {
            if (change(() => store.toggle("stars",preset.id))) render();
        }, "gf-star");
        star.title = (preset.star ? "取消收藏 " : "收藏 ") + preset.name;
        star.setAttribute("aria-label", star.title);
        star.setAttribute("aria-pressed", String(preset.star));
        const load = () => leave(() => window.GmBatch.openCollection(preset.id));
        const pick = action("",load,"gf-pick");
        const total = preset.items.reduce((sum,item) => sum + item.count, 0);
        pick.append(node("strong","",preset.name), node("small","",(preset.pinned ? "置顶 · " : "") +
            (preset.builtIn ? "内置 · " : "") + preset.items.length + " 种 · " + total + " 件"));
        row.append(star, pick, action("载入",load));
        return row;
    }
    function render() {
        const q = search.value.trim().toLowerCase();
        const matches = value => String(value).toLowerCase().includes(q);
        const frag = document.createDocumentFragment();
        function group(title, rows, hint, cls) {
            if (q && !rows.length) return;
            const list = node("div", cls);
            if (rows.length) list.append(...rows);
            else list.append(node("p", "gf-hint", hint));
            frag.append(node("h3", "", title + "  ·  " + rows.length), list);
        }
        const items = store.singles().filter(row => matches(row.name) || matches("#" + row.id));
        group("单件收藏", items.map(singleRow), "在物品发送列表右键收藏，可保存常用数量。");
        const collections = store.list().filter(row => matches(row.name) ||
            row.items.some(item => matches(item.name) || matches("#" + item.itemId)));
        group("收藏组合", collections.map(collectionRow), "在组合库中保存发放清单。");
        const links = [...document.querySelectorAll(".tool-navigation [data-gm-pinned]")];
        group("常用功能", links.filter(tab => matches(tab.dataset.gmTitle || tab.textContent)).map(tab =>
            action(tab.dataset.gmTitle || tab.textContent, () => leave(() => tab.click()))), "可在页面标题旁添加常用功能。", "gf-links");
        if (!frag.childElementCount) frag.append(node("p", "gf-hint", "没有匹配的收藏。"));
        body.replaceChildren(frag);
        updateTarget();
    }
    function open() {
        store.read();
        search.value = "";
        feedback.textContent = store.issue();
        render();
        dialog.setAttribute("open","");
        trigger.setAttribute("aria-expanded","true");
        body.scrollTop = 0;
        search.focus();
    }
    for (const event of ["dnf100:state-changed", "dnf100:character-selected", "dnf100:characters-updated"])
        document.addEventListener(event, () => { if (isOpen()) updateTarget(); });
    document.getElementById("gm-batch").addEventListener("close", () => { if (isOpen()) render(); });
    window.addEventListener("storage", event => {
        if (event.key !== store.storageKey && event.key !== null) return;
        if (event.key === null) store.read();
        syncStars();
        if (isOpen()) render();
    });
    window.GmFavorites = {button, menu, open, count:id => saved(id)?.count ?? 1};
})();
