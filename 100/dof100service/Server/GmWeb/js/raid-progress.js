"use strict";
(() => {
    const gm=window.DNF100GMContext, {el,button,grid,setRows}=window.GmUI;
    const panel=document.querySelector("[data-panel=raid-progress]");
    const reload=panel.querySelector("[data-quota-reload]"), status=panel.querySelector("[role=status]");
    const sections=panel.querySelector("#quota-sections"), legacy=panel.querySelector("[data-legacy-raid-table]");
    const batch=Array.from(panel.querySelectorAll("[data-quota-reset]"));
    const clock=new Intl.DateTimeFormat("zh-CN",{timeZone:"Asia/Shanghai",hourCycle:"h23",hour:"2-digit",minute:"2-digit",second:"2-digit"});
    const headings={raid:"攻坚团本",weekly:"周常",daily_special:"今日特殊奖励次数"};
    const titles={raid:"全部攻坚团本次数",weekly:"全部周常与特殊限次副本",daily_special:"全部今日特殊奖励次数",all:"全部团本、周常与今日特殊奖励次数"};
    const requests=new Map(), actions=new Map(), activeScopes=new Set();
    const keyOf=role=>role && JSON.stringify([role.id,role.accountId,role.cid]);
    let seq=0, data=null, owner=null, loading=null, saving=false;

    function issue(scope,item) {
        const caps=window.GmCapabilities;
        if (caps?.loaded && caps.implemented("raid.quotas-reset")!==true)
            return "未实现："+(caps.note("raid.quotas-reset")||"服务端尚未提供次数刷新");
        if (!data || owner!==keyOf(gm.getCharacter())) return "请先读取当前次数。";
        if (!gm.getStatus().adminReady) return "本地服务的修改功能暂未开放。";
        if (!data.editable) return "当前不能修改。";
        if (item?.activeRun) return "该副本存在进行中的未结束局，请先通关、撤退或放弃。";
        if (activeScopes.has(scope)) return "所选范围内存在进行中的未结束局，请先在游戏内结束后再刷新。";
        return "";
    }
    function sync() {
        const locked=saving || gm.getStatus().busy || !!loading;
        reload.disabled=locked || !gm.getCharacter();
        function update(control,reason) {
            const disabled=locked || !!reason;
            if (control.disabled!==disabled) control.disabled=disabled;
            if (control.title!==reason) control.title=reason;
        }
        for (const control of batch) update(control,issue(control.dataset.quotaReset));
        // 状态事件中按键直接定位按钮，不对每一行重复扫描所有次数记录。
        const common=issue("keys");
        for (const [control,quota] of actions) update(control,common || (quota.activeRun?issue("keys",quota):""));
    }
    async function reset(scope,keys,title) {
        const role=gm.getCharacter();
        if (!role || !data || saving || gm.getStatus().busy) return;
        const item=keys && data.quotas.find(q=>q.key===keys[0]);
        const reason=issue(scope,item);
        if (reason) return message(reason,"warning");
        const snapshot=data;
        if (!await GmUI.confirm("确认为角色「"+role.name+"」重置「"+title+"」？\n（只重置本周期次数，成就、已领奖励和历史记录都保留）")) return;
        if (snapshot!==data || saving || loading || gm.getStatus().busy || issue(scope,item)) return;
        const requestKey=JSON.stringify([owner,data.revision,scope,keys]);
        if (!requests.has(requestKey)) requests.set(requestKey,{requestId:crypto.randomUUID(),revision:data.revision,scope,keys});
        saving=true; sync();
        const ticket=seq;
        try {
            const answer=await api("characters/"+role.id+"/dungeon-quotas/reset",requests.get(requestKey));
            requests.delete(requestKey);
            message(answer.message||"次数已重置。","success");
            // refresh 已通过角色选择事件读取新次数，仅在没有发出该事件时补读。
            if (typeof refresh==="function") await refresh();
            if (seq===ticket && !panel.hidden) await load();
        } catch (error) {
            if (error.notImplemented || error.confirmed&&error.httpStatus<500&&error.httpStatus!==408) requests.delete(requestKey);
            if (ticket===seq) status.textContent=error.message;
            const heading={gm_account_online:"请刷新角色",gm_quota_run_in_progress:"存在进行中局",gm_revision_changed:"数据已变化"};
            message(error.message,error.notImplemented?"warning":"error",heading[error.reason]);
        } finally { saving=false; sync(); }
    }
    function render(result) {
        const categories=new Map();
        for (const quota of result.quotas) {
            if (!categories.has(quota.category)) categories.set(quota.category,[]);
            categories.get(quota.category).push(quota);
            if (quota.activeRun) { activeScopes.add(quota.category); activeScopes.add("all"); }
        }
        const content=document.createDocumentFragment();
        for (const [key,items] of categories) {
            const part=el("section","quota-section"), heading=el("div","quota-section-heading");
            heading.append(el("h4","",headings[key]||key));
            const scroll=el("div","catalog-table-scroll"), view=grid(["玩法","重置周期","当前进度","说明","操作"],"catalog-table");
            view.dataset.cards="";
            view.dataset.widths="48|200|110|168|auto|86";
            setRows(view,items.map(entry=>{
                const name=el("strong");

                name.append(el("span","",entry.name),el("span","quota-badge",entry.scope==="account"?"账号":"角色"));
                if (entry.activeRun) name.append(el("span","quota-badge quota-badge-active","进行中"));
                const limited=entry.dailyLimit>0&&entry.dailyUsed>=entry.dailyLimit ||
                    entry.weeklyLimit>0&&entry.weeklyUsed>=entry.weeklyLimit || entry.rewardLimit>0&&entry.rewardUsed>=entry.rewardLimit;
                const action=button("重置",()=>reset("keys",[entry.key],entry.name),"mini secondary");
                action.dataset.quotaKey=entry.key;
                actions.set(action,entry);
                return {limited,active:!!entry.activeRun,cells:[name,entry.resetCycle,
                    {content:entry.summary||"—",className:limited?"raid-no-quota":""},
                    {content:entry.protectedNote||"—",className:"hint"},action]};
            }));

            scroll.append(view); part.append(heading,scroll); content.append(part);
        }
        sections.replaceChildren(content);
        sections.hidden=false;
        status.textContent="更新于 "+clock.format(new Date(result.updatedAt))+" · 今日 "+result.day+" · 本周从 "+result.week+" 06:00 起（北京时间）"+(result.online?" · 账号在线":"");
    }
    function renderLegacy(result) {
        setRows(panel.querySelector("#raid-grid"),result.raids.map(item=>{
            const day=1-item.dailyClears, week=item.weeklyLimit-item.weeklyClears;
            return [el("strong","",item.name),{content:day,className:day===0?"raid-no-quota":""},item.weeklyClears,
                {content:week,className:week===0?"raid-no-quota":""},item.hardWeeklyLimit===null?"—":item.weeklyHardClears+" / "+item.hardWeeklyLimit];
        }));

        legacy.hidden=false;
        status.textContent="更新于 "+clock.format(new Date(result.updatedAt))+" · 本周从 "+result.week+" 06:00 开始（旧服务端仅支持只读攻坚进度）";
    }
    async function load() {
        const role=gm.getCharacter(), key=keyOf(role);
        if (loading && loading===key) return;
        const ticket=++seq, current=()=>ticket===seq && key===keyOf(gm.getCharacter());
        data=null;
        owner=loading=key;
        actions.clear(); activeScopes.clear();
        sections.hidden=legacy.hidden=true;
        status.textContent=role?"正在读取攻坚与周常次数…":"请选择角色。";
        sync();
        if (!role) return;
        try {
            const result=await api("characters/"+role.id+"/dungeon-quotas");
            if (!current()) return;
            if (result.characterId!=null && String(result.characterId)!==String(role.id)) throw Error("角色已变化，请重新读取。");
            render(result);
            data=result;
        } catch (error) {
            if (!current()) return;
            if (!error.notImplemented) { status.textContent=error.message; return; }
            try {
                const result=await api("characters/"+role.id+"/raid-progress");
                if (current()) renderLegacy(result);
            } catch (failure) {
                if (current()) status.textContent=failure.notImplemented?"当前服务端尚未提供攻坚与周常进度。":failure.message;
            }
        } finally { if (ticket===seq) { loading=null; sync(); } }
    }
    reload.onclick=load;
    for (const control of batch) {
        const scope=control.dataset.quotaReset;
        control.onclick=()=>reset(scope,null,titles[scope]||scope);
    }
    document.querySelector("[data-tab=raid-progress]").addEventListener("click",load);
    document.addEventListener("dnf100:character-selected",()=>{
        if (!panel.hidden) load();
        else {++seq; data=owner=loading=null; actions.clear(); activeScopes.clear();}
    });
    document.addEventListener("dnf100:state-changed",sync);
})();
