const jobNames=["鬼剑士（男）","格斗家（女）","神枪手（男）","魔法师（女）","圣职者（男）","神枪手（女）","暗夜使者","格斗家（男）","魔法师（男）","黑暗武士","缔造者","鬼剑士（女）","守护者","魔枪士","圣职者（女）","枪剑士"];function characterJob(e){return e.professionName||(jobNames[e.classId]??`职业 ${e.classId}`)}const $=e=>document.querySelector(e);let rows=[],selected=null,running=!1,onlineMailReady=!1,onlineAdminReady=!1,busy=!1,accountInfo=new Map;async function api(e,t,o){const n=t!=null,s=new AbortController,a=n?window.GmOperationActivity?.begin(e,t):null,i=setTimeout(()=>s.abort(),o??(n?45e3:12e4));a&&lock();try{const r={signal:s.signal};n&&Object.assign(r,{method:"POST",headers:{"Content-Type":"application/json","X-GM-Request":"1",...window.GmCopy?.headers},body:JSON.stringify(t)});const u=await fetch("/api/"+e,r),d=await u.json().catch(()=>null);
if(!u.ok||d?.notImplemented===true||d?.success===false||d?.ok===false||d?.error){
    const rejected=Error(d?.error||d?.message||(u.status===501||d?.notImplemented?"服务端尚未提供此功能。":"请求未完成，请稍后重试。"));
    rejected.confirmed=true;
    rejected.httpStatus=u.status;
    rejected.notImplemented=d?.notImplemented===true||u.status===501;
    rejected.reason=d?.reason||null;
    throw rejected;
}
if(n&&(!d||typeof d!=="object"||!Object.keys(d).length))throw Error("服务端未返回操作结果。");
if(n&&e.endsWith("/stackable-mail")&&d.queued!==true&&!["Granted","Replay","Queued"].includes(d.status))
    throw Error("物品邮件回执不完整。");
return a&&window.GmOperationActivity.finish(a,d.queued===true||d.status==="Queued"?"queued":"success",d.message||"服务端已确认操作完成。"),d}catch(r){const u=n&&!r.notImplemented&&(!r.confirmed||r.httpStatus>=500||r.httpStatus===408);throw u?r.message="未能确认操作结果，请先刷新核对，再重试相同操作；不要重复创建新操作。"+(r.confirmed?r.message:""):r.name==="AbortError"?r.message="读取超时，请稍后刷新重试。":r.confirmed||(r.message="连接暂时中断，请检查本地服务后重试。"),a&&window.GmOperationActivity.finish(a,u?"unknown":"error",r.message),r}finally{clearTimeout(i),a&&lock()}}function message(e,t="success",o,n){t===!0&&(t="error"),typeof e=="string"&&e.startsWith("未能确认操作结果")&&(t="warning",o="结果未确认"),$("#message").textContent=e,notifyMessage(e,t,o,n)}function lock(){const e=busy||!!window.GmOperationActivity?.pending();document.querySelectorAll(".write").forEach(t=>t.disabled=!onlineAdminReady||e||!selected),document.querySelectorAll(".account-characters button").forEach(t=>t.disabled=e),window.updateEquipmentControls?.(),window.updateMailControls?.(),window.updateInventoryControls?.(),window.GmSend?.syncLock?.(),e&&document.querySelectorAll(".write").forEach(t=>t.disabled=!0),document.querySelectorAll("[data-admin-write]:not(#eo-save)").forEach(t=>{const issue=GmTarget.issue(selected);
if(issue){t.disabled=true;t.title=issue}else t.removeAttribute("title")}),document.dispatchEvent(new Event("dnf100:state-changed"))}
// 新服务一次读取角色与账号；旧版本回退两条接口，不再为每个角色分别加载完整任务进度。
let legacyRoster = !!window.GmCopy?.active;
async function readRoster() {
    if (!legacyRoster) {
        try {
            const reply = await api("roster", undefined, 12000);
            if (Array.isArray(reply?.characters) && Array.isArray(reply?.accounts))
                return {...reply, characters:GmTarget.roster(reply.characters)};
        } catch (error) {
            if (error.httpStatus !== 404 && !error.notImplemented) throw error;
        }
        legacyRoster = true;
    }
    const [characters, accounts] = await Promise.all([
        api("characters", undefined, 12000), api("accounts", undefined, 12000).catch(() => [...accountInfo.values()])
    ]);
    if (!Array.isArray(characters)) throw Error("读取角色列表失败。");
    return {characters:GmTarget.roster(characters), accounts: Array.isArray(accounts) ? accounts : []};
}

