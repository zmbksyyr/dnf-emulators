"use strict";
// 活动管理与存档数值：读取服务端列出的全部数值，只提交改动过的项；在线账号立即生效。
(()=>{
const panel=document.querySelector('[data-panel="save-values"]');
if(!panel)return;
const at=id=>document.getElementById("sv-"+id);
const make=GmUI.el;
const TABLES="@tables";
let data=null,owner=null,current="wallet",serial=0,saving=false,table=null,loading=null,tableSerial=0;
const edits=new Map(),invalid=new Set(),fieldGroup=new Map();
const character=()=>window.DNF100GMContext?.getCharacter?.()??null;
const keyOf=who=>who && JSON.stringify([who.id,who.accountId,who.cid]);
const isCurrent=()=>!!data && owner===keyOf(character());

function status(text){at("status").textContent=text}
function sync(){
    const blocked=saving||!!loading;
    at("reload").disabled=blocked;
    at("fields").inert=blocked;
    at("groups").inert=blocked;
    at("search").disabled=blocked;
    at("save").disabled=blocked||!edits.size||!data||invalid.size>0;
    at("save").textContent=edits.size?`保存 ${edits.size} 项改动`:"保存改动";
    at("undo").disabled=blocked||!edits.size;
    const changed=new Set(Array.from(edits.keys(),key=>fieldGroup.get(key)));
    for(const b of at("groups").children){
        b.classList.toggle("active",b.dataset.key===current);
        b.setAttribute("aria-pressed",String(b.dataset.key===current));
        b.classList.toggle("changed",changed.has(b.dataset.key));
    }
}
async function load(restore=false){
    const who=character(),key=keyOf(who);
    if(!who)return status("请先选择角色。");
    if(loading===key)return;
    if(!restore&&edits.size&&owner===key&&!await GmUI.confirm(`有 ${edits.size} 项改动还没保存，重新读取会丢弃它们。继续？`))return;
    const run=++serial;
    loading=key;sync();status("正在读取…");
    try{
        const next=await api(`characters/${who.id}/save-values`);
        if(run!==serial||keyOf(character())!==key)return;
        if(next.characterId!=null && String(next.characterId)!==String(who.id))throw Error("角色已变化，请重新读取。");
        data=next;owner=key;table=null;
        fieldGroup.clear();
        for(const group of data.groups)for(const field of group.fields)fieldGroup.set(field.key,group.key);
        if(!restore)edits.clear();
        else for(const name of edits.keys())if(!fieldGroup.has(name))edits.delete(name);
        invalid.clear();
        if(current!==TABLES&&!data.groups.some(g=>g.key===current))current=data.groups[0]?.key??TABLES;
        status(`${who.name} · 账号 ${data.accountId} · ${data.online?"在线，保存后立即生效":"离线，下次进入游戏生效"}`);
        nav();draw();
    }catch(e){if(run===serial){status(e.message);message(e.message,"error")}}
    finally{if(run===serial){loading=null;sync()}}
}
function nav(){
    at("groups").replaceChildren(...[...data.groups.map(g=>[g.key,g.title,g.fields.length]),[TABLES,"全部存档表",data.tables.length]].map(([key,title,count],i)=>{
        const b=GmUI.directoryItem({prefix:"sv",number:i+1,name:title,count,active:key===current,
            select:()=>{current=key;at("search").value="";draw()}});
        b.dataset.key=key;
        if(key===TABLES)b.classList.add("sv-raw");
        return b;
    }));
}
function control(field){
    const row=make("label","sv-field"),changed=edits.has(field.key),value=changed?edits.get(field.key):field.value;
    row.append(make("span","",field.label));
    let input;
    if(field.type==="select"){
        input=make("select");
        for(const o of field.options)input.append(new Option(o.label,o.value));
        if(!field.options.some(o=>o.value===value))input.append(new Option(`编号 ${value}`,value));
        input.value=value;
    }else{
        input=make("input");
        if(field.type==="bool"){input.type="checkbox";input.checked=value}
        else if(field.type==="text"){input.type="text";input.value=value??""}
        else{
            input.type="number";input.value=value;input.dataset.noSlider="";
            if(field.type==="real")input.step="any";
            else{input.min=field.min;input.max=field.max;input.step=1}
        }
    }
    const update=()=>{
        const next=field.type==="bool"?input.checked:field.type==="text"?input.value:input.value===""?NaN:Number(input.value);
        const bad=typeof next==="number"&&!(Number.isFinite(next)&&(field.type==="real"||
            Number.isSafeInteger(next)&&next>=field.min&&next<=field.max));
        if(bad)invalid.add(field.key);else invalid.delete(field.key);
        row.classList.toggle("invalid",bad);
        input.setAttribute("aria-invalid",String(bad));
        row.title=bad?(field.type==="real"?"请输入有效数值":`请输入 ${field.min}–${field.max} 的整数`):"";
        if(next===field.value)edits.delete(field.key);else edits.set(field.key,next);
        row.classList.toggle("changed",edits.has(field.key));
        sync();
    };
    input.oninput=input.onchange=update;
    row.classList.toggle("invalid",invalid.has(field.key));
    input.setAttribute("aria-invalid",String(invalid.has(field.key)));
    row.classList.toggle("changed",changed);
    row.append(input);
    return row;
}
function draw(){
    if(!data)return;
    const body=at("fields");
    if(current===TABLES)drawTables(body);
    else{
        const group=data.groups.find(g=>g.key===current),term=at("search").value.trim();
        const hits=term?data.groups.flatMap(g=>g.fields.filter(f=>f.label.includes(term)||g.title.includes(term)).map(f=>[g,f])):group.fields.map(f=>[group,f]);
        const parts=new Map();
        for(const [g,f] of hits){
            const name=term?g.title:hits.length>40?f.label.split(" · ")[0]:"";
            parts.has(name)||parts.set(name,[]);parts.get(name).push(f);
        }
        const head=make("header","ec-card-head");
        head.append(make("h3","",term?`搜索“${term}” · ${hits.length} 项`:`${group.title}（${group.scope}）`));
        const out=[head];
        if(!term&&group.note)out.push(make("p","hint",group.note));
        if(!term&&group.key==="wallet"&&fieldGroup.has("wallet:mileage"))out.push(recharge(group));
        for(const [name,list] of parts){
            const grid=make("div","sv-grid");
            if(!name){grid.append(...list.map(control));out.push(grid);continue}
            const box=make("details","sv-part");
            box.open=parts.size<4||list.some(f=>edits.has(f.key));
            box.append(make("summary","",`${name}（${list.length}）`),grid);
            // 采矿等分组有几百个输入框，展开时才创建。
            const fill=()=>{if(box.open&&!grid.childElementCount)grid.append(...list.map(control))};
            box.ontoggle=fill;fill();out.push(box);
        }
        if(!hits.length)out.push(make("p","hint","没有匹配的数值。"));
        body.replaceChildren(...out);
    }
    sync();
}
function recharge(group){
    const box=make("div","sv-recharge"),field=group.fields.find(f=>f.key==="wallet:mileage"),amount=make("input");
    amount.type="number";amount.min=1;amount.max=field.max;amount.value=10000;amount.dataset.noSlider="";amount.setAttribute("aria-label","充值积分");
    box.append(make("strong","","积分充值"),amount);
    for(const n of [1000,10000,100000]){
        const b=make("button","secondary","+"+n.toLocaleString("zh-CN"));b.type="button";b.onclick=()=>{amount.value=n};box.append(b);
    }
    const go=make("button","write","充值");go.type="button";
    go.onclick=()=>{
        const n=Number(amount.value);
        if(!Number.isSafeInteger(n)||n<1||field.value+n>field.max)return message("充值数量无效或超过上限。","warning");
        submit([{key:field.key,value:field.value+n}]);
    };
    box.append(go);
    return box;
}
async function submit(changes){
    if(saving||loading||!data)return;
    if(!isCurrent())return message("角色已切换，请重新读取。","warning");
    if(invalid.size)return message("有数值超出范围，请先改正标红的项。","warning");
    const id=character().id,run=serial;
    saving=true;sync();
    try{
        const result=await api(`characters/${id}/save-values`,{changes});
        if(run!==serial||!isCurrent())return;
        for(const c of changes)edits.delete(c.key);
        message(result.message);
        await load(true);
    }catch(e){message(e.message,"error","没有保存")}
    finally{saving=false;sync()}
}
function drawTables(body){
    if(!data.tables.length)return body.replaceChildren(make("p","hint","暂无存档表。"));
    const head=make("header","ec-card-head"),bar=make("div","sv-recharge"),pick=make("select"),view=make("div");
    head.append(make("h3","","全部存档表"));
    pick.setAttribute("aria-label","存档表");
    for(const t of data.tables)pick.append(new Option(`${t.name}（${t.rows} 行）`,t.name));
    pick.value=table??=data.tables.find(t=>t.rows)?.name??data.tables[0].name;
    pick.onchange=()=>{table=pick.value;rows(view)};
    bar.append(pick);
    body.replaceChildren(head,make("p","hint","直接增、删、改本账号和本角色在数据库里的原始记录。改错可能让角色进不了游戏，请只改清楚含义的列。"),bar,view);
    rows(view);
}
async function rows(view,start=0){
    if(!isCurrent())return;
    const name=table,id=character().id,run=++tableSerial;
    const active=()=>run===tableSerial&&table===name&&isCurrent()&&view.isConnected;
    view.replaceChildren(make("p","hint","正在读取…"));
    let t;
    try{t=await api(`characters/${id}/save-table?name=${encodeURIComponent(name)}`)}
    catch(e){if(active())view.replaceChildren(make("p","hint",e.message));return}
    if(!active())return;
    const grid=GmUI.grid([...t.columns.map(c=>c.name),"操作"],"sv-table");
    grid.dataset.cards="";
    if(t.columns.length>3)grid.dataset.widths=[48,...t.columns.map(()=>160),154].join("|");
    const send=async(action,row,values)=>{
        if(saving||loading||!active())return;
        saving=true;sync();
        try{
            const reply=await api(`characters/${id}/save-table`,{table:name,action,row,values});
            if(!active())return;
            message(reply.message);await rows(view,offset);
        }
        catch(e){message(e.message,"error","没有保存")}
        finally{saving=false;sync()}
    };
    const line=(id,cells)=>{
        const values={};
        const fields=t.columns.map((c,i)=>{
            const input=make(String(cells[i]??"").length>60?"textarea":"input");
            input.value=cells[i]??"";input.placeholder=cells[i]==null?"空":"";input.disabled=c.locked;
            if(id==null&&c.locked)input.placeholder="自动";
            input.setAttribute("aria-label",c.name);
            input.oninput=()=>{values[c.name]=input.value===""&&!c.required?null:input.value;input.classList.add("changed")};
            return input;
        });
        const save=make("button","write",id==null?"新增":"保存");
        save.type="button";
        save.onclick=()=>Object.keys(values).length?send(id==null?"insert":"update",id,values):message("这一行没有改动。","warning");
        const actions=[save];
        if(id!=null){
            const del=make("button","secondary","删除");del.type="button";
            del.onclick=async ()=>await GmUI.confirm(`删除 ${name} 的这一行？删除后不能撤销。`)&&send("delete",id);
            actions.push(del);
        }
        return [...fields,{className:"sv-actions",content:actions}];
    };
    const wrap=make("div","sv-scroll");wrap.append(grid);
    view.replaceChildren(make("p","hint",`共 ${t.total} 行${t.total>t.rows.length?`，显示前 ${t.rows.length} 行`:""}；最后一行用于新增。`),wrap);
    // 接口最多返回 500 行。只创建访问过的页，翻页时保留已经填写的输入框。
    const cache=new Map(),insert=line(null,t.columns.map(()=>null));
    const pager=GmUI.pager(view,{label:"存档表",size:20,onPage:show});
    let offset=0;
    function show(next){
        offset=next;
        pager.update(t.rows.length,offset);
        const page=t.rows.slice(offset,offset+pager.size).map(row=>{
            if(!cache.has(row.id))cache.set(row.id,line(row.id,row.cells));
            return cache.get(row.id);

        });
        GmUI.setRows(grid,[...page,insert]);
    }
    show(Math.min(start,Math.max(0,Math.ceil(t.rows.length/pager.size)-1)*pager.size));
}
at("reload").onclick=()=>load();
at("undo").onclick=()=>{edits.clear();invalid.clear();draw()};
at("save").onclick=()=>submit([...edits].map(([key,value])=>({key,value})));
at("search").oninput=()=>{if(current===TABLES)current=data?.groups[0]?.key??TABLES;draw()};
document.querySelector('[data-tab="save-values"]').addEventListener("click",()=>{if(!isCurrent())load()});
document.addEventListener("dnf100:character-selected",()=>{
    if(isCurrent()||loading&&loading===keyOf(character()))return;
    ++serial;++tableSerial;loading=owner=data=null;
    edits.clear();invalid.clear();fieldGroup.clear();at("groups").replaceChildren();at("fields").replaceChildren();sync();
    if(!panel.hidden)load();else status("未读取");
});
})();
