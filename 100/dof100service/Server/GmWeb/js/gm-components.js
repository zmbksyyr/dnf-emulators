// 业务控制器和 Vben 工作区共用控件。保留原节点和事件，避免复制表单或提交两次。
window.GmUI = (() => {
    "use strict";
    function el(tag, className = "", text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text != null) node.textContent = text;
        return node;
    }
    // 早期的业务脚本使用 (tag, text, className) 参数顺序。
    const textEl = (tag, text, className) => el(tag, className, text);
    function button(text, onclick, cls = "secondary") {
        const node = el("button", cls, text);
        node.type = "button";
        node.onclick = onclick;
        return node;
    }
    let activeMenu;
    function closeMenu(menu) {
        if (activeMenu && (!menu || activeMenu.menu===menu)) activeMenu.close();
    }
    function openMenu(event, menu, {columns=1, host}={}) {
        closeMenu();
        const trigger = event.currentTarget, bounds = event.target.getBoundingClientRect();
        const point = new DOMRect(event.clientX || bounds.left,event.clientY || bounds.bottom,0,0);
        const target = el("div","gm-menu-host");
        const parent = host || event.target.closest("[data-gm-modal]") || document.body;
        parent.append(target);
        menu.setAttribute("role","menu");
        function close(restore) {
            if (activeMenu?.close!==close) return;
            activeMenu = null;
            widget(null,target);
            target.remove();
            if (restore) trigger?.focus?.({preventScroll:true});
        }
        activeMenu = {menu,close,target};
        widget("menu",target,{menu,columns,close,anchor:{getBoundingClientRect:()=>point}});
    }
    async function copyText(value) {
        const text = String(value);
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            // 本地 HTTP 和模态框下，复制节点须在可交互的文档区域内。
            const input = el("textarea","",text), active = document.activeElement;
            input.style.cssText = "position:fixed;top:0;left:0;opacity:0";
            (activeModal() || document.body).append(input);
            try {
                input.select();
                return document.execCommand("copy");
            } catch {
                return false;
            } finally {
                input.remove();
                active?.focus?.({preventScroll:true});
            }
        }
    }
    function status(text, tone = "muted") {
        const chip = el("span", "gm-status "+(window.GmUI.badgeClass || ""), text);
        chip.dataset.tone = tone;
        return chip;
    }
    // 声明式页面和动态页面使用同一挂载点。切换页签/重排时保留实例，真正移除才释放 VXE。
    const grids = new WeakMap(), mountedGrids = new WeakSet();
    customElements.define("gm-grid", class extends HTMLElement {
        disconnectedCallback() {
            queueMicrotask(() => {
                if (!this.isConnected && mountedGrids.delete(this)) widget(null,this);
            });
        }
        connectedCallback() {
            if (grids.has(this) && !mountedGrids.has(this)) renderGrid(this);
        }
    });
    function renderGrid(host) {
        mountedGrids.add(host);
        widget("grid",host,grids.get(host));
    }
    function grid(headings, cls = "") {
        const host = el("gm-grid", ("gm-grid gm-data-table " + cls).trim());
        setHeaders(host,headings);
        return host;
    }
    const gridHeaders = host => host.dataset.headings.split("|");
    const gridRows = host => grids.get(host)?.records || [];
    function setHeaders(host, headings) {
        const titles = headings.join("|");
        if (host.dataset.headings === titles) return;
        host.dataset.headings = titles;
        const state = grids.get(host);
        if (state) queueMicrotask(()=>{
            if (state === grids.get(host)) setRows(host,state.records,state.empty);
        });
    }
    function setRows(host, records, empty = "暂无数据") {
        const offset = host.closest('[style*="--gm-row-offset"]')?.style.getPropertyValue("--gm-row-offset");
        const previous = grids.get(host);
        const headings = previous?.headings.join("|") === host.dataset.headings ? previous.headings : gridHeaders(host);
        const props = {host, headings, records, empty, offset:Number(offset)||0};
        grids.set(host,props);
        host.dataset.count = records.length;
        if (host.isConnected) renderGrid(host);
    }
    function split(host, left, right) {
        const container = el("div", "gm-split");
        container.append(left, right);
        host.append(container);
        return container;
    }
    function directoryItem({prefix, number, name, caption, count, title, active, select}) {
        const row = button("", select, "gm-directory-item "+prefix+"-entry");
        const label = el("span",prefix+"-entry-name");
        label.append(el("strong","",name));
        if (caption) label.append(el("small","",caption));
        const badge = el("span","gm-entry-count",count);
        row.append(el("span","gm-entry-index "+prefix+"-no",number),label,badge);
        row.title = title || name;
        row.setAttribute("aria-pressed",String(!!active));
        return row;
    }
    // 普通脚本先构建业务区，defer 加载的 Vben 入口接管控件。启动前同一挂载点只保留最新状态。
    const pending = new Map();
    let mount;
    function widget(type, host, props) {
        if (mount) mount(type, host, props);
        else if (type == null) pending.delete(host);
        else pending.set(host, {type, props});
    }
    function connectWidgets(render) {
        mount = render;
        for (const [host, {type, props}] of pending) render(type, host, props);
        pending.clear();
    }
    // 旧脚本在 Vben 之前绑定事件。按首次输入创建 VueUse 防抖，未挂载的独立窗口直接执行。
    function debounce(work, wait = 250) {
        let run;
        const invoke = (...args) => {
            if (!window.GmUI.useDebounceFn) return work(...args);
            run ??= window.GmUI.useDebounceFn(work,wait);
            return run(...args);
        };
        invoke.cancel = () => run?.cancel();
        invoke.flush = () => run?.flush();
        return invoke;
    }
    // 异步确认只属于发起它的页面、角色和窗口。再次点击不能排队，更不能复用第一次同意。
    let asking = false;
    function ask(message, {title="确认操作", submit="确认", initial, valid} = {}) {
        const cancelled = initial === undefined ? false : null;
        if (asking) return Promise.resolve(cancelled);
        const trigger = document.activeElement;
        const parent = activeModal();
        const page = () => document.getElementById("tool-page")?.value;
        const owner = () => {
            const role = window.DNF100GMContext?.getCharacter?.() ?? window.selected;
            return role && JSON.stringify([role.accountId, role.accountName, role.uid, role.id, role.cid,
                role.name, role.online, role.revision, role.accountRevision]);
        };
        const role = owner(), origin = page();
        const portal = el("div","gm-confirm-host vb-ui");
        document.body.append(portal);
        asking = true;
        return new Promise(resolve => {
            let done = false;
            const events = new AbortController();
            const changed = () => owner() !== role || page() !== origin || activeModal() !== parent;
            function finish(accepted, value) {
                if (done) return;
                done = true;
                events.abort();
                const ok = accepted && !changed() && portal.isConnected && (!valid || valid());
                widget(null,portal);
                portal.remove();
                asking = false;
                if (trigger?.isConnected && trigger !== document.body) trigger.focus({preventScroll:true});
                resolve(ok ? (initial === undefined ? true : value) : cancelled);
            }
            const cancel = () => finish(false);
            const check = () => { if (changed()) cancel(); };
            const options = {signal:events.signal};
            for (const name of ["dnf100:character-selected","dnf100:characters-updated"])
                document.addEventListener(name,check,options);
            parent?.addEventListener("close",cancel,options);
            window.addEventListener("pagehide",cancel,options);
            window.addEventListener("hashchange",check,options);
            window.addEventListener("keydown",event => {
                if (event.key !== "Escape" || event.isComposing) return;
                event.preventDefault();
                event.stopImmediatePropagation();
                cancel();
            },{...options,capture:true});
            widget("confirm",portal,{portal,title,message,initial,submit,finish});
        });
    }
    const askName = (message, initial="") => ask(message, {title:"另存为", submit:"保存", initial});
    function bulkSwitch({host, label, key, name, apply, warning, onLabel="批量开启", offLabel="批量关闭"}) {
        const bar = el("div","gm-bulk-switch vb-ui");
        host.prepend(bar);
        let rows = new Map(), page = [], locked = false, submitting = false;
        const chosen = new Set(), boxes = new Map();
        const blocked = () => locked || submitting;
        function sync() {
            for (const [id, input] of boxes) {
                input.checked = chosen.has(id);
                input.disabled = blocked() || !rows.has(id);
            }
            widget("bulk",bar,{
                label, onLabel, offLabel, action, disabled:blocked(), total:rows.size,
                count:chosen.size, pageSize:page.length, pageCount:page.filter(id=>chosen.has(id)).length
            });
        }
        function begin(results, visible = results) {
            boxes.clear();
            rows = new Map(results.map(row=>[key(row), row]));
            page = visible.map(key).filter(id=>rows.has(id));
            for (const id of chosen) if (!rows.has(id)) chosen.delete(id);
            sync();
        }
        function checkbox(row) {
            const id = key(row), input = el("input","gm-bulk-check");
            input.type = "checkbox";
            input.setAttribute("aria-label","选择"+name(row));
            input.checked = chosen.has(id);
            input.disabled = blocked() || !rows.has(id);
            input.onclick = event => event.stopPropagation();
            input.onchange = () => {
                if (!blocked() && rows.has(id)) input.checked ? chosen.add(id) : chosen.delete(id);
                sync();
            };
            boxes.set(id,input);
            return input;
        }
        async function action(type) {
            if (blocked()) return;
            if (type === "page") {
                const full = page.every(id=>chosen.has(id));
                for (const id of page) full ? chosen.delete(id) : chosen.add(id);
            } else if (type === "clear") chosen.clear();
            else if (type === "all" || type === "invert") {
                for (const id of rows.keys()) type === "invert" && chosen.has(id) ? chosen.delete(id) : chosen.add(id);
            } else if ((type === "on" || type === "off") && chosen.size) {
                const enabled = type === "on", selected = [...rows.values()].filter(row=>chosen.has(key(row)));
                const note = warning?.(selected,enabled);
                submitting = true;
                sync();
                try {
                    const command = enabled ? onLabel : offLabel;
                    if (!await ask("确认对选中的 " + selected.length + " 项" + label + "执行“" + command + "”？" + (note ? "\n" + note : ""),
                        {title:command, valid:() => !locked && selected.every(row => chosen.has(key(row)) && rows.get(key(row)) === row)})) return;
                    if (await apply(selected,enabled) !== false) chosen.clear();
                } finally {
                    submitting = false;
                    sync();
                }
                return;
            }
            sync();
        }
        return {begin, checkbox, clear() { chosen.clear(); sync(); }, lock(value) { if (locked !== !!value) { locked=!!value; sync(); } }};
    }
    function pager(host, {label, size = 10, onPage, compact = false, edges = false, adjacent = false,
                          prefix, prevSuffix = "prev", showCount = true, always = false}) {
        const bar = el("nav", "gm-ui-pager vb-ui");
        bar.setAttribute("aria-label", label + "分页");
        if (compact) bar.classList.add("gm-paged-foot");
        host.append(bar);
        function update(total, start = 0, capacity = size, cleared = false) {
            const limit = size = Math.max(1, capacity);
            const page = Math.floor(start / size) + 1;
            bar.hidden = !always && !compact && total <= size;
            host.style.setProperty("--gm-row-offset", start);
            // 只有一页时不创建翻页控件，筛选缩回单页后释放旧的 Vue 实例。
            if (bar.hidden) return widget(null,bar);
            widget("pager", bar, {
                label, total, size, page, compact, edges, adjacent, cleared, showCount, prefix, prevSuffix,
                change(next) {
                    if (!cleared && page !== next) onPage((next - 1) * limit);
                }
            });
        }
        bar.hidden = true;
        return {update, clear:() => update(0, 0, size, true), get size() { return size; }, bar};
    }
    // Vben 接管可见性、焦点圈、滚动锁与 Escape。业务表单始终只有一份，关闭时放回原位。
    const layers = new Map();
    const topLayer = () => [...layers.keys()].at(-1);
    const activeModal = () => [...layers.keys()].findLast(panel => !layers.get(panel).modeless);
    function modal(className = "") {
        const panel = el("section",className);
        panel.dataset.gmModal = "";
        panel.open = false;
        return panel;
    }
    function openModal(panel, {modeless = false} = {}) {
        if (layers.has(panel)) return;
        if (!panel.isConnected) document.body.append(panel);
        const host = el("div","gm-modal-host"), placeholder = document.createComment("gm-modal");
        const parent = activeModal();
        const layer = modeless ? 120 : (layers.get(parent)?.layer || 3000) + 2;
        function submit(event) {
            if (event.defaultPrevented || !event.target.matches("form[data-modal-close]")) return;
            event.preventDefault();
            if (activeModal() === panel) closeModal(panel,event.submitter?.value);
        }
        layers.set(panel,{host, placeholder, layer, submit, modeless, trigger:document.activeElement});
        panel.before(placeholder);
        document.body.append(host);
        panel.returnValue = "";
        panel.open = true;
        panel.setAttribute("open","");
        panel.addEventListener("submit",submit);
        const heading = document.getElementById(panel.getAttribute("aria-labelledby")) || panel.querySelector("h2,h3");
        widget("modal",host,{
            panel, layer, modeless, sheet:panel.classList.contains("gm-ui-drawer"),
            title:panel.getAttribute("aria-label") || heading?.textContent || "操作窗口",
            cancel:() => cancelModal(panel),
            detached:() => closeModal(panel)
        });
        panel.dispatchEvent(new Event("gm:modal-open"));
    }
    function closeModal(panel, value = "") {
        const state = layers.get(panel);
        if (!state) return;
        if (activeMenu && panel.contains(activeMenu.target)) closeMenu();
        const {trigger, host, placeholder, submit} = state;
        const restore = topLayer() === panel && (!state.modeless || panel.contains(document.activeElement));
        layers.delete(panel);
        panel.open = false;
        panel.removeAttribute("open");
        panel.removeEventListener("submit",submit);
        panel.returnValue = value;
        if (panel.isConnected) placeholder.replaceWith(panel);
        else placeholder.remove();
        widget(null,host);
        host.remove();
        if (restore && trigger?.isConnected) trigger.focus({preventScroll:true});
        panel.dispatchEvent(new Event("close"));
    }
    function cancelModal(panel) {
        if (topLayer() === panel && panel.dispatchEvent(new Event("cancel",{cancelable:true}))) closeModal(panel);
    }
    function drawer(title, {onClose, beforeClose} = {}) {
        const dialog = modal("gm-ui-drawer"), heading = el("h2", "", title);
        const header = el("header"), body = el("div", "gm-drawer-body"), footer = el("footer");
        const close = async () => {
            const state = layers.get(dialog);
            if (state && (!beforeClose || await beforeClose() !== false) && layers.get(dialog) === state) closeModal(dialog);
        };
        dialog.addEventListener("cancel", event => { event.preventDefault(); close(); });
        const cancel = button("×",close);
        cancel.setAttribute("aria-label","关闭");
        header.append(heading, cancel);
        dialog.append(header, body, footer);
        document.body.append(dialog);
        if (onClose) dialog.addEventListener("close", onClose);
        function open(text = title) {
            heading.textContent = text;
            dialog.setAttribute("aria-label", text);
            body.scrollTop = 0;
            openModal(dialog);
        }
        return {dialog, body, footer, open, close};
    }
    // 只复用正在进行的读操作。写入、角色版本、未决请求仍由业务模块管理。
    function singleFlight(read) {
        const requests = new Map();
        return (key, ...rest) => {
            if (requests.has(key)) return requests.get(key);
            const promise = read(key, ...rest).finally(() => requests.delete(key));
            requests.set(key, promise);
            return promise;
        };
    }
    // 页面范围也决定无角色时的可访问性、侧栏和需要启用的工作区控件。
    const pages = Object.freeze({
        overview: {view:"overview"},
        quests: {view:"list"}, mercenary: {view:"character"}, wedding:{view:"character"},
        "save-values":{view:"settings", wide:true},
        stackables:{view:"list"}, mail:{view:"list"}, cargo:{view:"character",wide:true},
        "equip-options":{view:"character",wide:true}, wardrobe:{view:"character",wide:true}, market:{view:"list"},
        "dungeon-rules":{view:"list",scope:"副本档案"},
        weiyang:{view:"character",wide:true}, "raid-progress":{view:"character"}, premiums:{view:"character"},
        "drop-rates":{view:"settings",scope:"全服配置"}, clears:{view:"settings",scope:"全服查询"},
        "pickup-announce":{view:"settings",scope:"全服配置"},
        "account-manager":{view:"list",scope:"账号管理"}, "item-query":{view:"list",scope:"全服查询"},
        gifts:{view:"settings",scope:"全服活动"}, "event-center":{view:"settings",scope:"全服活动"},
        "guild-hall":{view:"settings",scope:"公会管理"}, "channel-manager":{view:"settings",scope:"全服配置"},
        assist:{view:"settings",scope:"全服配置"}, "self-loop":{view:"settings",scope:"全服配置"},
        "hot-update":{view:"settings",scope:"服务端"}, "auction-bot":{view:"settings",scope:"全服配置"}
    });
    return {el, textEl, button, grid, gridHeaders, gridRows, setHeaders, setRows, openMenu, closeMenu, copyText, widget, connectWidgets, debounce, confirm:ask, prompt:askName, bulkSwitch, pager, split, directoryItem, drawer, status, singleFlight, modal, openModal, closeModal, cancelModal, activeModal, pages};
})();
