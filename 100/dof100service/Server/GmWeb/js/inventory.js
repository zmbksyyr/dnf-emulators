const inventoryPhone = matchMedia("(max-width:760px), (pointer:coarse) and (max-height:500px)");
const inventoryView = {owner:null, rows:[], sequence:0, loading:false, error:"", group:"all", storage:null, vault:2, chosen:null, mode:inventoryPhone.matches?"list":"simulation", deletion:null};
const inventoryGroups = [
    ["all","全部"], ["equipment","装备"], ["consumable","消耗品"], ["material","材料"], ["subjob","副职业材料"],
    ["avatar","时装"], ["pet","宠物"], ["emblem","徽章"], ["worn","已穿戴"], ["talisman","护石栏"], ["quest","任务"],
    ["quick","快捷栏"], ["medal","勋章栏"], ["crystal","晶体与灵魂"], ["collection","活动收藏"],
    ["common","账号共用"], ["cargo","个人仓库"], ["vault","账号金库"], ["other","其他"]
];
const inventoryChinese = {装备:"equipment",消耗品:"consumable",材料:"material",任务:"quest",副职业材料:"subjob",徽章:"emblem",
    快捷栏:"quick",装扮:"avatar",时装:"avatar",仓库:"cargo",穿戴:"worn",宠物:"pet",护石:"talisman",符文:"talisman","符文（镶嵌）":"talisman"};
const inventoryContainers={1:"avatar",2:"cargo",3:"worn",7:"pet",12:"vault",38:"medal",44:"collection",45:"common",46:"talisman"};
function inventoryGroup(item) {
    // 容器号和普通背包的栏位决定分组。旧版服务端会把所有 Stackable 都标成材料；
    // 名字、PVF 描述和图标加载顺序均不应改变分组。
    if (inventoryContainers[item.listType]) return inventoryContainers[item.listType];
    if (item.kind==="Avatar") return "avatar";
    if (item.kind==="Pet" || item.kind==="PetArtifact") return "pet";
    if (item.listType===0) {
        const slot=item.slot;
        if (slot>=3 && slot<=8) return "quick";
        if (slot>=363 && slot<=374) return "crystal";
        if (item.kind==="Equipment" || item.kind==="Weapon") return "equipment";
        if (item.firstBagSlot!=null && inventoryChinese[item.category]) return inventoryChinese[item.category];
        if (slot>=9 && slot<=64) return "equipment";
        if (slot>=65 && slot<=120) return "consumable";
        if (slot>=121 && slot<=176) return "material";
        if (slot>=177 && slot<=232) return "quest";
        if (slot>=233 && slot<=288) return "subjob";
        if (slot>=289 && slot<=360) return "emblem";
    }
    return inventoryChinese[item.category] || "other";
}
const inventoryKey = row => row.listType+":"+row.slot;
function inventoryLabel(row) {
    const key=inventoryGroup(row);
    const label=inventoryGroups.find(([id])=>id===key)[1];
    return row.firstBagSlot && ["quick","cargo","vault"].includes(key) && inventoryChinese[row.category]
        ? label+" · "+row.category : label;
}
const inventoryName = row => {
    const label=(row.name && row.name!==String(row.itemId) ? row.name : "") || row.display?.name;
    if (label && label!=="name_"+row.itemId) return label;
    return (itemTypeLabels[row.display?.type] || "物品")+" #"+row.itemId;
};
const inventoryRarity = row => row.display?.rarity ?? row.rarity ?? row.quality ?? 0;
const inventoryCanDelete = row => typeof row.deletable==="boolean" ? row.deletable : [0,1,7].includes(row.listType) && row.instance>0;
const inventoryIsWallet = row => row.listType===0 && row.itemId===0 && row.category==="金币";
function inventoryNode(tag, text, className) {
    const node=document.createElement(tag);
    if (text!==undefined) node.textContent=text;
    if (className) node.className=className;
    return node;
}
function inventoryItems() { return inventoryView.rows.filter(item=>!inventoryIsWallet(item)); }

