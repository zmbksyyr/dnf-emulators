// 保留原站点的页签和收藏，不把角色、草稿或请求带入存储。
(() => {
    "use strict";
    const nav = document.querySelector(".tool-navigation");
    const routes = new Map([...nav.querySelectorAll("button[data-tab]")].filter(b => !b.hasAttribute("data-live-only"))
        .map(b => [b.dataset.tab,b]));
    const read = (key, fallback) => {
        try { return JSON.parse(localStorage.getItem(key)) ?? fallback; } catch { return fallback; }
    };
    const save = (key,value) => { try { localStorage.setItem(key, JSON.stringify(value)); } catch {} };
    const saved = read("gm-work-tabs.v1", {});
    const valid = ids => Array.isArray(ids) ? [...new Set(ids.map(gmPageKey).filter(id=>routes.has(id)))] : [];
    const tabs = valid(["overview", ...valid(saved.tabs)]);
    const active = [gmPageKey(location.hash.slice(1)), gmPageKey(saved.active),"overview"]
        .find(key=>routes.has(key));
    const pinned = valid(read("gm-workbench-favorites",["overview","stackables"]))
        .filter(id=> !GmNavigation.contextual.includes(id));
    function syncPins(ids) {
        for (const [id,button] of routes) button.toggleAttribute("data-gm-pinned",ids.includes(id));
        save("gm-workbench-favorites",ids);
    }
    Object.assign(GmNavigation,{nav,routes,tabs,active,pinned,save,read,syncPins});
})();
