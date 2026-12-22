// The navigation and editor own their own scrolling. Only reserve space for a
// target list where the selected character actually affects the page.
(() => {
    "use strict";
    const main = document.querySelector(".arad-main");
    const page = document.getElementById("tool-page");
    const globalPages = new Set(["event-center", "drop-rates", "dungeon-rules", "guild-hall", "gifts", "clears"]);
    const wideEditors = new Set(["wardrobe", "inventory", "equip-options", "cargo", "weiyang", "save-values"]);
    const pref = (key, fallback = "") => {
        try { return localStorage.getItem("gm-layout-" + key) ?? fallback; } catch { return fallback; }
    };
    function remember(key, value) {
        try { localStorage.setItem("gm-layout-" + key, value); } catch { /* per-window only */ }
    }

    // 当前角色和标题放在同一行，不单独占一条。
    const context = document.querySelector(".operation-context");
    if (context) document.querySelector(".tool-header h1").after(context);

    const expand = document.createElement("button");
    expand.type = "button";
    expand.className = "secondary";
    expand.textContent = "展开账号栏";
    expand.setAttribute("aria-controls", "gm-targets");
    document.querySelector(".arad-character-open").after(expand);
    let collapsed = pref("targets") === "closed";
    let wasPinned;
    function fit() {
        const allowed = !globalPages.has(page.value) && innerHeight >= 540 &&
            innerWidth >= (wideEditors.has(page.value) ? 1430 : 1210);
        const pinned = allowed && !collapsed;
        expand.hidden = !allowed || pinned;
        if (pinned !== wasPinned) {
            document.documentElement.classList.toggle("gm-targets-on", pinned);
            window.GmTargets.sync(pinned);
            wasPinned = pinned;
        }
    }
    window.GmLayout = {
        collapseTargets() {
            collapsed = true;
            remember("targets", "closed");
            fit();
            expand.focus();
        }
    };
    expand.onclick = () => {
        collapsed = false;
        remember("targets", "open");
        fit();
        document.getElementById("search").focus();
    };
    document.querySelectorAll(".tool-navigation [data-tab]").forEach(tab => tab.addEventListener("click", fit));
    window.addEventListener("resize", fit);
    fit();

    const log = document.createElement("section");
    log.setAttribute("aria-label", "操作日志");
    log.id = "gm-log";
    log.innerHTML = `
        <div class="gm-log-drag" role="separator" tabindex="0" aria-orientation="horizontal"
            aria-label="调整日志高度" title="拖动或用上下键调整日志高度"></div>
        <div class="gm-log-head"><strong>操作日志</strong><button type="button" class="secondary">收起</button></div>
        <ol id="gm-log-rows" role="log" aria-live="polite"></ol>`;
    const toggle = document.createElement("button");
    toggle.type = "button";
    toggle.id = "gm-log-toggle";
    toggle.className = "secondary";
    toggle.textContent = "操作日志";
    toggle.setAttribute("aria-controls", "gm-log");
    document.querySelector(".header-actions").append(toggle);
    main.append(log);
    const grip = log.querySelector(".gm-log-drag");
    const rows = log.querySelector("ol");
    const labels = {pending:"处理中", success:"已完成", queued:"已排队", error:"未完成", unknown:"未确认"};
    const time = entry => entry.time.toLocaleTimeString("zh-CN", {hour12:false});
    function render() {
        const entries = window.GmOperationActivity.history();
        const last = entries[0];
        toggle.dataset.state = last?.state || "";
        toggle.title = last ? "最近一次：" + [time(last), last.target, last.title, labels[last.state], last.message].join(" · ") : "还没有操作记录";
        const list = document.createDocumentFragment();
        for (const entry of entries) {
            const row = document.createElement("li");
            row.dataset.state = entry.state;
            for (const value of [time(entry), labels[entry.state], entry.target, entry.title, entry.message]) {
                const span = document.createElement("span");
                span.textContent = value;
                span.title = value;
                row.append(span);
            }
            list.append(row);
        }
        if (!entries.length) list.append(Object.assign(document.createElement("li"), {className: "gm-log-empty", textContent: "还没有操作记录"}));
        rows.replaceChildren(list);
        resize();
    }
    // 默认完全收起，点顶栏“操作日志”在页面底部展开。
    let closed = pref("showLog") !== "1";
    let height = Number(pref("logHeight")) || 190;
    const limit = () => Math.max(76, Math.floor(innerHeight * 0.45));
    function resize() {
        const size = Math.max(76, Math.min(height, limit()));
        log.style.setProperty("--log-height", size + "px");
        grip.setAttribute("aria-valuemin", 76);
        grip.setAttribute("aria-valuemax", limit());
        grip.setAttribute("aria-valuenow", size);
        log.hidden = closed;
        toggle.setAttribute("aria-expanded", String(!closed));
    }
    toggle.onclick = log.querySelector("button").onclick = () => {
        closed = !closed;
        remember("showLog", closed ? "0" : "1");
        resize();
    };
    let start;
    grip.onpointerdown = event => {
        if (event.button !== 0) return;
        start = log.offsetHeight + event.clientY;
        grip.setPointerCapture(event.pointerId);
    };
    grip.onpointermove = event => {
        if (!grip.hasPointerCapture(event.pointerId)) return;
        height = Math.min(limit(), Math.max(76, start - event.clientY));
        resize();
    };
    grip.onlostpointercapture = () => remember("logHeight", height);
    grip.onkeydown = event => {
        if (!["ArrowUp","ArrowDown"].includes(event.key)) return;
        event.preventDefault();
        height = Math.min(limit(), Math.max(76, log.offsetHeight + (event.key === "ArrowUp" ? 24 : -24)));
        remember("logHeight", height);
        resize();
    };
    window.addEventListener("resize", resize);
    document.addEventListener("dnf100:history-updated", render);
    render();
})();
