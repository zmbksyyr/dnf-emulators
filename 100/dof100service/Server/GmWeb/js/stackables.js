const stackTypeLabels={"waste":"消耗品","material":"材料","booster":"礼盒","booster selection":"自选礼盒","booster random":"随机礼盒","cera booster":"商城礼盒","cera package":"商城礼包","usable cera package":"可使用商城礼包","grouped random box":"组合随机礼盒","avatar emblem":"装扮徽章","auto enchant":"附魔宝珠","enchant waste":"附魔道具","recipe":"配方","material expert job":"副职业材料","contract":"契约","dye":"染色剂","feed":"宠物饲料","throw":"投掷道具","town and dungeon":"城镇与地下城道具","expert town potion":"副职业药剂","town status potion":"城镇药剂","teleport potion":"传送药剂","npc teleport potion":"NPC传送药剂","unlimited waste":"不限次数消耗品","unlimited town and dungeon":"不限次数城镇与地下城道具","etc":"特殊功能道具","upgradable legacy":"升级抽奖道具","quest":"任务物品","disguise":"变身道具","legacy":"旧式袖珍罐","dungeon and life recipe":"生活制作图","only effect":"特效道具","getitem use action":"获取动作道具","upgrade limit cube":"限定升级晶体","achievement item":"成就道具","random disguise":"随机变身道具","virtual":"虚拟道具","quest receive":"任务接取道具","dungeon and life booster":"生活礼盒","scale effect":"缩放特效道具","multi upgradable legacy":"多级抽奖道具","monster tarot card":"怪物塔罗牌","flag gem":"守护珠","waste instant item":"即时消耗品","guild contents":"公会道具","smart drop":"特殊掉落奖励","set":"放置道具","stackable":"其他堆叠物","creature expitem":"宠物经验道具","global effect":"全局特效道具","stackable legacy":"旧式堆叠抽奖道具","remodel lottery":"改造抽奖道具","creature":"宠物消耗道具","unlimited etc":"不限次数特殊道具","consumption":"消耗类道具","multi upgradable legacy bonus cera":"商城多级抽奖道具","material instant item":"即时材料","item upgrad buff usual upgrade":"强化增益道具","apc legacy":"人偶抽奖道具","auto use special buff":"自动增益道具","avatar gift":"装扮兑换券","booster item crafting":"装备制作道具","compass":"司南","comsumption":"收集消耗道具","couple room item":"婚房装饰","coupon":"优惠券","epic equipment transform":"史诗装备转换","equipment effect":"装备特效","gold kaleido":"黄金品级调整箱","item upgrad buff amplify upgrade":"增幅增益道具","lucky box":"圣者遗物箱","motion usable":"动作消耗道具","new lucky box":"活动抽奖道具","new lucky box gold":"金币袖珍罐","primeval legacy item change tickets":"太初传世变更券","random goblin upgradable legacy":"幸运魔盒","random reward item":"随机奖励道具","random ss upgradable legacy":"炽星魔盒","random upgradable legacy":"随机抽奖道具","rune":"符文"};

