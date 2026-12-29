// The navigation and editor own their own scrolling. Only reserve space for a
// target list where the selected character actually affects the page.
(() => {
    "use strict";
    const main = document.querySelector(".arad-main");
    const page = document.getElementById("tool-page");
    const {pages} = GmUI;
    const pref = (key, fallback = "") => {
        try { return localStorage.getItem("gm-layout-" + key) ?? fallback; } catch { return fallback; }
    };
    function remember(key, value) {
        try { localStorage.setItem("gm-layout-" + key, value); } catch { /* per-window only */ }
    }

    // 当前角色和标题放在同一行，不单独占一条。
    const context = document.querySelector(".operation-context");
    if (context) document.querySelector(".tool-header h1").after(context);

    // 桌面默认常驻。窄屏和全服页临时改用抽屉，保留用户手动收起和调整宽度的偏好。
    const pin = document.createElement("button");
    pin.type = "button";
    pin.id = "gm-target-pin";
    pin.className = "secondary";
    pin.textContent = "固定到侧栏";
    pin.setAttribute("aria-controls", "gm-targets");
    document.getElementById("arad-character-title").after(pin);
    let keepTargets = pref("targets") !== "closed";
    let wasPinned;
    // 右边缘可拖动，双击回到自适应宽度。窄窗口仍复用同一份角色列表。
    const gripX = document.createElement("div");
    gripX.id = "gm-role-width";
    gripX.tabIndex = 0;
    gripX.setAttribute("role", "separator");
    gripX.setAttribute("aria-orientation", "vertical");
    gripX.setAttribute("aria-label", "调整账号栏宽度");
    gripX.title = "拖动调整宽度，双击恢复默认";
    document.getElementById("gm-targets").append(gripX);
    let preferredWidth = Number(pref("roleWidth")) || 0;
    let mainWidth = main.clientWidth;
    const setWidth = () => {
        const max = Math.max(200, Math.min(420, mainWidth - (pages[page.value]?.wide ? 760 : 620)));
        const width = Math.min(max, Math.max(200, preferredWidth || 216));
        if (gripX.getAttribute("aria-valuenow") === String(width) &&
            gripX.getAttribute("aria-valuemax") === String(max)) return;
        main.style.setProperty("--gm-role-width", width + "px");
        gripX.setAttribute("aria-valuemin", 200);
        gripX.setAttribute("aria-valuemax", max);
        gripX.setAttribute("aria-valuenow", width);
    };
    function fit() {
        const allowed = !pages[page.value]?.scope && innerHeight >= 540 && innerWidth >= 1000;
        const pinned = allowed && keepTargets;
        if (pinned) setWidth();
        if (pin.hidden !== (!allowed || pinned)) pin.hidden = !allowed || pinned;
        if (pinned !== wasPinned) {
            document.documentElement.classList.toggle("gm-targets-on", pinned);
            window.GmTargets.sync(pinned);
            wasPinned = pinned;
        }
    }
    window.GmLayout = {
        connectResize,
        collapseTargets() {
            keepTargets = false;
            remember("targets", "closed");
            fit();
            document.getElementById("gm-target-expand").focus({preventScroll:true});
        }
    };
    pin.onclick = () => {
        keepTargets = true;
        remember("targets", "open");
        fit();
        document.getElementById("search").focus();
    };
    document.querySelectorAll(".tool-navigation [data-tab]").forEach(tab => tab.addEventListener("click", fit));
    // 标签切换时不在面板刚显隐后同步计算布局。收起菜单和窗口缩放都会改变真实可用宽度。
    new ResizeObserver(([entry]) => {
        const width = Math.round(entry.contentRect.width);
        if (mainWidth === width) return;
        mainWidth = width;
        if (wasPinned) setWidth();
    }).observe(main);
    window.addEventListener("resize", fit);
    fit();

    const log = document.createElement("section");
    log.setAttribute("aria-label", "操作日志");
    log.id = "gm-log";
    log.innerHTML = `
        <div class="gm-log-drag" role="separator" tabindex="0" aria-orientation="horizontal"
            aria-label="调整日志高度" title="拖动或用上下键调整日志高度"></div>
        <div class="gm-log-head">
            <strong>操作日志</strong>
            <button type="button" class="secondary" id="gm-log-copy">复制</button>
            <button type="button" class="secondary" id="gm-log-clear">清空</button>
            <button type="button" class="secondary" id="gm-log-hide">隐藏</button>
        </div>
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
        log.querySelector("#gm-log-copy").disabled = !last;
        log.querySelector("#gm-log-clear").disabled = !entries.some(entry => entry.state !== "pending");
        toggle.dataset.state = last?.state || "";
        toggle.title = last ? "最近一次：" + [time(last), last.target, last.title, labels[last.state], last.message].join(" · ") : "还没有操作记录";
        if (closed) {
            rows.replaceChildren();
            resize();
            return;
        }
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
    // 空日志不挤占表格；保留用户之前显式展开或关闭的偏好。
    let closed = pref("showLog") !== "1";
    let height = Number(pref("logHeight")) || Math.min(155, Math.round(innerHeight * .17));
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
    log.querySelector("#gm-log-copy").onclick = () => window.GmTargets.copy(
        window.GmOperationActivity.history().map(entry =>
            [time(entry), labels[entry.state], entry.target, entry.title, entry.message].join("\t")).join("\n"), "操作日志");
    log.querySelector("#gm-log-clear").onclick = () => window.GmOperationActivity.clear();
    toggle.onclick = log.querySelector("#gm-log-hide").onclick = () => {
        closed = !closed;
        remember("showLog", closed ? "0" : "1");
        render();
    };
    function connectResize(bind) {
        const readWidth = () => Number(gripX.getAttribute("aria-valuenow"));
        bind(gripX, {
            step:16, read:readWidth,
            apply(value) { preferredWidth = value; setWidth(); },
            save() { preferredWidth = readWidth(); remember("roleWidth", preferredWidth); },
            reset() { preferredWidth = 0; remember("roleWidth", ""); setWidth(); }
        });
        bind(grip, {
            step:-24, read:() => log.offsetHeight,
            apply(value) { height = Math.min(limit(), Math.max(76, value)); resize(); },
            save:() => remember("logHeight", height)
        });
    }
    window.addEventListener("resize", resize);
    document.addEventListener("dnf100:history-updated", render);
    render();
})();

// 点列表里的任意一行就高亮它，方便看清正在操作哪一件。邮件列表自己管理勾选。
document.addEventListener("click", event => {
    const row = event.target.closest?.("#content :is(.gm-list-table,.catalog-table,.qm-table) tbody tr");
    if (!row || row.querySelector("td[colspan]")) return;
    for (const old of row.closest("table").querySelectorAll(".gm-row-active")) old.classList.remove("gm-row-active");
    row.classList.add("gm-row-active");
}, true);
