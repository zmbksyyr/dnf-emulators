// 复用角色总览已加载的背包数据，在同一位置浏览个人仓库和账号金库。
(() => {
    "use strict";
    if (window.GmCopy?.active) return;
    const panel = document.querySelector('[data-panel="overview"]');
    const inventory = panel.querySelector(".inventory-manager");
    const heading = inventory.querySelector(".inventory-heading");
    const nav = document.querySelector(".tool-navigation");
    function button(text, title, click, glyph) {
        const el = document.createElement("button");
        el.type = "button";
        el.title = title;
        el.setAttribute("aria-label", title);
        if (glyph) el.innerHTML = uiIcon(glyph);
        el.append(text);
        el.onclick = click;
        return el;
    }
    const spaces = document.createElement("nav");
    spaces.className = "overview-spaces";
    spaces.setAttribute("aria-label", "背包与仓库");
    const filters = inventory.querySelector(".inventory-toolbar");
    // 仓库和金库已随 inventory 返回。只切换已读物品的范围，不发第二轮请求。
    const fields = [...filters.querySelectorAll("input,select")];
    const views = new Map();
    let scope = "bag";
    function switchSpace(next) {
        if (next === scope) return;
        views.set(scope, {mode:inventoryView.mode, group:inventoryView.group, values:fields.map(el => el.value),
            scroll:inventory.scrollTop});
        scope = next;
        const view = views.get(next);
        const stored = next !== "bag";
        inventoryView.storage = stored ? next : null;
        inventoryView.chosen = null;
        inventoryView.group = stored ? next : view?.group || "all";
        inventoryView.mode = view?.mode || (stored ? "grid" : "simulation");
        fields.forEach((el,i) => el.value = view?.values[i] || "");
        inventory.classList.toggle("overview-storage",stored);
        document.getElementById("inventory-refresh").textContent = stored ? "刷新" : "刷新背包";
        for (const tab of spaces.children) {
            if (tab.dataset.scope === next) tab.setAttribute("aria-current","page");
            else tab.removeAttribute("aria-current");
        }
        hideItemTooltip();
        renderInventory();
        inventory.scrollTop = view?.scroll || 0;
    }
    for (const [key,name,label,glyph] of [["bag","背包","背包","inventory"],["cargo","仓库","个人仓库","cubes"],["vault","金库","账号金库","cash"]]) {
        const tab = button(name,label,() => switchSpace(key),glyph);
        tab.dataset.scope = key;
        if (key === scope) tab.setAttribute("aria-current","page");
        spaces.append(tab);
    }
    heading.prepend(spaces);
    let owner;
    document.addEventListener("dnf100:character-selected", () => {
        const next = window.DNF100GMContext.getCharacter()?.id;
        if (owner === next) return;
        owner = next;
        views.clear();
        fields.forEach(el => el.value = "");
    });
    document.addEventListener("dnf100:inventory-rendered", () => {
        for (const tab of spaces.children) {
            if (tab.dataset.scope === "bag") continue;
            const count = inventoryView.rows.filter(row => inventoryGroup(row) === tab.dataset.scope).length;
            tab.dataset.count = inventoryView.loading || inventoryView.error ? "" : count;
        }
    });
    function sync() {
        document.body.classList.toggle("gm-overview", !panel.hidden);
    }
    nav.addEventListener("click", event => { if (event.target.closest("[data-tab]")) sync(); });
    sync();
})();