function list() {
    window.GmTargets?.render();
    document.dispatchEvent(new Event("dnf100:characters-updated"));
}
// 角色和资产版本变化只使缓存失效；打开对应页面才读。试衣间发放也依赖背包中的钱包版本。
let selectionRequired = false;
window.GmRoleData = (() => {
    let progressDirty = true;
    function invalidate() {
        progressDirty = true;
        for (const view of [inventoryView, mailView]) {
            ++view.sequence;
            view.dirty = true;
            view.loading = false;
            view.error = "";
            if (view.owner !== selected?.id) {
                view.rows = [];
                view.owner = null;
                view.deletion = null;
            }
        }
        if (mailView.owner == null) mailView.selected.clear();
        if (inventoryView.owner == null) inventoryView.chosen = null;
    }
    function open(quiet = false) {
        if (!selected) return;
        if (!$("[data-panel=mail]").hidden)
            return mailView.dirty ? loadMail(quiet) : undefined;
        const overview = !$("[data-panel=overview]").hidden;
        if (overview && progressDirty && window.GmRoleData.loadProgress) {
            progressDirty = false;
            window.GmRoleData.loadProgress();
        }
        const bagOpen = overview && (window.GmCopy?.active || $(".arad-overview-grid")?.dataset.section === "items");
        if (bagOpen || !$("[data-panel=wardrobe]").hidden) {
            if (inventoryView.dirty) return loadInventory(quiet);
            if (bagOpen && inventoryView.needsRender) renderInventory();
        }
    }
    function refreshAssets(quiet = true) {
        invalidate();
        return open(quiet);
    }
    return {open, invalidate, refreshAssets, requiresSelection:()=>selectionRequired};
})();
async function select(e,t=!1){if(!t&&e.id!==selected?.id&&(busy||window.GmOperationActivity?.pending())){message("当前操作正在处理，请等待结果后切换角色。","warning"),document.dispatchEvent(new Event("dnf100:character-selected"));return}
    selected=e;
    selectionRequired=false;
    window.GmRoleData.invalidate();
    updateSelectedSummary(e);
    list();
    lock();
    document.dispatchEvent(new Event("dnf100:character-selected"));
    // 右键从角色跳到另一页面时，等同一事件里的导航完成。
    await Promise.resolve();
    await window.GmRoleData.open();
}
function updateSelectedSummary(role) {
    $("#content").hidden = !role && !GmUI.pages[$("#tool-page").value]?.scope;
    $("#selected").textContent = role ? role.name+" · Lv."+role.level : "请选择角色";
    if(!role) return;
    $("#level").value=role.level;
    $("#gold").value=role.gold;
    configureEditors(role);
    if($("#exp")) $("#exp").value=role.experience??0;
}
function clearSelectedCharacter(){
    selectionRequired ||= !!selected;
    selected=null;
    window.GmRoleData.invalidate();
    updateSelectedSummary(null);
    list();
    lock();
    document.dispatchEvent(new Event("dnf100:character-selected"));
}
let refreshSequence=0,statusSequence=0,statusRequest=null,statusApplied=!1;function applyStatus(e){const t=[running,onlineMailReady,onlineAdminReady];running=e.serverRunning===!0&&e.databaseAvailable===!0,onlineMailReady=running&&e.onlineMailReady===!0,onlineAdminReady=running&&e.onlineAdminReady===!0;const o=$("#status");window.GmLastStatus=e,o.textContent=e.configured?e.gmApi==="notimplemented"?"GM 接口未实现":e.gmApi==="mismatch"?"服务已变化":running?onlineMailReady&&onlineAdminReady?"已连接":"部分功能未开放":"等待连接":"请选择游戏客户端",o.title=e.message||"",o.dataset.state=e.gmApi==="notimplemented"?"limited":running?onlineMailReady&&onlineAdminReady?"ready":"limited":"offline",(!statusApplied||t[0]!==running||t[1]!==onlineMailReady||t[2]!==onlineAdminReady)&&lock(),statusApplied=!0}function readStatus(){if(statusRequest)return statusRequest;const e=++statusSequence;return statusRequest=(async()=>{try{const t=await api("status",void 0,15e3);return e===statusSequence&&applyStatus(t),{status:t,current:e===statusSequence}}catch(t){throw e===statusSequence&&applyStatus({configured:!0}),t}finally{statusRequest=null}})(),statusRequest}async function refresh(preferredId){
    const e=++refreshSequence;
    $("#refresh").disabled=true;
    try {
        const {status,current}=await readStatus();
        if(e!==refreshSequence||!current)return;
        if(!status.configured){await openSetup();return}
        const roster=await readRoster();
        if(e!==refreshSequence)return;
        accountInfo=new Map(roster.accounts.map(a=>[a.accountId,a]));
        rows=roster.characters;
        const target = preferredId != null ? rows.find(a=>String(a.id)===String(preferredId))
            : selected ? rows.find(a=>a.id===selected.id && a.accountId===selected.accountId &&
                (selected.cid == null || a.cid===selected.cid))
            : !selectionRequired ? rows[0] : null;
        if (target) await select(target,true);
        else {
            const missing = !!selected || preferredId != null;
            selectionRequired ||= missing;
            clearSelectedCharacter();
            if (missing) message("原角色已移除或身份已变化，请重新选择目标。","warning");
        }
    }catch(t){e===refreshSequence&&(onlineAdminReady=!1,onlineMailReady=!1,lock(),t.notImplemented&&window.GmLastStatus?.gmApi==="notimplemented"||message(t.message,t.notImplemented?"warning":"error",t.notImplemented?"未实现":void 0))}finally{e===refreshSequence&&($("#refresh").disabled=!1)}}async function pollStatus(){const{status:e}=await readStatus();return e.serverRunning?5e3:3e4}const adminRequests=new Map;async function manage(e,t){if(busy||!selected||!onlineAdminReady)return;const o=selected.id,{expectedRevision:n,...s}=t,a=JSON.stringify([o,e,s]);adminRequests.has(a)||adminRequests.set(a,{revision:n??selected.revision,...t,requestId:crypto.randomUUID()}),busy=!0,lock();try{const i=await api(`characters/${o}/${e}`,adminRequests.get(a));adminRequests.delete(a),message(i.message,i.readBack===false?"warning":"success",i.readBack===false?"已保存，请刷新核对":void 0),await refresh()}catch(i){(i.notImplemented||i.confirmed&&i.httpStatus<500&&i.httpStatus!==408)&&adminRequests.delete(a),message(i.message,i.notImplemented?"warning":"error",i.notImplemented?"未实现":i.reason==="gm_account_online"?"请核对角色在线状态":i.reason==="gm_revision_changed"||i.reason==="gm_item_changed"?"数据已变化":void 0),["gm_revision_changed","gm_item_changed","gm_account_online"].includes(i.reason)&&refresh()}finally{busy=!1,lock()}}
