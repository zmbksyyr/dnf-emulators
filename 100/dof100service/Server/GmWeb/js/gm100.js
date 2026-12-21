"use strict";(()=>{const r=new Map,t=window.GmCapabilities={loaded:!1,limits:{},implemented:a=>r.has(a)?r.get(a).implemented===!0:void 0,note:a=>r.get(a)?.note||"",all:()=>[...r.values()]};let o=null;function f(){return o||t.loaded||(o=(async()=>{try{const a=await fetch("/api/capabilities");if(!a.ok)return;const e=await a.json();for(const s of e.items||[])r.set(s.key,s);t.limits={maximumLevel:e.maximumLevel,maximumGold:e.maximumGold,maximumCera:e.maximumCera,maximumMailItems:e.maximumMailItems},t.loaded=!0,g(),typeof lock=="function"&&lock()}catch{}finally{o=null}})()),o}function g(){const a=document.getElementById("level");a&&t.limits.maximumLevel&&(a.max=String(t.limits.maximumLevel));const e=document.getElementById("cera");e&&t.limits.maximumCera&&!gmLegacyMode()&&(e.max=String(t.limits.maximumCera));const i=document.getElementById("equipment-amplify")?.closest("label")?.querySelector("span");i&&t.implemented("give.amplify")===!1&&!i.textContent.includes("未实现")&&(i.textContent+="（未实现）"),u();const c=t.implemented("adventure.mercenary")===!1;document.querySelectorAll('[data-tab="mercenary"]').forEach(l=>{c?(l.dataset.closed="",l.title=`未实现：${t.note("adventure.mercenary")||"服务端尚未提供阿拉德佣兵"}`):(delete l.dataset.closed,l.removeAttribute("title"))}),typeof list=="function"&&list();const m=t.implemented("give.weiyang")===!1;document.querySelectorAll('[data-tab="weiyang"]').forEach(l=>{m?(l.dataset.closed="",l.title=`未实现：${t.note("give.weiyang")||"服务端尚未提供未央定制发放"}`):(delete l.dataset.closed,l.removeAttribute("title"))});const v=t.implemented("guild.hall")===!1;document.querySelectorAll('[data-tab="guild-hall"]').forEach(l=>{v?(l.dataset.closed="",l.title=`未实现：${t.note("guild.hall")||"服务端尚未提供公会管理"}`):(delete l.dataset.closed,l.removeAttribute("title"))});const w=t.implemented("character.equipment-options")===!1;document.querySelectorAll('[data-tab="equip-options"]').forEach(l=>{w?(l.dataset.closed="",l.title=`未实现：${t.note("character.equipment-options")||"服务端尚未提供装备词条自定义"}`):(delete l.dataset.closed,l.removeAttribute("title"))})}const p={grow:"character.growtype","complete-quests":"quest.complete","unlock-special-slots":"character.unlock","set-sp":"character.set-sp","set-tp":"character.set-tp","black-diamond":"account.black-diamond","reset-skills":"character.reset-skills","reset-fatigue":"character.fatigue",expertjob:"character.expertjob","creature-effect":"give.creature-effect","pvp-exp":"character.pvp-exp","pvp-rank":"character.pvp-rank"},h={expertjob:"character.expertjob.view","creature-effect":"character.creature-effect"},y=new Set(["grow","complete-quests","unlock-special-slots","set-sp","set-tp","black-diamond","reset-skills","reset-fatigue","expertjob","creature-effect","pvp-exp","pvp-rank"]);
const townActions=new Set(["set-sp","set-tp","reset-skills","reset-fatigue"]);
t.progressIssue=action=>{
    if(!t.loaded)return "正在读取服务端功能状态…";
    const key=h[action]&&t.implemented(h[action])!==true?h[action]:p[action];
    if(!y.has(action)||t.implemented(key)!==true||t.implemented(p[action])!==true)return t.note(key)||"服务端尚未提供这项操作。";
    const context=window.DNF100GMContext,character=context?.getCharacter(),status=context?.getStatus();
    if(!character)return "请先选择角色。";
    if(!status?.adminReady)return window.GmLastStatus?.message||"GM 写入暂不可用，请检查本机授权与服务状态。";
    if(status.busy)return "正在处理其他操作。";
    if(gmLegacyMode()&&townActions.has(action))return character.online?"":"请用该角色进入城镇，刷新角色状态后再操作。";
    if(action==="grow"&&window.GmLastStatus?.nativeEditing===true)
        return context.getCharacters().some(row=>row.online)?"转职或觉醒前，请让所有账号退出游戏，包括选角界面。":"";
    return character.accountOnline?"此账号有角色在游戏中，请先返回选角或退出游戏。":"";
};
function u(){
    document.querySelectorAll("[data-progress-action]").forEach(button=>{
        const action=button.dataset.progressAction,reason=t.progressIssue(action);
        if(action==="set-tp"&&button.closest(".progression-actions"))button.textContent=gmLegacyMode()?"设置当前 TP":"设置 TP 加成";
        button.disabled=!!reason;
        if(!t.loaded||!y.has(action)||t.implemented(p[action])!==true)button.dataset.closed="unimplemented";
        else delete button.dataset.closed;
        if(reason)button.title=reason;
        else button.removeAttribute("title");
    });
}
t.updateProgressControls=u;
const n=document.createElement("p");n.className="gm-api-banner",n.hidden=!0,n.setAttribute("role","status"),document.getElementById("detail")?.prepend(n);const x={notimplemented:"本地服务还没有提供 GM 接口（/gm/tool），角色、背包、修改与发放都会显示“未实现”，不会假装成功。",mismatch:"本地服务已重启或换了存档。为避免改错存档，请关闭本窗口，从登录器重新打开 GM 控制台。",offline:"暂时连不上本地服务，恢复后会自动刷新。"};function d(){const a=window.GmLastStatus,e=a?.configured?a.gmApi:null,s=window.DNF100GMContext?.getCharacter?.();let i=e&&x[e],c=e;(e==="mismatch"||e==="offline")&&(i=a.message||i),!i&&e==="ready"&&(!a.onlineMailReady||!a.onlineAdminReady)&&(i=a.message,c="limited"),!i&&!gmLegacyMode()&&s?.accountOnline&&(i=`账号「${s.accountName||s.accountId}」有角色在游戏中。普通装备和物品可发邮件。${a.nativeEditing&&s.online?"在城镇中可编辑符合条件的装备和背包物品。":"直接修改存档前，请先退出游戏。"}`,c="online"),n.hidden=!i,i&&(n.dataset.state=c,n.textContent=i),u(),e==="ready"&&f()}document.addEventListener("dnf100:state-changed",d),document.addEventListener("dnf100:character-selected",d),d()})();
