(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="account-manager"]');
    if (!panel) return;
    const {el, button, split, pager, setRows} = window.GmUI;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById("am-" + id);
    const detail = byId("list"), stats = byId("stats"), search = byId("search"), online = byId("online-only");
    const status = byId("status"), master = el("div","am-directory"), list = el("div","am-accounts");
    status.classList.add("gm-status");
    status.textContent = "";
    master.append(list);
    split(panel, master, detail);
    const pagination = pager(master, {label:"账号列表", size:10, onPage:offset => showPage(offset)});
    const fmt = value => value == null ? "—" : Number(value).toLocaleString("zh-CN");
    const accountKey = value => String(value.accountId ?? value.accountName);
    let roleOffset = 0, lastList, showRoles;
    const pages = pager(detail,{label:"账号角色",size:12,onPage:start=>showRoles?.(start)});
    let groups = [], matches = [], selectedAccount = null, offset = 0;

    // 账户和角色名册由 app.js / targets.js 维护。包括无角色账号，UID 和 CID 保留原字符串。
    function loadRoster() {
        const map = new Map();
        for (const account of accountInfo.values())
            map.set(accountKey(account), {account, roles:[]});
        const roster = context.getCharacters();
        for (const role of roster) {
            const key = accountKey(role);
            if (!map.has(key)) map.set(key, {account:role, roles:[]});
            map.get(key).roles.push(role);
        }
        groups = Array.from(map, ([key,group]) => ({
            ...group, key, online:group.roles.filter(role=>role.online).length,
            label:group.account.accountName || key,
        })).sort((a,b)=>Number(!!b.online)-Number(!!a.online) || a.label.localeCompare(b.label,"zh-CN"));
        const metrics = [
            ["账号总数",groups.length], ["角色总数",roster.length],
            ["在线角色",roster.filter(role=>role.online).length],
            ["账号点券合计",groups.reduce((sum,g)=>sum+Number(g.account.cera ?? 0),0)],
        ];
        stats.replaceChildren(...metrics.map(([name,value])=>{
            const card = el("div","am-stat");
            card.append(el("span","am-stat-label",name),el("strong","am-stat-value",fmt(value)));
            return card;
        }));
        filter();
    }
    function filter() {
        const term = search.value.trim().toLowerCase();
        matches = [];
        for (const group of groups) {
            const {account,roles} = group;
            const accountHit = !term || GmTarget.matches(account, term) ||
                ("账号 " + group.label + " 账号id " + account.accountId).toLowerCase().includes(term);
            const visible = roles.filter(role => (!online.checked || role.online) &&
                (accountHit || GmTarget.matches(role,term) ||
                    ("lv."+role.level+" "+role.id+" cid:"+(role.cid ?? role.id)).toLowerCase().includes(term)));
            if (visible.length || (accountHit && !online.checked)) matches.push({...group,visible});
        }
        status.textContent = term || online.checked ? "匹配 " + matches.length + " 个账号" : "";
        const role = context.getCharacter();
        const preferred = selectedAccount ?? (role && accountKey(role));
        const index = Math.max(0,matches.findIndex(g=>g.key===preferred));
        showPage(Math.floor(index / pagination.size)*pagination.size, matches[index]?.key);
    }
    function showPage(start, preferred) {
        offset = start;
        pagination.update(matches.length,offset);
        const page = matches.slice(offset,offset+pagination.size);
        list.replaceChildren(...page.map((group,index)=>{
            const caption = group.account.uid == null ? "ID "+group.key : "UID "+group.account.uid;
            const row = GmUI.directoryItem({prefix:"am", number:offset+index+1, name:group.label, caption,
                count:group.roles.length+" 人", title:group.label+" · "+caption+" · 在线 "+group.online+" 人",
                select:()=>showAccount(group)});
            row.dataset.account = group.key;
            row.setAttribute("aria-haspopup","menu");
            row.oncontextmenu = event=>GmTargets.contextMenu(event,group.account);
            row.lastElementChild.classList.toggle("online",group.online>0);
            return row;
        }));
        showAccount(page.find(g=>g.key===preferred) || page[0]);
    }
    function showAccount(group) {
        showRoles = null;
        detail.replaceChildren();
        if (!group) {
            detail.append(el("p","am-empty",groups.length?"没有匹配的账号或角色":"暂无账号"));
            return;
        }
        selectedAccount = group.key;
        for (const row of list.children) row.setAttribute("aria-pressed",String(row.dataset.account===group.key));
        const {account,roles,visible} = group;
        const head = el("div","am-owner"), title = el("div","am-identity");
        title.append(el("h3","",group.label),el("span","am-count",roles.length+" 个角色 · 在线 "+group.online));
        const copy = button("复制账号名",()=>GmTargets.copy(account.accountName,"账号名"),"secondary am-mini");
        copy.disabled = !account.accountName;
        const manage = button("管理账号",event=>GmTargets.contextMenu(event,account),"secondary am-mini");
        manage.setAttribute("aria-haspopup","menu");
        head.append(title,copy,manage);
        const meta = el("div","am-meta");
        for (const [label,value] of [["账号 ID",account.accountId],["UID",account.uid],
            ["点券",fmt(account.cera)],["资产版本",account.assetRevision],["冒险团",account.adventure?.name &&
                (account.adventure.name + (account.adventure.level ? " Lv." + account.adventure.level : ""))]]) {
            if (value != null && value !== "") meta.append(el("span","am-tag",label+" "+value));
        }
        detail.append(head,meta);
        if (!visible.length) {
            detail.append(el("p","am-empty",roles.length?"当前筛选下没有角色":"该账号下暂无角色"));
            return;
        }
        const fields = ["角色","职业 / 等级","金币","复活币","经验","存档版本","操作"];
        const wrap = el("div","am-table-wrap"), grid = GmUI.grid(fields,"am-table");
        grid.dataset.cards = "";
        grid.dataset.widths = "48|auto|122|92|64|96|78|216";
        const current = context.getCharacter();
        wrap.append(grid);
        detail.append(wrap,pages.bar);
        showRoles = renderRoles;
        const identity = JSON.stringify([group.key, current?.id, search.value, online.checked]);
        if (identity !== lastList || roleOffset >= visible.length) {
            lastList = identity;
            const index = Math.max(0,visible.findIndex(role=>role.id===current?.id));
            roleOffset = Math.floor(index/pages.size)*pages.size;
        }
        renderRoles(roleOffset);
        function renderRoles(start) {
            roleOffset = start;
            pages.update(visible.length,start);
            setRows(grid,visible.slice(start,start+pages.size).map(role=>{
                const active = role.id===current?.id;
                const face = el("span","am-avatar"), label = el("div","am-name");
                face.style.backgroundPosition = GmTargets.portraitPosition(role);
                const id = role.cid ?? role.id;
                label.append(el("strong","",role.name || "角色 "+role.id),el("small","", (role.cid==null?"ID ":"CID ")+id));
                const identity = el("div","am-player");
                identity.append(face,label);
                const job = [el("span","",characterJob(role)+" · Lv."+role.level),
                    el("small","am-state"+(role.online?" online":""),role.online?"在线":"离线")];
                const actions = el("div","am-actions");
                const pick = button(active?"当前角色":"选择",async()=>{
                    await context.selectCharacter(role.id);
                    if (context.getCharacter()?.id===role.id) context.toast("已选择角色："+role.name);
                },"secondary am-mini");
                pick.disabled = active;
                const menu = button("更多",event=>GmTargets.contextMenu(event,account,role),"secondary am-mini");
                menu.setAttribute("aria-haspopup","menu");
                menu.setAttribute("aria-label",role.name+" 更多操作");
                const idLabel = role.cid==null?"角色 ID":"CID";
                actions.append(pick,button("复制 "+idLabel,()=>GmTargets.copy(id,idLabel),"secondary am-mini"),menu);
                return {
                    className:active?"is-selected":"",
                    oncontextmenu:event=>GmTargets.contextMenu(event,account,role),
                    cells:[identity,job,fmt(role.gold),fmt(role.coin),fmt(role.experience),role.revision??"—",actions]
                };
            }));
        }
    }
    search.oninput = online.onchange = filter;
    byId("refresh").onclick = ()=>GmTargets.reload();
    detail.addEventListener("gm:locate-account",()=>{
        const current = context.getCharacter();
        if (!current) return;
        search.value = "";
        online.checked = false;
        lastList = null;
        selectedAccount = accountKey(current);
        filter();
        requestAnimationFrame(()=>detail.querySelector(".is-selected")?.scrollIntoView({block:"nearest"}));
    });
    document.querySelector('[data-tab="account-manager"]').addEventListener("click", loadRoster);
    document.addEventListener("dnf100:characters-updated",()=>{if (!panel.hidden) loadRoster();});
})();
