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
    const {el:node, setRows, pager, button, singleFlight} = GmUI;
    const read = singleFlight(path => context.api(path));
    const ranking = byId("iq-ranking");
    const grid = GmUI.grid(["物品名称","物品 ID","持有角色","背包","角色仓库","穿戴","账号金库","邮件","合计 ↓"], "iq-rank-table");
    grid.dataset.cards = "";
    grid.dataset.widths = "48|auto|104|84|72|84|64|84|64|84";
    ranking.append(grid);
    const rankPager = pager(ranking, {label:"物品排行",size:5,onPage:offset => rank(offset)});
    let mode = "ranking", rankOffset = 0, keyword = "", sequence = 0, loadedAt = 0;
    let offsets = {}, activeId, matches;
    const detailPages = [
        [charsBody,"characters","characterOffset","持有角色"],
        [vaultBody,"accounts","accountOffset","账号金库"],
        [mailsBody,"mails","mailOffset","邮件附件"],
        [goldAccounts,"accounts","accountOffset","账号金币"],
        [goldCharacters,"characters","characterOffset","角色金币"]
    ].map(([body,field,key,label])=>({
        field,key,body,
        pager:pager(body.closest(".iq-table-wrap"),{label,size:6,onPage:value=>details({...offsets,[key]:value})})
    }));
    function fmt(value) {
        return Number(value || 0).toLocaleString("zh-CN");
    }
    function setStatus(text, kind) {
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    const num = content => ({className:"num",content});
    const muted = content => ({className:"iq-muted",content});
    const nameCell = content => ({className:"iq-name",content});
    function countCell(count, slots) {
        const nodes = [node("strong","",fmt(count))];
        if (Array.isArray(slots) && slots.length) nodes.push(node("span","iq-slot","槽位 "+slots.join(", ")));
        return num(nodes);
    }
    function sumItem(label, value) {
        const wrap = node("span", "iq-sum-item");
        wrap.append(node("span", null, label), node("strong", null, fmt(value)));
        return wrap;
    }
    function renderMatches(res, selectedId) {
        matchesEl.replaceChildren();
        const list = Array.isArray(res.matches) ? res.matches : [];
        if (!list.length) { matchesEl.hidden = true; return; }
        matchesEl.hidden = false;
        matchesEl.append(node("span", null, "匹配到多个物品，点击切换："));
        for (const match of list) {
            const btn = node("button", "iq-match" + (Number(match.id) === Number(selectedId) ? " active" : ""));
            const label = node("span", null, match.name);
            const icon = createItemIcon(match.id, match.rarity, label);
            icon.tabIndex = -1;
            btn.append(icon, label, " #" + match.id);
            btn.type = "button";
            btn.onclick = () => { activeId=match.id; resultEl.hidden=true; details(); };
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
        if (meta) {
            const info = node("span", "iq-sum-meta", meta);
            info.title = meta;
            summaryEl.append(info);
        }
        renderMatches({matches}, item.id);

        setRows(charsBody,(res.characters||[]).map(row=>{
            const dot = node("span","iq-dot" + (row.online ? " online" : ""));
            dot.title = row.online ? "在线" : "离线";
            return [nameCell([dot,node("span","",row.name||"")]),num(String(row.cid??"—")),muted(row.accountName||""),
                num(row.uid||row.accountId||""),num(row.level||"—"),countCell(row.bag,row.bagSlots),
                countCell(row.storage,row.storageSlots),countCell(row.equipped,row.equippedSlots),num(fmt(row.total))];
        }),noChars.textContent);
        setRows(vaultBody,(res.accountVault||[]).map(row=>[nameCell(row.accountName||""),num(row.accountId||row.uid||""),
            row.sourceLabel||"",num(String(row.slot)),num(fmt(row.count))]),noVault.textContent);
        setRows(mailsBody,(res.mails||[]).map(row=>[num(String(row.mailId)),nameCell(row.accountName||""),
            row.characterName||"—",num(String(row.cid??"—")),num(fmt(row.count)),muted(row.expiresAt||"")]),noMails.textContent);
        setStatus("", null);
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
        setRows(goldAccounts,(res.accounts||[]).map(row=>[nameCell(row.accountName||""),num(row.accountId||row.uid||""),
            num(row.characters||0),num(fmt(row.bagGold)),num(fmt(row.vaultGold)),num(fmt(row.mailGold)),num(fmt(row.total))]),
            "暂无金币数据。");
        setRows(goldCharacters,(res.characters||[]).map(row=>[nameCell(row.name||""),num(String(row.cid??"—")),
            muted(row.accountName||""),num(fmt(row.gold))]),"暂无角色金币数据。");
        setStatus("", null);
    }
    function failure(error) {
        loadedAt = 0;
        setStatus(error.message || "查询失败。", "error");
    }
    async function details(next = {}, refresh = false) {
        const ticket = ++sequence, gold = mode === "gold";
        const params = new URLSearchParams(next);
        if (!gold) params.set("q", activeId ?? keyword);
        params.set("limit", "6");
        if (refresh) params.set("refresh", "1");
        if (activeId == null || (gold ? goldEl.hidden : resultEl.hidden)) {
            goldEl.hidden = resultEl.hidden = true;
        }
        setStatus("查询中…");
        try {
            const res = await read((gold ? "item-query/gold?" : "item-query?") + params);
            if (ticket !== sequence) return;
            offsets = next;
            for (const part of gold ? detailPages.slice(3) : detailPages.slice(0,3)) {
                const count = res.counts?.[part.field] ?? res[!gold && part.field==="accounts" ? "accountVault" : part.field]?.length ?? 0;
                if (next[part.key] && next[part.key] >= count) return details({...next,[part.key]:0});
                part.pager.update(count,next[part.key]);
            }
            if (gold) renderGold(res);
            else {
                if (activeId == null) matches = res.matches;
                activeId = res.item.id;
                renderItem(res);
            }
            loadedAt = Date.now();
        } catch (error) { if (ticket === sequence) failure(error); }
    }
    let rankRows = [];
    // 下方各明细独立翻页，只有排行或当前物品变化才更新上表。
    function paintRank() {
        setRows(grid,rankRows.map(row=>({...row,
            attrs:{"aria-selected":String(String(row.dataset.id)===String(activeId))}})));
    }
    async function rank(offset = 0, refresh = false) {
        mode = "ranking";
        keyword = inputEl.value = "";
        matches = null;
        activeId = null;
        const ticket = ++sequence;
        goldEl.hidden = resultEl.hidden = true;
        setStatus("读取全服排行…");
        try {
            const res = await read("item-query/ranking?limit="+rankPager.size+"&offset="+offset+(refresh?"&refresh=1":""));
            if (ticket !== sequence) return;
            if (offset && offset >= res.total) return rank();
            rankRows = (res.items || []).map(item => {
                const name = node("span","",item.name);
                const choose = () => {
                    if (activeId !== item.id) {
                        activeId = item.id;
                        paintRank();
                    }
                    resultEl.hidden = true;
                    details();
                };
                const link = button("",choose,"iq-open");
                link.append(createItemIcon(item.id,item.rarity,name),name);
                return {dataset:{id:item.id},onclick:event=>{if (!link.contains(event.target)) choose();},
                    cells:[link,muted(item.id),...["characters","bag","storage","equipped","accountVault","mail","total"]
                        .map(field=>num(fmt(item[field])))]};
            });
            rankOffset = offset;
            rankPager.update(res.total || 0,offset);
            ranking.hidden = !rankRows.length;
            activeId = res.items?.[0]?.id ?? null;
            paintRank();
            loadedAt = Date.now();
            if (!rankRows.length) return setStatus("暂无持有记录");
            return details({},refresh);
        } catch (error) {
            if (ticket === sequence) { ranking.hidden = true; failure(error); }
        }
    }
    function search(gold = false, refresh = false) {
        keyword = inputEl.value.trim();
        if (!gold && !keyword) return rank(0,refresh);
        mode = gold ? "gold" : "item";
        matches = activeId = null;
        ranking.hidden = true;
        return details({},refresh);
    }
    function reload(refresh) {
        if (mode === "ranking") return rank(rankOffset,refresh);
        return details(offsets,refresh);
    }
    function open() {
        if (!loadedAt || Date.now()-loadedAt>20000) reload(false);
    }
    byId("iq-search").onclick = () => search();
    byId("iq-gold").onclick = () => search(true);
    byId("iq-clear").onclick = () => rank();
    byId("iq-reload").onclick = () => reload(true);
    inputEl.onkeydown = event => { if (event.key === "Enter") { event.preventDefault(); search(); } };
    document.querySelector('[data-tab="item-query"]').addEventListener("click",open);
    if (!panel.hidden) open();
})();
