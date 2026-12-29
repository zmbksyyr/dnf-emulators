"use strict";
(() => {
    const panel = document.querySelector('[data-panel="equip-options"]');
    if (!panel) return;
    const byId = suffix => document.getElementById("eo-" + suffix);
    const search = byId("search"), category = byId("category"), editable = byId("editable");
    const status = byId("status"), reload = byId("reload"), body = byId("body"), empty = byId("empty");
    const list = byId("list"), form = byId("form"), sections = byId("sections");
    const save = byId("save"), reset = byId("reset"), hint = byId("write-hint");
    const title = byId("detail-title"), badge = byId("detail-badge"), source = byId("source");
    const target = () => window.DNF100GMContext?.getCharacter?.();
    const key = row => [row.list, row.slot, row.itemId, row.instanceId].join(":");
    const isName = name => name && !/^(?:name_\d+|(?:装备|物品)\s*#\d+)$/i.test(name.trim());
    const nameOf = row => isName(row.name) ? row.name : "装备 #" + row.itemId;
    const identity = role => role && JSON.stringify([role.accountId, role.uid, role.id, role.cid]);
    const version = role => role && JSON.stringify([identity(role), role.revision, role.online,
        role.accountPlaying, window.DNF100GMContext.getStatus().adminReady]);
    let catalog, owner, loadedVersion, selected, draft, loading, saving = false, retry;
    const buttons = new WeakMap();

    const {el:node, button:makeButton} = window.GmUI;
    function icon(item) {
        const el = createItemIcon(item.itemId, item.rarity);
        el.tabIndex = -1;
        return el;
    }
    function enhancement(row) {
        if (row.remodel) return "改造 +" + row.remodel.currentStage;
        return row.upgrade > 0 ? (row.amplifyType > 0 ? "增幅 +" : "强化 +") + row.upgrade : "";
    }
    function pageIssue() {
        if (!window.DNF100GMContext.getStatus().adminReady) return "请检查本机 GM 权限和服务状态。";
        return catalog.refusal || GmTarget.issue(target(), catalog);
    }
    function restriction(item, issue = pageIssue()) {
        return issue || item.refusal ||
            (item.savedOptions ? "该装备仅支持查看存档属性。" :
                item.locked ? "装备已锁定或有待确认的属性，请先在游戏中处理。" : "");
    }
    function updateControls() {
        const state = window.DNF100GMContext?.getStatus?.();
        const issue = !selected || identity(target()) !== owner ? "请重新读取当前角色的装备。" : restriction(selected);
        reload.disabled = !!(loading || saving);
        save.disabled = !!(issue || loading || saving || state?.busy);
        reset.disabled = !!(issue || loading || saving);
        save.title = issue;
        if (hint.textContent !== issue) hint.textContent = issue;
        form.classList.toggle("eo-readonly", !!issue);
        for (const field of sections.querySelectorAll("fieldset")) field.disabled = reset.disabled;
    }
    function renderList() {
        const query = search.value.trim().toLowerCase();
        const issue = pageIssue();
        const rows = catalog.items.filter(row =>
            (!editable.checked || !restriction(row, issue)) &&
            (!category.value || row.categories?.includes(category.value)) &&
            [nameOf(row), row.locationLabel, row.itemId, ...(row.categories || [])].join(" ").toLowerCase().includes(query));
        const total = catalog.items.length;
        byId("list-count").textContent = rows.length === total ? total + " 件" : rows.length + " / " + total + " 件";
        const next = rows.includes(selected) ? selected : rows[0];
        const fragment = document.createDocumentFragment();
        if (!next) fragment.append(node("p", "eo-none", "没有符合条件的装备"));
        for (const item of rows) {
            const button = makeButton("", null, "eo-item");
            button.setAttribute("aria-pressed", String(item === next));
            button.title = nameOf(item) + " · ID " + item.itemId;
            const text = node("span", "eo-item-text");
            text.append(node("strong", "rarity-" + (item.rarity ?? 0), nameOf(item)),
                node("span", "eo-sub", [item.locationLabel, enhancement(item)].filter(Boolean).join(" · ")));
            button.append(icon(item), text);
            if (restriction(item, issue)) button.append(node("span", "eo-tag", item.locked ? "锁定" : "只读"));
            else button.append(node("span", "eo-tag eo-tag-edit", "可编辑"));
            button.onclick = () => {
                list.querySelector('[aria-pressed="true"]')?.setAttribute("aria-pressed", "false");
                button.setAttribute("aria-pressed", "true");
                select(item);
            };
            buttons.set(item, button);
            fragment.append(button);
        }
        list.replaceChildren(fragment);
        select(next);
    }

    function scentSlots(scent, material) {
        const group = scent.availableMaterials.find(row => row.template === material)?.group;
        return group === 3 ? scent.synergySlots : group === 1 ? scent.normalSlots : [];
    }
    function grades(slots) {
        return slots.map(slot => slot.currentGrade > 0 ? slot.currentGrade : slot.projectedGrade);
    }
    // 草稿只包含服务端声明的可修改字段，显示名称与资源补全均不参与写入。
    function values(item) {
        const data = {};
        if (item.remodel) data.remodelStage = item.remodel.currentStage;
        if (item.changeAbility) data.changeAbilityOptions = item.changeAbility.slots.map(slot => slot.currentOption);
        if (item.mythology) data.mythologyGrades = grades(item.mythology);
        if (item.ozmaRandom) data.ozmaGrades = grades(item.ozmaRandom.slots);
        if (item.residualScent) {
            data.residualMaterial = item.residualScent.currentMaterial ?? 0;
            data.residualOptions = scentSlots(item.residualScent, data.residualMaterial)
                .map(slot => slot.currentIndex > 0 ? slot.currentIndex : slot.choices[0]?.id ?? 0);
        }
        return data;
    }
    function select(item) {
        if (item !== selected) {
            draft = item && values(item);
            selected = item;
            source.open = false;
        }
        renderEditor();
    }
    function action(label, apply) {
        return makeButton(label, () => { apply(); renderEditor(); }, "eo-shortcut");
    }
    function group(label, maximize) {
        const field = node("fieldset");
        const heading = node("div", "eo-heading");
        heading.append(node("h4", "", label));
        if (maximize) heading.append(action("最高档", maximize));
        field.append(heading);
        sections.append(field);
        return field;
    }
    function choice(field, label, options, value, change, disabled = false) {
        const row = node("label", "eo-choice");
        const input = node("select");
        input.disabled = disabled;
        for (const option of options) {
            const text = option.grade ? "[" + option.grade + "] " + option.label : option.label;
            input.add(new Option(text, option.id, false, option.id === value));
        }
        input.onchange = () => change(Number(input.value));
        row.append(node("span", "", label), input);
        field.append(row);
    }
    // 已选词条只在同组内升档。
    function highest(slot, current) {
        const match = slot.choices.find(option => option.id === current);
        return slot.choices.filter(option => !match || match.group === option.group)
            .sort((a, b) => b.tier - a.tier || b.id - a.id)[0]?.id ?? 0;
    }
    function renderRemodel(item) {
        const max = item.remodel.maxStage;
        const setStage = stage => {
            draft.remodelStage = stage;
            item.changeAbility?.slots.forEach((slot, i) => {
                if (slot.requiredRemodel > stage) draft.changeAbilityOptions[i] = 0;
            });
        };
        const box = group("智慧改造", () => setStage(max));
        choice(box, "改造阶段", Array.from({length:max + 1}, (_, id) => ({id, label:id ? "改造 +" + id : "未改造"})),
            draft.remodelStage, value => { setStage(value); renderEditor(); });
        if (max >= 6) {
            const shortcuts = node("div", "eo-shortcuts");
            for (const n of [5, 6, 7]) if (n <= max) shortcuts.append(action("改造 +" + n, () => setStage(n)));
            box.append(shortcuts);
        }
    }
    function renderChange(item) {
        const {type, slots} = item.changeAbility;
        const stage = draft.remodelStage ?? item.upgrade;
        const box = group(type === "remodel" ? "改造遴选" : "圣者遴选", () => {
            draft.changeAbilityOptions = slots.map((slot, i) =>
                slot.requiredRemodel > stage ? 0 : highest(slot, draft.changeAbilityOptions[i]));
        });
        slots.forEach((slot, i) => {
            const blocked = slot.requiredRemodel > stage;
            const label = blocked ? "改造 +" + slot.requiredRemodel + " 解锁" : "未遴选 / 清除词条";
            choice(box, "遴选槽位 " + (i + 1), [{id:0, label}, ...slot.choices],
                blocked ? 0 : draft.changeAbilityOptions[i], value => draft.changeAbilityOptions[i] = value, blocked);
        });
    }
    function renderGrades(name, slots, current) {
        const box = group(name, () => {
            slots.forEach((slot, i) => { if (slot.choices.length) current[i] = slot.choices.at(-1).id; });
        });
        slots.forEach((slot, i) => choice(box, "词条 " + (i + 1) + " · #" + (slot.optionId ?? slot.listId),
            slot.choices, current[i], value => current[i] = value));
    }
    function renderScent(scent) {
        const slots = scentSlots(scent, draft.residualMaterial);
        const box = group("希洛克武器残香", slots.length && (() => {
            draft.residualOptions = slots.map((slot, i) => highest(slot, draft.residualOptions[i]));
        }));
        const materials = scent.availableMaterials.map(row => ({
            id:row.template, label:row.name + " · " + (row.group === 3 ? "协同" : "无形") + " · #" + row.template
        }));
        choice(box, "残香类型", [{id:0, label:"无残香 / 移除残香"}, ...materials], draft.residualMaterial, value => {
            draft.residualMaterial = value;
            draft.residualOptions = scentSlots(scent, value).map((slot, i) =>
                [draft.residualOptions[i], slot.currentIndex].find(id => slot.choices.some(o => o.id === id)) ?? slot.choices[0]?.id ?? 0);
            renderEditor();
        });
        slots.forEach((slot, i) => choice(box, i ? "附加词条" : "主词条", slot.choices, draft.residualOptions[i],
            value => draft.residualOptions[i] = value));
    }
    function renderSaved(item) {
        const saved = item.savedOptions;
        const rows = [
            ["强化 / 锻造", "+" + item.upgrade + " / " + (saved.forge == null ? "—" : "+" + saved.forge)],
            ["增幅", item.amplifyType ? "类型 " + item.amplifyType + " · " + (saved.amplificationValue ?? "—") : "无"],
            ["耐久度", saved.durability ?? "—"], ["附魔 ID", saved.enchant || "无"],
            ["遴选编号", saved.option || "无"], ["待确认编号", saved.pending || "无"],
            ["残香材料 ID", saved.material || "无"], ["自定义词条原值", saved.grades]
        ];
        if (saved.mythology?.length) rows.push(["神话词条编号", saved.mythology.join(" / ")]);
        saved.seal?.forEach((x, i) => rows.push(["魔法封印 " + (i + 1), "#" + x.id + " · " + x.firstRatio + " / " + x.secondRatio]));
        const grid = node("dl", "eo-attributes");
        for (const [label, value] of rows) {
            const pair = node("div");
            pair.append(node("dt", "", label), node("dd", "", value));
            grid.append(pair);
        }
        sections.append(node("h4", "", "存档属性"), grid);
    }
    function renderEditor() {
        const item = selected;
        sections.replaceChildren();
        byId("detail-icon").replaceChildren();
        form.hidden = !item;
        source.hidden = !item?.source;
        badge.hidden = !item;
        title.className = item ? "rarity-" + (item.rarity ?? 0) : "";
        title.textContent = item ? nameOf(item) : "请选择一件装备";
        byId("detail-meta").textContent = item ?
            [item.locationLabel, "ID " + item.itemId, enhancement(item)].filter(Boolean).join(" · ") : "";
        if (item) {
            byId("detail-icon").append(icon(item));
            badge.className = restriction(item) ? "eo-tag" : "eo-tag eo-tag-edit";
            badge.textContent = restriction(item) ? item.locked ? "已锁定" : "只读" : "可编辑";
            source.querySelector("code").textContent = item.source || "";
            if (item.savedOptions) renderSaved(item);
            else {
                if (item.remodel) renderRemodel(item);
                if (item.changeAbility) renderChange(item);
                if (item.mythology) renderGrades("神话专属词条", item.mythology, draft.mythologyGrades);
                if (item.residualScent) renderScent(item.residualScent);
                if (item.ozmaRandom) renderGrades("奥兹玛融合 · " + item.ozmaRandom.sourceName, item.ozmaRandom.slots, draft.ozmaGrades);
            }
        }
        updateControls();
    }

    function showEmpty(text, stamp = null) {
        catalog = selected = draft = null;
        loadedVersion = stamp;
        body.hidden = true;
        empty.hidden = false;
        byId("empty-text").textContent = text;
        status.textContent = "";
    }
    // 切回同一角色、同一存档版本时保留现有列表与未提交选项。主动刷新和写入后直接读接口。
    function open() {
        const stamp = version(target());
        if (stamp && (loadedVersion === stamp || loading?.stamp === stamp)) return;
        read();
    }
    async function read() {
        const role = target(), id = role?.id, who = identity(role);
        const request = loading = {stamp:version(role)};
        const current = () => loading === request && who === identity(target());
        if (who !== owner) {
            catalog = selected = draft = null;
            loadedVersion = null;
            body.hidden = true;
            search.value = category.value = "";
            editable.checked = false;
        }
        updateControls();
        try {
            if (id == null) return showEmpty("请先选择一个角色。");
            empty.hidden = true;
            status.textContent = "读取中…";
            const data = await api("characters/" + id + "/equipment-options");
            if (!current()) return;
            owner = who;
            if (!data.items?.length) return showEmpty(data.refusal || "当前角色没有装备。", request.stamp);
            loadedVersion = request.stamp;
            catalog = data;
            selected = selected && data.items.find(item => key(item) === key(selected));
            draft = selected && values(selected);
            body.hidden = false;
            renderList();
            const count = pageIssue() ? 0 : data.items.filter(row => !restriction(row, "")).length;
            status.textContent = count ? count + " 件可编辑" : "只读";
            const labels = data.items.filter(row => row.savedOptions || !isName(row.name));
            if (labels.length) {
                Promise.allSettled(labels.map(async row => {
                    const info = await getItemDisplay(row.itemId);
                    if (catalog !== data || identity(target()) !== who) return;
                    if (isName(info.name)) row.name = info.name;
                    row.rarity ??= info.rarity;
                    // 图标已有独立加载逻辑，补名称时不要销毁全列表、详情选择框和焦点。
                    const button = buttons.get(row);
                    if (button) {
                        const label = button.querySelector("strong");
                        label.textContent = nameOf(row);
                        label.className = "rarity-" + (row.rarity ?? 0);
                        button.title = nameOf(row) + " · ID " + row.itemId;
                    }
                    if (row === selected) {
                        title.textContent = nameOf(row);
                        title.className = "rarity-" + (row.rarity ?? 0);
                    }
                })).then(() => {
                    if (catalog === data && search.value.trim() && identity(target()) === who) renderList();
                });
            }
        } catch (error) {
            if (current()) showEmpty(error.message);
        } finally {
            if (loading === request) {
                loading = null;
                updateControls();
            }
        }
    }

    form.addEventListener("submit", async event => {
        event.preventDefault();
        updateControls();
        if (save.disabled) return;
        const {id} = target(), item = selected;
        const data = {revision:catalog.revision, list:item.list, slot:item.slot, itemId:item.itemId, ...draft};
        if (item.instanceId) data.instanceId = item.instanceId;
        if (!data.residualMaterial || !data.residualOptions?.length) delete data.residualOptions;
        const fingerprint = JSON.stringify([id, data]);
        if (retry?.fingerprint !== fingerprint) retry = {fingerprint, requestId:crypto.randomUUID()};
        data.requestId = retry.requestId;
        saving = true;
        updateControls();
        status.textContent = "正在保存…";
        try {
            const result = await api("characters/" + id + "/equipment-options", data);
            retry = null;
            message(result.message || "已保存「" + nameOf(item) + "」的词条设置" + (result.replay ? "（重复请求已确认）" : "") + "。",
                result.readBack === false ? "warning" : "success", result.readBack === false ? "已保存，请刷新核对" : undefined);
            if (target()?.id === id) await Promise.all([read(), loadInventory()]);
        } catch (error) {
            if (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408) retry = null;
            message(error.message, "error");
            if (target()?.id === id) {
                status.textContent = error.message;
                if (["gm_revision_changed", "gm_item_changed", "gm_equipment_options_item_missing", "gm_account_online"].includes(error.reason))
                    await Promise.all([read(), loadInventory()]);
            }
        } finally {
            saving = false;
            updateControls();
        }
    });
    reset.onclick = () => { draft = values(selected); renderEditor(); };
    reload.onclick = read;
    search.oninput = category.onchange = editable.onchange = () => {
        list.scrollTop = 0;
        renderList();
    };
    document.querySelector('[data-tab="equip-options"]')?.addEventListener("click", open);
    document.addEventListener("dnf100:operation-finished", () => {
        loadedVersion = null;
        if (loading) loading.stamp = null;
    });
    document.addEventListener("dnf100:character-selected", () => {
        loadedVersion = null;
        if (loading) loading.stamp = null;
        if (!panel.hidden) read();
        else updateControls();
    });
    document.addEventListener("dnf100:state-changed", updateControls);
})();
