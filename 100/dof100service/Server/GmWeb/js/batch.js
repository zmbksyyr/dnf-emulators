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
    let additions = Promise.resolve(), pending = 0;
    const journal = "gm100.batch-in-progress.v1" + (window.GmCopy?.active ? "."+GmCopy.id : "");
    const current = () => store.list().find(item => item.id === active);
    const hasReceipts = () => draft.some(row => done(row) || row.state === "unknown");
    const keyOf = who => JSON.stringify([who.id, who.accountId, who.uid, who.cid, who.name]);
    const targetOf = who => who && ({
        id:who.id, accountId:who.accountId, accountName:who.accountName,
        uid:who.uid, cid:who.cid, name:who.name
    });
    const mismatch = who => !!recipient && (!who || keyOf(who) !== keyOf(recipient));
    const rebind = document.createElement("button");
    rebind.type = "button";
    rebind.id = "batch-rebind";
    rebind.textContent = "改为当前角色";
    rebind.hidden = true;
    el("target").after(rebind);
    const identity = who => who ? [who.name, "账号 " + (who.accountName || who.accountId),
        who.uid != null ? "UID " + who.uid : "", "CID " + (who.cid ?? "未映射")].filter(Boolean).join(" · ") : "未选择角色";

    function note(text, error = false) {
        el("feedback").textContent = text;
        el("feedback").classList.toggle("error", error);
    }
    // 只在当前标签页保存仍需处理的投递；绝不写入可导出或共享的组合。
    let storageFailed = false;
    function checkpoint() {
        try {
            if (!recipient || !draft.some(row => !done(row)) ||
                !draft.some(row => done(row) || row.state === "sending" || row.state === "unknown")) {
                sessionStorage.removeItem(journal);
            } else {
                const items = draft.map(({itemId, count, name, state, requestId}) =>
                    ({itemId, count, name, state, requestId}));
                sessionStorage.setItem(journal, JSON.stringify({recipient, items}));
            }
        } catch {
            if (!storageFailed) message("当前浏览器无法保存发放进度。请勿刷新页面，先核对邮箱。", "warning");
            storageFailed = true;
        }
    }
    function recover() {
        try {
            const data = sessionStorage.getItem(journal);
            if (!data) return;
            const saved = JSON.parse(data);
            if (!saved.recipient?.id || !saved.recipient.name || !Array.isArray(saved.items) ||
                store.normalize(saved.items).length !== saved.items.length) throw Error();
            const restored = saved.items.map(row => {
                if (row.state === "sending" || row.state === "unknown") {
                    if (typeof row.requestId !== "string" || !row.requestId) throw Error();
                    row.state = "unknown";
                    row.message = "投递结果未确认，请核对邮箱；继续时复用原请求号。";
                }
                return row;
            });
            recipient = targetOf(saved.recipient);
            draft = restored;
            for (const row of draft) if (row.state === "unknown")
                stackRequests.set(JSON.stringify([recipient.id, row.itemId, row.count]), row.requestId);
            dirty = true;
            note("已恢复未完成的发放。请先核对收件角色和邮箱，已提交项目将自动跳过。", true);
            summary();
        } catch {
            note("发放进度无法恢复，请先核对邮箱，避免重复发送。", true);
        }
    }
    function snapshot() {
        const blocked = mismatch(context.getCharacter());
        const busyNow = locked || pending > 0;
        const canRemove = !busyNow && !hasReceipts();
        return {
            items:draft.map(({itemId,name,count,state}) => ({itemId,name,count,state:state || "draft",canRemove})),
            recipient:targetOf(recipient), pending, locked:busyNow, canRemove, blocked
        };
    }
    function removeItem(itemId) {
        if (locked || pending) return false;
        const index = draft.findIndex(row => row.itemId === Number(itemId));
        if (index < 0 || done(draft[index]) || draft[index].state === "unknown") return false;
        draft.splice(index, 1);
        if (!draft.length) recipient = null;
        checkpoint();
        dirty = true;
        renderRows();
        return true;
    }
    function guard(fn) {
        return async event => {
            event?.preventDefault();
            if (locked || pending) return;
            try { await fn(); } catch (error) { note(error.message, true); }
        };
    }
    function lockEditor(value, sending = false) {
        locked = value;
        box.querySelector(".gm-batch-body").inert = value || pending > 0;
        el("close").disabled = value || pending > 0;
        el("stop").hidden = !(value && sending);
        el("stop").disabled = false;
        summary();
    }
    function summary() {
        const waiting = draft.filter(row => !done(row));
        const who = context.getCharacter();
        const info = context.getStatus();
        const blocked = mismatch(who);
        rebind.hidden = !blocked || !who || hasReceipts();
        rebind.disabled = locked || pending > 0;
        el("target").textContent = "收件人：" + identity(recipient || who);
        el("target").title = el("target").textContent;
        el("summary").textContent = draft.length + " 种 · " + total(draft) + " 件" +
            (hasReceipts() ? " · 待发 " + waiting.length + " 种" : "");
        const send = el("send");
        const unsavedInput = el("code").value.trim() || el("text").value.trim();
        const invalid = draft.some(row => !row.count);
        const issue = blocked ? (rebind.hidden ? "收件角色已变化，请切回原角色，或新建清单。" :
            "清单仍属于「" + recipient.name + "」，如需更换请点「改为当前角色」。") :
            !who ? "请先选择角色。" : !info.mailReady ? "邮件服务尚未就绪。" :
            invalid ? "请检查清单数量。" : unsavedInput ? "请先将输入的代码加入清单，或清空输入。" : "";
        send.textContent = !waiting.length && draft.length ? "已全部提交" : hasReceipts() ? "继续发送剩余项" : "确认发送";
        send.disabled = locked || pending > 0 || !waiting.length || !!issue || info.busy;
        send.title = issue;
        el("clear").disabled = locked || pending > 0 || !draft.length;
        el("save").disabled = el("export").disabled = el("copy").disabled = !draft.length || invalid || !!unsavedInput;
        el("open-label").textContent = pending ? "校验中 " + pending :
            draft.some(row => row.state === "unknown") ? "待核对邮箱" :
            hasReceipts() && waiting.length ? "继续发放" : "发放清单";
        el("badge").hidden = !waiting.length;
        el("badge").textContent = String(waiting.length);
        if (blocked && !locked && box.open) note(issue, true);
        document.dispatchEvent(new CustomEvent("gm:batch-changed", {detail:snapshot()}));
    }
    rebind.onclick = guard(async () => {
        const who = context.getCharacter();
        if (!who || !mismatch(who) || hasReceipts()) return;
        if (!await GmUI.confirm("将整份未发送清单的收件人从「" + identity(recipient) +
            "」改为「" + identity(who) + "」？")) return;
        if (locked || pending || !mismatch(who) || hasReceipts()) return;
        recipient = targetOf(who);
        note("已更换收件角色，请核对清单。");
        summary();
    });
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
            load.onclick = guard(async () => {
                if (await loadCollection(preset)) showLibrary(false);
            });
            const favorite = document.createElement("button");
            favorite.type = "button";
            favorite.className = "gm-star";
            favorite.textContent = preset.star ? "取消收藏" : "收藏";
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
        if (!library.children.length) library.textContent = query ? "没有匹配的组合" : "可在组合旁点收藏。";
        const preset = current();
        el("pin").hidden = !preset;
        el("pin").textContent = preset?.pinned ? "取消置顶" : "置顶";
        el("delete").hidden = !preset || preset.builtIn;
        el("copy").hidden = !preset;
        el("save").hidden = !!preset?.builtIn;
        el("save").textContent = preset ? "保存修改" : "保存组合";
    }
    function filter(stars) {
        starsOnly = stars;
        el("all").setAttribute("aria-pressed", String(!stars));
        el("stars").setAttribute("aria-pressed", String(stars));
        renderList();
    }
    function renderRows(changed) {
        const body = el("rows");
        // 单封邮件的回执只刷新对应控件，保留 VXE 滚动位置和其余行的输入焦点。
        const current = changed && GmUI.gridRows(body)[draft.indexOf(changed)];
        if (current) {
            current.update();
            summary();
            return;
        }
        const empty = el("empty");
        empty.hidden = true;
        const rows = draft.map(item => {
            const dataset = {};
            const label = document.createElement("span");
            label.textContent = item.name || "未命名物品";
            const code = document.createElement("small");
            code.textContent = "#" + item.itemId;
            const meta = document.createElement("div");
            meta.append(label, code);
            const entry = document.createElement("div");
            entry.className = "batch-item";
            entry.append(createItemIcon(item.itemId, item.rarity, label), meta);
            const count = document.createElement("input");
            count.type = "number";
            count.min = 1;
            count.max = 1000000;
            count.required = true;
            count.dataset.noSlider = "";
            count.setAttribute("aria-label", item.name + " 数量");
            count.value = item.count || "";
            const result = document.createElement("span");
            result.className = "batch-result";
            const remove = document.createElement("button");
            remove.type = "button";
            remove.textContent = "移除";
            remove.onclick = () => removeItem(item.itemId);
            function update() {
                count.disabled = remove.disabled = done(item) || item.state === "unknown";
                result.textContent = status[item.state] || (item.count ? "待发送" : "数量无效");
                result.title = item.message || "";
                dataset.state = item.state || (item.count ? "draft" : "error");
                const row = count.closest(".vxe-body--row");
                if (row) row.dataset.state = dataset.state;
                if (item.message && (item.state === "error" || item.state === "unknown")) {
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
                update();
                if (item.count && hasReceipts()) checkpoint();
                summary();
            };
            update();
            return {cells:[entry,count,result,remove],dataset,update};
        });
        GmUI.setRows(body,rows,empty.textContent);
        summary();
    }
    async function canReplace() {
        if (draft.some(row => row.state === "unknown"))
            return GmUI.confirm("存在结果未确认的邮件。请先核对邮箱，避免重复发放。仍要替换当前清单？");
        return !(dirty || hasReceipts() || el("text").value || el("code").value) ||
            GmUI.confirm("替换当前清单？未保存的修改和本次发送标记将清除，已发邮件不受影响。");
    }
    async function loadCollection(preset) {
        if (!await canReplace()) return false;
        reset(preset);
        note(preset.builtIn ? "内置组合可收藏，修改后请另存为新组合。" : "已载入组合，可修改名称或物品后保存。");
        return true;
    }
    function reset(preset) {
        active = preset?.id || null;
        draft = preset ? preset.items.map(item => ({...item})) : [];
        recipient = draft.length ? targetOf(context.getCharacter()) : null;
        checkpoint();
        dirty = false;
        el("name").value = preset?.name || "";
        el("text").value = el("code").value = "";
        el("count").value = 1;
        paste(false);
        renderList();
        renderRows();
        note("");
    }
    async function save(copy = false) {
        let name = el("name").value.trim();
        if (copy) {
            name = await GmUI.prompt("新组合名称", name === current()?.name ? name.slice(0, 45) + " 副本" : name);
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
    async function append(rows, replace = false, owner = targetOf(context.getCharacter())) {
        if (!replace && hasReceipts()) throw Error("此清单已有发送记录，请先新建清单或重新载入组合。");
        if (!replace && mismatch(owner)) throw Error("清单属于「" + recipient.name + "」，请先在批量邮件中确认更换收件人。");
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
            recipient ??= owner;
            dirty = true;
            renderRows();
            note("已更新清单 · " + draft.length + " 种物品，相同代码自动合并。");
        } finally { lockEditor(false); }
    }
    async function importFile() {
        const file = el("file").files[0];
        if (!file) return;
        el("file").value = "";
        if (file.size > 256 * 1024) throw Error("组合文件不能超过 256 KB。");
        const data = store.parse(await file.text());
        if (!await canReplace()) return;
        await append(data.items, true);
        el("name").value = (data.name || file.name.replace(/\.[^.]+$/, "")).slice(0, 48);
        note("已导入清单，请核对后保存为组合。");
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
        const frozen = JSON.stringify(draft);
        if (!await GmUI.confirm("确认发给「" + identity(target) + "」？\n\n" + preview.join("\n") +
            "\n\n共 " + waiting.length + " 封邮件，" + total(waiting) + " 件。已送达和已排队的项目不会重复提交。")) return;
        if (el("send").disabled || pending || locked || frozen !== JSON.stringify(draft)) return;
        stopping = false;
        lockEditor(true, true);
        note("正在校验本批全部物品…");
        try {
            const result = await delivery.send(draft, target, (row, reply) => {
                if (reply.state === "sending") {
                    recipient = targetOf(target);
                    note("正在发放：" + row.name + " × " + row.count);
                }
                Object.assign(row, reply);
                if (reply.state === "error") delete row.requestId;
                checkpoint();
                renderRows(row);
            }, () => stopping);
            note(result.unknown ? "投递结果未确认，请先核对邮箱。继续发送会复用原请求号，请勿新建相同清单。" : result.message, result.stopped);
        } finally { lockEditor(false); }
    }
    function showLibrary(visible) {
        el("library-toggle").setAttribute("aria-expanded", String(visible));
    }
    el("library-toggle").onclick = () => showLibrary(el("library-toggle").getAttribute("aria-expanded") !== "true");
    async function open(library, collectionId) {
        store.read();
        const preset = collectionId && store.list().find(row => row.id === collectionId);
        if (!box.open) GmUI.openModal(box);
        if (preset && !locked && !pending) {
            el("find").value = "";
            filter(false);
            await loadCollection(preset);
        } else {
            renderList();
            renderRows();
            if (collectionId) note(!preset ? "组合已删除。" : "清单正在校验，请稍后载入组合。", true);
        }
        if (store.issue()) note(store.issue(), true);
        showLibrary(library);
        summary();
        (library ? el("find") : el("code")).focus();
    }
    el("open").onclick = () => open(false);
    el("close").onclick = () => GmUI.closeModal(box);
    box.oncancel = event => { if (locked) event.preventDefault(); };
    el("find").oninput = renderList;
    el("all").onclick = () => filter(false);
    el("stars").onclick = () => filter(true);
    el("new").onclick = async () => { if (await canReplace()) { reset(); showLibrary(false); el("name").focus(); } };
    el("clear").onclick = async () => { if (await canReplace()) reset(); };
    el("name").oninput = () => { dirty = true; };
    el("save").onclick = guard(() => save());
    el("copy").onclick = guard(() => save(true));
    el("pin").onclick = guard(() => { store.toggle("pinned", active); renderList(); });
    el("delete").onclick = guard(async () => {
        const id = active;
        if (await GmUI.confirm("确定删除组合「" + current().name + "」？当前清单会保留。") && id === active) {
            store.remove(id);
            active = null;
            dirty = true;
            renderList();
            note("已删除组合。");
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
    el("paste").onclick = async () => {
        if (!el("paste-box").hidden && el("text").value.trim()) {
            if (!await GmUI.confirm("放弃尚未加入清单的物品代码？")) return;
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
        document.addEventListener(event, () => { if (box.open || draft.length) summary(); });
    window.addEventListener("storage", event => {
        if (event.key === store.storageKey) { store.read(); renderList(); }
    });
    window.GmBatch = {
        snapshot, remove:itemId => !hasReceipts() && removeItem(itemId), open:() => open(false),
        openCollection:id => open(false, id),
        openLibrary(importFile = false) {
            open(true);
            if (importFile && !locked && !pending) el("file").click();
        },
        add(itemId, count, name) {
            const owner = targetOf(context.getCharacter());
            if (!owner || (locked && !pending)) {
                message(!owner ? "请先选择收件角色。" : "正在处理清单，请稍后再试。", "warning", "未加入清单");
                return Promise.resolve(false);
            }
            // 按点击顺序提交到草稿。同一代码按前一项校验后的总数合并，单项失败不影响后续。
            pending++;
            summary();
            additions = additions.then(async () => {
                try {
                    await append([{itemId, count, name}], false, owner);
                    // 清单和行标记原位反馈，避免连续操作时浮层遮住下一件物品或核对按钮。
                    const label = name || draft.find(entry=>entry.itemId === Number(itemId))?.name || "#"+itemId;
                    message(label + " × " + count + " 已加入清单。", "success", "已加入清单");
                    return true;
                } catch (error) {
                    message((name || "#"+itemId) + "：" + error.message, "warning", "未加入清单");
                    return false;
                } finally {
                    pending--;
                    lockEditor(false);
                }
            });
            return additions;
        }
    };
    recover();
})();
