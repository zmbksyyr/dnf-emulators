// 列表里的物品信息合并成一次请求；悬停才单独取属性、礼盒内容等完整信息。
const itemResourceCache = new Map(), pendingResources = new Map(), itemDetailCache = new Map();
// 只复用物品模板的展示数据。权限、角色状态和发送校验仍由各操作实时读取。
// 将进行中的请求也放进缓存，避免重复进出同一行时并发查询同一个模板。
function cachedItemDetail(id, read) {
    let entry = itemDetailCache.get(id);
    itemDetailCache.delete(id);
    if (!entry || entry.expires <= Date.now()) {
        entry = {expires:Date.now() + 600000, request:read()};
        entry.request.catch(() => { if (itemDetailCache.get(id) === entry) itemDetailCache.delete(id); });
    }
    itemDetailCache.set(id, entry);
    if (itemDetailCache.size > 128) itemDetailCache.delete(itemDetailCache.keys().next().value);
    return entry.request;
}
async function readItemResource(id, query) {
    const reply = await fetch("/api/resources/" + encodeURIComponent(id) + query);
    if (!reply.ok) throw new Error("物品资源查询失败");
    return reply.json();
}
let resourceTimer = 0;
async function flushItemResources() {
    resourceTimer = 0;
    const waiting = [...pendingResources];
    pendingResources.clear();
    for (let start = 0; start < waiting.length; start += 200) {
        const part = waiting.slice(start, start + 200);
        try {
            const reply = await fetch("/api/resources?ids=" + part.map(([id]) => id).join(",") + "&summary=1");
            if (!reply.ok) throw new Error("物品资源查询失败");
            const rows = await reply.json();
            for (const [id, wait] of part) wait.resolve(rows[id] ?? {kind:"unknown", detail:null});
        } catch (error) {
            for (const [id, wait] of part) {
                itemResourceCache.delete(id);
                wait.reject(error);
            }
        }
    }
}
function getItemResource(value) {
    const id = String(value);
    // 副本接口没有摘要，图标、列表和悬浮框共用同一份完整资源。
    if (window.GmCopy?.active) return cachedItemDetail("copy:" + id, () => readItemResource(id, ""));
    if (!itemResourceCache.has(id)) {
        itemResourceCache.set(id, new Promise((resolve, reject) => pendingResources.set(id, {resolve, reject})));
        resourceTimer ||= setTimeout(flushItemResources, 0);
    }
    return itemResourceCache.get(id);
}
function getItemDetail(id) {
    if (window.GmCopy?.active) return getItemDisplay(id);
    return cachedItemDetail(String(id), async () =>
        itemDisplay(id, await readItemResource(id, "?details=full")));
}
async function getItemDisplay(id) {
    if (Number(id) === 0) return {name:"金币",rarity:0};
    return itemDisplay(id, await getItemResource(id));
}
function itemDisplay(id, resource) {
    const detail = resource.detail;
    if (!detail) return {name:"物品 #" + id,rarity:0};
    if (!detail.item) return detail;
    const item = detail.item;
    const type = detail.equipment_type || item.type;
    const label = resource.kind === "stackable" && typeof stackTypeLabels !== "undefined"
        ? stackTypeLabels[type] : null;
    return {...item, type:label || type, fields:detail.fields ?? item.fields,
        description:detail.explain || detail.description || item.description || "",
        level:detail.minimum_level ?? item.level, jobLabel:detail.jobLabel,
        set:detail.set, contents:detail.contents};
}
function setItemRarity(node, rarity) {
    const prior = [...node.classList].find(name => /^rarity-\d+$/.test(name));
    if (prior) node.classList.remove(prior);
    if (rarity != null) node.classList.add("rarity-" + rarity);
    return node;
}
// 邮件、收藏、旧仓库等只带模板 ID 的条目共享已有的批量资源查询。
function bindItemRarity(id, rarity, ...nodes) {
    const paint = value => nodes.forEach(node => setItemRarity(node, value));
    if (rarity != null) paint(rarity);
    else if (id > 0) getItemDisplay(id).then(item => paint(item.rarity), () => {});
}
// 图标和名称共用一个悬停目标。行 ID 仍供发送、收藏等业务使用，不作为触发区域。
const itemIconForName = new WeakMap(), itemNameForIcon = new WeakMap();
function createItemIcon(id, rarity, label) {
    const icon = document.createElement("span");
    icon.className = "gm-item-icon";
    icon.dataset.itemId = id;
    icon.tabIndex = 0;
    const placeholder = document.createElement("span");
    placeholder.textContent = id === 0 ? "金" : "物";
    icon.append(placeholder);
    if (id <= 0) return icon;
    if (label) {
        label.dataset.itemLabel = "";
        itemIconForName.set(label, icon);
        itemNameForIcon.set(icon, label);
        bindItemRarity(id, rarity, icon, label);
    }
    else bindItemRarity(id, rarity, icon);
    const image = document.createElement("img");
    icon.setAttribute("aria-label", `物品 ${id} 详情`);
    image.alt = "";
    image.decoding = "async";
    image.loading = "lazy";
    image.onload = () => {
        icon.classList.add("loaded");
        image.style.visibility = "";
        if (icon.title === `物品 ${id} 暂无可用图标`) icon.removeAttribute("title");
    };
    image.onerror = () => {
        icon.classList.remove("loaded");
        if (window.GmLocalAssets) image.style.visibility = "hidden";
        else image.remove();
        icon.title = `物品 ${id} 暂无可用图标`;
    };
    icon.append(image);
    if (window.GmCopy?.active) {
        getItemResource(id).then(({kind}) => {
            image.src = `/api/${kind === "unknown" ? "items" : kind}/${id}/icon`;
        }, () => { icon.title = `物品 ${id} 资源读取失败`; });
    } else if (!window.GmLocalAssets?.item?.(image, id)) image.src = `/api/items/${id}/icon`;
    return icon;
}
const itemTooltip = document.createElement("div");
itemTooltip.className = "gm-item-tooltip";
itemTooltip.id = "gm-item-tooltip";
itemTooltip.hidden = true;
itemTooltip.setAttribute("role", "tooltip");
itemTooltip.setAttribute("popover", "manual");
document.body.append(itemTooltip);
// 给原生浮层的首次排版和绘制留约一帧，目标是停留约 400ms 后可见。
const itemHoverDelay = 380;
let hoveredIcon = null, tooltipSequence = 0, hoverReadTimer, hoverTimer, tooltipHideTimer, resumeHover;
const tooltipIconSelector = ".gm-item-icon[data-item-id],img[data-item-id]";
const tooltipNameSelector = [
    "[data-item-label]", ".item-card-name", ".inventory-name", "#inventory-detail > h3",
    ".eo-item-text strong", "#eo-detail-title", "#mail-item-name", ".fitting-item-name",
    ".pa-pick-text strong", ".ab-pick-text strong", ".gm-item-icon + .gm-row-name",
    ".gm-item-icon + span[class*='rarity-']", ".item-manager-preview .gm-item-icon + span > span"
].join(",");

