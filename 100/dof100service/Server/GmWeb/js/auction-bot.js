(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="auction-bot"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const statusEl = byId("ab-status");
    const summaryEl = byId("ab-summary");
    const itemsBody = byId("ab-items");
    const logsEl = byId("ab-logs");
    const searchInput = byId("ab-item-search");
    const searchBtn = byId("ab-item-search-btn");
    const resultsEl = byId("ab-item-results");
    const pickedEl = byId("ab-item-picked");
    let state = null;
    let draft = [];
    let busy = false;
    let loaded = false;
    let picked = null;
    let searchSeq = 0;
    const delayedSearch = GmUI.debounce(searchItems);

    const {el:node, button, pager, drawer, status} = window.GmUI;
    let configDirty = false, itemsDirty = false, at = 0, editing = null;
    const config = byId("ab-enabled").closest(".ab-card");
    const stock = itemsBody.closest(".ab-card");
    const editor = drawer("新增补货物品");

    const picker = stock.querySelector(".ab-picker"), inputs = stock.querySelector(".ab-add-row");
    const add = byId("ab-add"), toolbar = node("div", "gm-tools ab-stock-tools");
    editor.dialog.classList.add("ab-editor");
    const problem = node("p", "hint");
    problem.setAttribute("role", "alert");
    editor.body.append(picker, inputs, problem);
    editor.footer.append(button("取消", () => editor.close()), add);
    const stockState = status("清单已保存");
    const configState = status("配置已保存");
    toolbar.append(stockState, button("新增物品", () => openEditor(null)), byId("ab-save-items"));
    stock.querySelector(".ab-table-wrap").before(toolbar);
    config.querySelector(".ab-row-end").prepend(configState);
    const pages = pager(stock, {label:"补货物品", onPage:start => { at = start; renderItems(); }});
    function markDraft(type, value) {
        const chip = type === "配置" ? configState : stockState;
        if (chip === configState) configDirty = value;
        else itemsDirty = value;
        chip.textContent = type + (value ? "未保存" : "已保存");
        chip.dataset.tone = value ? "warning" : "muted";
    }
    config.addEventListener("input", () => markDraft("配置", true));
    const fields = {"ab-new-target":"targetCount", "ab-new-batch":"batchSize", "ab-new-quota":"dailyQuota",
        "ab-new-fallback":"unsoldFallbackPercent", "ab-new-ref":"referencePrice"};
    const defaults = Object.fromEntries(Object.entries(fields).map(([id,key]) => [key, byId(id).value]));
    function openEditor(row) {
        delayedSearch.cancel();
        ++searchSeq;
        editing = row;
        picked = row ? {id:row.itemId, name:row.name, kind:row.kind} : null;
        searchInput.value = "";
        problem.textContent = "";
        picker.hidden = !!row;
        byId("ab-new-target").min = row ? "0" : "1";
        resultsEl.hidden = true;
        byId("ab-new-item").readOnly = !!row;
        byId("ab-new-item").value = row?.itemId ?? "";
        for (const [id,key] of Object.entries(fields)) byId(id).value = (row || defaults)[key];
        applyBatchMode(row?.kind);
        paintPicked();
        add.textContent = row ? "应用修改" : "加入清单";
        editor.open(row ? "编辑补货 · " + row.name : "新增补货物品");
        (row ? byId("ab-new-target") : searchInput).focus();
    }
    function setStatus(text, kind) {
        if (editor.dialog.open) problem.textContent = kind === "error" ? text : "";
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    function fmt(value) { return Number(value || 0).toLocaleString("zh-CN"); }
    function setBusy(next) {
        busy = next;
        ["ab-refresh", "ab-restock", "ab-delist-all", "ab-save-config", "ab-save-items", "ab-add",
         "ab-item-search", "ab-item-search-btn",
         "ab-enabled", "ab-dryrun", "ab-recycle"].forEach(id => { byId(id).disabled = next; });
        for (const input of config.querySelectorAll("input")) input.disabled = next;
        toolbar.inert = next;
        pages.bar.inert = next;
        itemsBody.inert = next;
        resultsEl.querySelectorAll("button").forEach(el => { el.disabled = next; });
    }
    function readConfig() {
        return {
            enabled: byId("ab-enabled").checked,
            dryRun: byId("ab-dryrun").checked,
            intervalSeconds: Math.trunc(Number(byId("ab-interval").value) || 600),
            listingHours: Math.trunc(Number(byId("ab-hours").value) || 48),
            maxRestockPerTick: Math.trunc(Number(byId("ab-max-restock").value) || 0),
            recycleEnabled: byId("ab-recycle").checked,
            recycleScanLimit: Math.trunc(Number(byId("ab-scan-limit").value) || 200),
            maxRecyclePerTick: Math.trunc(Number(byId("ab-max-recycle").value) || 0),
            saleUpPercent: Number(byId("ab-sale-up").value) || 0,
            dailyUpPercent: Number(byId("ab-daily-up").value) || 0,
            recycleDownPercent: Number(byId("ab-recycle-down").value) || 0,
            priceMultMin: Number(byId("ab-mult-min").value) || 0.6,
            priceMultMax: Number(byId("ab-mult-max").value) || 2
        };
    }
    function writeConfig(cfg) {
        cfg = cfg || {};
        byId("ab-enabled").checked = !!cfg.enabled;
        byId("ab-dryrun").checked = cfg.dryRun !== false;
        byId("ab-interval").value = cfg.intervalSeconds ?? 600;
        byId("ab-hours").value = cfg.listingHours ?? 48;
        byId("ab-max-restock").value = cfg.maxRestockPerTick ?? 50;
        byId("ab-recycle").checked = !!cfg.recycleEnabled;
        byId("ab-scan-limit").value = cfg.recycleScanLimit ?? 200;
        byId("ab-max-recycle").value = cfg.maxRecyclePerTick ?? 20;
        byId("ab-sale-up").value = cfg.saleUpPercent ?? 1.2;
        byId("ab-daily-up").value = cfg.dailyUpPercent ?? 5;
        byId("ab-recycle-down").value = cfg.recycleDownPercent ?? 3;
        byId("ab-mult-min").value = cfg.priceMultMin ?? 0.6;
        byId("ab-mult-max").value = cfg.priceMultMax ?? 2;
    }
    function draftFromState(view) {
        draft = (view.items || []).map(row => ({
            itemId: Number(row.itemId), name: row.name || ("物品 #" + row.itemId),
            kind: row.kind === "equipment" ? "equipment" : "stackable",
            targetCount: Number(row.targetCount), batchSize: Number(row.batchSize),
            dailyQuota: Number(row.dailyQuota), unsoldFallbackPercent: Number(row.unsoldFallbackPercent),
            referencePrice: Number(row.referencePrice),
            multiplier: Number(row.multiplier ?? 1), currentPrice: Number(row.currentPrice ?? 0),
            activeBotCount: Number(row.activeBotCount ?? 0), activeMarketCount: Number(row.activeMarketCount ?? 0),
            activeUnits: Number(row.activeUnits ?? 0), listedToday: Number(row.listedToday ?? 0),
            soldToday: Number(row.soldToday ?? 0), remainingQuota: Number(row.remainingQuota ?? -1)
        }));
    }
    function renderSummary(view) {
        const s = view.summary || {};
        summaryEl.textContent = "机器人挂牌 " + fmt(s.botListings) + " 条 · 全市场在售 " + fmt(s.totalListings) + " 条"
            + (s.lastRun ? " · 上次运行：" + s.lastRun : " · 尚未运行过");
    }
    function renderLogs(view) {
        const lines = Array.isArray(view.logs) ? view.logs : [];
        logsEl.textContent = lines.length ? lines.slice().reverse().join("\n") : "暂无运行日志。";
    }
    function renderItems() {
        at = Math.min(at, Math.floor(Math.max(0, draft.length - 1) / pages.size) * pages.size);
        pages.update(draft.length, at);
        const cell = (value,detail) => [node("strong","",value),node("small","",detail)];
        GmUI.setRows(itemsBody,draft.slice(at,at+pages.size).map(row=>[
            cell(row.name, "#" + row.itemId + (row.kind === "equipment" ? " · 装备" : "")),
            cell((row.kind === "equipment" ? "单件" : fmt(row.batchSize) + " / 组") + " · " + fmt(row.targetCount) + " 件",
                "未售降 " + row.unsoldFallbackPercent + "%"),
            cell(row.dailyQuota ? fmt(row.dailyQuota) : "不限", "剩余 " + (row.remainingQuota < 0 ? "不限" : fmt(row.remainingQuota))),
            cell(fmt(row.referencePrice) + " / " + fmt(row.currentPrice), "倍率 " + Number(row.multiplier).toFixed(3)),
            cell("在架 " + fmt(row.activeBotCount) + " / " + fmt(row.activeMarketCount) + " · " + fmt(row.activeUnits) + " 件",
                "今日挂牌 " + fmt(row.listedToday) + " · 成交 " + fmt(row.soldToday)),
            [button("编辑", () => openEditor(row)),button("下架", () => delistItem(row.itemId)),
                button("移除", () => {
                    if (busy) return;
                    draft.splice(draft.indexOf(row), 1);
                    markDraft("清单", true);
                    renderItems();
                })]
        ]),"暂无补货物品");
    }
    function applyView(view, saved) {
        if (!view) return;
        state = view;
        if (saved === "/api/auction-bot/config" || saved === "refresh") markDraft("配置", false);
        if (saved === "/api/auction-bot/items" || saved === "refresh") markDraft("清单", false);
        if (!configDirty) writeConfig(view.config);
        if (!itemsDirty) draftFromState(view);
        renderSummary(view);
        renderItems();
        renderLogs(view);
        setBusy(false);
    }
    async function loadState(silent) {
        if (busy) return;
        if (!silent) setStatus("正在读取拍卖行机器人状态…");
        try {
            setBusy(true);
            const res = await context.api("/api/auction-bot");
            applyView(res && res.state ? res.state : res, "refresh");
            setStatus("");
            loaded = true;
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "读取拍卖行机器人状态失败。", "error");
        }
    }
    async function act(path, body, okText) {
        if (busy) return null;
        try {
            setBusy(true);
            setStatus("处理中…");
            const res = await context.api(path, body);
            if (res && res.state) applyView(res.state, path);
            const text = res && res.message ? res.message : (okText || "完成。");
            setStatus(text, "ok");
            return res;
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "操作没有完成。", "error");
            return null;
        } finally { setBusy(false); }
    }
    function saveConfig() {
        act("/api/auction-bot/config", readConfig(), "配置已保存。");
    }
    function saveItems() {
        const items = draft.map(row => ({
            itemId: Math.trunc(Number(row.itemId)),
            targetCount: Math.max(0, Math.trunc(Number(row.targetCount) || 0)),
            batchSize: Math.max(0, Math.trunc(Number(row.batchSize) || 0)),
            dailyQuota: Math.max(0, Math.trunc(Number(row.dailyQuota) || 0)),
            unsoldFallbackPercent: Math.min(100, Math.max(0, Number(row.unsoldFallbackPercent) || 0)),
            referencePrice: Math.max(0, Math.trunc(Number(row.referencePrice) || 0))
        }));
        act("/api/auction-bot/items", { items }, "补货清单已保存。");
    }
    function restock() {
        act("/api/auction-bot/restock", {}, "补货完成。");
    }
    async function delistAll() {
        if (!await GmUI.confirm("确定一键下架机器人全部挂牌吗？机器人没有背包，道具会直接销毁。")) return;
        act("/api/auction-bot/delist", { itemId: 0 }, "已下架全部机器人挂牌。");
    }
    async function delistItem(itemId) {
        if (!await GmUI.confirm("确定下架物品 #" + itemId + " 的机器人挂牌吗？")) return;
        act("/api/auction-bot/delist", { itemId: Number(itemId) }, "已下架该物品的机器人挂牌。");
    }
    function applyBatchMode(kind) {
        const equip = kind === "equipment";
        const input = byId("ab-new-batch");
        if (equip) input.value = "1";
        input.disabled = equip;
        input.title = equip ? "装备按单件挂牌，每件数量固定为 1" : "";
    }
    function paintPicked() {
        const id = Math.trunc(Number(byId("ab-new-item").value));
        if (picked && picked.id === id) {
            pickedEl.textContent = "已选" + (picked.kind === "equipment" ? "（装备）" : "") + "：" + picked.name + " #" + picked.id;
            pickedEl.dataset.kind = "ok";
        } else {
            if (picked) { picked = null; applyBatchMode("stackable"); }
            pickedEl.textContent = id > 0 ? "手动填写 #" + id + "（添加后按 ID 查名称）" : "未选择物品";
            delete pickedEl.dataset.kind;
        }
    }
    function renderSearchResults(items, hasMore) {
        resultsEl.replaceChildren();
        if (!items.length) {
            resultsEl.append(node("p", "hint", "没有找到物品，请换个关键词，或直接填写物品 ID。"));
            return;
        }
        items.forEach(item => {
            const kind = item.kind === "equipment" ? "equipment" : "stackable";
            const id = Math.trunc(Number(item.id));
            const btn = button("", null, "ab-pick");
            btn.setAttribute("role", "option");
            btn.dataset.itemId = String(id);
            if (picked && picked.id === id) btn.classList.add("selected");
            if (typeof createItemIcon === "function") {
                const icon = createItemIcon(id, item.rarity);
                icon.tabIndex = -1;
                btn.append(icon);
            }
            const text = node("span", "ab-pick-text");
            text.append(node("strong", "rarity-" + (item.rarity ?? 0), item.name || ("物品 #" + id)));
            const type = String(item.type || "").replace(/^\[|\]$/g, "").replace(/_/g, " ");
            const meta = ["#" + id, kind === "equipment" ? "装备" : "消耗/材料"];
            if (kind === "equipment" && item.minimumLevel) meta.push("Lv." + item.minimumLevel);
            if (type) meta.push(type);
            text.append(node("small", null, meta.join(" · ")));
            btn.append(text);
            btn.onclick = () => pickItem(item, btn);
            resultsEl.append(btn);
        });
        if (hasMore) {
            resultsEl.append(node("p", "hint", "仅显示前 " + items.length + " 条，请缩小搜索范围。"));
        }
    }
    async function searchItems() {
        delayedSearch.cancel();
        const term = searchInput.value.trim();
        const seq = ++searchSeq;
        if (!term) {
            resultsEl.hidden = true;
            resultsEl.replaceChildren();
            return;
        }
        resultsEl.hidden = false;
        resultsEl.textContent = "正在查找…";
        try {
            const res = await context.api("/api/server-items?" + new URLSearchParams({ q: term, limit: 40 }));
            if (seq !== searchSeq) return;
            const items = Array.isArray(res) ? res : ((res && res.items) || []);
            renderSearchResults(items, items.length >= 40);
            if (busy) resultsEl.querySelectorAll("button").forEach(el => { el.disabled = true; });
        } catch (error) {
            if (seq !== searchSeq) return;
            resultsEl.replaceChildren(node("p", "hint", error && error.message ? error.message : "搜索失败，请稍后再试。"));
        }
    }
    function pickItem(item, btn) {
        const id = Math.trunc(Number(item.id));
        if (!(id > 0)) return;
        const kind = item.kind === "equipment" ? "equipment" : "stackable";
        picked = { id, name: item.name || ("物品 #" + id), kind };
        byId("ab-new-item").value = String(id);
        applyBatchMode(kind);
        paintPicked();
        resultsEl.querySelectorAll(".ab-pick").forEach(el => el.classList.toggle("selected", el === btn));
        resultsEl.hidden = true;
        problem.textContent = "";
    }
    function addRow() {
        for (const input of inputs.querySelectorAll("input")) if (!input.reportValidity()) return;
        const itemId = Math.trunc(Number(byId("ab-new-item").value));
        if (!(itemId > 0)) { setStatus("请先搜索并选择物品，或填写有效的物品 ID。", "error"); return; }
        const knownName = picked && picked.id === itemId && picked.name ? picked.name : null;
        const kind = picked && picked.id === itemId && picked.kind === "equipment" ? "equipment" : "stackable";
        const batchSize = kind === "equipment" ? 1 : Math.max(0, Math.trunc(Number(byId("ab-new-batch").value) || 0));
        if (draft.some(r => r !== editing && Number(r.itemId) === itemId && Number(r.batchSize) === batchSize && (r.kind || "stackable") === kind)) {
            setStatus("清单里已有物品 #" + itemId + " 的相同规格，请直接修改已有行。", "error");
            return;
        }
        const row = {
            itemId, name: knownName || ("物品 #" + itemId), kind,
            targetCount: Math.max(editing ? 0 : 1, Math.trunc(Number(byId("ab-new-target").value) || 0)),
            batchSize,
            dailyQuota: Math.max(0, Math.trunc(Number(byId("ab-new-quota").value) || 0)),
            unsoldFallbackPercent: Math.min(100, Math.max(0, Number(byId("ab-new-fallback").value) || 0)),
            referencePrice: Math.max(0, Math.trunc(Number(byId("ab-new-ref").value) || 0)),
            ...(editing ? {} : {multiplier: 1, currentPrice: 0, activeBotCount: 0, activeMarketCount: 0,
                activeUnits: 0, listedToday: 0, soldToday: 0, remainingQuota: -1})
        };
        if (editing) Object.assign(editing, row);
        else {
            draft.push(row);
            at = Math.floor((draft.length - 1) / pages.size) * pages.size;
        }
        markDraft("清单", true);
        editor.close();
        renderItems();
        setStatus("清单有未保存的修改。");
        if (!knownName) {
            context.api("/api/items/" + itemId).then(item => {
                if (item && item.name) { row.name = item.name; renderItems(); }
            }, () => {});
        }
    }
    byId("ab-refresh").onclick = async () => {
        if (!(itemsDirty || configDirty) || await GmUI.confirm("放弃尚未保存的配置和补货清单？")) loadState(false);
    };
    byId("ab-save-config").onclick = saveConfig;
    byId("ab-save-items").onclick = saveItems;
    byId("ab-restock").onclick = restock;
    byId("ab-delist-all").onclick = delistAll;
    byId("ab-add").onclick = addRow;
    searchBtn.onclick = () => searchItems();
    searchInput.oninput = delayedSearch;
    searchInput.onkeydown = event => {
        if (event.key === "Enter") { event.preventDefault(); searchItems(); }
        else if (event.key === "Escape") { resultsEl.hidden = true; }
    };
    byId("ab-new-item").addEventListener("input", paintPicked);
    document.querySelectorAll('[data-tab="auction-bot"]').forEach(btn => btn.addEventListener("click", () => { if (!loaded) loadState(false); }));
    setBusy(false);
    if (location.hash === "#auction-bot") loadState(true);
})();
