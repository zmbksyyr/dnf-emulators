// The navigation and editor own their own scrolling. Only reserve space for a
// target list where the selected character actually affects the page.
(() => {
    "use strict";
    const main = document.querySelector(".arad-main");
    const page = document.getElementById("tool-page");
    const globalPages = new Set(["event-center", "drop-rates", "dungeon-rules", "guild-hall", "gifts", "clears", "assist", "self-loop"]);
    const wideEditors = new Set(["wardrobe", "equip-options", "cargo", "weiyang", "save-values"]);
    const pref = (key, fallback = "") => {
        try { return localStorage.getItem("gm-layout-" + key) ?? fallback; } catch { return fallback; }
    };
    function remember(key, value) {
        try { localStorage.setItem("gm-layout-" + key, value); } catch { /* per-window only */ }
    }

    // 当前角色和标题放在同一行，不单独占一条。
    const context = document.querySelector(".operation-context");
    if (context) document.querySelector(".tool-header h1").after(context);

    // 默认不占工作区宽度。只在用户明确固定、且当前页面够宽时移动同一份名单。
    const pin = document.createElement("button");
    pin.type = "button";
    pin.id = "gm-target-pin";
    pin.className = "secondary";
    pin.textContent = "固定到侧栏";
    pin.setAttribute("aria-controls", "gm-targets");
    document.getElementById("arad-character-title").after(pin);
    let keepTargets = pref("targets") === "open";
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
    const setWidth = () => {
        const max = Math.max(224, Math.min(420, main.clientWidth - (wideEditors.has(page.value) ? 850 : 664)));
        const autoWidth = Math.min(390, Math.round(innerWidth * (innerWidth >= 1720 ? .21 : .18)));
        const width = Math.min(max, Math.max(224, preferredWidth || autoWidth));
        main.style.setProperty("--gm-role-width", width + "px");
        gripX.setAttribute("aria-valuemin", 224);
        gripX.setAttribute("aria-valuemax", max);
        gripX.setAttribute("aria-valuenow", width);
    };
    gripX.onpointerdown = event => { if (event.button === 0) gripX.setPointerCapture(event.pointerId); };
    gripX.onpointermove = event => {
        if (!gripX.hasPointerCapture(event.pointerId)) return;
        preferredWidth = event.clientX - main.getBoundingClientRect().left;
        setWidth();
    };
    function saveWidth() {
        preferredWidth = Number(gripX.getAttribute("aria-valuenow"));
        remember("roleWidth", preferredWidth);
    }
    gripX.onlostpointercapture = saveWidth;
    gripX.ondblclick = () => { preferredWidth = 0; remember("roleWidth", ""); setWidth(); };
    gripX.onkeydown = event => {
        if (event.key !== "ArrowRight" && event.key !== "ArrowLeft") return;
        event.preventDefault();
        preferredWidth = Number(gripX.getAttribute("aria-valuenow")) + (event.key === "ArrowRight" ? 16 : -16);
        setWidth();
        saveWidth();
    };
    function fit() {
        const allowed = !globalPages.has(page.value) && innerHeight >= 540 &&
            innerWidth >= (wideEditors.has(page.value) ? 1280 : page.value === "overview" ? 1250 : 1000);
        const pinned = allowed && keepTargets;
        if (pinned) setWidth();
        pin.hidden = !allowed || pinned;
        if (pinned !== wasPinned) {
            document.documentElement.classList.toggle("gm-targets-on", pinned);
            window.GmTargets.sync(pinned);
            wasPinned = pinned;
        }
    }
    window.GmLayout = {
        collapseTargets() {
            keepTargets = false;
            remember("targets", "closed");
            fit();
            document.querySelector(".arad-character-open").focus({preventScroll:true});
        }
    };
    pin.onclick = () => {
        keepTargets = true;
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

// 点列表里的任意一行就高亮它，方便看清正在操作哪一件。邮件列表自己管理勾选。
document.addEventListener("click", event => {
    const row = event.target.closest?.("#content :is(.gm-list-table,.catalog-table,.qm-table) tbody tr");
    if (!row || row.querySelector("td[colspan]")) return;
    for (const old of row.closest("table").querySelectorAll(".gm-row-active")) old.classList.remove("gm-row-active");
    row.classList.add("gm-row-active");
}, true);
