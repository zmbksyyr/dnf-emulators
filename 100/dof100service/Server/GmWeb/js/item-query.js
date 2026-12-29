(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="item-query"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const inputEl = byId("iq-query");
    const statusEl = byId("iq-status");
    const resultEl = byId("iq-result");
    const goldEl = byId("iq-gold-result");
    const summaryEl = byId("iq-summary");
    const matchesEl = byId("iq-matches");
    const charsBody = byId("iq-characters");
    const vaultBody = byId("iq-vault");
    const mailsBody = byId("iq-mails");
    const noChars = byId("iq-no-chars");
    const noVault = byId("iq-no-vault");
    const noMails = byId("iq-no-mails");
    const goldSummary = byId("iq-gold-summary");
    const goldAccounts = byId("iq-gold-accounts");
    const goldCharacters = byId("iq-gold-characters");
    let busy = false;

    function node(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text != null) el.textContent = text;
        return el;
    }
    function fmt(value) {
        return Number(value || 0).toLocaleString("zh-CN");
    }
    function setStatus(text, kind) {
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    function emptyRow(body, colspan, text) {
        const tr = node("tr");
        const td = node("td", "iq-empty", text);
        td.colSpan = colspan;
        tr.append(td);
        body.append(tr);
    }
    function slotHint(slots) {
        return Array.isArray(slots) && slots.length ? node("span", "iq-slot", "槽位 " + slots.join(", ")) : null;
    }
    function countTd(count, slots) {
        const td = node("td", "num");
        td.append(node("strong", null, fmt(count)));
        const hint = slotHint(slots);
        if (hint) td.append(hint);
        return td;
    }
    function sumItem(label, value) {
        const wrap = node("span", "iq-sum-item");
        wrap.append(node("span", null, label), node("strong", null, fmt(value)));
        return wrap;
    }
    function renderMatches(res, activeId) {
        matchesEl.replaceChildren();
        const list = Array.isArray(res.matches) ? res.matches : [];
        if (!list.length) { matchesEl.hidden = true; return; }
        matchesEl.hidden = false;
        matchesEl.append(node("span", null, "匹配到多个物品，点击切换："));
        for (const match of list) {
            const btn = node("button", "iq-match" + (Number(match.id) === Number(activeId) ? " active" : ""));
            const label = node("span", null, match.name);
            const icon = createItemIcon(match.id, match.rarity, label);
            icon.tabIndex = -1;
            btn.append(icon, label, " #" + match.id);
            btn.type = "button";
            btn.onclick = () => { if (!busy) search(String(match.id), true); };
            matchesEl.append(btn);
        }
    }
    function renderItem(res) {
        goldEl.hidden = true;
        resultEl.hidden = false;
        const item = res.item || {}, summary = res.summary || {};
        summaryEl.className = "iq-summary";
        summaryEl.replaceChildren();
        const head = node("span", "iq-sum-item");
        const name = node("strong", null, item.name || ("物品 #" + item.id));
        head.append(createItemIcon(item.id, item.rarity, name), name, node("span", "iq-sum-meta", "ID " + item.id));
        summaryEl.append(head);
        summaryEl.append(
            sumItem("持有角色", summary.characters),
            sumItem("背包", summary.bag),
            sumItem("角色仓库", summary.storage),
            sumItem("穿戴装备", summary.equipped),
            sumItem("账号金库", summary.accountVault),
            sumItem("邮件附件", summary.mail),
            sumItem("合计", summary.total)
        );
        const meta = [item.kind, item.type, item.rarityName, item.level ? ("Lv." + item.level) : "", item.path].filter(Boolean).join(" · ");
        if (meta) summaryEl.append(node("span", "iq-sum-meta", "类型：" + meta));
        renderMatches(res, item.id);

        charsBody.replaceChildren();
        const characters = Array.isArray(res.characters) ? res.characters : [];
        for (const row of characters) {
            const tr = node("tr");
            const nameTd = node("td", "iq-name");
            const dot = node("span", "iq-dot" + (row.online ? " online" : ""));
            dot.title = row.online ? "在线" : "离线";
            nameTd.append(dot, document.createTextNode(row.name || ""));
            tr.append(nameTd, node("td", "num", String(row.cid ?? "—")), node("td", "iq-muted", row.accountName || ""),
                node("td", "num", row.uid || row.accountId || ""), node("td", "num", row.level ? String(row.level) : "—"),
                countTd(row.bag, row.bagSlots), countTd(row.storage, row.storageSlots), countTd(row.equipped, row.equippedSlots),
                node("td", "num", fmt(row.total)));
            charsBody.append(tr);
        }
        noChars.hidden = characters.length > 0;

        vaultBody.replaceChildren();
        const vault = Array.isArray(res.accountVault) ? res.accountVault : [];
        for (const row of vault) {
            const tr = node("tr");
            tr.append(node("td", "iq-name", row.accountName || ""), node("td", "num", row.accountId || row.uid || ""),
                node("td", null, row.sourceLabel || ""), node("td", "num", String(row.slot)),
                node("td", "num", fmt(row.count)));
            vaultBody.append(tr);
        }
        noVault.hidden = vault.length > 0;

        mailsBody.replaceChildren();
        const mails = Array.isArray(res.mails) ? res.mails : [];
        for (const row of mails) {
            const tr = node("tr");
            tr.append(node("td", "num", String(row.mailId)), node("td", "iq-name", row.accountName || ""),
                node("td", null, row.characterName || "—"), node("td", "num", String(row.cid ?? "—")),
                node("td", "num", fmt(row.count)), node("td", "iq-muted", row.expiresAt || ""));
            mailsBody.append(tr);
        }
        noMails.hidden = mails.length > 0;
        setStatus("已查询 " + (item.name || ("#" + item.id)) + "：持有角色 " + characters.length + " 个，合计 " + fmt(summary.total) + " 件。", "ok");
    }
    function renderGold(res) {
        resultEl.hidden = true;
        goldEl.hidden = false;
        const totals = res.totals || {};
        goldSummary.className = "iq-summary is-gold";
        goldSummary.replaceChildren();
        goldSummary.append(
            node("strong", null, "全服金币"),
            sumItem("背包金币", totals.bagGold),
            sumItem("账号金库金币", totals.vaultGold),
            sumItem("邮件金币", totals.mailGold),
            sumItem("合计", totals.total)
        );
        const accounts = Array.isArray(res.accounts) ? res.accounts : [];
        goldAccounts.replaceChildren();
        if (!accounts.length) emptyRow(goldAccounts, 7, "暂无金币数据。");
        for (const row of accounts) {
            const tr = node("tr");
            tr.append(node("td", "iq-name", row.accountName || ""), node("td", "num", row.accountId || row.uid || ""),
                node("td", "num", String(row.characters || 0)), node("td", "num", fmt(row.bagGold)),
                node("td", "num", fmt(row.vaultGold)), node("td", "num", fmt(row.mailGold)),
                node("td", "num", fmt(row.total)));
            goldAccounts.append(tr);
        }
        const characters = Array.isArray(res.characters) ? res.characters : [];
        goldCharacters.replaceChildren();
        if (!characters.length) emptyRow(goldCharacters, 4, "暂无角色金币数据。");
        for (const row of characters) {
            const tr = node("tr");
            tr.append(node("td", "iq-name", row.name || ""), node("td", "num", String(row.cid ?? "—")),
                node("td", "iq-muted", row.accountName || ""), node("td", "num", fmt(row.gold)));
            goldCharacters.append(tr);
        }
        setStatus("已查询全服金币：合计 " + fmt(totals.total) + " 金币。", "ok");
    }
    async function search(text, keepStatus) {
        const q = String(text == null ? inputEl.value : text).trim();
        if (!q) { setStatus("请输入物品 ID 或名称。", "error"); return; }
        if (busy) return;
        busy = true;
        if (!keepStatus) setStatus("正在查询“" + q + "”…", null);
        try {
            const res = await context.api("item-query?q=" + encodeURIComponent(q));
            renderItem(res);
        } catch (error) {
            setStatus(error.message || "查询失败。", "error");
        } finally { busy = false; }
    }
    async function queryGold() {
        if (busy) return;
        busy = true;
        setStatus("正在查询全服金币…", null);
        try {
            const res = await context.api("item-query/gold");
            renderGold(res);
        } catch (error) {
            setStatus(error.message || "金币查询失败。", "error");
        } finally { busy = false; }
    }
    function clearAll() {
        inputEl.value = "";
        matchesEl.replaceChildren();
        matchesEl.hidden = true;
        resultEl.hidden = true;
        goldEl.hidden = true;
        setStatus("", null);
        inputEl.focus();
    }
    byId("iq-search").onclick = () => search(null, false);
    byId("iq-gold").onclick = () => queryGold();
    byId("iq-clear").onclick = () => clearAll();
    inputEl.onkeydown = event => { if (event.key === "Enter") { event.preventDefault(); search(null, false); } };
    if (!panel.hidden) inputEl.focus();
})();
