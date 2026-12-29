// 未央物品保存在独立栏位；这里仅查看，不参与普通物品编辑。
(() => {
    "use strict";
    const tabs=["辟邪玉","玉荣","司南"];
    let tab=0, owner=null, opened=false, generation=0, observer;
    function node(tag,cls,text){
        const n=document.createElement(tag); n.className=cls;
        if(text!=null)n.textContent=text;
        return n;
    }
    function btn(label,fn,cls=""){
        const b=node("button",cls,label); b.type="button"; b.onclick=fn; return b;
    }
    function attach(frame,selected,rows){
        const shield=frame.querySelector(".bag-shield"), id=selected?.id;
        observer?.disconnect();
        if(owner!==id){ owner=id; opened=false; tab=0; }
        generation++;
        if(!shield||!id)return;
        const wallet=rows.find(inventoryIsWallet);
        shield.title="未央幻境装备";
        shield.setAttribute("aria-label",shield.title);
        let box,data,issue;
        function close(){
            generation++; opened=false;
            observer?.disconnect(); box?.remove();
            frame.style.removeProperty("margin-left"); shield.setAttribute("aria-expanded","false");
        }
        function show(){
            const ticket=tab===2, first=tab===1?100:0, type=ticket?48:47;
            const map=new Map((data?.items||[]).filter(r=>r.listType===type).map(r=>[r.slot,r]));
            box.dataset.wy=tab;
            const nav=node("div","wy-nav");
            tabs.forEach((text,i)=>{
                const b=btn(text,()=>{tab=i;show()});
                b.setAttribute("aria-pressed",String(i===tab));nav.append(b);
            });
            const status=node("div","wy-info");
            const grid=node("div","wy-grid");
            const filters=node("div","wy-filters");
            const stage=node("div","wy-stage");
            const select=node("select","");
            select.setAttribute("aria-label",ticket?"司南阶数":"词条数量");
            select.add(new Option("全部",""));
            for(let n=1;n<=(ticket?18:tab?2:4);n++)select.add(new Option(n+(ticket?" 阶":" 词条"),n));
            filters.append(select);
            const groups=ticket?["组队","单人","损坏的","可交易","账号绑定"]:["无法交易","可交易","无法交易(封)"];
            const toggles=groups.map(text=>{
                const label=node("label",""),input=node("input","");
                input.type="checkbox"; input.checked=true; input.onchange=paint;
                label.append(input,text); filters.append(label); return input;
            });
            function describe(r){
                if(!r)return;
                const text=(ticket?r.floor+" 阶司南 · "+(r.party?"组队":"单人"):tabs[tab])+" · #"+r.itemId+" · 槽 "+r.slot;
                status.textContent=[text,r.locked?"已锁定":"",r.power!=null?(ticket?"所需玉荣力 ":"玉荣力 ")+r.power:"",
                    ...(r.options||[]).map(o=>"词条 #"+o.id+"　"+o.value)].filter(Boolean).join("\n");
                status.title=status.textContent;
            }
            function slot(slot,r){
                const n=r?btn("",()=>describe(r),"wy-cell"):node("span","wy-cell");
                if(r){
                    n.append(createItemIcon(r.itemId,r.rarity)); n.title=tabs[tab]+" #"+r.itemId+" · 槽 "+slot;
                    n.setAttribute("aria-label",n.title);
                    n.onmouseenter=n.onfocus=()=>describe(r);
                }else n.title="槽 "+slot;
                return n;
            }
            function paint(){
                grid.replaceChildren();
                let total=0;
                for(let k=first;k<first+100;k++){
                    let r=map.get(k);
                    if(r){
                        const group=ticket?(r.broken?2:r.party?0:1):(r.sealedItem?1:r.sealable?2:0);
                        if(!toggles[group].checked||(select.value&&Number(select.value)!==(ticket?r.floor:r.rank))
                            ||ticket&&((r.tradable&&!toggles[3].checked)||(r.bound&&!toggles[4].checked)))r=null;
                    }
                    if(r)total++;
                    grid.append(slot(k,r));
                }
                status.textContent=issue||(!data?"读取未央专用栏…":"只读 · "+total+" / 100 格");
                status.title=status.textContent;
            }
            select.onchange=paint; paint();
            if(!ticket){
                const positions=tab?[[201,28,59],[202,75,59],[203,122,59],[207,28,106],[208,122,106],[204,28,153],[205,75,153],[206,122,153]]:[[200,72,106]];
                positions.forEach(([s,x,y])=>{
                    const el=slot(s,map.get(s));el.style.left=x-14+"px";el.style.top=y-14+"px";stage.append(el);
                });
                if(tab)stage.append(node("b","wy-power","玉荣力\n"+(data?.power??"—")));
            }
            box.replaceChildren(node("div","wy-title","云上长安战未央"),btn("×",close,"wy-close"),nav,stage,status,filters,grid);
            if(ticket){
                // LocalWeiyangReturn.Fragments：碎片进入账号通用栏，不计入司南栏。
                const fragments=node("div","wy-fragments");
                ["A","S","SS","SSS"].forEach((grade,i)=>{
                    const itemId=490017334+i;
                    const count=rows.filter(r=>r.listType===45&&r.itemId===itemId).reduce((n,r)=>n+r.count,0);
                    const value=node("span","");
                    value.title="司南碎片 "+grade+" · #"+itemId;
                    value.append(createItemIcon(itemId),data?String(count):"—");
                    fragments.append(value);
                });
                box.append(fragments,btn("司南发放",()=>document.querySelector('[data-tab="weiyang"]')?.click(),"wy-grant"));
            }
        }
        async function open(){
            opened=true;
            const seq=++generation;
            shield.setAttribute("aria-expanded","true");
            box=node("div","wy-window");box.setAttribute("role","region");box.setAttribute("aria-label",shield.title);
            frame.append(box);
            function resize(){
                if(!frame.isConnected)return;
                const board=frame.closest(".inventory-board");
                const scale=frame.getBoundingClientRect().width/256;
                const width=board?.clientWidth||innerWidth;
                const wide=width>=644*scale+240;
                frame.style.marginLeft=wide?"344px":"0";
                box.classList.toggle("wy-overlay",!wide);
                box.style.zoom=wide?1:Math.min(1,width/(344*scale));
            }
            observer=new ResizeObserver((_,self)=>{if(!frame.isConnected)self.disconnect();else resize()});
            observer.observe(frame); if(frame.closest(".inventory-board"))observer.observe(frame.closest(".inventory-board"));
            requestAnimationFrame(resize);
            box.onkeydown=e=>{if(e.key==="Escape"){close();shield.focus()}};
            issue="";data=null;
            if(wallet?.wornManagement!==true)issue="当前服务未提供未央栏读取，图中仅展示槽位。";
            show();
            if(issue)return;
            try{
                const result=await api("characters/"+id+"/weiyang");
                if(seq!==generation||!frame.isConnected||window.DNF100GMContext.getCharacter()?.id!==id)return;
                if(String(result.characterId)!==String(id)||!Array.isArray(result.items))throw Error("未读取到该角色的未央栏。");
                data=result;
            }catch(e){if(seq!==generation)return;issue=e.message;}
            show();
        }
        shield.onclick=()=>opened?close():open();
        shield.setAttribute("aria-expanded",String(opened));
        if(opened)open();
    }
    window.GmBagWeiyang={attach};
})();
