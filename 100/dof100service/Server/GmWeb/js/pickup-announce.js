(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="pickup-announce"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const {el:node, button, status, pager} = GmUI;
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
    const rewardNames = {};

    function setStatus(text, kind) {
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    // 复用表单节点。折叠说明和筛选不影响当前条件、奖励草稿或保存校验。
    const filterBar = panel.querySelector(".pa-filters"), advanced = panel.querySelector(".pa-rarity-row");
    const filters = button("更多筛选", () => {
        advanced.hidden = !advanced.hidden;
        filters.setAttribute("aria-expanded", String(!advanced.hidden));
    });
    filters.setAttribute("aria-expanded","false");
    advanced.hidden = true;
    const broadcast = byId("pa-ev-broadcast").closest("label");
    broadcast.lastChild.textContent = "仅已播报";
    advanced.querySelector(".hint").remove();
    advanced.append(broadcast);
    filterBar.classList.add("gm-tools");
    for (const label of filterBar.querySelectorAll("label")) {
        const input = label.querySelector("input,select");
        input.setAttribute("aria-label",label.firstChild.textContent);
        label.replaceWith(input);
    }
    filterBar.append(filters,byId("pa-ev-query"),byId("pa-ev-reset"));
    const evFoot = panel.querySelector(".pa-pager");
    const eventPager = pager(evFoot,{label:"事件记录",prefix:"pa-ev",size:evLimit,onPage:start=>{
        if (busy) return;
        evOffset = start;
        loadEvents(false);
    }});
    for (const [id,title] of [["enabled","启用播报"],["link","物品链接"],["unique","神器"],
        ["epic","史诗 / 勇者"],["legend","传说"],["myth","神话"]]) {
        const label = byId("pa-"+id).closest("label");
        label.title = label.textContent.trim();
        label.lastChild.textContent = title;
    }
    for (const hint of panel.querySelectorAll(".pa-card > .hint")) {
        const card = hint.parentElement;
        const title = card.querySelector("#pa-template") ? "模板变量" : card.querySelector("#pa-rewards")
            ? "奖励发放规则" : card.querySelector("#pa-enabled") ? "默认品级" : "记录范围";
        const details = node("details","vs-details ev-guide");
        details.append(node("summary","",title),hint);
        card.append(details);
    }
    const liveState = status("未读取");
    panel.querySelector(".pa-head h2").append(liveState);
    panel.querySelector(".pa-head .hint").remove();
    function setBusy(next) {
        busy = next;
        ["pa-refresh", "pa-test", "pa-save", "pa-enabled", "pa-link", "pa-unique", "pa-epic", "pa-legend", "pa-myth", "pa-template",
         "pa-ev-type", "pa-ev-dungeon", "pa-ev-account", "pa-ev-character", "pa-ev-item", "pa-ev-broadcast", "pa-ev-query",
         "pa-ev-reset", "pa-rw-rarity", "pa-rw-cera", "pa-rw-item-search", "pa-rw-count",
         "pa-rw-add", "pa-rw-clear-item", "pa-rw-save"].forEach(id => { byId(id).disabled = next; });
        panel.querySelectorAll("[data-pa-rarity], [data-pa-remove-reward]").forEach(el => { el.disabled = next; });
        evFoot.inert = next;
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
        liveState.textContent = cfg.enabled ? "已开启" : "已关闭";
        liveState.dataset.tone = cfg.enabled ? "success" : "muted";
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
    const rewardTemplate = GmUI.singleFlight(id=>context.api("/api/items/"+id));
    function renderRewards() {
        GmUI.setRows(byId("pa-rewards"),rewardDraft.map((row,index)=>{
            const item = node("span",null,rewardItemLabel(row));
            const remove = node("button","secondary","删除");
            remove.type = "button";
            remove.dataset.paRemoveReward = String(index);
            remove.onclick = () => { rewardDraft.splice(index,1); renderRewards(); };
            if (row.itemId>0 && !rewardNames[row.itemId]) {
                const id = row.itemId;
                rewardTemplate(id).then(template=>{
                    if (template?.name) item.textContent = rewardNames[id] = template.name;
                },()=>{});
            }
            return [rarityLabel(Number(row.rarity)),Number(row.cera)>0 ? Number(row.cera).toLocaleString("zh-CN") : "—",
                {className:"pa-reward-item",content:item},row.itemId>0 ? String(row.itemCount) : "—",remove];
        }),"还没有奖励规则。需要奖励时请在下方添加。");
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
        GmUI.setRows(logsBody,(logs||[]).map(entry=>{
            const who = node("span",null,(entry.characterName || "—") + (entry.test ? "（测试）" : ""));
            if (entry.account) who.title = entry.account;
            const item = entry.itemId ? (entry.itemName || ("物品 #" + entry.itemId)) + " #" + entry.itemId
                : (entry.itemName || "测试物品");
            const rarity = entry.itemId ? node("span","pa-tag rarity-" + (entry.rarity ?? 0),rarityLabel(entry.rarity ?? 0)) : "—";
            const place = entry.dungeonName ? entry.dungeonName + (entry.difficulty ? " · " + entry.difficulty : "") : "—";
            const mode = node("span","pa-tag" + (entry.linked ? " link" : ""),entry.linked ? "带链接" : "纯文本");
            const ok = Number(entry.recipients)>0;
            const sent = node("span","pa-tag " + (ok ? "ok" : "bad"),ok ? "送达 "+entry.recipients+" 人" : "未送达");
            return [fmtTime(entry.time),who,item,rarity,place,mode,sent,{className:"pa-text",content:entry.text||""}];
        }),"还没有播报记录。玩家拾取达到品级的物品后会显示在这里。");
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
        byId("pa-ev-summary").textContent = evTotal > evLimit ? "" : "共 " + evTotal.toLocaleString("zh-CN") + " 条";
        const body = byId("pa-ev-rows");
        body.style.setProperty("--gm-row-offset", evOffset);
        eventPager.update(evTotal,evOffset);
        GmUI.setRows(body,rows.map(row=>{
            const diff = row.difficulty < difficultyNames.length ? difficultyNames[row.difficulty] : "难度 " + row.difficulty;
            const pickup = row.kind==="pickup";
            const item = node("span",null,pickup ? (row.itemName||"物品 #"+row.itemId) : "—");
            if (pickup && row.broadcast) item.append(" ",node("span","pa-badge","已播报"));
            const rarity = pickup && row.rarity>=3 ? node("span","pa-tag rarity-"+row.rarity,rarityLabel(row.rarity)) : "—";
            return [fmtTime(row.time),evTypeLabel(row),row.characterName||"—",row.account||"—",
                (row.dungeonName || "副本 #" + row.dungeon) + " / " + diff,{className:"pa-ev-item",content:item},
                rarity,pickup && row.linked ? "带链接" : "—",pickup ? "—" : formatDuration(row.elapsedMilliseconds)];
        }),"没有符合条件的事件记录。");
    }
    async function loadEvents(resetPage) {
        if (busy) return;
        if (resetPage) evOffset = 0;
        try {
            setBusy(true);
            const applied = readEventFilter();
            const count = advanced.querySelectorAll("input:checked").length;
            filters.textContent = count ? "更多筛选 (" + count + ")" : "更多筛选";
            const params = new URLSearchParams(applied);
            params.set("offset", String(evOffset));
            params.set("limit", String(evLimit));
            const reply = await context.api("/api/pickup-announce/events?" + params.toString());
            setBusy(false);
            renderEvents(reply);
        } catch (error) {
            setBusy(false);
            byId("pa-ev-summary").textContent = error && error.message ? error.message : "读取事件记录失败。";
            eventPager.update(0);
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
            if (!silent) setStatus("");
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
        if (!await GmUI.confirm("确定向全服在线玩家发送一条测试拾取喇叭吗？")) return;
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
    const delayedRewards = GmUI.debounce(searchRewardItems);
    rewardSearch.oninput = delayedRewards;
    rewardSearch.onkeydown = event => {
        if (event.key === "Enter" && !event.isComposing) { event.preventDefault(); delayedRewards.cancel(); searchRewardItems(); }
        else if (event.key === "Escape") { delayedRewards.cancel(); ++rewardSearchSeq; byId("pa-rw-results").hidden = true; }
    };
    setBusy(false);
    if (location.hash === "#pickup-announce") load(true);
})();
