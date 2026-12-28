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
            <strong title="右键账号或角色可打开管理菜单">查找玩家</strong>
            <button type="button" class="secondary" id="gm-target-online" aria-pressed="false">只看在线</button>
            <button type="button" class="secondary" id="gm-target-collapse" aria-label="收起账号与角色">收起</button>
        </div>
        <div id="characters">
            <section aria-label="账号">
                <div class="gm-target-bar"><button type="button" class="gm-section-toggle" aria-expanded="true" aria-controls="gm-accounts">账号</button><span id="gm-account-count"></span></div>
                <div class="gm-target-head"><span>状态</span><span>账号名</span><span>UID</span><span>角色数</span></div>
                <ul id="gm-accounts"></ul>
            </section>
            <div id="gm-target-divider" role="separator" tabindex="0" aria-orientation="horizontal"
                aria-label="调整账号和角色区域" title="拖动或按上下键调整，双击自动分配"></div>
            <section aria-label="角色">
                <div class="gm-target-bar"><button type="button" class="gm-section-toggle" aria-expanded="true" aria-controls="gm-target-roles">角色</button><span id="gm-character-count"></span>
                    <button type="button" class="secondary" id="gm-target-all" hidden>显示全部账号</button></div>
                <div id="gm-target-adventure" hidden></div>
                <div class="gm-target-head"><span>头像</span><span>角色名</span><span>CID</span><span>等级</span><span id="gm-target-caption">账号</span></div>
                <ul id="gm-target-roles" class="account-characters" aria-label="查到的角色"></ul>
            </section>
        </div>
        <div class="gm-target-notice" hidden>
            <span role="status"></span><button type="button">定位</button>
        </div>`;
    $("#characters").before(search);
    search.type = "search";
    search.placeholder = "账号 / 角色 / UID / CID  ·  Alt+K";
    search.title = "Alt+K 查找玩家。多人用空格、逗号或换行隔开，例如 小明 小红 UID:12";
    search.setAttribute("aria-keyshortcuts", "Alt+K");
    search.setAttribute("aria-label", "搜索账号、角色、UID 或 CID，可一次查多个");
    // 从表格里复制的一列名字也能直接粘贴。
    search.onpaste = event => {
        const text = event.clipboardData.getData("text");
        if (!/[\r\n\t]/.test(text)) return;
        event.preventDefault();
        search.setRangeText(text.trim().split(/\s+/).join(" "), search.selectionStart, search.selectionEnd, "end");
        filterPlayers();
    };
    const accounts = $("#gm-accounts");
    const characters = $("#gm-target-roles");
    const onlineOnly = $("#gm-target-online");
    const showAll = $("#gm-target-all");
    const adventure = $("#gm-target-adventure");
    const notice = $("#gm-targets .gm-target-notice");
    const collapse = $("#gm-target-collapse");
    const split = $("#characters"), divider = $("#gm-target-divider");
    const accountBlock = accounts.parentElement, roleBlock = characters.parentElement;
    let share = 0;
    try { share = Number(localStorage.getItem("gm-layout-account-share")); } catch {}
    function applyShare(value) {
        share = value ? Math.max(15, Math.min(75, Math.round(value))) : 0;
        if (share) split.style.setProperty("--account-height", share + "%");
        else split.style.removeProperty("--account-height");
        divider.setAttribute("aria-valuemin", "15");
        divider.setAttribute("aria-valuemax", "75");
        divider.setAttribute("aria-valuenow", String(share || 48));
    }
    function saveShare() {
        try { localStorage.setItem("gm-layout-account-share", String(share)); } catch {}
    }
    applyShare(share);
    divider.onpointerdown = event => {
        if (!event.button) divider.setPointerCapture(event.pointerId);
    };
    divider.onpointermove = event => {
        if (divider.hasPointerCapture(event.pointerId))
            applyShare((event.clientY - split.getBoundingClientRect().top) * 100 / split.clientHeight);
    };
    divider.onlostpointercapture = saveShare;
    divider.ondblclick = () => { applyShare(0); saveShare(); };
    divider.onkeydown = event => {
        if (!["ArrowUp", "ArrowDown"].includes(event.key)) return;
        event.preventDefault();
        applyShare(accountBlock.offsetHeight * 100 / split.clientHeight + (event.key === "ArrowUp" ? -5 : 5));
        saveShare();
    };
    function fold(block, closed) {
        block.classList.toggle("is-folded", closed);
        block.querySelector(".gm-section-toggle").setAttribute("aria-expanded", String(!closed));
        divider.hidden = !!split.querySelector(".is-folded");
    }
    for (const block of [accountBlock, roleBlock]) {
        block.querySelector(".gm-section-toggle").onclick = () => {
            const closed = !block.classList.contains("is-folded");
            if (closed) fold(block === roleBlock ? accountBlock : roleBlock, false);
            fold(block, closed);
        };
    }
    let pinned = false;
    let previewId, lastTargetId, renderedRows;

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
        if (!pinned && !dialog.open) showDialog();
        if (!pinned && !dialog.open) return;
        if (dialog.open) revealSelection();
        search.focus();
        search.select();
    };
    document.addEventListener("keydown", event => {
        if (event.defaultPrevented || event.isComposing || !event.altKey || event.ctrlKey ||
            event.metaKey || event.shiftKey || event.code !== "KeyK" || open.disabled ||
            document.querySelector("dialog[open]:not(.arad-character-dialog), #mail-overlay:not(.hidden)")) return;
        event.preventDefault();
        if (!event.repeat) open.click();
    });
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
        const hit = item => !wanted.length || wanted.some(term => GmTarget.matches(item, term));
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
    // 按稳定 ID 复用行；改变选中项、在线状态时不拆掉整列。
    function renderEntries(list, type, models, emptyText) {
        const old = new Map([...list.children].map(li => [li.dataset.key, li]));
        let cursor = list.firstElementChild;
        for (const [index, model] of models.entries()) {
            const key = String(model.id);
            let li = old.get(key);
            if (!li) {
                li = document.createElement("li");
                li.dataset.key = key;
                li.innerHTML = '<button type="button" class="gm-target-' + type + '" aria-haspopup="menu">' +
                    '<small class="gm-target-no"></small><i class="gm-target-state am-state" role="img"></i>' +
                    '<span class="gm-target-name"><span class="gm-target-name-text"></span><small class="gm-target-caption"></small></span>' +
                    '<small class="gm-target-id"></small><small class="gm-target-meta"></small></button>';
            }
            old.delete(key);
            const button = li.firstElementChild;
            const [number, state, nameWrap, idBadge, meta] = button.children;
            if (model.role) {
                number.style.backgroundPosition = portraitPosition(model.role);
                nameWrap.lastElementChild.textContent = model.caption;
            }
            const name = nameWrap.firstElementChild;
            if (number.textContent !== String(index + 1)) number.textContent = index + 1;
            if (name.textContent !== String(model.name)) name.textContent = model.name;
            if (idBadge.textContent !== String(model.idText || "")) idBadge.textContent = model.idText || "";
            if (meta.textContent !== model.meta) meta.textContent = model.meta;
            const status = model.online ? "在线" : "离线";
            if (state.getAttribute("aria-label") !== status) {
                state.setAttribute("aria-label", status);
                state.classList.toggle("online", model.online);
            }
            if (button.getAttribute("aria-pressed") !== String(model.active)) {
                button.classList.toggle("active", model.active);
                button.setAttribute("aria-pressed", String(model.active));
            }
            const title = [model.name, status, ...model.title, "右键管理"].filter(Boolean).join(" · ");
            if (button.title !== title) button.title = title;
            if (button.disabled !== !!model.disabled) button.disabled = !!model.disabled;
            button.onclick = model.click;
            button.oncontextmenu = event => contextMenu(event, model.account, model.role);
            if (li !== cursor) list.insertBefore(li, cursor);
            cursor = li.nextElementSibling;
        }
        for (const li of old.values()) li.remove();
        if (!models.length) list.append(node("li", emptyText, "account-empty"));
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
    // character_icon.img 按转职排列。未转职时用同职业首帧，刃影单独追加在末尾。
    const fighters=["气功师","散打","街霸","柔道家"];
    const gunners=["漫游枪手","枪炮师","机械师","弹药专家"];
    const portraits=[
        [0,"剑魂","鬼泣","狂战士","阿修罗","剑影"], [13,...fighters], [17,...gunners],
        [30,"元素师","召唤师","战斗法师","魔道学者","小魔女"], [35,"圣骑士","蓝拳圣使","驱魔师","复仇者"],
        [21,...gunners], [43,"刺客","死灵术士","忍者","影舞者"], [9,...fighters],
        [25,"元素爆破师","冰结师","血法师","逐风者","次元行者"], [60,"黑暗武士"], [59,"缔造者"],
        [5,"驭剑士","暗殿骑士","契魔者","流浪武士"], [47,"精灵骑士","混沌魔灵","帕拉丁","龙骑士"],
        [51,"征战者","决战者","狩猎者","暗枪士"], [39,"圣骑士","异端审判者","巫女","诱魔者"],
        [55,"暗刃","特工","战线佣兵","源能专家"]
    ];
    function portraitPosition({classId,professionName}) {
        const group=portraits[classId];
        const frame=professionName==="刃影" ? 61 : group[0]+Math.max(0,group.indexOf(professionName)-1);
        return (frame%8)*100/7+"% "+Math.floor(frame/8)*100/7+"%";
    }
    function renderRoles(list) {
        const shown = previewId == null ? list : list.filter(group => group.id === previewId);
        const visible = shown.flatMap(group => group.visible);
        $("#gm-character-count").textContent = visible.length + " 个";
        showAll.hidden = previewId == null;
        $("#gm-target-caption").textContent = shown.length > 1 ? "账号" : "职业";
        renderAdventure(shown.length === 1 ? shown[0] : null);
        const locked = busy || !!window.GmOperationActivity?.pending();
        renderEntries(characters, "role", visible.map(role => ({
            id:role.id, name:role.name, online:role.online === true,
            idText:role.cid == null || role.cid === "" ? "未映射" : role.cid,
            meta:"Lv."+role.level, caption:shown.length > 1 ? role.accountName || role.accountId : characterJob(role),
            title:["Lv." + role.level + " " + characterJob(role), role.accountName, GmTarget.display(role)],
            active:role.id === selected?.id, disabled:locked, click:() => select(role), role,
            account:accountInfo.get(role.accountId) || role
        })), shown.length ? "此账号暂无角色" : "没有匹配的角色");
        // Browsing another account or filtering must never change the recipient.
        updateNotice(visible.some(role => role.id === selected?.id));
    }
    function updateNotice(visible) {
        notice.hidden = !selected || visible;
        notice.firstElementChild.textContent = notice.hidden ? "" : "当前目标仍为：" + selected.name;
    }
    function render(reset = false) {
        const changed = lastTargetId !== selected?.id;
        lastTargetId = selected?.id;
        // 仅切换角色时不重建分组、标题和整列事件。名单刷新会换成新的 rows。
        if (changed && !reset && renderedRows === rows) {
            const previous = characters.querySelector(".active");
            const next = selected && characters.querySelector('li[data-key="' + CSS.escape(String(selected.id)) + '"] > button');
            previous?.classList.remove("active");
            previous?.setAttribute("aria-pressed", "false");
            next?.classList.add("active");
            next?.setAttribute("aria-pressed", "true");
            updateNotice(!!next);
            revealSelection();
            return;
        }
        renderedRows = rows;
        const list = groups();
        if (!list.some(group => group.id === previewId)) previewId = null;
        const oldAccountScroll = accounts.scrollTop;
        const oldRoleScroll = characters.scrollTop;
        const focused = document.activeElement?.closest(".gm-target-account, .gm-target-role");
        renderEntries(accounts, "account", list.map(group => {
            const user = group.account;
            const uid = user.uid ?? group.all[0]?.uid;
            return {id:group.id, name:user.accountName || group.id, online:group.online, account:user,
                idText:uid ?? "—",
                meta:String(group.all.length), title:[uid == null ? "本地账号" : "UID " + uid,group.all.length + " 个角色"],
                active:group.id === previewId, click:() => {
                previewId = previewId === group.id ? null : group.id;
                fold(roleBlock, false);
                render();
                characters.scrollTop = 0;
            }};
        }), rows.length || accountInfo.size ? "没有匹配的账号" : "暂无账号");
        renderRoles(list);
        accounts.scrollTop = reset ? 0 : oldAccountScroll;
        characters.scrollTop = reset ? 0 : oldRoleScroll;
        if (focused?.isConnected && focused !== document.activeElement) focused.focus({preventScroll:true});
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
    function filterPlayers() {
        previewId = null;
        render(true);
    }
    search.oninput = event => { if (!event.isComposing) filterPlayers(); };
    search.oncompositionend = filterPlayers;


    async function copy(value, label) {
        const text = String(value);
        try {
            await navigator.clipboard.writeText(text);
        } catch {
            const input = node("textarea", text);
            input.style.position = "fixed";
            (dialog.open ? dialog : document.body).append(input);
            input.select();
            let ok = false;
            try { ok = document.execCommand("copy"); } finally { input.remove(); }
            if (!ok) { message("剪贴板不可用，请手动复制。", "warning"); return; }
        }
        message("已复制" + label + "。");
    }
    const menu = document.createElement("div");
    menu.id = "gm-target-menu";
    menu.setAttribute("role", "menu");
    function dismiss() { menu.remove(); }
    document.addEventListener("pointerdown", e => { if (!menu.contains(e.target)) dismiss(); }, true);
    window.addEventListener("resize", dismiss);
    dialog.addEventListener("close", dismiss);
    function contextMenu(event, account, role = null) {
        event.preventDefault();
        const trigger = event.currentTarget;
        const label = account.accountName || String(account.accountId);
        menu.replaceChildren(node("strong", role ? role.name + " · " + label : label));
        menu.setAttribute("aria-label", role ? "角色管理" : "账号管理");
        const locked = busy || !!window.GmOperationActivity?.pending();
        function option(text, run, disabled = false) {
            const item = node("button", text);
            item.type = "button";
            item.setAttribute("role", "menuitem");
            item.disabled = disabled;
            item.onclick = async () => {
                dismiss();
                try { await run(); }
                catch (error) { message(error.message, "error"); }
            };
            menu.append(item);
        }
        function target(run) {
            return () => {
                if (busy || window.GmOperationActivity?.pending()) return message("请等待当前操作完成。", "warning");
                if (dialog.open) dialog.close();
                if (role && role.id !== selected?.id) select(role);
                return run();
            };
        }
        function transfer(text, action) {
            if (window.GmCopy?.active) return;
            option(text, target(() => window.GmTransfer.open(action, account, role)), locked || !window.GmTransfer?.open);
        }
        if (role) {
            option("复制角色名", () => copy(role.name, "角色名"));
            option("复制角色 ID", () => copy(role.id, "角色 ID"));
            if (role.cid != null) option("复制 CID", () => copy(role.cid, "CID"));
        }
        option(role ? "复制所属账号" : "复制账号", () => copy(label, "账号"));
        option(account.uid == null ? "复制本地账号 ID" : "复制账号 UID", () => copy(account.uid ?? account.accountId, "账号编号"));
        menu.append(node("hr", ""));
        if (!role) {
            transfer("修改账号", "rename");
            transfer("修改密码", "password");
            transfer("克隆账号", "clone");
        }
        transfer(role ? "导出角色" : "导出全部角色", "export");
        transfer(role ? "导入 / 覆盖该角色" : "导入为新角色", "import");
        if (role) {
            menu.append(node("hr", ""));
            for (const [tab, text] of [["overview","角色总览"],["cargo","仓库与金库"],["mail","邮件记录"]])
                option(text, target(() => $('.tool-navigation [data-tab="' + tab + '"]').click()), locked);
        } else option("刷新账号列表", () => people.refresh(), locked);
        menu.onkeydown = e => {
            if (e.key === "Escape") {
                e.preventDefault(); dismiss(); trigger.focus({preventScroll:true});
            }
            if (["ArrowUp","ArrowDown"].includes(e.key)) {
                e.preventDefault();
                const choices = [...menu.querySelectorAll("button:enabled")];
                choices[(choices.indexOf(document.activeElement) + choices.length + (e.key === "ArrowUp" ? -1 : 1)) % choices.length].focus();
            }
        };
        menu.onfocusout = e => { if (e.relatedTarget && !menu.contains(e.relatedTarget)) dismiss(); };
        (dialog.open ? dialog : document.body).append(menu);
        menu.style.left = Math.max(4, Math.min(event.clientX, innerWidth - menu.offsetWidth - 6)) + "px";
        menu.style.top = Math.max(4, Math.min(event.clientY, innerHeight - menu.offsetHeight - 6)) + "px";
        menu.querySelector("button").focus({preventScroll:true});
    }

    // 只比较列表用到的值和存档版本。无变化时不重画 DOM、不取背包、邮件、职业或任务。
    const roleFields = ["id","name","level","classId","professionName","online","uid","cid","accountId",
        "accountName","revision","gold","coin","experience","cera"];
    const accountFields = ["accountId","accountName","uid","assetRevision","cera"];
    const differs = (previous, next, fields) => !previous || fields.some(k => previous[k] !== next[k]);
    const isBusy = () => busy || window.GmOperationActivity?.pending() || $("#refresh").disabled;
    const editing = () => document.querySelector("dialog[open]:not(.arad-character-dialog), #mail-overlay:not(.hidden)") ||
        document.activeElement?.closest(".inventory-manager input, [data-panel=cargo] input, [data-panel=cargo] select");
    const activeInterval = 1500, idleInterval = 3000;
    async function pollRoster() {
        // 弹窗编辑时不能应用新版本，先不请求；关闭后最迟下一轮接收。
        if (isBusy() || editing() || !window.GmLastStatus?.configured || !running) return;
        const before = rows, version = refreshSequence;
        const {characters:fresh, accounts:users} = await readRoster();
        if (rows !== before || version !== refreshSequence || isBusy()) return;
        const changed = fresh.length !== before.length || users.length !== accountInfo.size ||
            fresh.some((role,i) => differs(before[i], role, roleFields)) ||
            users.some(user => {
                const previous = accountInfo.get(user.accountId);
                return differs(previous,user,accountFields) || previous.adventure?.name !== user.adventure?.name ||
                    previous.adventure?.level !== user.adventure?.level;
            });
        if (!changed) return idleInterval;
        // 编辑器在用旧 revision 时不给它偷偷替换版本号；关闭后下一次轮询再接收。
        if (editing()) return;
        dismiss();
        const newAccounts = new Map(users.map(user => [user.accountId,user]));
        const current = selected && fresh.find(role => role.id === selected.id && role.accountId === selected.accountId &&
            (selected.cid == null || role.cid === selected.cid));
        const assetsChanged = current && (selected.revision !== current.revision || selected.online !== current.online ||
            accountInfo.get(current.accountId)?.assetRevision !== newAccounts.get(current.accountId)?.assetRevision);
        accountInfo = newAccounts;
        rows = fresh;
        if (selected && !current) {
            clearSelectedCharacter();
            message("原角色已移除或身份已变化，请重新选择目标。", "warning");
            return;
        }
        if (!selected && !before.length && rows.length && !window.GmRoleData.requiresSelection()) return select(rows[0]);
        if (current) {
            selected = current;
            updateSelectedSummary(current);
        }
        list();
        lock();
        if (assetsChanged) {
            if (!$("[data-panel=cargo]").hidden) window.GmCargo?.reload?.(true);
            window.GmRoleData.refreshAssets(true);
        }
    }
    const people = window.GmPolling.create(pollRoster, {interval:activeInterval, maxInterval:12000});
    document.addEventListener("dnf100:operation-finished", event => {
        if (event.detail.path.startsWith("transfer/")) return;
        if (event.detail.state === "success" || event.detail.state === "queued") people.refresh();
    });
    document.addEventListener("dnf100:state-changed", () => {
        if (running && !rows.length && !accountInfo.size && !isBusy()) people.refresh();
    });
    async function reload(id) {
        if (id != null) {
            search.value = "";
            onlineOnly.setAttribute("aria-pressed", "false");
            previewId = null;
            fold(roleBlock, false);
        }
        await refresh(id);
        if (id != null) revealSelection();
    }
    window.GmTargets = {sync, render, copy, reload, refresh: people.refresh};
    render();
})();
