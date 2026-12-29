"use strict";
(() => {
    const panel = document.querySelector('[data-panel="mercenary"]');
    if (!panel) return;
    const {el} = window.GmUI;
    const at = id => document.getElementById("mercenary-"+id);
    const time = date => date ? new Date(date).toLocaleString("zh-CN") : "—";
    const labels = new Map(), pending = new Map();
    const roleKey = who => who && JSON.stringify([who.id,who.accountId,who.cid]);
    let request = 0, loading = null;

    // 讨伐奖励的名称不影响队伍、职业和次数。先显示记录，名称到达时只补对应单元格。
    function reward(id,count,ticket) {
        const cell = el("span","",id ? (labels.get(id)||"#"+id)+" × "+count : "—");
        if (!id || labels.has(id)) return cell;
        if (!pending.has(id)) {
            pending.set(id,api("items/"+id).then(item=>{
                if (item.name) labels.set(id,item.name);
            }).catch(()=>{}).finally(()=>pending.delete(id)));
        }
        pending.get(id).then(()=>{
            if (request===ticket && labels.has(id)) cell.textContent=labels.get(id)+" × "+count;
        });
        return cell;
    }
    function records(id,rows,hint="—") {
        const host=at(id);
        GmUI.setRows(host,rows,hint);
        host.dataset.count=rows.length;
    }

    function clear(text) {
        at("message").textContent=text;
        at("counters").replaceChildren();
        at("records").replaceChildren();
        records("roles",[]); records("runs",[]); records("parties",[]);
    }
    function draw(data,ticket,who) {
        const names = new Map();
        for (const role of window.DNF100GMContext.getCharacters()) {
            if (role.accountId===who.accountId) names.set(String(role.cid??role.id),role.name);
        }
        const members=new Map();
        const memberList=ids=>ids.map(id=>members.get(id)||"佣兵 "+id).join("、");
        at("message").textContent=data.online?"账号在线，保存后同步。":"";
        const totals=[["佣兵数",data.roles.length],["招募胶囊",data.capsules],["金币招募次数",data.goldRecruits],
            ["免费招募",data.freeRecruit?"可用":"不可用"],["当前地区",data.selectedRegion],["周次",data.week]];
        at("counters").replaceChildren(...totals.map(([name,value])=>{
            const group=el("div");
            group.append(el("dt","",name),el("dd","",value));
            return group;
        }));
        records("roles",data.roles.map(member=>{
            const id=member.characterId??member.character;
            const label=!id||id==="0" ? "招募佣兵"+(member.template==null?"":" #"+member.template) :
                names.get(String(id))||"角色 "+id;
            members.set(member.id,label+"（"+member.id+"）");
            const job=(jobNames[member.job]??"职业 "+member.job)+(member.branch?" · 转职 "+member.branch:"");
            return [member.id,label,job,member.grade,Number(member.experience).toLocaleString("zh-CN"),
                member.claimedLevel,member.readyAt?time(member.readyAt):"随时",member.regroups];
        }),"这个账号还没有阿拉德佣兵。");
        records("runs",data.runs.map(run=>[run.region,run.dungeon,time(run.started),time(run.ends),memberList(run.members)||"—",
            reward(run.rewardItem,run.rewardCount,ticket),reward(run.bonusItem,run.bonusCount,ticket)]),"没有讨伐中的队伍。");
        records("parties",data.parties.map(team=>["第 "+(team.slot+1)+" 队",memberList(team.members)||"（空）"]),"没有编队。");
        const regions=[...new Set([...Object.keys(data.entrances||{}),...Object.keys(data.clears||{})])].sort((a,b)=>a-b);
        at("records").replaceChildren(...(regions.length ? regions.flatMap(area=>[el("dt","","地区 "+area),
            el("dd","","入场 "+(data.entrances?.[area]??0)+" 次 · 通关 "+(data.clears?.[area]??0)+" 次")]) :
            [el("dd","","还没有入场或通关记录。")]));
    }
    async function load() {
        const who=window.DNF100GMContext.getCharacter(), key=roleKey(who);
        if (loading && loading===key) return;
        const ticket=++request;
        loading=key;
        at("refresh").disabled=!!who;
        clear(who?"读取中…":"请先选择角色。");
        if (!who) return;
        try {
            const data=await api("characters/"+who.id+"/mercenary");
            if (request!==ticket || key!==roleKey(window.DNF100GMContext.getCharacter())) return;
            draw(data,ticket,who);
        } catch (error) {
            if (request===ticket) clear(error.notImplemented ? "未实现："+(window.GmCapabilities?.note("adventure.mercenary")||error.message) : error.message);
        } finally {
            if (request===ticket) { loading=null; at("refresh").disabled=false; }
        }
    }
    at("refresh").onclick=load;
    document.querySelector('[data-tab="mercenary"]').addEventListener("click",load);
    document.addEventListener("dnf100:character-selected",()=>{
        if (!panel.hidden) load();
        else { ++request; loading=null; }
    });
})();
