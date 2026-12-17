"use strict";(()=>{const i=window.DNF100GMContext,l=e=>document.getElementById(e),a=(e,t,n)=>{const o=document.createElement(e);return t&&(o.className=t),n!==void 0&&(o.textContent=n),o},w=e=>{const t=a("span","arad-glyph");return t.innerHTML=uiIcon(e),t},x=document.querySelector(".tool-header"),m=document.querySelector(".tool-navigation"),R=l("workspace"),ie=l("detail"),se=l("tool-page"),ce=R.querySelector(":scope > aside"),Y={overview:["角色总览","overview"],inventory:["背包与装备","inventory"],"equip-options":["词条自定义","custom"],cargo:["仓库","cubes"],give:["发放装备","items"],stackables:["发放物品","items"],weiyang:["未央幻境","weiyang"],mail:["邮件记录","mail"],mercenary:["阿拉德佣兵","activities"],wedding:["婚姻与心意点","quests"],quests:["任务管理","quests"],wardrobe:["暖暖搭配房","wardrobe"],market:["交易市场","items"],"raid-progress":["攻坚与周常","dungeons"],"dungeon-rules":["副本难度","dungeons"],"drop-rates":["掉落与疲劳","items"],"event-center":["活动中心与网吧特权","activities"],"guild-hall":["公会管理","fame"]};document.body.classList.add("arad-app"),document.title="DNF 100CN · 阿拉德管理局";let g="dark",p="on";try{g=localStorage.getItem("gm-arad-theme")||g,p=localStorage.getItem("gm-arad-motion")||p}catch{}document.documentElement.dataset.theme=g,document.documentElement.dataset.motion=p;const s=a("aside","arad-sidebar");s.id="arad-sidebar",s.setAttribute("aria-label","功能导航");const k=a("a","arad-brand");k.href="#overview",k.innerHTML='<img src="assets/arad/dnf-logo.png" alt="地下城与勇士"><span>DNF 100CN</span>',k.onclick=e=>{e.preventDefault(),m.querySelector("[data-tab=overview]").click()},k.querySelector("img").onerror=function(){this.remove()};const u=a("input","arad-nav-search");u.type="search",u.placeholder="查找功能",u.setAttribute("aria-label","查找功能"),s.append(k,u,m),document.body.prepend(s);const de=[["核心",["overview","inventory","cargo","give","stackables","mail","quests"]]],q=new Map([...m.querySelectorAll("[data-tab]")].map(e=>[e.dataset.tab,e]));for(const[e,t]of de){const n=a("p","arad-nav-label",e);m.append(n);for(const o of t){const r=q.get(o);if(!r)continue;const d=Y[o];r.replaceChildren(w(d[1]),a("span","",d[0])),r.title=d[0],m.append(r)}}const keepTabs=new Set(de.flatMap(([,tabs])=>tabs));for(const [name,button] of q)if(!keepTabs.has(name)){button.remove();q.delete(name)}const H=a("p","arad-nav-empty","没有匹配的功能");H.hidden=!0,m.append(H),u.oninput=()=>{let e=0;q.forEach(t=>{t.hidden=!t.textContent.includes(u.value.trim()),t.hidden||e++}),H.hidden=e>0,m.querySelectorAll(".arad-nav-label").forEach(t=>t.hidden=!!u.value)};const J=a("div","arad-preferences"),y=a("button","","浅色模式"),S=a("button","","界面动效");y.type=S.type="button";function z(){document.documentElement.dataset.theme=g,document.documentElement.dataset.motion=p,y.textContent=g==="dark"?"切换浅色":"切换深色",y.setAttribute("aria-label",y.textContent+"主题"),S.setAttribute("aria-pressed",String(p==="on")),S.textContent=p==="on"?"动效 · 开":"动效 · 关";try{localStorage.setItem("gm-arad-theme",g),localStorage.setItem("gm-arad-motion",p)}catch{}}y.onclick=()=>{g=g==="dark"?"light":"dark",z()},S.onclick=()=>{p=p==="on"?"off":"on",z()},J.append(y,S),s.append(J),z();const Q=a("div","arad-main");document.body.insertBefore(Q,x),Q.append(x,document.querySelector(".operation-context"),R);const le=x.querySelector("h1"),c=a("button","arad-menu","☰");c.type="button",c.setAttribute("aria-label","打开功能导航"),c.setAttribute("aria-controls",s.id),c.setAttribute("aria-expanded","false"),x.prepend(c);const f=a("button","arad-scrim");f.type="button",f.hidden=!0,f.setAttribute("aria-label","关闭功能导航"),document.body.append(f);function A(){const e=s.classList.contains("is-open");s.classList.remove("is-open"),s.inert=innerWidth<=760,f.hidden=!0,c.setAttribute("aria-expanded","false"),e&&c.focus()}c.onclick=()=>{s.inert=!1,s.classList.add("is-open"),f.hidden=!1,c.setAttribute("aria-expanded","true"),u.focus()},f.onclick=A,matchMedia("(max-width:760px)").addEventListener("change",A),document.addEventListener("keydown",e=>{e.key==="Escape"&&s.classList.contains("is-open")&&(A(),c.focus()),(e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==="k"&&(e.preventDefault(),innerWidth<=760?c.click():u.focus())});const h=a("dialog","arad-character-dialog");h.setAttribute("aria-labelledby","arad-character-title");const U=a("header","arad-dialog-head"),X=a("h2","","切换角色");X.id="arad-character-title";const E=a("button","","×");E.type="button",E.setAttribute("aria-label","关闭角色选择"),E.onclick=()=>h.close(),U.append(X,E),h.append(U,ce),document.body.append(h);const L=a("button","arad-character-open secondary","切换角色");L.type="button",L.onclick=()=>{i.getStatus().busy||(h.showModal(),l("search").focus())},l("tool-character").closest("label").after(L),l("tool-character").closest("label").classList.add("arad-native-character");const G=a("section","arad-empty");G.innerHTML="<h2>欢迎来到阿拉德管理局</h2><p>连接服务端并选择角色，开始管理这次冒险。</p>",ie.append(G),l("selected").classList.add("arad-legacy-selected");const I=document.querySelector("[data-panel=overview]"),N=a("div","arad-metrics");const selectedIdentity=a("p","gm-selected-identity");I.prepend(selectedIdentity,N);
const M=[];
for(const [id,label,icon,key] of [
    ["level","角色等级","fame","level"], ["exp","角色经验","fame","experience"],
    ["gold","角色金币","gold","gold"], ["cera","账号点券","cash","cera"]
]){
    const form=l(id+"-form"),input=l(id),dialog=a("dialog","arad-value-dialog");
    dialog.setAttribute("aria-label",form.querySelector("h3").textContent);
    const card=a("button","arad-metric");
    card.type="button";
    card.dataset.tone=id;
    card.setAttribute("aria-haspopup","dialog");
    card.append(w(icon),a("span","arad-metric-label",label),a("strong","arad-metric-value","—"));
    N.append(card);
    const cancel=a("button","secondary","取消"),actions=a("div","arad-dialog-actions");
    const response=a("p","arad-value-response"),owner=a("p","gm-value-owner");
    const notice=a("p","gm-town-notice"),reload=a("button","secondary","刷新角色状态");
    const submit=form.querySelector("[type=submit]");
    cancel.type=reload.type="button";
    reload.onclick=()=>{if(!i.getStatus().busy){dialog.close();l("refresh").click()}};
    actions.append(cancel,reload,submit);
    response.setAttribute("role","status");
    form.querySelector("h3").after(owner);
    form.append(notice,response,actions);
    dialog.append(form);
    document.body.append(dialog);
    const recharge=id==="cera";
    if(recharge){
        input.oninput=()=>{
            const balance=i.getCharacter()?.cera??0,amount=input.valueAsNumber;
            l("cera-preview").textContent=input.validity.valid
                ?"预计到账后余额："+(balance+amount).toLocaleString("zh-CN")
                :input.value?"请输入不超过 "+Number(input.max).toLocaleString("zh-CN")+" 的正整数。":"";
        };
        for(const preset of l("cera-presets").children)preset.onclick=()=>{
            input.value=preset.value;
            input.oninput();
            input.focus();
        };
    }
    card.onclick=()=>{
        const character=i.getCharacter(),status=i.getStatus();
        if(!character||status.busy)return;
        const current=Number(character[key]);
        owner.textContent=character.name+" · "+(gmIdentityText(character)||"账号 "+character.accountId)+"　当前"+label+"："+current.toLocaleString("zh-CN");
        input.value=recharge?"":String(current);
        if(recharge){
            input.max=String((window.GmCapabilities?.limits.maximumCera??2147483647)-current);
            for(const preset of l("cera-presets").children)preset.disabled=Number(preset.value)>Number(input.max);
            input.oninput();
        }
        response.textContent="";
        delete response.dataset.tone;
        dialog.showModal();
        D();
        if(!recharge)window.GmNumeric?.enhance(input);
        input.focus();
        input.select();
    };
    cancel.onclick=()=>{if(!i.getStatus().busy)dialog.close()};
    dialog.addEventListener("cancel",event=>{if(i.getStatus().busy)event.preventDefault()});
    M.push({id,dialog,card,input,key,response,notice,reload,submit});
}
const B=[];for(const[e,t,n,o]of[["可用技能点","sp","set-sp","remainingSp"],["可用 TP","custom","set-tp","remainingTp"]]){const r=a("button","arad-metric");r.type="button",r.dataset.tone=t,r.append(w(t),a("span","arad-metric-label",e),a("strong","arad-metric-value","—")),r.dataset.progressAction=n,r.onclick=()=>window.GmProgression?.open(n),N.append(r),B.push({card:r,key:o})}const P=I.querySelector(".cards");P&&!P.children.length&&P.remove();const Z=a("div","arad-overview-grid"),_=a("section","arad-equipped"),ee=a("div","arad-overview-side"),te=a("div","arad-equipped-head"),pe=a("h3","","已穿戴装备"),W=a("button","secondary","打开背包 ↗"),F=a("div","arad-equipped-items"),T=a("p","hint");W.type="button",W.onclick=()=>q.get("inventory").click(),te.append(pe,W),_.append(te,F,T);const C=I.querySelector(".gm-progression");if(C&&ee.append(C),Z.append(_,ee),N.after(Z),C){C.querySelector("h3").textContent="角色操作";const e=C.querySelector(".progression-actions"),t={grow:"fame","complete-quests":"quests","unlock-special-slots":"unlock","set-sp":"sp","set-tp":"custom","black-diamond":"cubes",expertjob:"magical","reset-skills":"strength","reset-fatigue":"fatigue","pvp-exp":"strength","pvp-rank":"fame"};for(const r of e.querySelectorAll("button")){const d=r.textContent;r.replaceChildren(w(t[r.dataset.progressAction]),a("span","",d)),r.setAttribute("aria-haspopup","dialog")}
for(const [id,label,icon] of [["level","修改等级","fame"],["cera","充值点券","cash"]]){
    const editor=M.find(item=>item.id===id),button=a("button","gm-value-action");
    button.type="button";
    button.dataset.editor=id;
    button.setAttribute("aria-haspopup","dialog");
    button.append(w(icon),a("span","",label));
    button.onclick=()=>editor.card.click();
    editor.shortcut=button;
    e.prepend(button);
}
const n=I.querySelector(".character-danger"),o=n?.querySelector("button");if(o){o.replaceChildren(w("delete"),a("span","","删除角色")),o.setAttribute("aria-haspopup","dialog"),o.title="删除角色前需输入完整角色名确认",e.append(o);const r=n.querySelector(".hint");r&&document.querySelector(".character-delete-dialog .hint").before(r),n.remove()}}const ue=".drop-access input[type=checkbox],#quick-room-enabled,#wardrobe-xbrz,#wardrobe-job-filter,#wardrobe-permanent-filter";for(const e of document.querySelectorAll(ue)){const t=a("span","arad-switch"),n=a("span","arad-switch-track");n.setAttribute("aria-hidden","true"),e.before(t),t.append(e,n),e.setAttribute("role","switch");const o=e.closest("label");o&&o.classList.add("arad-switch-label")}function K(){F.replaceChildren();const e=i.getCharacter()?.id;if(e==null||inventoryView.owner!==e||inventoryView.loading){T.textContent="正在读取角色装备…";return}if(inventoryView.error){T.textContent=inventoryView.error;return}const t=inventoryItems().filter(inventoryIsWornEquipment);T.textContent=t.length?"悬停查看物品属性 · 点击进入背包详情":"当前没有已穿戴装备。";for(const n of t){const o=a("button","arad-equipped-item"),r=createItemIcon(n.itemId,n.listType);o.type="button",o.dataset.itemId=n.itemId,r.tabIndex=-1,o.setAttribute("aria-label",inventoryName(n)+"，查看背包详情"),o.append(r,a("span",`rarity-${n.display?.rarity??0}`,inventoryName(n))),o.onclick=()=>{q.get("inventory").click(),inventoryView.chosen=inventoryKey(n),renderInventory()},F.append(o)}}document.addEventListener("dnf100:inventory-rendered",K);let ae=0;function D(){const e=i.getCharacter(),t=i.getStatus();G.hidden=!!e,L.disabled=t.busy;
const identity=gmIdentityText(e);
selectedIdentity.hidden=!identity;
selectedIdentity.textContent=identity?e.name+" · "+identity:"";
L.title=selectedIdentity.textContent;
for(const editor of M){
    const {card,shortcut,dialog,key,input,notice,reload,submit}=editor;
    card.disabled=!e||t.busy;
    if(shortcut)shortcut.disabled=card.disabled;
    card.querySelector("strong").textContent=e?Number(e[key]).toLocaleString("zh-CN"):"—";
    if(!dialog.open)continue;
    const problem=!t.adminReady?(window.GmLastStatus?.message||"GM 写入暂不可用，请检查本机授权与服务状态。")
        :!canEditCharacterValue(submit.form,e)?"请用该角色进入城镇，刷新角色状态后再操作。"
        :editor.id==="cera"&&Number(input.max)<1?"账号点券已达上限。":"";
    notice.textContent=problem||(e.online?"":e.accountOnline?"同账号有其他角色在线，能否保存以服务端检查结果为准。"
        :"角色离线，提交后直接保存，下次登录即可生效。");
    notice.hidden=!notice.textContent;
    reload.hidden=!problem;
    reload.disabled=t.busy;
    submit.disabled=!!problem||t.busy;
}
window.GmCapabilities?.updateProgressControls?.()}async function ne(){const e=++ae,t=i.getCharacter()?.id;if(B.forEach(n=>n.card.querySelector("strong").textContent="—"),t!==void 0)try{const n=await i.api(`/api/characters/${t}/progress`);if(e!==ae||i.getCharacter()?.id!==t)return;B.forEach(o=>o.card.querySelector("strong").textContent=n[o.key]==null?"—":Number(n[o.key]).toLocaleString("zh-CN"))}catch{}}function O(){const e=se.value;le.textContent=Y[e]?.[0]||"管理控制台",q.forEach((n,o)=>{o===e?n.setAttribute("aria-current","page"):n.removeAttribute("aria-current")}),A(),hideItemTooltip();const t=document.querySelector(`[data-panel="${e}"]`);t&&document.documentElement.dataset.motion!=="off"&&!matchMedia("(prefers-reduced-motion: reduce)").matches&&t.animate([{opacity:0,transform:"translateY(9px)"},{opacity:1,transform:"translateY(0)"}],{duration:260,easing:"cubic-bezier(.2,.8,.2,1)"})}m.addEventListener("click",e=>{e.target.closest("[data-tab]")&&queueMicrotask(O)}),document.addEventListener("dnf100:character-selected",()=>{h.open&&h.close(),M.forEach(e=>{e.dialog.open&&!i.getStatus().busy&&e.dialog.close()}),D(),O(),ne(),K()}),document.addEventListener("dnf100:state-changed",D),document.addEventListener("dnf100:characters-updated",D),document.addEventListener("dnf100:operation-finished",e=>{for(const t of M)t.dialog.open&&e.detail.path.endsWith("/"+t.id)&&(t.response.textContent=e.detail.message,e.detail.state==="success"?t.dialog.close():t.response.dataset.tone="error")}),D(),O(),ne(),K()})();
