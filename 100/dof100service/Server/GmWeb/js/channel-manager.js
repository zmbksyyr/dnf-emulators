(() => {
    "use strict";
    // GM 全服管理 · 频道管理：勾选开放的频道并保存，服务端立即按此过滤频道目录与准入。
    const panel = document.querySelector('[data-panel="channel-manager"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const rowsBody = byId("cm-rows"), statusEl = byId("cm-status"), query = byId("cm-query");
    const saveBtn = byId("cm-save"), refreshBtn = byId("cm-refresh"), allBtn = byId("cm-all"), townBtn = byId("cm-only-town");
    let channels = [], checked = new Set(), dirty = false, busy = false, loaded = false;

    function setStatus(text, kind) {
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    function setBusy(next) {
        busy = next;
        refreshBtn.disabled = next;
        allBtn.disabled = next;
        townBtn.disabled = next;
        query.disabled = next;
        saveBtn.disabled = next || !dirty;
        for (const box of rowsBody.querySelectorAll('input[type="checkbox"]')) {
            box.disabled = next || box.dataset.required === "1";
        }
    }
    function selectedIds() {
        return channels.filter(ch => ch.required || checked.has(ch.id)).map(ch => ch.id);
    }
    function markDirty() {
        dirty = true;
        saveBtn.disabled = busy;
        setStatus("已勾选 " + selectedIds().length + " 个频道（共 " + channels.length + " 个），点击“保存”后生效。", "warn");
    }
    function matches(ch) {
        const q = query.value.trim().toLowerCase();
        if (!q) return true;
        return String(ch.id) === q || String(ch.type) === q || ch.name.toLowerCase().includes(q);
    }
    function checkboxCell(ch) {
        const td = document.createElement("td"), box = document.createElement("input");
        box.type = "checkbox";
        box.dataset.id = String(ch.id);
        if (ch.required) box.dataset.required = "1";
        box.checked = ch.required || checked.has(ch.id);
        box.disabled = busy || !!ch.required;
        box.setAttribute("aria-label", "开放频道 " + ch.id + " " + ch.name);
        box.title = ch.required ? "主入口频道，始终保持开放" : "";
        td.append(box);
        return {td, box};
    }
    function renderRow(ch) {
        const tr = document.createElement("tr");
        tr.dataset.id = String(ch.id);
        const {td, box} = checkboxCell(ch);
        tr.classList.toggle("cm-off", !box.checked);
        box.onchange = () => {
            if (ch.required) return;
            if (box.checked) checked.add(ch.id); else checked.delete(ch.id);
            tr.classList.toggle("cm-off", !box.checked);
            markDirty();
        };
        function cell(text, cls) {
            const td = document.createElement("td");
            if (cls) td.className = cls;
            td.textContent = text;
            return td;
        }
        tr.append(td, cell(String(ch.id)), cell(ch.name, "cm-name"), cell(String(ch.type)),
            cell(ch.port == null ? "—" : String(ch.port)), cell(ch.required ? "主入口（必开）" : ""));
        return tr;
    }
    function render() {
        const visible = channels.filter(matches);
        rowsBody.replaceChildren(...visible.map(renderRow));
        if (!visible.length) {
            const tr = document.createElement("tr"), td = document.createElement("td");
            td.colSpan = 6;
            td.className = "cm-empty";
            td.textContent = channels.length ? "没有匹配的频道。" : "暂无频道。";
            tr.append(td);
            rowsBody.append(tr);
        }
    }
    function apply(reply) {
        channels = (reply?.channels || []).map(ch => ({
            id: Number(ch.id), name: String(ch.name || ""), type: Number(ch.type),
            port: ch.port == null ? null : Number(ch.port), enabled: ch.enabled === true, required: ch.required === true
        })).sort((a, b) => a.id - b.id);
        checked = new Set(channels.filter(ch => ch.enabled).map(ch => ch.id));
        dirty = false;
        loaded = true;
        render();
        setBusy(false);
    }
    async function load(quiet) {
        if (busy) return;
        setBusy(true);
        if (!quiet) setStatus("正在读取频道状态…");
        try {
            const reply = await context.api("/api/channels");
            apply(reply);
            setStatus("已读取：当前开放 " + reply.enabled + " 个频道（共 " + reply.total + " 个）。", "ok");
        } catch (error) {
            setBusy(false);
            setStatus((error && error.message) || "读取频道状态失败。", "error");
        }
    }
    async function save() {
        if (busy || !dirty) return;
        setBusy(true);
        setStatus("正在保存…");
        try {
            const reply = await context.api("/api/channels", {enabled: selectedIds()});
            apply(reply);
            setStatus((reply && reply.message) || "已保存。", "ok");
        } catch (error) {
            setBusy(false);
            setStatus((error && error.message) || "保存失败。", "error");
        }
    }
    saveBtn.onclick = save;
    refreshBtn.onclick = () => load(false);
    allBtn.onclick = () => {
        if (busy || !channels.length) return;
        checked = new Set(channels.map(ch => ch.id));
        render();
        markDirty();
    };
    townBtn.onclick = () => {
        if (busy || !channels.length) return;
        checked = new Set();
        render();
        markDirty();
    };
    query.oninput = render;
    document.querySelector('[data-tab="channel-manager"]')?.addEventListener("click", () => load(false));
    if (location.hash === "#channel-manager") load(true);
})();