function itemTooltipId(icon) {
    return icon.dataset.itemId;
}
function itemTooltipIcon(label) {
    const paired = itemIconForName.get(label);
    if (paired?.isConnected) return paired;
    // 旧版背包用 IntersectionObserver 替换占位图标，按当前节点取图标。
    const group = label.closest(".gm-inventory-item,.inventory-tile,.eo-item,.eo-identity,.mail-item-card," +
        "#inventory-detail,.item-manager-preview > div,button") || label.parentElement;
    const icon = group?.querySelector(tooltipIconSelector);
    if (icon) itemNameForIcon.set(icon, label);
    return icon;
}
function focusedItemIcon(target) {
    if (!target?.matches) return null;
    if (target.matches(tooltipIconSelector)) return target;
    if (target.matches(tooltipNameSelector)) return itemTooltipIcon(target);
    // 背包格、装扮、装备选项的图标不可单独聚焦，由物品按钮代理键盘焦点。
    if (target.matches("button") && !target.closest("[data-item-row]"))
        return target.querySelector(tooltipIconSelector);
    return null;
}
function scheduleItemTooltip(icon) {
    if (!icon) return;
    if (icon === hoveredIcon) {
        if (tooltipHideTimer) {
            clearTimeout(tooltipHideTimer);
            tooltipHideTimer = null;
            if (itemTooltip.hidden) resumeHover?.();
        }
        return;
    }
    const id = itemTooltipId(icon);
    if (!(Number(id) > 0)) return;
    hideItemTooltip();
    hoveredIcon = icon;
    const sequence = tooltipSequence;
    const current = () => sequence === tooltipSequence && icon.isConnected &&
        itemTooltipId(icon) === id && icon.getClientRects().length;
    // 过滤快速划过。停留 250ms 后预读，尽量让 400ms 的首帧直接带上完整属性。
    const started = performance.now();
    let request, ready;
    function read() {
        if (current()) request ??= getItemDetail(id).then(item => ready = item, () => null);
    }
    async function show() {
        if (!current()) return;
        read();
        const image = icon.matches("img") ? icon : icon.querySelector("img");
        const label = itemNameForIcon.get(icon) || icon.closest(".inventory-tile,.eo-item,.eo-identity," +
            ".mail-item-card,.pa-pick,.ab-pick,#inventory-detail,button")?.querySelector(tooltipNameSelector);
        const updateHeading = renderTooltipHeading(ready || {
            name:label?.textContent,
            rarity:icon.className.match(/\brarity-(\d+)\b/)?.[1]
        }, id, image);
        let loading;
        if (ready) renderItemTooltip(ready);
        else {
            loading = tooltipSection("");
            loading.classList.add("hint");
            loading.textContent = "正在读取属性…";
        }
        icon.setAttribute("aria-describedby", itemTooltip.id);
        itemTooltip.hidden = false;
        itemTooltip.showPopover();
        itemTooltip.scrollTop = 0;
        positionItemTooltip(icon);
        if (!loading) return;
        const item = await request;
        if (!current()) {
            if (sequence === tooltipSequence) hideItemTooltip();
            return;
        }
        if (!item) {
            loading.textContent = "暂时无法读取物品详情";
            return;
        }
        loading.remove();
        updateHeading(item);
        renderItemTooltip(item);
        positionItemTooltip(icon);
    }
    resumeHover = () => {
        const elapsed = performance.now() - started;
        if (!request) hoverReadTimer = setTimeout(read, Math.max(0, 250-elapsed));
        hoverTimer = setTimeout(show, Math.max(0, itemHoverDelay-elapsed));
    };
    resumeHover();
}
const itemTypeLabels={"title name":"称号",weapon:"武器",coat:"上衣",pants:"下装",shoulder:"头肩",waist:"腰带",shoes:"鞋",amulet:"项链",wrist:"手镯",ring:"戒指",support:"辅助装备","magic stone":"魔法石",earring:"耳环","title name":"称号",waste:"消耗品",material:"材料"};
// 基础属性与附加属性分别成段。共用同一份字段名，商店查看器也引用这张表。
const baseStatLabels = {
    "equipment physical attack":"物理攻击力", "equipment magical attack":"魔法攻击力",
    "separate attack":"独立攻击力", "independent attack":"独立攻击力",
    "equipment physical defense":"物理防御力", "equipment magical defense":"魔法防御力",
    "physical attack":"力量", "magical attack":"智力", "physical defense":"体力", "magical defense":"精神",
    "anti evil":"抗魔值", "fame value":"冒险家名望"
};
const bonusStatLabels = {
    "hp max":"HP 最大值", "hp regen speed":"HP 恢复", "mp max":"MP 最大值", "mp regen speed":"MP 恢复",
    "attack speed":"攻击速度", "move speed":"移动速度", "cast speed":"施放速度",
    "fire attack":"火属性强化", "water attack":"冰属性强化", "dark attack":"暗属性强化", "light attack":"光属性强化",
    "all elemental attack":"所有属性强化", "fire resistance":"火属性抗性", "water resistance":"冰属性抗性",
    "dark resistance":"暗属性抗性", "light resistance":"光属性抗性", "all elemental resistance":"所有属性抗性",
    "stuck resistance":"回避率", "physical critical hit":"物理暴击率", "magical critical hit":"魔法暴击率",
    "stuck":"命中率", "hit recovery":"硬直", "jump power":"跳跃力", "inventory limit":"负重上限", "equipment damage":"攻击强化"
};
const equipmentStatLabels = {...baseStatLabels, ...bonusStatLabels};
const tooltipValue = data => Array.isArray(data) ? data.join(" / ") : data;
function tooltipSection(title, cls = "") {
    const section = GmUI.el("section", "tooltip-section " + cls);
    if (title) section.append(GmUI.el("h4", "", title));
    itemTooltip.append(section);
    return section;
}
function tooltipRow(section, label, value) {
    if (value == null || value === "") return;
    const row = GmUI.el("div", "tooltip-row");
    row.append(GmUI.el("span","",label), GmUI.el("b","",value));
    section.append(row);
}
function renderTooltipHeading(summary, id, image) {
    itemTooltip.replaceChildren();
    const header = tooltipSection("", "tooltip-heading");
    const art = GmUI.el("img");
    if (image?.src) {
        art.alt = "";
        art.src = image.src;
        header.append(art);
    }
    const caption = GmUI.el("div"), name = GmUI.el("strong");
    caption.append(name, GmUI.el("span","tooltip-meta","ID " + id));
    header.append(caption);
    function update(item) {
        name.textContent = !item.name || /^name_\d+$/.test(item.name) ? "物品 #" + id : item.name;
        setItemRarity(name, item.rarity);
        setItemRarity(art, item.rarity);
    }
    update(summary);
    return update;
}
function tooltipProfile(item, fields) {
    const info = tooltipSection("", "tooltip-profile");
    const rarity = window.GmSendEquipment?.rarities?.[item.rarity] || (item.rarity === 8 ? "太初" : "");
    const type = itemTypeLabels[item.type] || window.GmSendEquipment?.typeLabel(item.type) || item.type;
    const trade = String(fields["attach type"]?.[0] || "").replace(/[\[\]]/g, "");
    const binding = {free:"可以交易",trade:"无法交易",account:"账号绑定","trade delete":"无法交易、无法删除",
        sealing:"封装",seal:"封装","sealing trade":"封装（解封后无法交易）"}[trade] || trade;
    const grams = Number(tooltipValue(fields.weight));
    const weight = fields.weight?.length ? (Number.isFinite(grams) ? (grams/1000).toFixed(3)+"kg" : tooltipValue(fields.weight)) : "";
    const add = (left, right, cls, grade) => {
        if (!left && !right) return;
        const row = GmUI.el("div","tooltip-row");
        const text = GmUI.el("span",cls,right);
        if (grade != null) setItemRarity(text,grade);
        row.append(GmUI.el("span","",left),text);
        info.append(row);
    };
    add(item.level > 1 ? "等级限制 " + item.level : "", rarity, "", item.rarity);
    add(weight, binding, "tooltip-trade");
    const subtype = {lbow:"长弓",cbow:"弩弓",bow:"弓",katana:"太刀",ssword:"短剑",lsword:"巨剑",
        club:"钝器",beamsword:"光剑"}[fields["item group name"]?.[0]];
    const jobs = item.jobLabel || (item.jobs == null ? "" : Number(item.jobs) === 65535 ? "所有职业" :
        jobNames.filter((_, index) => Number(item.jobs) & (1 << index)).join("、"));
    add(item.durability ? "耐久度 " + item.durability : "",subtype || type,"tooltip-type");
    if (jobs && !["所有职业","全职业"].includes(jobs)) add("",jobs,"tooltip-type");
    if (!info.childElementCount) info.remove();
}
function tooltipStat(key, label, raw, bonus, growth) {
    const text = tooltipValue(raw);
    let value = Number(text);
    // 等级成长、区间、脚本参数保留原值，不把它们当成装备结算值。
    if (growth || !Number.isFinite(value)) return label + " " + text;
    if (key === "hp regen speed" || key === "mp regen speed")
        return "每分钟恢复" + (value * .6).toFixed(2) + key.slice(0,2).toUpperCase();
    const speed = ["attack speed","cast speed","move speed","stuck resistance"].includes(key);
    const percent = speed || key === "stuck" || key.endsWith("critical hit");
    if (speed) value /= 10;
    if (key === "stuck") value = -value;
    return label + " " + (bonus && value > 0 ? "+" : "") + value + (percent ? "%" : "");
}
function tooltipStats(fields, labels, bonus) {
    let section;
    for (const [key,title] of Object.entries(labels)) {
        if (!fields[key]?.length) continue;
        section ??= tooltipSection("", bonus ? "tooltip-bonus" : "tooltip-base");
        section.append(GmUI.el("div","tooltip-stat",tooltipStat(key,title,fields[key],bonus,fields["level linear ability"])));
    }
}
function renderItemTooltip(item) {
    const fields = item.fields || {};
    tooltipProfile(item, fields);
    tooltipStats(fields,baseStatLabels,false);
    tooltipStats(fields,bonusStatLabels,true);
    if (fields["level linear ability"]) {
        tooltipSection("", "hint").append("成长等级 " + tooltipValue(fields["level linear ability"]) + "，以上为未换算的 PVF 原值。");
    }
    const info = tooltipSection("");
    for (const [key, title] of [["required skill","前置技能（职业 / 技能 ID / 等级）"],["skill levelup","技能加成"],
        ["skill level up","技能加成"],["elemental property","攻击属性"],["attack speed type","攻击速度类型"],
        ["part set index","套装索引"]]) {
        if (fields[key]?.length) tooltipRow(info, title, tooltipValue(fields[key]));
    }
    if (!info.childElementCount) info.remove();
    appendItemDescription(item, fields);
    if (item.set?.length > 1) {
        const list = GmUI.el("p","",item.set.join("、"));
        tooltipSection("同套装备（" + item.set.length + (item.set.length === 12 ? "+" : "") + " 件）").append(list);
    }
    if (item.contents) {
        const {total, choose, items} = item.contents;
        const section = tooltipSection("打开可得（" + total + " 种" + (choose ? "，自选 " + choose + " 件" : "") + "）");
        for (const entry of items) {
            const chance = choose ? "可选" : entry.chance == null || entry.chance >= 1 ? "必得" :
                (entry.chance * 100).toLocaleString("zh-CN",{maximumFractionDigits:3}) + "%";
            tooltipRow(section, entry.name + " × " + entry.count, chance);
        }
        if (total > items.length) tooltipRow(section, "…", "另有 " + (total - items.length) + " 种");
    }
    const extra = tooltipSection("", "tooltip-extra");
    tooltipRow(extra, "商店价格", tooltipValue(fields.price));
    tooltipRow(extra, "出售价值", tooltipValue(fields.value));
    tooltipRow(extra, "修理价格", tooltipValue(fields["repair price"]));
    tooltipRow(extra, "固定到期时间", tooltipValue(fields["expiration date"]));
    tooltipRow(extra, "堆叠上限", item.stackLimit === 4294967295 ? "不限" : item.stackLimit?.toLocaleString("zh-CN"));
    if (fields["cool time"]) tooltipRow(extra, "使用冷却", Number(fields["cool time"][0]) / 1000 + " 秒");
    if (fields["usable period"]) tooltipRow(extra, "使用期限", fields["usable period"][0] + " 天");
    if (item.fields === null) extra.append(GmUI.el("p", "hint", "装备详情索引尚未更新。"));
    if (!extra.childElementCount) extra.remove();
}
function positionItemTooltip(icon) {
    const anchor = icon.closest("button,[data-inventory-key]") || icon;
    const box = anchor.getBoundingClientRect();
    const width = itemTooltip.offsetWidth, right = document.documentElement.clientWidth - 12;
    itemTooltip.style.maxHeight = "";
    const label = itemNameForIcon.get(icon);
    let left = Math.max(box.right, label?.getBoundingClientRect().right || 0) + 12, top = box.top;
    if (left + width > right) left = box.left - width - 12;
    if (left < 12) {
        const below = innerHeight - box.bottom - 24, above = box.top - 24;
        itemTooltip.style.maxHeight = Math.max(above, below) + "px";
        top = below >= above ? box.bottom + 12 : box.top - itemTooltip.offsetHeight - 12;
        left = box.left;
    }
    itemTooltip.style.left = Math.max(12, Math.min(left, right - width)) + "px";
    itemTooltip.style.top = Math.max(12, Math.min(top, innerHeight - itemTooltip.offsetHeight - 12)) + "px";
}
// 保留 PVF 段落和空行，合并摘要与完整说明中重复的段落。
function appendItemDescription(item, fields) {
    const shown = new Set();
    let description;
    for (const [name,raw] of [["description",item.description], ...["basic explain","explain","level section explain",
        "detail explain","explain detail","flavor text"].map(key=>[key,tooltipValue(fields[key])])]) {
        const text = String(raw || "").replace(/\r/g,"").replace(/\\n/g,"\n").replace(/%%/g,"%").trim();
        if (!text || shown.has(text)) continue;
        shown.add(text);
        const line = GmUI.el("p");
        appendItemText(line, text);
        if (name === "flavor text") tooltipSection("", "tooltip-flavor").append(line);
        else {
            description ??= tooltipSection("", "tooltip-description");
            description.append(line);
        }
    }
}
function hideItemTooltip() {
    clearTimeout(hoverReadTimer);
    clearTimeout(hoverTimer);
    clearTimeout(tooltipHideTimer);
    tooltipHideTimer = resumeHover = null;
    ++tooltipSequence;
    hoveredIcon?.removeAttribute("aria-describedby");
    hoveredIcon = null;
    if (itemTooltip.matches(":popover-open")) itemTooltip.hidePopover();
    itemTooltip.hidden = true;
}
function leaveItemTooltip() {
    if (!hoveredIcon || tooltipHideTimer) return;
    // 穿过图标与名称间的间距时保留起点。停在空白处则不预读、不弹出。
    clearTimeout(hoverReadTimer);
    clearTimeout(hoverTimer);
    tooltipHideTimer = setTimeout(hideItemTooltip, itemTooltip.hidden ? 90 : 120);
}
function appendItemText(e,n){const t=String(n).replace(/%%/g,"%").replace(/\\n/g,`
`);let c=0,o=!1;const s=i=>{if(i)if(o){const r=document.createElement("span");r.className="tip-text-up",r.textContent=i,e.append(r)}else e.append(document.createTextNode(i))};for(const i of t.matchAll(/<tst::([a-z][a-z0-9_]*)>/gi))s(t.slice(c,i.index)),o=i[1].toLowerCase()==="up_color",c=i.index+i[0].length;s(t.slice(c))}
let pointerIcon, nameRects;
function trackItemName(event) {
    if (!nameRects || event.pointerType === "touch") return;
    // 块级名称常铺满整列。仅文字的实际行框可进入详情，排除右侧空白。
    if (nameRects.some(rect => event.clientX >= rect.left && event.clientX < rect.right &&
        event.clientY >= rect.top && event.clientY < rect.bottom)) scheduleItemTooltip(pointerIcon);
    else if (pointerIcon === hoveredIcon) leaveItemTooltip();
}
document.addEventListener("pointerover", event => {
    if (event.pointerType === "touch") return;
    if (itemTooltip.contains(event.target)) {
        clearTimeout(tooltipHideTimer);
        tooltipHideTimer = null;
        return;
    }
    pointerIcon = event.target.closest(tooltipIconSelector);
    if (pointerIcon) return scheduleItemTooltip(pointerIcon);
    const label = event.target.closest(tooltipNameSelector);
    if (!label || !(pointerIcon = itemTooltipIcon(label))) return;
    const range = document.createRange();
    range.selectNodeContents(label);
    nameRects = [...range.getClientRects()];
    event.target.addEventListener("pointermove", trackItemName);
    trackItemName(event);
});
document.addEventListener("pointerout", event => {
    if (event.pointerType === "touch") return;
    if (nameRects) event.target.removeEventListener("pointermove", trackItemName);
    if (pointerIcon === hoveredIcon && !itemTooltip.contains(event.relatedTarget)) leaveItemTooltip();
    pointerIcon = nameRects = null;
});
itemTooltip.addEventListener("pointerleave", leaveItemTooltip);
document.addEventListener("focusin", event => {
    if (!event.target.matches(":focus-visible")) return;
    scheduleItemTooltip(focusedItemIcon(event.target));
});
document.addEventListener("focusout", event => {
    if (hoveredIcon && focusedItemIcon(event.target) === hoveredIcon &&
        focusedItemIcon(event.relatedTarget) !== hoveredIcon && !itemTooltip.contains(event.relatedTarget)) hideItemTooltip();
});
document.addEventListener("scroll", event => {
    if (hoveredIcon && !itemTooltip.contains(event.target)) hideItemTooltip();
}, true);
document.addEventListener("keydown", event => {
    if (event.key !== "Escape" || !hoveredIcon) return;
    if (!itemTooltip.hidden) { event.preventDefault(); event.stopImmediatePropagation(); }
    hideItemTooltip();
}, true);
document.addEventListener("dnf100:character-selected", hideItemTooltip);
document.addEventListener("visibilitychange", () => { if (document.hidden) hideItemTooltip(); });
document.addEventListener("close", hideItemTooltip, true);
window.addEventListener("resize", hideItemTooltip);
window.addEventListener("blur", hideItemTooltip);
