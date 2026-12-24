"use strict";(()=>{const P=document.querySelector('[data-panel="equip-options"]');if(!P)return;const m=e=>document.getElementById(e),U=m("eo-reload"),V=m("eo-search"),W=m("eo-category"),$=m("eo-status"),A=m("eo-empty"),L=m("eo-empty-text"),M=m("eo-body"),X=m("eo-list-count"),N=m("eo-list"),K=m("eo-detail-icon"),B=m("eo-detail-title"),Q=m("eo-detail-meta"),D=m("eo-detail-badge"),R=m("eo-lock-warning"),Y=m("eo-form"),C=m("eo-sections"),Z=m("eo-save"),H=m("eo-reset"),I=m("eo-write-hint");let f=null,j=null,y=null,l=null,v=!1,w=null;const O=e=>`${e.list}:${e.slot}:${e.itemId}`,T=()=>window.DNF100GMContext?.getCharacter?.()??null,ee=()=>typeof crypto?.randomUUID=="function"?crypto.randomUUID():"xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx".replace(/[xy]/g,e=>{const n=Math.random()*16|0;return(e==="x"?n:n&3|8).toString(16)});function c(e,n,t){const a=document.createElement(e);return n&&(a.className=n),t!==void 0&&(a.textContent=t),a}function k(e){return`${e.grade?`[${e.grade}] `:""}${e.label}`}function z(){if(!f?.items?.length)return null;if(y){const e=f.items.find(n=>O(n)===y);if(e)return e}return f.items[0]}function F(e){if(!e){l=null;return}l={remodelStage:e.remodel?e.remodel.currentStage:null,changeAbilityOptions:e.changeAbility?e.changeAbility.slots.map(n=>n.currentOption):null,mythologyGrades:e.mythology?e.mythology.map(n=>n.currentGrade>0?n.currentGrade:n.projectedGrade):null,residualMaterial:e.residualScent?e.residualScent.currentMaterial:null,residualOptions:e.residualScent?_(e.residualScent,e.residualScent.currentMaterial).map(n=>n.currentIndex>0?n.currentIndex:n.choices[0]?.id??0):null,ozmaGrades:e.ozmaRandom?e.ozmaRandom.slots.map(n=>n.currentGrade>0?n.currentGrade:n.projectedGrade):null}}function te(e,n){if(!e||!n)return 0;const t=(e.availableMaterials||[]).find(a=>a.template===n);return t?t.group:0}function _(e,n){const t=te(e,n);return t===3?e.synergySlots||[]:t===1?e.normalSlots||[]:[]}
function S(){
    const target=T(), status=window.DNF100GMContext?.getStatus?.(), item=z();
    const active=f?.online;
    const native=window.GmLastStatus?.nativeEditing===true;
    const onlineAllowed=native&&target?.online===true&&f?.online===true&&f?.editable===true;
    let issue="";
    if(!target||!item||!f||target.id!==j)issue="请重新读取当前角色的装备。";
    else if(!status?.adminReady)issue="请检查本机 GM 权限和服务状态。";
    else if(f.refusal||item.refusal||item.savedOptions)issue=f.refusal||item.refusal||"当前装备仅供查看。";
    else if(f.editable===false||(active&&!onlineAllowed))
        issue=native?"请回到城镇后刷新（不需要下线）。":"请先返回选角或退出游戏后再保存。";
    else if(item.locked)issue="装备已锁定或存在待确认的属性，请先在游戏中处理。";
    U.disabled=!!(v||w);
    Z.disabled=!!(issue||v||w||status?.busy);
    Z.title=issue;
    H.disabled=!!(v||w||!item||item.savedOptions||f?.catalogMissing);
    I.textContent=issue||(onlineAllowed?"词条会写入角色存档，重新选择角色后显示。":
        gmSaveText("重新进入角色后生效。","仅写入已核对的装备存档字段，游戏内效果需另行核对。"));
}
function ne(){const e=f?.items||[],n=(V.value||"").trim().toLowerCase(),t=W.value;return e.filter(a=>!(t&&!(a.categories||[]).includes(t)||n&&!`${a.name} ${a.locationLabel} ${a.itemId} ${(a.categories||[]).join(" ")}`.toLowerCase().includes(n)))}function q(){N.replaceChildren();const e=ne(),n=f?.items?.length||0;if(X.textContent=e.length===n?`共 ${n} 件`:`显示 ${e.length} / ${n} 件`,!e.length){N.append(c("p","hint","当前筛选条件下没有可自定义的词条装备。"));return}for(const [index,t] of e.entries()){const a=O(t),o=c("button","secondary");if(o.type="button",o.style.cssText="display:flex;align-items:center;gap:8px;text-align:left;padding:8px 10px;width:100%;justify-content:flex-start;"+(a===y?"outline:2px solid var(--accent,#d4a84f);background:rgba(212,168,79,0.14);":""),typeof createItemIcon=="function"){const p=createItemIcon(t.itemId,t.list);p.tabIndex=-1,o.append(p)}const i=c("div");i.style.cssText="min-width:0;flex:1";const s=c("div",`rarity-${t.rarity??0}`,(index+1)+". "+t.name);s.style.cssText="font-weight:600;white-space:nowrap;overflow:hidden;text-overflow:ellipsis";const r=[t.locationLabel];t.remodel?r.push(`改造+${t.remodel.currentStage}`):t.upgrade>0&&r.push(`${t.amplifyType>0?"增幅":"强化"}+${t.upgrade}`),t.savedOptions?r.push("只读"):t.locked&&r.push("已锁定");const d=c("div","hint",`${r.join(" · ")} · ${(t.categories||[]).join(" / ")}`);d.style.cssText="font-size:12px;margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis",i.append(s,d),o.append(i),o.onclick=()=>{y=a,F(t),q(),b()},N.append(o)}}function E(e,n,t,a){const o=c("fieldset");o.style.cssText="border:1px solid var(--border,rgba(255,255,255,.12));border-radius:8px;padding:12px;display:flex;flex-direction:column;gap:10px;margin:0";const i=c("div");i.style.cssText="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap";const s=c("div"),r=c("h4","",e);if(r.style.margin="0",s.append(r),n){const d=c("p","hint",n);d.style.margin="2px 0 0",s.append(d)}if(i.append(s),t&&a){const d=c("button","secondary",t);d.type="button",d.onclick=a,i.append(d)}return o.append(i),o}function b(){const e=z();if(C.replaceChildren(),K.replaceChildren(),!e||!l){B.textContent="请选择一件装备",Q.textContent="",D.hidden=!0,R.hidden=!0,S();return}if(y=O(e),typeof createItemIcon=="function"){const n=createItemIcon(e.itemId,e.list);n.tabIndex=-1,K.append(n)}
if(e.source){
    const source=c("small","hint","同版 PVF · "+e.source);
    source.style.overflowWrap="anywhere";
    C.append(source);
}
if(e.savedOptions){
    const a=e.savedOptions;
    B.textContent=e.name;
    Q.textContent=e.locationLabel+" · 装备 ID "+e.itemId;
    D.hidden=false; D.textContent="只读";
    R.hidden=true;
    const box=E("存档属性","下方显示已保存的编号和数值，未套用其他版本的词条表。");
    const rows=[["强化 / 锻造","+"+e.upgrade+" / +"+a.forge],
        ["增幅",e.amplifyType?"类型 "+e.amplifyType+" · "+a.amplificationValue:"无"],
        ["耐久度",a.durability],["附魔 ID",a.enchant||"无"],
        ["遴选编号",a.option||"无"],["待确认编号",a.pending||"无"],
        ["残香材料 ID",a.material||"无"],["自定义词条原值",a.grades]];
    if(a.mythology?.length)rows.push(["神话词条编号",a.mythology.join(" / ")]);
    a.seal?.forEach((x,i)=>rows.push(["魔法封印 "+(i+1),"#"+x.id+" · "+x.firstRatio+" / "+x.secondRatio]));
    for(const [label,value] of rows){
        const line=c("div");
        line.append(c("span","hint",label+"　"),c("strong","",String(value)));
        box.append(line);
    }
    C.append(box); S(); return;
}
if(B.className=`rarity-${e.rarity??0}`,B.textContent=e.name,Q.textContent=`${e.locationLabel} · 装备 ID ${e.itemId} · 支持：${(e.categories||[]).join("、")}`,D.hidden=!1,D.textContent=e.remodel?`改造 +${l.remodelStage}`:e.upgrade>0?`${e.amplifyType>0?"增幅":"强化"} +${e.upgrade}`:"基础",e.locked?(R.hidden=!1,R.textContent=e.refusal||"装备已锁定或存在待确认的属性，请先在游戏中处理。"):R.hidden=!0,e.remodel){const n=i=>{l.remodelStage=i,e.changeAbility&&l.changeAbilityOptions&&e.changeAbility.slots.forEach((s,r)=>{s.requiredRemodel>l.remodelStage&&(l.changeAbilityOptions[r]=0)}),b()},t=E("智慧的产物改造阶段",`当前改造 +${e.remodel.currentStage}，上限 +${e.remodel.maxStage}（改造 ≥ 6 / ≥ 7 可同步解锁下方改造遴选槽位）`,`一键满改 (+${e.remodel.maxStage})`,()=>n(e.remodel.maxStage)),a=c("div");a.style.cssText="display:flex;align-items:center;gap:10px;flex-wrap:wrap";const o=c("select");o.setAttribute("aria-label","改造阶段");for(let i=0;i<=e.remodel.maxStage;i++){const s=c("option","",i===0?"0 阶段（未改造）":`改造 +${i} 阶段`);s.value=String(i),s.selected=l.remodelStage===i,o.append(s)}if(o.onchange=()=>n(Number(o.value)),a.append(o),e.remodel.maxStage>=6)for(const i of[5,6,7].filter(s=>s<=e.remodel.maxStage)){const s=c("button","secondary",`改+${i}`);s.type="button",s.onclick=()=>n(i),a.append(s)}t.append(a),C.append(t)}if(e.changeAbility&&l.changeAbilityOptions){const n=e.changeAbility.type==="remodel",t=e.remodel?l.remodelStage:e.upgrade,a=E(n?"黑鸦之境 · 改造装备遴选":"黑鸦之境 · 圣者遴选",n?"按改造阶段逐槽解锁（槽 1 无门槛、槽 2 需改造 +6、槽 3 需改造 +7）；支持直接指定任意 PVF 合法词条与档位。":"可指定遴选词条类型与档位。若已有待确认的属性，请先在游戏中处理。","各槽拉满最高档",()=>{e.changeAbility.slots.forEach((o,i)=>{if(o.requiredRemodel>t||!o.choices.length){l.changeAbilityOptions[i]=0;return}const s=l.changeAbilityOptions[i],r=o.choices.find(u=>u.id===s),p=[...r?o.choices.filter(u=>u.group===r.group):o.choices].sort((u,g)=>g.tier-u.tier||g.id-u.id)[0];p&&(l.changeAbilityOptions[i]=p.id)}),b()});e.changeAbility.slots.forEach((o,i)=>{const s=o.requiredRemodel<=t,r=c("label");r.style.cssText="display:flex;flex-direction:column;gap:4px";const d=o.requiredRemodel>0?`遴选槽位 ${i+1}（需改造 +${o.requiredRemodel}，${s?"已解锁":"未解锁"}）`:`遴选槽位 ${i+1}`;r.append(c("span","",d));const p=c("select");p.disabled=!s;const u=c("option","",s?"0 · 未遴选 / 清除词条":`需改造 +${o.requiredRemodel} 解锁`);u.value="0",u.selected=!s||l.changeAbilityOptions[i]===0,p.append(u);for(const g of o.choices){const h=c("option","",k(g));h.value=String(g.id),h.selected=s&&l.changeAbilityOptions[i]===g.id,p.append(h)}p.onchange=()=>{l.changeAbilityOptions[i]=Number(p.value)},r.append(p),a.append(r)}),C.append(a)}if(e.mythology&&l.mythologyGrades){const n=E("神话专属词条（4 槽位）","每个槽位按本版 PVF mythoptions.lst 列出全部 D～S 档位及真实属性说明。","全词条一键拉满（最高档）",()=>{e.mythology.forEach((t,a)=>{const o=t.choices[t.choices.length-1];o&&(l.mythologyGrades[a]=o.id)}),b()});e.mythology.forEach((t,a)=>{const o=c("label");o.style.cssText="display:flex;flex-direction:column;gap:4px",o.append(c("span","",`神话词条 ${a+1}（目录 #${t.optionId}）`));const i=c("select");for(const s of t.choices){const r=c("option","",k(s));r.value=String(s.id),r.selected=l.mythologyGrades[a]===s.id,i.append(r)}i.onchange=()=>{l.mythologyGrades[a]=Number(i.value)},o.append(i),n.append(o)}),C.append(n)}if(e.residualScent){const n=e.residualScent,t=_(n,l.residualMaterial),a=E("希洛克武器残香（无形 / 协同残香与双词条）","可直接为 100 级史诗武器赋予无形残香或协同残香并定制 1、2 槽词条与最高档位，也可选择移除残香。",t.length?"残香双词条拉满最高档":null,t.length?()=>{l.residualOptions=t.map((r,d)=>{const p=l.residualOptions?.[d]??0,u=r.choices.find(x=>x.id===p),h=[...u?r.choices.filter(x=>x.group===u.group):r.choices].sort((x,J)=>J.tier-x.tier||J.id-x.id)[0];return h?h.id:r.choices[0]?.id??0}),b()}:null),o=c("label");o.style.cssText="display:flex;flex-direction:column;gap:4px",o.append(c("span","","残香类型"));const i=c("select"),s=c("option","","无残香（移除武器残香赋予）");s.value="0",s.selected=!l.residualMaterial,i.append(s);for(const r of n.availableMaterials||[]){const d=r.group===3?"协同残香":"无形残香",p=c("option","",`${r.name}（${d} · ID ${r.template}）`);p.value=String(r.template),p.selected=l.residualMaterial===r.template,i.append(p)}i.onchange=()=>{l.residualMaterial=Number(i.value);const r=_(n,l.residualMaterial);l.residualOptions=r.map((d,p)=>{const u=l.residualOptions?.[p]??0;return d.choices.some(g=>g.id===u)?u:d.currentIndex>0&&d.choices.some(g=>g.id===d.currentIndex)?d.currentIndex:d.choices[0]?.id??0}),b()},o.append(i),a.append(o),t.forEach((r,d)=>{const p=c("label");p.style.cssText="display:flex;flex-direction:column;gap:4px",p.append(c("span","",d===0?"残香词条 1（主词条）":"残香词条 2（附加词条）"));const u=c("select"),g=l.residualOptions?.[d]??0;for(const h of r.choices){const x=c("option","",k(h));x.value=String(h.id),x.selected=g===h.id,u.append(x)}u.onchange=()=>{l.residualOptions||(l.residualOptions=t.map(h=>h.choices[0]?.id??0)),l.residualOptions[d]=Number(u.value)},p.append(u),a.append(p)}),C.append(a)}if(e.ozmaRandom&&l.ozmaGrades){const n=E(`奥兹玛融合随机词条（来源：${e.ozmaRandom.sourceName}）`,"按本版 PVF randomoptions.lst 列出每个词条槽的 1～3 档属性。","奥兹玛词条一键拉满",()=>{e.ozmaRandom.slots.forEach((t,a)=>{const o=t.choices[t.choices.length-1];o&&(l.ozmaGrades[a]=o.id)}),b()});e.ozmaRandom.slots.forEach((t,a)=>{const o=c("label");o.style.cssText="display:flex;flex-direction:column;gap:4px",o.append(c("span","",`奥兹玛随机词条 ${a+1}（目录 #${t.listId}）`));const i=c("select");for(const s of t.choices){const r=c("option","",k(s));r.value=String(s.id),r.selected=l.ozmaGrades[a]===s.id,i.append(r)}i.onchange=()=>{l.ozmaGrades[a]=Number(i.value)},o.append(i),n.append(o)}),C.append(n)}S()}
async function G(){
    const target=T();
    const request={};
    w=request;
    S();
    const current=()=>w===request&&target?.id===T()?.id;
    try{
        if(!target){
            f=null;j=null;y=null;l=null;M.hidden=true;A.hidden=false;
            L.textContent="请先选择一个角色。";$.textContent="未选择角色";
            return;
        }
        $.textContent="正在读取角色词条装备…";
        const data=await api(`characters/${target.id}/equipment-options`);
        if(!current())return;
        f=data;j=target.id;
        const intro=P.querySelector(":scope > p.hint");
        if(intro)intro.textContent=data.catalogMissing?data.refusal:
            "依照本版词条表修改圣者遴选及残香；其他装备只读。在线角色请先回到城镇。";
        if(!data.items?.length){
            y=null;l=null;M.hidden=true;A.hidden=false;
            L.textContent=data.refusal||"当前角色的已穿戴装备和背包中没有可修改词条的装备。";
            $.textContent="已读取 0 件词条装备";
            return;
        }
        A.hidden=true;M.hidden=false;
        const item=data.items.find(row=>O(row)===y)||data.items[0];
        y=O(item);F(item);q();b();
        $.textContent=`已读取 ${data.items.length} 件装备`+(data.catalogMissing?" · 只读":"");
        if(data.items.some(row=>row.savedOptions)&&typeof getItemDisplay==="function"){
            Promise.allSettled(data.items.filter(row=>row.savedOptions).map(async row=>{
                const info=await getItemDisplay(row.itemId);
                if(info?.name)row.name=info.name;
                row.rarity=info?.rarity??0;
            })).then(()=>{if(data===f&&target.id===T()?.id){q();b();}});
        }
    }catch(error){
        if(!current())return;
        f=null;l=null;M.hidden=true;A.hidden=false;
        L.textContent=$.textContent=error.notImplemented?`未实现：${error.message}`:error.message;
    }finally{
        if(w===request){w=null;S()}
    }
}
let retry=null;
Y.addEventListener("submit",async event=>{
    event.preventDefault();
    S();
    if(Z.disabled||!l)return;
    const target=T(),item=z();
    const data={revision:f.revision,list:item.list,slot:item.slot,itemId:item.itemId};
    if(item.instanceId)data.instanceId=item.instanceId;
    if(item.remodel)data.remodelStage=l.remodelStage;
    if(item.changeAbility&&l.changeAbilityOptions)data.changeAbilityOptions=l.changeAbilityOptions;
    if(item.mythology&&l.mythologyGrades)data.mythologyGrades=l.mythologyGrades;
    if(item.residualScent){
        data.residualMaterial=l.residualMaterial??0;
        if(data.residualMaterial>0&&l.residualOptions?.length)data.residualOptions=l.residualOptions;
    }
    if(item.ozmaRandom&&l.ozmaGrades)data.ozmaGrades=l.ozmaGrades;
    const key=JSON.stringify([target.id,data]);
    if(retry?.key!==key)retry={key,requestId:ee()};
    data.requestId=retry.requestId;
    v=true;S();$.textContent=`正在保存「${item.name}」词条…`;
    try{
        const result=await api(`characters/${target.id}/equipment-options`,data);
        retry=null;
        message(result.message||`已保存「${item.name}」的词条设置${result.replay?"（重复请求已确认）":""}。`,
            result.readBack===false?"warning":"success",result.readBack===false?"已保存，请刷新核对":undefined);
        if(T()?.id===target.id)await Promise.all([G(),loadInventory()]);
    }catch(error){
        if(error.confirmed&&error.httpStatus<500&&error.httpStatus!==408)retry=null;
        message(error.message,"error");
        if(T()?.id===target.id){
            $.textContent=error.message;
            if(["gm_revision_changed","gm_item_changed","gm_equipment_options_item_missing","gm_account_online"].includes(error.reason))
                await Promise.all([G(),loadInventory()]);
        }
    }finally{
        v=false;S();
    }
});
H.onclick=()=>{const e=z();e&&(F(e),b(),$.textContent=`已还原「${e.name}」当前存档词条`)},U.onclick=()=>G(),V.oninput=()=>q(),W.onchange=()=>q(),document.querySelector('[data-tab="equip-options"]')?.addEventListener("click",()=>G()),document.addEventListener("dnf100:character-selected",()=>{T()?.id!==j&&(y=null,f=null,l=null),P.hidden?S():G()}),document.addEventListener("dnf100:state-changed",S)})();