// WebView 的原生 lazy 预读距离可覆盖整页背包。只请求视区及相邻几行的图标。
const inventoryIcons=new IntersectionObserver(entries=>{
    for (const {target,isIntersecting} of entries) {
        if (!isIntersecting || !target.isConnected) continue;
        inventoryIcons.unobserve(target);
        const icon=createItemIcon(Number(target.dataset.itemId),Number(target.dataset.rarity));
        icon.tabIndex=-1;
        target.replaceWith(icon);
    }
},{root:document.getElementById("detail"),rootMargin:"180px 0px"});

async function loadInventory(quiet=false) {
    const owner=selected?.id;
    if (owner==null) return;
    inventoryView.dirty=false;
    const seq=++inventoryView.sequence;
    const current=()=>selected?.id===owner && seq===inventoryView.sequence;
    inventoryUpgrade.dialog.close();
    if (inventoryView.owner!==owner) {
        inventoryView.owner=owner;
        inventoryView.group=inventoryView.storage || "all";
        inventoryView.chosen=null;
        document.getElementById("inventory-query").value="";
        document.getElementById("inventory-delete-dialog").close();
        inventoryView.deletion=null;
        quiet=false;
    }
    if (quiet!==true) {
        hideItemTooltip();
        Object.assign(inventoryView, {loading:true, error:"", rows:[]});
        renderInventory();
    }
    try {
        const rows=await api(`characters/${owner}/inventory`);
        if (!current()) return;
        // 只为不同模板查询一次显示信息。已命中缓存时合并成一次绘制；冷索引不阻塞选角。
        const ids=new Set(rows.filter(row=>row.itemId>0).map(row=>row.itemId));
        const displays=new Map();
        const fill=Promise.allSettled(Array.from(ids,async id=>displays.set(id,await getItemDisplay(id))));
        const ready=()=>{
            if (!current()) return;
            if (quiet===true && inventoryView.chosen) {
                const isChosen=row=>inventoryKey(row)===inventoryView.chosen;
                const prior=inventoryView.rows.find(isChosen), next=rows.find(isChosen);
                if (!next || prior?.instanceId!==next.instanceId || prior?.itemId!==next.itemId)
                    inventoryView.chosen=null;
            }
            for (const row of rows) row.display=displays.get(row.itemId);
            Object.assign(inventoryView, {rows, loading:false, error:""});
            renderInventory();
        };
        const timer=setTimeout(ready,120);
        await fill;
        clearTimeout(timer);
        ready();
    } catch(error) {
        if (!current()) return;
        Object.assign(inventoryView,{error:error.message, loading:false, rows:[]});
        renderInventory();
    }
}

