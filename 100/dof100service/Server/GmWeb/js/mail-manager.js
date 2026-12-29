const mailView={owner:null,rows:[],selected:new Set(),filter:"all",offset:0,matched:0,sequence:0,loading:false,error:"",deletion:null,scope:"current",account:"",key:""};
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
// 全服/账号记录每行自带所属角色与版本，同样可勾选删除；复制工作区仅当前角色可删。
const mailRowKey=row=>mailView.scope==="current"?row.id:String(row.recipientCharacterId)+":"+row.id;
function mailSelectable(row){
    if(row.deleted||row.cancelled)return false;
    if(mailView.scope!=="current"){
        if(window.GmCopy?.active)return false;
        return row.recipientCharacterId!=null&&row.deletable===true&&typeof row.revision==="string"&&row.saved===false;
    }
    if(window.GmCopy?.active)return !row.saved&&row.deletable!==false;
    return row.saved===false&&typeof row.id==="string"&&(row.selectable??(row.known===true||row.deletable===true));
}
const mailDeletable=row=>mailSelectable(row)&&(window.GmCopy?.active||row.deletable===true&&typeof row.revision==="string");
function filteredMail(){
    const query=mailEl("mail-query").value.trim().toLowerCase();
    return mailView.rows.filter(row=>(mailView.filter==="all"?!row.deleted:mailState(row)===mailView.filter)
        &&[row.id,row.itemId,mailName(row),row.sender,row.senderCharacterId,row.senderCid,row.recipientName,row.recipientCharacterId,row.recipientCid,row.recipientAccount,row.recipientUid].join(" ").toLowerCase().includes(query));
}
function mailBlocked(){
    if(busy||!onlineAdminReady||mailView.loading||!!mailView.error||!mailDeleteOpen())return true;
    return mailView.scope==="current"&&mailView.owner!==selected?.id;
}
window.updateMailControls=function(){
    const disabled=mailBlocked();
    const choices=filteredMail().filter(mailSelectable),count=mailView.selected.size,all=mailEl("mail-select-all");
    const denied=choices.find(row=>mailView.selected.has(mailRowKey(row))&&!mailDeletable(row));
    const issue=denied ? denied.refusal||"请刷新邮箱，确认可删除状态" : "";
    const remove=mailEl("mail-delete-selected");
    remove.disabled=disabled||!count||!!denied||count>100;
    remove.textContent=count?"删除所选邮件（"+count+"）":"删除所选邮件";
    remove.title=issue;
    all.disabled=mailView.loading||!choices.length;
    all.checked=choices.length>0&&choices.every(row=>mailView.selected.has(mailRowKey(row)));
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
    // 存档副本只含当前角色的邮箱，不提供跨账号范围。
    if(window.GmCopy?.active)mailEl("mail-scope").closest(".mail-scope").hidden=true;
    mailEl("mail-scope").onchange=()=>setMailScope(mailEl("mail-scope").value);
    mailEl("mail-account").onchange=()=>{
        mailView.account=mailEl("mail-account").value;mailView.selected.clear();mailView.offset=0;loadMail(false);
    };
    renderMail();
});
// 邮件编号不展示；发件人与收件人分列显示，角色只显示 CID；GM 邮件发件人只显示 GM。
function mailSenderText(row){
    const name=row.sender==="S7 GM"?"GM":row.sender||"未知";
    return row.senderSystem?name:name+" · CID "+(row.senderCid??"—");
}
function mailRecipientName(row){
    return row.recipientName||selected?.name||"未知";
}
function mailRecipientTitle(row){
    return mailRecipientName(row)+" · CID "+(row.recipientCid??"—");
}
function mailRecipientMeta(row){
    return "账号 "+(row.recipientAccount||"—")+" · UID "+(row.recipientUid??"—");
}
function renderMail(){
    const list=mailEl("mail-records"),matches=filteredMail();
    mailView.matched=matches.length;
    const size=list.closest(".mail-table-wrap").clientHeight && renderMailPager ? window.GmCatalogLayout.size("mail") : 8;
    const last=Math.max(0,matches.length-1);
    const offset=mailView.offset=Math.floor(Math.min(mailView.offset,last)/size)*size;
    const rows=matches.slice(offset,offset+size);
    const allowed=new Set(matches.filter(mailSelectable).map(mailRowKey));
    for(const id of mailView.selected)if(!allowed.has(id))mailView.selected.delete(id);
    renderMailPager?.(offset,size,matches.length);
    list.replaceChildren();
    const deleted=mailView.rows.filter(row=>row.deleted).length;
    mailEl("mail-total-count").textContent=mailView.rows.length-deleted;
    mailEl("mail-deleted-count").textContent=deleted;
    for(const key of ["pending","claimed"])mailEl("mail-"+key+"-count").textContent=mailView.rows.filter(row=>mailState(row)===key).length;
    if(mailView.loading||mailView.error||!rows.length){
        const tr=mailNode("tr"),td=mailNode("td",undefined,"mail-empty"),noAccount=mailView.scope==="account"&&!mailView.account;
        td.colSpan=8;
        td.append(mailNode("strong",mailView.loading?"正在读取邮件…":mailView.error?"邮件读取失败":noAccount?"请选择账号":mailView.rows.length?"没有匹配的邮件":mailView.scope==="all"?"全服暂无邮件记录":mailView.scope==="account"?"该账号暂无邮件记录":"暂无邮件"),
            mailNode("p",mailView.error||(mailView.loading?"请稍候":noAccount?"选择账号后查看该账号下所有角色的邮件记录。":mailView.rows.length?"试试其他状态或清空搜索条件。":"从发放物品或暖暖搭配房发送后，可在这里查看。")));
        tr.append(td);list.append(tr);
    }else for(const [index,row] of rows.entries()){
        const tr=mailNode("tr"),pick=mailNode("td"),attachment=mailNode("td"),state=mailNode("td"),action=mailNode("td");
        const checkbox=mailNode("input"),group=mailNode("div",undefined,"mail-attachment"),info=mailNode("div");
        checkbox.type="checkbox";
        const rowKey=mailRowKey(row);
        checkbox.checked=mailView.selected.has(rowKey);
        checkbox.disabled=!mailSelectable(row);
        checkbox.setAttribute("aria-label","选择邮件 "+row.id);
        const toggle=()=>{
            if(!mailSelectable(row))return;
            if(mailView.selected.delete(rowKey))checkbox.checked=false;
            else{mailView.selected.add(rowKey);checkbox.checked=true;}
            tr.classList.toggle("mail-row-selected",checkbox.checked);
            window.updateMailControls();
        };
        checkbox.title=checkbox.disabled?(row.refusal||"当前不可删除"):"";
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
            button.type="button";button.dataset.mailDelete=row.id;button.onclick=()=>confirmMailDelete([rowKey]);
            action.append(button);
        }
        const sender=mailNode("td",mailSenderText(row),row.senderSystem?"mail-party-sender mail-party-system":"mail-party-sender"),recipient=mailNode("td",undefined,"mail-party-recipient");
        sender.title=sender.textContent;
        recipient.append(mailNode("strong",mailRecipientTitle(row)),mailNode("small",mailRecipientMeta(row)));
        recipient.title=mailRecipientTitle(row)+" · "+mailRecipientMeta(row);
        tr.append(mailNode("td",offset+index+1,"mail-ordinal"),pick,attachment,sender,recipient,mailNode("td",Number.isNaN(date.getTime())?"—":date.toLocaleString("zh-CN",{hour12:false}),"mail-date"),state,action);
        list.append(tr);
    }
    window.updateMailControls();
}
function mailAccountValues(){
    const values=typeof accountInfo!=="undefined"&&accountInfo instanceof Map?[...accountInfo.values()]:[];
    return values.filter(a=>a&&a.accountName).sort((a,b)=>String(a.accountName).localeCompare(String(b.accountName),"zh-CN"));
}
function fillMailAccounts(accounts){
    const select=mailEl("mail-account"),keep=select.value;
    select.replaceChildren(...accounts.map(a=>{
        const option=document.createElement("option");
        option.value=a.accountName;
        option.textContent=a.accountName+(a.uid?"（UID "+a.uid+"）":"");
        return option;
    }));
    if(keep&&accounts.some(a=>a.accountName===keep))select.value=keep;
}
async function ensureMailAccounts(){
    let accounts=mailAccountValues();
    if(!accounts.length){
        try{
            const list=await api("accounts");
            if(Array.isArray(list))accounts=list.filter(a=>a&&a.accountName);
        }catch(error){}
    }
    fillMailAccounts(accounts);
    return accounts;
}
async function setMailScope(scope){
    if(!["current","all","account"].includes(scope))scope="current";
    mailView.scope=scope;
    mailEl("mail-scope").value=scope;
    const label=mailEl("mail-account-label");
    if(scope==="account"){
        label.hidden=false;
        const accounts=await ensureMailAccounts();
        const select=mailEl("mail-account");
        if(!select.value){
            const mine=selected?.accountName&&accounts.some(a=>a.accountName===selected.accountName)?selected.accountName:"";
            select.value=mine||(accounts[0]?.accountName??"");
        }
        mailView.account=select.value||"";
    }else{
        label.hidden=true;mailView.account="";
    }
    mailView.selected.clear();mailView.offset=0;
    await loadMail(false);
}
async function loadMail(quiet=false){
    const id=selected?.id;
    if(id==null)return;
    const scope=mailView.scope,account=mailView.account;
    const key=scope==="current"?"current:"+id:scope==="all"?"all":"account:"+account;
    if(mailView.loading&&!mailView.dirty&&mailView.key===key)return;
    mailView.dirty=false;
    const sequence=++mailView.sequence;
    mailView.deletion=null;
    mailEl("mail-delete-dialog").close();
    if(mailView.key!==key){
        mailView.key=key;mailView.owner=scope==="current"?id:null;
        mailView.rows=[];mailView.selected.clear();mailView.offset=0;mailView.filter="all";mailEl("mail-query").value="";
        document.querySelectorAll("[data-mail-filter]").forEach(node=>node.setAttribute("aria-pressed",String(node.dataset.mailFilter==="all")));
    }
    if(scope==="account"&&!account){
        mailView.loading=false;mailView.error="";mailView.rows=[];renderMail();return;
    }
    if(quiet!==true){mailView.loading=true;mailView.error="";renderMail();}
    try{
        let rows;
        if(scope==="current")rows=await api("characters/"+id+"/mail");
        else{
            const reply=await api("mail-records?scope="+scope+(scope==="account"?"&account="+encodeURIComponent(account):""));
            rows=Array.isArray(reply?.rows)?reply.rows:[];
        }
        if(selected?.id!==id||sequence!==mailView.sequence||mailView.key!==key)return;
        const current=()=>selected?.id===id&&sequence===mailView.sequence&&mailView.key===key;
        const ready=()=>{if(current()){mailView.rows=rows;mailView.error="";mailView.loading=false;renderMail()}};
        // 与背包页一致：名称批量首读较慢，先列出邮件，名称到齐后再补。
        const timer=setTimeout(ready,120);
        await Promise.allSettled(rows.filter(row=>row.itemId&&!row.itemName).map(async row=>{row.display=await getItemDisplay(row.itemId)}));
        clearTimeout(timer);
        if(!current())return;
        mailView.rows=rows;mailView.error="";
    }catch(error){
        if(selected?.id!==id||sequence!==mailView.sequence||mailView.key!==key)return;
        mailView.rows=[];mailView.error=error.message;
    }finally{
        if(selected?.id===id&&sequence===mailView.sequence&&mailView.key===key){mailView.loading=false;renderMail()}
    }
}
function mailDeleteTargets(rows){
    const groups=new Map();
    for(const row of rows){
        const key=String(row.recipientCharacterId);
        let group=groups.get(key);
        if(!group){
            group={id:Number(row.recipientCharacterId),name:row.recipientName||("角色 "+row.recipientCharacterId),revision:row.revision,mailIds:[],rows:[]};
            groups.set(key,group);
        }
        group.mailIds.push(row.id);group.rows.push(row);
    }
    return [...groups.values()];
}
function confirmMailDelete(keys){
    if(mailBlocked())return;
    const rows=mailView.rows.filter(row=>keys.includes(mailRowKey(row))&&mailDeletable(row));
    if(!rows.length||rows.length>100||rows.length!==keys.length)return;
    const pending=rows.filter(row=>mailState(row)==="pending");
    const names=list=>list.slice(0,5).map(mailName).join("、")+(list.length>5?" 等":"");
    const current=mailView.scope==="current";
    let payload,description;
    if(current){
        // 副本按角色版本校验，附件作废须随确认结果显式提交。本服按邮件版本校验。
        const mailIds=rows.map(row=>row.id);
        payload=window.GmCopy?.active
            ? {mailIds:mailIds.sort((a,b)=>a-b),discardMailAttachments:pending.length>0}
            : {mailIds,revision:rows[0].revision};
        description="将删除「"+selected.name+"」的 "+rows.length+" 封邮件："+names(rows)+"。";
    }else{
        const targets=mailDeleteTargets(rows);
        payload={targets};
        description="将删除 "+targets.length+" 个角色共 "+rows.length+" 封邮件："+
            targets.map(group=>"「"+group.name+"」"+group.mailIds.length+" 封（"+names(group.rows)+"）").join("；")+"。";
    }
    mailView.deletion={scope:mailView.scope,payload};
    mailEl("mail-delete-dialog").returnValue="";
    mailEl("mail-delete-description").textContent=description+
        (pending.length?"其中 "+pending.length+" 封还没领取，里面的物品和金币会一起作废，不会进背包。":"");
    mailEl("mail-delete-confirm").textContent=pending.length?"连同附件一起删除":"确认删除";
    mailEl("mail-delete-dialog").showModal();
}
async function deleteMailRecords(targets){
    if(busy||!onlineAdminReady)return;
    busy=true;lock();
    try{
        let deleted=0;
        const failures=[];
        for(const target of targets){
            try{
                await api("characters/"+target.id+"/delete-mail",{mailIds:target.mailIds,revision:target.revision,requestId:crypto.randomUUID()});
                deleted+=target.mailIds.length;
            }catch(error){
                failures.push({target,error});
            }
        }
        if(failures.length){
            const detail=failures.map(item=>"「"+item.target.name+"」："+(item.error?.message||"删除失败")).join("；");
            message((deleted?"已删除 "+deleted+" 封，":"")+"其余未删除。"+detail,"error",
                failures.some(item=>item.error?.reason==="gm_revision_changed")?"数据已变化":undefined);
        }else message("已删除 "+deleted+" 封邮件（"+targets.length+" 个角色）。","success");
        await refresh();
    }finally{
        busy=false;lock();
    }
}
mailEl("mail-delete-dialog").addEventListener("close",async()=>{
    const entry=mailView.deletion;
    mailView.deletion=null;
    if(mailEl("mail-delete-dialog").returnValue!=="confirm"||!entry||entry.scope!==mailView.scope||mailBlocked())return;
    if(entry.scope==="current")await manage("delete-mail",entry.payload);
    else await deleteMailRecords(entry.payload.targets);
});
mailEl("mail-select-all").onchange=event=>{
    mailView.selected.clear();
    if(event.target.checked)for(const row of filteredMail().filter(mailSelectable))mailView.selected.add(mailRowKey(row));
    renderMail();
};
mailEl("mail-delete-selected").onclick=()=>confirmMailDelete([...mailView.selected]);
mailEl("mail-query").oninput=()=>{mailView.offset=0;mailView.selected.clear();renderMail()};
document.querySelectorAll("[data-mail-filter]").forEach(button=>button.onclick=()=>{
    mailView.filter=button.dataset.mailFilter;mailView.offset=0;mailView.selected.clear();
    document.querySelectorAll("[data-mail-filter]").forEach(node=>node.setAttribute("aria-pressed",String(node===button)));
    renderMail();
});
