// 固定槽位只负责排版。编辑、选择与版本检查仍由 inventory / item-manager 处理。
(() => {
    "use strict";
    const panel=document.querySelector('[data-panel="inventory"]');
    if(!panel)return;
    const modes=panel.querySelector(".inventory-view-switch");
    const preference="gm100.inventory-view.v1";
    const button=(text,action)=>{
        const b=inventoryNode("button",text);
        b.type="button";b.onclick=action;return b;
    };
    const mode=button("背包模拟",()=>{inventoryView.mode="simulation";renderInventory()});
    mode.dataset.inventoryView="simulation";
    modes.append(mode);
    try{
        const saved=localStorage.getItem(preference);
        if(["grid","list","simulation"].includes(saved))inventoryView.mode=saved;
    }catch{}
    modes.addEventListener("click",event=>{
        const choice=event.target.closest("[data-inventory-view]");
        if(choice)try{localStorage.setItem(preference,choice.dataset.inventoryView)}catch{}
    });
    const labels=["帽子","头发","脸部","上衣","下装","鞋子","胸部","腰部","皮肤","光环","武饰","外观",
        "武器","称号","上衣","头肩","下装","鞋子","腰带","项链","手镯","戒指","辅助","魔法","副手","耳环",
        "宠物","红装","蓝装","绿装","名饰","饰品","勋章","外观","护石Ⅰ","护石Ⅱ","护石Ⅲ"];
    // 每个带区都用真实的 list:slot 作为键。未开放的普通格不参与选择。
    const books=[
        {name:"物品栏",left:[15,14,16,18,17,24],right:[12,13,20,19,22,21,25,23],
            bags:[["装备",0,9],["消耗品",0,65],["材料",0,121],["副职业",0,233],["任务",0,177]]},
        {name:"装扮",left:[0,1,2,6,3,7],right:[10,8,4,5,9,11],bags:[["装扮",1,0],["徽章",0,289,72]]},
        {name:"宠物",left:[26,33,27,28,29,30,31],right:[],bags:[["宠物",7,0,160],["宠物装备",7,160,56],["消耗品",7,216,56]]},
        {name:"护石",left:[34,35,36],right:[],bags:[["护石",46,0,80],["符文",46,80,240]]},
        {name:"勋章",left:[32],right:[],bags:[["勋章",38,0,56],["守护珠",38,56,0]]}
    ];
    let tab=0,part=0,plan,special,scroll=0,pinned=false,scale=1;
    const skin=document.createElement("link");
    skin.rel="stylesheet";
    skin.href="/client-inventory.css";
    const cargo=document.querySelector('[data-panel="cargo"]');
    let skinRequested=false;
    function ensureSkin(){
        if(skinRequested)return;
        skinRequested=true;
        if(window.GmLocalAssets?.skin?.())skin.remove();
        else if(!skin.isConnected)document.head.append(skin);
    }
    document.addEventListener("gm:assets-changed",()=>{
        if(!skinRequested)return;
        skinRequested=false;
        ensureSkin();
    });
    if(cargo){
        const observer=new MutationObserver(()=>{
            if(!cargo.hidden){ensureSkin();observer.disconnect();}
        });
        if(!cargo.hidden)ensureSkin();
        else observer.observe(cargo,{attributes:true,attributeFilter:["hidden"]});
    }
    const route=key=>document.querySelector('.tool-navigation [data-tab="'+key+'"]')?.click();
    const iconButton=(id,label,action)=>{
        const b=button("",action);
        b.className="bag-icon bag-"+id;
        b.title=label;
        b.setAttribute("aria-label",label);
        return b;
    };
    const doll=inventoryNode("div",undefined,"sim-doll");
    const originalHint=panel.querySelector(".inventory-footnote").textContent;
    function navigate(next,group=0){
        tab=next;part=group;scroll=0;
        inventoryView.chosen=null;
        renderInventory();
    }
    function loadTalismans(){
        const id=inventoryView.owner,version=inventoryView.sequence;
        if(!id||inventoryView.loading||special?.version===version&&special.id===id)return;
        const request=special={id,version,rows:[],message:"正在读取护石…"};
        api("characters/"+id+"/talismans").then(info=>{
            if(!Array.isArray(info.rows)||String(info.characterId)!==String(id))throw Error("护石资料与当前角色不符");
            request.rows=info.rows.map(r=>({...r,listType:r.list,count:1}));
            request.message="";
        }).catch(e=>{request.message=e.message}).finally(()=>{
            if(special===request&&inventoryView.owner===id&&inventoryView.sequence===version&&tab===3&&inventoryView.mode==="simulation")renderInventory();
        });
    }
    function prepare(items) {
        const enabled=inventoryView.mode==="simulation";
        panel.classList.toggle("gm-sim",enabled);
        panel.querySelector(".inventory-footnote").textContent=enabled?
            "按存档槽位排列。双击编辑，右键管理，Ctrl 多选、Shift 连选。空格不代表可直接穿戴。":originalHint;
        if(!enabled)return null;
        ensureSkin();
        if(tab===3)loadTalismans();
        const rows=new Map(items.map(item=>[inventoryKey(item),item]));
        const wallet=inventoryView.rows.find(row=>inventoryIsWallet(row)&&row.slot===0);
        const book=books[tab], [title,list,start,fixed]=book.bags[part];
        const length=fixed??(list===1?wallet?.avatarCapacity??120:wallet?.bagCapacity??56);
        const slots=Array.from({length},(_,i)=>list+":"+(start+i));
        const worn=[...book.left,...book.right].map(k=>"3:"+k);
        const quick=tab===0?Array.from({length:6},(_,i)=>"0:"+(3+i)):[];
        const extra=tab===3&&special?.version===inventoryView.sequence&&special.id===inventoryView.owner?special:null;
        if(extra)for(const row of extra.rows)rows.set(inventoryKey(row),row);
        const sideKeys=tab===0&&part===2?GmBagAux.materialKeys():[];
        plan={book,slots,worn,quick,rows,wallet,title,extra,sideKeys};
        return new Set([...slots,...worn,...quick,...sideKeys]);
    }
    function tabs(choices,current,go){
        const nav=inventoryNode("div",undefined,"sim-sections");
        choices.forEach((title,index)=>{
            const b=button(title,()=>go(index));
            b.setAttribute("aria-pressed",String(index===current));
            nav.append(b);
        });
        return nav;
    }
    function paint(grid,fragment) {
        const {book,slots,worn,quick,rows,wallet,title,extra,sideKeys}=plan;
        const tiles=new Map([...fragment.querySelectorAll("[data-inventory-key]")].map(tile=>[tile.dataset.inventoryKey,tile]));
        const frame=inventoryNode("div",undefined,"sim-frame bag-window");
        frame.dataset.page=String(tab);
        frame.dataset.section=String(part);
        const bar=inventoryNode("div",undefined,"sim-title");
        const showList=()=>panel.querySelector('[data-inventory-view="list"]').click();
        const pin=iconButton("pin","固定背包位置",()=>{pinned=!pinned;resize()});
        function resize(){
            grid.classList.toggle("bag-pinned",pinned);
            pin.setAttribute("aria-pressed",String(pinned));
            frame.style.setProperty("--bag-scale",String(scale));
        }
        resize();
        bar.append(inventoryNode("b",["装备栏(I)","装扮栏(Y)","宠物栏(V)","护石栏 (无)","勋章栏"][tab]),pin,iconButton("close","退出模拟，返回列表",showList));
        frame.append(bar,tabs(books.map(b=>b.name),tab,i=>navigate(i)));
        const slot=(key,equipped=false)=>{
            const index=Number(key.split(":")[1]),place=equipped?labels[index]:"格 "+index;
            let tile=tiles.get(key);
            const item=rows.get(key);
            if(tile){
                tile.classList.add("sim-slot");
                tile.classList.toggle("sim-single",item.count===1);
                tile.dataset.grade=String(inventoryRarity(item));
                if(item.count>1)tile.querySelector(".inventory-quantity").textContent=String(item.count);
                tile.title=place+"  ·  "+inventoryName(item)+"  ·  #"+item.itemId;
                if(item.upgradeLevel){
                    tile.title+="  +"+item.upgradeLevel;
                    tile.append(inventoryNode("b","+"+item.upgradeLevel,"sim-upgrade"));
                }
                if(item.locked)tile.append(inventoryNode("span","锁","sim-locked"));
            }else if(item&&extra){
                tile=button("",()=>panel.querySelector(".talisman-open")?.click());
                tile.className="sim-slot";
                tile.append(createItemIcon(item.itemId,item.listType));
                tile.setAttribute("aria-label",tile.title=place+"  ·  #"+item.itemId+"  ·  查看护石栏详情");
            }else{
                tile=inventoryNode("span",item?"···":equipped?place:"","sim-slot is-empty");
                tile.title=place+(item?"（已被筛选隐藏）":" · 空");
            }
            tile.dataset.simKey=key;
            return tile;
        };
        const stage=inventoryNode("div",undefined,"sim-stage");
        const side=ids=>{
            const host=inventoryNode("div",undefined,"sim-gear");
            for(const id of ids)host.append(slot("3:"+id,true));
            return host;
        };
        if(tab===1||tab===2)GmBagSpecial.paint({tab,stage,slot,doll,rows,navigate});
        else if(tab===3||tab===4)GmBagAux.equipment({tab,stage,slot,rows});
        else stage.append(side(book.left),doll,side(book.right));
        if(tab===0){
            const toolbar=inventoryNode("div",undefined,"bag-tools");
            toolbar.append(iconButton("dress","装扮栏",()=>navigate(1)),iconButton("switch","暖暖搭配房",()=>route("wardrobe")),
                iconButton("armor","装备词条",()=>route("equip-options")),iconButton("shield","未央幻境装备",()=>route("weiyang")),
                iconButton("shirt","查看仓库",()=>route("cargo")));
            stage.append(toolbar);
        }
        frame.append(stage,tabs(book.bags.map(a=>a[0]),part,i=>navigate(tab,i)));
        if(tab===0&&part===0)frame.append(iconButton("book","打开装备目录",()=>route("give")));
        const space=inventoryNode("div",undefined,"sim-scroll");
        const bag=inventoryNode("div",undefined,"sim-grid");
        for(const key of slots)bag.append(slot(key));
        const occupied=slots.filter(k=>rows.has(k)).length;
        space.append(bag);
        const status=inventoryNode("div",undefined,"sim-capacity");
        const meter=inventoryNode("span",undefined,"bag-meter");
        meter.style.setProperty("--used",(slots.length?occupied/slots.length*100:0)+"%");
        const capacity=inventoryNode("span",extra?.message||"格数","bag-cap");
        status.title=extra?.message||title+" · 已用 "+occupied+" / "+slots.length+" 格";
        status.append(capacity,meter,
            iconButton("search","搜索背包物品",()=>document.getElementById("inventory-query").focus()),
            iconButton("settings","切换显示比例：100% / 125% / 150%",()=>{scale=scale===1.5?1:scale+.25;resize()}),
            iconButton("list","切换至列表",showList));
        frame.append(space,status);
        if(quick.length){
            const belt=inventoryNode("div",undefined,"sim-belt");
            belt.append(inventoryNode("span","快捷"));
            quick.forEach(key=>belt.append(slot(key)));
            frame.append(belt);
        }
        const money=inventoryNode("div",undefined,"sim-money");
        const amount=n=>n==null?"—":Number(n).toLocaleString("zh-CN");
        const wins=inventoryView.rows.find(row=>row.listType===0&&row.itemId===0&&row.slot===2);
        money.append(inventoryNode("span",amount(selected.coin)+"个"),inventoryNode("span",wins?amount(wins.count)+"个":"—"),
            inventoryNode("span",amount(selected.cera)+"点券"),inventoryNode("span",amount(wallet?.count??selected.gold)+"金币"));
        ["复活币","胜点","点券","金币"].forEach((name,i)=>money.children[i].title=name);
        frame.append(money);
        if(sideKeys.length)GmBagAux.materials({frame,slot,rows,sideKeys,refresh:()=>navigate(0,2)});
        if(tab===4&&part===1)space.append(inventoryNode("p","当前版本未提供守护珠明细","bag-unavailable"));
        grid.replaceChildren(frame);
        if(tab===0)window.GmBagWeiyang?.attach(frame,selected,inventoryView.rows);
        space.scrollTop=scroll;
        space.onscroll=()=>{if(space.isConnected)scroll=space.scrollTop};
        if(tab<=1)window.GmBagDoll?.render(doll,selected,inventoryView.rows);
        const n=worn.filter(key=>rows.has(key)).length;
        const hidden=slots.filter(k=>rows.has(k)&&!tiles.has(k)&&!extra).length;
        document.getElementById("inventory-summary").textContent=book.name+" · 穿戴 "+n+" 件 · "+title+" "+occupied+" 件"+(hidden?" · 已筛去 "+hidden+" 件":"")
            +(sideKeys.length?" · "+GmBagAux.sideTitle()+" "+sideKeys.filter(k=>rows.has(k)).length+"/6（账号共享）":"");
    }
    function summary(detail){
        if(!plan||inventoryView.mode!=="simulation"||inventoryView.loading||inventoryView.error||!selected)return;
        const {worn,rows,book}=plan;
        const tools=inventoryNode("div",undefined,"sim-links");
        for(const [label,route] of [["试穿装扮","wardrobe"],["装备词条","equip-options"],["查看仓库","cargo"]]){
            const open=button(label,()=>document.querySelector('.tool-navigation [data-tab="'+route+'"]')?.click());
            open.className="secondary";
            tools.append(open);
        }
        detail.replaceChildren(inventoryNode("span",characterJob(selected)+" · Lv."+selected.level,"inventory-detail-kicker"),
            inventoryNode("strong",selected.name),tools);
        const list=inventoryNode("div",undefined,"sim-equipped");
        for(const key of worn){
            const item=rows.get(key);
            if(!item)continue;
            const tile=panel.querySelector('[data-inventory-key="'+key+'"]');
            if(!tile)continue;
            const line=button("",()=>tile.click());
            line.append(inventoryNode("small",labels[item.slot]),inventoryNode("span",inventoryName(item),"rarity-"+inventoryRarity(item)),
                inventoryNode("b",item.upgradeLevel?"+"+item.upgradeLevel:""));
            list.append(line);
        }
        if(list.childElementCount)detail.append(list);
        detail.append(inventoryNode("p",book.name+" · 选择格子查看详情，双击可编辑的物品可修改属性。","hint"));
    }
    document.addEventListener("dnf100:inventory-rendered",()=>{
        if(!inventoryView.chosen&&!panel.hidden)summary(document.getElementById("inventory-detail"));
    });
    document.addEventListener("dnf100:character-selected",()=>{scroll=0;});
    window.GmBagSimulation={prepare,paint};
})();
