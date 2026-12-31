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
    const stacks = byId("send-stack"), equipment = byId("send-equipment"), avatar = byId("send-avatar");
    const stackType = byId("stack-category"), type = byId("send-type");
    const job = byId("send-job"), rarity = byId("send-rarity");
    const min = byId("send-min"), max = byId("send-max"), warning = byId("send-warning");
    const page = window.GmCatalogLayout.pager("stack", offset => load(offset));
    let sequence = 0, lastKey, applied, loading, typeRequest, focusItem;
    const preflights = new Set();
    // 发送对象：当前角色仅走原有单发；其余范围由服务端按范围选角并逐个投递。
    const recipient = byId("send-recipient"), recipientBar = byId("send-recipient-bar"), recipientHint = byId("send-recipient-hint");
    const scopeNames = {current:"当前角色", online:"在线角色", all:"全部角色", accounts:"按账号首个角色位"};
    const broadcastRequests = new Map(), directRequests = new Map();
    const bagToggle = byId("send-prefer-bag");
    let scope = "current", preferBag = true;
    const canBag = () => scope === "current" && !window.GmCopy?.active;
    const autoBag = () => preferBag && canBag();
    function scopeCounts() {
        return {
            current: selected ? 1 : 0,
            online: rows.filter(row => row.online).length,
            all: rows.length,
            accounts: new Set(rows.map(row => row.accountId ?? row.accountName)).size
        };
    }
    function scopeTitle() {
        return scope === "current" ? "当前角色" + (selected ? "（" + selected.name + "）" : "") : scopeNames[scope];
    }
    function scopeSummary(counts) {
        if (scope === "online") return counts.online ? "向当前在线的 " + counts.online + " 个角色各发送一份。" : "当前没有在线角色。";
        if (scope === "all") return counts.all ? "向本服全部 " + counts.all + " 个角色各发送一份，离线角色也直接入箱。" : "当前没有可发送的角色。";
        if (scope === "accounts") return counts.accounts ? "向 " + counts.accounts + " 个账号各发送一份，寄给每个账号的第一个角色位。" : "当前没有可发送的账号。";
        return "";
    }
    let previousRecipient;
    function syncRecipient() {
        if (!recipient) return;
        const counts = scopeCounts();
        const label = selected ? "（" + selected.name + "）" : "";
        const key = JSON.stringify([label, counts.online, counts.all, counts.accounts]);
        if (key !== previousRecipient) {
            previousRecipient = key;
            recipient.replaceChildren(new Option("当前角色" + label, "current"),
                new Option("在线角色（" + counts.online + "）", "online"),
                new Option("全部角色（" + counts.all + "）", "all"),
                new Option("按账号首个角色（" + counts.accounts + " 个账号）", "accounts"));
        }
        recipient.value = scope;
        recipientBar.dataset.scope = scope;
        bagToggle.checked = autoBag();
        bagToggle.disabled = !canBag() || busy || !!window.GmOperationActivity?.pending();
        bagToggle.parentElement.title = !canBag() ? "当前范围仅支持邮件"
            : bagToggle.disabled ? "发送处理中" : "勾选后优先放入背包，容量不足时改发邮件。取消勾选直接发邮件。";
        recipientHint.textContent = scopeSummary(counts);
        const gold = results.querySelector(".send-balance");
        if (gold) gold.textContent = scope === "current" && selected?.gold != null ? selected.gold.toLocaleString("zh-CN") : "";
    }
    results.addEventListener("gm:grid-ready",()=>{lock(); syncScopeButtons();});
    function syncScopeButtons() {
        const single = scope === "current";
        syncWriteState();
        for (const button of results.querySelectorAll(".gm-add-item")) {
            button.disabled = !single;
            if (!single) button.title = "批量发送仅支持当前角色";
        }
        for (const button of results.querySelectorAll(".set-row-action")) {
            button.disabled = !single;
            button.title = single ? "检测到套装，打开并发放当前职业的整套" : "整套发放仅支持当前角色";
        }
        for (const button of results.querySelectorAll("button.write")) {
            button.title = single ? (autoBag() ? "优先放入当前角色背包，放不下时自动改发邮件" : "向当前角色发送道具邮件")
                : "向" + scopeNames[scope] + "群发道具邮件";
        }
        const batch = byId("batch-open");
        if (batch) {
            batch.disabled = !single;
            batch.title = single ? "" : "批量发送仅支持当前角色";
        }
        if (!single) return false;
        window.GmCatalogLayout.syncBatch();
        return true;
    }
    function setMode(bag) {
        preferBag = bag;
        syncRecipient();
        syncScopeButtons();
    }
    bagToggle.onchange = () => setMode(bagToggle.checked);

    const rowNode = GmUI.textEl;
    const {button} = GmUI;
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
        const options = criteria();
        byId("send-all").setAttribute("aria-pressed", String(!stacks.checked && !equipment.checked && !avatar.checked));
        byId("send-stack-options").hidden = !options.stack;
        byId("send-equipment-options").hidden = !options.equipment;
        if (!filters.hidden && options.equipment) prepareEquipment();
        if (!filters.hidden && options.stack) prepareStacks();
        toggle.classList.toggle("has-filter", !!(options.stackType || options.type || options.job || options.rarity || options.minLevel || options.maxLevel));
        max.setCustomValidity(options.equipment && max.value && min.valueAsNumber > max.valueAsNumber
            ? "最高等级不能小于最低等级" : "");
    }
    function clearFilters() {
        stacks.checked = equipment.checked = avatar.checked = false;
        for (const element of [stackType, type, job, rarity, min, max]) element.value = "";
        syncFilters();
    }
    function criteria() {
        const all = !stacks.checked && !equipment.checked && !avatar.checked;
        const equip = all || equipment.checked || avatar.checked;
        return {
            q: query.value.trim(), stack: all || stacks.checked, equipment: equip,
            group: equipment.checked === avatar.checked ? "" : avatar.checked ? "avatar" : "equipment",
            stackType: all || stacks.checked ? stackType.value : "", type: equip ? type.value : "",
            job: equip ? job.value : "", rarity: equip ? rarity.value : "",
            minLevel: equip ? min.value : "", maxLevel: equip ? max.value : ""
        };
    }
    function announceBroadcast(reply, itemName, count, targetName = scopeTitle()) {
        const parts = [];
        if (reply?.delivered) parts.push("送达 " + reply.delivered);
        if (reply?.queued) parts.push("排队 " + reply.queued);
        if (reply?.failed) parts.push("失败 " + reply.failed);
        let text = "已向「" + (reply?.scopeName || targetName) + "」的 " + (reply?.total ?? 0) + " 个角色各发送 " +
            itemName + " × " + count + "：" + (parts.join("，") || "无结果") + "。";
        const bad = (reply?.results || []).filter(row => row.status !== "Granted" && row.status !== "Replay" && row.status !== "Queued");
        if (bad.length) {
            text += " " + bad.slice(0, 3).map(row => row.name + "（" + (row.message || row.status) + "）").join("；") +
                (bad.length > 3 ? " 等 " + bad.length + " 个" : "") + "。";
        }
        if (reply?.failed) text += " 在本页以相同范围、物品和参数重试会复用请求号。请勿刷新后直接重发。";
        const tone = reply?.failed ? "warning" : "success";
        const title = reply?.failed ? (reply.delivered || reply.queued ? "部分发放失败" : "发放失败")
            : reply?.queued ? "等待投递" : "群发完成";
        message(text, tone, title);
    }
    async function sendBroadcast(item, count, enchantLevel = null) {
        const requestedScope = scope;
        const targets = scopeCounts()[requestedScope] || 0;
        if (!targets) {
            message(requestedScope === "online" ? "当前没有在线角色。" : "当前没有可发送的角色。", "warning", "没有目标");
            return false;
        }
        const who = selected, target = identity(who), key = JSON.stringify(["broadcast", requestedScope, item.id, count, enchantLevel]);
        if (preflights.has(key)) return false;
        preflights.add(key);
        let info;
        try {
            info = await GmSendSearch.read("items/" + item.id);
        } catch (e) {
            if (!e.notImplemented) { message(e.message, "error", "不能发放"); return false; }
        } finally { preflights.delete(key); }
        if (scope !== requestedScope || identity(selected) !== target || busy || !onlineMailReady || window.GmOperationActivity.pending()) {
            message("发送范围、收件角色或服务状态已改变，本次未发送。", "warning");
            return false;
        }
        if (info?.grantable === false || (info?.kind === "equipment")) {
            message(info.refusal || "此物品不能通过普通道具邮件发送。", "warning", "不能发放");
            return false;
        }
        if (info?.maximumCount && count > info.maximumCount) {
            message("一次最多发放 " + info.maximumCount.toLocaleString("zh-CN") + " 个。", "warning", "数量超出");
            return false;
        }
        if (["creature", "talisman"].includes(info?.grant)) {
            message("宠物和护石只能直接放进当前角色的专用栏位，不能群发。", "warning", "不能群发");
            return false;
        }
        if (!await GmUI.confirm("确认向「" + scopeNames[requestedScope] + "」共 " + targets + " 个目标各发送「" + item.name + "」× " + count + "？")) return false;
        if (scope !== requestedScope || scopeCounts()[requestedScope] !== targets || identity(selected) !== target ||
            busy || !onlineMailReady || window.GmOperationActivity.pending()) return false;
        const requestId = broadcastRequests.get(key) || crypto.randomUUID();
        broadcastRequests.set(key, requestId);
        busy = true;
        lock();
        try {
            const body = {requestId, itemId:item.id, count, scope:requestedScope};
            if (enchantLevel != null) body.enchantLevel = enchantLevel;
            const reply = await api("mail-broadcast", body, 120000);
            if (!reply.failed) broadcastRequests.delete(key);
            announceBroadcast(reply, item.name, count, scopeNames[requestedScope]);
            return true;
        } catch (error) {
            // 本次请求被拒绝时，上次群发仍可能有部分角色已收到邮件。
            message(error.message, error.notImplemented ? "warning" : "error", error.notImplemented ? "未实现" : undefined);
            if (["gm_revision_changed","gm_account_online"].includes(error.reason)) await refresh();
            return false;
        } finally {
            busy = false;
            lock();
        }
    }
    // 同一目标、物品、数量重试复用请求号。成功或明确拒绝才丢弃未决回执。
    const identity = GmTarget.identity;
    function canSend() {
        return !!selected && !busy && !GmOperationActivity.pending() &&
            (autoBag() ? onlineAdminReady || onlineMailReady : onlineMailReady);
    }
    async function sendStackable(item, count, quick = null, enchantLevel = null) {
        const preferBag = autoBag(), requestedScope = scope;
        if (!canSend()) {
            message(!selected ? "请先选择角色。" : "当前无法发送，请检查服务和进行中的操作。", "warning");
            return false;
        }
        if (!item.id || !Number.isInteger(count) || count < 1 || count > 1000000) {
            message("请选择有效物品，数量为 1 至 100 万的整数。", "warning");
            return false;
        }
        if (!quick && scope !== "current") return sendBroadcast(item, count, enchantLevel);
        const recipient = () => quick ? GmTarget.resolveQuick(quick) : selected;
        const target = quick ? quick.key : identity(selected);
        const unchanged = () => scope === requestedScope && identity(recipient()) === target && preferBag === autoBag();
        const checkKey = JSON.stringify([target, item.id, count, enchantLevel]);
        if (preflights.has(checkKey)) return false;
        preflights.add(checkKey);
        let info;
        try {
            info = await GmSendSearch.read("items/" + item.id);
        } catch (e) {
            if (!e.notImplemented || quick) { message(e.message, "error", "不能发放"); return false; }
        } finally { preflights.delete(checkKey); }
        if (!unchanged() || !canSend()) {
            message("发送方式、收件角色或服务状态已改变，本次未发送。","warning");
            return false;
        }
        if (info?.grantable === false || (info?.kind === "equipment")) {
            message(info.refusal || "此物品不能通过普通道具邮件发送。","warning","不能发放");
            return false;
        }
        // 仅快捷档位截到模板上限。请求去重和回执均使用实际发放量。
        if (quick && info?.maximumCount > 0) count = Math.min(count, info.maximumCount);
        const who = recipient(), key = JSON.stringify([who.id,item.id,count,enchantLevel]);
        const special = ["creature","talisman"].includes(info?.grant);
        // 未决请求先续发原路由：入包结果未知时不能改发邮件，回退邮件未确认时不能再尝试入包。
        const pendingBag = directRequests.has(key), pendingMail = stackRequests.has(key);
        // 宠物、护石只能直接进专用栏；其余普通道具按勾选优先入包。
        let bag = pendingBag || (!pendingMail && (preferBag || special));
        if (!pendingBag && !special && preferBag && !onlineAdminReady) bag = false;
        if (!pendingBag && bag && GmTarget.issue(who)) {
            if (!special && preferBag && onlineMailReady) bag = false;
            else { message(GmTarget.issue(who) || "直接放入需要管理员权限。","warning"); return false; }
        }
        if ((!bag || special) && info?.maximumCount && count > info.maximumCount) {
            message("一次最多发放 " + info.maximumCount.toLocaleString("zh-CN") + " 个。","warning","数量超出");
            return false;
        }
        const slot = info?.grant === "talisman" ? "护石栏" : special ? "宠物栏" : "背包";
        if (bag && !preferBag) {
            if (!await GmUI.confirm("把 " + item.name + " × " + count + " 直接放进「" + who.name + "」的" + slot + "？")) return false;
            if (!unchanged() || busy || !onlineAdminReady || window.GmOperationActivity.pending()) return false;
        }
        busy = true;
        lock();
        try {
            const base = "characters/" + who.id + "/";
            if (bag) {
                const route = !window.GmCopy?.active && info?.grant === "creature" ? "manage-items" :
                    special ? info.grant : "manage-items";
                if (!directRequests.has(key)) {
                    const payload = route === "manage-items"
                        ? await GmTarget.inventoryGrant(base, {action:"add", itemId:item.id, count, destination:0, autoBag:!special,
                            ...(enchantLevel == null ? {} : {enchantLevel})}, who)
                        : {itemIds:[item.id], value:count, revision:who.revision};
                    if (!unchanged()) throw Error("收件角色或发送方式已变化，本次未发送。");
                    directRequests.set(key, {...payload, requestId:crypto.randomUUID()});
                }
                try {
                    const reply = await api(base + route, directRequests.get(key));
                    directRequests.delete(key);
                    const note = reply.message || "";
                    message(who.name + " · " + item.name + " × " + count + "　" + note,
                        reply.readBack === false || note.includes("未确认") ? "warning" : "success",
                        reply.replay ? "已入包，未重复发放" : "已自动入包");
                    if (quick) await refreshQuickGrant(route);
                    else await refresh();
                    return true;
                } catch (error) {
                    if (error.notImplemented || (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408))
                        directRequests.delete(key);
                    else throw error;
                    if (special || !preferBag || !error.confirmed || error.httpStatus !== 409 || !capacityError(error)) throw error;
                    // 原生存档确认背包放不下：保持同一目标、物品和数量，自动改发普通道具邮件。
                    if (!onlineMailReady || !unchanged()) {
                        message("背包无法容纳，且当前无法改发邮件。" + error.message,"warning","没有放入");
                        return false;
                    }
                }
            }
            if (!stackRequests.has(key)) stackRequests.set(key, crypto.randomUUID());
            try {
                const body = {itemId:item.id, count, requestId:stackRequests.get(key)};
                if (enchantLevel != null) body.enchantLevel = enchantLevel;
                const reply = await api(base + "stackable-mail", body);
                stackRequests.delete(key);
                await afterMailDelivery(who, item.name, count, reply, bag ? "背包无法容纳，已自动改发邮件。" : "");
                return true;
            } catch (error) {
                if (error.notImplemented || (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408))
                    stackRequests.delete(key);
                throw error;
            }
        } catch (error) {
            message(error.message, error.notImplemented ? "warning" : "error", error.notImplemented ? "未实现" : undefined);
            if (["gm_revision_changed","gm_account_online"].includes(error.reason)) await refresh();
            return false;
        } finally {
            busy = false;
            lock();
        }
    }
    function refreshQuickGrant(route) {
        // 目录与角色资产无关，操作回执已触发增量名单刷新。专用栏下次提交需先取得新 revision。
        if (panel.hidden || route !== "manage-items") return refresh();
    }
    function capacityError(error) {
        return ["cargo_full", "weight_limit"].includes(error.reason);
    }
    function row(item, index, quick = false) {
        const lib = window.GmSendEquipment, equip = item.kind === "equipment";
        const tr = {dataset:{itemRow:index,itemId:item.id,kind:item.kind}, mount(el) {
            if (item.id) window.setItemRarity?.(el,item.rarity);
        }};
        const icon = rowNode("div",null,"gm-inventory-item");
        const label = rowNode("span",/^name_\d+$/.test(item.name) ? (equip ? "未命名装备" : "未命名道具") : item.name,"item-card-name");
        icon.append(createItemIcon(item.id,item.rarity,label), label);
        const text = item.skin ? "武器外观卡" : equip ? lib.typeLabel(item.type) || "装备"
            : stackTypeLabels[item.type] || item.type || "道具";
        const cell = (key,content) => ({className:"send-"+key,content});
        const actions = rowNode("span",null,"gm-cell-actions");
        const input = item.id ? rowNode("input",null,"stack-quantity") : null;
        const name = !quick && item.id ? [icon,rowNode("small","ID "+item.id,"gm-compact-id")] : icon;
        tr.cells = [name,cell("id",item.id || "—"),
            ...(quick ? [] : [
                cell("category",item.id ? text : "角色资产"),
                cell("rarity",item.id ? lib.rarityLabel(item.rarity) : "—"),
                cell("level",item.level ?? item.minimumLevel ?? "—")
            ]),cell("quantity",input),cell("actions",actions)];
        if (!item.id) {
            icon.append(rowNode("span",null,"send-balance"));
            actions.append(button("改金币", () => {
                $('[data-tab="overview"]').click();
                $('.arad-metric[data-tone="gold"]')?.click();
            }, "secondary send-gold"));
            return tr;
        }
        if (focusItem?.id === item.id && focusItem.kind === item.kind)
            window.GmSetDraftQuantity?.(item.id,focusItem.count);
        const getCount = () => input.valueAsNumber;
        input.type = "number";
        input.min = "1";
        input.max = "1000000";
        input.required = true;
        input.dataset.noSlider = "";
        input.disabled = !!item.skin;
        input.value = item.skin ? 1 : window.GmDraftQuantity?.(item.id) ?? GmFavorites.count(item.id);
        input.setAttribute("aria-label",item.name+" 发放数量");
        input.onfocus = () => input.select();
        if (!quick) input.oninput = () => {
            if (input.validity.valid) window.GmSetDraftQuantity?.(item.id, getCount());
        };
        const open = () => {
            if (input.reportValidity()) lib.open(item, actions.querySelector("button"), getCount());
        };
        const sendTo = (trigger, kind) => {
            if (!input.reportValidity()) return;
            const choice = GmTarget.quickRecipients().find(target => target.kind === kind);
            return GmSendComposer.quickSend(item, trigger, getCount(), choice);
        };
        tr.oncontextmenu = event => {
            if (event.target === input) return;
            event.preventDefault();
            GmSendComposer.menu(event, item, getCount, open, quick ? quickDialog : null);
        };
        if (equip) {
            const buttons = lib.actions(item, getCount);
            const give = buttons.firstElementChild;
            if (quick) {
                give.addEventListener("click", event => {
                    if (!input.reportValidity()) event.stopImmediatePropagation();
                    else GmUI.closeModal(quickDialog);
                }, true);
                actions.append(give);
            } else {
                if (item.skin) {
                    give.title = "发放武器外观卡";
                    give.setAttribute("aria-label", "发外观卡…");
                } else {
                    give.title = "按默认属性发送，右键可设置属性";
                    give.onclick = () => scope === "current" ? sendTo(give, "selected") : open();
                }
                give.textContent = "发送";
                const set = buttons.querySelector(".set-row-action");
                if (set) set.textContent = "整套";
                actions.append(buttons);
            }
        } else {
            actions.append(button("发送", quick ? () => {
                if (!input.reportValidity()) return;
                GmUI.closeModal(quickDialog);
                sendStackable(item,getCount());
            } : open,"write"));
            if (!quick) actions.append(GmCatalogLayout.addToBatch(item,getCount));
            if (!quick && window.GmPackages?.isBox(item.type)) {
                const preview = button("内容", () => GmPackages.open(item), "secondary package-open");
                preview.title = "查看礼盒内容";
                preview.setAttribute("aria-label", preview.title);
                actions.append(preview);
            }
        }
        if (!quick && !window.GmCopy?.active) {
            const online = button("在线发送", () => sendTo(online, "online"), "send-online");
            actions.firstElementChild.after(online);
        }
        return tr;
    }
    function emptyRow(text) {
        const cell = rowNode("div",text,"send-empty");
        if (stacks.checked || equipment.checked || avatar.checked || toggle.classList.contains("has-filter"))
            cell.append(button("清除筛选", () => byId("stack-reset").click()));
        return cell;
    }
    async function load(offset = 0, options = applied || criteria()) {
        if (panel.hidden || byId("content").hidden) return;
        const limit = GmCatalogLayout.size("stack");
        const signature = JSON.stringify([options,offset,limit]);
        if (loading === signature) return;
        const ticket = ++sequence;
        loading = signature;
        applied = options;
        warn("");
        results.setAttribute("aria-busy","true");
        try {
            const response = await GmSendSearch.search({...options,offset,limit});
            if (sequence !== ticket) return;
            if (offset && offset >= response.total) return load(0, options);
            results.style.setProperty("--gm-row-offset",offset);
            GmUI.setRows(results,response.items.map((item,i)=>row(item,offset+i+1)),emptyRow("没有匹配的物品"));
            warn(response.warning);
            lastKey = response.items.length ? JSON.stringify(options) : null;
            focusItem = undefined;
            page(offset, limit, response.total, options.q);
            lock();
            syncScopeButtons();
        } catch (error) {
            if (sequence !== ticket) return;
            lastKey = null;
            warn("");
            GmUI.setRows(results,[],emptyRow(error.message));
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
        syncFilters();
    };
    byId("send-types").onchange = () => {
        if (stacks.checked && equipment.checked && avatar.checked)
            stacks.checked = equipment.checked = avatar.checked = false;
        const group = criteria().group;
        if (group && type.value && type.value.endsWith("avatar") !== (group === "avatar")) type.value = "";
        search();
    };
    filters.onchange = event => {
        if (event.target === type && type.value && equipment.checked !== avatar.checked) {
            avatar.checked = type.value.endsWith("avatar");
            equipment.checked = !avatar.checked;
        }
        search();
    };
    filters.oninput = () => max.setCustomValidity("");
    byId("send-all").onclick = byId("stack-reset").onclick = () => { clearFilters(); search(); };
    function activate() {
        syncRecipient();
        if (focusItem || lastKey !== JSON.stringify(criteria())) search();
    }
    route.addEventListener("click",activate);
    document.addEventListener("dnf100:character-selected", () => {
        if (selected && !panel.hidden && !applied) activate();
    });
    function openItem(id,kind,count) {
        scope = "current";
        setMode(preferBag);
        clearFilters();
        query.value = String(id);
        focusItem = {id,kind,count};
        route.click();
    }
    function current() {
        scope = "current";
        setMode(preferBag);
        route.click();
    }
    const quickDialog = GmUI.modal();
    quickDialog.id = "gm-quick-bag";
    quickDialog.setAttribute("aria-labelledby","quick-bag-title");
    quickDialog.innerHTML = `
        <header><strong id="quick-bag-title"></strong><button type="button">关闭</button></header>
        <form role="search"><input type="search" aria-label="快速入包搜索" placeholder="输入物品名称或 ID" autofocus required>
            <button type="submit">搜索</button></form>
        <p role="status"></p>
        <div><gm-grid class="gm-grid gm-list-table" data-seq-class="send-index" data-headings="物品名称|物品 ID|数量|操作"></gm-grid></div>`;
    document.body.append(quickDialog);
    const quickForm = quickDialog.querySelector("form"), quickInput = quickForm.querySelector("input");
    const quickList = quickDialog.querySelector("gm-grid"), quickNote = quickDialog.querySelector("p");
    let quickVersion = 0, quickOwner;
    const delayedSearch = GmUI.debounce(() => quickForm.requestSubmit(), 240);
    quickDialog.querySelector("button").onclick = () => GmUI.closeModal(quickDialog);
    quickInput.onkeydown = event => {
        if (event.key === "Escape" && !event.isComposing) {
            event.preventDefault();
            GmUI.closeModal(quickDialog);
        }
    };
    quickDialog.onclose = () => { delayedSearch.cancel(); ++quickVersion; };
    document.addEventListener("dnf100:character-selected", () => {
        if (quickDialog.open && identity(selected) !== quickOwner) GmUI.closeModal(quickDialog);
    });
    quickInput.oninput = () => {
        delayedSearch.cancel();
        ++quickVersion;
        GmUI.setRows(quickList,[],"");
        quickNote.textContent = "";
        if (quickInput.value.trim()) delayedSearch();
    };
    quickForm.onsubmit = async event => {
        event.preventDefault();
        delayedSearch.cancel();
        const q = quickInput.value.trim(), ticket = ++quickVersion;
        if (!q) return;
        quickNote.textContent = "搜索中…";
        try {
            const data = await GmSendSearch.search({q, limit:12});
            if (ticket !== quickVersion) return;
            GmUI.setRows(quickList,data.items.filter(item => item.id).map((item, i) => row(item, i+1, true)));
            quickNote.textContent = data.warning || (!GmUI.gridRows(quickList).length ? "没有可发放的物品" :
                data.total > 12 ? "仅显示前 12 条，请细化搜索或打开物品发送。" : "");
            lock();
        } catch (error) {
            if (ticket === quickVersion) quickNote.textContent = error.message;
        }
    };
    function quick() {
        if (!selected || busy || GmOperationActivity.pending()) return;
        if (window.GmCopy?.active) return message("当前副本不支持快速入包。","warning");
        scope = "current";
        setMode(true);
        quickOwner = identity(selected);
        byId("quick-bag-title").textContent = "快速入包　" + selected.name;
        quickInput.value = "";
        quickInput.oninput();
        GmUI.openModal(quickDialog);
    }
    recipient.onchange = () => {
        window.GmSendEquipment?.close();
        GmUI.closeMenu(byId("gm-favorite-menu"));
        scope = Object.hasOwn(scopeNames, recipient.value) ? recipient.value : "current";
        syncRecipient();
        syncScopeButtons();
    };
    function syncWriteState() {
        byId("send-custom").disabled = busy || !selected || !!GmOperationActivity.pending();
        const disabled = !canSend();
        for (const action of results.querySelectorAll("button.write,.send-equipment-action")) action.disabled = disabled;
        const online = GmTarget.quickRecipients().find(target => target.kind === "online");
        for (const action of results.querySelectorAll(".send-online")) {
            action.disabled = disabled || !online || online.disabled;
            action.title = online?.disabled ? online.name : "发送给在线角色「" + online?.name + "」";
        }
    }
    document.addEventListener("dnf100:state-changed", syncWriteState);
    recipient.addEventListener("focus", syncRecipient);
    document.addEventListener("dnf100:character-selected", syncRecipient);
    document.addEventListener("dnf100:characters-updated", syncRecipient);
    document.addEventListener("dnf100:characters-updated", syncWriteState);
    syncRecipient();
    window.GmSendScope = {
        get: () => scope,
        title: () => scopeTitle(),
        count: () => scopeCounts()[scope] || 0,
        report: (reply, name, count) => announceBroadcast(reply, name, count)
    };
    return {openItem,current,quick,autoBag,canSend,capacityError,refreshQuickGrant,setPreferBag:setMode,dispatch:sendStackable,
        syncLock() { syncRecipient(); syncWriteState(); },
        sendStackable(item,count) {
            scope = "current";
            setMode(preferBag);
            return sendStackable(item,count);
        }};
})();
