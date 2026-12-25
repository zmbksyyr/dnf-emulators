(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="account-manager"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const listEl = byId("am-list");
    const statsEl = byId("am-stats");
    const statusEl = byId("am-status");
    const searchEl = byId("am-search");
    const onlineEl = byId("am-online-only");
    const jobNames = ["鬼剑士（男）", "格斗家（女）", "神枪手（男）", "魔法师（女）", "圣职者（男）", "神枪手（女）", "暗夜使者",
        "格斗家（男）", "魔法师（男）", "黑暗武士", "缔造者", "鬼剑士（女）", "守护者", "魔枪士", "圣职者（女）", "枪剑士"];
    let accounts = [], characters = [], loaded = false, loading = false, pending = false, sequence = 0;

    function node(tag, className, text) {
        const el = document.createElement(tag);
        if (className) el.className = className;
        if (text != null) el.textContent = text;
        return el;
    }
    function jobName(row) {
        return row.professionName || jobNames[row.classId] || ("职业 " + row.classId);
    }
    function fmt(value) {
        return value == null || value === "" ? "—" : Number(value).toLocaleString("zh-CN");
    }
    function setStatus(text, kind) {
        if (!statusEl) return;
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    function copyText(text, label) {
        const done = () => context.toast("已复制" + label + "：" + text);
        if (navigator.clipboard && navigator.clipboard.writeText) {
            navigator.clipboard.writeText(String(text)).then(done, () => context.toast("剪贴板不可用，请手动复制。", true));
            return;
        }
        const input = node("textarea");
        input.value = String(text);
        input.style.position = "fixed";
        input.style.opacity = "0";
        document.body.append(input);
        input.select();
        try { document.execCommand("copy"); done(); }
        catch { context.toast("剪贴板不可用，请手动复制。", true); }
        finally { input.remove(); }
    }
    function matches(text, query) {
        return !query || String(text || "").toLowerCase().includes(query);
    }

    function groups() {
        const query = searchEl.value.trim().toLowerCase();
        const onlyOnline = onlineEl.checked;
        const map = new Map();
        const ensure = (accountId, account) => {
            const key = String(accountId == null ? (account ? account.accountName : "") : accountId);
            if (!map.has(key)) map.set(key, { id: key, account: account || null, roles: [] });
            const group = map.get(key);
            if (account && !group.account) group.account = account;
            return group;
        };
        for (const account of accounts) ensure(account.accountId == null ? account.accountName : account.accountId, account);
        for (const role of characters) {
            const group = ensure(role.accountId == null ? role.accountName : role.accountId, null);
            if (!group.account) {
                group.account = { accountId: role.accountId, uid: role.uid, accountName: role.accountName, cera: role.cera };
            }
            group.roles.push(role);
        }
        const result = [];
        for (const group of map.values()) {
            const account = group.account || {};
            const accountText = [account.accountName, "账号 " + (account.accountName || ""), account.accountId,
                account.uid == null ? "" : "uid " + account.uid, account.uid == null ? "" : "uid:" + account.uid,
                account.accountId == null ? "" : "账号id " + account.accountId].join(" ");
            const accountHit = matches(accountText, query);
            const visibleRoles = group.roles.filter(role => {
                if (onlyOnline && role.online !== true) return false;
                if (accountHit) return true;
                const cid = role.cid == null ? role.id : role.cid;
                const roleText = [role.name, "cid " + cid, "cid:" + cid, role.id, jobName(role), "lv." + role.level].join(" ");
                return matches(roleText, query);
            });
            if (query && !accountHit && !visibleRoles.length) continue;
            if (onlyOnline && !visibleRoles.length) continue;
            result.push({ id: group.id, account, roles: group.roles, visibleRoles });
        }
        result.sort((a, b) => {
            const ao = a.visibleRoles.some(role => role.online === true) ? 1 : 0;
            const bo = b.visibleRoles.some(role => role.online === true) ? 1 : 0;
            return bo - ao || String(a.account.accountName || a.id).localeCompare(String(b.account.accountName || b.id), "zh-CN");
        });
        return result;
    }

    function renderStats() {
        if (!statsEl) return;
        statsEl.replaceChildren();
        const onlineRoles = characters.filter(role => role.online === true).length;
        const seen = new Map();
        for (const account of accounts) {
            seen.set(String(account.accountId == null ? account.accountName : account.accountId), Number(account.cera) || 0);
        }
        let totalCera = 0;
        for (const value of seen.values()) totalCera += value;
        const cards = [
            ["账号总数", fmt(accounts.length)],
            ["角色总数", fmt(characters.length)],
            ["在线角色", fmt(onlineRoles)],
            ["账号点券合计", fmt(totalCera)]
        ];
        for (const [label, value] of cards) {
            const card = node("div", "am-stat");
            card.append(node("span", "am-stat-label", label), node("strong", "am-stat-value", value));
            statsEl.append(card);
        }
    }

    function render() {
        renderStats();
        listEl.replaceChildren();
        const list = groups();
        if (!list.length) {
            const empty = node("p", "am-empty", loaded ? "没有匹配的账号或角色。" : "正在读取账号数据…");
            listEl.append(empty);
            return;
        }
        const selectedId = context.getCharacter() ? context.getCharacter().id : null;
        for (const group of list) {
            const account = group.account || {};
            const card = node("article", "am-card");
            const head = node("header", "am-account-head");
            const title = node("div", "am-account-title");
            const hasOnline = group.roles.some(role => role.online === true);
            title.append(node("span", hasOnline ? "am-dot online" : "am-dot", ""));
            title.append(node("h3", "", account.accountName || account.accountId || "未知账号"));
            if (account.uid != null) title.append(node("span", "am-tag", "UID " + account.uid));
            if (account.accountId != null) title.append(node("span", "am-tag", "账号 ID " + account.accountId));
            if (account.cera != null) title.append(node("span", "am-tag", "点券 " + fmt(account.cera)));
            if (account.assetRevision != null) title.append(node("span", "am-tag", "资产版本 " + account.assetRevision));
            if (account.adventure && account.adventure.name) {
                title.append(node("span", "am-tag", "冒险团 " + account.adventure.name + (account.adventure.level ? " Lv." + account.adventure.level : "")));
            }
            head.append(title);
            const meta = node("div", "am-account-meta");
            meta.append(node("span", "am-count", group.roles.length + " 个角色 · 在线 " + group.roles.filter(role => role.online === true).length));
            const copyAccount = node("button", "secondary am-mini", "复制账号名");
            copyAccount.type = "button";
            copyAccount.disabled = !account.accountName;
            copyAccount.onclick = () => copyText(account.accountName || "", "账号名");
            meta.append(copyAccount);
            head.append(meta);
            card.append(head);

            if (!group.visibleRoles.length) {
                card.append(node("p", "am-empty", group.roles.length ? "当前筛选条件下该账号没有匹配的角色。" : "该账号下暂无角色。"));
                listEl.append(card);
                continue;
            }
            const wrap = node("div", "am-table-wrap");
            const table = node("table", "am-table");
            const thead = node("thead");
            const headRow = node("tr");
            for (const label of ["状态", "角色名", "CID", "等级", "职业", "金币", "复活币", "经验", "存档版本", "操作"]) {
                headRow.append(node("th", "", label));
            }
            thead.append(headRow);
            table.append(thead);
            const tbody = node("tbody");
            for (const role of group.visibleRoles) {
                const tr = node("tr", role.id === selectedId ? "is-selected" : "");
                const cid = role.cid == null ? role.id : role.cid;
                const statusCell = node("td");
                statusCell.append(node("span", role.online === true ? "am-state online" : "am-state", role.online === true ? "在线" : "离线"));
                tr.append(statusCell);
                const nameCell = node("td", "am-name");
                nameCell.append(node("strong", "", role.name || ("角色 #" + role.id)));
                tr.append(nameCell);
                tr.append(node("td", "num", String(cid)));
                tr.append(node("td", "num", role.level == null ? "—" : "Lv." + role.level));
                tr.append(node("td", "", jobName(role)));
                tr.append(node("td", "num", fmt(role.gold)));
                tr.append(node("td", "num", fmt(role.coin)));
                tr.append(node("td", "num", fmt(role.experience)));
                tr.append(node("td", "num", role.revision == null ? "—" : String(role.revision)));
                const actions = node("td", "am-actions");
                const pick = node("button", "secondary am-mini", role.id === selectedId ? "当前角色" : "选择");
                pick.type = "button";
                pick.disabled = role.id === selectedId;
                pick.onclick = async () => {
                    try {
                        await context.selectCharacter(role.id);
                        context.toast("已选择角色：" + (role.name || ("#" + role.id)));
                        render();
                    } catch (error) {
                        context.toast(error.message || "选择角色失败", true);
                    }
                };
                const copy = node("button", "secondary am-mini", "复制 CID");
                copy.type = "button";
                copy.onclick = () => copyText(cid, "CID");
                actions.append(pick, copy);
                tr.append(actions);
                tbody.append(tr);
            }
            table.append(tbody);
            wrap.append(table);
            card.append(wrap);
            listEl.append(card);
        }
    }

    async function load(force, quiet) {
        if (loading) { pending = true; return; }
        if (loaded && !force) return;
        loading = true;
        const ticket = ++sequence;
        if (!quiet) setStatus("读取中…", null);
        try {
            const reply = await context.api("roster");
            if (ticket !== sequence) return;
            accounts = Array.isArray(reply && reply.accounts) ? reply.accounts : [];
            characters = Array.isArray(reply && reply.characters) ? reply.characters : [];
            loaded = true;
            render();
            setStatus("已读取 " + accounts.length + " 个账号、" + characters.length + " 个角色。", "ok");
        } catch (error) {
            setStatus(error.message || "读取账号数据失败。", "error");
            if (!loaded) render();
        } finally {
            loading = false;
            if (pending) { pending = false; load(true, true); }
        }
    }

    if (searchEl) searchEl.oninput = () => render();
    if (onlineEl) onlineEl.onchange = () => render();
    const refresh = byId("am-refresh");
    if (refresh) refresh.onclick = () => load(true, false);
    document.addEventListener("click", event => {
        const button = event.target.closest && event.target.closest('[data-tab="account-manager"]');
        if (!button) return;
        if (!loaded) load(true, false); else render();
    });
    document.addEventListener("dnf100:character-selected", () => { if (!panel.hidden) render(); });
    document.addEventListener("dnf100:characters-updated", () => { if (!panel.hidden) load(true, true); });
    if (!panel.hidden) load(true, false);
})();
