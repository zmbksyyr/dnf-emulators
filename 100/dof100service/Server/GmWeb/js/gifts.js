"use strict";
// 创号 / 上线赠送：活动列表、两封邮件的内容、领取记录。
(() => {
    const {el, button, status, grid, pager, setRows, drawer} = window.GmUI;
    const {search, time, local, onOpen} = window.GmPages;
    const panel = document.querySelector('[data-panel="gifts"]');
    let campaigns = [], dirty = false, saving = false, offset = 0, claimsAt = 0, claimRequest = 0;
    const left = el("section", "gm-column gf-campaigns"), claimsBox = el("section", "gm-column gm-gift-claims");
    const head = el("div", "gm-tools"), query = search("搜索活动名称", () => draw(0));
    const refresh = button("刷新", () => load()), create = button("新建活动", () => open(blank()), "primary");
    head.append(query, refresh, create);
    const rows = grid(["活动名称", "状态", "赠送对象", "领取方式", "活动时间", "已送达", "启用", "操作"], "gf-table");
    rows.dataset.cards = "";
    rows.dataset.widths = "48|auto|88|120|104|162|74|62|78";
    const selection = GmUI.bulkSwitch({
        host:left, label:"赠送活动", key:item => item.id, name:item => item.name,
        warning:() => "保留两封邮件、活动时间及领取记录。逐项保存，出错时停止。",
        apply:(items, enabled) => write("gifts", items.map(item => togglePayload(item, enabled)))
    });
    left.prepend(head);
    left.append(rows);
    const pages = pager(left, {label:"赠送活动", onPage:draw});
    const editor = drawer("新建活动", {beforeClose:() => !saving && leave()});
    editor.dialog.classList.add("gf-editor");
    const tabs = el("div", "gf-tabs");
    const form = el("form", "gm-gift-form");
    form.id = "gf-form";
    editor.body.append(form);
    form.addEventListener("input", e => { if (e.target.type !== "search") dirty = true; });
    panel.append(left, claimsBox);

    const mail = (title, body, enabled) => ({enabled, title, body, gold:0, items:[]});
    const blank = () => ({id:0, name:"", enabled:true, perAccount:false, starts:new Date().toISOString(), ends:null, delivered:0,
        newMail:mail("欢迎来到阿拉德", "欢迎加入，这是送给新冒险家的礼物。", true),
        oldMail:mail("感谢一路相伴", "感谢你一直以来的支持，这是给你的谢礼。", true)});
    const leave = async () => !dirty || await GmUI.confirm("当前活动有未保存的修改，要放弃吗？");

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
        const box = el("fieldset", "gm-gift-mail"), on = check("发送给" + title, value.enabled);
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
        function drawItems() {
            chosen.replaceChildren(...items.map((item, index) => {
                const line = el("div", "gm-gift-item"), name = el("span", "gm-row-name rarity-" + (item.rarity ?? 0), item.name);
                name.title = `${item.name} · #${item.id}`;
                const count = input("number", item.count, {min:"1", max:"1000000", required:true});
                count.setAttribute("aria-label", item.name + "数量");
                count.oninput = () => { item.count = count.valueAsNumber; };
                line.append(createItemIcon(item.id, item.rarity, name), name, count, button("×", () => { items.splice(index, 1); dirty = true; drawItems(); }));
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
                    drawItems();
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
            drawItems();
        });
        preset.title = window.GmPresets.newcomer.map(row => `${row.name} × ${row.count}`).join("\n");
        const tools = el("div", "gm-gift-tools");
        tools.append(picker, preset);
        const sync = () => {
            box.classList.toggle("off", !on.node.checked);
            subject.required = body.required = on.node.checked;
        };
        on.node.onchange = sync;
        sync();
        drawItems();
        const top = el("div", "gf-mail-fields");
        top.append(field("邮件标题", subject), field("金币", gold));
        box.append(legend, el("p", "hint", hint), top, field("正文", body), tools, chosen);
        return {box, read:() => ({enabled:on.node.checked, title:subject.value, body:body.value, gold:gold.valueAsNumber || 0,
            items:items.map(item => ({id:item.id, count:item.count}))})};
    }

    // 每日创建角色数量：全服统一设置，独立保存，不影响活动表单的未保存状态。
    const createBox = el("section", "gm-gift-limit"), createHead = el("div", "gm-column-head");
    createHead.append(el("strong", "", "每日创建角色数量"));
    const createInput = input("number", 0, {min:"0", max:"100", step:"1", required:true, id:"gcl-limit", ariaLabel:"每日可创建角色数量"});
    const createSave = button("保存", () => saveCreateLimit(), "primary");
    createSave.type = "button";
    const createRow = el("div", "gm-gift-limit-row"), createStatus = el("span", "hint", "");
    createRow.append(createInput, createSave);
    createBox.append(createHead, createRow, el("p", "hint", "每个账号每天最多可创建的角色数量；填 0 表示不限制。每天 06:00 重置。"), createStatus);
    panel.append(createBox);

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

    const emptyRow = (host, text) => setRows(host, [], text);
    const mailPayload = mail => ({enabled:mail.enabled, title:mail.title, body:mail.body, gold:mail.gold,
        items:mail.items.map(({id, count}) => ({id, count}))});
    const togglePayload = ({id,name,perAccount,starts,ends,newMail,oldMail}, enabled) =>
        ({id, name, perAccount, starts, ends:ends || "", enabled, newMail:mailPayload(newMail), oldMail:mailPayload(oldMail)});
    function changeEnabled(item) {
        const check = input("checkbox", item.enabled);
        check.setAttribute("aria-label", "启用 " + item.name);
        check.onchange = async () => {
            const saved = await write("gifts", togglePayload(item,check.checked));
            if (!saved) check.checked = item.enabled;
        };
        return check;
    }
    function draw(start = offset) {
        const text = query.value.trim().toLowerCase();
        const visible = campaigns.filter(item => item.name.toLowerCase().includes(text));
        offset = Math.min(start, Math.floor(Math.max(0, visible.length - 1) / pages.size) * pages.size);
        pages.update(visible.length,offset);
        const page = visible.slice(offset, offset + pages.size);
        selection.begin(visible,page);
        setRows(rows,page.map(item => {
            const active = item.active ? status("进行中", "success") : !item.enabled ? status("已停用") :
                new Date(item.starts) > new Date() ? status("未开始", "warning") : status("已结束");
            const recipients = [item.newMail.enabled && "新角色", item.oldMail.enabled && "老角色"].filter(Boolean);
            const period = el("div", "gf-period");
            period.append(local(item.starts).replace("T", " "), el("small", "", item.ends ? "至 " + local(item.ends).replace("T", " ") : "长期有效"));
            const delivered = button(String(item.delivered), () => {
                campaign.value = String(item.id);
                panel.querySelectorAll('.vs-tabs [role=tab]')[1].focus();
                showClaims(0);
            }, "gf-link");
            delivered.setAttribute("aria-label", item.name + "领取记录 " + item.delivered);
            return [[selection.checkbox(item),el("strong","",item.name)],active,recipients.join(" · ") || "无",
                item.perAccount ? "每账号一次" : "每角色一次",period,delivered,
                changeEnabled(item),button("编辑", () => open(item), "gf-link")];
        }),text ? "没有匹配的活动" : "暂无活动，点击“新建活动”开始");
    }

    // 写入始终提交完整规则，独立的创号限制不参与活动保存。
    async function write(path, data, fromEditor = false) {
        if (saving || fetching) return false;
        const batch = Array.isArray(data);
        let sent = 0;
        saving = true;
        selection.lock(true);
        left.inert = form.inert = editor.footer.inert = true;
        try {
            let changes = batch ? data : [data];
            if (batch) {
                // 接口按完整活动保存，先核对邮件与时间，避免拿旧表覆盖其他人刚改的内容。
                const fresh = new Map((await api("gifts")).map(item => [item.id,item]));
                changes = changes.filter(change => {
                    const current = fresh.get(change.id);
                    if (!current || JSON.stringify(togglePayload(current,change.enabled)) !== JSON.stringify(change))
                        throw new Error("「" + change.name + "」已变更，请刷新后重选。");
                    return current.enabled !== change.enabled;
                });
            }
            let reply;
            for (const change of changes) {
                reply = await api(path,change);
                ++sent;
            }
            dirty = false;
            if (fromEditor) GmUI.closeModal(editor.dialog);
            message(batch ? "已更新 " + sent + " 个赠送活动。" : reply.message);
            await load(batch ? undefined : reply.id, true);
            return true;
        } catch (error) {
            if (batch) await load(undefined, true);
            message(error.message, "error", batch ? "已确认 " + sent + " 项，后续已停止" : "没有保存");
            return false;
        } finally {
            saving = false;
            selection.lock(fetching);
            left.inert = form.inert = editor.footer.inert = false;
        }
    }

    function open(item) {
        dirty = false;
        const name = input("text", item.name, {maxLength:30, required:true, placeholder:"例如 开服感谢"});
        const enabled = check("启用", item.enabled);
        const scope = el("select");
        scope.append(new Option("每个角色领一次", "0"), new Option("每个账号领一次", "1"));
        scope.value = item.perAccount ? "1" : "0";
        const starts = input("datetime-local", local(item.starts), {required:true}), ends = input("datetime-local", local(item.ends));
        const top = el("div", "gm-gift-top");
        top.append(field("活动名称", name, "wide"), field("领取方式", scope), field("开始时间", starts), field("结束时间（可不填）", ends), enabled.box);
        const mails = el("div", "gf-mails");
        const fresh = mailEditor("新角色", "活动开始后创建，首次进入角色时领取。", item.newMail);
        const old = mailEditor("老角色", "活动开始前创建，上线时领取。", item.oldMail);
        const editors = [fresh, old];
        function switchMail(index) {
            GmUI.widget("sections",tabs,{
                label:"邮件对象",items:[["0","新角色"],["1","老角色"]],value:String(index),change:key=>switchMail(Number(key))
            });
            editors.forEach(({box}, i) => {box.hidden = index !== i;});
        }
        mails.append(tabs, fresh.box, old.box);
        switchMail(item.newMail.enabled || !item.oldMail.enabled ? 0 : 1);
        const save = button(item.id ? "保存修改" : "创建活动", () => form.requestSubmit(), "primary");
        editor.footer.replaceChildren();
        if (item.id) editor.footer.append(button("删除活动", async () => {
            if (await GmUI.confirm("删除活动「" + item.name + "」和领取记录？已经送出的邮件不受影响。"))
                write("gifts/" + item.id + "/delete", {}, true);
        }, "danger"));
        editor.footer.append(button("取消", () => editor.close()), save);
        form.replaceChildren(top, mails);
        if (item.id) form.append(el("p", "hint", "已领取的玩家不会重复收到邮件。"));
        form.noValidate = true;
        form.onsubmit = event => {
            event.preventDefault();
            const invalid = form.querySelector(":is(input,select,textarea):invalid");
            if (invalid) {
                const tab = editors.findIndex(({box}) => box.contains(invalid));
                if (tab >= 0) switchMail(tab);
                invalid.reportValidity();
                return;
            }
            const moment = (field, previous) => !field.value ? "" :
                field.value === local(previous) ? previous : new Date(field.value).toISOString();
            write("gifts", {id:item.id, name:name.value, enabled:enabled.node.checked, perAccount:scope.value === "1",
                starts:moment(starts, item.starts), ends:moment(ends, item.ends), newMail:fresh.read(), oldMail:old.read()}, true);
        };
        editor.open(item.id ? "编辑活动" : "新建活动");
        name.focus();
    }

    const campaign = el("select"), claimHead = el("div", "gm-tools");
    campaign.setAttribute("aria-label", "选择赠送活动");
    campaign.onchange = () => showClaims(0);
    claimHead.append(campaign, button("刷新", () => showClaims(claimsAt)));
    const claims = grid(["角色", "账号", "对象", "状态", "更新时间", "说明"], "gf-claims");
    claims.dataset.cards = "";
    claims.dataset.widths = "48|120|120|106|84|160|auto";
    claimsBox.append(claimHead, claims);
    const claimPages = pager(claimsBox, {label:"领取记录", onPage:showClaims});
    let claimsLoaded = false;
    async function showClaims(start) {
        const id = campaign.value, seq = ++claimRequest;
        claimsAt = start;
        claimsLoaded = true;
        if (!id) {
            emptyRow(claims, "暂无活动");
            claimPages.update(0, 0);
            return;
        }
        emptyRow(claims, "读取中…");
        try {
            const result = await api("gifts/" + id + "/claims?offset=" + start + "&limit=" + claimPages.size);
            if (seq !== claimRequest) return;
            claimPages.update(result.total,start);
            setRows(claims,result.items.map(row=>{
                const state = row.state === "delivered" ? status("已送达", "success") :
                    row.state === "failed" ? status("发送失败", "warning") : status("发送中");
                return [row.characterName,row.account,row.new ? "新角色" : "老角色",state,time(row.updated),row.reason || "—"];
            }),"还没有人领取");
        } catch (error) {
            if (seq === claimRequest) emptyRow(claims, error.message);
        }
    }
    let fetching = false;
    async function load(id, afterWrite = false) {
        if (fetching || (saving && !afterWrite)) return;
        fetching = true;
        selection.lock(true);
        refresh.disabled = true;
        try {
            campaigns = await api("gifts");
            const choice = String(id ?? campaign.value);
            campaign.replaceChildren(...campaigns.map(row => new Option(row.name, row.id)));
            if (campaigns.some(row => String(row.id) === choice)) campaign.value = choice;
            draw();
            ++claimRequest;
            claimsLoaded = false;
            setRows(claims,[]);
            claimPages.update(0, 0);
            if (claimsBox.getClientRects().length) showClaims(0);
        } catch (error) {
            campaigns = [];
            selection.begin([]);
            emptyRow(rows, error.message);
        } finally {
            refresh.disabled = fetching = false;
            selection.lock(saving);
        }
    }
    // 分页只在记录标签可见时加载。
    const visibleClaims = new ResizeObserver(([entry]) => {
        if (entry.contentRect.width && !fetching && !claimsLoaded) showClaims(0);
    });
    visibleClaims.observe(claimsBox);
    onOpen("gifts", () => { loadCreateLimit(); load(); });
    if (location.hash === "#gifts") { load(); loadCreateLimit(); }
})();
