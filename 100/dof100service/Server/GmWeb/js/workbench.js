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
        ["items","资产与装备",["cargo","equip-options","wardrobe","market"]],
        ["mail","邮件管理",["stackables","mail"]],
        ["dungeon","副本与周常",["dungeon-rules","weiyang","raid-progress","drop-rates","clears","pickup-announce"]],
        ["server","全服管理",["account-manager","item-query","gifts","event-center","guild-hall","channel-manager","assist","self-loop","hot-update","auction-bot"]]
    ];
    const aliases = {
        overview:"金币 点券 等级 经验 SP TP 疲劳 转职 觉醒 会员 契约 背包 装备 道具 删除 模拟 网格 列表",
        cargo:"金库 账号仓库", stackables:"时装 发送 发信 代码 道具 物品 礼盒 材料 批量 预设 收藏 装备 武器 套装 增幅 锻造 邮件 发放",
        mail:"邮箱 邮件管理", "event-center":"特权 活动中心", "drop-rates":"爆率 疲劳",
        "raid-progress":"团本", "dungeon-rules":"解锁", wardrobe:"时装 试衣", market:"拍卖行", "self-loop":"兑换 点券 金币 货架 流水 冻结",
        "account-manager":"账号 角色 UID CID 点券 等级 职业 在线",
        "item-query":"道具查询 全服道具 物品查询 金币查询 背包 仓库 穿戴 账号金库 邮件附件 持有数量",
        "hot-update":"热更新 出售价 成功率 史诗掉率 智慧引导 圣者遗物箱 遗物箱 奖励 概率 道具 改库",
        "auction-bot":"拍卖行机器人 机器人 自动补货 回收 一键下架 上架 参考价 倍率 调价 经济",
        "channel-manager":"频道管理 频道 线路 分线 开放 关闭 服务器",
        "pickup-announce":"拾取播报 拾取 喇叭 公告 史诗 传说 神器 神话 物品链接 播报 奖励"
    };
    const pinned = new Set(read("favorites", ["overview","stackables","mail"]).map(gmPageKey)
        .filter(key => tabs.has(key)));
    const folded = new Set(read("folded", ["people","mail","dungeon","server"]));
    const empty = nav.querySelector(".arad-nav-empty");
    const star = node("button","gm-favorite");
    document.querySelector(".tool-header h1").after(star);
    function refreshStar() {
        const added = pinned.has(page.value);
        byId("send-mail").hidden = page.value === "stackables";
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

    nav.addEventListener("click", event => {
        if (event.target.closest("[data-tab]")) reveal();
    });
})();
