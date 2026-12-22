"use strict";
// 通关、中途放弃记录与全服播报名单。
(() => {
    const {el, button, list, select, search, debounce, difficulties, time, onOpen} = window.GmPages;
    const panel = document.querySelector('[data-panel="clears"]');
    const main = el("section", "gm-column gm-clears"), side = el("section", "gm-column gm-clear-rules");
    panel.append(main, side);

    const query = search("角色 / 账号 / 副本名", () => reload());
    const difficulty = select("难度", [["-1", "全部难度"], ...difficulties.map((name, index) => [index, name])]);
    const result = select("结果", [["", "通关和放弃"], ["clear", "只看通关"], ["abandoned", "只看中途放弃"]]);
    const seconds = el("input");
    Object.assign(seconds, {type:"number", min:"0", step:"0.1", placeholder:"不限"});
    seconds.dataset.noSlider = "";
    const from = el("input"), to = el("input");
    from.type = to.type = "datetime-local";
    const sort = select("排序", [["time", "最近通关在前"], ["fast", "用时最短在前"]]);
    const labelled = (text, node) => { const box = el("label", "gm-inline"); box.append(text, node); return box; };
    const picked = new Set();
    const remove = button("删除所选", () => clean({ids:[...picked]}, `删除选中的 ${picked.size} 条记录？`), "danger");
    const removeAll = button("清理筛选结果", () => clean({filter:filter()}, `按当前筛选条件清理 ${total.toLocaleString()} 条记录？删除后不能恢复。`), "danger");
    const head = el("div", "gm-column-head");
    head.append(query, difficulty, result, labelled("用时不超过（秒）", seconds), labelled("从", from), labelled("到", to), sort,
        button("重置", () => { query.value = seconds.value = from.value = to.value = ""; result.value = ""; difficulty.value = "-1"; sort.value = "time"; reload(); }),
        button("刷新", () => records.refresh()), remove, removeAll);
    main.append(head);
    result.onchange = difficulty.onchange = sort.onchange = from.onchange = to.onchange = () => reload();
    seconds.oninput = debounce(() => reload());

    let total = 0, settings = null;
    const moment = node => node.value ? new Date(node.value).toISOString() : "";
    const filter = () => ({q:query.value.trim(), difficulty:difficulty.value, result:result.value, maxSeconds:seconds.value, from:moment(from), to:moment(to)});
    const duration = value => {
        const all = value / 1000;
        return all < 60 ? all.toFixed(1) + " 秒" : `${Math.floor(all / 60)} 分 ${Math.floor(all % 60)} 秒`;
    };
    function reload() { picked.clear(); records.reset(); }
    async function clean(body, question) {
        if (!confirm(question)) return;
        try {
            message((await api("clears/delete", body)).message);
            picked.clear();
            records.refresh();
        } catch (error) { message(error.message, "error"); }
    }
    const buttons = () => { remove.disabled = !picked.size; removeAll.disabled = !total; };
    const titles = el("div", "gm-clear-row gm-clear-title");
    for (const text of ["", "用时", "角色", "副本", "队伍", "时间", "播报", ""]) titles.append(el("span", "", text));
    const records = list(main, {
        label:"通关记录", rowHeight:40, header:titles, empty:"还没有通关记录",
        async load(offset, limit) {
            const reply = await api("clears?" + new URLSearchParams({...filter(), sort:sort.value, offset, limit}));
            total = reply.total;
            buttons();
            return reply;
        },
        render(row) {
            const node = el("div", "gm-clear-row"), box = el("input");
            box.type = "checkbox";
            box.checked = picked.has(row.id);
            box.setAttribute("aria-label", `选择 ${row.name} 的记录`);
            box.onchange = () => { picked[box.checked ? "add" : "delete"](row.id); buttons(); };
            const party = row.members.length > 1 ? row.members.map(member => member.name).join("、") : "单人";
            const cells = [el("b", "", duration(row.elapsedMilliseconds)), el("span", "", `${row.name}（${row.account}）`),
                el("span", "", `${row.abandoned ? "【中途放弃】" : ""}${row.dungeonName} · ${difficulties[row.difficulty] ?? row.difficulty}`), el("span", "", party),
                el("span", "", time(row.cleared)), el("span", "", row.broadcast ? "已播报" : "未播报")];
            cells.forEach(cell => { cell.title = cell.textContent; });
            const actions = el("span", "gm-clear-actions");
            actions.append(button("拉黑副本", () => add({kind:"dungeon", value:String(row.dungeon), label:row.dungeonName, white:false})),
                button("拉黑玩家", () => add({kind:"character", value:String(row.character), label:row.name, white:false})));
            node.append(box, ...cells, actions);
            return node;
        }
    });

    function toggle(text, key) {
        const box = el("label", "gm-check"), node = el("input");
        node.type = "checkbox";
        node.checked = settings[key];
        node.onchange = () => save({...settings, [key]:node.checked});
        box.append(node, text);
        return box;
    }
    async function save(next) {
        try {
            const reply = await api("clears/settings", next);
            settings = reply.settings;
            message(reply.message);
        } catch (error) { message(error.message, "error", "没有保存"); }
        drawRules();
    }
    const add = rule => save({...settings, rules:[...settings.rules.filter(row => row.kind !== rule.kind || row.value !== rule.value), rule]});
    const kinds = {dungeon:"副本", character:"角色", account:"账号"};
    function rules(title, whiteText, key, match, find) {
        const box = el("section", "gm-rule-group"), found = el("div", "gm-gift-found");
        found.hidden = true;
        const box2 = el("div", "gm-gift-picker");
        const input = search(key === "dungeonWhitelist" ? "搜索副本加入名单" : "搜索角色或账号加入名单", async () => {
            const text = input.value.trim();
            if (!text) { found.hidden = true; return; }
            const options = await find(text).catch(error => { message(error.message, "error"); return []; });
            if (input.value.trim() !== text) return;
            found.replaceChildren(...options.map(option => {
                const line = el("div", "gm-rule-option");
                line.append(el("span", "gm-row-name", `${option.label}（${kinds[option.kind]} ${option.value}）`),
                    button("黑名单", () => add({...option, white:false})), button("白名单", () => add({...option, white:true})));
                return line;
            }));
            if (!options.length) found.append(el("p", "gm-paged-empty", "没有找到"));
            found.hidden = false;
        });
        box2.append(input, found);
        const rows = el("div", "gm-rule-list");
        for (const rule of settings.rules.filter(match)) {
            const line = el("div", "gm-rule");
            const kind = button(rule.white ? "白" : "黑", () => add({...rule, white:!rule.white}), rule.white ? "white" : "black");
            kind.title = "点一下在黑名单和白名单之间切换";
            line.append(kind, el("span", "gm-row-name", `${rule.label}（${kinds[rule.kind]} ${rule.value}）`),
                button("×", () => save({...settings, rules:settings.rules.filter(row => row !== rule)})));
            rows.append(line);
        }
        if (!rows.children.length) rows.append(el("p", "gm-paged-empty", "名单是空的"));
        box.append(el("strong", "", title), toggle(whiteText, key), box2, rows);
        return box;
    }
    function drawRules() {
        const title = el("div", "gm-column-head");
        title.append(el("strong", "", "全服播报"), toggle("开启播报", "broadcast"));
        side.replaceChildren(title, el("p", "hint", "通关和中途放弃都显示在游戏的喇叭栏。黑名单里的不播报，但照样记录。开启白名单后，只播报白名单里的。"),
            rules("副本名单", "只播报白名单副本", "dungeonWhitelist", rule => rule.kind === "dungeon",
                async text => (await api("drops/dungeons?" + new URLSearchParams({q:text, limit:12}))).items
                    .map(item => ({kind:"dungeon", value:String(item.id), label:item.name}))),
            rules("玩家名单", "只播报白名单玩家", "playerWhitelist", rule => rule.kind !== "dungeon", async text => {
                const word = text.toLowerCase(), has = value => String(value ?? "").toLowerCase().includes(word);
                const accounts = [...new Set(rows.filter(row => has(row.accountName)).map(row => row.accountName))];
                return [...accounts.map(name => ({kind:"account", value:name, label:name})),
                    ...rows.filter(row => has(row.name) || has(row.cid)).map(row => ({kind:"character", value:String(row.id), label:row.name}))].slice(0, 12);
            }));
    }
    async function open() {
        records.refresh();
        try { settings = await api("clears/settings"); drawRules(); }
        catch (error) { message(error.message, "error"); }
    }
    onOpen("clears", open);
    if (location.hash === "#clears") open();
})();
