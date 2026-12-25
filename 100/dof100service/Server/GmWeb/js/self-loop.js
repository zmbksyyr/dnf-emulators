"use strict";
// 自循环商店：左边货架，中间编辑商品，右边兑换流水和冻结账号。
(() => {
    const {el, button, list, search, select, time, onOpen} = window.GmPages;
    const panel = document.querySelector('[data-panel="self-loop"]');
    const ITEM = 0, limits = ["不限购", "每天", "每周", "每月", "每个账号总共"];
    const states = ["待核对", "成功", "没换成", "已处理"];
    let offers = [], current = null, dirty = false;

    const left = el("section", "gm-column"), leftHead = el("div", "gm-column-head"), power = el("label", "gm-check"), enabled = el("input");
    enabled.type = "checkbox";
    enabled.disabled = true;
    power.append(enabled, "开放");
    leftHead.append(el("strong", "", "货架"), power, button("新建", () => leave() && open(blank())));
    const rows = el("div", "gm-gift-list");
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
    left.append(leftHead, rows, staff);
    const form = el("form", "gm-gift-form"), right = el("section", "gm-column");
    panel.append(left, form, right);
    form.addEventListener("input", () => { dirty = true; });

    const blank = () => ({id:0, version:0, onSale:true, sort:0, cost:{kind:ITEM, count:1}, reward:{kind:2, count:1}, limit:0, limitCount:1});
    const leave = () => !dirty || confirm("当前商品有未保存的修改，要放弃吗？");
    const amount = line => `${line.name ?? "未选择"} ×${line.count.toLocaleString("zh-CN")}`;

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

    function lineEditor(title, hint, value) {
        const box = el("fieldset", "gm-gift-mail"), legend = el("legend", "", title);
        const kind = select(title + "类型", [[0, "物品"], [1, "金币"], [2, "点券"]]), count = number(value.count, title + "数量", 1, 2147483647);
        kind.value = value.kind;
        let item = value.kind === ITEM && value.id ? {id:value.id, name:value.name, rarity:value.rarity} : null;
        const top = el("div", "gm-loop-line"), chosen = el("div", "gm-gift-item"), found = el("div", "gm-gift-found"), picker = el("div", "gm-gift-picker");
        found.hidden = true;
        let sequence = 0;
        const query = search("搜索物品名或 ID", async () => {
            const text = query.value.trim(), now = ++sequence;
            if (!text) { found.hidden = true; return; }
            let reply;
            try { reply = await api("server-items?" + new URLSearchParams({q:text, limit:12})); }
            catch (error) { message(error.message, "error"); return; }
            if (now !== sequence) return;
            found.replaceChildren(...reply.map(row => {
                const pick = button("", () => {
                    item = {id:row.id, name:row.name, rarity:row.rarity};
                    query.value = "";
                    found.hidden = true;
                    dirty = true;
                    draw();
                }, "gm-gift-option");
                pick.append(createItemIcon(row.id, 0), el("span", "gm-row-name rarity-" + (row.rarity ?? 0), row.name), el("small", "", "#" + row.id));
                return pick;
            }));
            if (!reply.length) found.append(el("p", "gm-paged-empty", "没有找到物品"));
            found.hidden = false;
        });
        query.onkeydown = event => { if (event.key === "Enter") event.preventDefault(); if (event.key === "Escape") found.hidden = true; };
        picker.append(query, found);
        function draw() {
            const wanted = Number(kind.value) === ITEM;
            picker.hidden = chosen.hidden = !wanted;
            if (!wanted) return;
            if (item) chosen.replaceChildren(createItemIcon(item.id, 0), el("span", "gm-row-name rarity-" + (item.rarity ?? 0), item.name), el("small", "", "#" + item.id));
            else chosen.replaceChildren(el("p", "gm-paged-empty", "还没有选择物品"));
        }
        kind.onchange = draw;
        draw();
        top.append(field("类型", kind), field("每次数量", count));
        box.append(legend, el("p", "hint", hint), top, picker, chosen);
        return {box, read:() => ({kind:Number(kind.value), id:Number(kind.value) === ITEM ? item?.id ?? 0 : 0, count:count.valueAsNumber || 0})};
    }

    function draw() {
        rows.replaceChildren(...offers.map(offer => {
            const node = button("", () => offer.id !== current?.id && leave() && open(offer), "gm-row" + (offer.id === current?.id ? " active" : ""));
            const side = el("small", "gm-row-side", offer.onSale ? "上架" : "下架");
            side.dataset.on = offer.onSale;
            node.append(el("span", "gm-row-name", amount(offer.reward)), side,
                el("small", "gm-row-meta", `交 ${amount(offer.cost)}${offer.limit ? ` · ${limits[offer.limit]} ${offer.limitCount} 次` : ""}`));
            node.title = `${amount(offer.cost)} → ${amount(offer.reward)}`;
            return node;
        }));
        if (!offers.length) rows.append(el("p", "gm-paged-empty", "还没有商品，点“新建”上架第一件"));
    }

    function open(offer) {
        current = offer;
        dirty = false;
        draw();
        const cost = lineEditor("玩家交", "只能是金币、点券，或者能叠加的材料、消耗品。", offer.cost);
        const reward = lineEditor("玩家得到", "物品直接进背包，放不下时不会扣东西。", offer.reward);
        const lines = el("div", "gm-gift-mails");
        lines.append(cost.box, reward.box);
        const limit = select("限购方式", limits.map((text, value) => [value, text])), times = number(offer.limitCount || 1, "限购次数", 1, 2147483647);
        limit.value = offer.limit;
        const sort = number(offer.sort, "排序", -9999, 9999), sale = el("input"), saleBox = el("label", "gm-check");
        sale.type = "checkbox";
        sale.checked = offer.onSale;
        saleBox.append(sale, "上架");
        const timesField = field("限购次数", times);
        limit.onchange = () => { timesField.hidden = limit.value === "0"; };
        limit.onchange();
        const top = el("div", "gm-loop-top");
        top.append(saleBox, field("限购", limit), timesField, field("排序（小的在前）", sort));
        const actions = el("div", "gm-gift-actions"), save = el("button", "primary", offer.id ? "保存修改" : "添加商品");
        save.type = "submit";
        actions.append(save);
        if (offer.id) actions.append(button("删除商品", async () => {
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
                const reply = await api("self-loop", {id:offer.id, version:offer.version, onSale:sale.checked, sort:sort.valueAsNumber || 0,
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
        else open(offers.find(row => row.id === (id ?? current?.id)) ?? offers[0] ?? blank());
    }
    onOpen("self-loop", () => load());
    if (location.hash === "#self-loop") load();
})();
