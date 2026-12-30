(()=>{"use strict";const r=window.DNF100GMContext,x=document.querySelector('[data-panel="weiyang"]');if(!x)return;const a=e=>document.getElementById("wy-"+e),I={single:"单人",party:"组队",damaged:"损坏"},U={real:"辟邪玉",red:"红色",blue:"蓝色",green:"绿色"},O={"all add absolute damage amplify":"附加伤害增幅","dark add absolute damage amplify":"暗属性附加伤害增幅","light add absolute damage amplify":"光属性附加伤害增幅","fire add absolute damage amplify":"火属性附加伤害增幅","water add absolute damage amplify":"冰属性附加伤害增幅","skill attack bonus amplify":"技能攻击力增幅","increase critical damage amplify":"暴击伤害增幅","increase damage amplify":"伤害增加增幅","all attack bonus amplify":"最终伤害增幅","physical_magical attack amplify":"物理、魔法攻击力增幅","equipment attack amplify":"装备攻击力增幅","all elemental attack amplify":"所有属性强化增幅","buffer buff status":"增益技能力智","buffer buff status rate":"增益技能力智增幅","buffer buff equipment damage":"增益技能攻击力","buffer buff equipment damage rate":"增益技能攻击力增幅","buffer awaken status":"觉醒力智","buffer awaken status rate":"觉醒力智增幅","hp max":"生命值上限","mp max":"魔法值上限","physical defence":"物理防御力","magical defence":"魔法防御力","physical critical":"物理暴击率","magical critical":"魔法暴击率","dark element defence":"暗属性抗性","light element defence":"光属性抗性","fire element defence":"火属性抗性","water element defence":"冰属性抗性",speed:"速度",avoid:"回避率",stuck:"命中率",jump:"跳跃力","hp regen":"生命值恢复","mp regen":"魔法值恢复","dark element":"暗属性强化","light element":"光属性强化","fire element":"火属性强化","water element":"冰属性强化","awaken skill 1 level skill up":"一次觉醒技能等级","awaken skill 2 level skill up":"二次觉醒技能等级","awaken skill 3 level skill up":"三次觉醒技能等级","inventory max weight":"负重上限","add critical resist":"暴击抗性","all attack bonus":"最终伤害","equipment attack":"装备攻击力","physical_magical attack":"物理、魔法攻击力","skill attack bonus":"技能攻击力","increase damage":"伤害增加","increase critical damage":"暴击伤害","add damage by back attack":"背击伤害","add damage by counter":"破招伤害","add damage by beast":"对野兽伤害","add damage by devil":"对恶魔族伤害","add damage by human":"对类人族伤害","add damage by organic":"对组合体伤害"},k=["bleeding","blind","burn","confuse","curse","freeze","hold","lightning","poison","sleep","slow","stone","stun"],C=["出血","失明","灼伤","混乱","诅咒","冰冻","束缚","感电","中毒","睡眠","减速","石化","眩晕"];
function optionName(e){if(O[e])return O[e];for(let t=0;t<k.length;t++){if(e==="add damage by "+k[t])return"对"+C[t]+"敌人的伤害";if(e==="add "+k[t])return"附加"+C[t]+"效果";if(e==="add "+k[t]+" resist")return C[t]+"抗性";if(e==="decrease "+k[t])return C[t]+"持续时间减少"}return e.endsWith(" skill level up")?"Lv."+e.slice(0,-15).replace("_","～")+" 技能等级":e}
    const {el}=window.GmUI;
    const requests=new Map(), kinds=Array.from(x.querySelectorAll("[data-wy-kind]"));
    const inputs=Array.from(x.querySelectorAll("input,select,[data-wy-kind],#wy-max"));
    const optionSets=new Map();
    const route=a("route"), count=a("count"), item=a("item"), options=a("options"), form=a("form");
    const direct=()=>route.value==="direct";
    const manual=()=>kind!=="compass"&&a("mode").value==="custom";
    const ticketType=t=>t.broken?"damaged":t.party?"party":"single";
    const title=t=>t.name&&!String(t.name).startsWith("name_")?t.name:"（串表无名称）#"+t.item;
    let catalog=null, reading=false, writing=false, kind="compass", choices=[], selectedItem=null;
    function fill(select,entries,value=e=>e,label=e=>e) {
        select.replaceChildren(...entries.map((entry,index)=>new Option(label(entry,index),value(entry,index))));
    }
    function sync() {
        const state=r.getStatus(), who=r.getCharacter();
        const reason=direct()&&(!state.adminReady||GmTarget.issue(who));
        const locked=reading||writing||!catalog;
        a("send").disabled=locked||!selectedItem||!who||state.busy||!state.mailReady||!!reason;
        a("send").title=reason?GmTarget.issue(who)||"本地服务的修改功能暂未开放。":"";
        a("recipient").textContent=who?"收件角色："+who.name:"请先选择角色";
        a("reload").disabled=reading||writing;
        for (const input of inputs) {
            const disabled=locked||!!catalog?.directOnly&&(input===route||input.dataset.wyKind&&input.dataset.wyKind!=="compass");
            if (input.disabled!==!!disabled) input.disabled=!!disabled;
        }
        options.inert=locked;
    }
    function preview() {
        const host=a("preview");
        if (!selectedItem) {host.textContent="请选择物品。";sync();return;}
        const current=selectedItem;
        const content=document.createDocumentFragment();
        content.append(el("h3","",title(current)));
        if (kind==="compass") {
            const floor=catalog.floors.find(entry=>entry.floor===current.floor);
            content.append(el("p","hint",current.floor+"阶 · "+I[ticketType(current)]+" · 玉荣力要求 "+(floor?.oddPowerRequire??"—")+
                (current.dungeonName?" · "+current.dungeonName:"")),el("p","hint","随机属性 · 本阶 "+(floor?.optionCount??"—")+" 组"));
        } else {
            content.append(el("p","hint",(kind==="real"?"辟邪玉":"玉荣")+" · "+current.rarityName+" · "+current.options+" 个词条"+
                (manual()&&current.sealable?" · "+(a("sealed").value==="1"?"封装":"不封装"):"")));
            const list=el("ul");
            if (manual()) for (const node of options.children) {
                const name=node.querySelector("select").selectedOptions[0]?.textContent??"";
                list.append(el("li","",name+"："+node.querySelector("input").value));
            } else list.append(el("li","","随机词条 · 来源 "+a("gen-floor").value+" 阶"));
            content.append(list);
        }
        const maximum=catalog.directOnly?catalog.maximumCount:direct()?manual()?1:100:catalog.maximumCount??9;
        count.max=maximum;
        if (Number(count.value)>maximum) count.value=maximum;
        content.append(el("p","hint",direct()?"专用栏 · "+count.value+" 件，重新进入角色后核对。":"邮件 · "+count.value+" 件，每件单独一封。"));
        host.replaceChildren(content);
        sync();
    }
    function optionRow(color,index) {
        const line=el("div","wy-option"), label="词条 "+(index+1);
        const picker=el("select"), value=el("input"), hint=el("small","hint"), caption=el("label","","数值档位");
        picker.setAttribute("aria-label",label);
        value.setAttribute("aria-label",label+" 数值档位");
        value.type="number";value.required=true;value.step=1;
        const key=kind+":"+color;
        if (!optionSets.has(key)) optionSets.set(key,catalog.oddOptions.filter(entry=>entry.kind===kind&&entry.color===color));
        const available=optionSets.get(key);
        fill(picker,available,entry=>entry.id,entry=>optionName(entry.name));
        const range=()=>{
            const entry=available[picker.selectedIndex];
            if (!entry) return;
            value.min=entry.minimum;value.max=value.value=entry.maximum;
            hint.textContent="整数 "+entry.minimum+"～"+entry.maximum;
        };
        range();
        picker.onchange=()=>{range();preview();};
        value.oninput=preview;
        caption.append(value);
        line.append(el("label","",label+" · "+(U[color]??color)),picker,caption,hint);
        return line;
    }
    function selectItem() {
        selectedItem=choices[item.selectedIndex]??null;
        const compass=kind==="compass";
        a("mode-box").hidden=compass;
        a("gen-floor-box").hidden=compass||manual();
        a("sealed-box").hidden=!manual()||!selectedItem?.sealable;
        a("max").hidden=a("value-note").hidden=options.hidden=!manual();
        // 一次构造所有词条并更新一次预览，避免逐行触发重复重绘。
        options.replaceChildren(...(manual()&&selectedItem?selectedItem.colors.map(optionRow):[]));
        preview();
    }
    function selectList() {
        const floor=Number(a("floor").value), ticket=a("ticket").value, rarity=a("rarity").value;
        choices=kind==="compass"?catalog.compasses.filter(t=>t.floor===floor&&ticketType(t)===ticket):
            catalog.odds.filter(t=>t.kind===kind&&t.rarityName===rarity);
        fill(item,choices,(_,index)=>index,t=>title(t)+" · #"+t.item);
        selectItem();
    }
    function selectFloor() {
        const floor=Number(a("floor").value);
        fill(a("ticket"),[...new Set(catalog.compasses.filter(t=>t.floor===floor).map(ticketType))],key=>key,key=>I[key]);
        selectList();
    }
    function selectKind(next) {
        if (!catalog || catalog.directOnly&&next!=="compass") return;
        kind=next;
        for (const button of kinds) button.setAttribute("aria-pressed",String(button.dataset.wyKind===kind));
        a("compass-filters").hidden=kind!=="compass";
        a("odd-filters").hidden=kind==="compass";
        if (kind==="compass") {
            fill(a("floor"),[...new Set(catalog.compasses.map(t=>t.floor))],n=>n,n=>n+"阶");
            selectFloor();
        } else {
            fill(a("rarity"),[...new Set(catalog.odds.filter(t=>t.kind===kind).map(t=>t.rarityName))]);
            selectList();
        }
    }
    async function load(reload=false) {
        if (reading||writing) return;
        if (catalog&&!reload) {sync();return;}
        reading=true;
        catalog=selectedItem=null;choices=[];optionSets.clear();
        options.replaceChildren();item.replaceChildren();
        a("preview").replaceChildren();
        a("state").textContent="正在读取未央选项…";sync();
        try {
            catalog=await r.api("/api/weiyang/catalog");
            if (catalog.directOnly) {kind="compass";route.value="direct";}
            fill(a("gen-floor"),catalog.floors.filter(t=>t.generation),t=>t.floor,t=>t.floor+"阶");
            a("state").textContent=catalog.directOnly?"本服仅支持司南，直接放入专用栏。":"司南随机生成属性，辟邪玉和玉荣可指定词条。";
            selectKind(kind);
        } catch (error) {
            catalog=selectedItem=null;
            a("state").textContent=error.message;
            r.toast(error.message,error.notImplemented?"warning":true,error.notImplemented?"未实现":undefined);
        } finally {reading=false;sync();}
    }
    form.onsubmit=async event=>{
        event.preventDefault();
        sync();
        if (a("send").disabled||!form.reportValidity()) return;
        const who=r.getCharacter(), name=title(selectedItem), toBag=direct();
        const payload={kind,item:selectedItem.item,count:Number(count.value)};
        if (manual()) {
            payload.oddOptions=Array.from(options.children,node=>({
                id:Number(node.querySelector("select").value),value:Number(node.querySelector("input").value)
            }));
            if (selectedItem.sealable) payload.sealed=a("sealed").value==="1";
        } else if (kind!=="compass") payload.floor=Number(a("gen-floor").value);
        const key=JSON.stringify([who.id,who.accountId,who.cid,toBag,payload]);
        if (!await GmUI.confirm(toBag?"把 "+name+" × "+payload.count+" 直接放进「"+who.name+"」的未央专用栏？":
            "向「"+who.name+"」发送 "+name+" × "+payload.count+"（每件一封）？")) return;
        sync();
        if (a("send").disabled || kind!==payload.kind || selectedItem?.item!==payload.item || direct()!==toBag) return;
        if (!requests.has(key)) requests.set(key,crypto.randomUUID());
        writing=true;sync();
        try {
            const body={requestId:requests.get(key),item:payload};
            if (toBag) body.revision=who.revision;
            const reply=await r.api("/api/characters/"+who.id+(toBag?"/weiyang":"/weiyang-mail"),body);
            requests.delete(key);
            if (toBag) {
                r.toast(reply.message||gmSaveText("已放进未央专用栏，重新进入角色后可见。","已写入未央专用栏存档。"));
                if (typeof refresh==="function"&&r.getCharacter()?.id===who.id) await refresh();
            } else await r.afterMailDelivery(who,name,payload.count,reply);
        } catch (error) {
            if (error.confirmed&&error.httpStatus<500&&error.httpStatus!==408) requests.delete(key);
            r.toast(error.message,error.notImplemented?"warning":true,error.notImplemented?"未实现":undefined);
        } finally {writing=false;sync();}
    };
    a("reload").onclick=()=>load(true);
    a("floor").onchange=selectFloor;
    a("ticket").onchange=a("rarity").onchange=selectList;
    item.onchange=a("mode").onchange=selectItem;
    count.oninput=a("gen-floor").onchange=a("sealed").onchange=route.onchange=preview;
    a("max").onclick=()=>{for (const input of options.querySelectorAll("input")) input.value=input.max;preview();};
    for (const button of kinds) button.onclick=()=>selectKind(button.dataset.wyKind);
    document.querySelector('[data-tab="weiyang"]').addEventListener("click",()=>load());
    document.addEventListener("dnf100:character-selected",sync);
    document.addEventListener("dnf100:state-changed",sync);
    sync();
})();
