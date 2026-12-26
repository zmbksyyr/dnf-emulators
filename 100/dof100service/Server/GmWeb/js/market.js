"use strict";(()=>{const u=window.DNF100GMContext,w=document.querySelector("[data-panel=market]"),t=e=>document.getElementById("market-"+e),y=e=>Number(e).toLocaleString("zh-CN"),x=new Intl.DateTimeFormat("zh-CN",{timeZone:"Asia/Shanghai",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",hourCycle:"h23"});let l=null,c=0,d=0,f=!1,g=null;const p=new Map,a=t("confirmation"),b=()=>t("venue").value,v=()=>t("scope").value==="mine",m=()=>!!(l?.canWrite&&!l.readOnly&&!u.getStatus().busy&&!f);function h(){t("open-offer").disabled=!m(),t("submit-offer").disabled=!m(),t("confirm").disabled=!m(),t("rows").querySelectorAll("button").forEach(e=>e.disabled=!m())}
function readonlyItem(cell,row){
    const fallback="#"+row.item;
    cell.textContent=row.name?row.name+" · "+fallback:fallback;
    if(!row.name&&typeof getItemDisplay==="function"){
        getItemDisplay(row.item).then(item=>{
            if(cell.isConnected&&item?.name&&item.name!=="物品 "+fallback)cell.textContent=item.name+" · "+fallback;
        }).catch(()=>{ /* Keep the template ID when the local catalog is unavailable. */ });
    }
}
function k(){
    const rows=t("rows"),readOnly=l.readOnly===true;
    t("open-offer").hidden=readOnly;
    w.querySelector("thead th:last-child").textContent=readOnly?"归属":"操作";
    rows.replaceChildren(...l.offers.slice(0,50).map(offer=>{
        const row=document.createElement("tr"),item=row.insertCell();
        if(readOnly||l.localAuction)readonlyItem(item,offer);
        else item.textContent=offer.name||"#"+offer.item;
        row.insertCell().textContent=y(offer.quantity);
        row.insertCell().textContent=offer.totalPrice==null?y(offer.unitPrice):y(offer.unitPrice)+"（总价 "+y(offer.totalPrice)+"）";
        row.insertCell().textContent=offer.expiresAt<=l.now?"已到期":x.format(new Date(offer.expiresAt*1000));
        const action=row.insertCell();
        if(readOnly)action.textContent=v()?"当前角色":offer.mine?"本账号":"其他账号";
        else if(l.localAuction&&!offer.editable)action.textContent=offer.totalPrice==null?"旧挂单 · 只读":
            offer.mine&&!v()?"本账号挂单":offer.hasBid?"已有竞价":"仅竞价";
        else if(v()||!offer.mine){
            const button=document.createElement("button");
            button.type="button";
            button.className="secondary";
            button.textContent=v()?"取回":"购买";
            button.onclick=()=>S(offer,v()?"withdraw":"buy");
            action.append(button);
        }else action.textContent="本账号挂单";
        return row;
    }));
    if(!rows.rows.length){
        const cell=rows.insertRow().insertCell();
        cell.colSpan=5;
        cell.textContent="没有挂单。";
    }
    t("previous").disabled=c===0;
    t("next").disabled=l.offers.length<=50;
    t("page").textContent="第 "+(c/50+1)+" 页";
    h();
}
async function s(){const e=++d,n=u.getCharacter();if(l=null,t("offer").hidden=!0,t("rows").replaceChildren(),t("page").textContent="第 "+(c/50+1)+" 页",t("previous").disabled=t("next").disabled=!0,t("status").textContent=n?"正在读取挂单…":"请选择角色。",h(),!!n)try{const o=new URLSearchParams({venue:b(),mine:v(),offset:c,item:t("item").value||0}),i=await api(`characters/${n.id}/market?${o}`);if(e!==d||u.getCharacter()?.id!==n.id)return;if(c>0&&i.offers.length===0){c-=50,await s();return}l=i,t("status").textContent=l.localAuction?
    (l.canWrite?"本服拍卖：可交易的普通背包物品可上架 24 小时。购买发邮箱，撤单退回背包。":"本服暂不支持摆摊操作，仅显示已有记录。"):l.readOnly?"此页仅供查询。请在游戏拍卖行操作普通物品挂单。":l.canWrite?"":"账号离线后可操作挂单。",k()}catch(o){e===d&&(t("status").textContent=o.message)}}async function C(e){const n=u.getCharacter();if(!n||!m())return;const o=JSON.stringify([n.id,e]);p.has(o)||p.set(o,{...e,requestId:crypto.randomUUID(),revision:l.revision}),f=!0,h();try{const i=await api(`characters/${n.id}/market`,p.get(o));p.delete(o),a.open&&a.close(),message(i.message),u.getCharacter()?.id===n.id&&await Promise.allSettled([s(),refresh()])}catch(i){i.confirmed&&i.httpStatus<500&&i.httpStatus!==408&&p.delete(o),a.open&&a.close(),u.getCharacter()?.id===n.id&&(i.httpStatus===409&&await s(),t("status").textContent=i.message)}finally{f=!1,h()}}function S(e,n){g={action:n,venue:b(),listingId:e.id,unitPrice:e.unitPrice};const o=n==="buy",local=l.localAuction;
if(local)Object.assign(g,{item:e.item,quantity:e.quantity,totalPrice:e.totalPrice});
t("confirm-title").textContent=o?"购买物品":"取回挂单",t("confirm-item").textContent=e.name||"#"+e.item,t("confirm-amount").hidden=!o,t("confirm-count").disabled=!o,t("confirm-count").max=String(e.quantity),t("confirm-count").min=local&&e.hasBid?String(e.quantity):"1";
t("confirm-count").value=t("confirm-count").min;const i=()=>t("confirm-summary").textContent=o?`支付 ${y(local&&Number(t("confirm-count").value)===e.quantity?e.totalPrice:Number(t("confirm-count").value)*e.unitPrice)} 金币，物品发送到邮箱。`:`剩余 ${y(e.quantity)} 件物品将发回当前角色${local?"背包":"邮箱"}。`;t("confirm-count").oninput=i,i(),a.showModal()}a.querySelector("form").onsubmit=e=>{e.preventDefault(),g&&C({...g,count:g.action==="buy"?Number(t("confirm-count").value):0})},a.querySelector("[data-close]").onclick=()=>{f||a.close()},a.addEventListener("cancel",e=>{f&&e.preventDefault()}),t("open-offer").onclick=async()=>{const e=u.getCharacter();if(!e||!m())return;const n=d;try{const o=await api(`characters/${e.id}/inventory`);if(n!==d||u.getCharacter()?.id!==e.id)return;const i=t("stock");i.replaceChildren(new Option("选择背包物品",""),...o.filter(r=>(l.localAuction?r.listType===0&&r.instance&&!r.locked&&!r.expired:[0,1,7].includes(r.listType))&&r.itemId>0&&r.count>0).map(r=>new Option(`${r.display?.name||r.name||"#"+r.itemId} · 格 ${r.slot}`,JSON.stringify([r.listType,r.slot,r.itemId,r.count,r.instance])))),t("offer").hidden=!1,i.focus()}catch(o){n===d&&(t("status").textContent=o.message)}},t("stock").onchange=()=>{t("offer-count").max=t("stock").value?JSON.parse(t("stock").value)[3]:1,t("offer-count").value=1},t("offer").onsubmit=e=>{if(e.preventDefault(),!t("stock").value)return;const[n,o,i,,instance]=JSON.parse(t("stock").value);
if(l.localAuction&&Number(t("offer-count").value)*Number(t("price").value)>2147483647){
    t("status").textContent="上架总价不能超过 2147483647 金币。";return;
}
C({...(l.localAuction?{instance}:{}),action:"offer",venue:b(),list:n,slot:o,item:i,count:Number(t("offer-count").value),unitPrice:Number(t("price").value)})},t("filter").onsubmit=e=>{e.preventDefault(),c=0,s()},t("venue").onchange=t("scope").onchange=()=>{c=0,s()},t("previous").onclick=()=>{c-=50,s()},t("next").onclick=()=>{c+=50,s()},document.querySelector("[data-tab=market]").addEventListener("click",()=>{c=0;s()}),document.addEventListener("dnf100:character-selected",()=>{w.hidden||(a.open&&a.close(),c=0,s())}),document.addEventListener("dnf100:state-changed",h)})();
