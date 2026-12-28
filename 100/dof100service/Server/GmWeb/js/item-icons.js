// 列表里的物品信息合并成一次请求；悬停才单独取属性、礼盒内容等完整信息。
const itemResourceCache = new Map(), pendingResources = new Map();
let resourceTimer = 0;
async function flushItemResources() {
    resourceTimer = 0;
    const waiting = [...pendingResources];
    pendingResources.clear();
    if (window.GmCopy?.active) {
        // 副本接口按模板返回完整信息，和悬停详情共用缓存。
        for (const [id, wait] of waiting) {
            fetch("/api/resources/" + encodeURIComponent(id)).then(reply => {
                if (!reply.ok) throw new Error("物品资源查询失败");
                return reply.json();
            }).then(wait.resolve, error => {
                itemResourceCache.delete(id);
                wait.reject(error);
            });
        }
        return;
    }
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
    if (!itemResourceCache.has(id)) {
        itemResourceCache.set(id, new Promise((resolve, reject) => pendingResources.set(id, {resolve, reject})));
        resourceTimer ||= setTimeout(flushItemResources, 0);
    }
    return itemResourceCache.get(id);
}
async function getItemDetail(id) {
    if (window.GmCopy?.active) return getItemDisplay(id);
    const reply = await fetch(`/api/resources/${encodeURIComponent(id)}?details=full`);
    if (!reply.ok) throw new Error("物品资源查询失败");
    return itemDisplay(id, await reply.json());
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
function createItemIcon(id, rarity, label) {
    const icon = document.createElement("span");
    icon.className = "gm-item-icon";
    icon.dataset.itemId = id;
    icon.tabIndex = 0;
    const placeholder = document.createElement("span");
    placeholder.textContent = id === 0 ? "金" : "物";
    icon.append(placeholder);
    if (id <= 0) return icon;
    if (label) bindItemRarity(id, rarity, icon, label);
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
const itemDetailCache=new Map,itemTooltip=document.createElement("div");itemTooltip.className="gm-item-tooltip",itemTooltip.hidden=!0,itemTooltip.setAttribute("role","tooltip"),itemTooltip.id="gm-item-tooltip",itemTooltip.setAttribute("popover","manual"),document.body.append(itemTooltip);
const itemHoverDelay = 1000;
let hoveredIcon = null, tooltipSequence = 0, hoverTimer, tooltipHideTimer;
function scheduleItemTooltip(icon) {
    if (!icon || icon === hoveredIcon) return;
    const id = icon.dataset.itemId || icon.src?.match(/\/api\/(?:equipment|items|stackables)\/(\d+)\/icon/)?.[1];
    if (!id || id === "0") return;
    hideItemTooltip();
    hoveredIcon = icon;
    const sequence = tooltipSequence;
    hoverTimer = setTimeout(async () => {
        if (!icon.isConnected || sequence !== tooltipSequence) return;
        try {
            if (!itemDetailCache.has(id)) itemDetailCache.set(id, getItemDetail(id));
            const item = await itemDetailCache.get(id);
            if (sequence !== tooltipSequence || !icon.isConnected || !icon.getClientRects().length) return;
            renderItemTooltip(item, id, icon);
            icon.setAttribute("aria-describedby", itemTooltip.id);
            itemTooltip.hidden = false;
            itemTooltip.showPopover();
            positionItemTooltip(icon);
        } catch {
            itemDetailCache.delete(id);
            if (sequence === tooltipSequence) hideItemTooltip();
        }
    }, icon.closest(".gm-overview .inventory-manager") ? 500 : itemHoverDelay);
}
const itemTypeLabels={weapon:"武器",coat:"上衣",pants:"下装",shoulder:"头肩",waist:"腰带",shoes:"鞋",amulet:"项链",wrist:"手镯",ring:"戒指",support:"辅助装备","magic stone":"魔法石",earring:"耳环","title name":"称号",waste:"消耗品",material:"材料"};
const equipmentStatLabels={"equipment physical attack":"物理攻击力","equipment magical attack":"魔法攻击力","separate attack":"独立攻击力","independent attack":"独立攻击力","equipment physical defense":"物理防御力","equipment magical defense":"魔法防御力","physical attack":"力量","magical attack":"智力","physical defense":"体力","magical defense":"精神","hp max":"HP 最大值","mp max":"MP 最大值","physical critical hit":"物理暴击","magical critical hit":"魔法暴击","attack speed":"攻击速度","cast speed":"施放速度","move speed":"移动速度","attack success":"命中","hit recovery":"硬直","fire resistance":"火属性抗性","water resistance":"冰属性抗性","dark resistance":"暗属性抗性","light resistance":"光属性抗性","fire attack":"火属性强化","water attack":"冰属性强化","dark attack":"暗属性强化","light attack":"光属性强化","all elemental attack":"所有属性强化","all elemental resistance":"所有属性抗性","inventory limit":"负重上限","hp regen speed":"HP 恢复","mp regen speed":"MP 恢复","anti evil":"抗魔值","equipment damage":"攻击强化","fame value":"冒险家名望"};function tooltipSection(e){const n=document.createElement("section");if(n.className="tooltip-section",e){const t=document.createElement("h4");t.textContent=e,n.append(t)}return itemTooltip.append(n),n}function tooltipRow(e,n,t){if(t==null||t==="")return;const c=document.createElement("div");c.className="tooltip-row";const o=document.createElement("span"),s=document.createElement("b");o.textContent=n,s.textContent=t,c.append(o,s),e.append(c)}function renderItemTooltip(e,n,t){itemTooltip.replaceChildren(),itemTooltip.scrollTop=0;const c=tooltipSection("");c.classList.add("tooltip-heading");const o=t.tagName==="IMG"?t.src:t.querySelector("img")?.src;if(o){const a=document.createElement("img");a.alt="",setItemRarity(a,e.rarity),window.GmLocalAssets?.item?.(a,Number(n))||(a.src=o),c.append(a)}const s=document.createElement("strong");s.textContent=e.name||`物品 ${n}`,s.className=`rarity-${e.rarity??0}`,c.append(s);const i=e.fields||{},r=a=>Array.isArray(a)?a.join(" / "):a;appendItemDescription(e,i,r);const u=itemTypeLabels,m=tooltipSection("");tooltipRow(m,"品质 / 类型",`${["普通","高级","稀有","神器","史诗","勇者","传说","神话","太初"][e.rarity]??"未知"} · ${u[e.type]||e.type||"物品"}`),tooltipRow(m,"等级要求",e.level),e.jobLabel?tooltipRow(m,"适用职业",e.jobLabel):e.jobs!==void 0&&tooltipRow(m,"适用职业",jobNames.filter((a,l)=>Number(e.jobs)&1<<l).join("、")||"未标注");const h=String(i["attach type"]?.[0]||"").replace(/[\[\]]/g,"");tooltipRow(m,"交易属性",{free:"可以交易",trade:"无法交易",account:"账号绑定","trade delete":"无法交易、无法删除",sealing:"封装",seal:"封装","sealing trade":"封装（解封后无法交易）"}[h]||h),tooltipRow(m,"武器类别",{lbow:"长弓",cbow:"弩弓",bow:"弓",katana:"太刀",ssword:"短剑",lsword:"巨剑",club:"钝器",beamsword:"光剑"}[i["item group name"]?.[0]]);const g=Object.entries(equipmentStatLabels).filter(([a])=>i[a]?.length);if(g.length){const a=tooltipSection(i["level linear ability"]?"成长装备参数（PVF原值）":"基础属性（PVF目录）");for(const[l,d]of g)tooltipRow(a,d,r(i[l]));if(i["level linear ability"]){const l=document.createElement("p");l.className="hint",l.textContent=`成长等级：${r(i["level linear ability"])}。多项数值为脚本成长参数，未按角色等级与装备品级换算。`,a.append(l)}}for(const[a,l]of[["required skill","前置技能（职业 / 技能ID / 等级）"],["skill levelup","技能加成（PVF）"],["skill level up","技能加成（PVF）"],["elemental property","攻击属性"],["attack speed type","攻击速度类型"],["part set index","套装索引"]])i[a]?.length&&tooltipRow(tooltipSection(""),l,r(i[a]));if(e.set?.length>1){const a=document.createElement("p");a.textContent=e.set.join("、");tooltipSection(`同套装备（${e.set.length}${e.set.length===12?"+":""} 件）`).append(a)}if(e.contents){const a=tooltipSection(`打开可得（${e.contents.total} 种${e.contents.choose?`，自选 ${e.contents.choose} 件`:""}）`);for(const l of e.contents.items)tooltipRow(a,`${l.name} × ${l.count}`,e.contents.choose?"可选":l.chance==null||l.chance>=1?"必得":(l.chance*100).toLocaleString("zh-CN",{maximumFractionDigits:3})+"%");if(e.contents.total>e.contents.items.length)tooltipRow(a,"…",`另有 ${e.contents.total-e.contents.items.length} 种`)}const p=tooltipSection("物品信息");if(tooltipRow(p,"耐久度",e.durability),tooltipRow(p,"重量（PVF原值）",r(i.weight)),tooltipRow(p,"商店价格",r(i.price)),tooltipRow(p,"出售价值",r(i.value)),tooltipRow(p,"修理价格",r(i["repair price"])),tooltipRow(p,"固定到期时间",r(i["expiration date"])),tooltipRow(p,"堆叠上限",e.stackLimit===4294967295?"不限":e.stackLimit?.toLocaleString("zh-CN")),tooltipRow(p,"使用冷却",i["cool time"]?Number(i["cool time"][0])/1e3+" 秒":null),tooltipRow(p,"使用期限",i["usable period"]?i["usable period"][0]+" 天":null),tooltipRow(p,"物品 ID",n),e.fields===null){const a=document.createElement("p");a.textContent="装备详情索引尚未更新。",p.append(a)}}function positionItemTooltip(e){if(!e?.isConnected)return;const n=(e.closest("button,[data-inventory-key]")||e).getBoundingClientRect(),t=itemTooltip.offsetWidth,c=document.documentElement.clientWidth;itemTooltip.style.maxHeight="";let o=n.right+12,s;if(o+t>c-12&&(o=n.left-t-12),o<12){const i=Math.max(0,innerHeight-n.bottom-24),r=Math.max(0,n.top-24),u=i>=r;itemTooltip.style.maxHeight=`${u?i:r}px`,s=u?n.bottom+12:n.top-itemTooltip.offsetHeight-12}else s=Math.max(12,Math.min(n.top,innerHeight-itemTooltip.offsetHeight-12));itemTooltip.style.left=`${Math.max(12,Math.min(o,c-t-12))}px`,itemTooltip.style.top=`${Math.max(12,s)}px`}
// 悬停先看简介和效果说明，参数排在后面。
function appendItemDescription(item, fields, text) {
    const shown = new Set();
    const add = (title, value) => {
        const clean = value?.replace(/%%/g, "%").replace(/\\n/g, "\n").trim();
        if (!clean || shown.has(clean)) return;
        shown.add(clean);
        const line = document.createElement("p");
        appendItemText(line, clean);
        tooltipSection(title).append(line);
    };
    add("简介", item.description);
    for (const [key, title] of [["basic explain", "基础说明"], ["explain", "说明"], ["level section explain", "装备效果"],
        ["detail explain", "详细说明"], ["flavor text", "物品背景"]]) add(title, text(fields[key]));
}
function hideItemTooltip() {
    clearTimeout(hoverTimer);
    clearTimeout(tooltipHideTimer);
    ++tooltipSequence;
    hoveredIcon?.removeAttribute("aria-describedby");
    hoveredIcon = null;
    if (itemTooltip.matches(":popover-open")) itemTooltip.hidePopover();
    itemTooltip.hidden = true;
}
function leaveItemTooltip() {
    // Cancel a pending request immediately. A short crossing grace is only
    // needed for a visible, scrollable tooltip that the user may want to read.
    if (itemTooltip.hidden || itemTooltip.scrollHeight <= itemTooltip.clientHeight) hideItemTooltip();
    else {
        clearTimeout(tooltipHideTimer);
        tooltipHideTimer = setTimeout(hideItemTooltip, 120);
    }
}
function appendItemText(e,n){const t=String(n).replace(/%%/g,"%").replace(/\\n/g,`
`);let c=0,o=!1;const s=i=>{if(i)if(o){const r=document.createElement("span");r.className="tip-text-up",r.textContent=i,e.append(r)}else e.append(document.createTextNode(i))};for(const i of t.matchAll(/<tst::([a-z][a-z0-9_]*)>/gi))s(t.slice(c,i.index)),o=i[1].toLowerCase()==="up_color",c=i.index+i[0].length;s(t.slice(c))}
document.addEventListener("pointerover", event => {
    if (event.pointerType === "touch") return;
    if (itemTooltip.contains(event.target)) return clearTimeout(tooltipHideTimer);
    const icon = event.target.closest("[data-item-id]") || event.target.closest("img");
    if (icon === hoveredIcon) clearTimeout(tooltipHideTimer);
    else scheduleItemTooltip(icon);
});
document.addEventListener("pointerout", event => {
    if (hoveredIcon?.contains(event.target) && !hoveredIcon.contains(event.relatedTarget) &&
        !itemTooltip.contains(event.relatedTarget)) leaveItemTooltip();
});
itemTooltip.addEventListener("pointerleave", hideItemTooltip);
document.addEventListener("focusin", event => {
    if (!event.target.matches(":focus-visible")) return;
    if (event.target.matches("[data-item-id]")) scheduleItemTooltip(event.target);
    else if (event.target.matches("[data-inventory-key]")) scheduleItemTooltip(event.target.querySelector("[data-item-id]"));
});
document.addEventListener("focusout", event => {
    if (hoveredIcon && !itemTooltip.contains(event.relatedTarget)) hideItemTooltip();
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