// Only a server explicitly reporting false uses the older local operator contract.
function gmSaveText(original,stored){
    return window.GmLastStatus?.nativeEditing===true?stored:original;
}
function gmLegacyMode(){return window.GmLastStatus?.nativeEditing===false}
function configureEditors(character){
    const legacy=gmLegacyMode(),cera=$("#cera"),balance=character.cera??0;
    const max=window.GmCapabilities?.limits.maximumCera??2147483647;
    cera.value=legacy?"":balance;
    cera.min=legacy?"1":"0";
    cera.max=String(legacy?Math.max(0,max-balance):max);
    $("#cargo-gold-amount").max=legacy?"2147483647":"4294967295";
    if(!legacy)return;
    cera.closest("label").firstChild.textContent="本次充值数量";
    $("#cera-form .hint").textContent="同一账号共享。填写本次增加的点券数量，当前余额 "+balance+"。";
    $("#level-form .hint").textContent="同步调整累计经验和成长属性，降级保留已学技能与当前 SP、TP。";

}
for(const kind of ["level","cera","gold","exp"]){
    const form=$("#"+kind+"-form"),input=$("#"+kind);
    form.onsubmit=event=>{
        event.preventDefault();
        // 数值表单关闭后仍会保留在文档中，只有当前打开的表单可以接受提交。
        const dialog=form.closest("[data-gm-modal]");
        if(!dialog?.open||dialog!==GmUI.activeModal())return;
        if(!onlineAdminReady||busy||window.GmOperationActivity?.pending()||GmTarget.issue(selected))return;
        if(!form.reportValidity()||!Number.isSafeInteger(input.valueAsNumber))return;
        return manage(kind,kind==="cera"&&gmLegacyMode()?{amount:input.valueAsNumber}:{value:input.valueAsNumber});
    };
}
$("#mail-refresh").onclick=()=>loadMail();
$("#refresh").onclick=()=>refresh();
// 导航与 Vben 共用这些节点。改写未切换面板的 hidden 也会触发该页的观察器。
{
    const panels = document.querySelectorAll("[data-panel]");
    const tabs = document.querySelectorAll("[data-tab]");
    for (const tab of tabs) tab.onclick = () => {
        for (const panel of panels) {
            const hide = panel.dataset.panel !== tab.dataset.tab;
            if (panel.hidden !== hide) panel.hidden = hide;
        }
        $("#content").hidden = !selected && !GmUI.pages[tab.dataset.tab]?.scope;
        for (const button of tabs) button.classList.toggle("active", button === tab);
        window.GmRoleData.open();
    };
}
// 页签恢复后再读取首个目标，避免打开到邮件等页面时先发总览请求。
if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", () => refresh(), {once:true});
else refresh();
GmPolling.create(pollStatus,{interval:5e3});
