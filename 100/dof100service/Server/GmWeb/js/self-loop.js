"use strict";
// 自循环商店：左边照着游戏里的商店窗口画，中间编辑点中的那一格，右边兑换流水和冻结账号。
(() => {
    const {el, button, list, search, select, time, onOpen} = window.GmPages;
    const panel = document.querySelector('[data-panel="self-loop"]');
    const ITEM = 0, GOLD = 1, GEAR = 3, grades = ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"], gradeOrder = [0, 1, 2, 5, 3, 6, 4, 7], limits = ["不限购", "每天", "每周", "每月", "每个账号总共"];
    const states = ["待核对", "成功", "没换成", "已处理"];
    let offers = [], current = null, dirty = false;

    const left = el("section", "gm-shop-side"), shop = el("div", "gm-shop"), title = el("div", "gm-shop-title"), tabs = el("div", "gm-shop-tabs"), cells = el("div", "gm-shop-cells");
    const power = el("label", "gm-check"), enabled = el("input");
    enabled.type = "checkbox";
    enabled.disabled = true;
    power.append(enabled, "对玩家开放");
    let recycling = false;
    const tab = (text, value) => {
        const node = button(text, () => { if (recycling === value || !leave()) return; recycling = value; dirty = false; open(first()); }, "gm-shop-tab");
        node.dataset.recycle = value;
        return node;
    };
    tabs.append(tab("商店", false), tab("回收", true), power);
    const tip = el("p", "hint gm-shop-tip");
    shop.append(title, tabs, cells);
    const staff = el("details", "gm-loop-staff"), staffHead = el("summary"), staffRows = el("div"), staffAdd = el("form", "gm-loop-line"), staffName = el("input");
    staffName.placeholder = "登录账号";
    staffName.setAttribute("aria-label", "可以上架的登录账号");
    const staffSave = el("button", "", "添加");
    staffSave.type = "submit";
    staffAdd.append(staffName, staffSave);
    staff.append(staffHead, el("p", "hint", "这些账号在游戏里打开商店，会多出一行“管理”，点几下就能上架和下架。"), staffRows, staffAdd);
    staffAdd.onsubmit = async event => {
        event.preventDefault();
        if (!staffName.value.trim()) return;
        try { message((await api("self-loop/managers", {account:staffName.value.trim()})).message); staffName.value = ""; await load(current?.id); }
        catch (error) { message(error.message, "error"); }
    };
    function drawStaff(managers) {
        staffHead.textContent = `游戏内管理员（${managers.length}）`;
        staffRows.replaceChildren(...managers.map(row => {
            const node = el("div", "gm-loop-manager");
            node.append(el("span", "", `${row.account}（UID ${row.uid}）`), button("移除", async () => {
                try { message((await api(`self-loop/managers/${row.uid}/delete`, {})).message); await load(current?.id); }
                catch (error) { message(error.message, "error"); }
            }));
            return node;
        }));
    }
    left.append(shop, tip, staff);
    const form = el("form", "gm-gift-form"), right = el("section", "gm-column");
    panel.append(left, form, right);
    form.addEventListener("input", () => { dirty = true; });

    const blank = cost => ({id:0, version:0, onSale:true, sort:Math.max(-1, ...offers.map(row => row.sort)) + 1, cost:cost ?? {kind:ITEM, count:1}, reward:{kind:2, count:1}, limit:0, limitCount:1});
    const grade = id => ({kind:GEAR, id, name:grades[id] + "装备", rarity:id, count:1});
    const byGrade = offer => offer.cost.kind === GEAR && offer.cost.id < 8;
    const shown = () => offers.filter(row => (row.cost.kind === GEAR) === recycling);
    // 回收页固定列出八种品质，没设置的也占一格，点开就能设。
    const grid = () => recycling ? [...gradeOrder.map(id => shown().find(row => row.cost.id === id) ?? blank(grade(id))), ...shown().filter(row => !byGrade(row))] : shown();
    const first = () => grid()[0] ?? blank();
    const same = (a, b) => a && b && (a.id || b.id ? a.id === b.id : a.cost.kind === b.cost.kind && a.cost.id === b.cost.id);
    const leave = () => !dirty || confirm("当前商品有未保存的修改，要放弃吗？");
    const amount = line => line.kind === GEAR ? `${line.name}${line.count > 1 ? " ×" + line.count : ""}` : `${line.name ?? "未选择"} ×${line.count.toLocaleString("zh-CN")}`;
    // 金币和点券借用游戏里商店用的同两个图标。
    function icon(line) {
        const id = line.kind === GOLD ? 867 : line.kind === 2 ? 133 : line.id;
        if (line.kind !== GEAR || !(id < 8)) return id ? createItemIcon(id, 0) : el("span", "gm-item-icon");
        return el("span", "gm-shop-grade rarity-" + id, grades[id][0]);
    }

    function field(label, node) {
        const box = el("label", "gm-field");
        box.append(el("span", "", label), node);
        return box;
    }
    function number(value, label, min, max) {
        const node = el("input");
        Object.assign(node, {type:"number", value, min, max, required:true});
        node.setAttribute("aria-label", label);
        node.dataset.noSlider = "";
        return node;
    }

    // 一边一个物品格：上面选类型，中间是图标和名字，下面填数量。
    function lineEditor(heading, hint, value, kinds) {
        const box = el("section", "gm-shop-slot"), head = el("div", "gm-shop-kinds"), chosen = el("div", "gm-shop-chosen"), found = el("div", "gm-shop-found");
        const count = number(value.count, heading + "数量", 1, 2147483647), amountField = field("每次数量", count);
        let kind = value.kind, sequence = 0;
        let item = (kind === ITEM || kind === GEAR) && value.id !== undefined ? {id:value.id, name:value.name, rarity:value.rarity} : null;
        const fixed = kind === GEAR && item && item.id < 8;
        const query = search(kind === GEAR ? "搜索装备名或 ID" : "搜索物品名或 ID", async () => {
            const text = query.value.trim(), now = ++sequence;
            if (!text) { found.replaceChildren(); return; }
            let reply;
            try { reply = await api("server-items?" + new URLSearchParams({q:text, limit:24})); }
            catch (error) { message(error.message, "error"); return; }
            if (now !== sequence) return;
            found.replaceChildren(...reply.map(row => {
                const pick = button("", () => {
                    item = {id:row.id, name:row.name, rarity:row.rarity};
                    query.value = "";
                    found.replaceChildren();
                    dirty = true;
                    draw();
                }, "gm-gift-option");
                pick.append(createItemIcon(row.id, 0), el("span", "gm-row-name rarity-" + (row.rarity ?? 0), row.name));
                pick.title = `${row.name} #${row.id}`;
                return pick;
            }));
            if (!reply.length) found.append(el("p", "gm-paged-empty", "没有找到物品"));
        });
        query.onkeydown = event => { if (event.key === "Enter") event.preventDefault(); if (event.key === "Escape") found.replaceChildren(); };
        for (const [id, text] of kinds) {
            const node = button(text, () => { kind = id; dirty = true; draw(); });
            node.dataset.kind = id;
            head.append(node);
        }
        function draw() {
            for (const node of head.children) node.setAttribute("aria-pressed", Number(node.dataset.kind) === kind);
            const wanted = kind === ITEM || kind === GEAR;
            query.hidden = found.hidden = !wanted || fixed;
            amountField.hidden = kind === GEAR;
            const line = {kind, id:item?.id, name:!wanted ? kind === GOLD ? "金币" : "点券" : item?.name ?? "在下面搜索并选择", rarity:item?.rarity};
            const name = el("span", "gm-shop-name rarity-" + (wanted ? line.rarity ?? 0 : 0), line.name);
            chosen.replaceChildren(icon(line), name);
        }
        draw();
        box.append(el("strong", "", heading), head, chosen, amountField, query, found, el("p", "hint", hint));
        return {box, read:() => ({kind, id:kind === ITEM || kind === GEAR ? item?.id ?? -1 : 0, count:kind === GEAR ? 1 : count.valueAsNumber || 0})};
    }

    function cell(offer) {
        const node = button("", () => !same(offer, current) && leave() && open(offer), "gm-shop-cell"), main = recycling ? offer.cost : offer.reward, other = recycling ? offer.reward : offer.cost;
        node.classList.toggle("active", !!same(offer, current));
        node.classList.toggle("off", !offer.id || !offer.onSale);
        const price = el("span", "gm-shop-price");
        if (!offer.id) price.append("未设置");
        else price.append(...(recycling ? ["换 "] : []), other.count.toLocaleString("zh-CN"), icon(other));
        node.append(icon(main), el("span", "gm-shop-name rarity-" + (main.kind === ITEM || main.kind === GEAR ? main.rarity ?? 0 : 0), main.count > 1 ? amount(main) : main.name), price);
        if (offer.id && !offer.onSale) node.append(el("span", "gm-shop-badge", "已下架"));
        else if (offer.limit) node.append(el("span", "gm-shop-badge", `${limits[offer.limit]} ${offer.limitCount} 次`));
        node.title = offer.id ? `${amount(offer.cost)} → ${amount(offer.reward)}` : `点击设置${main.name}能换什么`;
        if (offer.id && !byGrade(offer)) {
            node.draggable = true;
            node.ondragstart = event => { event.dataTransfer.setData("text/plain", offer.id); event.dataTransfer.effectAllowed = "move"; };
            node.ondragover = event => event.preventDefault();
            node.ondrop = async event => {
                event.preventDefault();
                const from = offers.findIndex(row => row.id === Number(event.dataTransfer.getData("text/plain")));
                if (from < 0 || offers[from] === offer) return;
                const ids = offers.map(row => row.id), to = offers.indexOf(offer);
                ids.splice(to, 0, ...ids.splice(from, 1));
                try { message((await api("self-loop/order", {ids})).message); await load(current?.id); }
                catch (error) { message(error.message, "error"); }
            };
        }
        return node;
    }
    function draw() {
        title.textContent = recycling ? "装备回收" : "自循环商店";
        for (const node of tabs.querySelectorAll(".gm-shop-tab")) node.setAttribute("aria-pressed", node.dataset.recycle === String(recycling));
        tip.textContent = recycling ? "玩家在游戏里点左上角“回收”看到这些。指定装备优先于品质；上锁、强化、附魔和限时的装备不会被收。" : "和游戏里看到的一样。点格子修改，拖动格子换位置。";
        const add = button("", () => leave() && open(blank(recycling ? {kind:GEAR, count:1} : undefined)), "gm-shop-cell gm-shop-add");
        add.append(el("span", "", recycling ? "＋ 指定装备" : "＋ 上架商品"));
        add.classList.toggle("active", !!current && !current.id && !(recycling && byGrade(current)));
        const nodes = [...grid().map(cell), add];
        while (nodes.length < 12 || nodes.length % 2) nodes.push(el("span", "gm-shop-cell gm-shop-empty"));
        cells.replaceChildren(...nodes);
    }

    function open(offer) {
        current = offer;
        dirty = false;
        draw();
        const money = [[ITEM, "物品"], [GOLD, "金币"], [2, "点券"]];
        const cost = recycling ? lineEditor("玩家交", offer.cost.id < 8 ? "背包里这个品质的装备都能收，每件换一次。" : "只收这一种装备，每件换一次。", offer.cost, [])
            : lineEditor("玩家交", "只能是金币、点券，或者能叠加的材料、消耗品。收装备请用“回收”。", offer.cost, money);
        const reward = lineEditor("玩家得到", recycling ? "每回收一件给这么多，物品直接进背包。" : "物品直接进背包，放不下时不会扣东西。", offer.reward, money);
        const lines = el("div", "gm-shop-trade");
        lines.append(cost.box, el("span", "gm-shop-arrow", "→"), reward.box);
        const limit = select("限购方式", limits.map((text, value) => [value, recycling && !value ? "不限" : text])), times = number(offer.limitCount || 1, "限购次数", 1, 2147483647);
        limit.value = offer.limit;
        const sale = el("input"), saleBox = el("label", "gm-check");
        sale.type = "checkbox";
        sale.checked = offer.onSale;
        saleBox.append(sale, recycling ? "启用" : "上架");
        const timesField = field(recycling ? "限收件数" : "限购次数", times);
        limit.onchange = () => { timesField.hidden = limit.value === "0"; };
        limit.onchange();
        const top = el("div", "gm-loop-top");
        top.append(field(recycling ? "限收" : "限购", limit), timesField, saleBox);
        const actions = el("div", "gm-gift-actions"), save = el("button", "primary", offer.id ? "保存修改" : recycling ? "开始回收" : "上架");
        save.type = "submit";
        actions.append(save);
        if (offer.id) actions.append(button(recycling ? "删除规则" : "删除商品", async () => {
            if (!confirm(`删除「${amount(offer.cost)} → ${amount(offer.reward)}」？以前的兑换流水会保留。`)) return;
            try {
                message((await api(`self-loop/${offer.id}/delete`, {})).message);
                current = null;
                dirty = false;
                await load();
            } catch (error) { message(error.message, "error"); }
        }, "danger"));
        form.replaceChildren(lines, top, actions);
        form.onsubmit = async event => {
            event.preventDefault();
            save.disabled = true;
            try {
                const reply = await api("self-loop", {id:offer.id, version:offer.version, onSale:sale.checked, sort:offer.sort,
                    cost:cost.read(), reward:reward.read(), limit:Number(limit.value), limitCount:times.valueAsNumber || 0});
                message(reply.message);
                dirty = false;
                await load(reply.id);
            } catch (error) { message(error.message, "error", "没有保存"); }
            finally { save.disabled = false; }
        };
    }

    const rightHead = el("div", "gm-column-head"), alerts = el("div", "gm-loop-alerts");
    const query = search("账号、角色、UID、物品或编号", () => ledger.reset()), state = select("流水状态", [["", "全部"], ...states.map((text, value) => [value, text])]);
    state.onchange = () => ledger.reset();
    rightHead.append(el("strong", "", "兑换流水"), state, button("刷新", () => load(current?.id)));
    right.append(rightHead, alerts, query);
    const ledger = list(right, {
        label:"兑换流水", rowHeight:72, empty:"没有兑换记录",
        load:(offset, limit) => api("self-loop/exchanges?" + new URLSearchParams({q:query.value.trim(), state:state.value, offset, limit})),
        render(row) {
            const node = el("div", "gm-row"), side = el("small", "gm-row-side", states[row.state]);
            side.dataset.on = row.state === 1;
            side.dataset.state = row.state;
            node.append(el("span", "gm-row-name", `${row.character}（${row.account}）`), side,
                el("small", "gm-row-meta", `${amount(row.cost)} → ${amount(row.reward)}`),
                el("small", "gm-row-meta", `${time(row.created)} · UID ${row.uid} · 编号 ${row.id.slice(0, 8).toUpperCase()}`));
            node.title = [amount(row.cost) + " → " + amount(row.reward), row.reason, "完整编号 " + row.id].filter(Boolean).join("\n");
            if (row.state === 0) side.replaceWith(button("标记已处理", async () => {
                if (!confirm(`${row.character} 用 ${amount(row.cost)} 换 ${amount(row.reward)}，结果没有确认。\n\n请先看玩家背包：东西扣了但没收到，就用“发送邮件”补一次；已经收到就不用补。\n\n标记后不能再标第二次。确定已核对？`)) return;
                try { message((await api(`self-loop/exchanges/${row.id}/handle`, {})).message); await load(current?.id); }
                catch (error) { message(error.message, "error"); }
            }));
            return node;
        }
    });

    function drawAlerts(shelf) {
        const nodes = shelf.freezes.map(row => {
            const node = el("div", "gm-loop-alert"), text = el("span", "", `已冻结 ${row.account || "未知账号"}（UID ${row.uid}）`);
            node.title = `${row.reason}\n${time(row.created)}`;
            node.append(text, el("small", "", row.reason), button("解冻", async () => {
                if (!confirm(`解冻 ${row.account}（UID ${row.uid}）？\n\n冻结原因：${row.reason}`)) return;
                try { message((await api(`self-loop/freezes/${row.uid}/delete`, {})).message); await load(current?.id); }
                catch (error) { message(error.message, "error"); }
            }));
            return node;
        });
        if (nodes.length > 1) nodes.unshift(el("p", "gm-loop-warning", `有 ${nodes.length} 个账号被冻结，可能是程序问题。建议先取消“开放”，查清再开。`));
        if (shelf.pending) nodes.unshift(button(`${shelf.pending} 笔兑换待核对，点这里查看`, () => { state.value = "0"; ledger.reset(); }));
        alerts.replaceChildren(...nodes);
    }
    enabled.onchange = async () => {
        const value = enabled.checked;
        enabled.disabled = true;
        try { message((await api("self-loop/enabled", {enabled:value})).message); }
        catch (error) { enabled.checked = !value; message(error.message, "error", "没有保存"); }
        enabled.disabled = false;
    };
    async function load(id) {
        let shelf;
        try { shelf = await api("self-loop"); }
        catch (error) { message(error.message, "error"); return; }
        offers = shelf.offers;
        enabled.checked = shelf.enabled;
        enabled.disabled = false;
        drawAlerts(shelf);
        drawStaff(shelf.managers);
        ledger.refresh();
        if (dirty) draw();
        else open(shown().find(row => row.id === (id ?? current?.id)) ?? first());
    }
    onOpen("self-loop", () => load());
    if (location.hash === "#self-loop") load();
})();
