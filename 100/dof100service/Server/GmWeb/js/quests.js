(()=>{const E=document.querySelector('[data-panel="quests"]'),n=t=>E.querySelector("#qm-"+t);let d=null,C=null,b=0,l=0,u=new Set,v=!1,h=null;const byQuest=new Map,x=new Map,A=t=>t.accountRecorded?"账号任务，已有账号记录：取消完成会同时清除账号记录，同账号所有角色都不再算完成（读完的故事书改回未读完，书不收回）。":t.account?"账号任务：游戏内完成会记账号（同账号角色读档并入）；GM 完成只记本角色，不写账号记录。":"",I={get accept(){return window.GmCapabilities?.loaded&&window.GmCapabilities.implemented("quest.accept")!==!0?`未实现：${window.GmCapabilities.note("quest.accept")||"服务端尚未提供接受任务"}`:""},get ready(){return window.GmCapabilities?.implemented("quest.ready")===!0?"":"当前服务端按任务目标判断是否可交，不支持手动标记。"}},R={active:"进行中",ready:"目标已达成",completed:"已完成",available:"未接取"},B={accept:"批量接受",ready:"批量标记可交",complete:"批量完成（无奖励）"},G={epic:"主线",achievement:"成就",normal:"普通",daily:"每日",repeat:"重复",mission:"使命","adventure guide":"冒险引导","arad odyssey":"阿拉德冒险",automission:"自动使命","common unique":"一次性普通任务","daily mission":"每日使命","dungeon and life":"地下城与生活","dungeon and life normal":"地下城与生活普通任务",episode:"剧情",guide:"引导",hidden:"隐藏",invisible:"不可见",lvacc:"升级加速","normaly repeat":"普通重复",proof:"资格证明",side:"支线",special:"特殊","special daily":"特殊每日",title:"称号",urgent:"紧急",wedding:"婚礼"};function L(){const t=n("search").value.trim().toLowerCase(),s=n("status").value,e=n("grade").value;return(d?.quests||[]).filter(a=>(!s||(s==="ongoing"?["active","ready"].includes(a.status):a.status===s))&&(!e||a.grade===e)&&(!t||String(a.questId).includes(t)||(a.name||"").toLowerCase().includes(t)))}let rendered=[];
const pager=GmUI.pager(E.querySelector(".qm-footer"),{
    label:"任务",prefix:"qm",size:30,showCount:false,always:true,
    onPage:offset=>{l=offset/pager.size;m()}
});
function m(){
    const quests=rendered=L(), host=n("rows");
    l=Math.min(l,Math.max(0,Math.ceil(quests.length/pager.size)-1));
    const start=l*pager.size;
    host.style.setProperty("--gm-row-offset",start);
    pager.update(quests.length,start);
    GmUI.setRows(host,quests.slice(start,start+pager.size).map(e=>{
        const check=document.createElement("input");
        check.type="checkbox";
        check.setAttribute("aria-label","选择任务 "+e.questId);
        check.checked=u.has(e.questId);
        check.disabled=v;
        check.onchange=()=>{
            if(check.checked)u.add(e.questId);
            else u.delete(e.questId);
            syncSelection(quests);
        };
        const title=GmUI.el("strong","",e.name||"任务 #"+e.questId);
        const info=GmUI.el("small","","#"+e.questId+" · Lv."+e.level+" · "+(G[e.grade]||e.grade||"其他")+
            (e.account?e.accountRecorded?" · 账号任务（账号已记录）":" · 账号任务":""));
        if(e.account)info.title=A(e);
        const details=GmUI.el("details");
        const prerequisites=e.prerequisites.map(id=>(byQuest.get(id)?.name||"任务")+" #"+id).join("、");
        details.append(GmUI.el("summary","","查看详情"),GmUI.el("p","",e.description||"客户端未提供说明"),
            GmUI.el("p","","前置任务："+(prerequisites||"无")));
        const actions=[];
        for(const [action,label,show] of [["accept","接受",e.status==="available"],["ready","标记可交",e.status==="active"],["give-up","放弃",["active","ready"].includes(e.status)],["complete","完成（无奖励）",e.status!=="completed"],["complete-chain","连前置完成",e.status!=="completed"],["uncomplete","取消完成",e.status==="completed"],["uncomplete-chain","连后续取消",e.status==="completed"]]){
            if(!show)continue;
            const note=I[action];
            const control=GmUI.button(note?label+"（未实现）":label,()=>j(action,[e.questId]),"secondary mini");
            control.disabled=!d.canEdit||v||!!note;
            if(note)control.title=note;
            else if(e.account&&(action.startsWith("uncomplete")?e.accountRecorded:action.startsWith("complete")))control.title=A(e);
            actions.push(control);
        }
        return [check,[title,info],e.gmReady?"已标记可交":R[e.status],["active","ready"].includes(e.status)?e.trigger:"—",details,actions];
    }),"没有匹配的任务");
    syncSelection(quests);
}

function syncSelection(t){
    n("select-page").disabled=v||!t.length;
    n("clear").disabled=v||!u.size;
    n("count").textContent=`${t.length} 项 · 已选 ${u.size} 项`;
    for(const e of E.querySelectorAll("[data-batch]")){const a=I[e.dataset.batch];e.textContent=(B[e.dataset.batch]||e.textContent)+(a?"（未实现）":""),e.disabled=!d?.canEdit||!u.size||v||!!a||(e.dataset.batch==="ready"&&![...u].some(id=>byQuest.get(id)?.status==="active")),a?e.title=a:e.removeAttribute("title")}n("hint").textContent=d?.canEdit
    ?"在线和离线角色均可修改。接受会无奖励补齐前置。标记可交后请在游戏中交任务领奖；直接完成不发奖励、不扣任务物品。每日任务按游戏规则刷新。"
    :"当前角色暂不可编辑，请检查角色状态后刷新任务。";
if(d&&window.GmLastStatus?.nativeEditing===true&&d.total==null)
    n("hint").textContent+=" 当前未加载完整任务目录，只显示已有任务记录。";
}
let questLoad;
async function S(){
    if(!selected)return;
    if(questLoad?.id===selected.id)return questLoad.promise;
    const current=questLoad={id:selected.id};
    try{await (current.promise=readQuests())}
    finally{if(current===questLoad)questLoad=null}
}
function clearQuests(){
    d=null;
    u.clear();
    rendered=[];
    byQuest.clear();
    n("select-page").disabled=n("clear").disabled=true;
    GmUI.setRows(n("rows"),[]);
    n("count").textContent="";
    n("hint").textContent="";
    pager.clear();
    for(const button of E.querySelectorAll("[data-batch]"))button.disabled=true;
}
async function readQuests(){
    const t=++b;
    C=selected.id;
    clearQuests();
    n("message").textContent="正在读取任务…";try{const s=await api(`characters/${C}/quests`);if(t!==b||C!==selected?.id)return;d=s;
    for(const quest of s.quests)byQuest.set(quest.questId,quest);
    const e=n("grade").value;n("grade").replaceChildren(new Option("全部类型",""));for(const a of[...new Set(s.quests.map(i=>i.grade))].filter(Boolean).sort())n("grade").append(new Option(G[a]||a,a));n("grade").value=[...n("grade").options].some(a=>a.value===e)?e:"",n("message").textContent="",m()}catch(s){t===b&&(d=null,GmUI.setRows(n("rows"),[]),n("message").textContent=s.message)}}function W(t){const s=t?.detail?.accepted;if(Array.isArray(s)&&s.length){const o=r=>byQuest.get(r)?.name||`任务 #${r}`;return`${t.replay?"已接受过（重放）":"已接受"} ${s.length} 项：`+s.map(r=>`${o(r.questId)} #${r.questId}（初始目标值 ${r.value}）`).join("、")+"。"}const e=t?.detail?.ready;if(!Array.isArray(e)||!e.length)return t?.message||"已保存";const a=o=>byQuest.get(o)?.name||`任务 #${o}`,i=new Map;for(const o of e){const r=i.get(o.note)||[];r.push(`${a(o.questId)} #${o.questId}（${o.before}→${o.after}）`),i.set(o.note,r)}return`${t.replay?"已标记过（重放）":"已标记可交"} ${e.length} 项。`+[...i].map(([o,r])=>`${o}：${r.join("、")}`).join("；")+"。"}async function j(t,s,e=!1){if(v||C!==selected?.id||!d?.canEdit)return;const a=s.map(c=>byQuest.get(c)).filter(Boolean),i=t.startsWith("uncomplete")?a.filter(c=>c.accountRecorded):[],o=t.startsWith("complete")?a.filter(c=>c.account&&!c.accountRecorded):[],r=i.length?`

注意：账号任务 ${i.map(c=>"#"+c.questId).join("、")} 会同时清除账号记录，同账号所有角色都不再算完成（读完的故事书改回未读完，书不收回）。`:o.length?`

注意：账号任务 ${o.map(c=>"#"+c.questId).join("、")} 由 GM 完成只记本角色，不写账号记录。`:"";const f=C,w=b,snapshot=d;if(!e&&!await GmUI.confirm(`对 ${s.length} 项任务执行${{accept:"强制接受（无奖励补齐前置任务）",ready:"标记可交（暂不发奖，需在游戏内交任务领奖）","give-up":"放弃",complete:"无奖励完成","complete-chain":"完成任务及全部前置（无奖励）",uncomplete:"取消完成（不回收奖励）","uncomplete-chain":"取消完成（连同依赖它的后续任务，不回收奖励）"}[t]}？${r}`))return;if(v||C!==f||b!==w||d!==snapshot||!d.canEdit)return;const g=JSON.stringify([f,t,[...s].sort((c,y)=>c-y)]);x.has(g)||x.set(g,{requestId:crypto.randomUUID(),action:t,questIds:[...s],revision:d.revision});const k=e?h:x.get(g);h=k,v=!0,m(),n("retry").hidden=!0;try{const c=await api(`characters/${f}/quests`,k);x.delete(g);h=null;
    // 刷新角色列表可能会触发同一页的读取，等待该次结果即可。
    const before=b;
    await refresh();
    if(f===selected?.id){
        if(before===b)await S();
        else await questLoad?.promise;
        if(f===selected?.id&&d)n("message").textContent=W(c);
    }}catch(c){const y=c.confirmed&&c.httpStatus<500&&c.httpStatus!==408;y&&(x.delete(g),h=null),w===b&&(n("message").textContent=c.message,n("retry").hidden=y)}finally{v=!1,d&&m()}}n("refresh").onclick=S,n("retry").onclick=()=>{h&&j(h.action,h.questIds,!0)};const delayedFilter = GmUI.debounce(filterQuests,120);
function filterQuests(){
    delayedFilter.cancel();
    l=0;
    if(d)m();
}
n("search").oninput=delayedFilter;
n("search").onkeydown=event=>{if(event.key==="Enter"&&!event.isComposing){event.preventDefault();filterQuests()}};
n("status").oninput=n("grade").oninput=filterQuests;n("select-page").onclick=()=>{
    for(const t of rendered.slice(l*pager.size,(l+1)*pager.size))u.add(t.questId);
    for(const [check] of GmUI.gridRows(n("rows")))check.checked=true;
    syncSelection(rendered);
};
n("clear").onclick=()=>{
    u.clear();
    for(const [check] of GmUI.gridRows(n("rows")))check.checked=false;
    syncSelection(rendered);
};
for(const t of E.querySelectorAll("[data-batch]"))t.onclick=()=>{
    if(!d?.canEdit||v)return;
    const action=t.dataset.batch;
    const ids=action==="ready"?[...u].filter(id=>byQuest.get(id)?.status==="active"):[...u];
    if(ids.length)j(action,ids);
};document.querySelector('[data-tab="quests"]').addEventListener("click",S),document.addEventListener("dnf100:character-selected",()=>{b++,questLoad=null,clearQuests(),h=null,n("retry").hidden=!0,n("message").textContent="",E.hidden||S()})})();
