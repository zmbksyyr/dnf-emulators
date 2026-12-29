"use strict";(()=>{const u=window.DNF100GMContext,w=document.querySelector("[data-panel=market]"),t=e=>document.getElementById("market-"+e),y=e=>Number(e).toLocaleString("zh-CN"),x=new Intl.DateTimeFormat("zh-CN",{timeZone:"Asia/Shanghai",month:"2-digit",day:"2-digit",hour:"2-digit",minute:"2-digit",hourCycle:"h23"});let l=null,c=0,d=0,f=!1,g=null;
let inventoryRead=null,refreshingCharacter=null;
// 挂单接口仅多读一项判断是否有下一页，不展示未提供的总数。
const pager=GmUI.pager(w.querySelector(".mail-manager-footer"),{
    label:"交易市场",prefix:"market",prevSuffix:"previous",size:50,adjacent:true,showCount:false,always:true,
    onPage:offset=>{c=offset;s()}
});
const makeReader=()=>window.GmUI?.singleFlight(api)??api;
let readMarket=makeReader();
const p=new Map,a=t("confirmation"),b=()=>t("venue").value,v=()=>t("scope").value==="mine",m=()=>!!(l?.canWrite&&!l.readOnly&&!u.getStatus().busy&&!f);function h(){t("open-offer").disabled=!m()||inventoryRead===d,t("submit-offer").disabled=!m(),t("confirm").disabled=!m(),GmUI.gridRows(t("rows")).forEach(row=>{const action=row.at(-1);if(action instanceof HTMLButtonElement)action.disabled=!m()})}
function readonlyItem(cell,row){
    const fallback="#"+row.item;
    cell.textContent=row.name?row.name+" · "+fallback:fallback;
    if(!row.name&&typeof getItemDisplay==="function"){
        getItemDisplay(row.item).then(item=>{
            if(item?.name&&item.name!=="物品 "+fallback)cell.textContent=item.name+" · "+fallback;
        }).catch(()=>{ /* Keep the template ID when the local catalog is unavailable. */ });
    }
}
function k(){
    const rows=t("rows"),readOnly=l.readOnly===true;
    t("open-offer").hidden=readOnly;
    const headers=GmUI.gridHeaders(rows), heading=readOnly?"归属":"操作";
    if(headers.at(-1)!==heading)GmUI.setHeaders(rows,[...headers.slice(0,-1),heading]);
    rows.style.setProperty("--gm-row-offset", c);
    pager.update(c+l.offers.length,c);
    GmUI.setRows(rows,l.offers.slice(0,50).map(offer=>{
        const item=document.createElement("span");
        if(readOnly||l.localAuction)readonlyItem(item,offer);
        else item.textContent=offer.name||"#"+offer.item;
        const price=offer.totalPrice==null?y(offer.unitPrice):y(offer.unitPrice)+"（总价 "+y(offer.totalPrice)+"）";
        const expires=offer.expiresAt<=l.now?"已到期":x.format(new Date(offer.expiresAt*1000));
        let action="本账号挂单";
        if(readOnly)action=v()?"当前角色":offer.mine?"本账号":"其他账号";
        else if(l.localAuction&&!offer.editable)action=offer.totalPrice==null?"旧挂单 · 只读":
            offer.mine&&!v()?"本账号挂单":offer.hasBid?"已有竞价":"仅竞价";
        else if(v()||!offer.mine){
            const own=v();
            action=GmUI.button(own?"取回":"购买",()=>S(offer,own?"withdraw":"buy"));
        }
        return [item,y(offer.quantity),price,expires,action];
    }),"没有挂单。");

    h();
}
async function s(){const e=++d,n=u.getCharacter();if(l=null,t("offer").hidden=!0,GmUI.setRows(t("rows"),[]),pager.clear(),t("status").textContent=n?"正在读取挂单…":"请选择角色。",h(),!!n)try{const o=new URLSearchParams({venue:b(),mine:v(),offset:c,item:t("item").value||0}),i=await readMarket(`characters/${n.id}/market?${o}`);if(e!==d||u.getCharacter()?.id!==n.id)return;if(c>0&&i.offers.length===0){c-=50,await s();return}l=i,t("status").textContent=l.localAuction?
    (l.canWrite?"本服拍卖：可交易的普通背包物品可上架 24 小时。购买发邮箱，撤单退回背包。":"本服暂不支持摆摊操作，仅显示已有记录。"):l.readOnly?"此页仅供查询。请在游戏拍卖行操作普通物品挂单。":l.canWrite?"":"当前仅供查询。",k()}catch(o){e===d&&(t("status").textContent=o.message)}}async function C(e){const n=u.getCharacter();if(!n||!m())return;const o=JSON.stringify([n.id,e]);p.has(o)||p.set(o,{...e,requestId:crypto.randomUUID(),revision:l.revision}),f=!0,h();try{const i=await api(`characters/${n.id}/market`,p.get(o));p.delete(o);
    if(a.open)GmUI.closeModal(a);
    readMarket=makeReader();
    message(i.message);
    // 并行刷新挂单和角色列表，忽略 refresh 返回的同一角色重复选择通知。
    if(u.getCharacter()?.id===n.id){
        refreshingCharacter=n.id;
        try{await Promise.allSettled([s(),refresh()])}
        finally{refreshingCharacter=null}
    }}catch(i){i.confirmed&&i.httpStatus<500&&i.httpStatus!==408&&p.delete(o),a.open&&GmUI.closeModal(a),u.getCharacter()?.id===n.id&&(i.httpStatus===409&&(readMarket=makeReader(),await s()),t("status").textContent=i.message)}finally{f=!1,h()}}function S(e,n){g={action:n,venue:b(),listingId:e.id,unitPrice:e.unitPrice};const o=n==="buy",local=l.localAuction;
if(local)Object.assign(g,{item:e.item,quantity:e.quantity,totalPrice:e.totalPrice});
t("confirm-title").textContent=o?"购买物品":"取回挂单",t("confirm-item").textContent=e.name||"#"+e.item,t("confirm-amount").hidden=!o,t("confirm-count").disabled=!o,t("confirm-count").max=String(e.quantity),t("confirm-count").min=local&&e.hasBid?String(e.quantity):"1";
t("confirm-count").value=t("confirm-count").min;const i=()=>t("confirm-summary").textContent=o?`支付 ${y(local&&Number(t("confirm-count").value)===e.quantity?e.totalPrice:Number(t("confirm-count").value)*e.unitPrice)} 金币，物品发送到邮箱。`:`剩余 ${y(e.quantity)} 件物品将发回当前角色${local?"背包":"邮箱"}。`;t("confirm-count").oninput=i,i(),GmUI.openModal(a)}a.querySelector("form").onsubmit=e=>{e.preventDefault(),g&&C({...g,count:g.action==="buy"?Number(t("confirm-count").value):0})},a.querySelector("[data-close]").onclick=()=>{f||GmUI.closeModal(a)},a.addEventListener("cancel",e=>{f&&e.preventDefault()}),t("open-offer").onclick=async()=>{const e=u.getCharacter();if(!e||!m()||inventoryRead===d)return;
    const n=inventoryRead=d;
    h();
    try{const o=await api(`characters/${e.id}/inventory`);if(n!==d||u.getCharacter()?.id!==e.id)return;const i=t("stock");i.replaceChildren(new Option("选择背包物品",""),...o.filter(r=>(l.localAuction?r.listType===0&&r.instance&&!r.locked&&!r.expired:[0,1,7].includes(r.listType))&&r.itemId>0&&r.count>0).map(r=>new Option(`${r.display?.name||r.name||"#"+r.itemId} · 格 ${r.slot}`,JSON.stringify([r.listType,r.slot,r.itemId,r.count,r.instance])))),t("offer").hidden=!1,i.focus()}catch(o){n===d&&(t("status").textContent=o.message)}
    finally{if(inventoryRead===n){inventoryRead=null;h()}}
},t("stock").onchange=()=>{t("offer-count").max=t("stock").value?JSON.parse(t("stock").value)[3]:1,t("offer-count").value=1},t("offer").onsubmit=e=>{if(e.preventDefault(),!t("stock").value)return;const[n,o,i,,instance]=JSON.parse(t("stock").value);
if(l.localAuction&&Number(t("offer-count").value)*Number(t("price").value)>2147483647){
    t("status").textContent="上架总价不能超过 2147483647 金币。";return;
}
C({...(l.localAuction?{instance}:{}),action:"offer",venue:b(),list:n,slot:o,item:i,count:Number(t("offer-count").value),unitPrice:Number(t("price").value)})},t("filter").onsubmit=e=>{e.preventDefault(),c=0,s()},t("venue").onchange=t("scope").onchange=()=>{c=0,s()},document.querySelector("[data-tab=market]").addEventListener("click",()=>{c=0;s()}),document.addEventListener("dnf100:character-selected",()=>{
    if(refreshingCharacter!=null&&refreshingCharacter===u.getCharacter()?.id&&!w.hidden)return;
    refreshingCharacter=null;
    if(a.open)GmUI.closeModal(a);
    g=null;
    c=0;
    if(!w.hidden)s();
    else{
        ++d;
        l=null;
        t("offer").hidden=true;
        GmUI.setRows(t("rows"),[]);
        h();
    }
}),document.addEventListener("dnf100:state-changed",h)})();
