"use strict";(()=>{const w=document.querySelector('[data-panel="guild-hall"]');if(!w)return;const a=e=>document.getElementById(e),f=a("gh-select"),N=a("gh-reload"),L=a("gh-finish-upgrade"),m=a("gh-status"),S=a("gh-empty"),M=a("gh-empty-text"),_=a("gh-body"),R=a("gh-title"),T=a("gh-meta"),k=a("gh-badge"),q=a("gh-form"),b=a("gh-exp"),z=a("gh-exp-limit"),U=a("gh-funds"),v=a("gh-crystal"),H=a("gh-crystal-limit"),A=a("gh-points"),E=a("gh-clear-cooldown"),O=a("gh-save"),y=a("gh-write-hint"),B=a("gh-npcs"),D=a("gh-members"),K={400001060:"守护精灵（守护石）",400001061:"公会守护者",400001062:"公会强化机",400001063:"公会锻造炉",400001064:"训练教官",400001065:"公会炼金术师",400001066:"公会魔法师",400001067:"公会工程师"},Q={0:"会长",1:"副会长",2:"优秀成员",3:"普通成员",4:"新进成员"};let s=[],t=null,u=null,o=!1,x=null;const g=e=>Number(e??0).toLocaleString("zh-CN");function F(e){return!e||e<=0?"—":new Date(e*1e3).toLocaleString("zh-CN",{timeZone:"Asia/Shanghai",hour12:!1})}function i(e){const n=document.createElement("td");return n.textContent=e,n}function I(){return window.DNF100GMContext?.getCharacter?.()??null}function W(){return!1}function d(){const n=(window.DNF100GMContext?.getStatus?.()??{}).adminReady===!0,l=W(),r=!!t&&n&&!o&&!l;N.disabled=o,f.disabled=o||s.length===0,O.disabled=!r,L.disabled=!r||!(t?.runningUpgrades>0),E.disabled=o||!I(),t?n?l?y.textContent="当前公会有在线成员，请先返回选角或退出游戏后再修改。":y.textContent="保存后立即生效，在线成员的公会窗口会同步刷新。":y.textContent="本地服务未接入在线判断，暂不可保存。":y.textContent=""}function Z(){if(f.replaceChildren(),!s.length){const e=document.createElement("option");e.value="",e.textContent="当前存档暂无公会",f.append(e);return}if(!t)f.append(new Option("请选择公会","",true,true));for(const e of s){const n=document.createElement("option");n.value=String(e.guildId),n.textContent=`${e.name}（ID ${e.guildId} · ${e.grade}品 Lv.${e.level} · ${e.memberCount}人）`,n.selected=t&&e.guildId===t.guildId,f.append(n)}}function G(){if(Z(),!t){_.hidden=!0,S.hidden=!1,M.textContent=s.length?"当前角色未加入公会，请从上方下拉框选择一个公会查看或管理。":"当前存档暂无公会，请先在游戏内创建公会。",d();return}S.hidden=!0,_.hidden=!1,R.textContent=`${t.name}（公会 ID ${t.guildId}）`,T.textContent=`今日经验 ${g(t.todayExperience)} · 公会仓库 ${t.storageCapacity} 格 · 成员 ${t.memberCount} 人 · 进行中升级和生产 ${t.runningUpgrades} 项`,k.textContent=`${t.grade} 品阶 · Lv.${t.level}`,k.dataset.state=t.runningUpgrades>0?"active":"off",b.value=String(t.experience??0),b.max=String(t.maximumExperience??0),z.textContent=`（上限 ${g(t.maximumExperience)}）`,U.value=String(t.publicFunds??0),a("gh-attendance-funds").value=String(t.attendanceFunds??0),v.value=String(t.guildCrystal??0),v.max=String(t.maximumCrystal??0),H.textContent=`（上限 ${g(t.maximumCrystal)}）`,A.value=String(t.guildPoints??0),E.checked=!1,hallRows();D.replaceChildren();for(const e of t.members||[]){const n=document.createElement("tr"),l=(Q[e.rank]??`职位 ${e.rank}`)+(e.isRepresentative?"（代表）":"");n.append(i(e.name||`角色 ${e.characterId}`),i(String(e.accountId)),i(`Lv.${e.level}`),i(l),i(g(e.contribution)),i(g(e.weeklyContribution)),i(g(e.monthlyContribution))),D.append(n)}d();document.dispatchEvent(new CustomEvent("dnf100:guild-loaded",{detail:t}))}async function h(guildId=u) {
    const request=x=Symbol(), role=I(), cid=role?.cid??role?.id;
    m.textContent="正在读取公会数据…";
    t=null; _.hidden=true; S.hidden=true;
    document.dispatchEvent(new Event("dnf100:guild-loading"));
    d();
    try {
        let reply;
        if (guildId) reply=await api("guild-hall?guildId="+guildId);
        else if (cid) {
            try { reply=await api("guild-hall?characterId="+encodeURIComponent(cid)); }
            catch(error) {
                if (![400,404].includes(error.httpStatus)||error.reason!=="gm_guild_character_not_in_guild") throw error;
                reply=await api("guild-hall");
            }
        } else reply=await api("guild-hall");
        if (x!==request) return;
        s=Array.isArray(reply.guilds)?reply.guilds:[];
        // 未入会时只能由 GM 主动选择，不能把第一行公会当成当前角色所属公会。
        t=reply.selected??null;
        u=t?.guildId??null;
        G();
        m.textContent=t?"已读取「"+t.name+"」（全服共 "+s.length+" 个公会）":"全服共 "+s.length+" 个公会";
    } catch(error) {
        if (x!==request) return;
        t=null; s=[]; G();
        m.textContent=error.notImplemented?"未实现："+error.message:error.message;
    } finally { if (x===request) {x=null;d();} }
}
function hallRows() {
    B.replaceChildren();for(const e of t.npcs||[]){const n=document.createElement("tr");let l="空闲";l=hallStatus(e),n.append(i(K[e.npcId]||`设施 ${e.npcId}`),i(String(e.npcId)),i(`Lv.${e.level}`),i(`Lv.${e.maxLevel}`),i(e.isContract?"契约设施":"常驻设施"),i(l),hallButtons(e)),B.append(n)}
}
// 玩家在游戏里点升级、生产后，表格每 5 秒自动跟上；只换设施表，不动正在填写的公会数据。
setInterval(async()=>{
    if (w.hidden||document.hidden||o||x||!t) return;
    const guild=t;
    try {
        const now=(await api("guild-hall?guildId="+guild.guildId)).selected;
        if (o||x||t!==guild) return;
        guild.npcs=now.npcs; guild.runningUpgrades=now.runningUpgrades;
        hallRows(); d();
    } catch(error) { m.textContent=error.message; }
},5000);
// 设施当前在做什么：升级、生产（个人制作带角色名）、契约。
function hallStatus(npc) {
    const rows=[];
    if (npc.upgrading) rows.push(`升级中 · 预计 ${F(npc.upgradeEndUnix)} 完成`);
    for (const craft of npc.crafts||[]) rows.push(`${craft.owner?craft.owner+" ":""}生产中 · 预计 ${F(craft.endUnix)} 完成`);
    if (npc.isContract&&npc.contractEndUnix>0) rows.push(`契约生效至 ${F(npc.contractEndUnix)}`);
    return rows.join("；")||"空闲";
}
function hallButtons(npc) {
    const cell=document.createElement("td"), idle=!npc.upgrading&&!npc.crafts?.length;
    cell.style.whiteSpace="nowrap";
    for (const [text,seconds] of [["立即完成",0],["快 1 小时",3600],["快 1 天",86400]]) {
        const button=document.createElement("button");
        button.type="button"; button.className="secondary"; button.textContent=text; button.disabled=idle;
        button.title=idle?"当前没有进行中的升级或生产":"";
        button.style.marginRight="6px";
        button.onclick=()=>hurry(npc,text,seconds);
        cell.append(button);
    }
    return cell;
}
async function hurry(npc,text,seconds) {
    if (o) return;
    const name=K[npc.npcId]||`设施 ${npc.npcId}`;
    o=true; d();
    try {
        t=(await api("guild-hall/finish-upgrade",{guildId:t.guildId,npcId:npc.npcId,seconds})).hall;
        G();
        message(`${name}：${text}，已生效。`);
    } catch(error) { message(error.message,"error"); m.textContent=error.message; }
    finally { o=false; d(); }
}
q.addEventListener("submit",async e=>{if(e.preventDefault(),!t||o)return;const n=Number(b.value),l=Number(U.value),r=Number(v.value),c=Number(A.value);if(!Number.isInteger(n)||n<0||n>t.maximumExperience){message(`公会经验须为 0 至 ${g(t.maximumExperience)} 的整数。`,"error");return}if(!Number.isInteger(l)||l<0||l>4294967295){message("公会资金须为 0 至 4294967295 的整数。","error");return}if(!Number.isInteger(r)||r<0||r>t.maximumCrystal){message(`公会结晶体须为 0 至 ${g(t.maximumCrystal)} 的整数。`,"error");return}if(!Number.isInteger(c)||c<0||c>4294967295){message("公会积分须为 0 至 4294967295 的整数。","error");return}const C=E.checked,P=I();o=!0,d(),m.textContent="正在保存公会数据…";try{const p=await api("guild-hall",{guildId:t.guildId,characterId:C&&P?.id?(P.cid??P.id):null,experience:n,publicFunds:l,attendanceFunds:Number(a("gh-attendance-funds").value),expectedAttendanceFunds:t.attendanceFunds??0,guildCrystal:r,guildPoints:c,expectedExperience:t.experience,expectedPublicFunds:t.publicFunds,expectedGuildCrystal:t.guildCrystal,expectedGuildPoints:t.guildPoints,clearLeaveCooldown:C});t=p.hall??t,u=t?.guildId??u,await h(u);const $=p.clearedLeaveCooldown?"，已清除所选角色退会冷却":"";message(`公会「${t.name}」数据已保存（${t.grade}品 Lv.${t.level}）${$}。`)}catch(p){const $=p.reason==="gm_revision_changed"||p.reason==="gm_guild_conflict";message($?"公会数据已在别处变更，已刷新最新状态。":p.message,"error"),m.textContent=p.message,$&&(o=!1,await h(u))}finally{o=!1,d()}}),L.onclick=async()=>{if(!(!t||o||!(t.runningUpgrades>0))&&confirm(`确认立即完成公会「${t.name}」全部 ${t.runningUpgrades} 项进行中的大厅升级和生产？`)){o=!0,d(),m.textContent="正在完成大厅升级…";try{const e=await api("guild-hall/finish-upgrade",{guildId:t.guildId,npcId:0,seconds:0});t=e.hall??t,await h(t.guildId),message(gmSaveText(`已完成公会「${t.name}」${e.completedUpgrades??0} 项大厅升级和生产。`,`已保存公会「${t.name}」的 ${e.completedUpgrades??0} 项大厅 NPC 升级记录。`))}catch(e){message(e.message,"error"),m.textContent=e.message}finally{o=!1,d()}}},f.onchange=()=>{const e=Number(f.value);Number.isInteger(e)&&e>0&&(u=e,h(e))},document.addEventListener("dnf100:guild-edited",e=>{if(t&&t.guildId===e.detail.guildId){t=e.detail;G();}}),N.onclick=()=>h(u),document.querySelector('[data-tab="guild-hall"]')?.addEventListener("click",()=>h()),document.addEventListener("dnf100:character-selected",()=>{x=null;u=null;t=null;w.hidden?d():h(null)}),document.addEventListener("dnf100:state-changed",d),d()})();
