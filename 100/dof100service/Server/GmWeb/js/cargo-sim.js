// 模拟页复用仓库原始按钮和表单，切页重建当前范围，避免全选误操作另一座金库。
(() => {
    "use strict";
    const panel=document.querySelector('[data-panel="cargo"]');
    if(!panel||!window.GmCargo)return;
    const key="gm100.cargo-simulation.v1", columns=panel.querySelector(".cargo-columns");
    const query=panel.querySelector('input[type="search"]'), detail=panel.querySelector("#cargo-detail");
    const node=(name,cls,text)=>{
        const el=document.createElement(name);
        el.className=cls;
        if(text!==undefined)el.textContent=text;
        return el;
    };
    function button(label,cls,click,title=label) {
        const el=node("button",cls,label);
        el.type="button";
        el.title=title;
        el.setAttribute("aria-label",title);
        el.onclick=click;
        return el;
    }
    let simulation=false,desktopSimulation=false,space=2,info=null,owner=null;
    try{desktopSimulation=localStorage.getItem(key)==="1";}catch{}
    function mode(value) {
        desktopSimulation=value;
        try{localStorage.setItem(key,value?"1":"0");}catch{}
        GmCargo.renderSimulation();
    }
    const controls=node("div","sim-switch");
    controls.setAttribute("role","group");
    controls.setAttribute("aria-label","仓库视图");
    const modes=["仓库管理","仓库模拟"].map((label,i)=>{
        const el=button(label,"",()=>mode(!!i));
        el.dataset.cargoView=i?"simulation":"management";
        controls.append(el);
        return el;
    });
    panel.querySelector(".mail-manager-heading").prepend(controls);
    const types=[[2,"个人金库"],[12,"账号金库"]];
    // 总览和仓库页共用窗框、页签。仓库管理的表单和转移操作只在本页装配。
    function vaultWindow(change){
        const frame=node("section","vault-window"), title=node("div","vault-title");
        const caption=node("strong",""), tabs=node("div","vault-tabs"), count=node("span","vault-count");
        title.append(caption);
        const switches=types.map(([id,label])=>{
            const tab=button(label,"vault-tab",()=>change(id));
            tab.dataset.vault=id;
            tabs.append(tab);
            return tab;
        });
        tabs.append(count);
        frame.append(title,tabs);
        function select(id){
            for(const tab of switches)tab.setAttribute("aria-pressed",String(Number(tab.dataset.vault)===id));
            caption.textContent=types.find(([n])=>n===id)[1];
        }
        return {frame,title,caption,count,select};
    }
    const {frame,title,caption,count,select}=vaultWindow(n=>{
        if(space===n)return;
        space=n;
        detail.hidden=true;
        closeTools();
        GmCargo.renderSimulation();
    });
    const readout=node("div","vault-status");
    title.append(button("×","vault-close",()=>mode(false),"关闭模拟，返回仓库管理"));
    columns.before(frame);
    frame.append(columns);
    const sections=[...panel.querySelectorAll("[data-cargo-grid]")].map(grid=>({
        grid,host:grid.closest(".cargo-space"),id:Number(grid.dataset.cargoGrid)
    }));
    const active=()=>sections.find(s=>s.id===space);
    const gold=node("div","vault-coins"), balance=node("span","vault-balance");
    function closeTools(){
        for(const form of panel.querySelectorAll("[data-cargo-tool]"))form.classList.remove("vault-open");
    }
    function showTool(kind){
        const form=panel.querySelector('[data-cargo-tool="'+kind+'"]');
        const wasOpen=form.classList.contains("vault-open");
        closeTools();
        if(wasOpen)return;
        form.classList.add("vault-open");
        form.querySelector("input,select")?.focus({preventScroll:true});
        form.scrollIntoView({block:"nearest"});
    }
    function money(direction){
        const form=panel.querySelector('[data-cargo-tool="gold"]');
        if(!form.classList.contains("vault-open"))showTool("gold");
        const amount=form.querySelector("input");
        amount.focus();
        amount.select();
        form.dataset.vaultDirection=direction;
        for(const b of form.querySelectorAll("button"))b.classList.toggle("vault-emphasis",b.dataset.cargoGold===direction);
    }
    panel.querySelector("#cargo-gold-amount").addEventListener("keydown",e=>{
        const dir=e.target.form.dataset.vaultDirection;
        if(simulation&&dir&&e.key==="Enter"){
            e.preventDefault();
            e.target.form.querySelector('[data-cargo-gold="'+dir+'"]')?.click();
        }
    });
    gold.append(balance,button("存入","vault-btn",()=>money("deposit"),"存入金币"),
        button("取出","vault-btn",()=>money("withdraw"),"取出金币"));
    const meter=node("div","vault-meter");
    meter.append(node("span","","重量"),node("i",""),
        button("查","vault-icon vault-search",()=>{query?.focus();query?.select();},"搜索仓库"),
        button("扩","vault-icon vault-options",()=>showTool("capacity-"+space),"开通或扩容"),
        button("整","vault-icon vault-list",()=>{
            const sort=active().host.querySelector("[data-cargo-sort]");
            if(sort.disabled)return message(sort.title||"请等待当前操作完成。","warning");
            sort.click();
        },"整理当前金库"));
    const footer=node("div","vault-footer");
    const expand=button("扩容","vault-btn",()=>showTool("capacity-"+space));
    const move=button("转移物品","vault-btn",()=>{
        const action=panel.querySelector('[data-item-action="move"]');
        if(!action||action.disabled)return message("请先选择要转移的物品。","warning");
        action.click();
    });
    const deposit=button("放入","vault-btn",()=>transfer(true),"从背包放入");
    const withdraw=button("取出","vault-btn",()=>transfer(false),"取出到背包");
    footer.append(move,expand,deposit,withdraw);
    frame.append(gold,meter,footer,readout);
    // 选择器只请求当前角色的背包。写入使用共用 manage-items 版本、实例和请求号校验。
    const chooser=node("dialog","progression-dialog vault-picker");
    chooser.innerHTML='<form method="dialog"><div class="progression-heading"><h3></h3><button aria-label="关闭" class="secondary">×</button></div><p></p><input type="search" placeholder="按名称或 ID 搜索" aria-label="搜索待转移物品"><section></section><div class="progression-footer"><button class="secondary">取消</button><button type="button" disabled>确认转移</button></div></form>';
    document.body.append(chooser);
    const filter=chooser.querySelector("input"),list=chooser.querySelector("section"),note=chooser.querySelector("p");
    const submit=chooser.querySelector('[type="button"]');
    let version=0;
    chooser.onclose=()=>{version++;submit.onclick=null;filter.oninput=null;};
    async function transfer(put){
        if(!info||owner!==selected?.id||busy||chooser.open||!onlineAdminReady)return;
        const id=owner,target=space,base=info,serial=++version;
        const current=()=>serial===version&&chooser.open&&owner===id&&selected?.id===id&&base===info&&target===space;
        const name=types.find(([n])=>n===target)[1];
        chooser.querySelector("h3").textContent=put?"背包 → "+name:name+" → 背包";
        note.textContent="正在读取物品…";
        filter.value="";
        list.replaceChildren();
        submit.disabled=true;
        chooser.showModal();
        try{
            const rows=await api("characters/"+id+"/inventory");
            if(!current())return;
            const wallet=rows.find(inventoryIsWallet);
            if(!wallet||wallet.revision!==base.characterRevision||wallet.accountRevision!==base.revision)
                throw new Error("物品版本已变化，请关闭并刷新仓库。");
            if(wallet.refusal)throw new Error(wallet.refusal);
            const keys=new Set([...active().grid.querySelectorAll('.inventory-tile[aria-pressed=true]')].map(t=>t.dataset.cargoKey));
            const entries=rows.filter(r=>r.listType===(put?0:target)&&r.itemId>0);
            const picks=new Set();
            const describe=()=>{
                note.textContent=selected.name+" · 已选 "+picks.size+" 格 · 整格转移，自动落位";
                submit.disabled=!picks.size;
            };
            for(const row of entries){
                const label=inventoryName(row)+" ×"+row.count;
                const item=button("","vault-pick",()=>{
                    if(picks.has(row))picks.delete(row);else picks.add(row);
                    item.setAttribute("aria-pressed",String(picks.has(row)));
                    describe();
                },label);
                const block=row.locked?"已锁定":row.expired?"已过期":!row.manageable||!inventoryHasInstance(row)||put&&row.shared?row.refusal||"不可转移":"";
                const name=node("span","",inventoryName(row)),text=node("span");
                text.append(name," ×"+row.count);
                item.append(createItemIcon(row.itemId,row.rarity,name),text,node("small","",block||"格 "+row.slot));
                item.disabled=!!block;
                if(!block&&!put&&keys.has(inventoryKey(row)))picks.add(row);
                item.setAttribute("aria-pressed",String(picks.has(row)));
                item.dataset.term=(label+" "+row.itemId).toLowerCase();
                list.append(item);
            }
            describe();
            if(!entries.length)note.textContent="没有可选择的物品。";
            filter.oninput=()=>{for(const item of list.children)item.hidden=!item.dataset.term.includes(filter.value.toLowerCase().trim());};
            submit.onclick=()=>{
                if(!current()||busy||!onlineAdminReady||!picks.size)return;
                const items=[...picks].map(r=>({listType:r.listType,slot:r.slot,instanceId:r.instanceId,expectedItemId:r.itemId}));
                chooser.close();
                manage("manage-items",{action:"move",items,revision:wallet.revision,accountRevision:wallet.accountRevision,destination:put?target:0});
            };
            filter.focus();
        }catch(error){if(current())note.textContent=error.message;}
    }
    function draw({grid,host,id}){
        const show=simulation&&space===id, vault=id===12;
        host.hidden=simulation&&!show;
        const capacity=info?(vault?(info.created?info.accountCapacity:0):info.firstCapacity):0;
        const ready=simulation&&!!info&&Number.isInteger(capacity)&&capacity>=0;
        grid.classList.toggle("sim-grid",ready);
        for(const el of grid.querySelectorAll(".vault-placeholder"))el.remove();
        const empty=grid.querySelector(".inventory-empty");
        if(empty)empty.hidden=ready;
        const used=new Map();
        for(const tile of grid.querySelectorAll(".inventory-tile")){
            const slot=Number(tile.dataset.cargoKey.split(":")[1]);
            used.set(slot,tile);
            tile.classList.toggle("sim-slot",ready);
            const quantity=tile.querySelector(".inventory-quantity");
            if(quantity){
                quantity.hidden=ready&&quantity.textContent==="×1";
                quantity.style.setProperty("--cargo-count-scale",String(Math.min(1,4/quantity.textContent.length)));
            }
            if(!ready){
                tile.style.removeProperty("grid-area");
                delete tile.dataset.simSlot;
            }
        }
        if(!ready)return;
        if(show){
            count.textContent="栏位："+used.size+"/"+capacity+"格";
            caption.textContent=info.firstCapacity===152?"泰拉石金库":vault?"账号金库":"个人金库";
            expand.textContent=vault&&!info.created?"开通":"扩容";
            deposit.disabled=withdraw.disabled=vault&&!info.created;
            balance.textContent=Number(info.accountGold||0).toLocaleString("zh-CN")+" 金币";
        }
        const canGrow=vault?capacity<(info.maximumCapacity||240):capacity<264;
        const lines=Math.max(12,Math.ceil(capacity/8)+(canGrow?1:0));
        const boundary=Math.ceil(capacity/8),fragment=document.createDocumentFragment();
        for(let line=0;line<lines;line++){
            if(canGrow&&line===boundary){
                const el=button(vault?(info.created?"扩大账号金库":"开通账号金库"):"扩大个人金库","vault-placeholder vault-expand",()=>showTool("capacity-"+space));
                el.style.gridArea=(line+1)+" / 1 / auto / span 8";
                fragment.append(el);
                continue;
            }
            for(let x=0;x<8;x++){
                const slot=8*line+x;
                const locked=slot>=capacity;
                const tile=used.get(slot)||node("span","vault-placeholder "+(locked?"is-locked":"sim-slot is-empty"));
                tile.style.gridArea=(line+1)+" / "+(x+1);
                tile.dataset.simSlot=slot;
                if(!used.has(slot))tile.setAttribute("aria-label",locked?"尚未扩容":"槽位 "+slot+" · 空格");
                fragment.append(tile);
            }
        }
        grid.prepend(fragment);
    }
    function render(data,id){
        controls.hidden=inventoryPhone.matches;
        simulation=desktopSimulation&&!inventoryPhone.matches;
        if(simulation&&!panel.hidden)GmBagSimulation.ensureSkin();
        const next=data&&id===window.DNF100GMContext.getCharacter()?.id?data:null;
        const restore=frame.classList.contains("vault-sim")&&!simulation;
        if(info!==next||!simulation){chooser.close();closeTools();}
        info=next;owner=id;
        panel.classList.toggle("gm-sim",simulation);
        frame.classList.toggle("vault-sim",simulation);
        modes.forEach((b,i)=>b.setAttribute("aria-pressed",String(!!i===simulation)));
        select(space);
        gold.hidden=space!==12||!info?.created;
        count.textContent=readout.textContent="";
        if(simulation)detail.hidden=true;
        sections.forEach(draw);
        if(info&&(simulation||restore))window.GmItemManager?.cargo(simulation?{...info,items:(info.items||[]).filter(i=>i.space===space)}:info,id);
        move.disabled=expand.disabled=!info;
        if(!info)deposit.disabled=withdraw.disabled=true;
    }
    for(const event of ["pointerover","focusin"])columns.addEventListener(event,e=>{
        if(simulation)readout.textContent=e.target.closest(".sim-slot")?.getAttribute("aria-label")||"";
    });
    columns.addEventListener("pointerleave",()=>readout.textContent="");
    window.GmCargoSim={render,vaultWindow};
    inventoryPhone.addEventListener("change",()=>GmCargo.renderSimulation());
    GmCargo.renderSimulation();
})();
