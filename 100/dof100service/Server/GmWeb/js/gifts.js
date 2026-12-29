"use strict";
// 创号 / 上线赠送：活动列表、两封邮件的内容、领取记录。
(() => {
    const {el, button, list, search, time, local, onOpen} = window.GmPages;
    const panel = document.querySelector('[data-panel="gifts"]');
    let campaigns = [], current = null, dirty = false;

    const left = el("section", "gm-column"), leftHead = el("div", "gm-column-head");
    leftHead.append(el("strong", "", "赠送活动"), button("新建", () => leave() && open(blank())));
    const rows = el("div", "gm-gift-list");
    const form = el("form", "gm-gift-form"), claimsBox = el("section", "gm-column gm-gift-claims");
    panel.append(left, form, claimsBox);
    form.addEventListener("input", () => { dirty = true; });

    const mail = (title, body, enabled) => ({enabled, title, body, gold:0, items:[]});
    const blank = () => ({id:0, name:"", enabled:true, perAccount:false, starts:new Date().toISOString(), ends:null, delivered:0,
        newMail:mail("欢迎来到阿拉德", "欢迎加入，这是送给新冒险家的礼物。", true),
        oldMail:mail("感谢一路相伴", "感谢你一直以来的支持，这是给你的谢礼。", true)});
    const leave = () => !dirty || confirm("当前活动有未保存的修改，要放弃吗？");

    function field(label, node, className = "") {
        const box = el("label", "gm-field " + className);
        box.append(el("span", "", label), node);
        return box;
    }
    function input(type, value, attributes = {}) {
        const node = el("input");
        node.type = type;
        if (type === "checkbox") node.checked = value;
        else node.value = value ?? "";
        Object.assign(node, attributes);
        node.dataset.noSlider = "";
        return node;
    }
    function check(label, value) {
        const node = input("checkbox", value), box = el("label", "gm-check");
        box.append(node, label);
        return {node, box};
    }

    function mailEditor(title, hint, value) {
        const box = el("fieldset", "gm-gift-mail"), on = check(title, value.enabled);
        const legend = el("legend");
        legend.append(on.box);
        const subject = input("text", value.title, {maxLength:30}), body = el("textarea");
        body.value = value.body;
        body.maxLength = 240;
        body.rows = 3;
        const gold = input("number", value.gold, {min:"0", max:"2000000000", required:true});
        const items = value.items.map(item => ({...item}));
        const chosen = el("div", "gm-gift-items"), found = el("div", "gm-gift-found");
        found.hidden = true;
        function draw() {
            chosen.replaceChildren(...items.map((item, index) => {
                const line = el("div", "gm-gift-item"), name = el("span", "gm-row-name rarity-" + (item.rarity ?? 0), item.name);
                name.title = `${item.name} · #${item.id}`;
                const count = input("number", item.count, {min:"1", max:"1000000", required:true});
                count.setAttribute("aria-label", item.name + "数量");
                count.oninput = () => { item.count = count.valueAsNumber; };
                line.append(createItemIcon(item.id, item.rarity, name), name, count, button("×", () => { items.splice(index, 1); dirty = true; draw(); }));
                return line;
            }));
            if (!items.length) chosen.append(el("p", "gm-paged-empty", "还没有附件，在上面搜索物品添加"));
        }
        let sequence = 0;
        const query = search("搜索物品名或 ID 添加附件", async () => {
            const text = query.value.trim(), now = ++sequence;
            if (!text) { found.hidden = true; return; }
            let reply;
            try { reply = await api("server-items?" + new URLSearchParams({q:text, limit:12})); }
            catch (error) { message(error.message, "error"); return; }
            if (now !== sequence) return;
            found.replaceChildren(...reply.map(item => {
                const add = button("", () => {
                    const same = items.find(row => row.id === item.id);
                    if (!same) items.push({id:item.id, name:item.name, rarity:item.rarity, count:1});
                    query.value = "";
                    found.hidden = true;
                    dirty = true;
                    draw();
                }, "gm-gift-option");
                add.append(createItemIcon(item.id, item.rarity), el("span", "gm-row-name rarity-" + (item.rarity ?? 0), item.name), el("small", "", "#" + item.id));
                return add;
            }));
            if (!reply.length) found.append(el("p", "gm-paged-empty", "没有找到物品"));
            found.hidden = false;
        });
        query.onkeydown = event => { if (event.key === "Enter") event.preventDefault(); if (event.key === "Escape") found.hidden = true; };
        const picker = el("div", "gm-gift-picker");
        picker.append(query, found, el("small", "", "拆堆后最多 30 格，每 10 格分一封，金币只发一次。"));
        // 与批量发放里的内置预设是同一份清单，已有的物品改回预设数量。
        const preset = button("填入新人礼包", () => {
            for (const row of window.GmPresets.newcomer) {
                const same = items.find(item => item.id === row.itemId);
                if (same) same.count = row.count;
                else items.push({id:row.itemId, name:row.name, count:row.count});
            }
            on.node.checked = dirty = true;
            sync();
            draw();
        });
        preset.title = window.GmPresets.newcomer.map(row => `${row.name} × ${row.count}`).join("\n");
        const tools = el("div", "gm-gift-tools");
        tools.append(picker, preset);
        const sync = () => box.classList.toggle("off", !on.node.checked);
        on.node.onchange = sync;
        sync();
        draw();
        box.append(legend, el("p", "hint", hint), field("邮件标题", subject), field("正文", body), field("金币", gold), tools, chosen);
        return {box, read:() => ({enabled:on.node.checked, title:subject.value, body:body.value, gold:gold.valueAsNumber || 0,
            items:items.map(item => ({id:item.id, count:item.count}))})};
    }

    // 每日创建角色数量：全服统一设置，独立保存，不影响活动表单的未保存状态。
    const createBox = el("section", "gm-gift-limit"), createHead = el("div", "gm-column-head");
    createHead.append(el("strong", "", "每日创建角色数量"));
    const createInput = input("number", 0, {min:"0", max:"100", step:"1", required:true, id:"gcl-limit", "aria-label":"每日可创建角色数量"});
    const createSave = button("保存", () => saveCreateLimit(), "primary");
    createSave.type = "button";
    const createRow = el("div", "gm-gift-limit-row"), createStatus = el("span", "hint", "");
    createRow.append(createInput, createSave);
    createBox.append(createHead, createRow, el("p", "hint", "每个账号每天最多可创建的角色数量；填 0 表示不限制。每天 06:00 重置。"), createStatus);
    left.append(createBox, leftHead, rows);

    async function loadCreateLimit() {
        try {
            const reply = await api("gifts/settings");
            createInput.value = String(reply.dailyCharacterLimit ?? 0);
            createStatus.textContent = "";
        } catch (error) { createStatus.textContent = error.message; }
    }
    async function saveCreateLimit() {
        const value = createInput.valueAsNumber;
        if (!Number.isInteger(value) || value < 0 || value > 100) {
            message("每日可创建角色数量须为 0–100 的整数（0 表示不限制）。", "error", "没有保存");
            return;
        }
        createSave.disabled = true;
        try {
            const reply = await api("gifts/settings", {dailyCharacterLimit: value});
            createInput.value = String(reply.dailyCharacterLimit);
            createStatus.textContent = "已保存";
            message(reply.message);
        } catch (error) {
            createStatus.textContent = error.message;
            message(error.message, "error", "没有保存");
        } finally { createSave.disabled = false; }
    }

    function draw() {
        rows.replaceChildren(...campaigns.map(item => {
            const state = item.active ? "进行中" : !item.enabled ? "已停用" : new Date(item.starts) > new Date() ? "未开始" : "已结束";
            const node = button("", () => item.id !== current?.id && leave() && open(item), "gm-row" + (item.id === current?.id ? " active" : ""));
            const side = el("small", "gm-row-side", state);
            side.dataset.on = item.active;
            node.append(el("span", "gm-row-name", item.name), side,
                el("small", "gm-row-meta", `${item.perAccount ? "每账号一次" : "每角色一次"} · 已送 ${item.delivered}`));
            return node;
        }));
        if (!campaigns.length) rows.append(el("p", "gm-paged-empty", "还没有活动，点“新建”开始"));
    }

    let claims = null;
    function open(item) {
        current = item;
        dirty = false;
        draw();
        const name = input("text", item.name, {maxLength:30, required:true, placeholder:"例如 开服感谢"});
        const enabled = check("启用", item.enabled);
        const scope = el("select");
        scope.append(new Option("每个角色领一次", "0"), new Option("每个账号领一次", "1"));
        scope.value = item.perAccount ? "1" : "0";
        const starts = input("datetime-local", local(item.starts), {required:true}), ends = input("datetime-local", local(item.ends));
        const top = el("div", "gm-gift-top");
        top.append(field("活动名称", name, "wide"), field("领取方式", scope), field("开始时间", starts), field("结束时间（可不填）", ends), enabled.box);
        const fresh = mailEditor("新角色收到的邮件", "开始时间之后创建的角色，首次进入角色后收到。", item.newMail);
        const old = mailEditor("老角色收到的邮件", "开始时间之前就有的角色，上线后收到。", item.oldMail);
        const mails = el("div", "gm-gift-mails");
        mails.append(fresh.box, old.box);
        const actions = el("div", "gm-gift-actions"), save = el("button", "primary", item.id ? "保存修改" : "创建活动");
        save.type = "submit";
        actions.append(save);
        if (item.id) {
            actions.append(button("删除活动", async () => {
                if (!confirm(`删除活动「${item.name}」和它的领取记录？已经送出的邮件不受影响。`)) return;
                try {
                    message((await api(`gifts/${item.id}/delete`, {})).message);
                    current = null;
                    dirty = false;
                    await load();
                } catch (error) { message(error.message, "error"); }
            }, "danger"));
        }
        actions.append(el("span", "hint", "修改内容不会重发给已经领过的玩家。"));
        form.replaceChildren(top, mails, actions);
        form.onsubmit = async event => {
            event.preventDefault();
            const moment = node => node.value ? new Date(node.value).toISOString() : "";
            save.disabled = true;
            try {
                const reply = await api("gifts", {id:item.id, name:name.value, enabled:enabled.node.checked, perAccount:scope.value === "1",
                    starts:starts.value === local(item.starts) ? item.starts : moment(starts), ends:moment(ends), newMail:fresh.read(), oldMail:old.read()});
                message(reply.message);
                dirty = false;
                await load(reply.id);
            } catch (error) { message(error.message, "error", "没有保存"); }
            finally { save.disabled = false; }
        };
        claimsBox.replaceChildren();
        const head = el("div", "gm-column-head");
        head.append(el("strong", "", "领取记录"));
        claimsBox.append(head);
        if (!item.id) { claimsBox.append(el("p", "gm-paged-empty", "保存后开始记录")); return; }
        claims = list(claimsBox, {
            label:"领取记录", rowHeight:50, empty:"还没有人领取",
            load:(offset, limit) => api(`gifts/${item.id}/claims?offset=${offset}&limit=${limit}`),
            render(row) {
                const node = el("div", "gm-row"), done = row.state === "delivered";
                const side = el("small", "gm-row-side", done ? "已送达" : row.state === "failed" ? "没送出" : "发送中");
                side.dataset.on = done;
                node.append(el("span", "gm-row-name", row.characterName), side,
                    el("small", "gm-row-meta", [row.new ? "新角色" : "老角色", row.account, row.reason, time(row.updated)].filter(Boolean).join(" · ")));
                node.title = node.lastChild.textContent;
                return node;
            }
        });
        claims.refresh();
        head.append(button("刷新", () => claims.refresh()));
    }
    async function load(id) {
        try { campaigns = await api("gifts"); }
        catch (error) { message(error.message, "error"); return; }
        open(campaigns.find(item => item.id === (id ?? current?.id)) ?? campaigns[0] ?? blank());
    }
    onOpen("gifts", () => { loadCreateLimit(); if (!dirty) load(); });
    if (location.hash === "#gifts") { load(); loadCreateLimit(); }
})();
