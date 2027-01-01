(() => {
"use strict";
let item = null, trigger = null, failure = "", detail = null, ticketField, ticketPicker, abilityField, abilityPicker;
let levelField, levelPicker;
const requests = new Map();
const rarities = ["普通","高级","稀有","神器","史诗","勇者","传说","神话"];
const readTemplate = path => window.GmSendSearch?.read(path) ?? api(path);
const isStack = () => item?.kind === "stackable";
const method = () => detail?.grant || "mail";
const directSlots = {grant:"时装栏",avatar:"时装栏",creature:"宠物栏",talisman:"护石栏","skin-card":"背包"};
const copyMode = () => !!window.GmCopy?.active;
const bagEquipment = () => method() === "mail" && window.GmSend?.autoBag();
const isDirect = () => bagEquipment() || Object.hasOwn(directSlots, method()) && !(copyMode() && item?.skin);
const slotName = () => bagEquipment() ? "背包" : directSlots[method()];
const inventoryGrant = () => !copyMode() && isDirect() && method() !== "talisman";
// 物品管理接口在附带装备属性时只接受单件；优先入包因此每次 1 件，正常邮件仍最多 9 件。
const maxCount = () => bagEquipment() ? 1 : isDirect() ? detail.maximumCount : Math.min(9,detail?.maximumCount ?? 9);
const isPet = type => type === "creature" || type?.startsWith("artifact ");
const hasSet = row => row?.setId > 0 && !isAvatar(row.type) && !isPet(row.type);
// 右键快捷操作只传本次的单人目标，不切换工作区选角或工具栏范围。
let quickRecipient = null;
const recipientRole = () => quickRecipient ? GmTarget.resolveQuick(quickRecipient) : selected;
const multiScope = () => !quickRecipient && (window.GmSendScope?.get?.() || "current") !== "current";

function skinTicket() {
    if (!ticketField) {
        ticketField = document.createElement("label");
        ticketField.className = "mail-field";
        ticketField.textContent = "外观卡模板";
        ticketPicker = document.createElement("select");
        ticketPicker.id = "skin-card-ticket";
        ticketPicker.onchange = () => window.updateEquipmentControls();
        ticketField.append(ticketPicker);
        $("#mail-form .mail-dialog-body").append(ticketField);
    }
    ticketField.hidden = false;
}
async function loadDetail(row, resolved) {
    const token = ++detailVersion;
    detail = {loading:true, ...(isAvatar(row.type) ? {grant:"avatar",maximumCount:255} : {})};
    if (ticketField) ticketField.hidden = !row.skin;
    if (abilityField) abilityField.hidden = true;
    if (levelField) levelField.hidden = true;
    if (row.skin) skinTicket();
    try {
        const template = resolved ?? readTemplate(row.skin ? "skin-cards" : "items/" + row.id);
        const pending = typeof template?.then === "function";
        if (pending) window.updateEquipmentControls();
        const response = pending ? await template : template;
        if (token !== detailVersion) return;
        if (row.skin) {
            const cards = response;
            const previous = ticketPicker.value;
            ticketPicker.replaceChildren();
            for (const card of cards) {
                const note = card.attachType === "[account]" ? "账号绑定" :
                    card.attachType === "[trade]" ? "无法交易" : "外观卡";
                const option = document.createElement("option");
                option.value = String(card.itemId);
                option.textContent = note + " · " + (card.name || "武器外观卡") + " #" + card.itemId;
                option.selected = option.value === previous;
                ticketPicker.append(option);
            }
            detail = {grant:"skin-card", grantable:cards.length > 0, maximumCount:1, refusal:"没有可用的外观卡模板。"};
        } else {
            if (response.kind && row.kind && response.kind !== row.kind) throw Error("物品类型已变更，请刷新目录。");
            detail = response;
            if (Array.isArray(detail.enchantLevels) && detail.enchantLevels.length) {
                if (!levelField) {
                    levelField = document.createElement("label");
                    levelField.className = "mail-field";
                    levelField.textContent = "宝珠等级";
                    levelPicker = document.createElement("select");
                    levelPicker.id = "equipment-enchant-level";
                    levelField.append(levelPicker);
                    $("#mail-form .mail-dialog-body").append(levelField);
                }
                const levels = detail.enchantLevels.slice().sort((a,b) => a - b), top = levels[levels.length - 1];
                levelPicker.replaceChildren(...levels.map(level => {
                    const option = document.createElement("option");
                    option.value = String(level);
                    option.textContent = "等级 " + level + (level === top ? "（最高）" : "");
                    return option;
                }));
                // 默认最高等级，仍可改选其它合法等级。
                levelPicker.value = String(top);
                levelField.hidden = levels.length < 2;
            }
            if (detail.grant === "avatar" && detail.abilities?.length > 1) {
                if (!abilityField) {
                    abilityField = document.createElement("label");
                    abilityField.className = "mail-field";
                    abilityField.textContent = "时装属性";
                    abilityPicker = document.createElement("select");
                    abilityPicker.id = "equipment-avatar-ability";
                    abilityField.append(abilityPicker);
                    $("#mail-form .mail-dialog-body").append(abilityField);
                }
                abilityPicker.replaceChildren(...detail.abilities.map(id => {
                    const option = document.createElement("option");
                    option.value = String(id);
                    option.textContent = "属性编号 " + id;
                    return option;
                }));
                abilityField.hidden = false;
            }
        }
    } catch (error) {
        if (token !== detailVersion) return;
        detail = {error:error.message};
    }
    const upgrade = $("#equipment-upgrade"), forge = $("#equipment-forging");
    upgrade.max = String(detail.reinforceMaximum ?? 31);
    forge.max = String(detail.forgeMaximum ?? 8);
    upgrade.title = detail.reinforceRefusal || "";
    forge.title = detail.forgeRefusal || "";
    window.updateEquipmentControls();
}
let detailVersion = 0;
let setInfo = null, setLoading = 0, setLoadPromise = null;
const setSent = new Map();
// 与本服 EquipmentType 返回的目录分类一致。装扮和普通装备共用查询与详情校验。
const groups = {
    武器与称号: {weapon:"武器","title name":"称号"},
    防具: {coat:"上衣",pants:"下装",shoulder:"肩部",waist:"腰带",shoes:"鞋子"},
    首饰与特殊装备: {amulet:"项链",wrist:"手镯",ring:"戒指",support:"辅助装备","magic stone":"魔法石",earring:"耳环",talisman:"护石"},
    时装: {"hat avatar":"帽子","hair avatar":"头部","face avatar":"脸部","breast avatar":"胸部",
        "coat avatar":"上衣","pants avatar":"下装","waist avatar":"腰带","shoes avatar":"鞋",
        "skin avatar":"皮肤","weapon avatar":"武器装扮","aurora avatar":"光环装扮",avatar:"其他时装"},
    宠物与宠物装备: {creature:"宠物 / 宠物蛋","artifact red":"红色宠物装备","artifact blue":"蓝色宠物装备","artifact green":"绿色宠物装备"},
    外观卡: {"skin-card":"武器外观卡"},
    其他: {equipment:"其他装备"}
};
const labels = Object.assign({}, ...Object.values(groups));
const isAvatar = type => Object.hasOwn(groups.时装, type);
const typeLabel = type => isAvatar(type) ? "时装·" + labels[type] : labels[type] || type;
function showIcon(img,id) {
    if (img.dataset.itemId === String(id) && img.naturalWidth) return;
    img.classList.remove("loaded");
    img.onload = () => img.classList.add("loaded");
    img.onerror = () => img.classList.remove("loaded");
    img.dataset.itemId = id;
    const fromRow = trigger?.closest?.("tr")?.querySelector(".gm-item-icon img");
    if (fromRow?.naturalWidth) img.src = fromRow.currentSrc;
    else if (!window.GmLocalAssets?.item?.(img,id)) img.src = "/api/" + (copyMode() ? (isStack() ? "stackables" : "equipment") : "items") + "/" + id + "/icon";
}
function equipmentRefusal() {
    const role = recipientRole();
    if (!role) return quickRecipient ? "收件角色已变化，请重新打开快捷菜单。" : "请先选择收件角色。";
    if (!item) return "请先选择装备。";
    if (!detail || detail.loading) return "正在向服务端核对这件物品…";
    if (detail.error || detail.grantable !== true) return detail.error || detail.refusal || "这件物品不能发放。";
    const route = method();
    if (item.skin) return ticketPicker.value ? "" : "请选择外观卡模板。";
    if (multiScope()) return route === "mail" ? "" : "多目标发送仅支持邮件，该物品只能直接发放给当前角色。";
    if (copyMode() && isDirect()) return GmTarget.issue(role);
    if (inventoryGrant() && window.GmCapabilities?.implemented("give." + route) === true) return "";
    return route === "mail" || route === "talisman" ? "" : "不支持该发放方式。";
}
function mailEquipment() {
    return {
        upgradeLevel: Number($("#equipment-upgrade").value),
        amplifyType: Number($("#equipment-amplify").value),
        forgingLevel: Number($("#equipment-forging").value)
    };
}
function updateUpgradeControls() {
    const amplify = $("#equipment-amplify"), limit = detail?.reinforceMaximum ?? 31;
    const refusal = window.GmCapabilities?.implemented("give.amplify") === false ? window.GmCapabilities.note("give.amplify") || "当前服务端不支持增幅。" : detail?.amplifyRefusal;
    // 发送时临时锁定表单，保留所选属性和请求参数，便于原样重试。
    amplify.disabled = busy || !detail || detail.loading || !!detail.error || !!refusal;
    amplify.title = refusal || "";
    if (refusal) amplify.value = "0";
    const active = Number(amplify.value) > 0;
    $("#equipment-upgrade-label").textContent = detail?.remodel ? "改造阶段" : active ? "增幅等级" : "强化等级";
    $("#equipment-upgrade-hint").textContent = detail?.remodel
        ? "0～" + limit + "，改造装备不支持增幅与锻造。"
        : refusal || ("0～" + limit + (active ? "，按所选异次元属性增幅。" : "，选择异次元属性后变为增幅。"));
    $("#equipment-upgrade").disabled = busy || !!detail?.reinforceRefusal;
    $("#equipment-forging").disabled = busy || item?.type !== "weapon" || !!detail?.forgeRefusal;
    if (levelPicker) levelPicker.disabled = busy || !levelField || levelField.hidden;
    $("#equipment-count").disabled = busy;
}
function updateStackControls(multi) {
    const special = ["talisman","creature"].includes(method());
    const bag = window.GmSend.autoBag();
    const limit = bag && !special ? 1000000 : detail?.maximumCount || 1000000;
    const amount = $("#equipment-count");
    amount.disabled = busy;
    amount.max = limit;
    const refusal = detail?.error || (detail?.grantable === false ? detail.refusal || "此物品不能发放。" :
        multi && special ? "此物品仅支持单人发放。" :
        !selected ? "请选择收件角色。" :
        !(special ? onlineAdminReady : onlineMailReady || bag && onlineAdminReady) ? "服务尚未就绪。" : "");
    $("#mail-form .mail-dialog-heading .hint").textContent = special ? "放入" + slotName() : multi ? "群发邮件" : bag ? "优先入包" : "邮件发放";
    if (item) $("#mail-state").textContent = failure || refusal;
    $("#mail-form .mail-field small").textContent = item ? "每次最多 " + limit.toLocaleString("zh-CN") + " 个。" : "";
    $("#equipment-send").textContent = "确认发送";
    $("#equipment-send").disabled = !item || busy || !!GmOperationActivity.pending() || !!refusal || !!detail?.loading || !amount.validity.valid;
}
window.updateEquipmentControls = () => {
    if (!item && !window.GmSendComposer?.active()) {
        $("#equipment-send").disabled = true;
        return;
    }
    const multi = multiScope();
    $("#send-code").disabled = busy || $("#send-code-field").hidden;
    // 弹窗与发送页共用同一个“优先入包”勾选；仅可邮寄的装备显示此选项。
    const prefer = $("#equipment-prefer-bag"), preferField = $("#equipment-prefer-field");
    if (prefer && preferField) {
        prefer.checked = !!window.GmSend?.autoBag();
        prefer.disabled = busy;
        preferField.hidden = copyMode() || method() !== "mail" || !!item?.skin || multi;
    }
    if (!item || isStack()) return updateStackControls(multi);
    $("#equipment-count").max = String(maxCount());
    const direct = isDirect(), card = item?.skin;
    const limits = [[$("#equipment-upgrade"),detail?.reinforceMaximum],[$("#equipment-forging"),detail?.forgeMaximum],
        [$("#equipment-count"),maxCount()]];
    const excess = limits.find(([field,max]) => max != null && Number(field.value) > max);
    const refusal = equipmentRefusal() || (!direct && !onlineMailReady ? "本地服务暂不能发放物品。" :
        direct && !onlineAdminReady ? "本地服务暂不能直接写入角色栏位。" :
        direct && GmTarget.issue(recipientRole()) ? GmTarget.issue(recipientRole()) :
        excess ? "超过游戏内上限，最多 " + excess[1] + "。" : "");
    updateUpgradeControls();
    updateSetControls();
    if (direct && !bagEquipment()) $("#equipment-upgrades").hidden = true;
    if (abilityPicker) abilityPicker.disabled = busy;
    if (card) {
        ticketPicker.disabled = busy || detail?.loading || !detail?.grantable;
        $("#equipment-count").disabled = true;
    }
    $("#equipment-send").disabled = busy || !!window.GmOperationActivity?.pending() || !!refusal;
    const state = $("#mail-state");
    const lifetime = detail?.lifetimeSeconds ? "有效期 " + detail.lifetimeSeconds / 86400 + " 天" : "";
    state.textContent = detail?.loading ? "" : failure || refusal || (direct ? lifetime :
        multi ? "将向「" + window.GmSendScope.title() + "」的 " + window.GmSendScope.count() + " 个角色各发送一份，通过游戏邮件发放。" :
        "邮件发放不限角色等级和职业，穿戴时仍需满足装备要求。");
    $("#mail-form .mail-dialog-heading .hint").textContent = direct ? (bagEquipment() ? "" : "直接放入" + slotName()) : multi ? "群发邮件" : "邮件发放";
    $("#equipment-send").textContent = bagEquipment() ? "确认发送" : direct ? "确认放入" + slotName() : "确认发放";
    $("#mail-form .mail-field small").textContent = direct ? "每次最多 " + maxCount() + " 个。" :
        card ? "每次发放 1 张外观卡。" : "每次最多 " + maxCount() + " 件，每件单独一封邮件。";
};
function setKey(target, info, equipment) {
    return [target.id, info.id, JSON.stringify(equipment)].join(":");
}
function updateSetControls() {
    if (!setInfo || !selected) return;
    const progress = setSent.get(setKey(selected, setInfo, mailEquipment()));
    const left = setInfo.items.filter(item => !progress?.has(item.id)).length;
    const job = selected.classId;
    $("#equipment-set-meta").textContent = (Number.isInteger(job) ? "当前职业「" + (jobNames[job] || job) + "」" : "")
        + "剩余 " + left + " 件，采用下方等级和属性";
    const button = $("#equipment-set-send");
    button.textContent = left < setInfo.count ? "继续邮寄整套（剩余 " + left + " 件）" : "邮件发放整套（" + left + " 件）";
    button.disabled = multiScope() || !onlineMailReady || busy || !!window.GmOperationActivity?.pending() || !!equipmentRefusal() || !left;
}
async function loadSet(row) {
    const card = $("#equipment-set-card");
    if (!card) return;
    const token = ++setLoading;
    setInfo = null;
    card.hidden = true;
    if (!hasSet(row)) return;
    try {
        const job = Number.isInteger(selected?.classId) ? selected.classId : -1;
        const info = await readTemplate("sets/" + row.setId + (job >= 0 ? "?job=" + job : ""));
        if (token !== setLoading || !item || item.id !== row.id) return;
        setInfo = info;
        $("#equipment-set-items").textContent = info.items.map(i => i.name).join("、");
        $("#equipment-set-title").textContent = "检测到套装 · 共 " + info.count + " 件";
        $("#equipment-set-badge").textContent = "套装 #" + info.id;
        updateSetControls();
        card.hidden = false;
    } catch (error) {
        if (token !== setLoading) return;
        setInfo = null;
        card.hidden = true;
        message(error.message || "套装读取失败", "warning", "未检测到可发放套装");
    }
}
async function sendSet() {
    if (busy || !onlineMailReady) return;
    if (multiScope()) { message("整套发放仅支持当前角色。", "warning"); return; }
    const owner = selected, token = setLoading;
    if (setLoadPromise) await setLoadPromise;
    if (owner !== selected || token !== setLoading || busy || !onlineMailReady) return;
    if (!item || !setInfo || !selected || method() !== "mail" || $("#equipment-set-send").disabled) return;
    if (!$("#equipment-upgrade").reportValidity() || !$("#equipment-forging").reportValidity()) return;
    const info = setInfo, target = selected, options = mailEquipment();
    const progressKey = setKey(target, info, options);
    let progress = setSent.get(progressKey);
    if (!progress) setSent.set(progressKey, progress = new Map());
    const remaining = info.items.filter(item => !progress.has(item.id));
    if (!remaining.length) return;
    const attribute = options.amplifyType ? $("#equipment-amplify").selectedOptions[0].textContent + "增幅" : "强化";
    const settings = attribute + " +" + options.upgradeLevel + (options.forgingLevel ? "，武器锻造 +" + options.forgingLevel : "");
    if (!await GmUI.confirm("给「" + target.name + "」发放套装 #" + info.id + "，按" + settings + "逐件邮寄 "
        + remaining.length + " 件？\n如需调整等级或增幅属性，请取消后在发放窗口选择。")) return;
    if (busy || !onlineMailReady || multiScope() || token !== setLoading || info !== setInfo ||
        method() !== "mail" || $("#equipment-set-send").disabled || setKey(selected, info, mailEquipment()) !== progressKey) return;
    busy = true;
    lock();
    failure = "";
    // 续发时也要保留之前每件的回执；已排队不代表已投递。
    const receipt = () => {
        const queued = [...progress.values()].filter(Boolean).length;
        return "已送达 " + (progress.size - queued) + " 件，已排队 " + queued + " 件。";
    };
    try {
        for (const item of remaining) {
            const equipment = {...options, forgingLevel: item.type === "weapon" ? options.forgingLevel : 0};
            const key = "set:" + progressKey + ":" + item.id;
            if (!requests.has(key)) requests.set(key, crypto.randomUUID());
            try {
                const reply = await api("characters/" + target.id + "/equipment-mail", {requestId: requests.get(key), itemId: item.id, count: 1, equipment});
                progress.set(item.id, reply.queued === true || reply.status === "Queued");
            } catch (error) {
                if (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408) requests.delete(key);
                throw new Error(item.name + "（#" + item.id + "）：" + error.message);
            }
            requests.delete(key);
        }
        const waiting = [...progress.values()].some(Boolean);
        message("「" + target.name + "」套装 #" + info.id + "，" + settings + "。" + receipt()
            + (waiting ? "投递请求已保存，请勿重复发送。" : ""),
            waiting ? "warning" : "success", waiting ? "等待投递" : "整套已发放");
        closeEquipment(true);
        await refresh();
    } catch (error) {
        failure = "整套发放中断。" + receipt() + "剩余 " + (info.items.length - progress.size) + " 件待确认。保持相同设置重试。"
            + error.message;
        $("#mail-state").textContent = failure;
        message(failure, "error", "整套发放中断");
    } finally {
        busy = false;
        lock();
    }
}
// 弹窗挂在内容区，切换物品筛选不重建装备编辑表单。
$("#content").append($("#mail-overlay"));
function showEquipment() {
    const overlay = $("#mail-overlay");
    overlay.classList.remove("hidden");
    GmUI.openModal(overlay);
}
function clearItem() {
    ++setLoading;
    ++detailVersion;
    setInfo = setLoadPromise = item = detail = null;
    $("#equipment-set-card").hidden = true;
    if (abilityField) abilityField.hidden = true;
    if (ticketField) ticketField.hidden = true;
}
function closeEquipment(force = false) {
    if (busy && force !== true) return;
    clearItem();
    quickRecipient = null;
    window.GmSendComposer?.reset();
    GmUI.closeModal($("#mail-overlay"));
    $("#mail-overlay").classList.add("hidden");
    trigger?.focus();
    trigger = null;
}
// 两个打开入口共用表单。换编号只更新物品相关字段，收件人、数量和焦点保持不变。
function changeItem(row, direct = false, resolved = null) {
    clearItem();
    failure = "";
    item = row;
    if (levelField) levelField.hidden = true;
    $("#mail-state").textContent = "";
    $("#mail-dialog-title").textContent = !row ? "发送物品" : isStack() ? "发放道具" : row.skin ? "发放武器外观卡" : "发放装备";
    $("#mail-item-name").textContent = row?.name || "";
    $("#mail-item-name").className = row?.rarity != null ? "rarity-" + row.rarity : "";
    const image = $("#mail-item-icon-image");
    window.setItemRarity?.(image, row?.rarity);
    $("#equipment-upgrade").value = 0;
    $("#equipment-amplify").value = 0;
    $("#equipment-forging").value = 0;
    $("#equipment-upgrades").hidden = !row || isStack() || !!row.skin || isPet(row.type) || row.type === "title name" || isAvatar(row.type)
        || row.server && !labels[row.type];
    if (!row) {
        image.removeAttribute("src");
        image.classList.remove("loaded");
        delete image.dataset.itemId;
        $("#mail-item-meta").textContent = "";
        window.updateEquipmentControls();
        return;
    }
    const category = isStack() ? stackTypeLabels[row.type] || row.type || "道具" : typeLabel(row.type);
    $("#mail-item-meta").textContent = [direct || row.skin ? "ID " + row.id : "", category, row.level != null ? "Lv." + row.level : "",
        row.durability && row.durability !== "—" ? "耐久 " + row.durability : ""].filter(Boolean).join(" · ");
    showIcon(image, row.id);
    setLoadPromise = Promise.all([loadDetail(row, resolved), loadSet(row.skin || isStack() || direct ? null : row)]);
}
function openEquipment(row, button, count = 1, {direct=false, recipient=null} = {}) {
    if (busy || window.GmOperationActivity?.pending()) return;
    quickRecipient = recipient;
    trigger = button;
    window.GmSendComposer?.begin(row, direct);
    const target = $("#mail-target"), role = recipientRole();
    target.textContent = multiScope() ? window.GmSendScope.title() + "（" + window.GmSendScope.count() + " 个角色）"
        : role?.name || "请选择角色";
    if (!multiScope() && role && window.GmTargets) target.prepend(GmTargets.portrait(role));
    $("#equipment-count").value = row?.skin ? 1 : count;
    const owner = selected, scope = window.GmSendScope?.get(), bag = window.GmSend?.autoBag();
    if (!direct) showEquipment();
    changeItem(row, direct);
    if (!direct) {
        if (!row) $("#send-code").focus();
        else if (!row.skin) $("#equipment-count").focus();
        return;
    }
    // 快捷操作也通过同一个表单提交。属性有多种选择时交回用户选择。
    const token = detailVersion;
    return setLoadPromise.then(() => {
        if (token !== detailVersion) return;
        if (!recipientRole() || owner !== selected || scope !== window.GmSendScope?.get() || bag !== window.GmSend?.autoBag() ||
            busy || window.GmOperationActivity.pending() || (!button.closest("#gm-quick-bag") && $('[data-panel="stackables"]').hidden)) {
            closeEquipment(true);
            message("收件角色或发送状态已变化，本次未发送。", "warning");
            return;
        }
        if (detail.grantable && count > maxCount()) {
            $("#equipment-count").value = maxCount();
            window.updateEquipmentControls();
        }
        if ($("#equipment-send").disabled || detail.abilities?.length > 1 || row.skin) {
            showEquipment();
            $("#equipment-count").focus();
        } else {
            $("#mail-form").requestSubmit();
            if (!busy) closeEquipment();
        }
    });
}
function actions(item, getCount) {
    const container = document.createDocumentFragment();
    function add(text, className, onclick) {
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = text;
        button.className = className;
        button.onclick = () => onclick(button);
        container.append(button);
        return button;
    }
    if (item.skin) {
        add("发外观卡…", "mini", button => openEquipment(item, button));
        return container;
    }
    const give = add("发送…", "mini send-equipment-action", button => openEquipment(item, button, getCount?.()));
    give.title = "设置强化、增幅、锻造及发送方式";
    if (hasSet(item)) {
        const set = add("整套邮件", "mini set-row-action", button => {
            openEquipment(item, button);
            return sendSet();
        });
        set.title = "检测到套装，打开并发放当前职业的整套";
    }
    return container;
}
window.GmSendEquipment = {
    actions, open: openEquipment, close:closeEquipment, changeItem: info => changeItem(info, false, info), typeLabel, groups,
    get jobs() { return jobNames; },
    rarities,
    rarityLabel: value => value == null ? "—" : rarities[value] || String(value)
};
["#equipment-upgrade", "#equipment-forging", "#equipment-amplify"].forEach(id =>
    $(id).addEventListener("input", () => window.updateEquipmentControls()));
$("#equipment-count").addEventListener("input", event => {
    failure = "";
    if (item && event.target.validity.valid) window.GmSetDraftQuantity?.(item.id, event.target.valueAsNumber);
    window.updateEquipmentControls();
});
$("#mail-close").onclick = $("#mail-cancel").onclick = closeEquipment;
$("#equipment-set-send").onclick = () => sendSet();
$("#equipment-prefer-bag").addEventListener("change", event => {
    window.GmSend?.setPreferBag?.(event.target.checked);
    window.updateEquipmentControls();
});
$("#mail-overlay").addEventListener("cancel",event => {
    event.preventDefault();
    closeEquipment();
});
document.addEventListener("dnf100:character-selected", () => {
    if (!busy) closeEquipment();
    window.updateEquipmentControls();
});
$("#mail-form").onsubmit = async event => {
    event.preventDefault();
    if (!item || busy || $("#equipment-send").disabled || window.GmOperationActivity?.pending()) return;
    const count = Number($("#equipment-count").value);
    if (isStack()) {
        const token = detailVersion;
        const prior = $("#message").textContent;
        failure = "";
        const enchantLevel = levelField && !levelField.hidden && levelPicker ? Number(levelPicker.value) : null;
        const sent = await window.GmSend.dispatch(item, count, null, enchantLevel);
        if (token !== detailVersion) return;
        if (sent) closeEquipment(true);
        else if ($("#message").textContent !== prior)
            $("#mail-state").textContent = failure = $("#message").textContent;
        return;
    }
    const recipient = recipientRole(), choice = quickRecipient;
    const refusal = equipmentRefusal();
    if (refusal) {
        $("#mail-state").textContent = refusal;
        return;
    }
    if (!Number.isInteger(count) || count < 1 || count > maxCount()) return;
    const direct = isDirect(), card = item.skin, bagAtSubmit = bagEquipment();
    if (direct ? !onlineAdminReady || GmTarget.issue(recipient) : !onlineMailReady) return;
    if (multiScope()) {
        if (direct) {
            const why = "多目标发送仅支持邮件，该物品只能直接发放给当前角色。";
            $("#mail-state").textContent = failure = why;
            message(why, "warning", "不能群发");
            return;
        }
        const targets = window.GmSendScope.count();
        if (!targets) {
            const why = "当前没有可发送的角色。";
            $("#mail-state").textContent = failure = why;
            message(why, "warning", "没有目标");
            return;
        }
        const label = item.name + (card ? "外观卡" : "");
        const broadcast = {itemId:item.id, count, scope:window.GmSendScope.get(), equipment:mailEquipment()};
        if (!await GmUI.confirm("确认向「" + window.GmSendScope.title() + "」共 " + targets + " 个角色各发送「" + label + "」× " + count + "？")) return;
        if (busy || !onlineMailReady || item?.id !== broadcast.itemId || window.GmSendScope.get() !== broadcast.scope ||
            targets !== window.GmSendScope.count()) return;
        const broadcastKey = JSON.stringify(["broadcast", broadcast]);
        failure = "";
        busy = true;
        lock();
        try {
            if (!requests.has(broadcastKey)) requests.set(broadcastKey, {requestId:crypto.randomUUID(), ...broadcast});
            const reply = await api("mail-broadcast", requests.get(broadcastKey), 120000);
            if (!reply.failed) requests.delete(broadcastKey);
            closeEquipment(true);
            window.GmSendScope.report(reply, label, count);
        } catch (error) {
            // 只有整批确认成功才释放请求号，避免重试时重复发奖。
            failure = error.message;
            $("#mail-state").textContent = failure;
            message(failure, error.notImplemented ? "warning" : "error", "邮件未发送");
            if (["gm_revision_changed","gm_account_online"].includes(error.reason)) await refresh();
        } finally {
            busy = false;
            lock();
        }
        return;
    }
    const sameRecipient = () => choice ? !!GmTarget.resolveQuick(choice) :
        !multiScope() && selected?.id === recipient.id;
    const name = item.name + (card ? "外观卡" : "");
    const slot = slotName();
    // 未决的入包或邮件请求按收件人、物品和数量识别；强化参数、勾选或重开弹窗变化时仍续发原请求。
    function pendingEquipmentRequest() {
        for (const key of requests.keys()) {
            let parts;
            try { parts = JSON.parse(key); } catch { continue; }
            if (parts[1] !== recipient.id) continue;
            const body = parts[2];
            if (parts[0] === "equipment-mail" && body?.itemId === item.id && body?.count === count)
                return {route:parts[0], payload:body};
            if (parts[0] === "manage-items" && body?.action === "add" && body?.equipment &&
                body?.itemId === item.id && body?.count === count)
                return {route:parts[0], payload:body};
        }
        return null;
    }
    const pending = pendingEquipmentRequest();
    const pendingPayload = pending?.payload;
    if (pendingPayload?.equipment) {
        $("#equipment-upgrade").value = String(pendingPayload.equipment.upgradeLevel);
        $("#equipment-amplify").value = String(pendingPayload.equipment.amplifyType);
        $("#equipment-forging").value = String(pendingPayload.equipment.forgingLevel);
    }
    const mailOptions = pendingPayload?.equipment ?? mailEquipment();
    const mailPayload = pendingPayload ?? {itemId:item.id, count, equipment:mailOptions};
    const route = pending ? pending.route : inventoryGrant() ? "manage-items" : direct || card ? method() : "equipment-mail";
    const payload = pending ? pendingPayload : route === "manage-items" ? {action:"add", itemId:card ? Number(ticketPicker.value) : item.id, count, destination:0} :
        card ? {ticket:Number(ticketPicker.value),weapon:item.id} :
        route === "grant" ? {itemIds:Array(count).fill(item.id), value:1, revision:recipient.revision} :
        direct ? {itemIds:[item.id], value:count, revision:recipient.revision} : mailPayload;
    if (card && route === "manage-items") payload.skinWeapon = item.id;
    if (bagEquipment()) payload.equipment = mailOptions;
    if (method() === "avatar" && detail.abilities?.length > 1) payload.avatarAbility = Number(abilityPicker.value);
    const base = "characters/" + recipient.id + "/";
    // 同一路由、收件人和参数共用请求号；失败后改走邮件时保留表单里的装备参数。
    async function post(nextRoute, nextPayload) {
        const requestKey = JSON.stringify([nextRoute, recipient.id, nextPayload]);
        if (!requests.has(requestKey)) {
            const grant = nextRoute === "manage-items" ? await GmTarget.inventoryGrant(base, nextPayload, recipient) : nextPayload;
            if (!sameRecipient()) throw Error("收件角色已变化，本次未发送。");
            // 超时后重试同一请求，要连同首次读取的存档版本一起重用。
            requests.set(requestKey, {...grant, requestId:crypto.randomUUID()});
        }
        try {
            const reply = await api(base + nextRoute, requests.get(requestKey));
            requests.delete(requestKey);
            return reply;
        } catch (error) {
            if (error.notImplemented || error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408) requests.delete(requestKey);
            throw error;
        }
    }
    failure = "";
    busy = true;
    lock();
    try {
        const response = await post(route, payload);
        closeEquipment(true);
        if (route !== "equipment-mail") {
            // 物品管理接口的通用回执没有说明去向；保留重放、回读或游戏内刷新提示。
            const note = (response.message || "").replace(`已添加 ${count} 件物品。`, "").trim();
            const receipt = `${name} ×${count} 已自动放入「${recipient.name}」的${slot}，无需到邮箱领取。`;
            message(receipt + note, response.readBack === false || note.includes("未确认") ? "warning" : "success",
                response.replay ? "已自动入包，未重复发放" : "已自动入包");
            if (choice) await GmSend.refreshQuickGrant(route);
            else await refresh();
        } else await afterMailDelivery(recipient,name,count,response);
    } catch (error) {
        // 原生存档确认背包放不下：自动改走装备邮件，保留等级、增幅与锻造参数。
        if (route === "manage-items" && direct && bagAtSubmit && !card && onlineMailReady && sameRecipient() &&
            error.confirmed && error.httpStatus === 409 && window.GmSend.capacityError(error)) {
            try {
                const response = await post("equipment-mail", mailPayload);
                closeEquipment(true);
                await afterMailDelivery(recipient, name, count, response, "背包无法容纳，已自动改发邮件。");
                return;
            } catch (mailError) {
                failure = mailError.message;
                $("#mail-state").textContent = failure;
                message(failure, mailError.notImplemented ? "warning" : "error", "邮件未发送");
                if (["gm_revision_changed","gm_account_online"].includes(mailError.reason)) await refresh();
                return;
            }
        }
        failure = error.message;
        $("#mail-state").textContent = failure;
        message(failure, error.notImplemented ? "warning" : "error", direct ? "没有放入" : "邮件未发送");
        if (["gm_revision_changed","gm_account_online"].includes(error.reason)) await refresh();
    } finally {
        busy = false;
        lock();
    }
};
})();
