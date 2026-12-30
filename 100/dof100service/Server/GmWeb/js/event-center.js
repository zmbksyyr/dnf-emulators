"use strict";
(() => {
    const panel = document.querySelector('[data-panel="event-center"]');
    if (!panel) return;
    const {el, button, grid, status, pager, drawer} = GmUI;
    const {select, local, onOpen} = GmPages;
    const field = key => document.getElementById("ec-" + key);
    const note = field("status"), refresh = field("reload"), restore = field("restore-defaults");
    const search = field("search"), group = field("group"), list = field("activity-list");
    const fatigue = field("pcroom-fatigue"), saveTier = field("pcroom-save");
    const progress = field("pcroom-progress"), level = field("pcroom-badge");
    const tiers = field("pcroom-tiers"), tier = select("特权档位", []);
    const account = () => window.DNF100GMContext.getCharacter()?.accountId ?? null;
    const modes = [["default","沿用默认"],["on","强制开启"],["off","强制关闭"],["scheduled","定时"]];
    const state = select("活动状态", [["","全部状态"],["on","已开启"],["off","已关闭"],["scheduled","定时"]]);
    const editor = drawer("活动设置");
    editor.body.classList.add("ev-editor");
    let data, loading = false, saving = false, version = 0, offset = 0;

    const actionButtons = [];
    const activityTable = grid(["活动名称","活动 ID","分组","模式","状态","操作"], "ev-activities");
    activityTable.dataset.cards = "";
    activityTable.dataset.widths = "50|auto|96|156|110|94|148";
    activityTable.setAttribute("aria-label", "活动开关");
    list.append(activityTable);
    const bulk = GmUI.bulkSwitch({
        host:list, label:"活动", key:row => row.eventId, name:row => row.name,
        warning:rows => rows.some(row => row.mode === "scheduled") ? "所选活动中的定时规则将被替换。" : "",
        apply:setEnabled
    });
    const pages = pager(list, {label:"活动", size:10, onPage:start => { offset = start; renderActivities(); }});
    search.placeholder = "搜索名称或 ID";
    search.setAttribute("aria-label","搜索活动名称或 ID");
    search.closest(".ec-filter-bar").classList.add("gm-tools");
    group.after(state);
    restore.textContent = "恢复默认";
    restore.title = "恢复全部活动的默认设置";
    refresh.textContent = "刷新";
    saveTier.textContent = "保存设置";
    const tierHelp = el("span", "hint");
    tiers.removeAttribute("role");
    tiers.replaceChildren(label("网吧档位", tier), tierHelp);
    fatigue.dataset.noSlider = "";
    fatigue.closest("label").firstChild.textContent = "每日额外疲劳上限";
    function label(text, input) {
        const wrapper = el("label","ev-field",text);
        wrapper.append(input);
        return wrapper;
    }
    function sync() {
        const blocked = loading || saving || !data;
        bulk.lock(blocked);
        refresh.disabled = loading || saving;
        restore.disabled = saveTier.disabled = tier.disabled = fatigue.disabled = blocked;
        actionButtons.forEach(b => b.disabled = blocked);
        panel.querySelectorAll("[data-pcroom-reset]").forEach(b => {
            b.disabled = blocked || !data.pcRoom.accountProgress;
        });
    }
    function tierDescription() {
        const option = data.pcRoom.tiers.find(row => String(row.tier) === tier.value);
        tierHelp.textContent = option.summary;
        tierHelp.title = option.tier ? "契约 " + option.premiumType + " · BUFF " + option.buffIndex : "";
    }
    tier.onchange = tierDescription;
    function renderRoom() {
        const room = data.pcRoom;
        tier.replaceChildren(...room.tiers.map(t => new Option(t.name, t.tier)));
        tier.value = String(room.tier);
        tierDescription();
        fatigue.value = room.fatigueBonus ?? 0;
        fatigue.max = room.maximumFatigueBonus ?? 156;
        level.textContent = room.tierName;
        level.dataset.state = room.tier ? "active" : "off";
        const row = room.accountProgress;
        progress.hidden = !row;
        if (!row) return;
        const count = mask => (Number(mask || 0).toString(2).match(/1/g) || []).length;
        const stats = el("dl","ev-stats");
        for (const [title,value] of [
            ["今日在线",Math.floor(row.onlineSeconds / 60) + " 分钟"],
            ["QQ 在线礼盒",row.reachedQqStages + "/6 档 · 已领 " + count(row.qqClaimedMask)],
            ["每日时间点","已领 " + count(row.timePointDailyClaimedMask) + "/4"],
            ["周期累计",row.timePointPeriodProgress + " 步 · 已领 " + count(row.timePointPeriodClaimedMask) + "/4"],
            ["登录礼盒",row.loginRewardClaimedToday ? "已领" : "未领"],
            ["传说租赁",row.legendaryRentalClaimedToday ? "已领" : "未领"],
            ["三期 12 件租赁",row.rent3thClaimedToday ? "已租" : "未租"]
        ]) {
            const cell = el("div");
            cell.append(el("dt","",title),el("dd","",value));
            stats.append(cell);
        }
        const online = data.accountOnline == null ? "" : data.accountOnline ? " · 在线" : " · 离线";
        field("pcroom-progress-text").replaceChildren(el("strong","","账号 " + row.accountId + online + " · " + row.dayKey),stats);
    }

    function renderActivities() {
        if (!data) return;
        const query = search.value.trim().toLowerCase();
        const results = data.activities.filter(row =>
            (!group.value || row.group === group.value) &&
            (!state.value || (state.value === "scheduled" ? row.mode === "scheduled" : row.effectiveEnabled === (state.value === "on"))) &&
            [row.name,row.defaultName,row.description,row.eventId].join(" ").toLowerCase().includes(query));
        offset = Math.min(offset, Math.max(0, Math.ceil(results.length / pages.size) - 1) * pages.size);
        const pageRows = results.slice(offset, offset + pages.size);
        bulk.begin(results, pageRows);
        pages.update(results.length,offset);
        actionButtons.length = 0;
        GmUI.setRows(activityTable,pageRows.map(row=>{
            const active = row.effectiveEnabled;
            const name = el("label","ev-activity-name");
            name.append(bulk.checkbox(row),el("strong","",row.name));
            name.title = row.description;
            const mode = el("span","",modes.find(([key]) => key === row.mode)[1]);
            if (row.mode === "scheduled") mode.title = local(row.startUnix*1000) + " 至 " + local(row.endUnix*1000);
            const toggle = button(active ? "关闭" : "开启", () => setEnabled([row], !active),"secondary ev-toggle");
            toggle.dataset.enabled = String(active);
            const settings = button("设置", () => edit(row));
            actionButtons.push(toggle,settings);
            return {dataset:{eventId:row.eventId},cells:[name,row.eventId,row.group,mode,
                status(active ? "已开启" : "已关闭",active ? "success" : "muted"),
                {className:"ev-actions",content:[toggle,settings]}]};
        }),"没有匹配的活动");

        sync();
    }
    search.oninput = group.onchange = state.onchange = () => {offset = 0; renderActivities();};

    function edit(row) {
        const form = el("form","ev-form"), mode = select("活动模式",modes);
        mode.value = row.mode;
        form.append(el("p","hint",row.description),label("活动模式",mode));
        const schedule = el("div","ev-schedule"), start = el("input"), end = el("input");
        start.type = end.type = "datetime-local";
        start.value = local((row.startUnix || data.nowUnix)*1000);
        end.value = local((row.endUnix || data.nowUnix + 7*86400)*1000);
        schedule.append(label("开始时间",start),label("结束时间",end));
        mode.onchange = () => { schedule.hidden = mode.value !== "scheduled"; };
        mode.onchange();
        form.append(schedule);
        const title = el("input"), visible = el("input");
        title.type = "text";
        title.maxLength = 32;
        title.placeholder = row.defaultName;
        title.value = row.customTitle || "";
        visible.type = "checkbox";
        visible.checked = row.showInCalendar !== false;
        if (row.hasCalendarDetail) {
            const calendar = el("label","ev-check");
            calendar.append(visible,"显示在活动日历");
            form.append(label("日历标题",title),calendar);
        }
        const details = el("details","vs-details");
        details.append(el("summary","","活动资料"),el("p","","原名 " + row.defaultName +
            " · 默认" + (row.defaultEnabled ? "开启" : "关闭")),
            el("p","","协议 " + row.protocolSummary),el("p","","PVF " + row.pvfSource));
        form.append(details);
        if (row.accountProgressSummary) form.append(el("p","hint","账号 " + data.accountId + " · " + row.accountProgressSummary));
        if (row.resettable && data.accountId != null) {
            form.append(button("重置账号进度",() => reset("activities",{eventId:row.eventId},row.defaultName),"danger"));
        }
        const feedback = el("p","ev-feedback");
        feedback.setAttribute("role","alert");
        form.append(feedback);
        const submit = button("保存设置",() => form.requestSubmit(),"primary");
        form.onsubmit = async event => {
            event.preventDefault();
            const timed = mode.value === "scheduled";
            const startUnix = timed ? Date.parse(start.value)/1000 : null;
            const endUnix = timed ? Date.parse(end.value)/1000 : null;
            if (timed && !(startUnix > 0 && endUnix > startUnix)) {
                feedback.textContent = "结束时间必须晚于开始时间。";
                return;
            }
            await change([{eventId:row.eventId,mode:mode.value,startUnix,endUnix,
                customTitle:title.value.trim() || null,showInCalendar:row.hasCalendarDetail ? visible.checked : null}]);
        };
        editor.body.replaceChildren(form);
        editor.footer.replaceChildren(button("取消",() => editor.close()),submit);
        editor.open(row.name + " · " + row.eventId);
    }
    function display(reply) {
        data = reply;
        const chosen = group.value;
        group.replaceChildren(new Option("全部分组",""),...[...new Set(data.activities.map(row=>row.group))].map(name=>new Option(name,name)));
        if ([...group.options].some(option=>option.value===chosen)) group.value = chosen;
        renderRoom();
        renderActivities();
        note.textContent = data.activities.length + " 项活动 · v" + data.configVersion;
    }
    async function load() {
        const ticket = ++version, id = account();
        if (editor.dialog.open) editor.close();
        loading = true;
        bulk.clear();
        note.textContent = "读取中…";
        sync();
        try {
            const reply = await api(id == null ? "event-center" : "event-center?accountId=" + encodeURIComponent(id));
            if (ticket === version) display(reply);
        } catch (error) {
            if (ticket !== version) return;
            data = null;
            note.textContent = error.message;
            actionButtons.length = 0;
            GmUI.setRows(activityTable,[],error.message);
            bulk.begin([],[]);
            pages.update(0,0);
            progress.hidden = true;
        } finally {
            if (ticket === version) { loading = false; sync(); }
        }
    }
    async function write(path, body) {
        if (!data || saving || loading) return false;
        const ticket = version;
        saving = true;
        sync();
        editor.footer.inert = editor.body.inert = true;
        try {
            const result = await api("event-center/" + path,body);
            if (editor.dialog.open) editor.close();
            if (body.restoreDefaults) bulk.clear();
            message(result.message || "设置已保存。");
            if (ticket !== version || path.endsWith("/reset")) await load();
            else display(result);
            return true;
        } catch (error) {
            if (error.reason === "gm_revision_changed") {
                message("配置已在别处修改，已重新读取。","error");
                await load();
            } else {
                const feedback = editor.body.querySelector(".ev-feedback");
                if (editor.dialog.open && feedback) feedback.textContent = error.message;
                message(error.message,"error");
            }
            return false;
        } finally {
            saving = false;
            editor.footer.inert = editor.body.inert = false;
            sync();
        }
    }
    function change(items, restoreDefaults = false) {
        return write("activities",{revision:data.revision,restoreDefaults,items,accountId:data.accountId});
    }
    function setEnabled(rows, enabled) {
        if (!data || loading || saving || !rows.length) return false;
        // 默认或定时模式即使当前已生效，也要按用户选择切换为固定模式。
        return change(rows.map(row => ({
            eventId:row.eventId, mode:enabled ? "on" : "off",
            customTitle:row.customTitle ?? null, showInCalendar:row.showInCalendar ?? null
        })));
    }
    async function reset(path, values, name) {
        const id = data.accountId;
        if (id != null && await GmUI.confirm("确认重置账号 " + id + " 的「" + name + "」进度？"))
            return write(path + "/reset",{accountId:id,...values});
    }
    saveTier.onclick = () => {
        if (!fatigue.reportValidity()) return;
        return write("pc-room",{revision:data.revision,tier:Number(tier.value),fatigueBonus:Number(fatigue.value),accountId:data.accountId});
    };
    panel.querySelectorAll("[data-pcroom-reset]").forEach(b => {
        b.onclick = () => reset("pc-room",{scope:b.dataset.pcroomReset},b.textContent.replace(/^重置/,""));
    });
    restore.onclick = async () => {
        const snapshot = data;
        if (await GmUI.confirm("确认恢复全部 " + data.activities.length + " 项活动的默认设置？网吧特权保持不变。") && snapshot === data)
            change(null,true);
    };
    refresh.onclick = load;
    onOpen("event-center",load);
    document.addEventListener("dnf100:character-selected",() => { if (!panel.hidden) load(); });
    sync();
})();