let inventorySearchTimer;
function renderInventory() {
    clearTimeout(inventorySearchTimer);
    inventorySearchTimer=0;
    // 试衣间只需要数据。总览不预先绘制背包或请求模拟贴图。
    inventoryView.needsRender=document.querySelector("[data-panel=overview]").hidden ||
        (!window.GmCopy?.active && document.querySelector(".arad-overview-grid")?.dataset.section !== "items");
    if (inventoryView.needsRender) return;
    const grid=document.getElementById("inventory-grid"), groups=document.getElementById("inventory-groups");
    inventoryIcons.disconnect();
    const focus=document.activeElement?.dataset.inventoryKey;
    const allItems=inventoryItems();
    const counts=new Map();
    for (const row of allItems) {
        const key=inventoryGroup(row);
        counts.set(key,(counts.get(key)||0)+1);
    }
    const bagSize=window.GmCopy?.active ? allItems.length : allItems.length-(counts.get("cargo")||0)-(counts.get("vault")||0);
    const items=allItems.filter(item=>{
        if (window.GmCopy?.active || inventoryView.mode==="simulation" && item.listType===inventoryView.vault) return true;
        const group=inventoryGroup(item);
        return inventoryView.storage ? group===inventoryView.storage : group!=="cargo" && group!=="vault";
    }), query=document.getElementById("inventory-query").value.trim().toLowerCase();
    const simulator=window.GmBagSimulation?.prepare(items);
    const visible=items.filter(item=>{
        const key=inventoryGroup(item);
        return (simulator ? simulator.has(inventoryKey(item)) : inventoryView.group==="all" || key===inventoryView.group)
            && (!query || `${inventoryName(item)} ${item.itemId} ${item.petName||""} ${item.display?.type||""} ${item.display?.level??""}`.toLowerCase().includes(query))
            && (window.GmItemManager?.matches(item)??true);
    });
    if (!inventoryView.loading && inventoryView.chosen && !visible.some(row=>inventoryKey(row)===inventoryView.chosen))
        inventoryView.chosen=null;
    inventoryBatch.render(visible);
    const place=inventoryView.storage==="vault"?"账号金库":inventoryView.storage==="cargo"?"个人仓库":"背包";
    document.getElementById("inventory-summary").textContent=inventoryView.loading?`正在读取${place}…`:inventoryView.error?`${place}读取失败`:
        `${place} · 已用 ${items.length} 格`+(visible.length!==items.length?` · 匹配 ${visible.length} 格`:"");
    const wallet=document.getElementById("inventory-wallet");
    wallet.replaceChildren();
    // 金币已有总览余额，模拟模式还会绘制游戏钱包。
    if (!simulator) for (const row of inventoryView.rows.filter(row=>inventoryIsWallet(row) && row.slot!==0))
        wallet.append(inventoryNode("span",`${["金币","复活币","胜点"][row.slot]} ${Number(row.count).toLocaleString("zh-CN")}`));
    wallet.hidden = !wallet.childElementCount;
    // 搜索框失焦会立即重绘。保留原标签节点，让正在进行的点击不会被失焦打断。
    if (!groups.childElementCount) for (const [key,label] of inventoryGroups) {
        const button=inventoryNode("button",undefined,"inventory-group");
        button.type="button";
        button.dataset.group=key;
        button.append(inventoryNode("span",({cargo:"仓库",vault:"金库"})[key]||label),inventoryNode("small"));
        button.title=key==="all" && !window.GmCopy?.active?"全部背包物品":label;
        button.onclick=()=>{
            if (window.GmOverview) window.GmOverview.choose(key);
            else inventoryView.group=key;
            renderInventory();
        };
        groups.append(button);
    }
    if (!simulator) for (const button of groups.children) {
        const key=button.dataset.group;
        if (key==="all" && !window.GmCopy?.active)
            button.firstElementChild.textContent=inventoryPhone.matches?"背包":"全部";
        const count=key==="all"?bagSize:counts.get(key) || 0;
        button.hidden=!count && !["all","equipment","consumable","material","avatar","cargo","vault"].includes(key) && inventoryView.group!==key;
        button.setAttribute("aria-pressed",String(key===inventoryView.group));
        button.lastElementChild.textContent=count;
    }
    grid.classList.toggle("is-list",inventoryView.mode==="list");
    document.querySelectorAll("[data-inventory-view]").forEach(button=>
        button.setAttribute("aria-pressed",String(button.dataset.inventoryView===inventoryView.mode)));
    const fragment=document.createDocumentFragment();
    let focusAfter;
    if (inventoryView.loading || inventoryView.error || !visible.length) {
        const empty=inventoryNode("div",undefined,"inventory-empty");
        const filtering=query || items.length && (inventoryView.group==="all" || inventoryView.storage);
        empty.append(inventoryNode("strong",inventoryView.loading?`正在读取${place}…`:inventoryView.error?`暂时无法读取${place}`:filtering?"没有匹配的物品":inventoryView.storage?`${place}暂无物品`:"这个分区暂无物品"));
        if (!inventoryView.storage || inventoryView.error || filtering)
            empty.append(inventoryNode("p",inventoryView.error || (inventoryView.loading?"请稍候。":filtering?"请调整筛选或清空搜索。":"可以通过“添加物品”直接放入。")));
        fragment.append(empty);
    } else for (const [index,row] of visible.entries()) {
        const button=inventoryNode("button",undefined,"inventory-tile");
        button.type="button";
        button.dataset.inventoryKey=inventoryKey(row);
        button.dataset.itemId=row.itemId;
        button.setAttribute("aria-label",`第 ${index+1} 件，${inventoryName(row)}，${inventoryLabel(row)}，槽位 ${row.slot}，数量 ${row.count}`);
        button.setAttribute("aria-pressed",String(inventoryView.chosen===inventoryKey(row)));
        const visual=inventoryNode("span",undefined,"inventory-visual"),icon=inventoryNode("span","物","gm-item-icon");
        icon.dataset.itemId=row.itemId;
        icon.dataset.rarity=inventoryRarity(row);
        setItemRarity(icon,icon.dataset.rarity);
        inventoryIcons.observe(icon);
        visual.append(icon,inventoryNode("span","×"+row.count,"inventory-quantity"));
        const slot=inventoryNode("small",undefined,"inventory-slot");
        slot.append(inventoryNode("b",index+1,"item-number"),`${inventoryLabel(row)} · 格 ${row.slot}`);
        button.append(slot,visual,inventoryNode("span",inventoryName(row),"inventory-name rarity-"+inventoryRarity(row)));
        button.onclick=()=>{
            inventoryView.chosen=inventoryKey(row);
            if (!window.GmItemManager) grid.querySelectorAll("[data-inventory-key]").forEach(tile=>tile.setAttribute("aria-pressed",String(tile===button)));
            renderInventoryDetail();
        };
        fragment.append(button);
        if (focus===inventoryKey(row)) focusAfter=button;
    }
    if (simulator && !inventoryView.loading && !inventoryView.error)
        window.GmBagSimulation.paint(grid,fragment);
    else grid.replaceChildren(fragment);
    focusAfter?.focus({preventScroll:true});
    renderInventoryDetail();
    window.GmItemManager?.inventory(visible);
    updateInventoryControls();
    document.dispatchEvent(new Event("dnf100:inventory-rendered"));
}
function renderInventoryDetail(){const e=document.getElementById("inventory-detail");e.replaceChildren();const t=inventoryView.rows.find(i=>inventoryKey(i)===inventoryView.chosen);if(!t||inventoryView.loading||inventoryView.error){e.append(inventoryNode("span","物品详情","inventory-detail-kicker"),inventoryNode("strong","选择一件物品"),inventoryNode("p","点击格子查看物品名称、数量与槽位。","hint"));return}e.append(inventoryNode("span",inventoryLabel(t),"inventory-detail-kicker"),createItemIcon(t.itemId,inventoryRarity(t)),inventoryNode("h3",inventoryName(t),`rarity-${inventoryRarity(t)}`));const r=inventoryNode("dl"),o={...t.growth,upgrade:t.upgradeLevel??t.growth?.upgrade,forge:t.forgingLevel??t.growth?.forge},a=[];o.upgrade&&a.push(["强化",`+${o.upgrade}`]),o.amplifyType&&a.push(["增幅",`属性 ${o.amplifyType} · ${o.amplifyValue}`]),o.enchant&&a.push(["附魔",`#${o.enchant}`]),o.forge&&a.push(["锻造",`+${o.forge}`]),t.locked&&a.push(["安全锁","已上锁"]);for(const[i,n]of[["物品 ID",t.itemId],["位置",`${inventoryLabel(t)} · 槽位 ${t.slot}`],["数量",t.count],...(t.maxDurability>0&&t.kind!=="Avatar"&&t.kind!=="Pet"?[["耐久",t.durability+" / "+t.maxDurability]]:[]),...a])r.append(inventoryNode("dt",i),inventoryNode("dd",String(n)));e.append(r);window.GmItemManager?.detail(t,r);const s=inventoryNode("button","复制物品 ID","secondary");if(s.type="button",s.onclick=async()=>{try{await navigator.clipboard.writeText(String(t.itemId)),message(`已复制物品 ID：${t.itemId}`)}catch{message(`无法自动复制，请手动复制：${t.itemId}`,"warning")}},e.append(s),t.listType===0&&t.itemId!==0&&window.GmCargo&&window.GmCapabilities?.implemented("storage.move")!==!1){const i=inventoryNode("button","存入账号金库","secondary");i.type="button",i.dataset.adminWrite="",i.disabled=busy||!onlineAdminReady||!!GmTarget.issue(selected),i.onclick=()=>window.GmCargo.deposit({...t,name:inventoryName(t)}),e.append(i)}
if(t.manageable && t.accountRevision!=null && window.GmItemManager){
    e.append(inventoryNode("p","双击编辑属性，右键可复制、移动或删除。","hint"));
    updateInventoryControls();
    return;
}
if(t.upgradeEditable===true){
    const edit=inventoryNode("button",t.canForge?"改强化 / 锻造":"改强化","secondary");
    edit.type="button";
    edit.dataset.inventoryUpgrade="";
    edit.onclick=()=>inventoryUpgrade.open(t);
    e.append(edit);
}
if(inventoryCanDelete(t)){
    const remove=inventoryNode("button","删除整格物品","inventory-remove");
    remove.type="button";
    remove.dataset.inventoryDelete="1";
    remove.onclick=()=>{
        if(inventoryWriteIssue(t,true))return;
        inventoryView.deletion={owner:selected.id,row:t};
        document.getElementById("inventory-delete-description").textContent=
            `将从「${selected.name}」的${inventoryLabel(t)}删除 ${inventoryName(t)} × ${t.count}（槽位 ${t.slot}）。此操作删除整格物品。`;
        const dialog=document.getElementById("inventory-delete-dialog");
        dialog.returnValue="";
        dialog.showModal();
        updateInventoryControls();
    };
    e.append(remove);
}else if(!t.manageable&&(t.refusal||!t.upgradeEditable)){
    e.append(inventoryNode("p",t.refusal||(t.listType===3?"已穿戴的物品请先在游戏中脱下。":"此分区当前仅支持查看。"),"hint"));
}
updateInventoryControls()}

