"use strict";
(() => {
    // Move one picker between the workspace and the original dialog. Search,
    // highlighted account and scroll positions belong to this instance only.
    const dialog = $(".arad-character-dialog");
    const aside = dialog.querySelector("aside");
    const card = aside.querySelector(".side-card");
    const search = $("#search");
    const open = $(".arad-character-open");
    const showDialog = open.onclick;
    const panel = document.createElement("div");
    panel.id = "gm-targets";
    panel.append(aside);
    dialog.append(panel);
    aside.setAttribute("aria-label", "账号与角色");
    card.innerHTML = `
        <div class="gm-target-tools">
            <strong>查找玩家</strong>
            <button type="button" class="secondary" id="gm-target-online" aria-pressed="false">只看在线</button>
            <button type="button" class="secondary" id="gm-target-collapse" aria-label="收起账号与角色">收起</button>
        </div>
        <div id="characters">
            <section aria-label="账号">
                <div class="gm-target-bar"><strong>账号</strong><span id="gm-account-count"></span></div>
                <ul id="gm-accounts"></ul>
            </section>
            <section aria-label="角色">
                <div class="gm-target-bar"><strong>角色</strong><span id="gm-character-count"></span>
                    <button type="button" class="secondary" id="gm-target-all" hidden>显示全部账号</button></div>
                <div id="gm-target-adventure" hidden></div>
                <ul id="gm-target-roles" class="account-characters" aria-label="查到的角色"></ul>
            </section>
        </div>
        <div class="gm-target-notice" hidden>
            <span role="status"></span><button type="button">定位</button>
        </div>`;
    $("#characters").before(search);
    search.type = "search";
    search.placeholder = "账号 / 角色名 / UID，多个用空格或逗号隔开";
    search.title = "一次查多人：用空格、逗号或换行隔开，例如 小明 小红 UID:12";
    search.setAttribute("aria-label", "搜索账号、角色、UID 或 CID，可一次查多个");
    // 从表格里复制的一列名字也能直接粘贴。
    search.onpaste = event => {
        const text = event.clipboardData.getData("text");
        if (!/[\r\n\t]/.test(text)) return;
        event.preventDefault();
        search.setRangeText(text.trim().split(/\s+/).join(" "), search.selectionStart, search.selectionEnd, "end");
        render(true);
    };
    const accounts = $("#gm-accounts");
    const characters = $("#gm-target-roles");
    const onlineOnly = $("#gm-target-online");
    const showAll = $("#gm-target-all");
    const adventure = $("#gm-target-adventure");
    const notice = $("#gm-targets .gm-target-notice");
    const collapse = $("#gm-target-collapse");
    let pinned = false;
    let previewId, lastTargetId;

    function sync(next) {
        if (pinned === next) return;
        pinned = next;
        if (pinned) {
            if (dialog.open) dialog.close();
            $("#workspace").prepend(panel);
            revealSelection();
        } else {
            dialog.append(panel);
        }
    }
    open.onclick = () => {
        if (!pinned) {
            showDialog();
            if (dialog.open) revealSelection();
            return;
        }
        search.focus();
        search.select();
    };
    collapse.onclick = () => window.GmLayout.collapseTargets();

    function node(tag, text, className) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        el.textContent = text;
        return el;
    }
    // “UID 12”“CID:34” 中间允许有空格，其余按空格、逗号、分号拆成多个条件，符合任意一个就算查到。
    function terms() {
        return search.value.trim().toLowerCase().replace(/\b(uid|cid)\s*[:：=\s]\s*(?=\d)/g, "$1:").split(/[\s,，;；、]+/).filter(Boolean);
    }
    function groups() {
        const wanted = terms(), only = onlineOnly.getAttribute("aria-pressed") === "true";
        const hit = item => !wanted.length || wanted.some(term => gmCharacterMatches(item, term));
        const map = new Map();
        function ensure(item) {
            const id = item.accountId;
            if (!map.has(id)) map.set(id, {id, account: item, all: [], visible: [], online: false});
            return map.get(id);
        }
        for (const account of accountInfo.values()) ensure(account);
        for (const role of rows) {
            const group = ensure(role);
            group.all.push(role);
            group.online ||= role.online === true;
            if ((!only || role.online === true) && hit(role)) group.visible.push(role);
        }
        const visible = [...map.values()].filter(group => group.all.length ? group.visible.length > 0 : !only && hit(group.account));
        visible.sort((a, b) => b.online - a.online);
        $("#gm-account-count").textContent = `${visible.length} 个 · 在线 ${visible.filter(group => group.online).length}`;
        return visible;
    }
    // 每行只留：在线点、名字、一项说明；其余信息在鼠标提示里。
    function entry(list, className, name, online, meta, title, active) {
        const li = document.createElement("li");
        const button = document.createElement("button");
        button.type = "button";
        button.className = className;
        button.classList.toggle("active", active);
        button.setAttribute("aria-pressed", String(active));
        const state = node("i", "", "gm-target-state");
        state.classList.toggle("online", online);
        state.setAttribute("role", "img");
        state.setAttribute("aria-label", online ? "在线" : "离线");
        button.append(state, node("span", name, "gm-target-name"), node("small", meta, "gm-target-meta"));
        button.title = [name, online ? "在线" : "离线", ...title].filter(Boolean).join(" · ");
        li.append(button);
        list.append(li);
        return button;
    }
    function renderAdventure(group) {
        adventure.replaceChildren();
        const info = group?.account.adventure;
        const supported = window.GmCapabilities?.implemented?.("adventure.view") === true;
        adventure.hidden = !group?.all.length || (!info?.name && !supported);
        if (adventure.hidden) return;
        const label = info?.name ? "冒险团 " + info.name + " · Lv." + (info.level ?? "—") : "冒险团";
        const link = node(supported ? "button" : "span", label + (supported ? " ↗" : ""), "account-adventure");
        link.title = label;
        if (supported) {
            link.type = "button";
            link.dataset.adventureAccount = String(group.id);
        }
        adventure.append(link);
    }
    function renderRoles(list) {
        const shown = previewId == null ? list : list.filter(group => group.id === previewId);
        const visible = shown.flatMap(group => group.visible);
        $("#gm-character-count").textContent = visible.length + " 个";
        showAll.hidden = previewId == null;
        renderAdventure(shown.length === 1 ? shown[0] : null);
        characters.replaceChildren();
        const locked = busy || !!window.GmOperationActivity?.pending();
        for (const role of visible) {
            const button = entry(characters, "gm-target-role", role.name, role.online === true,
                "Lv." + role.level + (shown.length > 1 ? " · " + (role.accountName || role.accountId) : " " + characterJob(role)),
                ["Lv." + role.level + " " + characterJob(role), role.accountName, gmIdentityText(role)], role.id === selected?.id);
            button.disabled = locked;
            button.onclick = () => select(role);
        }
        if (!visible.length) {
            characters.append(node("li", shown.length ? "此账号暂无角色" : "没有匹配的角色", "account-empty"));
        }
        // Browsing another account or filtering must never change the recipient.
        notice.hidden = !selected || visible.some(role => role.id === selected.id);
        notice.firstElementChild.textContent = notice.hidden ? "" : "当前目标仍为：" + selected.name;
    }
    function render(reset = false) {
        const changed = lastTargetId !== selected?.id;
        lastTargetId = selected?.id;
        const list = groups();
        if (!list.some(group => group.id === previewId)) previewId = null;
        const oldAccountScroll = accounts.scrollTop;
        const oldRoleScroll = characters.scrollTop;
        const focused = document.activeElement?.closest(".gm-target-account, .gm-target-role");
        const focusTitle = focused?.title, focusList = focused?.closest("ul");
        accounts.replaceChildren();
        for (const group of list) {
            const user = group.account;
            const uid = user.uid ?? group.all[0]?.uid;
            const button = entry(accounts, "gm-target-account", user.accountName || group.id, group.online,
                group.all.length + " 个角色", [uid == null ? "本地账号" : "UID " + uid], group.id === previewId);
            button.setAttribute("aria-controls", "gm-target-roles");
            // 再点一次取消，回到查到的全部账号。
            button.onclick = () => {
                previewId = previewId === group.id ? null : group.id;
                render();
                characters.scrollTop = 0;
            };
        }
        if (!list.length) accounts.append(node("li", rows.length || accountInfo.size ? "没有匹配的账号" : "暂无账号", "account-empty"));
        renderRoles(list);
        accounts.scrollTop = reset ? 0 : oldAccountScroll;
        characters.scrollTop = reset ? 0 : oldRoleScroll;
        if (focusList) [...focusList.querySelectorAll("button")].find(button => button.title === focusTitle)?.focus({preventScroll: true});
        if (reset || changed) revealSelection();
    }
    function revealSelection() {
        for (const list of [accounts, characters]) {
            list.querySelector(".active")?.scrollIntoView({block: "nearest"});
        }
    }
    function reset() {
        search.value = "";
        onlineOnly.setAttribute("aria-pressed", "false");
        previewId = null;
        render(true);
        search.focus();
    }
    notice.querySelector("button").onclick = reset;
    showAll.onclick = () => { previewId = null; render(); };
    onlineOnly.onclick = () => {
        onlineOnly.setAttribute("aria-pressed", String(onlineOnly.getAttribute("aria-pressed") !== "true"));
        render(true);
    };
    search.oninput = () => { previewId = null; render(true); };

    // 上线、下线、创号、升级后自动更新名单；不重读邮件和背包，也不改当前目标。
    let known = "";
    const stamp = list => JSON.stringify(list.map(role => [role.id, role.name, role.level, role.online, role.accountId, role.uid, role.cid]));
    const people = window.GmPolling.create(async () => {
        if (busy || window.GmOperationActivity?.pending() || !window.GmLastStatus?.configured) return;
        const before = rows, fresh = await api("characters");
        if (rows !== before || busy) return;
        known = stamp(rows);
        if (stamp(fresh) === known) return;
        try { accountInfo = new Map((await api("accounts")).map(account => [account.accountId, account])); } catch { }
        if (rows !== before || busy) return;
        const old = new Map(before.map(role => [role.id, role]));
        rows = fresh.map(role => old.has(role.id) ? Object.assign(old.get(role.id), role) : role);
        if (selected) selected.accountPlaying = accountOnline(selected);
        list();
        lock();
        if (fresh.some(role => !old.has(role.id))) loadCharacterProfessions(rows);
    }, {interval: 3000, maxInterval: 15000});
    window.GmTargets = {sync, render, refresh: people.refresh};
    render();
})();
