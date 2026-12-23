"use strict";
// 副本 → 怪物 → 掉落，三栏联动，数据取自服务端实际使用的掉落表。
(() => {
    const panel = document.querySelector('[data-panel="drop-rates"]');
    if (!panel) return;
    const {el, list, select, search, button, difficulties} = window.GmPages;
    const root = el("section", "gm-drop-browser");
    root.id = "gm-drop-preview";
    root.hidden = true;
    panel.querySelector(".drop-form").after(root);

    let dungeon = null, monster = null, difficulty = 0;
    const kinds = ["普通", "精英", "冠军", "首领"];
    const percent = value => {
        const text = value * 100;
        if (value >= 1) return "100%";
        if (value <= 0) return "0%";
        return (text < 0.0001 ? "<0.0001" : text.toLocaleString("zh-CN", {maximumFractionDigits:text < 0.01 ? 4 : text < 1 ? 3 : 2})) + "%";
    };
    function column(title, ...tools) {
        const box = el("section", "gm-column"), head = el("div", "gm-column-head"), heading = el("strong", "", title);
        head.append(heading, ...tools);
        box.append(head);
        root.append(box);
        return {box, heading, head};
    }
    function row(active, title, side, meta, click) {
        const node = button("", click, "gm-row" + (active ? " active" : ""));
        node.setAttribute("aria-pressed", String(active));
        node.append(el("span", "gm-row-name", title), el("small", "gm-row-side", side), el("small", "gm-row-meta", meta));
        node.title = [title, side, meta].filter(Boolean).join(" · ");
        return node;
    }
    function mark(host, node) {
        const previous = host.querySelector(".gm-row.active");
        previous?.classList.remove("active");
        previous?.setAttribute("aria-pressed", "false");
        node.classList.add("active");
        node.setAttribute("aria-pressed", "true");
    }

    const level = select("等级范围", [["", "全部等级"], ["1-49", "1–49 级"], ["50-84", "50–84 级"], ["85-94", "85–94 级"], ["95-99", "95–99 级"], ["100-", "100 级"]]);
    const dungeonQuery = search("搜索副本名或编号", filterDungeons);
    level.onchange = filterDungeons;
    function filterDungeons() {
        dungeon = monster = monsterRows = null;
        tabs.replaceChildren();
        monsters.clear("先在左边选一个副本");
        clearDrops("选择怪物后显示掉落物品和概率");
        dungeons.reset();
    }
    const left = column("副本", level);
    left.box.append(dungeonQuery);
    const dungeons = list(left.box, {
        label:"副本",
        load(offset, limit) {
            const [low, high] = level.value.split("-");
            return api("drops/dungeons?" + new URLSearchParams({q:dungeonQuery.value, minLevel:low || 0, maxLevel:high || 0, offset, limit}));
        },
        render(item) {
            const node = row(item.id === dungeon?.id, item.name, "Lv." + item.minimumLevel, `#${item.id} · ${item.monsters} 种怪物`, () => {
                dungeon = item;
                mark(left.box, node);
                difficulty = item.difficulties.includes(difficulty) ? difficulty : item.difficulties[0];
                monster = null;
                showDifficulties();
                openMonsters();
            });
            return node;
        }
    });

    const tabs = el("div", "gm-difficulties");
    const middle = column("怪物");
    middle.box.append(tabs);
    let monsterRows = null;
    const monsters = list(middle.box, {
        label:"怪物",
        async load(offset, limit) {
            if (!dungeon) return {total:0, items:[], empty:"先在左边选一个副本"};
            monsterRows ||= api(`drops/dungeons/${dungeon.id}/monsters?difficulty=${difficulty}`);
            const current = monsterRows;
            const reply = await current;
            if (current !== monsterRows) return;
            if (!monster && reply.items.length) {
                monster = reply.items[0];
                openDrops();
            }
            return {total:reply.total, items:reply.items.slice(offset, offset + limit)};
        },
        render(item) {
            const active = same(item, monster);
            const node = row(active, item.name, item.apc ? "人偶" : kinds[item.type], `Lv.${item.level} · #${item.code} · 出现在 ${item.rooms} 个房间`, () => {
                monster = item;
                mark(middle.box, node);
                openDrops();
            });
            node.dataset.kind = item.type;
            return node;
        }
    });
    const same = (a, b) => !!b && a.code === b.code && a.level === b.level && a.type === b.type;
    function showDifficulties() {
        tabs.replaceChildren(...dungeon.difficulties.map(value => {
            const node = button(difficulties[value], () => {
                if (difficulty === value) return;
                difficulty = value;
                const before = monster;
                monster = null;
                showDifficulties();
                openMonsters(before);
            });
            node.setAttribute("aria-pressed", String(value === difficulty));
            return node;
        }));
    }
    async function openMonsters(keep) {
        const current = monsterRows = api(`drops/dungeons/${dungeon.id}/monsters?difficulty=${difficulty}`);
        monsters.clear("正在读取…");
        clearDrops("选择怪物后显示掉落物品和概率");
        if (keep) {
            // 换难度后停在同一只怪物上。
            const reply = await current.catch(() => null);
            if (current !== monsterRows) return;
            monster = reply?.items.find(item => item.code === keep.code && item.type === keep.type) ?? null;
            if (monster) openDrops();
        }
        monsters.reset();
    }

    const dropQuery = search("搜索物品名或 ID", () => drops.reset());
    const source = select("掉落来源", [["", "全部来源"]]);
    const rarity = select("品质", [["-1", "全部品质"], ...["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"].map((name, index) => [index, name])]);
    source.onchange = rarity.onchange = () => drops.reset();
    const right = column("掉落物品", dropQuery, source, rarity);
    const summary = el("p", "gm-drop-summary");
    let dropSequence = 0;
    right.box.append(summary);
    const drops = list(right.box, {
        label:"掉落物品", rowHeight:52, empty:"这只怪物没有普通掉落。团本、深渊等的专属奖励另外结算，不在这里。",
        async load(offset, limit) {
            if (!monster) return {total:0, items:[], empty:"选择怪物后显示掉落物品和概率"};
            const request = ++dropSequence;
            const reply = await api(`drops/dungeons/${dungeon.id}/items?` + new URLSearchParams({difficulty, code:monster.code,
                level:monster.level, type:monster.type, q:dropQuery.value, source:source.value, rarity:rarity.value, offset, limit}));
            // 分页器只保护行内容，异步返回的来源、概率也必须对应当前怪物。
            if (request !== dropSequence) return;
            const chosen = source.value;
            source.replaceChildren(new Option("全部来源", ""), ...reply.sources.map(name => new Option(name, name)));
            if (chosen && !reply.sources.includes(chosen)) source.append(new Option(chosen, chosen));
            source.value = chosen;
            const gold = reply.goldChance > 0 ? `金币 ${percent(reply.goldChance)}（${reply.goldMinimum.toLocaleString()}–${reply.goldMaximum.toLocaleString()}）` : "不掉金币";
            summary.textContent = [gold, ...reply.channels.map(channel => `${channel.name} ${percent(channel.chance)}`)].join("　");
            summary.title = "每只怪物至少掉一件的概率。单人、没有额外掉率加成时的数值。";
            return reply;
        },
        render(item) {
            const node = el("div", "gm-drop-item"), name = el("span", "gm-row-name rarity-" + item.rarity, item.name);
            name.title = item.name;
            const chance = el("b", "", percent(item.chance));
            if (item.maximum > 1) chance.append(el("small", "", " 最多 " + item.maximum + " 件"));
            node.append(createItemIcon(item.id, 0), name, chance, el("small", "gm-row-meta", [item.source, item.level > 1 ? "Lv." + item.level : "", "#" + item.id].filter(Boolean).join(" · ")));
            return node;
        }
    });
    function clearDrops(text) {
        ++dropSequence;
        drops.clear(text);
        right.heading.textContent = "掉落物品";
        source.replaceChildren(new Option("全部来源", ""));
        summary.textContent = "";
        summary.title = "";
    }
    function openDrops() {
        clearDrops("正在读取…");
        right.heading.textContent = monster.name + " 的掉落";
        drops.reset();
    }
    // 只有预览占满整页，另外两个视图照常滚动。
    new MutationObserver(() => panel.classList.toggle("gm-page", !root.hidden)).observe(root, {attributes:true, attributeFilter:["hidden"]});
    const open = () => { if (!root.hidden) { dungeons.refresh(); if (!dungeon) { monsters.reset(); drops.reset(); } } };
    root.addEventListener("gm-drop-view-open", open);
    window.GmPages.onOpen("drop-rates", open);
})();
