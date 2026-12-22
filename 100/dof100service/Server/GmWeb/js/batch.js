(() => {
    "use strict";
    const box = document.getElementById("gm-batch");
    const el = name => document.getElementById("batch-" + name);
    const store = window.GmPresets;
    const delivery = window.GmDelivery;
    const context = window.DNF100GMContext;
    const done = row => row.state === "success" || row.state === "queued";
    const total = items => items.reduce((num, row) => num + row.count, 0);
    const status = {sending:"发送中", success:"已送达", queued:"已排队", error:"未发送", unknown:"结果未确认"};
    let draft = [], active = null, dirty = false, starsOnly = false;
    let locked = false, stopping = false, recipient = null;
    const current = () => store.list().find(item => item.id === active);
    const hasReceipts = () => draft.some(row => done(row) || row.state === "unknown");
    const keyOf = who => JSON.stringify([who.id, who.accountId, who.uid, who.cid, who.name]);
    const identity = who => who ? [who.name, "账号 " + (who.accountName || who.accountId),
        who.uid != null ? "UID " + who.uid : "", "CID " + (who.cid ?? "未映射")].filter(Boolean).join(" · ") : "未选择角色";

    function note(text, error = false) {
        el("feedback").textContent = text;
        el("feedback").classList.toggle("error", error);
    }
    function guard(fn) {
        return async event => {
            event?.preventDefault();
            if (locked) return;
            try { await fn(); } catch (error) { note(error.message, true); }
        };
    }
    function lockEditor(value, sending = false) {
        locked = value;
        box.querySelector(".gm-batch-body").inert = value;
        el("close").disabled = value;
        el("stop").hidden = !(value && sending);
        el("stop").disabled = false;
        summary();
    }
    function summary() {
        const waiting = draft.filter(row => !done(row));
        const who = context.getCharacter();
        const info = context.getStatus();
        const blocked = recipient && (!who || keyOf(who) !== keyOf(recipient));
        el("target").textContent = "收件人：" + identity(recipient || who);
        el("target").title = el("target").textContent;
        el("summary").textContent = draft.length + " 种 · " + total(draft) + " 件" +
            (hasReceipts() ? " · 待发 " + waiting.length + " 种" : "");
        const send = el("send");
        const unsavedInput = el("code").value.trim() || el("text").value.trim();
        const invalid = draft.some(row => !row.count);
        const issue = blocked ? "收件角色已变化，请切回原角色，或新建清单。" :
            !who ? "请先选择角色。" : !info.mailReady ? "邮件服务尚未就绪。" :
            invalid ? "请检查清单数量。" : unsavedInput ? "请先将输入的代码加入清单，或清空输入。" : "";
        send.textContent = !waiting.length && draft.length ? "已全部提交" : hasReceipts() ? "继续发送剩余项" : "确认发送";
        send.disabled = locked || !waiting.length || !!issue || info.busy;
        send.title = issue;
        el("clear").disabled = locked || !draft.length;
        el("save").disabled = el("export").disabled = el("copy").disabled = !draft.length || invalid || !!unsavedInput;
        el("open").textContent = "自定义 / 批量发送" + (waiting.length ? " (" + waiting.length + ")" : "");
        if (blocked && !locked) note(issue, true);
    }
    function renderList() {
        const query = el("find").value.toLowerCase().trim();
        const library = el("list");
        library.replaceChildren();
        for (const preset of store.list()) {
            if ((starsOnly && !preset.star) || !preset.name.toLowerCase().includes(query)) continue;
            const group = document.createElement("div");
            group.className = "gm-preset";
            group.classList.toggle("is-active", active === preset.id);
            const load = document.createElement("button");
            load.type = "button";
            load.className = "gm-preset-load";
            load.setAttribute("aria-pressed", String(active === preset.id));
            const name = document.createElement("strong");
            name.textContent = preset.name;
            const meta = document.createElement("small");
            meta.textContent = (preset.pinned ? "置顶 · " : "") + (preset.builtIn ? "内置 · " : "") +
                preset.items.length + " 种 / " + total(preset.items) + " 件";
            load.append(name, meta);
            load.onclick = guard(() => {
                if (!canReplace()) return;
                reset(preset);
                note(preset.builtIn ? "内置预设可收藏，修改后可另存为自己的预设。" : "已载入预设，可修改名称或物品后保存。");
            });
            const favorite = document.createElement("button");
            favorite.type = "button";
            favorite.className = "gm-star";
            favorite.textContent = preset.star ? "★" : "☆";
            favorite.title = (preset.star ? "取消收藏：" : "收藏：") + preset.name;
            favorite.setAttribute("aria-label", favorite.title);
            favorite.setAttribute("aria-pressed", String(preset.star));
            favorite.onclick = guard(() => {
                store.toggle("stars", preset.id);
                renderList();
                note((preset.star ? "已取消收藏：" : "已收藏：") + preset.name);
            });
            group.append(load, favorite);
            library.append(group);
        }
        if (!library.children.length) library.textContent = query ? "没有匹配的预设" : "点击预设旁的 ☆ 即可收藏。";
        const preset = current();
        el("pin").hidden = !preset;
        el("pin").textContent = preset?.pinned ? "取消置顶" : "置顶";
        el("delete").hidden = !preset || preset.builtIn;
        el("copy").hidden = !preset;
        el("save").hidden = !!preset?.builtIn;
        el("save").textContent = preset ? "保存修改" : "保存预设";
    }
    function filter(stars) {
        starsOnly = stars;
        el("all").setAttribute("aria-pressed", String(!stars));
        el("stars").setAttribute("aria-pressed", String(stars));
        renderList();
    }
    function renderRows() {
        const body = el("rows");
        body.replaceChildren();
        el("empty").hidden = !!draft.length;
        for (const item of draft) {
            const tr = body.insertRow();
            tr.dataset.state = item.state || "draft";
            const name = tr.insertCell();
            const label = document.createElement("span");
            label.textContent = item.name || "未命名物品";
            const code = document.createElement("small");
            code.textContent = "#" + item.itemId;
            name.append(label, code);
            const count = document.createElement("input");
            count.type = "number";
            count.min = 1;
            count.max = 1000000;
            count.required = true;
            count.dataset.noSlider = "";
            count.setAttribute("aria-label", item.name + " 数量");
            count.value = item.count || "";
            count.disabled = done(item) || item.state === "unknown";
            tr.insertCell().append(count);
            const result = tr.insertCell();
            result.textContent = status[item.state] || "待发送";
            if (item.message) {
                result.title = item.message;
                if (item.state === "error" || item.state === "unknown") {
                    const detail = document.createElement("small");
                    detail.textContent = item.message;
                    result.append(detail);
                }
            }
            count.oninput = () => {
                item.count = count.validity.valid ? count.valueAsNumber : 0;
                dirty = true;
                delete item.requestId;
                delete item.state;
                delete item.message;
                result.textContent = item.count ? "待发送" : "数量无效";
                result.title = "";
                tr.dataset.state = item.count ? "draft" : "error";
                summary();
            };
            const remove = document.createElement("button");
            remove.type = "button";
            remove.textContent = "移除";
            remove.disabled = count.disabled;
            remove.onclick = () => {
                draft = draft.filter(other => other !== item);
                dirty = true;
                renderRows();
            };
            tr.insertCell().append(remove);
        }
        summary();
    }
    function canReplace() {
        if (draft.some(row => row.state === "unknown"))
            return confirm("存在结果未确认的邮件。请先核对邮箱，避免重复发放。仍要替换当前清单？");
        return !(dirty || hasReceipts() || el("text").value || el("code").value) ||
            confirm("替换当前清单？未保存的修改和本次发送标记将清除，已发邮件不受影响。");
    }
    function reset(preset) {
        active = preset?.id || null;
        draft = preset ? preset.items.map(item => ({...item})) : [];
        recipient = null;
        dirty = false;
        el("name").value = preset?.name || "";
        el("text").value = el("code").value = "";
        el("count").value = 1;
        paste(false);
        renderList();
        renderRows();
        note("");
    }
    function save(copy = false) {
        let name = el("name").value.trim();
        if (copy) {
            name = prompt("新预设名称", name === current()?.name ? name.slice(0, 45) + " 副本" : name);
            if (name === null) return;
        }
        active = store.save(copy ? null : active, name, draft);
        el("name").value = name.trim();
        el("find").value = "";
        dirty = false;
        filter(false);
        note("已保存至当前浏览器，可跨角色使用。");
    }
    function paste(show) {
        el("paste-box").hidden = !show;
        el("paste").setAttribute("aria-expanded", String(show));
        if (show) el("text").focus();
    }

    // Resolve names from the server instead of trusting names from an imported file.
    // Commit changes only after all rows have passed their catalog checks.
    async function append(rows, replace = false) {
        if (!replace && hasReceipts()) throw Error("此清单已有发送记录，请先新建清单或重新载入预设。");
        const merged = store.normalize(replace ? rows : [...draft, ...rows]);
        const changed = new Set(rows.map(row => Number(row.itemId)));
        lockEditor(true);
        try {
            note("正在核对物品代码和数量…");
            const checked = [];
            for (let offset = 0; offset < merged.length; offset += 5) {
                const part = await Promise.all(merged.slice(offset, offset + 5).map(row =>
                    changed.has(row.itemId) ? delivery.lookup(row.itemId, row.count) : row));
                const invalid = part.find(row => row.error);
                if (invalid) throw Error("#" + invalid.itemId + "：" + invalid.error);
                checked.push(...part);
            }
            if (replace) reset();
            draft = checked;
            dirty = true;
            renderRows();
            note("已更新清单 · " + draft.length + " 种物品，相同代码自动合并。");
        } finally { lockEditor(false); }
    }
    async function importFile() {
        const file = el("file").files[0];
        if (!file) return;
        el("file").value = "";
        if (file.size > 256 * 1024) throw Error("预设文件不能超过 256 KB。");
        const data = store.parse(await file.text());
        if (!canReplace()) return;
        await append(data.items, true);
        el("name").value = (data.name || file.name.replace(/\.[^.]+$/, "")).slice(0, 48);
        note("已导入清单，请核对后保存为预设。");
    }
    function exportFile() {
        const name = el("name").value.trim() || "GM发放清单";
        const data = JSON.stringify({version:1, name, items:store.normalize(draft)}, null, 2);
        const link = document.createElement("a");
        link.href = URL.createObjectURL(new Blob([data], {type:"application/json"}));
        link.download = name.replace(/[\\/:*?"<>|]/g, "_") + ".json";
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    }
    async function send() {
        if (el("send").disabled) return;
        const target = context.getCharacter();
        if (!target || (recipient && keyOf(target) !== keyOf(recipient))) return summary();
        const waiting = draft.filter(row => !done(row));
        const preview = waiting.slice(0, 10).map(row => row.name + " × " + row.count);
        if (waiting.length > preview.length) preview.push("…其余 " + (waiting.length - preview.length) + " 种见清单");
        if (!confirm("确认发给「" + identity(target) + "」？\n\n" + preview.join("\n") +
            "\n\n共 " + waiting.length + " 封邮件，" + total(waiting) + " 件。已送达和已排队的项目不会重复提交。")) return;
        stopping = false;
        lockEditor(true, true);
        note("正在校验本批全部物品…");
        try {
            const result = await delivery.send(draft, target, (row, reply) => {
                if (reply.state === "sending") {
                    recipient = target;
                    note("正在发放：" + row.name + " × " + row.count);
                }
                Object.assign(row, reply);
                if (reply.state === "error") delete row.requestId;
                renderRows();
            }, () => stopping);
            note(result.message, result.stopped);
            if (!hasReceipts()) recipient = null;
        } finally { lockEditor(false); }
    }
    function open(library) {
        store.read();
        renderList();
        renderRows();
        if (store.issue()) note(store.issue(), true);
        if (!box.open) box.showModal();
        (library ? el("find") : el("code")).focus();
    }
    el("open").onclick = () => open(false);
    el("presets").onclick = () => open(true);
    el("close").onclick = () => box.close();
    box.oncancel = event => { if (locked) event.preventDefault(); };
    el("find").oninput = renderList;
    el("all").onclick = () => filter(false);
    el("stars").onclick = () => filter(true);
    el("new").onclick = () => { if (canReplace()) { reset(); el("name").focus(); } };
    el("clear").onclick = () => { if (canReplace()) reset(); };
    el("name").oninput = () => { dirty = true; };
    el("save").onclick = guard(() => save());
    el("copy").onclick = guard(() => save(true));
    el("pin").onclick = guard(() => { store.toggle("pinned", active); renderList(); });
    el("delete").onclick = guard(() => {
        if (confirm("确定删除预设「" + current().name + "」？当前清单会保留。")) {
            store.remove(active);
            active = null;
            dirty = true;
            renderList();
            note("已删除预设。");
        }
    });
    el("import").onclick = () => el("file").click();
    el("file").onchange = guard(importFile);
    el("export").onclick = guard(exportFile);
    el("code").oninput = el("text").oninput = () => {
        summary();
        note(draft.length ? el("send").title : "");
    };
    el("code-form").onsubmit = guard(async () => {
        await append([{itemId: el("code").value.trim().replace(/^#/, ""), count: el("count").value}]);
        el("code").value = "";
        el("count").value = 1;
        summary();
        el("code").focus();
    });
    el("paste").onclick = () => {
        if (!el("paste-box").hidden && el("text").value.trim()) {
            if (!confirm("放弃尚未加入清单的物品代码？")) return;
            el("text").value = "";
            note("");
            summary();
        }
        paste(el("paste-box").hidden);
    };
    el("append").onclick = guard(async () => {
        await append(store.parse(el("text").value).items);
        el("text").value = "";
        paste(false);
        summary();
    });
    el("send").onclick = guard(send);
    el("stop").onclick = () => {
        stopping = true;
        el("stop").disabled = true;
        note("正在停止，不会再提交下一封。");
    };
    for (const event of ["dnf100:state-changed", "dnf100:character-selected"])
        document.addEventListener(event, () => { if (box.open) summary(); });
    window.addEventListener("storage", event => {
        if (event.key === store.storageKey) { store.read(); renderList(); }
    });
    window.GmBatch = {
        async add(itemId, count, name) {
            if (locked) return;
            try {
                await append([{itemId, count, name}]);
                message(name + " × " + count + " 已加入清单。", "success", "已加入清单");
            } catch (error) { message(error.message, "warning", "未加入清单"); }
        }
    };
})();
