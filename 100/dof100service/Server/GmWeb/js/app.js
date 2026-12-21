const jobNames=["鬼剑士（男）","格斗家（女）","神枪手（男）","魔法师（女）","圣职者（男）","神枪手（女）","暗夜使者","格斗家（男）","魔法师（男）","黑暗武士","缔造者","鬼剑士（女）","守护者","魔枪士","圣职者（女）","枪剑士"];function characterJob(e){return e.professionName||(jobNames[e.classId]??`职业 ${e.classId}`)}const $=e=>document.querySelector(e);let rows=[],selected=null,running=!1,onlineMailReady=!1,onlineAdminReady=!1,busy=!1,accountInfo=new Map;async function api(e,t,o){const n=t!=null,s=new AbortController,a=n?window.GmOperationActivity?.begin(e):null,i=setTimeout(()=>s.abort(),o??(n?45e3:12e4));a&&lock();try{const r={signal:s.signal};n&&Object.assign(r,{method:"POST",headers:{"Content-Type":"application/json","X-GM-Request":"1"},body:JSON.stringify(t)});const u=await fetch("/api/"+e,r),d=await u.json().catch(()=>null);
if(!u.ok||d?.notImplemented===true||d?.success===false||d?.ok===false||d?.error){
    const rejected=Error(d?.error||d?.message||(u.status===501||d?.notImplemented?"服务端尚未提供此功能。":"请求未完成，请稍后重试。"));
    rejected.confirmed=true;
    rejected.httpStatus=u.status;
    rejected.notImplemented=d?.notImplemented===true||u.status===501;
    rejected.reason=d?.reason||null;
    throw rejected;
}
if(n&&(!d||typeof d!=="object"||!Object.keys(d).length))throw Error("服务端未返回操作结果。");
return a&&window.GmOperationActivity.finish(a,d.queued===true||d.status==="Queued"?"queued":"success",d.message||"服务端已确认操作完成。"),d}catch(r){const u=n&&!r.notImplemented&&(!r.confirmed||r.httpStatus>=500||r.httpStatus===408);throw u?r.message="未能确认操作结果，请先刷新核对，再重试相同操作；不要重复创建新操作。"+(r.confirmed?r.message:""):r.name==="AbortError"?r.message="读取超时，请稍后刷新重试。":r.confirmed||(r.message="连接暂时中断，请检查本地服务后重试。"),a&&window.GmOperationActivity.finish(a,u?"unknown":"error",r.message),r}finally{clearTimeout(i),a&&lock()}}function message(e,t="success",o,n){t===!0&&(t="error"),typeof e=="string"&&e.startsWith("未能确认操作结果")&&(t="warning",o="结果未确认"),$("#message").textContent=e,notifyMessage(e,t,o,n)}function lock(){const e=busy||!!window.GmOperationActivity?.pending();document.querySelectorAll(".write").forEach(t=>t.disabled=!onlineAdminReady||e||!selected),document.querySelectorAll(".account-characters button").forEach(t=>t.disabled=e),window.updateEquipmentControls?.(),window.updateMailControls?.(),window.updateInventoryControls?.(),e&&document.querySelectorAll(".write").forEach(t=>t.disabled=!0),document.querySelectorAll("[data-admin-write]:not(#eo-save)").forEach(t=>{const issue=t.form?.closest(".arad-value-dialog")?gmValueIssue(t.form,selected):selected?.accountOnline?"此账号有角色在游戏中，请先返回选角或退出游戏。":"";
if(issue){t.disabled=true;t.title=issue}else t.removeAttribute("title")}),document.dispatchEvent(new Event("dnf100:state-changed"))}async function loadCharacterProfessions(e){let t=0;await Promise.allSettled(Array.from({length:Math.min(3,e.length)},async()=>{for(;rows===e&&t<e.length;){const o=e[t++];try{const n=await api(`characters/${o.id}/progress`);if(rows!==e)return;const s=n.branches?.find(a=>a.id===n.growType);n.growType>0&&s?.name&&!s.name.startsWith("<")&&(o.professionName=s.name)}catch{}}})),rows===e&&list()}const collapsedAccounts=new Set;
function gmIdentityText(character) {
    if (character?.uid == null) return "";
    return "UID " + character.uid + " · CID " + (character.cid ?? "未映射");
}
function gmCharacterMatches(character, query) {
    // Preserve every digit of the decimal strings returned by the server.
    const filter = /^(uid|cid)\s*(?:[:：=]\s*|\s+)([0-9]+)$/i.exec(query);
    if (filter) return character[filter[1].toLowerCase()] === filter[2];
    return [character.name, characterJob(character), character.accountName, character.accountId,
        character.uid, character.cid].join(" ").toLowerCase().includes(query);
}
function list(){const e=$("#search").value.trim().toLowerCase(),t=$("#characters");t.replaceChildren();const o=new Map;for(const n of rows)o.has(n.accountId)||o.set(n.accountId,[]),o.get(n.accountId).push(n);for(const[n,s]of o){const a=s.filter(c=>gmCharacterMatches(c,e));if(!a.length)continue;const i=document.createElement("li");i.className="account-group";const r=document.createElement("details");r.open=!!e||!collapsedAccounts.has(n);const u=document.createElement("summary"),d=document.createElement("strong");d.textContent=`账号 ${s[0].accountName||n}`+(s[0].uid==null?"":" · UID "+s[0].uid),s.some(c=>c.online===!0)&&(d.textContent+=" · 在游戏中");const l=accountInfo.get(n)?.adventure;l?.name&&(d.title=`冒险团 ${l.name} · Lv.${l.level??"—"}`);const p=document.createElement("span");p.className="account-count",p.textContent=e?`${a.length} / ${s.length} 个角色`:`${s.length} 个角色`,u.append(d,p);const g=window.GmCapabilities?.implemented?.("adventure.view")===!0;if(l?.name||g){const c=document.createElement(g?"button":"small");c.className="account-adventure",c.textContent=l?.name?`冒险团 ${l.name} · Lv.${l.level??"—"}`:"冒险团",g&&(c.type="button",c.dataset.adventureAccount=String(n),c.textContent+=" ↗",c.title="查看冒险团、增加冒险团经验"),u.append(c)}const f=document.createElement("ul");f.className="account-characters",f.setAttribute("aria-label",`账号 ${n} 的角色`);for(const c of a){const h=document.createElement("li"),m=document.createElement("button");m.type="button";const w=document.createElement("span");w.textContent=c.name;
if(c.uid!=null){
    const cid=document.createElement("small");
    cid.className="gm-character-cid";
    cid.textContent="CID "+(c.cid??"未映射");
    w.append(cid);
}
const v=document.createElement("small");v.textContent=`${characterJob(c)} · Lv.${c.level}${c.online===!0?" · 在游戏中":""}`,m.append(w,v),m.classList.toggle("active",c.id===selected?.id),m.setAttribute("aria-pressed",String(c.id===selected?.id)),m.onclick=()=>select(c),h.append(m),f.append(h)}r.addEventListener("toggle",()=>{e||(r.open?collapsedAccounts.delete(n):collapsedAccounts.add(n))}),r.append(u,f),i.append(r),t.append(i)}if(!t.children.length){const n=document.createElement("li");n.className="account-empty",n.textContent=rows.length?"没有匹配的账号或角色":"暂无角色，请先在游戏中创建。",t.append(n)}document.dispatchEvent(new Event("dnf100:characters-updated"))}function accountOnline(e){return!!e&&rows.some(t=>t.accountId===e.accountId&&t.online===!0)}async function select(e,t=!1){if(!t&&e.id!==selected?.id&&(busy||window.GmOperationActivity?.pending())){message("当前操作正在处理，请等待结果后切换角色。","warning"),document.dispatchEvent(new Event("dnf100:character-selected"));return}selected=e,e.accountOnline=accountOnline(e),$("#content").hidden=!1,$("#selected").textContent=`${e.name} · Lv.${e.level}`,$("#level").value=e.level,$("#gold").value=e.gold,configureEditors(e),$("#exp")&&($("#exp").value=e.experience??0),list(),lock(),document.dispatchEvent(new Event("dnf100:character-selected")),await Promise.allSettled([loadMail(),loadInventory()])}let refreshSequence=0,statusSequence=0,statusRequest=null,statusApplied=!1;function applyStatus(e){const t=[running,onlineMailReady,onlineAdminReady];running=e.serverRunning===!0&&e.databaseAvailable===!0,onlineMailReady=running&&e.onlineMailReady===!0,onlineAdminReady=running&&e.onlineAdminReady===!0;const o=$("#status");window.GmLastStatus=e,gmUpdateSaveNotes(),o.textContent=e.configured?e.gmApi==="notimplemented"?"GM 接口未实现":e.gmApi==="mismatch"?"服务已变化":running?onlineMailReady&&onlineAdminReady?"已连接":"部分功能未开放":"等待连接":"请选择游戏客户端",o.title=e.message||"",o.dataset.state=e.gmApi==="notimplemented"?"limited":running?onlineMailReady&&onlineAdminReady?"ready":"limited":"offline",(!statusApplied||t[0]!==running||t[1]!==onlineMailReady||t[2]!==onlineAdminReady)&&lock(),statusApplied=!0}function readStatus(){if(statusRequest)return statusRequest;const e=++statusSequence;return statusRequest=(async()=>{try{const t=await api("status",void 0,15e3);return e===statusSequence&&applyStatus(t),{status:t,current:e===statusSequence}}catch(t){throw e===statusSequence&&applyStatus({configured:!0}),t}finally{statusRequest=null}})(),statusRequest}async function refresh(){const e=++refreshSequence;$("#refresh").disabled=!0;try{const{status:t,current:o}=await readStatus();if(e!==refreshSequence||!o)return;if(!t.configured){await openSetup();return}const n=await api("characters");if(e!==refreshSequence)return;try{accountInfo=new Map((await api("accounts")).map(a=>[a.accountId,a]))}catch{}rows=n,list(),loadCharacterProfessions(rows);const s=rows.find(a=>a.id===selected?.id)??rows[0];s?await select(s,!0):(selected=null,$("#content").hidden=!0,$("#selected").textContent="请选择角色",document.dispatchEvent(new Event("dnf100:character-selected"))),lock()}catch(t){e===refreshSequence&&(onlineAdminReady=!1,onlineMailReady=!1,lock(),t.notImplemented&&window.GmLastStatus?.gmApi==="notimplemented"||message(t.message,t.notImplemented?"warning":"error",t.notImplemented?"未实现":void 0))}finally{e===refreshSequence&&($("#refresh").disabled=!1)}}async function pollStatus(){const{status:e}=await readStatus();return e.serverRunning?5e3:3e4}const adminRequests=new Map;async function manage(e,t){if(busy||!selected||!onlineAdminReady)return;const o=selected.id,{expectedRevision:n,...s}=t,a=JSON.stringify([o,e,s]);adminRequests.has(a)||adminRequests.set(a,{revision:n??selected.revision,...t,requestId:crypto.randomUUID()}),busy=!0,lock();try{const i=await api(`characters/${o}/${e}`,adminRequests.get(a));adminRequests.delete(a),message(i.message,i.readBack===false?"warning":"success",i.readBack===false?"已保存，请刷新核对":void 0),await refresh()}catch(i){(i.notImplemented||i.confirmed&&i.httpStatus<500&&i.httpStatus!==408)&&adminRequests.delete(a),message(i.message,i.notImplemented?"warning":"error",i.notImplemented?"未实现":i.reason==="gm_account_online"?"请核对角色在线状态":i.reason==="gm_revision_changed"||i.reason==="gm_item_changed"?"数据已变化":void 0),["gm_revision_changed","gm_item_changed","gm_account_online"].includes(i.reason)&&refresh()}finally{busy=!1,lock()}}
// Only a server explicitly reporting false uses the older local operator contract.
function gmSaveText(original,stored){
    return window.GmLastStatus?.nativeEditing===true?stored:original;
}
function gmUpdateSaveNotes(){
    const notes=[
        ['[data-panel=event-center] > .hint','活动和网吧特权设置写入存档。在线角色不会收到实时推送，游戏内效果需另行验证。'],
        ['[data-panel=equip-options] > .hint','支持已核对装备的圣者遴选与残香词条。在线角色请回到城镇，再点刷新读取当前装备。'],
        ['.drop-form > .hint','此页将掉率、疲劳和入场规则保存到全局配置。游戏是否采用这些配置，需在对应玩法中验证。'],
        ['.drop-toolbar [type=submit]','保存设置'],
        ['.drop-source-details > .hint','目录显示参考版本的掉落来源。重新读取可以确认保存值，实际掉率与入场扣费需在游戏中验证。'],
        ['.drop-custom .drop-rate-help','参考规则以 100% 为原倍率。修改只记录配置，请在游戏中核对掉率、疲劳和入场限制。']
    ];
    for(const [selector,text] of notes){
        const el=document.querySelector(selector);
        if(!el)continue;
        el.dataset.originalNote??=el.textContent;
        const value=gmSaveText(el.dataset.originalNote,text);
        if(el.textContent!==value)el.textContent=value;
    }
}
function gmLegacyMode(){return window.GmLastStatus?.nativeEditing===false}
function gmValueIssue(form,character){
    if(!character)return "请先选择角色。";
    if(!gmLegacyMode())return character.accountOnline?"此账号有角色在游戏中，请先返回选角或退出游戏。":"";
    if(form.id==="level-form"||form.id==="cera-form"||character.online)return "";
    return "请用该角色进入城镇，刷新角色状态后再操作。";
}
function configureEditors(character){
    const legacy=gmLegacyMode(),cera=$("#cera"),balance=character.cera??0;
    const max=window.GmCapabilities?.limits.maximumCera??2147483647;
    cera.value=legacy?"":balance;
    cera.min=String(legacy?1:balance);
    cera.max=String(legacy?Math.max(0,max-balance):max);
    $("#cargo-gold-amount").max=legacy?"2147483647":"4294967295";
    if(!legacy)return;
    cera.closest("label").firstChild.textContent="本次充值数量";
    $("#cera-form .hint").textContent="同一账号共享。填写本次增加的点券数量，当前余额 "+balance+"。";
    $("#level-form .hint").textContent="同步调整累计经验和成长属性，降级保留已学技能与当前 SP、TP。";
    for(const kind of ["exp","gold"])$("#"+kind+"-form .hint").textContent="请用该角色进入城镇，刷新角色状态后再操作。";
}
for(const kind of ["level","cera","gold","exp"]){
    const form=$("#"+kind+"-form"),input=$("#"+kind);
    form.onsubmit=event=>{
        event.preventDefault();
        if(!onlineAdminReady||busy||window.GmOperationActivity?.pending()||gmValueIssue(form,selected))return;
        if(!form.reportValidity()||!Number.isSafeInteger(input.valueAsNumber))return;
        return manage(kind,kind==="cera"&&gmLegacyMode()?{amount:input.valueAsNumber}:{value:input.valueAsNumber});
    };
}
$("#mail-refresh").onclick=loadMail,$("#refresh").onclick=refresh,$("#search").oninput=list,document.querySelectorAll("[data-tab]").forEach(e=>e.onclick=()=>{document.querySelectorAll("[data-panel]").forEach(t=>t.hidden=t.dataset.panel!==e.dataset.tab),document.querySelectorAll("[data-tab]").forEach(t=>t.classList.toggle("active",t===e))}),refresh(),GmPolling.create(pollStatus,{interval:5e3});
