(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="hot-update"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const status = byId("hot-status");
    const wisdomLabels = ["史诗装备", "神话装备", "智慧产物", "未命中"];
    function wisdomDefaults() {
        if (!state.wisdomBase) return null;
        const { epic, mythic, product } = state.wisdomBase;
        return [epic, mythic, product, 1000000 - epic - mythic - product].map(n => n / 10000);
    }
    let state = { sellOverrides: [], upgradeSuccessOverrides: [], epicRateOverrides: [], wisdomRates: [], luckyBoxOverrides: [] };
    let loaded = false, busy = false, accountCache = [];

    function setStatus(text, kind) {
        status.textContent = text || "";
        if (kind) status.dataset.kind = kind; else delete status.dataset.kind;
    }
    function node(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text != null) el.textContent = text;
        return el;
    }
    function button(text, className, onClick) {
        const b = node("button", className || "secondary", text);
        b.type = "button";
        b.onclick = onClick;
        return b;
    }
    function percent(weight) {
        return (Number(weight) / 1000).toLocaleString("zh-CN", { maximumFractionDigits: 3 }) + "%";
    }
    function call(path, body) {
        return context.api("/api/hot-update" + path, body);
    }
    function applyState(next) {
        if (next) state = next;
        renderSell(); renderUpgrade(); renderEpic(); renderAbyss(); renderSaintOverrides();
    }

    // ---- 物品出售价 ----
    function renderSell() {
        const body = byId("hot-sell-rows");
        body.replaceChildren();
        for (const row of state.sellOverrides || []) {
            const tr = node("tr");
            const label = scopeLabel(row.scopeType || "global", row.scopeId || "");
            tr.append(node("td", null, label), node("td", "num", "#" + row.itemId), node("td", "num", String(row.sellGold)));
            const td = node("td");
            td.append(button("载入", "secondary", () => {
                writeScope("hot-sell", row.scopeType || "global", row.scopeId || "");
                byId("hot-sell-item").value = String(row.itemId);
                byId("hot-sell-gold").value = String(row.sellGold);
            }));
            td.append(button("删除", "secondary", () => mutate("/sell/clear", { scopeType: row.scopeType || "global", scopeId: row.scopeId || "", itemId: row.itemId })));
            tr.append(td); body.append(tr);
        }
        byId("hot-sell-empty").hidden = (state.sellOverrides || []).length > 0;
    }
    byId("hot-sell-form").onsubmit = async event => {
        event.preventDefault();
        const { scopeType, scopeId } = readScope("hot-sell");
        if (scopeType !== "global" && !scopeId) { setStatus("出售价：非全局作用域须填写账号名/UID 或角色 CID/角色名。", "error"); return; }
        if (scopeType === "character" && !/^\d+$/.test(scopeId)) { setStatus("出售价：未找到该角色，请填写有效 CID 或角色名。", "error"); return; }
        await mutate("/sell", { scopeType, scopeId, itemId: Number(byId("hot-sell-item").value), sellGold: Number(byId("hot-sell-gold").value) });
    };
    byId("hot-sell-clear-all").onclick = () => mutate("/sell/clear", {});
    byId("hot-sell-delete-scope").onclick = () => {
        const { scopeType, scopeId } = readScope("hot-sell");
        if (scopeType !== "global" && !scopeId) { setStatus("出售价：请先选择作用域并填写账号/角色。", "error"); return; }
        mutate("/sell/clear", { scopeType, scopeId, itemId: 0 });
    };
    wireScope("hot-sell");

    // ---- 强化/增幅成功率 ----
    function renderUpgrade() {
        const body = byId("hot-upgrade-rows");
        body.replaceChildren();
        for (const row of state.upgradeSuccessOverrides || []) {
            const tr = node("tr");
            tr.append(node("td", null, scopeLabel(row.scopeType || "global", row.scopeId || "")),
                node("td", null, row.mode === "reinforce" ? "强化" : "增幅"),
                node("td", "num", "+" + row.level), node("td", "num", percent(row.successWeight)));
            const td = node("td");
            td.append(button("载入", "secondary", () => {
                writeScope("hot-upgrade", row.scopeType || "global", row.scopeId || "");
                byId("hot-upgrade-mode").value = row.mode;
                byId("hot-upgrade-level").value = String(row.level);
                byId("hot-upgrade-percent").value = String(Number((row.successWeight / 1000).toFixed(3)));
            }));
            td.append(button("删除", "secondary", () => mutate("/upgrade/clear", {
                scopeType: row.scopeType || "global", scopeId: row.scopeId || "", mode: row.mode, level: row.level
            })));
            tr.append(td); body.append(tr);
        }
        byId("hot-upgrade-empty").hidden = (state.upgradeSuccessOverrides || []).length > 0;
    }
    byId("hot-upgrade-form").onsubmit = async event => {
        event.preventDefault();
        const { scopeType, scopeId } = readScope("hot-upgrade");
        if (scopeType !== "global" && !scopeId) { setStatus("强化/增幅：非全局作用域须填写账号名/UID 或角色 CID/角色名。", "error"); return; }
        const percentValue = Number(byId("hot-upgrade-percent").value);
        if (!Number.isFinite(percentValue) || percentValue < 0 || percentValue > 100) { setStatus("成功率须在 0–100 之间。", "error"); return; }
        await mutate("/upgrade", {
            scopeType, scopeId,
            mode: byId("hot-upgrade-mode").value,
            level: Number(byId("hot-upgrade-level").value),
            successWeight: Math.round(percentValue * 1000)
        });
    };
    byId("hot-upgrade-clear-all").onclick = () => mutate("/upgrade/clear", {});
    byId("hot-upgrade-delete-scope").onclick = () => {
        const { scopeType, scopeId } = readScope("hot-upgrade");
        if (scopeType !== "global" && !scopeId) { setStatus("强化/增幅：请先选择作用域并填写账号/角色。", "error"); return; }
        mutate("/upgrade/clear", { scopeType, scopeId });
    };
    wireScope("hot-upgrade");

    // ---- 角色史诗掉率 ----
    function characterLabel(id) {
        try {
            const found = (context.getCharacters() || []).find(row => Number(row.id) === Number(id));
            return found ? `${found.name}（${characterJobName(found)}）` : "角色 #" + id;
        } catch { return "角色 #" + id; }
    }
    function characterJobName(row) {
        const jobs = ["鬼剑士（男）", "格斗家（女）", "神枪手（男）", "魔法师（女）", "圣职者（男）", "神枪手（女）", "暗夜使者",
            "格斗家（男）", "魔法师（男）", "黑暗武士", "缔造者", "鬼剑士（女）", "守护者", "魔枪士", "圣职者（女）", "枪剑士"];
        return row.professionName || jobs[row.classId] || ("职业 " + row.classId);
    }
    function renderEpic() {
        const body = byId("hot-epic-rows");
        body.replaceChildren();
        for (const row of state.epicRateOverrides || []) {
            const tr = node("tr");
            tr.append(node("td", null, characterLabel(row.characterId)), node("td", "num", "#" + row.characterId),
                node("td", "num", row.multiplier + "×"));
            const td = node("td");
            td.append(button("删除", "secondary", () => mutate("/epic/clear", { characterId: row.characterId })));
            tr.append(td); body.append(tr);
        }
        byId("hot-epic-empty").hidden = (state.epicRateOverrides || []).length > 0;
    }
    function fillCurrentEpicCharacter() {
        const who = context.getCharacter();
        if (who && document.activeElement !== byId("hot-epic-character")) byId("hot-epic-character").value = String(who.id);
    }
    byId("hot-epic-current").onclick = fillCurrentEpicCharacter;
    byId("hot-epic-form").onsubmit = async event => {
        event.preventDefault();
        await mutate("/epic", {
            characterId: Number(byId("hot-epic-character").value),
            multiplier: Number(byId("hot-epic-multiplier").value)
        });
    };
    byId("hot-epic-clear-all").onclick = () => mutate("/epic/clear", {});

    // ---- 智慧引导概率 ----
    const abyssGrid = byId("hot-abyss-grid");
    for (let i = 0; i < wisdomLabels.length; i++) {
        const label = node("label", null, wisdomLabels[i] + " %");
        const input = document.createElement("input");
        input.type = "number"; input.dataset.noSlider = ""; input.min = "0"; input.max = "100"; input.step = "0.0001";
        input.dataset.abyssCol = String(i);
        input.addEventListener("input", updateAbyssSum);
        label.append(input); abyssGrid.append(label);
    }
    function abyssValues() { return [...abyssGrid.querySelectorAll("input")].map(input => Number(input.value)); }
    function fillAbyssRow(row) {
        const inputs = [...abyssGrid.querySelectorAll("input")];
        inputs.forEach((input, i) => { input.value = row && row[i] != null ? String(row[i]) : "0"; });
        updateAbyssSum();
    }
    function updateAbyssSum() {
        const sum = abyssValues().reduce((a, b) => a + (Number.isFinite(b) ? b : 0), 0);
        const out = byId("hot-abyss-sum");
        out.textContent = "合计：" + Number(sum.toFixed(4)) + "%";
        out.dataset.ok = String(Math.abs(sum - 100) <= 0.01);
    }
    function resolveScope(scopeType, rawId) {
        let scopeId = scopeType === "global" ? "" : String(rawId || "").trim();
        if (scopeType === "character" && scopeId && !/^\d+$/.test(scopeId)) {
            const chars = context.getCharacters() || [];
            const found = chars.find(row => String(row.name || "").trim() === scopeId)
                || chars.find(row => String(row.cid || "") === scopeId);
            if (found) scopeId = String(found.id);
        } else if (scopeType === "account" && scopeId) {
            const hit = accountCache.find(row => String(row.accountName || "") === scopeId)
                || accountCache.find(row => String(row.uid || "") === scopeId || String(row.accountId || "") === scopeId);
            if (hit && hit.accountName) scopeId = String(hit.accountName);
        }
        return { scopeType, scopeId };
    }
    function readScope(prefix) {
        const select = byId(prefix + "-scope");
        const input = byId(prefix + "-scope-id");
        return resolveScope(select ? select.value : "global", input ? input.value : "");
    }
    function writeScope(prefix, type, id) {
        const select = byId(prefix + "-scope"), input = byId(prefix + "-scope-id");
        if (!select || !input) return;
        select.value = type || "global";
        input.disabled = select.value === "global";
        input.value = select.value === "global" ? "" : (id || "");
    }
    function wireScope(prefix, changed) {
        const select = byId(prefix + "-scope"), input = byId(prefix + "-scope-id");
        if (!select || !input) return;
        const sync = () => { input.disabled = select.value === "global"; if (select.value === "global") input.value = ""; };
        select.onchange = () => { sync(); if (select.value === "account" && !accountCache.length) loadAccountCache(); if (changed) changed(); };
        input.onchange = () => { if (changed) changed(); };
        sync();
    }
    function abyssScope() { return readScope("hot-abyss"); }
    async function loadAccountCache() {
        try {
            const list = await context.api("accounts");
            if (Array.isArray(list)) accountCache = list;
        } catch { /* 账号换算可选，失败时按原样提交账号名 */ }
    }
    function scopeLabel(type, id) {
        if (type === "global") return "全局";
        if (type === "account") return "账号 " + id;
        const found = (context.getCharacters() || []).find(row => String(row.id) === String(id) || String(row.cid ?? "") === String(id));
        return "角色 #" + (found && found.name ? found.name : id);
    }
    wireScope("hot-abyss");
    byId("hot-abyss-load").onclick = () => {
        const { scopeType, scopeId } = abyssScope();
        const found = (state.wisdomRates || []).find(row => row.scopeType === scopeType && (row.scopeId || "") === scopeId);
        if (found && found.rates) { fillAbyssRow(found.rates); setStatus("已读取 " + scopeLabel(scopeType, scopeId) + " 的智慧引导概率。", "ok"); }
        else if (state.wisdomBase) {
            fillAbyssRow(wisdomDefaults());
            setStatus(scopeLabel(scopeType, scopeId) + " 暂无覆盖，已填入智慧基础概率。保存为四项覆盖后不再乘掉率倍率。", null);
        } else setStatus("智慧基础概率尚未加载。", "error");
    };
    byId("hot-abyss-form").onsubmit = async event => {
        event.preventDefault();
        const rows = abyssValues();
        if (rows.length !== 4 || rows.some(value => !Number.isFinite(value) || value < 0 || value > 100)) { setStatus("四项均须为 0–100 的数字。", "error"); return; }
        if (Math.abs(rows.reduce((a, b) => a + b, 0) - 100) > 0.01) { setStatus("四项百分比之和必须是 100。", "error"); return; }
        const { scopeType, scopeId } = abyssScope();
        if (scopeType !== "global" && !scopeId) { setStatus("非全局作用域须填写账号名/UID 或角色 CID/角色名。", "error"); return; }
        await mutate("/wisdom-rates", { scopeType, scopeId, rates: rows });
    };
    byId("hot-abyss-clear-selected").onclick = () => {
        const { scopeType, scopeId } = abyssScope();
        mutate("/wisdom-rates/clear", { scopeType, scopeId });
    };
    byId("hot-abyss-clear-all").onclick = () => mutate("/wisdom-rates/clear", {});
    function renderAbyss() {
        const body = byId("hot-abyss-rows");
        body.replaceChildren();
        for (const row of state.wisdomRates || []) {
            const tr = node("tr");
            tr.append(node("td", null, scopeLabel(row.scopeType, row.scopeId)));
            for (let i = 0; i < 4; i++) tr.append(node("td", "num", row.rates && row.rates[i] != null ? String(row.rates[i]) + "%" : "—"));
            const td = node("td");
            td.append(button("载入", "secondary", () => {
                byId("hot-abyss-scope").value = row.scopeType;
                byId("hot-abyss-scope-id").disabled = row.scopeType === "global";
                byId("hot-abyss-scope-id").value = row.scopeId || "";
                fillAbyssRow(row.rates);
            }));
            td.append(button("删除", "secondary", () => mutate("/wisdom-rates/clear", { scopeType: row.scopeType, scopeId: row.scopeId || "" })));
            tr.append(td); body.append(tr);
        }
        byId("hot-abyss-empty").hidden = (state.wisdomRates || []).length > 0;
    }

    // ---- 圣者遗物箱奖励 ----
    let saintCatalog = null, saintBoxId = null, saintPoolId = 1, saintDraft = null, saintLoading = null;
    function saintMessage(text, kind) {
        const el = byId("hot-saint-message");
        if (!el) return;
        el.textContent = text || "";
        if (kind) el.dataset.kind = kind; else delete el.dataset.kind;
    }
    function saintBox() {
        const boxes = (saintCatalog && saintCatalog.boxes) || [];
        return boxes.find(box => Number(box.boxItemId) === Number(saintBoxId)) || boxes[0] || null;
    }
    function saintPool() {
        const box = saintBox();
        const pools = (box && box.pools) || [];
        return pools.find(pool => Number(pool.id) === Number(saintPoolId)) || pools[0] || null;
    }
    function weightPercent(weight) {
        return String(Number((Number(weight) / 1000).toFixed(3)));
    }
    function findSaintOverride(scope, boxItemId) {
        return (state.luckyBoxOverrides || []).find(row =>
            (row.scopeType || "global") === scope.scopeType &&
            String(row.scopeId || "") === scope.scopeId &&
            Number(row.boxItemId) === Number(boxItemId)) || null;
    }
    function buildSaintDraft(useOriginal) {
        const box = saintBox();
        if (!box) { saintDraft = null; return; }
        saintBoxId = Number(box.boxItemId);
        const scope = readScope("hot-saint");
        const override = useOriginal ? null : findSaintOverride(scope, box.boxItemId);
        const baseNames = {};
        for (const pool of box.pools || []) for (const entry of pool.entries || []) baseNames[entry.itemId] = entry.name || "";
        const pools = {};
        for (const pool of box.pools || []) {
            const overPool = override ? (override.pools || []).find(p => Number(p.pool) === Number(pool.id)) : null;
            const source = override
                ? ((overPool && overPool.entries) || [])
                : (pool.entries || []).map(entry => ({ itemId: entry.itemId, count: entry.count, weight: entry.weight, name: entry.name || "" }));
            pools[pool.id] = source.map(entry => ({
                itemId: Number(entry.itemId), count: Number(entry.count), weight: Number(entry.weight),
                name: entry.name || (override ? (baseNames[entry.itemId] || "") : "")
            }));
        }
        const baseGrades = Array.isArray(box.grades) && box.grades.length === 4 ? box.grades.map(Number) : [100000, 0, 0, 0];
        const baseLimited = Number(box.limitedWeight) > 0 ? Number(box.limitedWeight) : 1000;
        const grades = override && Array.isArray(override.grades) && override.grades.length === 4 ? override.grades.map(Number) : baseGrades.slice();
        const limitedWeight = override && Number(override.limitedWeight) > 0 ? Number(override.limitedWeight) : baseLimited;
        saintDraft = { boxItemId: Number(box.boxItemId), scopeType: scope.scopeType, scopeId: scope.scopeId, overridden: !!override, pools, grades, limitedWeight };
        if (!saintDraft.pools[saintPoolId]) saintPoolId = Number(box.pools[0].id);
    }
    async function loadSaintCatalog(keepDraft) {
        if (saintLoading) return saintLoading;
        const stateEl = byId("hot-saint-state");
        if (stateEl) stateEl.textContent = "读取中…";
        saintLoading = (async () => {
            try {
                const reply = await call("/lucky-box/catalog");
                saintCatalog = reply;
                if (!keepDraft) buildSaintDraft(false);
                renderSaint();
                renderSaintOverrides();
            } catch (error) {
                if (stateEl) stateEl.textContent = error.message || "读取失败";
                saintMessage(error.message || "读取圣者遗物箱数据失败。", "error");
            } finally { saintLoading = null; }
        })();
        return saintLoading;
    }
    async function saintMutate(path, body) {
        if (busy) return null;
        busy = true;
        saintMessage("正在保存…", null);
        try {
            const reply = await call(path, body);
            if (reply.state) applyState(reply.state);
            const text = reply.message || "已保存并生效。";
            saintMessage(text, "ok"); setStatus(text, "ok"); context.toast(text);
            return reply;
        } catch (error) {
            const text = error.message || "操作失败";
            saintMessage(text, "error"); setStatus(text, "error"); context.toast(text, true, "未保存");
            return null;
        } finally { busy = false; }
    }
    function updateSaintTotal() {
        const pool = saintPool();
        const rows = (pool && saintDraft && saintDraft.pools[pool.id]) || [];
        const total = rows.reduce((sum, row) => sum + Number(row.weight || 0), 0);
        const label = byId("hot-saint-total");
        const ok = total === 100000;
        label.textContent = (pool.kind === "limited" ? "池内占比合计：" : "合计：") + weightPercent(total) + "%（须等于 100%）";
        label.dataset.ok = String(ok);
    }
    function updateSaintGradeTotal() {
        if (!saintDraft) return;
        const grades = saintDraft.grades || [];
        const sum = grades.reduce((acc, weight) => acc + Number(weight || 0), 0);
        const label = byId("hot-saint-grade-total");
        if (!label) return;
        label.textContent = "奖池概率合计：" + weightPercent(sum) + "%（须等于 100%）";
        label.dataset.ok = String(sum === 100000);
    }
    function saintRow(pool, row, index) {
        const tr = node("tr", "hot-saint-row");
        const idTd = node("td");
        const idInput = document.createElement("input");
        idInput.type = "number"; idInput.dataset.noSlider = ""; idInput.min = "1"; idInput.step = "1";
        idInput.className = "hot-saint-num"; idInput.value = String(row.itemId || "");
        idTd.append(idInput);
        const nameTd = node("td", "hot-saint-name");
        function resolveName() {
            const value = Number(row.itemId);
            if (!value) { nameTd.textContent = "—"; return; }
            if (row.name) { nameTd.textContent = row.name; return; }
            nameTd.textContent = "查询中…";
            context.api("/api/items/" + value).then(item => {
                if (Number(row.itemId) !== value) return;
                row.name = (item && item.name) || ("物品 #" + value);
                nameTd.textContent = row.name;
            }, () => { if (Number(row.itemId) === value) nameTd.textContent = "物品 #" + value; });
        }
        idInput.onchange = () => {
            row.itemId = Math.max(0, Math.trunc(Number(idInput.value) || 0));
            row.name = ""; saintDraft.dirty = true; resolveName();
        };
        resolveName();
        const countTd = node("td");
        const countInput = document.createElement("input");
        countInput.type = "number"; countInput.dataset.noSlider = ""; countInput.min = "1"; countInput.max = "1000000"; countInput.step = "1";
        countInput.className = "hot-saint-count"; countInput.value = String(row.count || 1);
        countInput.oninput = () => { row.count = Math.max(1, Math.trunc(Number(countInput.value) || 1)); saintDraft.dirty = true; };
        countTd.append(countInput);
        const pctTd = node("td");
        const pctInput = document.createElement("input");
        pctInput.type = "number"; pctInput.dataset.noSlider = ""; pctInput.min = "0"; pctInput.max = "100"; pctInput.step = "0.001";
        pctInput.className = "hot-saint-pct"; pctInput.value = weightPercent(row.weight);
        pctInput.oninput = () => {
            let percent = Number(pctInput.value);
            if (!Number.isFinite(percent)) percent = 0;
            percent = Math.max(0, Math.min(100, percent));
            row.weight = Math.round(percent * 1000);
            saintDraft.dirty = true; updateSaintTotal();
        };
        pctTd.append(pctInput);
        const actionTd = node("td");
        actionTd.append(button("移除", "secondary", () => {
            const rows = saintDraft.pools[pool.id];
            rows.splice(index, 1);
            saintDraft.dirty = true;
            renderSaint();
        }));
        tr.append(idTd, nameTd, countTd, pctTd, actionTd);
        return tr;
    }
    function renderSaintOverrides() {
        const body = byId("hot-saint-overrides"), empty = byId("hot-saint-empty");
        if (!body) return;
        body.replaceChildren();
        const rows = state.luckyBoxOverrides || [];
        for (const row of rows) {
            const tr = node("tr");
            tr.append(node("td", null, scopeLabel(row.scopeType || "global", row.scopeId || "")));
            const box = ((saintCatalog && saintCatalog.boxes) || []).find(b => Number(b.boxItemId) === Number(row.boxItemId));
            tr.append(node("td", "num", (box && box.name ? box.name : "圣者遗物箱") + " #" + row.boxItemId));
            const pools = row.pools || [];
            const itemCount = pools.reduce((sum, p) => sum + ((p.entries || []).length), 0);
            const limited = pools.find(p => Number(p.pool) === 5);
            const limitedWeight = ((limited && limited.entries) || []).reduce((sum, e) => sum + Number(e.weight || 0), 0);
            const gradeText = Array.isArray(row.grades) && row.grades.length === 4
                ? ("奖池 B " + weightPercent(row.grades[0]) + "% / A " + weightPercent(row.grades[1]) + "% / S " + weightPercent(row.grades[2]) + "% / SS " + weightPercent(row.grades[3]) + "%")
                : "原版奖池概率";
            tr.append(node("td", null, gradeText + " · 限定 " + weightPercent(row.limitedWeight || 0) + "% · " + pools.length + " 个奖池 · " + itemCount + " 条道具"));
            const td = node("td");
            td.append(button("载入", "secondary", () => {
                writeScope("hot-saint", row.scopeType || "global", row.scopeId || "");
                saintBoxId = Number(row.boxItemId);
                saintDraft = null;
                buildSaintDraft(false);
                renderSaint();
            }));
            td.append(button("删除", "secondary", () => saintClearScope(row.scopeType || "global", row.scopeId || "", row.boxItemId)));
            tr.append(td);
            body.append(tr);
        }
        if (empty) empty.hidden = rows.length > 0;
    }
    function renderSaint() {
        const boxSelect = byId("hot-saint-box");
        if (!boxSelect || !boxSelect.isConnected) return;
        const boxes = (saintCatalog && saintCatalog.boxes) || [];
        const poolNav = byId("hot-saint-pools");
        const tbody = byId("hot-saint-rows");
        if (!boxes.length) {
            boxSelect.replaceChildren(new Option("暂无可用圣者遗物箱", ""));
            poolNav.replaceChildren(); tbody.replaceChildren();
            byId("hot-saint-meta").textContent = saintCatalog ? "当前客户端没有可用的圣者遗物箱定义。" : "正在读取圣者遗物箱配置…";
            return;
        }
        if (!saintDraft) buildSaintDraft(false);
        const box = saintBox();
        if (!box) return;
        if (boxSelect.options.length !== boxes.length ||
            [...boxSelect.options].some((option, i) => Number(option.value) !== Number(boxes[i].boxItemId))) {
            boxSelect.replaceChildren(...boxes.map(row => new Option((row.name || ("物品 #" + row.boxItemId)) + "（#" + row.boxItemId + "）", String(row.boxItemId))));
        }
        boxSelect.value = String(box.boxItemId);
        const stateEl = byId("hot-saint-state");
        stateEl.textContent = saintDraft && saintDraft.overridden ? "该作用域已应用覆盖" : "使用 PVF 原版数值";
        stateEl.classList.toggle("is-ready", !!(saintDraft && saintDraft.overridden));
        const scope = readScope("hot-saint");
        byId("hot-saint-meta").textContent = "当前编辑作用域：" + scopeLabel(scope.scopeType, scope.scopeId) + "。十连保底：至少一件 A 级以上；能量上限 " + box.gaugeMaximum + "；十连多开自选格奖励 ×" + box.multiOpenMultiplier + "。奖池概率决定每抽落入 B / A / S / SS / 限定奖励的几率；各奖池内道具概率为该池内占比。";
        const gradeInputIds = ["hot-saint-grade-b", "hot-saint-grade-a", "hot-saint-grade-s", "hot-saint-grade-ss"];
        gradeInputIds.forEach((id, index) => { const input = byId(id); if (input) input.value = weightPercent(saintDraft.grades ? saintDraft.grades[index] : 0); });
        const limitedInput = byId("hot-saint-limited");
        if (limitedInput) limitedInput.value = weightPercent(saintDraft.limitedWeight || 0);
        updateSaintGradeTotal();
        poolNav.replaceChildren();
        for (const pool of box.pools) {
            const active = Number(pool.id) === Number(saintPoolId);
            const tab = node("button", "hot-saint-pool" + (active ? " active" : ""), pool.label);
            tab.type = "button"; tab.setAttribute("role", "tab"); tab.setAttribute("aria-selected", String(active));
            tab.onclick = () => { saintPoolId = Number(pool.id); renderSaint(); };
            poolNav.append(tab);
        }
        const pool = saintPool();
        const rows = (saintDraft.pools[pool.id] = saintDraft.pools[pool.id] || []);
        byId("hot-saint-pool-title").textContent = pool.label + (pool.kind === "limited" ? "（每抽按限定奖励概率触发，满能量必出；下列概率为池内占比）" : "（普通奖励池；下列概率为池内占比）");
        tbody.replaceChildren();
        rows.forEach((row, index) => tbody.append(saintRow(pool, row, index)));
        if (!rows.length) {
            const tr = node("tr");
            const td = node("td", "hot-empty", "该奖池暂无道具，请在下方添加。");
            td.colSpan = 5; tr.append(td); tbody.append(tr);
        }
        updateSaintTotal();
    }
    async function saintClearScope(scopeType, scopeId, boxItemId) {
        const reply = await saintMutate("/lucky-box/clear", { scopeType, scopeId, boxItemId: Number(boxItemId) });
        if (reply) {
            saintDraft = null;
            buildSaintDraft(false);
            renderSaint();
            renderSaintOverrides();
        }
    }
    wireScope("hot-saint", () => { saintDraft = null; buildSaintDraft(false); renderSaint(); });
    byId("hot-saint-box").onchange = () => {
        saintBoxId = Number(byId("hot-saint-box").value);
        saintDraft = null;
        buildSaintDraft(false);
        renderSaint();
    };
    byId("hot-saint-load").onclick = () => {
        const scope = readScope("hot-saint");
        if (scope.scopeType !== "global" && !scope.scopeId) { saintMessage("请填写账号名/UID 或角色 CID/角色名。", "error"); return; }
        saintDraft = null;
        buildSaintDraft(false);
        renderSaint();
        saintMessage("已读取 " + scopeLabel(scope.scopeType, scope.scopeId) + " 的圣者遗物箱奖励设置。", null);
    };
    byId("hot-saint-reset-editor").onclick = () => {
        if (!saintBox()) return;
        buildSaintDraft(true);
        saintMessage("已填回 PVF 原版数值；点击“保存奖励与概率”后才会生效。", null);
        renderSaint();
    };
    byId("hot-saint-clear").onclick = () => {
        const box = saintBox();
        if (!box) return;
        const scope = readScope("hot-saint");
        if (scope.scopeType !== "global" && !scope.scopeId) { saintMessage("请先填写要删除覆盖的账号或角色。", "error"); return; }
        saintClearScope(scope.scopeType, scope.scopeId, box.boxItemId);
    };
    byId("hot-saint-clear-all").onclick = async () => {
        const reply = await saintMutate("/lucky-box/clear", {});
        if (reply) {
            saintDraft = null;
            buildSaintDraft(false);
            renderSaint();
            renderSaintOverrides();
        }
    };
    byId("hot-saint-add-item").onclick = () => {
        if (!saintDraft) return;
        const pool = saintPool(); if (!pool) return;
        const idInput = byId("hot-saint-add-id"), countInput = byId("hot-saint-add-count");
        const itemId = Math.trunc(Number(idInput.value) || 0);
        const count = Math.max(1, Math.trunc(Number(countInput.value) || 1));
        if (itemId < 1) { saintMessage("请输入有效的奖励道具 ID。", "error"); return; }
        const rows = saintDraft.pools[pool.id] = saintDraft.pools[pool.id] || [];
        if (rows.length >= 512) { saintMessage("单个奖池最多 512 条道具。", "error"); return; }
        rows.push({ itemId, count, weight: 0, name: "" });
        saintDraft.dirty = true;
        idInput.value = ""; countInput.value = "1";
        saintMessage("已添加道具 #" + itemId + "，请设置概率后保存。", null);
        renderSaint();
    };
    ["hot-saint-grade-b", "hot-saint-grade-a", "hot-saint-grade-s", "hot-saint-grade-ss"].forEach((id, index) => {
        const input = byId(id);
        if (!input) return;
        input.oninput = () => {
            if (!saintDraft) return;
            let percent = Number(input.value);
            if (!Number.isFinite(percent)) percent = 0;
            percent = Math.max(0, Math.min(100, percent));
            saintDraft.grades[index] = Math.round(percent * 1000);
            saintDraft.dirty = true;
            updateSaintGradeTotal();
        };
    });
    const limitedOddsInput = byId("hot-saint-limited");
    if (limitedOddsInput) limitedOddsInput.oninput = () => {
        if (!saintDraft) return;
        let percent = Number(limitedOddsInput.value);
        if (!Number.isFinite(percent)) percent = 0;
        percent = Math.max(0, Math.min(100, percent));
        saintDraft.limitedWeight = Math.round(percent * 1000);
        saintDraft.dirty = true;
    };
    byId("hot-saint-save").onclick = async () => {
        const box = saintBox();
        if (!box || !saintDraft) { saintMessage("请先等待圣者遗物箱数据读取完成。", "error"); return; }
        const scope = readScope("hot-saint");
        if (scope.scopeType !== "global" && !scope.scopeId) { saintMessage("非全局作用域须填写账号名/UID 或角色 CID/角色名。", "error"); return; }
        if (scope.scopeType === "character" && !/^\d+$/.test(scope.scopeId)) { saintMessage("角色作用域未找到对应角色，请填写有效 CID 或角色名。", "error"); return; }
        const pools = [];
        for (const pool of box.pools) {
            const rows = saintDraft.pools[pool.id] || [];
            if (!rows.length) { saintMessage(pool.label + " 至少需要一条奖励道具。", "error"); return; }
            for (const row of rows) {
                if (!Number.isInteger(row.itemId) || row.itemId < 1) { saintMessage(pool.label + " 存在无效的道具 ID。", "error"); return; }
                if (!Number.isInteger(row.count) || row.count < 1 || row.count > 1000000) { saintMessage(pool.label + " 的道具数量须为 1 至 1000000 的整数。", "error"); return; }
                if (!Number.isInteger(row.weight) || row.weight < 0 || row.weight > 100000) { saintMessage(pool.label + " 的概率须在 0% 至 100% 之间。", "error"); return; }
            }
            const total = rows.reduce((sum, row) => sum + row.weight, 0);
            if (total !== 100000) {
                saintMessage(pool.label + " 池内道具概率合计须等于 100%（当前 " + weightPercent(total) + "%）。", "error"); return;
            }
            pools.push({ pool: Number(pool.id), entries: rows.map(row => ({ itemId: row.itemId, count: row.count, weight: row.weight })) });
        }
        const grades = (saintDraft.grades || []).map(Number);
        if (grades.length !== 4 || grades.some(weight => !Number.isInteger(weight) || weight < 0 || weight > 100000)) {
            saintMessage("B / A / S / SS 级奖池概率须在 0% 至 100% 之间。", "error"); return;
        }
        const gradeTotal = grades.reduce((sum, weight) => sum + weight, 0);
        if (gradeTotal !== 100000) {
            saintMessage("B / A / S / SS 级奖池概率合计须等于 100%（当前 " + weightPercent(gradeTotal) + "%）。", "error"); return;
        }
        if (grades[1] + grades[2] + grades[3] <= 0) {
            saintMessage("A / S / SS 级奖池概率合计须大于 0%（十连保底至少需要一件 A 级以上奖励）。", "error"); return;
        }
        const limitedWeight = Number(saintDraft.limitedWeight || 0);
        if (!Number.isInteger(limitedWeight) || limitedWeight < 1 || limitedWeight > 100000) {
            saintMessage("限定奖励概率须在 0.001% 至 100% 之间。", "error"); return;
        }
        const reply = await saintMutate("/lucky-box", { scopeType: scope.scopeType, scopeId: scope.scopeId, boxItemId: Number(box.boxItemId), pools, grades, limitedWeight });
        if (reply) {
            saintDraft = null;
            buildSaintDraft(false);
            renderSaint();
            renderSaintOverrides();
            saintMessage(reply.message || "圣者遗物箱奖励已保存。", "ok");
        }
    };

    // ---- 通用 ----
    async function mutate(path, body) {
        if (busy) return;
        busy = true;
        try {
            const reply = await call(path, body);
            if (reply.state) applyState(reply.state);
            setStatus(reply.message || "已保存并生效。", "ok");
            context.toast(reply.message || "已保存并生效。");
            return reply;
        } catch (error) {
            setStatus(error.message || "操作失败", "error");
            context.toast(error.message || "操作失败", true, "未保存");
            return null;
        } finally { busy = false; }
    }
    async function loadState(force) {
        if (busy) return;
        if (loaded && !force) return;
        busy = true; setStatus("读取中…");
        try {
            const [reply] = await Promise.all([call(""), loadAccountCache()]);
            applyState(reply.state || reply);
            if (!loaded && state.wisdomBase) fillAbyssRow(wisdomDefaults());
            loaded = true;
            setStatus("已读取当前热更新设置，保存后 1 秒内生效。", "ok");
            fillCurrentEpicCharacter();
        } catch (error) {
            setStatus(error.message || "读取失败", "error");
        } finally { busy = false; }
    }

    for (const tab of panel.querySelectorAll(".hot-tab")) {
        tab.onclick = () => {
            for (const other of panel.querySelectorAll(".hot-tab")) {
                const active = other === tab;
                other.classList.toggle("active", active);
                other.setAttribute("aria-selected", String(active));
            }
            for (const card of panel.querySelectorAll("[data-hot-panel]")) card.hidden = card.dataset.hotPanel !== tab.dataset.hotTab;
            if (tab.dataset.hotTab === "saint") { if (!saintCatalog) loadSaintCatalog(); else { if (!saintDraft) buildSaintDraft(false); renderSaint(); renderSaintOverrides(); } }
            loadState(false);
        };
    }
    const navButton = document.querySelector('.tool-navigation [data-tab="hot-update"], [data-tab="hot-update"]');
    if (navButton) navButton.addEventListener("click", () => loadState(false));
    byId("hot-refresh").onclick = () => {
        loadState(true);
        if (panel.querySelector('.hot-tab[data-hot-tab="saint"]')?.classList.contains("active")) loadSaintCatalog(false);
    };
    document.addEventListener("dnf100:character-selected", fillCurrentEpicCharacter);
    document.addEventListener("dnf100:characters-updated", () => { if (!loaded) return; renderSell(); renderUpgrade(); renderAbyss(); renderSaintOverrides(); if (saintDraft) renderSaint(); });
    renderSaint();
    updateAbyssSum();
    loadState(false);
})();
