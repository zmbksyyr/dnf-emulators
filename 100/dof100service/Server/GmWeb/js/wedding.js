"use strict";
(() => {
    const panel=document.querySelector('[data-panel="wedding"]');
    if (!panel) return;
    const gm=window.DNF100GMContext;
    const at=id=>document.getElementById("wedding-"+id);
    const form=at("love-form"), points=at("love-points"), save=form.querySelector("button"), status=at("status");
    const keyOf=who=>who && JSON.stringify([who.id,who.accountId,who.cid]);
    let data=null, owner=null, loading=null, seq=0, saving=false, pending=null;
    function sync() {
        const who=gm.getCharacter(), state=gm.getStatus();
        save.disabled=points.disabled=!data || !who || keyOf(who)!==owner || !data.editable ||
            !state.adminReady || !!GmTarget.issue(who) || state.busy || saving;
        at("refresh").disabled=saving||!!loading;
    }
    function draw() {
        at("summary").hidden=form.hidden=!data;
        if (data) {
            at("state").textContent=data.stateLabel;
            at("partner").textContent=data.partnerName||"暂无";
            at("balance").textContent=data.lovePoints+" / "+data.maxLovePoints;
            points.max=data.maxLovePoints;
            points.value=data.lovePoints;
        }
        sync();
    }
    async function load() {
        const who=gm.getCharacter(), key=keyOf(who);
        if (loading && loading===key) return;
        const ticket=++seq;
        data=null;
        loading=owner=key;
        draw();
        status.textContent=who?"读取中…":"请选择角色。";
        if (!who) return;
        try {
            const result=await api("characters/"+who.id+"/wedding");
            if (ticket!==seq || keyOf(gm.getCharacter())!==key) return;
            if (String(result.characterId)!==String(who.id)) throw Error("角色已变化，请重新读取。");
            data=result;
            status.textContent=data.editable?"":"账号离线时可以设置心意点。";
            draw();
        } catch (error) { if (ticket===seq) status.textContent=error.message; }
        finally { if (ticket===seq) { loading=null; sync(); } }
    }
    form.onsubmit=async event=>{
        event.preventDefault();
        const who=gm.getCharacter(), next=points.valueAsNumber;
        if (!data || owner!==keyOf(who) || save.disabled || !form.reportValidity() ||
            !Number.isInteger(next) || next<0 || next>data.maxLovePoints || next===data.lovePoints) return;
        const ticket=seq, key=JSON.stringify([owner,data.revision,next]);
        if (pending?.key!==key) pending={key,requestId:crypto.randomUUID()};
        saving=true;sync();
        try {
            await api("characters/"+who.id+"/wedding",{requestId:pending.requestId,revision:data.revision,lovePoints:next});
            pending=null;
            if (ticket!==seq) return;
            await load();
            if (ticket+1===seq && data?.lovePoints===next) status.textContent="心意点已保存。";
        } catch (error) {
            if (ticket!==seq) return;
            if (error.reason==="gm_revision_changed") await load();
            if (keyOf(gm.getCharacter())===keyOf(who)) status.textContent=error.message;
        } finally {saving=false;sync();}
    };
    at("refresh").onclick=load;
    document.querySelector('[data-tab="wedding"]').addEventListener("click",()=>{
        if (!saving || keyOf(gm.getCharacter())!==owner) load();
    });
    document.addEventListener("dnf100:character-selected",()=>{
        if (!panel.hidden) load();
        else { ++seq; loading=owner=data=null; }
    });
    document.addEventListener("dnf100:state-changed",sync);
})();
