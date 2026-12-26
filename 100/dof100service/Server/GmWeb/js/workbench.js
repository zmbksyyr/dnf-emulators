(() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const nav = document.querySelector(".tool-navigation");
    const search = document.querySelector(".arad-nav-search");
    const tabs = new Map([...nav.querySelectorAll("[data-tab]")].map(tab => [tab.dataset.tab, tab]));
    const page = byId("tool-page");
    const read = (key, defaults) => {
        try {
            const value = JSON.parse(localStorage.getItem("gm-workbench-" + key));
            if (Array.isArray(value)) return value;
        } catch { /* 存储不可用时只有当前窗口生效 */ }
        return defaults;
    };
    function save(key, value) {
        try { localStorage.setItem("gm-workbench-" + key, JSON.stringify([...value])); } catch {}
    }
    function node(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text != null) el.textContent = text;
        if (tag === "button") el.type = "button";
        return el;
    }
    const brand = document.querySelector(".arad-brand");
    brand.innerHTML = uiIcon("overview") + "<strong>阿拉德管理局</strong><span>DNF 100CN　/　GM</span>";
    search.placeholder = "查找功能　Ctrl + K";
    search.setAttribute("aria-keyshortcuts","Control+k");
    document.querySelector(".arad-character-open").title = "查找玩家 · Alt + K";
    byId("search").placeholder = "账号 / 角色 / UID / CID";

    // 移动原来的按钮而非复制，避免重复的路由、监听器与活动状态。
    const groups = [
        ["people","角色与任务",["overview","quests","mercenary","wedding","save-values"]],
        ["items","资产与装备",["inventory","cargo","equip-options","wardrobe","market"]],
        ["mail","邮件与发放",["compose","give","stackables","mail"]],
        ["dungeon","副本与周常",["dungeon-rules","weiyang","raid-progress","drop-rates","clears","pickup-announce"]],
        ["server","全服管理",["account-manager","item-query","gifts","event-center","guild-hall","assist","self-loop","hot-update"]]
    ];
    const aliases = {
        overview:"金币 点券 等级 经验 SP TP 疲劳 转职 觉醒 会员 契约", inventory:"背包 装备 道具 删除",
        cargo:"金库 账号仓库", give:"装备 武器 套装 增幅 锻造", stackables:"道具 物品 礼盒 材料 批量 预设",
        compose:"邮件 发信 发送 代码", mail:"邮箱 邮件管理", "event-center":"特权 活动中心", "drop-rates":"爆率 疲劳",
        "raid-progress":"团本", "dungeon-rules":"解锁", wardrobe:"时装 试衣", market:"拍卖行", "self-loop":"兑换 点券 金币 货架 流水 冻结",
        "account-manager":"账号 角色 UID CID 点券 等级 职业 在线",
        "item-query":"道具查询 全服道具 物品查询 金币查询 背包 仓库 穿戴 账号金库 邮件附件 持有数量",
        "hot-update":"热更新 出售价 成功率 史诗掉率 智慧引导 圣者遗物箱 遗物箱 奖励 概率 道具 改库",
        "pickup-announce":"拾取播报 拾取 喇叭 公告 史诗 传说 神器 神话 物品链接 播报 奖励"
    };
    const pinned = new Set(read("favorites", ["overview","stackables","give","inventory","mail"]).filter(key => tabs.has(key)));
    const folded = new Set(read("folded", ["people","mail","dungeon","server"]));
    const empty = nav.querySelector(".arad-nav-empty");
    const star = node("button","gm-favorite");
    document.querySelector(".tool-header h1").after(star);
    function refreshStar() {
        const added = pinned.has(page.value);
        star.title = (added ? "移出常用" : "加入常用") + " · " + tabs.get(page.value)?.title;
        star.setAttribute("aria-label", star.title);
        star.setAttribute("aria-pressed", String(added));
        star.textContent = added ? "★" : "☆";
    }
    const sections = new Map();
    function filter() {
        const q = search.value.trim().toLowerCase();
        let found = 0;
        for (const [key, tab] of tabs) {
            tab.hidden = !!q && !(tab.title+" "+(aliases[key] || "")+" "+key).toLowerCase().includes(q);
            if (!tab.hidden) found++;
        }
        for (const [id, {header, list}] of sections) {
            const active = list.contains(tabs.get(page.value));
            const open = !!q || !folded.has(id);
            header.classList.toggle("has-active",active && !open);
            header.hidden = !!q;
            header.setAttribute("aria-expanded",String(open));
            list.hidden = !open;
        }
        empty.hidden = found > 0;
        refreshStar();
    }
    function buildNav() {
        const root = document.createDocumentFragment();
        sections.clear();
        const used = new Set();
        function group(key,title,ids) {
            const list = node("div","gm-nav-list");
            list.id = "gm-links-"+key;
            for (const id of ids) {
                if (tabs.has(id) && !used.has(id)) {
                    list.append(tabs.get(id));
                    used.add(id);
                }
            }
            if (!list.childElementCount) return;
            const header = node("button","gm-nav-heading",title);
            header.setAttribute("aria-controls",list.id);
            header.onclick = () => {
                if (folded.has(key)) folded.delete(key); else folded.add(key);
                save("folded",folded);
                filter();
            };
            header.append(node("span",null,list.childElementCount));
            sections.set(key,{header,list});
            root.append(header,list);
        }
        group("pinned","常用功能",pinned);
        groups.forEach(args => group(...args));
        group("other","其他功能",tabs.keys());
        nav.replaceChildren(root,empty);
        filter();
    }
    function reveal() {
        const tab = tabs.get(page.value);
        if (tab) folded.delete(tab.parentElement.id.slice("gm-links-".length));
        search.value = "";
        filter();
        if (tab && (tab.offsetTop < nav.scrollTop || tab.offsetTop + tab.clientHeight > nav.scrollTop + nav.clientHeight))
            tab.scrollIntoView({block:"nearest"});
    }
    star.onclick = () => {
        if (pinned.has(page.value)) pinned.delete(page.value); else pinned.add(page.value);
        save("favorites",pinned);
        buildNav();
        reveal();
    };
    search.oninput = filter;
    search.onkeydown = event => {
        if (event.isComposing) return;
        if (event.key === "Escape") { search.value = ""; filter(); }
        if (event.key === "Enter") nav.querySelector(".gm-nav-list:not([hidden]) [data-tab]:not([hidden])")?.click();
    };
    buildNav();
    reveal();

    // 分类数据与选择逻辑仍由原目录负责，工具条用原生选择框完整显示，不再挤占表格。
    function category(prefix, sourceId, label) {
        const source = byId(sourceId);
        const picker = node("select","gm-filter-type");
        picker.id = prefix+"-category";
        picker.setAttribute("aria-label",label);
        byId(prefix+"-query").after(picker);
        source.hidden = true;
        let buttons = [];
        function update() {
            buttons = [...source.querySelectorAll("button.cat")];
            const options = document.createDocumentFragment();
            let parent = options;
            for (const item of source.children) {
                if (item.classList.contains("group-title")) {
                    parent = document.createElement("optgroup");
                    parent.label = item.textContent;
                    options.append(parent);
                } else if (item.classList.contains("cat")) {
                    const index = buttons.indexOf(item);
                    const text = index === 0 ? "全部分类" : item.textContent;
                    parent.append(new Option(text,String(index),false,item.classList.contains("active")));
                }
            }
            if (!buttons.length) options.append(new Option("全部分类",""));
            picker.replaceChildren(options);
            picker.disabled = !buttons.length;
        }
        picker.onchange = () => buttons[picker.value]?.click();
        new MutationObserver(update).observe(source,{childList:true, subtree:true, attributes:true, attributeFilter:["class"]});
        update();
    }
    category("stack","stack-type-nav","物品分类");
    category("item","item-category-nav","装备分类");
    byId("stack-query").placeholder = "搜索物品名称或编号";
    const cart = node("section","gm-cart");
    cart.setAttribute("aria-label","发放清单");
    cart.innerHTML = '<div class="gm-cart-head"><b>发放清单</b><button type="button" class="gm-cart-edit">编辑</button></div>'+
        '<div class="gm-cart-target"></div><div class="gm-cart-rows"></div>'+
        '<div class="gm-cart-total" aria-live="polite"></div><div class="gm-cart-note"></div>'+
        '<button class="primary gm-cart-review" type="button">核对清单</button>';
    const cartRows = cart.querySelector(".gm-cart-rows");
    const review = cart.querySelector(".gm-cart-review");
    const edit = cart.querySelector(".gm-cart-edit");
    edit.onclick = review.onclick = () => window.GmBatch.open();
    const states = {sending:"发送中",success:"已送达",queued:"已排队",unknown:"未确认",error:"未发出"};
    let lastRows;
    function updateCart() {
        if (!["compose","stackables"].includes(page.value)) return;
        const snap = window.GmBatch.snapshot();
        const {items,recipient,pending,locked,blocked} = snap;
        const who = recipient || window.DNF100GMContext.getCharacter();
        const panel = document.querySelector('[data-panel="'+page.value+'"]');
        if (cart.parentNode !== panel) panel.append(cart);
        cart.hidden = !items.length && !pending && page.value === "stackables";
        cart.classList.toggle("is-blocked",blocked);
        const target = cart.querySelector(".gm-cart-target");
        target.textContent = who ? who.name + (who.cid == null ? " · 账号 "+who.accountId : " · CID "+who.cid) : "未选择角色";
        target.title = target.textContent;
        const signature = JSON.stringify(items);
        if (signature !== lastRows) {
            lastRows = signature;
            const frag = document.createDocumentFragment();
            if (!items.length) frag.append(node("p","hint","还没有附件，按代码添加或从物品列表选择。"));
            for (const item of items) {
                const row = node("div","gm-cart-row");
                const img = node("img");
                img.loading = "lazy";
                img.alt = "";
                img.onload = () => { img.style.visibility=""; };
                img.onerror = () => { img.style.visibility="hidden"; };
                if (!window.GmLocalAssets?.item?.(img,item.itemId))
                    img.src = "/api/items/"+item.itemId+"/icon";
                const title = node("span",null,item.name || "#"+item.itemId);
                title.title = title.textContent + " · #" + item.itemId;
                row.append(img,title,node("b",null,"× "+item.count));
                if (states[item.state]) row.append(node("small",null,states[item.state]));
                else {
                    const remove = node("button",null,"×");
                    remove.disabled = !item.canRemove;
                    remove.title = "移除 "+title.textContent;
                    remove.setAttribute("aria-label",remove.title);
                    remove.onclick = () => window.GmBatch.remove(item.itemId);
                    row.append(remove);
                }
                frag.append(row);
            }
            cartRows.replaceChildren(frag);
        }
        cart.querySelector(".gm-cart-total").textContent = items.length+" 种 · "+items.reduce((s,v)=>s+v.count,0)+" 件";
        const unknown = items.some(v => v.state === "unknown");
        cart.querySelector(".gm-cart-note").textContent = blocked ? "收件人与当前角色不同" :
            pending ? "正在校验 "+pending+" 项" : unknown ? "结果未确认，请先核对邮箱" : "每种物品单独一封邮件";
        edit.disabled = review.disabled = locked;
        review.textContent = blocked ? "核对收件人" : !items.length ? "批量添加" :
            items.every(v=>v.state==="success" || v.state==="queued") ? "查看发送记录" : "核对并发送";
    }
    nav.addEventListener("click",event => {
        if (!event.target.closest("[data-tab]")) return;
        reveal();
        updateCart();
    });
    let frame;
    function schedule() {
        if (!frame) frame = requestAnimationFrame(() => { frame = 0; updateCart(); });
    }
    for (const event of ["gm:batch-changed","dnf100:character-selected","dnf100:characters-updated"])
        document.addEventListener(event,schedule);
    updateCart();
})();
