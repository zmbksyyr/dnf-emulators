(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="pickup-announce"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const statusEl = byId("pa-status");
    const logsBody = byId("pa-logs");
    const rarityNames = ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"];
    const difficultyNames = ["普通级", "冒险级", "勇士级", "王者级", "地狱级"];
    let busy = false;
    let evOffset = 0;
    let evTotal = 0;
    const evLimit = 30;
    let rewardDraft = [];
    let rewardPicked = null;
    let rewardSearchSeq = 0;
    let rewardSearchTimer = 0;
    const rewardNames = {};

    function setStatus(text, kind) {
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    function node(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text != null) el.textContent = text;
        return el;
    }
    function setBusy(next) {
        busy = next;
        ["pa-refresh", "pa-test", "pa-save", "pa-enabled", "pa-link", "pa-unique", "pa-epic", "pa-legend", "pa-myth", "pa-template",
         "pa-ev-type", "pa-ev-dungeon", "pa-ev-account", "pa-ev-character", "pa-ev-item", "pa-ev-broadcast", "pa-ev-query",
         "pa-ev-reset", "pa-ev-prev", "pa-ev-next", "pa-rw-rarity", "pa-rw-cera", "pa-rw-item-search", "pa-rw-count",
         "pa-rw-add", "pa-rw-clear-item", "pa-rw-save"].forEach(id => { byId(id).disabled = next; });
        panel.querySelectorAll("[data-pa-rarity], [data-pa-remove-reward]").forEach(el => { el.disabled = next; });
        byId("pa-rw-results").querySelectorAll("button").forEach(el => { el.disabled = next; });
    }
    function readSettings() {
        return {
            enabled: byId("pa-enabled").checked,
            itemLink: byId("pa-link").checked,
            unique: byId("pa-unique").checked,
            epic: byId("pa-epic").checked,
            legend: byId("pa-legend").checked,
            myth: byId("pa-myth").checked,
            template: byId("pa-template").value.trim(),
            rewards: rewardDraft.map(row => ({
                rarity: Number(row.rarity),
                cera: Math.max(0, Math.trunc(Number(row.cera) || 0)),
                itemId: Math.max(0, Math.trunc(Number(row.itemId) || 0)),
                itemCount: Math.max(0, Math.trunc(Number(row.itemCount) || 0))
            }))
        };
    }
    function writeSettings(cfg) {
        cfg = cfg || {};
        byId("pa-enabled").checked = !!cfg.enabled;
        byId("pa-link").checked = cfg.itemLink !== false;
        byId("pa-unique").checked = !!cfg.unique;
        byId("pa-epic").checked = cfg.epic !== false;
        byId("pa-legend").checked = cfg.legend !== false;
        byId("pa-myth").checked = cfg.myth !== false;
        byId("pa-template").value = cfg.template || "";
        rewardDraft = (cfg.rewards || []).map(row => ({
            rarity: Number(row.rarity), cera: Number(row.cera) || 0,
            itemId: Number(row.itemId) || 0, itemCount: Number(row.itemCount) || 0
        }));
        renderRewards();
    }
    function rewardItemLabel(row) {
        if (!(row.itemId > 0)) return "—";
        return rewardNames[row.itemId] || ("物品 #" + row.itemId);
    }
    function renderRewards() {
        const body = byId("pa-rewards");
        body.replaceChildren();
        if (!rewardDraft.length) {
            const tr = node("tr");
            const td = node("td", "pa-empty", "还没有奖励规则。需要奖励时请在下方添加。");
            td.colSpan = 5;
            tr.append(td);
            body.append(tr);
            return;
        }
        rewardDraft.forEach((row, index) => {
            const tr = node("tr");
            tr.append(node("td", null, rarityLabel(Number(row.rarity))));
            tr.append(node("td", null, Number(row.cera) > 0 ? Number(row.cera).toLocaleString("zh-CN") : "—"));
            const itemTd = node("td", "pa-reward-item");
            itemTd.append(node("span", null, rewardItemLabel(row)));
            tr.append(itemTd);
            tr.append(node("td", null, Number(row.itemId) > 0 ? String(row.itemCount) : "—"));
            const action = node("td");
            const remove = node("button", "secondary", "删除");
            remove.type = "button";
            remove.dataset.paRemoveReward = String(index);
            remove.onclick = () => { rewardDraft.splice(index, 1); renderRewards(); };
            action.append(remove);
            tr.append(action);
            body.append(tr);
            if (row.itemId > 0 && !rewardNames[row.itemId]) {
                const id = row.itemId;
                context.api("/api/items/" + id).then(item => {
                    if (item && item.name) { rewardNames[id] = item.name; renderRewards(); }
                }, () => {});
            }
        });
    }
    function paintRewardPicked() {
        const el = byId("pa-rw-item-picked");
        if (rewardPicked) {
            el.textContent = "已选：" + rewardPicked.name + " #" + rewardPicked.id;
            el.dataset.kind = "ok";
        } else {
            el.textContent = "未选择道具";
            delete el.dataset.kind;
        }
    }
    function renderRewardResults(items) {
        const box = byId("pa-rw-results");
        box.replaceChildren();
        if (!items.length) {
            box.append(node("p", "hint", "没有找到物品，请换个关键词。"));
            return;
        }
        items.forEach(item => {
            const btn = node("button", "pa-pick");
            btn.type = "button";
            btn.dataset.itemId = String(item.id);
            if (typeof createItemIcon === "function") {
                const icon = createItemIcon(item.id, item.rarity);
                icon.tabIndex = -1;
                btn.append(icon);
            }
            const text = node("span", "pa-pick-text");
            text.append(node("strong", "rarity-" + (item.rarity ?? 0), item.name || ("物品 #" + item.id)));
            const type = String(item.type || "").replace(/^\[|\]$/g, "");
            text.append(node("small", null, "#" + item.id + (type ? " · " + type : "")));
            btn.append(text);
            btn.onclick = () => { pickRewardItem(item, btn); };
            box.append(btn);
        });
    }
    async function searchRewardItems() {
        const box = byId("pa-rw-results");
        const term = byId("pa-rw-item-search").value.trim();
        if (!term) { box.hidden = true; return; }
        const seq = ++rewardSearchSeq;
        try {
            const res = await context.api("/api/server-items?" + new URLSearchParams({ q: term, limit: 40 }));
            if (seq !== rewardSearchSeq) return;
            renderRewardResults(Array.isArray(res) ? res : ((res && res.items) || []));
            box.hidden = false;
        } catch (error) {
            if (seq !== rewardSearchSeq) return;
            box.replaceChildren(node("p", "hint", error && error.message ? error.message : "搜索失败，请稍后再试。"));
            box.hidden = false;
        }
    }
    function pickRewardItem(item, btn) {
        const id = Math.trunc(Number(item.id));
        if (!(id > 0)) return;
        rewardPicked = { id, name: item.name || ("物品 #" + id) };
        rewardNames[id] = rewardPicked.name;
        paintRewardPicked();
        const box = byId("pa-rw-results");
        box.querySelectorAll(".pa-pick").forEach(el => el.classList.toggle("selected", el === btn));
        box.hidden = true;
    }
    function addReward() {
        if (busy) return;
        const rarity = Number(byId("pa-rw-rarity").value);
        const cera = Math.max(0, Math.trunc(Number(byId("pa-rw-cera").value) || 0));
        const itemId = rewardPicked ? rewardPicked.id : 0;
        const itemCount = itemId > 0 ? Math.max(1, Math.trunc(Number(byId("pa-rw-count").value) || 1)) : 0;
        if (cera === 0 && itemId === 0) { setStatus("请填写点券奖励，或搜索并选择要奖励的道具。", "error"); return; }
        if (cera > 2147483647) { setStatus("点券奖励不能超过 2147483647。", "error"); return; }
        rewardDraft.push({ rarity, cera, itemId, itemCount });
        renderRewards();
        byId("pa-rw-cera").value = "0";
        byId("pa-rw-count").value = "1";
        setStatus("已添加到奖励草稿，记得点击“保存设置”。", "ok");
    }
    function clearRewardItem() {
        rewardPicked = null;
        byId("pa-rw-item-search").value = "";
        byId("pa-rw-results").hidden = true;
        paintRewardPicked();
    }
    function fmtTime(value) {
        if (!value) return "";
        const d = new Date(value);
        if (isNaN(d.getTime())) return String(value);
        const p = n => String(n).padStart(2, "0");
        return p(d.getMonth() + 1) + "-" + p(d.getDate()) + " " + p(d.getHours()) + ":" + p(d.getMinutes()) + ":" + p(d.getSeconds());
    }
    function rarityLabel(r) {
        return r >= 0 && r < rarityNames.length ? rarityNames[r] : "品级 " + r;
    }
    function renderLogs(logs) {
        logsBody.replaceChildren();
        if (!logs || !logs.length) {
            const tr = node("tr");
            const td = node("td", "pa-empty", "还没有播报记录。玩家拾取达到品级的物品后会显示在这里。");
            td.colSpan = 8;
            tr.append(td);
            logsBody.append(tr);
            return;
        }
        logs.forEach(entry => {
            const tr = node("tr");
            tr.append(node("td", null, fmtTime(entry.time)));
            const who = node("td", null, (entry.characterName || "—") + (entry.test ? "（测试）" : ""));
            if (entry.account) who.title = entry.account;
            tr.append(who);
            const item = node("td", null, entry.itemId
                ? (entry.itemName || ("物品 #" + entry.itemId)) + " #" + entry.itemId
                : (entry.itemName || "测试物品"));
            tr.append(item);
            const rarity = node("td");
            if (entry.itemId) rarity.append(node("span", "pa-tag rarity-" + (entry.rarity ?? 0), rarityLabel(entry.rarity ?? 0)));
            else rarity.textContent = "—";
            tr.append(rarity);
            const place = entry.dungeonName ? entry.dungeonName + (entry.difficulty ? " · " + entry.difficulty : "") : "—";
            tr.append(node("td", null, place));
            const mode = node("td");
            mode.append(node("span", "pa-tag" + (entry.linked ? " link" : ""), entry.linked ? "带链接" : "纯文本"));
            tr.append(mode);
            const sent = node("td");
            const ok = Number(entry.recipients) > 0;
            sent.append(node("span", "pa-tag " + (ok ? "ok" : "bad"), ok ? "送达 " + entry.recipients + " 人" : "未送达"));
            tr.append(sent);
            tr.append(node("td", "pa-text", entry.text || ""));
            logsBody.append(tr);
        });
    }
    function evTypeLabel(row) {
        if (row.kind === "pickup") return "拾取";
        return row.abandoned ? "未通关" : "通关";
    }
    function formatDuration(ms) {
        if (!(Number(ms) > 0)) return "—";
        const total = Number(ms) / 1000;
        if (total < 60) return total.toFixed(1) + " 秒";
        return Math.floor(total / 60) + " 分 " + Math.floor(total % 60) + " 秒";
    }
    function readEventFilter() {
        const rarities = [...panel.querySelectorAll("[data-pa-rarity]:checked")].map(el => Number(el.dataset.paRarity));
        return {
            type: byId("pa-ev-type").value,
            dungeon: byId("pa-ev-dungeon").value.trim(),
            account: byId("pa-ev-account").value.trim(),
            character: byId("pa-ev-character").value.trim(),
            item: byId("pa-ev-item").value.trim(),
            rarities: rarities.join(","),
            broadcastOnly: byId("pa-ev-broadcast").checked ? "1" : ""
        };
    }
    function renderEvents(reply) {
        const rows = (reply && reply.items) || [];
        evTotal = Number(reply && reply.total) || 0;
        byId("pa-ev-summary").textContent = "共 " + evTotal.toLocaleString("zh-CN") + " 条";
        const body = byId("pa-ev-rows");
        body.replaceChildren();
        if (!rows.length) {
            const tr = node("tr");
            const td = node("td", "pa-empty", "没有符合条件的事件记录。");
            td.colSpan = 9;
            tr.append(td);
            body.append(tr);
        } else {
            rows.forEach(row => {
                const tr = node("tr");
                tr.append(node("td", null, fmtTime(row.time)));
                tr.append(node("td", null, evTypeLabel(row)));
                tr.append(node("td", null, row.characterName || "—"));
                tr.append(node("td", null, row.account || "—"));
                const diff = row.difficulty < difficultyNames.length ? difficultyNames[row.difficulty] : "难度 " + row.difficulty;
                tr.append(node("td", null, (row.dungeonName || "副本 #" + row.dungeon) + " / " + diff));
                const itemTd = node("td", "pa-ev-item");
                if (row.kind === "pickup") {
                    itemTd.append(document.createTextNode((row.itemName || "物品 #" + row.itemId) + " "));
                    if (row.broadcast) itemTd.append(node("span", "pa-badge", "已播报"));
                } else itemTd.textContent = "—";
                tr.append(itemTd);
                const rarity = node("td");
                if (row.kind === "pickup" && row.rarity >= 3) rarity.append(node("span", "pa-tag rarity-" + row.rarity, rarityLabel(row.rarity)));
                else rarity.textContent = "—";
                tr.append(rarity);
                tr.append(node("td", null, row.kind === "pickup" && row.linked ? "带链接" : "—"));
                tr.append(node("td", null, row.kind === "pickup" ? "—" : formatDuration(row.elapsedMilliseconds)));
                body.append(tr);
            });
        }
        const pages = Math.max(1, Math.ceil(evTotal / evLimit));
        const page = Math.min(pages, Math.floor(evOffset / evLimit) + 1);
        byId("pa-ev-page").textContent = "第 " + page + " / " + pages + " 页";
        byId("pa-ev-prev").disabled = busy || evOffset <= 0;
        byId("pa-ev-next").disabled = busy || evOffset + evLimit >= evTotal;
    }
    async function loadEvents(resetPage) {
        if (busy) return;
        if (resetPage) evOffset = 0;
        try {
            setBusy(true);
            const params = new URLSearchParams(readEventFilter());
            params.set("offset", String(evOffset));
            params.set("limit", String(evLimit));
            const reply = await context.api("/api/pickup-announce/events?" + params.toString());
            setBusy(false);
            renderEvents(reply);
        } catch (error) {
            setBusy(false);
            byId("pa-ev-summary").textContent = error && error.message ? error.message : "读取事件记录失败。";
            byId("pa-ev-prev").disabled = true;
            byId("pa-ev-next").disabled = true;
        }
    }
    function resetEventFilter() {
        byId("pa-ev-type").value = "all";
        byId("pa-ev-dungeon").value = "";
        byId("pa-ev-account").value = "";
        byId("pa-ev-character").value = "";
        byId("pa-ev-item").value = "";
        byId("pa-ev-broadcast").checked = false;
        panel.querySelectorAll("[data-pa-rarity]").forEach(el => { el.checked = false; });
        loadEvents(true);
    }
    function apply(reply) {
        if (!reply) return;
        if (reply.settings) writeSettings(reply.settings);
        if (reply.logs) renderLogs(reply.logs);
    }
    async function load(silent) {
        if (busy) return;
        if (!silent) setStatus("正在读取拾取播报设置…");
        try {
            setBusy(true);
            const reply = await context.api("/api/pickup-announce");
            apply(reply);
            setBusy(false);
            if (!silent) setStatus("已读取。");
            loadEvents(true);
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "读取拾取播报设置失败。", "error");
        }
    }
    async function save() {
        if (busy) return;
        try {
            setBusy(true);
            setStatus("处理中…");
            const reply = await context.api("/api/pickup-announce/config", readSettings());
            apply(reply);
            setBusy(false);
            setStatus(reply && reply.message ? reply.message : "设置已保存。", "ok");
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "保存失败。", "error");
        }
    }
    async function test() {
        if (busy) return;
        if (!window.confirm("确定向全服在线玩家发送一条测试拾取喇叭吗？")) return;
        try {
            setBusy(true);
            setStatus("正在发送测试播报…");
            const reply = await context.api("/api/pickup-announce/test", {});
            apply(reply);
            setBusy(false);
            setStatus(reply && reply.message ? reply.message : "测试播报已发送。", reply && Number(reply.recipients) > 0 ? "ok" : "");
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "测试播报发送失败。", "error");
        }
    }
    byId("pa-refresh").onclick = () => load(false);
    byId("pa-save").onclick = save;
    byId("pa-test").onclick = test;
    document.querySelectorAll('[data-tab="pickup-announce"]').forEach(btn => btn.addEventListener("click", () => load(false)));
    byId("pa-ev-query").onclick = () => loadEvents(true);
    byId("pa-ev-reset").onclick = resetEventFilter;
    byId("pa-ev-prev").onclick = () => { if (evOffset > 0) { evOffset -= evLimit; loadEvents(false); } };
    byId("pa-ev-next").onclick = () => { if (evOffset + evLimit < evTotal) { evOffset += evLimit; loadEvents(false); } };
    byId("pa-ev-type").onchange = () => loadEvents(true);
    byId("pa-ev-broadcast").onchange = () => loadEvents(true);
    panel.querySelectorAll("[data-pa-rarity]").forEach(el => { el.onchange = () => loadEvents(true); });
    ["pa-ev-dungeon", "pa-ev-account", "pa-ev-character", "pa-ev-item"].forEach(id => {
        byId(id).onkeydown = event => { if (event.key === "Enter") { event.preventDefault(); loadEvents(true); } };
    });
    byId("pa-rw-add").onclick = addReward;
    byId("pa-rw-clear-item").onclick = clearRewardItem;
    byId("pa-rw-save").onclick = save;
    const rewardSearch = byId("pa-rw-item-search");
    rewardSearch.oninput = () => { clearTimeout(rewardSearchTimer); rewardSearchTimer = setTimeout(searchRewardItems, 250); };
    rewardSearch.onkeydown = event => {
        if (event.key === "Enter") { event.preventDefault(); searchRewardItems(); }
        else if (event.key === "Escape") { byId("pa-rw-results").hidden = true; }
    };
    setBusy(false);
    load(true);
})();
