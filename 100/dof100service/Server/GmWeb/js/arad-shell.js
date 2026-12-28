"use strict";(()=>{const i=window.DNF100GMContext,l=e=>document.getElementById(e),a=(e,t,n)=>{const o=document.createElement(e);return t&&(o.className=t),n!==void 0&&(o.textContent=n),o},x=document.querySelector(".tool-header"),m=document.querySelector(".tool-navigation"),R=l("workspace"),ie=l("detail"),se=l("tool-page"),ce=R.querySelector(":scope > aside"),Y={overview:"角色总览","equip-options":"词条自定义",cargo:"仓库",stackables:"物品发送",weiyang:"未央幻境",mail:"邮件管理",mercenary:"阿拉德佣兵",wedding:"婚姻与心意点",quests:"任务管理",wardrobe:"暖暖搭配房",market:"交易市场","raid-progress":"攻坚与周常",premiums:"会员契约","dungeon-rules":"副本难度","drop-rates":"掉落与疲劳","save-values":"活动与存档数值","event-center":"活动中心与网吧",gifts:"创号与上线赠送",clears:"通关记录与播报",assist:"内辅管理","self-loop":"自循环商店","guild-hall":"公会管理","account-manager":"账号管理","item-query":"道具查询","hot-update":"数值热更新","auction-bot":"拍卖行机器人","channel-manager":"频道管理","pickup-announce":"拾取播报"};document.body.classList.add("arad-app"),document.title="DNF 100CN · 阿拉德管理局";let g="light",p="on";try{g=localStorage.getItem("gm-arad-theme")||g,p=localStorage.getItem("gm-arad-motion")||p}catch{}document.documentElement.dataset.theme=g,document.documentElement.dataset.motion=p;
const q=new Map([...m.querySelectorAll("[data-tab]")].map(button=>[button.dataset.tab,button]));
for (const [key,button] of q) button.dataset.gmTitle = Y[key] || button.textContent;
// 原按钮保留页面切换、懒加载和角色校验。可见的菜单与页签由 Vben 统一渲染。
m.hidden=true;
const Q=a("div","arad-main"),le=x.querySelector("h1");
document.body.insertBefore(Q,x);
Q.append(x,document.querySelector(".operation-context"),R);
const h=a("dialog","arad-character-dialog");h.setAttribute("aria-labelledby","arad-character-title");const U=a("header","arad-dialog-head"),X=a("h2","","切换角色");X.id="arad-character-title";const E=a("button","","关闭");E.type="button",E.setAttribute("aria-label","关闭角色选择"),E.onclick=()=>h.close(),U.append(X,E),h.append(U,ce),document.body.append(h);const L=a("button","arad-character-open secondary","切换角色");L.type="button",L.onclick=()=>{i.getStatus().busy||(h.showModal(),l("search").focus())},l("tool-character").closest("label").after(L),l("tool-character").closest("label").classList.add("arad-native-character");const G=a("section","arad-empty");G.innerHTML="<h2>欢迎来到阿拉德管理局</h2><p>连接服务端并选择角色，开始管理这次冒险。</p>",ie.append(G),l("selected").classList.add("arad-legacy-selected");const I=document.querySelector("[data-panel=overview]"),N=a("div","arad-metrics");const selectedIdentity=a("p","gm-selected-identity");I.prepend(selectedIdentity,N);const M=[];for(const[e,t,n,o]of[["level","角色等级","fame","level"],["exp","角色经验","fame","experience"],["gold","角色金币","gold","gold"],["cera","账号点券","cash","cera"]]){const r=l(e+"-form"),d=l(e),b=a("dialog","arad-value-dialog");b.setAttribute("aria-label","设置"+t);const v=a("button","arad-metric");v.type="button",v.dataset.tone=e,v.append(a("span","arad-metric-label",t),a("strong","arad-metric-value","—")),N.append(v);const $=a("button","secondary","取消");$.type="button";const j=a("div","arad-dialog-actions"),me=r.querySelector("[type=submit]");j.append($,me),r.append(j);const recipient=a("p","gm-value-target");
r.querySelector("h3").after(recipient);
const V=a("p","arad-value-response");V.setAttribute("role","status"),j.before(V),b.append(r),document.body.append(b);let oe="",re=null;v.onclick=()=>{
    const role=i.getCharacter();
    if(!role||i.getStatus().busy)return;
    oe=d.value;
    re=role.id;
    const balance=role[o]!=null&&Number.isFinite(Number(role[o]))?"当前"+t+" "+Number(role[o]).toLocaleString("zh-CN"):"";
    recipient.textContent=[role.name,GmTarget.display(role),balance].filter(Boolean).join(" · ");
    V.textContent="";
    b.showModal();
    window.GmNumeric?.enhance(d);
    d.focus();
},$.onclick=()=>{i.getStatus().busy||b.close()},b.addEventListener("cancel",ge=>{i.getStatus().busy&&ge.preventDefault()}),b.addEventListener("close",()=>{re===i.getCharacter()?.id&&(d.value=e==="cera"&&gmLegacyMode()?"":String(i.getCharacter()?.[o]??oe))}),M.push({dialog:b,card:v,input:d,key:o,response:V,id:e})}const B=[];for(const[e,t,n,o]of[["可用技能点","sp","set-sp","remainingSp"],["TP 加成","custom","set-tp","bonusTp"]]){const r=a("button","arad-metric");r.type="button",r.dataset.tone=t,r.append(a("span","arad-metric-label",e),a("strong","arad-metric-value","—")),r.dataset.progressAction=n,r.onclick=()=>window.GmProgression?.open(n),N.append(r),B.push({card:r,key:o})}const P=I.querySelector(".cards");P&&!P.children.length&&P.remove();
const Z=a("div","arad-overview-grid"),ee=a("div","arad-overview-side");
const C=I.querySelector(".gm-progression");
ee.append(N);
Z.append(I.querySelector(".inventory-manager"),ee);
I.append(Z);
if(C){ee.append(C);C.querySelector("h3").textContent="角色操作";const e=C.querySelector(".progression-actions");for(const r of e.querySelectorAll("button")){const d=r.textContent;const premium=r.id==="premium-open";r.replaceChildren(a("span","",d));if(!premium)r.setAttribute("aria-haspopup","dialog")}const n=I.querySelector(".character-danger"),o=n?.querySelector("button");if(o){o.replaceChildren(a("span","","删除角色")),o.setAttribute("aria-haspopup","dialog"),o.title="删除角色前需输入完整角色名确认",e.append(o);const r=n.querySelector(".hint");r&&document.querySelector(".character-delete-dialog .hint").before(r),n.remove()}}const ue=".drop-access input[type=checkbox],#quick-room-enabled,#wardrobe-xbrz,#wardrobe-job-filter,#wardrobe-permanent-filter";for(const e of document.querySelectorAll(ue)){const t=a("span","arad-switch"),n=a("span","arad-switch-track");n.setAttribute("aria-hidden","true"),e.before(t),t.append(e,n),e.setAttribute("role","switch");const o=e.closest("label");o&&o.classList.add("arad-switch-label")}
let ae=0;function D(){const e=i.getCharacter(),t=i.getStatus();G.hidden=!!e,L.disabled=t.busy;
const identity=GmTarget.display(e);
selectedIdentity.hidden=!identity;
selectedIdentity.textContent=identity?e.name+" · "+identity:"";
L.title=selectedIdentity.textContent;
for(const n of M){
    const issue=GmTarget.issue(e);
    n.card.disabled=!e||!t.adminReady||t.busy||!!issue;
    n.card.title=issue;
    n.card.querySelector("strong").textContent=e?Number(e[n.key]).toLocaleString("zh-CN"):"—";
    if(n.dialog.open&&window.GmOperationActivity?.pending())n.response.textContent="正在等待服务端确认…";
}
const tp=B.find(item=>item.card.dataset.progressAction==="set-tp");
tp.key=gmLegacyMode()?"remainingTp":"bonusTp";
tp.card.querySelector(".arad-metric-label").textContent=gmLegacyMode()?"可用 TP":"TP 加成";
window.GmCapabilities?.updateProgressControls?.();
}async function ne(){
    const e=++ae,t=i.getCharacter()?.id;
    B.forEach(n=>n.card.querySelector("strong").textContent="—");
    window.GmOverviewActions?.setProgress(null);
    if(t!==void 0)try{
        const n=await i.api(`/api/characters/${t}/progress`);
        if(e!==ae||i.getCharacter()?.id!==t)return;
        window.GmOverviewActions?.setProgress(n);
        B.forEach(o=>o.card.querySelector("strong").textContent=n[o.key]==null?"—":Number(n[o.key]).toLocaleString("zh-CN"));
    }catch{}
}
function O(){
    const e=se.value;
    le.textContent=Y[e]||"管理控制台";
    q.forEach((n,o)=>{o===e?n.setAttribute("aria-current","page"):n.removeAttribute("aria-current")});
    hideItemTooltip();
}
m.addEventListener("click",e=>{e.target.closest("[data-tab]")&&queueMicrotask(O)}),document.addEventListener("dnf100:character-selected",()=>{h.open&&h.close(),M.forEach(e=>{e.dialog.open&&!i.getStatus().busy&&e.dialog.close()}),D(),hideItemTooltip()}),document.addEventListener("dnf100:state-changed",D),document.addEventListener("dnf100:characters-updated",D),document.addEventListener("dnf100:operation-finished",e=>{for(const t of M)t.dialog.open&&e.detail.path.endsWith("/"+t.id)&&(t.response.textContent=e.detail.message,e.detail.state==="success"?t.dialog.close():t.response.dataset.tone="error")}),D(),O();
window.GmRoleData.loadProgress=ne;
window.GmRoleData.open();
})();