const inventoryHasInstance=item=>typeof item.instanceId==="string"&&item.instanceId.trim()!=="";
const inventoryDeletionAllowed=item=>!GmTarget.issue(selected) && item.deletable!==false && (!selected?.online || item.onlineEditable!==false);
function inventoryWriteIssue(item,remove){
    if(busy||window.GmOperationActivity?.pending())return "上一项操作尚未完成。";
    if(!onlineAdminReady||!selected)return "请选择角色并检查 GM 连接。";
    if(inventoryView.owner!==selected.id||inventoryView.loading||inventoryView.error||!inventoryView.rows.includes(item))
        return "背包已变化，请刷新后重新选择。";
    if(item.locked)return "装备已锁定，请先在游戏内解锁。";
    if(remove){
        if(!inventoryCanDelete(item))return item.refusal||"此物品不允许删除。";
        if(!inventoryDeletionAllowed(item))
            return item.refusal||"该物品不支持当前在线状态下的删除。";
    }else if(item.upgradeEditable!==true||!inventoryHasInstance(item)||item.revision==null){
        return "当前装备不可修改，请刷新背包。";
    }
    return "";
}

const inventoryUpgrade=(()=>{
    const dialog=document.createElement("dialog");
    dialog.id="inventory-upgrade-dialog";
    dialog.className="progression-dialog";
    dialog.setAttribute("aria-labelledby","inventory-upgrade-title");
    dialog.innerHTML=`<form>
        <div class="progression-heading"><h3 id="inventory-upgrade-title"></h3>
        <button type="button" class="secondary" data-cancel aria-label="关闭">×</button></div>
        <p data-owner></p>
        <div class="progression-selects">
          <label class="progression-sp">强化等级（0～31）<input name="upgradeLevel" type="number" min="0" max="31" step="1" required data-no-slider></label>
          <label class="progression-sp">锻造等级（0～8）<input name="forgingLevel" type="number" min="0" max="8" step="1" required data-no-slider></label>
        </div>
        <p role="status" class="hint"></p>
        <div class="progression-footer"><button type="button" data-cancel class="secondary">取消</button>
        <button type="submit" disabled>确认修改</button></div>
    </form>`;
    document.body.append(dialog);
    const form=dialog.querySelector("form"), save=form.querySelector("[type=submit]");
    const upgrade=form.elements.upgradeLevel,forge=form.elements.forgingLevel;
    let item;
    function update(){
        if(!dialog.open)return;
        const issue=inventoryWriteIssue(item,false);
        const level=upgrade.valueAsNumber, forging=forge.valueAsNumber;
        const changes=[];
        if(level!==item.upgradeLevel)changes.push(`强化 +${item.upgradeLevel} → +${level}`);
        if(item.canForge&&forging!==item.forgingLevel)changes.push(`锻造 +${item.forgingLevel} → +${forging}`);
        const valid=Number.isInteger(level)&&level>=0&&level<=31
            &&(!item.canForge||(Number.isInteger(forging)&&forging>=0&&forging<=8));
        save.disabled=!!issue||!valid||!changes.length;
        form.querySelector('[role="status"]').textContent=issue||(!valid?"请输入范围内的整数。":
            changes.length?`确认后保存：${changes.join("，")}。`:"请输入新的目标等级。");
    }
    form.querySelectorAll("[data-cancel]").forEach(b=>b.onclick=()=>dialog.close());
    form.oninput=update;
    form.onsubmit=event=>{
        event.preventDefault();
        update();
        if(!dialog.open||save.disabled)return;
        dialog.close();
        manage("upgrade-item",{listType:item.listType,slot:item.slot,expectedItemId:item.itemId,
            instanceId:item.instanceId,upgradeLevel:upgrade.valueAsNumber,
            forgingLevel:item.canForge?forge.valueAsNumber:item.forgingLevel,revision:item.revision});
    };
    function open(row){
        if(inventoryWriteIssue(row,false))return;
        item=row;
        form.querySelector("h3").textContent=row.canForge?"改强化 / 锻造":"改强化";
        form.querySelector("[data-owner]").textContent=`${selected.name} · ${inventoryName(row)} · ${inventoryLabel(row)}第 ${row.slot} 格`;
        upgrade.value=String(row.upgradeLevel);
        forge.value=String(row.forgingLevel??0);
        forge.disabled=!row.canForge;
        forge.closest("label").hidden=!row.canForge;
        dialog.showModal();
        update();
    }
    return {dialog,open,update};
})();
const inventoryBatch=(()=>{
    const open=inventoryNode("button","批量删除","secondary");
    open.type="button";
    open.id="inventory-batch";
    open.hidden=true;
    const clear=document.getElementById("inventory-clear");
    clear.textContent="清空搜索";
    clear.after(open);
    const dialog=document.createElement("dialog");
    dialog.id="inventory-batch-dialog";
    dialog.className="progression-dialog";
    dialog.setAttribute("aria-labelledby","inventory-batch-title");
    dialog.innerHTML=`<form>
        <div class="progression-heading"><h3 id="inventory-batch-title">批量删除背包物品</h3>
        <button type="button" class="secondary" data-cancel aria-label="关闭">×</button></div>
        <p data-owner></p>
        <label><input type="checkbox" data-all>全选当前筛选结果中的可删除物品</label>
        <div class="inventory-batch-list"></div>
        <p role="status"></p>
        <div class="progression-footer"><button type="button" data-cancel class="secondary">取消</button>
        <button type="submit" class="inventory-remove" disabled>删除所选</button></div>
    </form>`;
    document.body.append(dialog);
    const form=dialog.querySelector("form"), all=form.querySelector("[data-all]");
    const list=form.querySelector(".inventory-batch-list"), save=form.querySelector("[type=submit]");
    let rows=[];
    function render(visible){
        const current=visible.filter(item=>item.listType===0&&item.itemId>0&&item.deletable===true
            &&inventoryHasInstance(item)&&item.revision!=null&&!item.locked&&inventoryDeletionAllowed(item));
        if(dialog.open&&(rows.length!==current.length||rows.some((row,i)=>row!==current[i])))dialog.close();
        rows=current;
    }
    function checked(){
        return rows.filter((_,i)=>list.children[i].firstElementChild.checked);
    }
    function update(){
        open.hidden=window.GmCopy?.active||window.GmCapabilities?.implemented("inventory.clear")!==true
            || (window.GmItemManager && inventoryView.rows.some(row=>row.accountRevision!=null));
        const issue=rows.length?inventoryWriteIssue(rows[0],true):"当前筛选结果中没有可删除的普通背包物品。";
        open.disabled=open.hidden||!!issue;
        open.title=issue;
        if(!dialog.open)return;
        const count=checked().length;
        all.checked=count===rows.length;
        all.indeterminate=count>0&&count<rows.length;
        save.disabled=open.disabled||!count||count>500;
        form.querySelector('[role="status"]').textContent=issue||(count>500?`已勾选 ${count} 格，一次最多删除 500 格。`:`已勾选 ${count} 格，删除后无法恢复。`);
    }
    open.onclick=()=>{
        update();
        if(open.disabled)return;
        form.querySelector("[data-owner]").textContent=`角色「${selected.name}」 · 仅列出当前筛选结果中可删除的普通背包物品。`;
        list.replaceChildren(...rows.map(item=>{
            const label=inventoryNode("label"), check=inventoryNode("input");
            check.type="checkbox";
            label.append(check,`第 ${item.slot} 格 · ${inventoryName(item)}（#${item.itemId}） × ${item.count}`);
            return label;
        }));
        dialog.showModal();
        update();
    };
    form.querySelectorAll("[data-cancel]").forEach(b=>b.onclick=()=>dialog.close());
    form.onchange=event=>{
        if(event.target===all)list.querySelectorAll("input").forEach(input=>input.checked=all.checked);
        update();
    };
    form.onsubmit=event=>{
        event.preventDefault();
        update();
        if(!dialog.open||save.disabled)return;
        const chosen=checked(), revision=chosen[0].revision;
        if(chosen.some(item=>inventoryWriteIssue(item,true)||item.revision!==revision)){
            dialog.close();
            return message("背包已变化，请刷新并重新选择。","warning");
        }
        const items=chosen.map(item=>({listType:item.listType,slot:item.slot,expectedItemId:item.itemId,instanceId:item.instanceId}));
        const summary=chosen.slice(0,5).map(item=>`第 ${item.slot} 格 · ${inventoryName(item)} × ${item.count}`).join("\n");
        if(!confirm(`确认删除「${selected.name}」勾选的 ${items.length} 格物品？整格删除后不可恢复。\n${summary}${items.length>5?"\n…":""}`))return;
        dialog.close();
        manage("clear-inventory",{items,revision});
    };
    return {render,update};
})();
function updateInventoryControls(){
    document.getElementById("inventory-refresh").disabled=busy||inventoryView.loading;
    const selectedRow=inventoryView.rows.find(row=>inventoryKey(row)===inventoryView.chosen);
    document.querySelectorAll("[data-inventory-delete],[data-inventory-upgrade]").forEach(button=>{
        const row=button.closest("#inventory-delete-dialog")?inventoryView.deletion?.row:selectedRow;
        const reason=inventoryWriteIssue(row,button.hasAttribute("data-inventory-delete"));
        button.disabled=!!reason;
        button.title=reason;
    });
    inventoryUpgrade.update();
    inventoryBatch.update();
}
const inventoryQuery=document.getElementById("inventory-query");
inventoryQuery.oninput=event=>{
    clearTimeout(inventorySearchTimer);
    if (event.isComposing) return;
    if (!inventoryQuery.value) return renderInventory();
    inventorySearchTimer=setTimeout(renderInventory,110);
};
inventoryQuery.oncompositionend=inventoryQuery.oninput;
inventoryQuery.onchange=()=>{ if (inventorySearchTimer) renderInventory(); };
document.getElementById("inventory-clear").onclick=()=>{document.getElementById("inventory-query").value="",renderInventory()},document.getElementById("inventory-refresh").onclick=loadInventory,document.querySelectorAll("[data-inventory-view]").forEach(e=>e.onclick=()=>{
    inventoryView.mode=e.dataset.inventoryView;
    if (inventoryView.mode==="simulation" && inventoryView.storage) {
        inventoryView.vault=inventoryView.storage==="vault"?12:2;
        window.GmOverview.choose("all");
    }
    renderInventory();}),document.getElementById("inventory-delete-dialog").addEventListener("close",async()=>{const e=inventoryView.deletion;if(inventoryView.deletion=null,document.getElementById("inventory-delete-dialog").returnValue!=="confirm"||!e||selected?.id!==e.owner)return;const t=e.row;
const issue=inventoryWriteIssue(t,true);
if(issue)return message(issue,"warning");
await manage("delete-item",{listType:t.listType,slot:t.slot,expectedItemId:t.itemId,expectedRevision:t.revision,
    ...(t.instanceId&&!window.GmCopy?.active?{instanceId:t.instanceId}:{})})});