// 道具和装备共用筛选、分页及搜索。发放仍由各自的原生接口核验。
function showStackableItem(id) {
    if (Number.isSafeInteger(id) && id > 0) window.GmSend.openItem(id, "stackable", 1);
}
// 单发、批量、刷新恢复共用同一回执映射。
const stackRequests = new Map();
window.GmSend = (() => {
    "use strict";
    const byId = id => document.getElementById(id);
    const panel = $('[data-panel="stackables"]'), route = $('[data-tab="stackables"]');
    const query = byId("stack-query"), form = byId("stack-search"), results = byId("stack-results");
    const filters = byId("send-filters"), toggle = byId("send-filter");
    const stacks = byId("send-stack"), equipment = byId("send-equipment");
    const stackType = byId("stack-category"), type = byId("send-type");
    const job = byId("send-job"), rarity = byId("send-rarity");
    const min = byId("send-min"), max = byId("send-max"), warning = byId("send-warning");
    const page = window.GmCatalogLayout.pager("stack", offset => load(offset));
    let sequence = 0, lastKey, applied, loading, typeRequest, focusItem;
    const preflights = new Set();

    function rowNode(tag, text, cls) {
        const node = document.createElement(tag);
        if (text != null) node.textContent = text;
        if (cls) node.className = cls;
        return node;
    }
    function button(label, action, cls = "secondary") {
        const b = rowNode("button", label, cls);
        b.type = "button";
        b.onclick = action;
        return b;
    }
    function warn(text) {
        warning.textContent = text || "";
        warning.hidden = !text;
    }
    function prepareEquipment() {
        if (type.options.length > 1) return;
        const lib = window.GmSendEquipment;
        for (const [title, entries] of Object.entries(lib.groups)) {
            const group = rowNode("optgroup");
            group.label = title;
            for (const [key, label] of Object.entries(entries)) {
                const text = title === "时装" ? lib.typeLabel(key) : label;
                group.append(new Option(text, key));
            }
            if (group.childElementCount) type.append(group);
        }
        lib.jobs.forEach((label, index) => job.append(new Option(label, index)));
        lib.rarities.forEach((label, index) => rarity.append(new Option(label, index)));
    }
    async function prepareStacks() {
        if (typeRequest) return;
        try {
            typeRequest = api("stackable-types");
            const kinds = await typeRequest;
            for (const k of kinds.sort((a,b) => b.count - a.count))
                stackType.append(new Option(stackTypeLabels[k.type] || k.label || k.type, k.type));
        } catch (error) {
            typeRequest = null;
            message("道具分类读取失败，仍可按名称搜索。" + error.message, "warning");
        }
    }
    function syncFilters() {
        byId("send-stack-options").hidden = !stacks.checked;
        byId("send-equipment-options").hidden = !equipment.checked;
        if (equipment.checked) prepareEquipment();
        if (stacks.checked) prepareStacks();
        const label = stacks.checked ? (equipment.checked ? "道具和装备" : "道具") : equipment.checked ? "装备" : "";
        byId("send-scope").textContent = label ? "" : "不限类型";
        toggle.textContent = label ? "高级筛选 · " + label : "高级筛选";
        toggle.classList.toggle("has-filter", !!label);
        max.setCustomValidity(equipment.checked && max.value && min.valueAsNumber > max.valueAsNumber
            ? "最高等级不能小于最低等级" : "");
    }
    function clearFilters() {
        stacks.checked = equipment.checked = false;
        for (const element of [stackType, type, job, rarity, min, max]) element.value = "";
        syncFilters();
    }
    function criteria() {
        const all = !stacks.checked && !equipment.checked;
        return {
            q: query.value.trim(), stack: all || stacks.checked, equipment: all || equipment.checked,
            stackType: stacks.checked ? stackType.value : "", type: equipment.checked ? type.value : "",
            job: equipment.checked ? job.value : "", rarity: equipment.checked ? rarity.value : "",
            minLevel: equipment.checked ? min.value : "", maxLevel: equipment.checked ? max.value : ""
        };
    }
    // 同一目标、物品、数量重试复用请求号。成功或明确拒绝才丢弃未决回执。
    const identity = role => role && JSON.stringify([role.accountId, role.uid, role.id, role.cid, role.name]);
    async function sendStackable(item, count) {
        if (!selected || !onlineMailReady || busy || window.GmOperationActivity.pending()) {
            message(!selected ? "请先选择角色。" : "当前无法发送，请检查邮件服务和进行中的操作。", "warning");
            return false;
        }
        if (!item.id || !Number.isInteger(count) || count < 1 || count > 1000000) {
            message("请选择有效物品，数量为 1 至 100 万的整数。", "warning");
            return false;
        }
        const who = selected, target = identity(who), key = JSON.stringify([who.id,item.id,count]);
        if (preflights.has(key)) return false;
        preflights.add(key);
        let info;
        try {
            info = await api("items/" + item.id);
        } catch (e) {
            if (!e.notImplemented) { message(e.message, "error", "不能发放"); return false; }
        } finally { preflights.delete(key); }
        if (identity(selected) !== target || busy || !onlineMailReady || GmOperationActivity.pending()) {
            message("收件角色或服务状态已改变，本次未发送。","warning");
            return false;
        }
        if (info?.grantable === false || (info?.kind === "equipment")) {
            message(info.refusal || "此物品不能通过普通道具邮件发送。","warning","不能发放");
            return false;
        }
        if (info?.maximumCount && count > info.maximumCount) {
            message("一次最多发放 " + info.maximumCount.toLocaleString("zh-CN") + " 个。","warning","数量超出");
            return false;
        }
        const special = ["creature","talisman"].includes(info?.grant);
        const slot = info?.grant === "talisman" ? "护石栏" : "宠物栏";
        if (special) {
            if (!onlineAdminReady || selected.accountOnline) {
                message("直接放入" + slot + "需要管理员权限，且账号须返回选角或退出游戏。","warning");
                return false;
            }
            if (!confirm("把 " + item.name + " × " + count + " 直接放进「" + who.name + "」的" + slot + "？")) return false;
        }
        const requestId = stackRequests.get(key) || crypto.randomUUID();
        stackRequests.set(key,requestId);
        busy = true;
        lock();
        try {
            const base = "characters/" + who.id + "/";
            const reply = special
                ? await api(base + info.grant, {requestId,itemIds:[item.id],value:count,revision:selected.revision})
                : await api(base + "stackable-mail", {requestId,itemId:item.id,count});
            stackRequests.delete(key);
            if (special) {
                message(reply.message || gmSaveText("已放进" + slot + "，重新进入角色后可见。","物品已写入存档，请在游戏中核对。"));
                await refresh();
            } else await afterMailDelivery(who, item.name, count, reply);
            return true;
        } catch (error) {
            if (error.notImplemented || (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408))
                stackRequests.delete(key);
            message(error.message, error.notImplemented ? "warning" : "error", error.notImplemented ? "未实现" : undefined);
            if (["gm_revision_changed","gm_account_online"].includes(error.reason)) await refresh();
            return false;
        } finally {
            busy = false;
            lock();
        }
    }
    function row(item, index) {
        const lib = window.GmSendEquipment, equip = item.kind === "equipment";
        const tr = rowNode("tr"), name = rowNode("td"), icon = rowNode("div", null, "gm-inventory-item");
        tr.dataset.itemRow = index;
        tr.dataset.itemId = item.id;
        tr.dataset.kind = item.kind;
        tr.style.setProperty("--row-index",index);
        const label = rowNode("span",item.name,"item-card-name");
        label.title = item.name;
        icon.append(createItemIcon(item.id,0), label);
        name.append(icon);
        const text = equip ? [lib.typeLabel(item.type) || "装备",lib.rarityLabel(item.rarity),"Lv." + item.level].join(" · ")
            : stackTypeLabels[item.type] || item.type || "道具";
        const category = rowNode("td",text), number = rowNode("td",item.id);
        category.title = text + (equip && item.jobLabel ? " · " + item.jobLabel : "");
        number.title = String(item.id);
        const quantity = rowNode("td"), actions = rowNode("td");
        tr.append(name,category,number,quantity,actions);
        if (!item.id) {
            quantity.textContent = "—";
            actions.append(button("改金币", () => {
                $('[data-tab="overview"]').click();
                $('.arad-metric[data-tone="gold"]')?.click();
            }));
            return tr;
        }
        if (item.skin) {
            quantity.textContent = "1 张";
            category.textContent = "武器外观卡 · Lv." + item.level;
            actions.append(lib.actions(item));
            return tr;
        }
        const input = rowNode("input");
        input.className = "stack-quantity";
        input.type = "number";
        input.min = "1";
        input.max = equip ? "9" : "1000000";
        input.required = true;
        input.dataset.noSlider = "";
        input.defaultValue = window.GmFavorites.count(item.id);
        input.value = focusItem?.id === item.id && focusItem.kind === item.kind
            ? focusItem.count : window.GmDraftQuantity?.(item.id) ?? input.defaultValue;
        input.setAttribute("aria-label",item.name+" 发放数量");
        input.onfocus = () => input.select();
        quantity.append(input);
        icon.prepend(window.GmFavorites.button(item, () => input.valueAsNumber));
        if (equip) {
            const buttons = lib.actions(item, () => input.valueAsNumber);
            const give = buttons.firstElementChild;
            give.addEventListener("click", event => {
                if (!input.reportValidity()) event.stopImmediatePropagation();
            }, true);
            actions.append(buttons);
        } else {
            const send = button("发放", () => {
                if (input.reportValidity()) sendStackable(item,input.valueAsNumber);
            },"write");
            send.title = "向当前角色直接发送道具邮件";
            actions.append(send, GmCatalogLayout.addToBatch(item,input));
            if (window.GmPackages?.isBox(item.type))
                actions.append(button("内容", () => GmPackages.open(item), "secondary package-open"));
        }
        return tr;
    }
    function emptyRow(text) {
        const tr = rowNode("tr"), cell = rowNode("td",text,"send-empty");
        cell.colSpan = 5;
        if (stacks.checked || equipment.checked) cell.append(button("清除筛选", () => byId("stack-reset").click()));
        tr.append(cell);
        return tr;
    }
    async function load(offset = 0, options = applied || criteria()) {
        if (panel.hidden || byId("content").hidden) return;
        const limit = GmCatalogLayout.size("stack");
        const signature = JSON.stringify([options,offset,limit]);
        if (loading === signature) return;
        const ticket = ++sequence;
        loading = signature;
        applied = options;
        const copyOnly = options.equipment && GmSendSearch.copyOnly(options.type);
        const slot=options.type==="avatar" || options.type.endsWith(" avatar") ? "give.avatar" : options.type==="creature" ? "give.creature" : null;
        const directPending = slot && !window.GmCopy?.active && window.GmCapabilities?.implemented(slot) === false;
        if (copyOnly || directPending) GmSendEquipment.showCopyLink(warning);
        else warn("");
        if (directPending) warning.firstChild.textContent = "直发"+(slot==="give.avatar"?"时装栏":"宠物栏")+" · 本服待接入　";
        results.setAttribute("aria-busy","true");
        try {
            const response = await GmSendSearch.search({...options,offset,limit});
            if (sequence !== ticket) return;
            if (offset && offset >= response.total) return load(0, options);
            const fragment = document.createDocumentFragment();
            response.items.forEach((item,i) => fragment.append(row(item,offset+i+1)));
            if (!response.items.length) fragment.append(emptyRow(copyOnly
                ? GmSendEquipment.typeLabel(options.type) + "可在副本中发放" : "没有匹配的物品"));
            results.replaceChildren(fragment);
            if (!copyOnly && !directPending) warn(response.warning);
            lastKey = response.items.length ? JSON.stringify(options) : null;
            focusItem = undefined;
            page(offset, limit, response.total, options.q);
            lock();
            GmCatalogLayout.syncBatch();
        } catch (error) {
            if (sequence !== ticket) return;
            lastKey = null;
            warn("");
            results.replaceChildren(emptyRow(error.message));
            page(0,limit,0,options.q);
        } finally {
            if (sequence === ticket) {
                loading = null;
                results.removeAttribute("aria-busy");
            }
        }
    }
    function search() {
        syncFilters();
        if (form.reportValidity()) load(0,criteria());
    }
    form.onsubmit = e => { e.preventDefault(); search(); };
    query.addEventListener("search", () => { if (!query.value) search(); });
    toggle.onclick = () => {
        filters.hidden = !filters.hidden;
        toggle.setAttribute("aria-expanded", String(!filters.hidden));
    };
    filters.onchange = () => { syncFilters(); search(); };
    filters.oninput = () => max.setCustomValidity("");
    byId("stack-reset").onclick = () => { clearFilters(); search(); };
    function activate() {
        if (focusItem || lastKey !== JSON.stringify(criteria())) search();
    }
    route.addEventListener("click",activate);
    document.addEventListener("dnf100:character-selected", () => {
        if (selected && !panel.hidden && !applied) activate();
    });
    function openItem(id,kind,count) {
        clearFilters();
        query.value = String(id);
        focusItem = {id,kind,count};
        route.click();
    }
    return {openItem,sendStackable};
})();
