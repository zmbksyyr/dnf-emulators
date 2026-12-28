const mailView={owner:null,rows:[],selected:new Set(),filter:"all",offset:0,matched:0,sequence:0,loading:false,error:"",deletion:null};
const mailEl=id=>document.getElementById(id);
function mailNode(tag,text,css){
    const node=document.createElement(tag);
    if(text!==undefined)node.textContent=text;
    if(css)node.className=css;
    return node;
}
function mailState(row){
    if(row.cancelled)return "cancelled";
    if(row.deleted)return "deleted";
    if(row.known!==true&&!window.GmCopy?.active)return "unknown";
    if(row.claimed)return "claimed";
    if(row.expired)return "expired";
    return row.itemId>0&&row.count>0||row.gold>0?"pending":"empty";
}
const mailStateNames={cancelled:"已撤销",deleted:"已删除",claimed:"已领取",expired:"已过期",pending:"待领取",empty:"无附件",unknown:"状态不明"};
const mailName=row=>row.itemName||row.display?.name||(row.itemId?"物品 #"+row.itemId:row.gold?"金币 "+Number(row.gold).toLocaleString("zh-CN"):"无附件");
const mailDeleteOpen=()=>{
    const available=window.GmCapabilities?.implemented("mail.delete");
    return window.GmCopy?.active?available!==false:available===true;
};
// 选中是本地操作。能否提交删除必须以后端当前角色、城镇和版本的回执为准。
function mailSelectable(row){
    if(row.deleted||row.cancelled)return false;
    if(window.GmCopy?.active)return !row.saved&&row.deletable!==false;
    return row.saved===false&&typeof row.id==="string"&&(row.selectable??(row.known===true||row.deletable===true));
}
const mailDeletable=row=>mailSelectable(row)&&(window.GmCopy?.active||row.deletable===true&&typeof row.revision==="string");
function filteredMail(){
    const query=mailEl("mail-query").value.trim().toLowerCase();
    return mailView.rows.filter(row=>(mailView.filter==="all"?!row.deleted:mailState(row)===mailView.filter)
        &&[row.id,row.itemId,mailName(row),row.sender,row.senderCharacterId,row.senderCid,row.recipientName,row.recipientCharacterId,row.recipientCid].join(" ").toLowerCase().includes(query));
}
function mailBlocked(){
    return busy||!onlineAdminReady||mailView.loading||!!mailView.error||mailView.owner!==selected?.id||!mailDeleteOpen();
}
window.updateMailControls=function(){
    const disabled=mailBlocked();
    const choices=filteredMail().filter(mailSelectable),count=mailView.selected.size,all=mailEl("mail-select-all");
    const denied=choices.find(row=>mailView.selected.has(row.id)&&!mailDeletable(row));
    const issue=denied ? denied.refusal||"请刷新邮箱，确认可删除状态" : "";
    const remove=mailEl("mail-delete-selected");
    remove.disabled=disabled||!count||!!denied||count>100;
    remove.textContent=count?"删除所选邮件（"+count+"）":"删除所选邮件";
    remove.title=issue;
    all.disabled=mailView.loading||!choices.length;
    all.checked=choices.length>0&&choices.every(row=>mailView.selected.has(row.id));
    all.indeterminate=count>0&&!all.checked;
    document.querySelectorAll("[data-mail-delete]").forEach(node=>node.disabled=disabled);
    mailEl("mail-delete-confirm").disabled=disabled;
    mailEl("mail-refresh").disabled=busy||mailView.loading;
    const notice=count>100?"单次删除最多 100 封，请缩小选择范围":issue||
        (mailView.filter==="deleted"?"已删除记录仅供查阅":mailView.matched&&!choices.length?"没有可选择的邮件":"");
    mailEl("mail-selection").textContent=["共 "+mailView.matched+" 封",count?"已选 "+count+" 封":"",notice].filter(Boolean).join(" · ");
};
let renderMailPager;
document.addEventListener("DOMContentLoaded",()=>{
    const panel=document.querySelector("[data-panel=mail]");
    const pager=mailNode("div");
    pager.innerHTML='<button type="button" id="mail-prev" class="secondary">上一页</button><span id="mail-page"></span><button type="button" id="mail-next" class="secondary">下一页</button>';
    panel.querySelector(".mail-manager-footer").prepend(pager);
    const header=mailEl("mail-select-all").closest("th");
    header.before(mailNode("th","序号","mail-ordinal"));
    const label=mailNode("label",undefined,"mail-select-label");
    label.append(mailEl("mail-select-all"),"全选");
    header.append(label);
    panel.querySelector(".mail-footnote").textContent=window.GmCopy?.active
        ?"全选包含筛选后的其他页。删除未领取的邮件会同时丢弃附件和金币。单次最多删除 100 封。"
        :"全选包含筛选后的其他页，跳过收藏及受保护邮件。支持在线和离线删除。单次最多删除 100 封。";
    renderMailPager=window.GmCatalogLayout.pager("mail",offset=>{
        mailView.offset=offset;
        renderMail();
    });
    renderMail();
});
// 邮件编号不展示；发件人与收件人分列显示，角色只显示 CID；GM 邮件发件人只显示 GM。
function mailSenderText(row){
    const name=row.sender==="S7 GM"?"GM":row.sender||"未知";
    return row.senderSystem?name:name+" · CID "+(row.senderCid??"—");
}
function mailRecipientText(row){
    return (row.recipientName||selected?.name||"未知")+" · CID "+(row.recipientCid??"—");
}
function renderMail(){
    const list=mailEl("mail-records"),matches=filteredMail();
    mailView.matched=matches.length;
    const size=list.closest(".mail-table-wrap").clientHeight && renderMailPager ? window.GmCatalogLayout.size("mail") : 8;
    const last=Math.max(0,matches.length-1);
    const offset=mailView.offset=Math.floor(Math.min(mailView.offset,last)/size)*size;
    const rows=matches.slice(offset,offset+size);
    const allowed=new Set(matches.filter(mailSelectable).map(row=>row.id));
    for(const id of mailView.selected)if(!allowed.has(id))mailView.selected.delete(id);
    renderMailPager?.(offset,size,matches.length);
    list.replaceChildren();
    const deleted=mailView.rows.filter(row=>row.deleted).length;
    mailEl("mail-total-count").textContent=mailView.rows.length-deleted;
    mailEl("mail-deleted-count").textContent=deleted;
    for(const key of ["pending","claimed"])mailEl("mail-"+key+"-count").textContent=mailView.rows.filter(row=>mailState(row)===key).length;
    if(mailView.loading||mailView.error||!rows.length){
        const tr=mailNode("tr"),td=mailNode("td",undefined,"mail-empty");
        td.colSpan=8;
        td.append(mailNode("strong",mailView.loading?"正在读取邮件…":mailView.error?"邮件读取失败":mailView.rows.length?"没有匹配的邮件":"暂无邮件"),
            mailNode("p",mailView.error||(mailView.loading?"请稍候":mailView.rows.length?"试试其他状态或清空搜索条件。":"从发放物品或暖暖搭配房发送后，可在这里查看。")));
        tr.append(td);list.append(tr);
    }else for(const [index,row] of rows.entries()){
        const tr=mailNode("tr"),pick=mailNode("td"),attachment=mailNode("td"),state=mailNode("td"),action=mailNode("td");
        const checkbox=mailNode("input"),group=mailNode("div",undefined,"mail-attachment"),info=mailNode("div");
        checkbox.type="checkbox";
        checkbox.checked=mailView.selected.has(row.id);
        checkbox.disabled=!mailSelectable(row);
        checkbox.setAttribute("aria-label","选择邮件 "+row.id);
        const toggle=()=>{
            if(!mailSelectable(row))return;
            if(mailView.selected.delete(row.id))checkbox.checked=false;
            else{mailView.selected.add(row.id);checkbox.checked=true;}
            tr.classList.toggle("mail-row-selected",checkbox.checked);
            window.updateMailControls();
        };
        checkbox.title=checkbox.disabled?row.refusal||"":"";
        checkbox.onchange=toggle;
        tr.onclick=event=>{if(!event.target.closest("button,input,a")&&!String(getSelection()))toggle()};
        tr.classList.toggle("mail-row-selected",checkbox.checked);
        pick.append(checkbox);
        info.append(mailNode("strong",mailName(row)),mailNode("small",row.itemId?"#"+row.itemId+" · 数量 × "+row.count+(row.gold?" · 金币 "+Number(row.gold).toLocaleString("zh-CN"):""):row.sender?"发信人 "+row.sender:""));
        if(row.refusal&&!row.deleted)info.title=row.refusal;
        info.querySelector("strong").title=mailName(row);
        if(row.itemId||row.gold)group.append(createItemIcon(row.itemId||0,row.display?.rarity ?? row.rarity,info.querySelector("strong")));
        group.append(info);attachment.append(group);
        const status=mailState(row),date=new Date(Number(row.createdAt)*1000);
        state.append(mailNode("span",mailStateNames[status],"mail-badge "+status));
        if(mailDeletable(row)){
            const button=mailNode("button","删除","mail-delete-link");
            button.type="button";button.dataset.mailDelete=row.id;button.onclick=()=>confirmMailDelete([row.id]);
            action.append(button);
        }
        const sender=mailNode("td",mailSenderText(row),row.senderSystem?"mail-party-sender mail-party-system":"mail-party-sender"),recipient=mailNode("td",mailRecipientText(row));
        sender.title=sender.textContent;recipient.title=recipient.textContent;
        tr.append(mailNode("td",offset+index+1,"mail-ordinal"),pick,attachment,sender,recipient,mailNode("td",Number.isNaN(date.getTime())?"—":date.toLocaleString("zh-CN",{hour12:false}),"mail-date"),state,action);
        list.append(tr);
    }
    window.updateMailControls();
}
async function loadMail(quiet=false){
    const id=selected?.id;
    if(id==null)return;
    if (mailView.loading && !mailView.dirty && mailView.owner===id) return;
    mailView.dirty=false;
    const sequence=++mailView.sequence;
    mailView.deletion=null;
    mailEl("mail-delete-dialog").close();
    if(mailView.owner!==id){
        mailView.owner=id;mailView.rows=[];mailView.selected.clear();mailView.offset=0;mailView.filter="all";mailEl("mail-query").value="";
        document.querySelectorAll("[data-mail-filter]").forEach(node=>node.setAttribute("aria-pressed",String(node.dataset.mailFilter==="all")));
    }
    if(quiet!==true){mailView.loading=true;mailView.error="";renderMail();}
    try{
        const rows=await api("characters/"+id+"/mail");
        if(selected?.id!==id||sequence!==mailView.sequence)return;
        await Promise.allSettled(rows.filter(row=>row.itemId&&!row.itemName).map(async row=>{row.display=await getItemDisplay(row.itemId)}));
        if(selected?.id!==id||sequence!==mailView.sequence)return;
        mailView.rows=rows;mailView.error="";
    }catch(error){
        if(selected?.id!==id||sequence!==mailView.sequence)return;
        mailView.rows=[];mailView.error=error.message;
    }finally{
        if(selected?.id===id&&sequence===mailView.sequence){mailView.loading=false;renderMail()}
    }
}
function confirmMailDelete(ids){
    if(mailBlocked())return;
    const rows=mailView.rows.filter(row=>ids.includes(row.id)&&mailDeletable(row));
    if(!rows.length||rows.length>100||rows.length!==ids.length)return;
    const pending=rows.filter(row=>mailState(row)==="pending");
    // 副本按角色版本校验，附件作废须随确认结果显式提交。本服按邮件版本校验。
    const mailIds=rows.map(row=>row.id);
    const payload=window.GmCopy?.active
        ? {mailIds:mailIds.sort((a,b)=>a-b),discardMailAttachments:pending.length>0}
        : {mailIds,revision:rows[0].revision};
    mailView.deletion={owner:selected.id,payload};
    mailEl("mail-delete-dialog").returnValue="";
    const names=list=>list.slice(0,5).map(mailName).join("、")+(list.length>5?" 等":"");
    mailEl("mail-delete-description").textContent="将删除「"+selected.name+"」的 "+rows.length+" 封邮件："+names(rows)+"。"+
        (pending.length?"其中 "+pending.length+" 封还没领取，里面的物品和金币会一起作废，不会进背包。":"");
    mailEl("mail-delete-confirm").textContent=pending.length?"连同附件一起删除":"确认删除";
    mailEl("mail-delete-dialog").showModal();
}
mailEl("mail-delete-dialog").addEventListener("close",async()=>{
    const entry=mailView.deletion;
    mailView.deletion=null;
    if(mailEl("mail-delete-dialog").returnValue==="confirm"&&entry&&selected?.id===entry.owner&&!mailBlocked())
        await manage("delete-mail",entry.payload);
});
mailEl("mail-select-all").onchange=event=>{
    mailView.selected.clear();
    if(event.target.checked)for(const row of filteredMail().filter(mailSelectable))mailView.selected.add(row.id);
    renderMail();
};
mailEl("mail-delete-selected").onclick=()=>confirmMailDelete([...mailView.selected]);
mailEl("mail-query").oninput=()=>{mailView.offset=0;mailView.selected.clear();renderMail()};
document.querySelectorAll("[data-mail-filter]").forEach(button=>button.onclick=()=>{
    mailView.filter=button.dataset.mailFilter;mailView.offset=0;mailView.selected.clear();
    document.querySelectorAll("[data-mail-filter]").forEach(node=>node.setAttribute("aria-pressed",String(node===button)));
    renderMail();
});
