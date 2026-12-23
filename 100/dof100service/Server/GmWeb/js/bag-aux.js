"use strict";
(()=>{
    // LocalSharedMaterialRules.Templates: native 363–368 crystals, 369–374 souls.
    const fixed=[
        [3033,"黑色小晶块"],[3034,"白色小晶块"],[3035,"红色小晶块"],[3036,"蓝色小晶块"],[3037,"无色小晶块"],[3262,"金色小晶块"],
        [10100115,"普通灵魂"],[10100116,"高级灵魂"],[10099773,"稀有灵魂"],[10099774,"神器灵魂"],[10099775,"传说灵魂"],[10158124,"史诗灵魂"]
    ];
    let souls=false,contract=null;
    const sideTitle=()=>souls?"灵魂仓库":"晶块仓库";
    const materialKeys=()=>Array.from({length:6},(_,n)=>"0:"+(363+n+(souls?6:0)));
    function control(label,css,action){
        const b=inventoryNode("button",undefined,css);
        b.type="button";
        b.title=label;
        b.setAttribute("aria-label",label);
        b.onclick=action;
        return b;
    }
    function showContract(host){
        const id=inventoryView.owner,version=inventoryView.sequence;
        if(!contract||contract.id!==id||contract.version!==version){
            const data=api("characters/"+id+"/premiums")
                .then(info=>Number(info.characterId)===id?info.types?.find(t=>t.type===97):null).catch(()=>null);
            contract={id,version,data};
        }
        const state=inventoryNode("span","…","bag-contract-state");
        const open=control("查看会员契约","bag-contract",()=>document.getElementById("premium-open")?.click());
        host.append(state,open);
        contract.data.then(info=>{
            if(!state.isConnected||inventoryView.owner!==id||version!==inventoryView.sequence)return;
            state.textContent=!info?"未读取":info.active?"契约中":"无契约";
            if(info?.active===false)state.classList.add("no-contract");
        });
    }
    function materials({frame,slot,rows,sideKeys,refresh}){
        const host=inventoryNode("div",undefined,"bag-materials"+(souls?" is-souls":""));
        host.setAttribute("role","group");
        host.setAttribute("aria-label",sideTitle()+" · 账号共享");
        host.append(control(souls?"晶块仓库":"灵魂仓库","bag-swap",()=>{souls=!souls;refresh()}));
        for(const key of sideKeys){
            const index=Number(key.split(":")[1]);
            const [id,name]=fixed[index-363],row=rows.get(key);
            let cell;
            if(row){
                cell=slot(key);
                cell.classList.remove("sim-single");
                const count=cell.querySelector(".inventory-quantity");
                if(count){
                    count.textContent=String(row.count);
                    count.style.setProperty("--digits",String(count.textContent.length));
                }
            }else{
                cell=control("添加"+name,"sim-slot bag-zero",()=>window.GmItemManager?.addMaterial(id,name,index));
                cell.dataset.simKey=key;
                const icon=createItemIcon(id,0);
                icon.tabIndex=-1;
                cell.append(icon,inventoryNode("span","0","inventory-quantity"));
            }
            cell.title="账号共享 · "+name+" × "+(row?.count??0)+" · 格 "+index+(row?"":" · 点击添加");
            host.append(cell);
        }
        if(!souls)showContract(host);
        frame.append(host);
    }
    function equipment({tab,stage,slot}){
        const place=(key,x,y)=>{
            const tile=slot(key,key.startsWith("3:"));
            tile.style.left=(x-15)+"px";
            tile.style.top=(y-15)+"px";
            stage.append(tile);
        };
        if(tab===3){
            stage.classList.add("bag-runes");
            [[124,126],[99,169],[150,169]].forEach(([x,y],i)=>place("3:"+(34+i),x,y));
            [[70,75],[124,57],[177,75],[29,147],[40,202],[82,239],[166,239],[209,202],[219,147]]
                .forEach(([x,y],i)=>place("46:"+(320+i),x,y));
            stage.append(control("查看护石和符文详情","bag-icon rune-help",()=>document.querySelector(".talisman-open")?.click()));
        }else{
            stage.classList.add("bag-medal");
            place("3:32",122,106);
            for(const [x,y] of [[82,67],[164,67],[82,146],[164,146]]){
                const gem=inventoryNode("span",undefined,"medal-gem");
                gem.style.left=(x-20)+"px";gem.style.top=(y-20)+"px";
                gem.title="守护珠镶嵌位 · 暂无孔位数据";
                stage.append(gem);
            }
            for(const label of ["合成勋章","合成守护珠"]){
                const b=inventoryNode("button",label,"medal-craft");
                b.type="button";b.disabled=true;b.title="合成请在游戏内进行";
                stage.append(b);
            }
        }
    }
    window.GmBagAux={materialKeys,sideTitle,materials,equipment};
})();
