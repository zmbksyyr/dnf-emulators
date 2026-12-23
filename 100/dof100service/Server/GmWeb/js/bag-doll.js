"use strict";
(()=>{
    const targets=new WeakMap(), sprites=new Map();
    let source=0;

    async function load(job,ids) {
        const read=async path=>{
            const response=await fetch("/api/wardrobe/"+job+"/"+path);
            if(!response.ok)throw new Error("未能读取装扮资源");
            return response.json();
        };
        const profilePath=window.GmLocalAssets?.enabled?"profile?local=1":"profile";
        const [profile,...items]=await Promise.all([read(profilePath),...ids.map(id=>read("items/"+id).catch(()=>null))]);
        const idle=profile.motions.find(m=>m.key==="stand")||profile.motions[0];
        if(!idle?.frames.length)throw new Error("本机缺少角色图像");
        const worn=new Map(items.filter(item=>item?.look).map(item=>[item.part,item]));
        return WardrobePreview.snapshot(job,worn,idle.frames[0].index);
    }

    function render(container,character,rows) {
        const job=character?.classId;
        if(!container)return;
        if(character?.id==null||!Number.isInteger(job)) {
            targets.delete(container);
            container.replaceChildren();
            return;
        }
        return paint(container,character.id,job,WardrobePreview.wornIds(rows||[]));
    }

    function paint(container,id,job,ids) {
        const appearance=[job,...ids].join(":");
        const key=source+":"+id+":"+appearance;
        const last=targets.get(container);
        if(last?.key===key&&last.canvas.parentNode===container)return last.ready;

        const canvas=document.createElement("canvas");
        canvas.setAttribute("role","img");
        canvas.setAttribute("aria-label","当前角色穿戴预览");
        canvas.style.cssText="display:block;width:100%;height:100%;object-fit:contain;image-rendering:pixelated;pointer-events:none";
        container.replaceChildren(canvas);
        const target={key,canvas,source,id,job,ids};
        targets.set(container,target);
        const current=()=>source===target.source&&targets.get(container)===target&&canvas.parentNode===container;

        // Share only appearance pixels; never keep character or inventory objects.
        let sprite=sprites.get(appearance);
        if(sprite)sprites.delete(appearance);
        else sprite=load(job,ids);
        sprites.set(appearance,sprite);
        if(sprites.size>16)sprites.delete(sprites.keys().next().value);
        target.ready=sprite.then(image=>{
            if(!current())return;
            canvas.width=image.width;
            canvas.height=image.height;
            canvas.getContext("2d").drawImage(image,0,0);
        }).catch(()=>{
            if(sprites.get(appearance)===sprite)sprites.delete(appearance);
            if(current())container.textContent="暂无形象";
        });
        return target.ready;
    }

    // 只保存外观编号。切换素材时丢弃旧像素，不读取角色存档，也不覆盖后续选角。
    function repaint(container) {
        const target=targets.get(container);
        if(!target||target.source===source)return;
        if(!container.getClientRects().length){
            onShow.observe(container);
            return;
        }
        if(window.DNF100GMContext?.getCharacter()?.id===target.id)
            paint(container,target.id,target.job,target.ids);
    }
    const onShow=new ResizeObserver(entries=>{
        for(const {target,contentRect} of entries)if(contentRect.width&&contentRect.height){
            onShow.unobserve(target);
            repaint(target);
        }
    });
    document.addEventListener("gm:assets-changed",()=>{
        source++;
        sprites.clear();
        onShow.disconnect();
        document.querySelectorAll(".sim-doll").forEach(repaint);
    });
    window.GmBagDoll={render};
})();
