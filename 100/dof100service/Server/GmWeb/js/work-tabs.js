// 页签只记录打开过的页面。角色、表单和业务操作仍由原页面管理。
(() => {
    "use strict";
    const nav = document.querySelector(".tool-navigation");
    const panels = new Set([...document.querySelectorAll("#content [data-panel]")].map(el => el.dataset.panel));
    const routes = new Map([...nav.querySelectorAll("button[data-tab]")]
        .filter(button => panels.has(button.dataset.tab) && !button.hasAttribute("data-live-only")).map(button => [button.dataset.tab, button]));
    const home = "overview", key = "gm-work-tabs.v1";
    const title = id => {
        const route = routes.get(id);
        return route.querySelector("span:not(.arad-glyph)")?.textContent.trim() || route.title || route.textContent.trim();
    };
    let saved;
    try { saved = JSON.parse(localStorage.getItem(key)); } catch {}
    const ids = Array.isArray(saved?.tabs) ? saved.tabs.map(gmPageKey).filter(id => routes.has(id)) : [];
    let tabs = [...new Set([home, ...ids])];
    const requested = location.hash.slice(1);
    const current = nav.querySelector("button[data-tab].active")?.dataset.tab || home;
    let active = routes.has(requested) ? requested : tabs.includes(gmPageKey(saved?.active)) ? gmPageKey(saved.active) : current;

    const bar = document.createElement("nav");
    bar.id = "gm-work-tabs";
    bar.setAttribute("aria-label", "已打开的页面");
    bar.innerHTML = `
        <button type="button" class="work-prev" aria-label="向左滚动页签" hidden></button>
        <div class="work-scroll"><div class="work-strip"></div></div>
        <button type="button" class="work-next" aria-label="向右滚动页签" hidden></button>
        <button type="button" id="gm-work-tabs-manage" aria-haspopup="menu" aria-controls="gm-work-tabs-menu"
                aria-expanded="false">页签管理</button>`;
    document.querySelector(".arad-main .tool-header").after(bar);
    const [prev, viewport, next, manage] = bar.children;
    const strip = viewport.firstElementChild;
    const menu = document.createElement("div");
    menu.id = "gm-work-tabs-menu";
    menu.tabIndex = -1;
    menu.setAttribute("role", "menu");
    menu.hidden = true;
    document.body.append(menu);
    const items = new Map();

    function edges() {
        prev.disabled = viewport.scrollLeft < 1;
        next.disabled = viewport.scrollLeft + viewport.clientWidth >= viewport.scrollWidth - 1;
    }
    function fit() {
        const overflow = strip.offsetWidth > viewport.clientWidth + prev.offsetWidth + next.offsetWidth;
        prev.hidden = next.hidden = !overflow;
        if (active !== home) items.get(active)?.scrollIntoView({block:"nearest", inline:"nearest"});
        edges();
    }
    viewport.onscroll = edges;
    prev.onclick = () => viewport.scrollLeft -= Math.max(100, viewport.clientWidth * .75);
    next.onclick = () => viewport.scrollLeft += Math.max(100, viewport.clientWidth * .75);
    viewport.addEventListener("wheel", event => {
        if (prev.hidden || event.ctrlKey || !event.deltaY || event.deltaX) return;
        event.preventDefault();
        viewport.scrollLeft += event.deltaY * (event.deltaMode ? 24 : 1);
    }, {passive:false});
    new ResizeObserver(fit).observe(bar);

    function makeItem(id) {
        const item = document.createElement("div");
        item.className = "work-tab";
        const button = document.createElement("button");
        button.type = "button";
        button.dataset.workTab = id;
        button.textContent = title(id);
        button.onclick = () => { if (active !== id) routes.get(id).click(); };
        item.append(button);
        if (id === home) {
            bar.prepend(item);
        } else {
            const close = document.createElement("button");
            close.type = "button";
            close.className = "work-close";
            close.title = "关闭" + title(id);
            close.setAttribute("aria-label", close.title);
            close.onclick = () => remove([id], id);
            item.append(close);
            item.onmousedown = event => { if (event.button === 1) event.preventDefault(); };
            item.onauxclick = event => { if (event.button === 1) remove([id], id); };
            strip.append(item);
        }
        item.oncontextmenu = event => {
            event.preventDefault();
            showMenu(id, button, event);
        };
        items.set(id, item);
        return item;
    }
    function render(id) {
        active = id;
        if (!tabs.includes(id)) tabs.push(id);
        for (const name of tabs) {
            const item = items.get(name) || makeItem(name);
            item.classList.toggle("active", name === active);
            if (name === active) item.firstChild.setAttribute("aria-current", "page");
            else item.firstChild.removeAttribute("aria-current");
        }
        try { localStorage.setItem(key, JSON.stringify({tabs, active})); } catch {}
        fit();
    }
    function remove(ids, anchor) {
        const index = tabs.indexOf(anchor);
        tabs = tabs.filter(id => id === home || !ids.includes(id));
        for (const [id, item] of items) {
            if (tabs.includes(id)) continue;
            item.remove();
            items.delete(id);
        }
        if (tabs.includes(active)) render(active);
        else routes.get(tabs.includes(anchor) ? anchor : tabs[index] || tabs.at(-1)).click();
        items.get(active)?.firstChild.focus({preventScroll:true});
    }
    function dismiss() {
        menu.hidden = true;
        manage.setAttribute("aria-expanded", "false");
    }
    function showMenu(id, trigger, event) {
        const index = tabs.indexOf(id);
        const options = [
            ["关闭当前", [id]], ["关闭左侧", tabs.slice(0, index)], ["关闭右侧", tabs.slice(index + 1)],
            ["关闭其他", tabs.filter(name => name !== id)], ["关闭全部", tabs]
        ];
        const heading = document.createElement("strong");
        heading.textContent = title(id);
        menu.replaceChildren(heading);
        menu.setAttribute("aria-label", "管理页签：" + title(id));
        for (const [label, names] of options) {
            const button = document.createElement("button");
            button.type = "button";
            button.setAttribute("role", "menuitem");
            button.textContent = label;
            button.disabled = !names.some(name => name !== home);
            button.onclick = () => { dismiss(); remove(names, id); };
            menu.append(button);
        }
        menu.hidden = false;
        if (trigger === manage) manage.setAttribute("aria-expanded", "true");
        const bounds = trigger.getBoundingClientRect();
        const x = event?.clientX || bounds.right - menu.offsetWidth;
        const y = event?.clientY || bounds.bottom + 4;
        menu.style.left = Math.max(4, Math.min(x, innerWidth - menu.offsetWidth - 4)) + "px";
        menu.style.top = Math.max(4, Math.min(y, innerHeight - menu.offsetHeight - 4)) + "px";
        const choices = [...menu.querySelectorAll("button:enabled")];
        menu.onkeydown = e => {
            if (e.key === "Escape") { dismiss(); trigger.focus(); }
            if (choices.length && (e.key === "ArrowDown" || e.key === "ArrowUp")) {
                e.preventDefault();
                const pos = choices.indexOf(document.activeElement);
                choices[(pos + choices.length + (e.key === "ArrowUp" ? -1 : 1)) % choices.length].focus();
            }
        };
        (choices[0] || menu).focus();
    }
    manage.onclick = () => menu.hidden ? showMenu(active, manage) : dismiss();
    document.addEventListener("pointerdown", event => {
        if (!menu.hidden && !menu.contains(event.target) && event.target !== manage) dismiss();
    });
    menu.onfocusout = event => {
        if (event.relatedTarget && event.relatedTarget !== manage && !menu.contains(event.relatedTarget)) dismiss();
    };
    window.addEventListener("resize", dismiss);
    nav.addEventListener("click", event => {
        const button = event.target.closest("button[data-tab]");
        if (!button || routes.get(button.dataset.tab) !== button) return;
        dismiss();
        render(button.dataset.tab);
    });
    // workspace 已处理有效 hash，不重播点击。只在无 hash 且恢复到另一页面时触发一次导航。
    if (active !== current) routes.get(active).click();
    else render(active);
})();
