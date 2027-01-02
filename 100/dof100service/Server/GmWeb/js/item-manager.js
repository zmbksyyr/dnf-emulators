"use strict";
// 背包和仓库共用编辑器。仓库接口没有实例 ID，写入前必须与同版本的背包快照匹配。
window.GmItemManager = (() => {
    if(window.GmCopy?.active)return;
    const {textEl:node,button}=window.GmUI;
    const labels={add:"添加物品",update:"修改",graduate:"一键毕业附魔",copy:"复制",move:"移动",unequip:"卸下",unlock:"解锁",replace:"替换",delete:"删除"};
    const spaces={0:"背包",2:"个人仓库",12:"账号金库"};
    const rarities=["普通","高级","稀有","神器","史诗","勇者","传说","神话","太初"];
    const isSpecial=row=>["Avatar","Pet","PetArtifact"].includes(row.kind);
    const keyOf=tile=>tile.dataset.inventoryKey || tile.dataset.cargoKey;
    const reading=()=>busy || window.GmOperationActivity?.pending() || !onlineAdminReady || !selected;
    const wallet=()=>inventoryView.rows.find(inventoryIsWallet);
    const dialog=GmUI.modal("progression-dialog");
    dialog.id="item-manager-dialog";
    dialog.setAttribute("aria-labelledby","item-manager-title");
    dialog.innerHTML=`<form>
      <div class="progression-heading"><h3 id="item-manager-title"></h3><button type="button" class="secondary" data-cancel aria-label="关闭">×</button></div>
      <p data-owner></p><div class="item-manager-preview"></div>
      <div class="item-picker" hidden>
        <input type="search" placeholder="输入物品名称或 ID" aria-label="搜索物品目录">
        <button type="button" class="secondary">查找</button>
        <section></section>
      </div>
      <div class="progression-selects"></div><p role="status" class="hint"></p>
      <div class="progression-footer"><button type="button" class="secondary" data-cancel>取消</button>
      <button type="submit">确认</button></div>
    </form>`;
    const menu=node("div",undefined,"item-context-menu");
    document.body.append(dialog);
    const form=dialog.querySelector("form"), fields=form.querySelector(".progression-selects");
    const picker=form.querySelector(".item-picker"),query=picker.querySelector("input"),results=picker.querySelector("section");
    const status=form.querySelector("[role=status]"),submit=form.querySelector("[type=submit]");
    let current=null, request=0;
    const delayedSearch = GmUI.debounce(search,300);
    function field(name,label,value,min,max,options) {
        const line=node("label",label,"progression-sp"),control=node(options?"select":"input");
        control.name=name;
        if (options) {
            control.append(new Option("保持不变",""),...Object.entries(options).map(([v,text])=>new Option(text,v)));
        } else {
            control.type=min==null?"text":"number";
            control.dataset.noSlider="";
            if (min!=null) Object.assign(control,{min:String(min),max:String(max),step:"1"});
        }
        control.value=value??"";
        control.dataset.original=control.value;
        line.append(control);
        fields.append(line);
        return control;
    }
    function editFields(rows) {
        const all=predicate=>rows.every(predicate);
        const upper=prop=>Math.min(...rows.map(row=>row[prop]));
        function edit(name,label,min,max,options) {
            const initial=all(row=>row[name]===rows[0][name])?rows[0][name]:null;
            const input=field(name,label,initial,min,max,options);
            // 旧存档中可能有新版表单范围以外的原值。只校验本次真正要写入的字段。
            if (!options && min!=null && initial!=null && !input.validity.valid) {
                input.value=input.dataset.original="";
                input.placeholder="原值 "+initial+" · 留空不变";
                return input;
            }
            if (!options) input.placeholder=initial==null?"不同值 · 留空不变":"留空不变";
            return input;
        }
        if (all(row=>row.kind==="Stackable")) {
            const max=Math.min(4294967295,...rows.map(row=>row.stackLimit||4294967295));
            edit("count","每格数量（1～"+max+"）",1,max);
        }
        if (all(row=>row.kind==="Weapon" || row.kind==="Equipment")) {
            if (rows.length>1) {
                const label=node("label","批量强化、锻造及增幅值仅提高");
                const protect=node("input");
                protect.type="checkbox";
                protect.checked=true;
                protect.dataset.raiseOnly="1";
                label.prepend(protect);
                fields.append(label);
            }
            edit("upgradeLevel","强化等级（0～31）",0,31);
            if (all(row=>row.kind==="Weapon")) edit("forgingLevel","锻造等级（0～8）",0,8);
            edit("amplificationType","增幅类型",0,4,["无增幅","体力","精神","力量","智力"]);
            edit("amplificationValue","增幅值（0～65535）",0,65535);
            edit("enchantment","附魔 ID（0 清除）",0,4294967295);
        }
        if (all(row=>row.kind==="Pet")) {
            if (rows.length===1) edit("petName","宠物名（最多 19 字节）").maxLength=19;
            edit("satiety","饱食度（0～100）",0,100);
        }
        if (all(row=>row.kind!=="Stackable" && row.kind!=="Pet" && row.qualitySeed!=null))
            edit("qualitySeed","品级种子（1～999999998）",1,999999998);
        if (all(row=>!["Avatar","Pet"].includes(row.kind) && row.maxDurability>0))
            edit("durability","耐久度（0～"+upper("maxDurability")+"）",0,upper("maxDurability"));
        if (all(row=>row.canSeal)) edit("binding","封装状态",0,1,["解封","封装"]);
    }
    function destination(source,def) {
        const choices=source.some(isSpecial)?{0:"背包（特殊栏）"}:spaces;
        const place=field("destination","目标容器",def,0,12,choices);
        place.options[0].remove();
        if (!place.value) place.value="0";
        if (source.length<=1) field("slot","目标格号（从 0 起）","",0,32767).placeholder="自动落位";
    }
    function details(item,dl) {
        if (item.unlockable) dl.append(node("dt","保护"),node("dd","已锁定，可直接改属性；移动或删除前请点「解锁」。"));
        if (item.expired) dl.append(node("dt","期限"),node("dd","已过期，可删除或替换。"));
        for (const [label,value] of [["宠物名",item.petName],["饱食度",item.satiety],["品级种子",item.qualitySeed],
            ["宠物等级",item.petLevel],["共享",item.shared?"账号共享":null],
            ["状态",item.canSeal?(item.binding?"封装":"解封"):null],
            ["适用等级",item.display?.level],["堆叠上限",item.kind==="Stackable"?item.stackLimit:null]]) {
            if (value!=null && value!=="") dl.append(node("dt",label),node("dd",String(value)));
        }
    }
    function data() {
        const {rows,action,revision,accountRevision}=current;
        const payload={action,revision,accountRevision};
        if (rows.length) payload.items=rows.map(row=>({
            listType:row.listType,slot:row.slot,instanceId:row.instanceId,expectedItemId:row.itemId
        }));
        for (const input of fields.querySelectorAll("[name]")) {
            if (!input.value || (action==="update" && input.value===input.dataset.original)) continue;
            payload[input.name]=input.type==="text"?input.value.trim():Number(input.value);
        }
        if (fields.querySelector("[data-raise-only]")?.checked
            && (payload.upgradeLevel!=null || payload.forgingLevel!=null || payload.amplificationValue!=null))
            payload.raiseOnly=1;
        return payload;
    }
    function error() {
        if (reading()) return "请选择角色并等待操作完成。";
        if (selected.id!==current.id || inventoryView.owner!==current.id || inventoryView.loading
            || current.revision!==wallet()?.revision || current.accountRevision!==wallet()?.accountRevision)
            return "背包或仓库版本已变化，请关闭后重新选择。";
        if (current.action==="update") {
            if (!fields.childElementCount) return "没有共同可修改的属性，请选择相同类型的物品。";
            const changes=data();
            if (Object.keys(changes).length===4) return "只保存修改过的字段，留空表示不改。";
            if (changes.amplificationType!=null || changes.amplificationValue!=null) {
                for (const row of current.rows) {
                    const type=changes.amplificationType??row.amplificationType??0;
                    const value=changes.amplificationValue??row.amplificationValue??0;
                    if (type && !value) return "已选择增幅类型，请填写正数增幅值。";
                    if (!type && value) return "请先选择增幅类型，或将增幅值改为 0。";
                }
            }
        }
        const invalid=fields.querySelector(":invalid");
        if (invalid) return invalid.closest("label").firstChild.textContent+"："+invalid.validationMessage;
        return "";
    }
    function validate() {
        const issue=error();
        submit.disabled=!!issue || !form.checkValidity();
        status.textContent=issue || ({
            add:"自动落位按物品类型分配。时装、宠物请选择背包。",
            copy:"保留原物品，复制完整实例属性并分配新实例。",
            move:"移动整格物品。转移部分数量请用仓库页的数量框。",
            unequip:"从穿戴栏卸下并放入对应背包空格，保留原物品属性。",
            unlock:"解除选中物品的装备锁和位置锁。只修改属性可直接双击，无需解锁。",
            graduate:"将覆盖上方合格装备的原附魔，保留强化、锻造和增幅。伤害类型只影响上衣、下装。不会消耗背包宝珠。",
            delete:"删除所选整格物品，包括该格全部数量。",
            update:current.rows.some(row=>row.locked)?"只修改已填写的属性，不解除物品锁。":"未改动的属性会保留。多选时仅写入共同修改的字段。",
            replace:"在原格按新模板建立物品，原物品属性不保留。"
        })[current.action];
    }
    function open(action,rows,target,material=null) {
        const {revision,accountRevision}=wallet();
        current={action,id:selected.id,revision,accountRevision,rows};
        GmUI.closeMenu(menu);
        hideItemTooltip();
        delayedSearch.cancel();
        ++request;
        results.replaceChildren();
        query.value="";
        fields.replaceChildren();
        form.querySelector("h3").textContent=labels[action]+(rows.length>1?" · "+rows.length+" 格":"");
        form.querySelector("[data-owner]").textContent=selected.name+" · "+selected.accountName;
        const preview=form.querySelector(".item-manager-preview");
        preview.replaceChildren(...rows.map(row=>{
            const line=node("div");
            const label=node("span");
            label.append(node("span",inventoryName(row),"rarity-"+inventoryRarity(row))," × "+row.count+" · "+inventoryLabel(row)+" "+row.slot+" 格");
            line.append(createItemIcon(row.itemId,inventoryRarity(row)),label,node("small","#"+row.itemId,"hint"));
            return line;
        }));
        picker.hidden=!["add","replace"].includes(action);
        if (!picker.hidden) {
            field("itemId","物品 ID","",1,4294967295).required=true;
            field("count","数量",1,1,4294967295).required=true;
        }
        if (material) {
            picker.hidden=true;
            const id=fields.querySelector("[name=itemId]");
            id.value=String(material.id);
            id.readOnly=true;
            const name=node("strong",material.name);
            bindItemRarity(material.id,null,name);
            preview.append(name," · 账号共享 · 格 "+material.slot);
        }
        if (action==="update") editFields(rows);
        if (action==="graduate") {
            const mode=field("graduationMode","伤害类型","",null,null,{1:"物理百分比",2:"魔法百分比",3:"物理固伤",4:"魔法固伤"});
            mode.options[0].textContent="请选择伤害类型";
            mode.required=true;
        }
        if (material) field("slot","专用格",material.slot,0,32767).readOnly=true;
        else if (["add","copy","move"].includes(action)) destination(rows,target);
        submit.textContent="确认"+labels[action];
        submit.classList.toggle("inventory-remove",["replace","delete"].includes(action));
        validate();
        GmUI.openModal(dialog);
        if (!picker.hidden) query.focus();
        else if (material) fields.querySelector("[name=count]").select();
        else if (action!=="delete") fields.querySelector("input,select")?.focus();
    }
    async function search() {
        delayedSearch.cancel();
        const serial=++request, term=query.value.trim();
        results.replaceChildren();
        if (!term) return;
        results.textContent="正在查找…";
        try {
            const items=await api("server-items?"+new URLSearchParams({q:term,limit:60}));
            if (request!==serial || !dialog.open) return;
            results.replaceChildren(...items.map((item,index)=>{
                const b=button("",()=>{
                    fields.querySelector("[name=itemId]").value=item.id;
                    results.querySelectorAll("button").forEach(el=>el.setAttribute("aria-pressed",String(el===b)));
                    validate();
                });
                b.append(node("b",index+1,"item-number"), createItemIcon(item.id,item.rarity),
                    node("span",item.name,"rarity-"+item.rarity),node("small","#"+item.id,"hint"));
                return b;
            }));
            if (!items.length) results.textContent="未查到物品，可以直接填写 ID。";
            if (items.length===60) results.append(node("small","仅显示前 60 件，请缩小搜索范围。","hint"));
        } catch (ex) { if (serial===request) results.textContent=ex.message; }
    }
    picker.querySelector("button").onclick=search;
    query.oninput=()=>{ ++request; delayedSearch(); };
    query.onkeydown=event=>{ if (event.key==="Enter") {event.preventDefault(); search();} };
    form.querySelectorAll("[data-cancel]").forEach(el=>el.onclick=()=>GmUI.closeModal(dialog));
    form.oninput=event=>{
        if (event.target.name==="amplificationType" && event.target.value==="0")
            fields.querySelector("[name=amplificationValue]").value="0";
        validate();
    };
    form.onsubmit=event=>{
        event.preventDefault();
        validate();
        if (!dialog.open || submit.disabled) return;
        const payload=data();
        GmUI.closeModal(dialog);
        manage("manage-items",payload);
    };
    dialog.addEventListener("close",()=>{ delayedSearch.cancel(); ++request; });

    const inventory=document.querySelector(".inventory-manager"),cargo=document.querySelector("[data-panel=cargo]");
    const filters=node("div",undefined,"item-manager-filters");
    filters.innerHTML=`<select aria-label="按品级筛选"><option value="">所有品级</option></select>
        <input type="number" min="0" max="150" aria-label="最低等级" placeholder="最低等级" data-no-slider>
        <input type="number" min="0" max="150" aria-label="最高等级" placeholder="最高等级" data-no-slider>`;
    const rarity=filters.querySelector("select"),[low,high]=filters.querySelectorAll("input");
    rarities.forEach((label,index)=>rarity.append(new Option(label,index)));
    document.getElementById("inventory-query").after(filters);
    filters.oninput=renderInventory;
    document.getElementById("inventory-clear").addEventListener("click",()=>{rarity.value=low.value=high.value="";},true);
    inventory.querySelector(".inventory-footnote").textContent="双击编辑、右键快捷操作。按 Ctrl 多选、Shift 连选。序号随筛选更新，格号对应存档位置。";
    const storageQuery=node("input");
    storageQuery.type="search";
    storageQuery.placeholder="搜索仓库和金库 · 名称或 ID";
    storageQuery.setAttribute("aria-label","搜索仓库和金库");
    const storageHeader=cargo.querySelector(".mail-manager-heading");
    storageHeader.querySelector(".hint").textContent="双击编辑，右键快捷操作。按 Ctrl 多选、Shift 连选。";
    storageHeader.querySelector("button").before(storageQuery);
    function createScope(panel,isCargo) {
        const bar=node("div",undefined,"item-manager-actions");
        const selectAll=node("input");
        selectAll.type="checkbox";
        const check=node("label"),counter=node("span","全选");
        check.append(selectAll,counter);
        bar.append(check);
        const actions=Object.keys(labels).filter(action=>!isCargo || action!=="graduate").map(action=>{
            const b=button(labels[action],()=>start(action),action==="delete"?"inventory-remove":action==="add"?"":"secondary");
            b.dataset.itemAction=action;
            return b;
        });
        const restore=button("从角色备份恢复",()=>{
            if (selected) window.GmTransfer?.open("import",selected,selected);
        });
        restore.title="选择 .gm100 文件并切换为只覆盖当前角色。按分类恢复，不是仅撤销所选格。";
        bar.append(...actions,restore);
        (isCargo?storageHeader:inventory.querySelector(".inventory-toolbar")).after(bar);
        let rows=new Map(), tiles=[], bulk=[], anchor=null, picks=new Set(), owner=null, snapshot=null;
        function display() {
            selectAll.checked=!!bulk.length && bulk.every(tile=>picks.has(keyOf(tile)));
            selectAll.indeterminate=!!picks.size && !selectAll.checked;
            selectAll.disabled=!bulk.length;
            counter.textContent=picks.size?"已选 "+picks.size:"全选";
            for (const tile of tiles) {
                const pressed=String(picks.has(keyOf(tile)));
                if (tile.getAttribute("aria-pressed")!==pressed) tile.setAttribute("aria-pressed",pressed);
            }
            state();
        }
        function state() {
            const off=!!reading() || owner!==selected?.id || !snapshot;
            restore.disabled=!!reading() || !window.GmTransfer;
            const worn=!isCargo && !!wallet()?.wornManagement && picks.size>0 && [...picks].every(k=>rows.get(k)?.listType===3);
            for (const b of actions) {
                const action=b.dataset.itemAction;
                if (action==="graduate") {
                    b.hidden=!wallet()?.wornManagement;
                    b.disabled=off || !graduationItems().length;
                    b.title="按所选伤害类型附魔全部符合条件的穿戴装备，跳过锁定和过期物品";
                    continue;
                }
                if (action==="unequip") b.hidden=!worn;
                if (action==="move") b.hidden=worn;
                if (action==="unlock") b.hidden=![...picks].some(k=>rows.get(k)?.unlockable);
                b.disabled=off || (action!=="add" && !picks.size) || action==="replace" && picks.size!==1;
                b.title=off?"请先读取角色物品。":action==="replace"?"仅支持单格替换":"按 Ctrl 多选、Shift 连选";
            }
        }
        function render(source,info,id) {
            snapshot=info;
            if (id!==owner) {
                if (isCargo) storageQuery.value="";
                owner=id; anchor=null; picks.clear();
            }
            const term=isCargo && storageQuery.value.trim().toLowerCase();
            const old=rows;
            rows=new Map(source.map(row=>[inventoryKey(row),row]));
            tiles=[];
            const counts={2:0,12:0};
            for (const tile of panel.querySelectorAll(".inventory-tile")) {
                const row=rows.get(keyOf(tile));
                if (!row) continue;
                if (isCargo) {
                    tile.hidden=!!term && !`${inventoryName(row)} ${row.itemId}`.toLowerCase().includes(term);
                    if (tile.hidden) continue;
                    const slot=tile.querySelector(".inventory-slot");
                    slot.querySelector("b")?.remove();
                    slot.prepend(node("b",++counts[row.listType],"item-number"));
                }
                tiles.push(tile);
            }
            // 模拟页顶部穿戴和底部快捷栏也能点选，但不能与当前背包分区一起全选。
            const simulation=!isCargo && inventoryView.mode==="simulation";
            bulk=simulation?tiles.filter(tile=>tile.closest(".sim-scroll")):tiles;
            check.title=simulation?"全选当前分区，不含穿戴及快捷栏":"全选当前筛选结果";
            const shown=new Set(tiles.map(keyOf));
            for (const key of picks) {
                const next=rows.get(key), before=old.get(key);
                if (!shown.has(key) || before?.instanceId!==next?.instanceId || before?.itemId!==next?.itemId)
                    picks.delete(key);
            }
            if (!isCargo && inventoryView.chosen && !picks.size && shown.has(inventoryView.chosen)) picks.add(inventoryView.chosen);
            if (isCargo) for (const grid of panel.querySelectorAll("[data-cargo-grid]")) {
                grid.querySelector(".item-no-match")?.remove();
                if (term && grid.querySelector(".inventory-tile") && !counts[grid.dataset.cargoGrid])
                    grid.append(node("p","没有匹配的物品","item-no-match hint"));
            }
            display();
        }
        selectAll.onchange=()=>{picks=selectAll.checked?new Set(bulk.map(keyOf)):new Set();display();};
        panel.addEventListener("click",event=>{
            const tile=event.target.closest(".inventory-tile");
            // 手机列表和桌面触屏模拟窗复用同一套物品菜单。
            const tap=event.pointerType==="touch" && !isCargo &&
                (inventoryPhone.matches || panel.classList.contains("gm-sim") && !bar.offsetHeight);
            if (!tile) {
                if (tap) showItemMenu(event);
                return;
            }
            const key=keyOf(tile), ctrl=event.ctrlKey || event.metaKey;
            const from=tiles.findIndex(other=>keyOf(other)===anchor),to=tiles.indexOf(tile);
            if (!ctrl) picks.clear();
            if (event.shiftKey && from!==-1) {
                for (const entry of tiles.slice(Math.min(from,to),Math.max(from,to)+1)) picks.add(keyOf(entry));
            } else {
                if (picks.has(key)) picks.delete(key);
                else picks.add(key);
                anchor=key;
            }
            display();
            if (tap) showItemMenu(event);
        });
        panel.addEventListener("dblclick",event=>{
            if (event.target.closest(".inventory-tile")) start("update");
        });
        panel.addEventListener("contextmenu",showItemMenu);
        function showItemMenu(event) {
            const tile=event.target.closest(".inventory-tile");
            const vault=event.target.closest(".vault-preview");
            if (!tile && !event.target.closest(".vault-preview .is-empty,.sim-scroll .is-empty")) return;
            event.preventDefault();
            hideItemTooltip();
            if (tile && !picks.has(keyOf(tile))) tile.click();
            menu.replaceChildren(...actions.filter(action=>!action.hidden && (tile || action.dataset.itemAction==="add")).map(action=>{
                const b=button(action.textContent,()=>{
                    GmUI.closeMenu(menu);
                    if (vault && action.dataset.itemAction==="add") start("add",inventoryView.vault);
                    else action.click();
                },action.className);
                b.disabled=action.disabled;
                return b;
            }));
            if (tile && !isCargo && picks.size === 1 && document.body.classList.contains("gm-overview")) {
                const deposit = document.querySelector("#inventory-detail [data-admin-write]");
                if (deposit && keyOf(tile) === inventoryView.chosen) {
                    const entry = button(deposit.textContent, () => { GmUI.closeMenu(menu); deposit.click(); });
                    entry.disabled = deposit.disabled;
                    menu.append(entry);
                }
            }
            if (tile) menu.append(button("复制物品 ID",async()=>{
                GmUI.closeMenu(menu);
                const content=[...picks].map(key=>rows.get(key).itemId).join(" ");
                if (await GmUI.copyText(content)) message("已复制物品 ID。");
                else message("请手动复制："+content,"warning");
            }));
            if (event.pointerType==="touch" && tile)
                menu.prepend(node("strong", inventoryName(rows.get(keyOf(tile))), "item-menu-name"));
            for (const entry of menu.querySelectorAll("button")) entry.setAttribute("role","menuitem");
            GmUI.openMenu(event,menu);
        }
        function graduationItems() {
            return inventoryView.rows.filter(row=>row.listType===3 && (row.slot>=12 && row.slot<=23 || row.slot===25)
                && (row.kind==="Weapon" || row.kind==="Equipment") && row.manageable && !row.locked && !row.expired);
        }
        async function start(action,addSpace) {
            if (reading() || owner!==selected?.id || !snapshot) return;
            const entries=action==="add"?[]:action==="graduate"?graduationItems():[...picks].map(key=>rows.get(key));
            if (action!=="add" && !entries.length) return;
            const warn=text=>message(text,"warning");
            if (entries.length>500) return warn("一次最多选择 500 格，请先按分区或名称筛选。");
            const expected=snapshot;
            if (isCargo) {
                const matches=()=>inventoryView.owner===owner && wallet()?.revision===expected.characterRevision
                    && wallet()?.accountRevision===expected.revision;
                if (!matches()) await loadInventory(true);
                if (owner!==selected?.id || expected!==snapshot || !matches()) {
                    window.GmCargo.reload(true);
                    return warn("仓库物品已经变化，已请求刷新，请重新选择。");
                }
            }
            if (!wallet() || wallet().accountRevision==null) return warn("未读取到物品版本，请更新服务端并刷新。");
            if (wallet().refusal) return warn(wallet().refusal);
            const instances=new Map(inventoryView.rows.map(row=>[inventoryKey(row),row]));
            let items=entries.map(row=>instances.get(inventoryKey(row)));
            if (items.some((row,i)=>!row || row.itemId!==entries[i].itemId || row.count!==entries[i].count))
                return warn("仓库物品已变化，请刷新后重新选择。");
            if (action==="unlock") {
                items=items.filter(row=>row.unlockable);
                if (!items.length) return warn("所选物品没有可解除的锁。");
            }
            const denied=items.find(row=>!row.manageable || !inventoryHasInstance(row));
            if (denied) return warn(inventoryName(denied)+"："+(denied.refusal||"该物品未开放编辑或已被锁定。"));
            if (items.some(row=>row.locked) && !["update","unlock"].includes(action))
                return warn("选择「解锁」后再操作。仅修改属性不需要解锁。");
            if (items.some(row=>row.expired) && !["delete","replace","unlock","unequip"].includes(action))
                return warn("已过期物品可以直接删除或替换。");
            if (items.some(row=>row.listType===3) && action==="move")
                return warn("请单独选择穿戴中的物品，使用「卸下」放入对应背包。");
            if (!wallet().wornManagement && items.some(row=>row.listType===3) && !["update","copy"].includes(action))
                return warn("当前服务端仍是旧版，请更新后再操作穿戴物品。");
            if (action==="move" && items.some(isSpecial)) return warn("时装和宠物不能转移至普通仓库。");
            const origin=items[0]?.listType ?? addSpace ?? (isCargo?2:({cargo:2,vault:12}[inventoryView.group]||0));
            const target=action==="move"?(origin===0?2:0):([2,12].includes(origin)?origin:0);
            open(action,items,target);
        }
        document.addEventListener("dnf100:state-changed",state);
        return render;
    }
    const bindInventory=createScope(inventory,false),bindCargo=createScope(cargo,true);
    let storage=null;
    function cargoRows(info,id) {
        storage={info,id};
        bindCargo((info?.items||[]).map(row=>({...row,listType:row.space})),info,id);
    }
    storageQuery.oninput=()=>{if(storage)cargoRows(storage.info,storage.id);};
    document.addEventListener("dnf100:character-selected",()=>{
        if (dialog.open && current.id!==selected?.id) GmUI.closeModal(dialog);
        GmUI.closeMenu(menu);
    });
    return {
        addMaterial(id,name,slot) {
            if(reading()||inventoryView.loading||inventoryView.owner!==selected?.id||!wallet()?.accountRevision||wallet().refusal)
                return message(wallet()?.refusal||"请刷新对应角色背包后再添加。","warning");
            if(inventoryView.rows.some(item=>item.listType===0&&item.slot===slot))
                return message("该专用格已有物品，请刷新后双击修改数量。","warning");
            open("add",[],0,{id,name,slot});
        },
        inventory:rows=>bindInventory(rows,!inventoryView.loading&&!inventoryView.error,inventoryView.owner),
        cargo:cargoRows,detail:details,
        matches:item=>(!rarity.value || inventoryRarity(item)===Number(rarity.value))
            && (!low.value || item.display?.level>=low.valueAsNumber)
            && (!high.value || item.display?.level<=high.valueAsNumber)
    };
})();
