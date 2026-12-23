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
    if(row.known!==true)return "unknown";
    if(row.claimed)return "claimed";
    if(row.expired)return "expired";
    return row.itemId>0&&row.count>0||row.gold>0?"pending":"empty";
}
const mailStateNames={cancelled:"已撤销",deleted:"已删除",claimed:"已领取",expired:"已过期",pending:"待领取",empty:"无附件",unknown:"状态不明"};
const mailName=row=>row.itemName||row.display?.name||(row.itemId?"物品 #"+row.itemId:row.gold?"金币 "+Number(row.gold).toLocaleString("zh-CN"):"无附件");
const mailDeleteOpen=()=>window.GmCapabilities?.implemented("mail.delete")===true;
const mailDeletable=row=>row.deletable===true&&row.saved===false&&typeof row.id==="string"&&typeof row.revision==="string";
function filteredMail(){
    const query=mailEl("mail-query").value.trim().toLowerCase();
    return mailView.rows.filter(row=>(mailView.filter==="all"||mailState(row)===mailView.filter)
        &&[row.id,row.itemId,mailName(row)].join(" ").toLowerCase().includes(query));
}
function mailBlocked(){
    return busy||!onlineAdminReady||mailView.loading||!!mailView.error||mailView.owner!==selected?.id||!mailDeleteOpen();
}
window.updateMailControls=function(){
    const disabled=mailBlocked();
    const choices=filteredMail().filter(mailDeletable).slice(0,100),count=mailView.selected.size,all=mailEl("mail-select-all");
    mailEl("mail-delete-selected").disabled=disabled||!count;
    mailEl("mail-delete-selected").textContent=count?"删除所选邮件（"+count+"）":"删除所选邮件";
    all.disabled=disabled||!choices.length;
    all.checked=choices.length>0&&choices.every(row=>mailView.selected.has(row.id));
    all.indeterminate=count>0&&!all.checked;
    document.querySelectorAll("[data-mail-delete]").forEach(node=>node.disabled=disabled);
    mailEl("mail-delete-confirm").disabled=disabled;
    mailEl("mail-refresh").disabled=busy||mailView.loading;
    mailEl("mail-selection").textContent="共 "+mailView.matched+" 封"+(count?" · 已选 "+count+" 封":mailView.matched&&!choices.length?" · "+(filteredMail().find(row=>row.refusal&&!row.deleted)?.refusal||"没有可删除的邮件"):"");
};
let renderMailPager;
document.addEventListener("DOMContentLoaded",()=>{
    const panel=document.querySelector("[data-panel=mail]");
    const pager=mailNode("div");
    pager.innerHTML='<button type="button" id="mail-prev" class="secondary">上一页</button><span id="mail-page"></span><button type="button" id="mail-next" class="secondary">下一页</button>';
    panel.querySelector(".mail-manager-footer").prepend(pager);
    const header=mailEl("mail-select-all").closest("th");
    header.before(mailNode("th","序号","mail-ordinal"));
    header.append("全选");
    panel.querySelector(".mail-footnote").textContent="勾选或点击整行选中，表头可全选当前筛选结果（含其他页），一次最多 100 封。角色需在线并位于普通城镇；已收藏的邮件不能删除。";
    renderMailPager=window.GmCatalogLayout.pager("mail",offset=>{
        mailView.offset=offset;
        renderMail();
    });
    renderMail();
});
function renderMail(){
    const list=mailEl("mail-records"),matches=filteredMail();
    mailView.matched=matches.length;
    const size=list.closest(".mail-table-wrap").clientHeight && renderMailPager ? window.GmCatalogLayout.size("mail") : 8;
    const last=Math.max(0,matches.length-1);
    const offset=mailView.offset=Math.floor(Math.min(mailView.offset,last)/size)*size;
    const rows=matches.slice(offset,offset+size);
    const allowed=new Set(matches.filter(mailDeletable).map(row=>row.id));
    for(const id of mailView.selected)if(!allowed.has(id))mailView.selected.delete(id);
    renderMailPager?.(offset,size,matches.length);
    list.replaceChildren();
    mailEl("mail-total-count").textContent=mailView.rows.length;
    for(const key of ["pending","claimed"])mailEl("mail-"+key+"-count").textContent=mailView.rows.filter(row=>mailState(row)===key).length;
    if(mailView.loading||mailView.error||!rows.length){
        const tr=mailNode("tr"),td=mailNode("td",undefined,"mail-empty");
        td.colSpan=7;
        td.append(mailNode("strong",mailView.loading?"正在读取邮件…":mailView.error?"邮件读取失败":mailView.rows.length?"没有匹配的邮件":"暂无邮件"),
            mailNode("p",mailView.error||(mailView.loading?"请稍候":mailView.rows.length?"试试其他状态或清空搜索条件。":"从发放物品或暖暖搭配房发送后，可在这里查看。")));
        tr.append(td);list.append(tr);
    }else for(const [index,row] of rows.entries()){
        const tr=mailNode("tr"),pick=mailNode("td"),attachment=mailNode("td"),state=mailNode("td"),action=mailNode("td");
        const checkbox=mailNode("input"),group=mailNode("div",undefined,"mail-attachment"),info=mailNode("div");
        checkbox.type="checkbox";
        checkbox.checked=mailView.selected.has(row.id);
        checkbox.disabled=!mailDeletable(row);
        checkbox.setAttribute("aria-label","选择邮件 "+row.id);
        const toggle=()=>{
            if(mailBlocked()||!mailDeletable(row))return;
            if(mailView.selected.delete(row.id))checkbox.checked=false;
            else if(mailView.selected.size<100){mailView.selected.add(row.id);checkbox.checked=true;}
            else{checkbox.checked=false;message("一次最多选择 100 封邮件。","warning");}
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
        group.append(createItemIcon(row.itemId,row.listType),info);attachment.append(group);
        const status=mailState(row),date=new Date(Number(row.createdAt)*1000);
        state.append(mailNode("span",mailStateNames[status],"mail-badge "+status));
        if(mailDeletable(row)){
            const button=mailNode("button","删除","mail-delete-link");
            button.type="button";button.dataset.mailDelete=row.id;button.onclick=()=>confirmMailDelete([row.id]);
            action.append(button);
        }
        tr.append(mailNode("td",offset+index+1,"mail-ordinal"),pick,attachment,mailNode("td","#"+row.id,"mail-id"),mailNode("td",Number.isNaN(date.getTime())?"—":date.toLocaleString("zh-CN",{hour12:false}),"mail-date"),state,action);
        list.append(tr);
    }
    window.updateMailControls();
}
async function loadMail(quiet=false){
    const id=selected?.id;
    if(id==null)return;
    const sequence=++mailView.sequence;
    mailView.deletion=null;
    mailEl("mail-delete-dialog").close();
    if(mailView.owner!==id){
        mailView.owner=id;mailView.rows=[];mailView.selected.clear();mailView.offset=0;mailView.filter="all";mailEl("mail-query").value="";
        document.querySelectorAll("[data-mail-filter]").forEach(node=>node.setAttribute("aria-pressed",String(node.dataset.mailFilter==="all")));
    }
    if(quiet!==true){mailView.selected.clear();mailView.loading=true;mailView.error="";renderMail();}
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
    if(!rows.length||rows.length!==ids.length)return;
    const pending=rows.filter(row=>mailState(row)==="pending");
    mailView.deletion={owner:selected.id,mailIds:rows.map(row=>row.id),revision:rows[0].revision};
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
        await manage("delete-mail",{mailIds:entry.mailIds,revision:entry.revision});
});
mailEl("mail-select-all").onchange=event=>{
    mailView.selected.clear();
    if(event.target.checked)for(const row of filteredMail().filter(mailDeletable).slice(0,100))mailView.selected.add(row.id);
    renderMail();
};
mailEl("mail-delete-selected").onclick=()=>confirmMailDelete([...mailView.selected]);
mailEl("mail-query").oninput=()=>{mailView.offset=0;mailView.selected.clear();renderMail()};
document.querySelectorAll("[data-mail-filter]").forEach(button=>button.onclick=()=>{
    mailView.filter=button.dataset.mailFilter;mailView.offset=0;mailView.selected.clear();
    document.querySelectorAll("[data-mail-filter]").forEach(node=>node.setAttribute("aria-pressed",String(node===button)));
    renderMail();
});
