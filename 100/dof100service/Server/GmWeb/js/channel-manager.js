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
    const {el, pager, status, bulkSwitch} = window.GmUI;
    const visibleBoxes = [];

    // 批量选择与开放状态独立。沿用完整频道草稿，由“保存修改”统一提交。
    const selection = bulkSwitch({
        host:rowsBody.parentElement, label:"频道", key:ch => ch.id, name:ch => ch.name,
        warning:() => "仅修改开放草稿，点击“保存修改”后生效。主入口始终开放。",
        apply:async (rows, enabled) => {
            if (busy) return false;
            for (const row of rows) {
                if (row.required) continue;
                if (enabled) checked.add(row.id);
                else checked.delete(row.id);
            }
            render();
            markDirty();
            return true;
        }
    });
    const pages = pager(panel, {label:"频道", size:12, onPage:render});
    let offset = 0;
    panel.querySelector(".cm-actions").classList.add("gm-tools");
    const help = el("details", "vs-details");
    help.append(el("summary", "", "开放规则"), panel.querySelector(".cm-head .hint"));
    panel.append(help);
    allBtn.textContent = "开放全部频道";
    townBtn.textContent = "仅留主入口";
    saveBtn.textContent = "保存修改";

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
        selection.lock(next);
        for (const box of visibleBoxes) {
            box.disabled = next || box.dataset.required === "1";
        }
    }
    function selectedIds() {
        return channels.filter(ch => ch.required || checked.has(ch.id)).map(ch => ch.id);
    }
    function markDirty() {
        dirty = channels.some(ch => !ch.required && ch.enabled !== checked.has(ch.id));
        saveBtn.disabled = busy || !dirty;
        setStatus("开放 " + selectedIds().length + " / " + channels.length + " 个频道" +
            (dirty ? " · 未保存" : ""), dirty ? "warn" : "ok");
    }
    function matches(ch) {
        const q = query.value.trim().toLowerCase();
        if (!q) return true;
        return String(ch.id) === q || String(ch.type) === q || ch.name.toLowerCase().includes(q);
    }
    function renderRow(ch) {
        const box = el("input");
        box.type = "checkbox";
        box.dataset.id = String(ch.id);
        if (ch.required) box.dataset.required = "1";
        box.checked = ch.required || checked.has(ch.id);
        box.disabled = busy || !!ch.required;
        box.setAttribute("aria-label", "开放频道 " + ch.id + " " + ch.name);
        box.title = ch.required ? "主入口频道，始终保持开放" : "";
        visibleBoxes.push(box);
        box.onchange = () => {
            if (ch.required) return;
            if (box.checked) checked.add(ch.id); else checked.delete(ch.id);
            box.closest(".vxe-body--row")?.classList.toggle("cm-off", !box.checked);
            markDirty();
        };
        return {dataset:{id:String(ch.id)},className:box.checked?"":"cm-off",cells:[
            {className:"cm-pick",content:ch.required?"—":selection.checkbox(ch)},box,ch.id,
            {className:"cm-name",content:ch.name},ch.type,ch.port ?? "—",
            ch.required?status("主入口 · 必开","success"):""
        ]};
    }

    function render(start = offset) {
        const visible = channels.filter(matches);
        offset = Math.min(start, Math.floor(Math.max(0, visible.length - 1) / pages.size) * pages.size);
        const shown = visible.slice(offset, offset + pages.size);
        selection.begin(visible.filter(ch => !ch.required), shown.filter(ch => !ch.required));
        visibleBoxes.length = 0;
        pages.update(visible.length, offset);
        GmUI.setRows(rowsBody,shown.map(renderRow),channels.length ? "没有匹配的频道。" : "暂无频道。");

    }
    function apply(reply) {
        selection.clear();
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
            markDirty();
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
    refreshBtn.onclick = async () => { if (!dirty || await GmUI.confirm("放弃未保存的频道修改并刷新？")) load(false); };
    allBtn.onclick = () => {
        if (busy || !channels.length) return;
        selection.clear();
        checked = new Set(channels.map(ch => ch.id));
        render();
        markDirty();
    };
    townBtn.onclick = () => {
        if (busy || !channels.length) return;
        selection.clear();
        checked = new Set();
        render();
        markDirty();
    };
    query.oninput = () => { selection.clear(); render(0); };
    document.querySelector('[data-tab="channel-manager"]')?.addEventListener("click", () => { if (!loaded) load(false); });
    if (location.hash === "#channel-manager") load(true);
})();
