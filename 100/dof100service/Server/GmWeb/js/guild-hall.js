(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="guild-hall"]');
    if (!panel) return;
    const {el,button,split,pager} = window.GmUI;
    const context = window.DNF100GMContext;
    const byId = key => document.getElementById("gh-" + key);
    const body = byId("body"), empty = byId("empty"), status = byId("status");
    const reload = byId("reload"), finish = byId("finish-upgrade"), form = byId("form");
    const facility = body.querySelector('[data-gh-pane="facilities"]');
    const globalBar = document.getElementById("ghs-bar");
    const names = ["守护石","公会守护者","强化机","锻造炉","训练教官","炼金术师","魔法师","工程师"];
    const ranks = ["会长","副会长","优秀成员","普通成员","新进成员"];
    const fmt = n => Number(n ?? 0).toLocaleString("zh-CN");
    const when = time => new Date(time*1000).toLocaleString("zh-CN",{timeZone:"Asia/Shanghai",hour12:false});
    const left = el("div","gh-directory"), right = el("div","gh-inspector"), list = el("div","gh-list");
    const search = el("input"), tools = el("div","gm-tools gh-tools"), heading = el("div","gh-heading");
    const title = byId("title"), badge = byId("badge"), meta = byId("meta"), scope = byId("scope");
    const oldBar = byId("select").closest(".ec-toolbar");
    const oldHeading = title.closest("header");
    search.type = "search";
    search.id = "gh-search";
    search.placeholder = "公会、会长或 ID";
    search.setAttribute("aria-label","搜索公会、会长或 ID");
    reload.textContent = "刷新";
    reload.title = "刷新公会列表与详情";
    tools.append(search,reload);
    list.id = "gh-list";
    left.append(tools,list);
    const pagination = pager(left,{label:"公会列表",size:10,onPage:offset=>renderList(offset)});
    finish.textContent = "完成全部升级和生产";
    byId("facility").after(finish);
    heading.append(title,badge,meta,scope);
    body.prepend(heading);
    oldHeading.remove();
    globalBar.prepend(el("strong","","全服设置"));
    right.append(globalBar,status,empty,body);
    oldBar.remove();
    split(panel,left,right);
    const facilityActions = [];
    for (const [name,text] of [["facilities","设施与契约"],["member","成员与教官"],["ranking","排名点数"]]) {
        const head = body.querySelector('[data-gh-pane="'+name+'"] header');
        const description = head.querySelector("p.hint");
        head.querySelector("h3").textContent = text;
        const info = el("details","gh-info");
        info.append(el("summary","","说明"),description);
        head.append(info);
    }
    const fieldNames = {experience:"exp",publicFunds:"funds",guildCrystal:"crystal",guildPoints:"points",attendanceFunds:"attendance-funds"};
    let guilds = [], hall = null, requestedId = null, request = 0, reading = false, saving = false, polling = false, preview = false;
    const writable = () => {
        const state = context.getStatus();
        return hall && !saving && state.adminReady && !state.busy;
    };
    function controls() {
        const canEdit = writable();
        reload.disabled = saving || reading || context.getStatus().busy;
        byId("save").disabled = !canEdit;
        finish.disabled = !canEdit || !hall.runningUpgrades;
        list.inert = saving || context.getStatus().busy;
        byId("write-hint").textContent = hall && !context.getStatus().adminReady ? "当前服务只读" : "";
        for (const action of facilityActions) action.disabled = !canEdit;
    }
    function renderList(start) {
        const term = search.value.trim().toLowerCase();
        const filtered = guilds.filter(g=>[g.name,g.masterName,g.guildId].join(" ").toLowerCase().includes(term));
        const current = filtered.findIndex(g=>g.guildId===requestedId);
        const offset = start ?? Math.floor(Math.max(0,current)/pagination.size)*pagination.size;
        pagination.update(filtered.length,offset);
        list.replaceChildren(...filtered.slice(offset,offset+pagination.size).map((guild,i)=>{
            const row = GmUI.directoryItem({prefix:"gh",number:offset+i+1,name:guild.name,
                caption:"ID "+guild.guildId+" · Lv."+guild.level,count:guild.memberCount+" 人",
                title:guild.name+" · 会长 "+(guild.masterName || "—")+" · "+guild.grade+" 品阶",
                active:guild.guildId===requestedId,select:()=>{if (requestedId!==guild.guildId) load(guild.guildId);}});
            row.dataset.guildId = guild.guildId;
            return row;
        }));
        if (!filtered.length) list.append(el("p","hint",term?"无匹配公会":"暂无公会"));
    }
    search.oninput = ()=>renderList(0);
    function renderFacilities() {
        facilityActions.length = 0;
        GmUI.setRows(byId("npcs"),(hall.npcs || []).map(npc=>{

            const tasks = [], actions = el("div","gh-hurry");
            if (npc.upgrading) tasks.push("升级至 "+when(npc.upgradeEndUnix));
            for (const craft of npc.crafts || []) tasks.push((craft.owner || "")+" 生产至 "+when(craft.endUnix));
            // 存档预览的 finish-upgrade 只能一次完成全部设施，不提供按设施加速。
            if (tasks.length && !preview) {
                for (const [label,seconds] of [["立即完成",0],["快 1 小时",3600],["快 1 天",86400]])
                    actions.append(button(label,()=>hurry(npc.npcId,seconds)));
            }
            if (npc.isContract && npc.contractEndUnix>0) tasks.push("契约至 "+when(npc.contractEndUnix));
            facilityActions.push(...actions.children);
            return [names[npc.npcId-400001060] || "设施",npc.npcId,"Lv."+npc.level,"Lv."+npc.maxLevel,
                npc.isContract?"契约":"常驻",tasks.join(" · ") || "空闲", actions.childElementCount?actions:"—"];
        }));

        finish.textContent = "完成全部升级和生产（"+hall.runningUpgrades+"）";
    }
    function render(selected) {
        hall = selected;
        requestedId = hall?.guildId;
        status.textContent = "";
        body.hidden = !hall;
        empty.hidden = !!hall;
        if (!hall) {
            byId("empty-text").textContent = guilds.length ? "请选择公会。" : "暂无公会";
            renderList();
            controls();
            return;
        }
        const entry = guilds.find(g=>g.guildId===hall.guildId);
        if (entry) Object.assign(entry,{level:hall.level,grade:hall.grade,memberCount:hall.memberCount});
        renderList();
        title.textContent = hall.name;
        badge.textContent = hall.grade+" 品阶 · Lv."+hall.level;
        meta.textContent = "ID "+hall.guildId+" · 会长 "+(entry?.masterName || "—")+" · "+hall.memberCount+" 名成员";
        scope.textContent = "今日经验 "+fmt(hall.todayExperience)+" · 仓库 "+hall.storageCapacity+" 格";
        for (const [key,id] of Object.entries(fieldNames)) byId(id).value = hall[key] ?? 0;
        byId("attendance-funds").closest("label").hidden = hall.attendanceFunds==null;
        byId("exp").max = hall.maximumExperience;
        byId("crystal").max = hall.maximumCrystal;
        byId("exp-limit").textContent = "上限 "+fmt(hall.maximumExperience);
        byId("crystal-limit").textContent = "上限 "+fmt(hall.maximumCrystal);
        byId("clear-cooldown").checked = false;
        renderFacilities();
        GmUI.setRows(byId("members"),(hall.members || []).map(m=>[m.name||"角色 "+m.characterId,m.accountId,"Lv."+m.level,
            (ranks[m.rank]||"职位 "+m.rank)+(m.isRepresentative?"（代表）":""),fmt(m.contribution),
            fmt(m.weeklyContribution),fmt(m.monthlyContribution)]));

        controls();
        document.dispatchEvent(new CustomEvent("dnf100:guild-loaded",{detail:hall}));
    }
    async function load(id) {
        const ticket = ++request, actor = context.getCharacter()?.id;
        requestedId = id;
        reading = true;
        hall = null;
        body.hidden = empty.hidden = true;
        status.textContent = "正在读取公会…";
        document.dispatchEvent(new Event("dnf100:guild-loading"));
        controls();
        try {
            let data;
            try {
                data = await api("guild-hall"+(id?"?guildId="+id:actor?"?localId="+encodeURIComponent(actor):""));
            } catch (error) {
                if (id || !actor || error.reason!=="gm_guild_character_not_in_guild") throw error;
                data = await api("guild-hall");
            }
            if (ticket!==request) return;
            guilds = Array.isArray(data.guilds) ? data.guilds : [];
            preview = data.gameplayApplied === false;
            // 角色无所属公会时只展示目录，不能默认把第一条设为自动入会目标。
            render(data.selected);
        } catch (error) {
            if (ticket!==request) return;
            requestedId = null;
            body.hidden = true;
            status.textContent = error.message;
            renderList();
        } finally {
            if (ticket===request) {
                reading = false;
                controls();
                document.dispatchEvent(new CustomEvent("dnf100:guild-ready",{detail:hall?.guildId}));
            }
        }
    }
    // 只更新正在查看的设施表，避免轮询重建其他表单和重读补给背包。
    setInterval(async()=>{
        if (polling || panel.hidden || facility.hidden || document.hidden || !hall || saving || context.getStatus().busy) return;
        const current = hall;
        polling = true;
        try {
            const data = await api("guild-hall?guildId="+current.guildId);
            if (current!==hall || saving || facility.hidden || panel.hidden) return;
            current.npcs = data.selected.npcs;
            current.runningUpgrades = data.selected.runningUpgrades;
            renderFacilities();
            controls();
        } catch (error) { if (current===hall) status.textContent = error.message; }
        finally { polling = false; }
    },5000);
    async function save(route, payload) {
        const target = hall;
        saving = true;
        controls();
        try {
            const reply = await api(route,{guildId:target.guildId,...payload});
            if (target!==hall) return;
            // 保存与加速都返回本次变更后的大厅快照。
            render(reply.hall);
            message(reply.message || "公会「"+hall.name+"」已更新。");
        } catch (error) {
            if (target!==hall) return;
            message(error.message,"error");
            if (["gm_revision_changed","gm_guild_conflict","gm_guild_hall_changed"].includes(error.reason)) await load(target.guildId);
        } finally { saving = false; controls(); }
    }
    async function hurry(npcId, seconds) {
        if (!writable()) return;
        if (!npcId) {
            const target = hall, count = hall.runningUpgrades;
            if (!count || !await GmUI.confirm("立即完成公会「"+hall.name+"」全部 "+count+" 项升级和生产？")) return;
            if (target !== hall || !writable() || hall.runningUpgrades !== count) return;
        }
        return save("guild-hall/finish-upgrade",{npcId,seconds});
    }
    finish.onclick = ()=>hurry(0,0);
    form.onsubmit = event=>{
        event.preventDefault();
        if (!writable() || !form.reportValidity()) return;
        const clear = byId("clear-cooldown").checked;
        const payload = {characterId:clear?context.getCharacter()?.id:null,clearLeaveCooldown:clear};
        for (const [key,id] of Object.entries(fieldNames)) {
            payload[key] = byId(id).valueAsNumber;
            payload["expected"+key[0].toUpperCase()+key.slice(1)] = hall[key] ?? 0;
        }
        return save("guild-hall",payload);
    };
    reload.onclick = ()=>load(requestedId);
    document.querySelector('[data-tab="guild-hall"]').addEventListener("click",()=>{if (!reading && !saving) load(requestedId);});
    document.addEventListener("dnf100:character-selected",()=>{
        requestedId = hall = null;
        if (!panel.hidden) load(null);
        else { ++request; reading = false; }
    });
    document.addEventListener("dnf100:guild-edited",e=>{if (hall?.guildId===e.detail.guildId) render(e.detail);});
    document.addEventListener("dnf100:state-changed",controls);
    controls();
})();
