"use strict";
(()=>{
    // Coordinates are local to the native 248 × 179 stage. Keep the original
    // inventory tiles (including selections, filters and context menus).
    function paint({tab,stage,slot,doll,rows,navigate}){
        const equip=(id,left,top,small=false)=>{
            const tile=slot("3:"+id,true);
            tile.style.left=left+"px";
            tile.style.top=top+"px";
            if(small)tile.classList.add("special-skin");
            stage.append(tile);
            return tile;
        };
        const shortcut=(name,label,run)=>{
            const button=inventoryNode("button",undefined,"bag-icon "+name);
            button.type="button";
            button.setAttribute("aria-label",label);
            button.title=label;
            button.onclick=run;
            stage.append(button);
        };
        if(tab===1){
            stage.classList.add("sim-avatar-stage");
            stage.append(doll);
            [10,1,0,2,9,6,3,8,null,7,4,5].forEach((id,i)=>{
                if(id!==null)equip(id,112+(i%4)*33,29+Math.floor(i/4)*34);
            });
            equip(11,100,62,true);
            shortcut("special-closet","打开暖暖搭配房",()=>
                document.querySelector('.tool-navigation [data-tab="wardrobe"]')?.click());
            shortcut("special-emblems","查看徽章",()=>navigate(1,1));
            return;
        }
        if(tab!==2)return;
        stage.classList.add("sim-pet-stage");
        equip(26,24,9);
        equip(33,7,6,true);
        [27,28,29].forEach((id,i)=>equip(id,208,8+46*i));
        for(const id of [30,31])if(rows.has("3:"+id))equip(id,175+(id-30)*33,140);

        const pet=rows.get("3:26"),skin=rows.get("3:33");
        if(!pet){
            stage.append(inventoryNode("span","未携带宠物","special-pet-empty"));
            return;
        }
        const icon=createItemIcon((skin||pet).itemId,inventoryRarity(skin||pet));
        icon.classList.add("special-pet-icon");
        icon.title=skin?"宠物外观 · "+inventoryName(skin):inventoryName(pet);
        const name=inventoryNode("span",pet.petName||inventoryName(pet),"special-pet-name");
        setItemRarity(name,inventoryRarity(pet));
        name.title=name.textContent+" · #"+pet.itemId;
        stage.append(icon,name);
        if(pet.petLevel!=null)stage.append(inventoryNode("span","Lv."+pet.petLevel,"special-pet-level"));
        if(pet.satiety!=null){
            const status=inventoryNode("span","饱食度","special-pet-food");
            const meter=inventoryNode("span",undefined,"special-food-bar");
            meter.style.setProperty("--satiety",Math.max(0,Math.min(100,pet.satiety))+"%");
            status.title="饱食度 "+pet.satiety+" / 100";
            status.append(meter);
            stage.append(status);
        }
    }
    window.GmBagSpecial={paint};
})();
