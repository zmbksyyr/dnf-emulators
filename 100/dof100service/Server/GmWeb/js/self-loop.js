"use strict";
// 自循环商店：商店、回收两页都是左边可视化商店、右边对应的表格，离开一行就保存；第三页是记录。
(() => {
    const {list, search, select, debounce, time, onOpen} = window.GmPages;
    const {el, button, pager, bulkSwitch, grid:makeGrid, setRows} = window.GmUI;
    const panel = document.querySelector('[data-panel="self-loop"]');
    const ITEM = 0, GOLD = 1, CERA = 2, GEAR = 3, grades = ["普通", "高级", "稀有", "神器", "史诗", "勇者", "传说", "神话"];
    const limits = ["不限", "每天", "每周", "每月", "总共"], states = ["待核对", "成功", "没换成", "已处理"], MAX = 2147483647, MATERIALS = 6;
    let offers = [], tags = [], jobs = [], view = "sell", tag = 0, job = -1, dragging = null, saving = Promise.resolve();

    const num = value => value.toLocaleString("zh-CN");
    const say = line => line.kind === CERA || line.kind === GOLD ? `${num(line.count)} ${line.name}` : `${line.name} ×${num(line.count)}`;
    async function run(path, body) {
        try { const reply = await api(path, body); message(reply.message); return reply; }
        catch (error) { message(error.message, "error", "没有保存"); return null; }
    }
    function dialog(title, finish) {
        const box = GmUI.modal("gm-shop-dialog"), head = el("div", "gm-shop-dialog-head"), body = el("div", "gm-shop-dialog-body"), foot = el("div", "gm-shop-dialog-foot");
        box.setAttribute("aria-label", title);
        head.append(el("h3", "", title), button("取消", () => GmUI.closeModal(box)));
        box.append(head, body, foot);
        box.onclose = () => { box.remove(); finish(); };
        document.body.append(box);
        GmUI.openModal(box);
        return {box, body, foot};
    }

    // ── 格子里填的代码 ──
    // 除了数字代码，还能直接写“点券”“金币”；回收的材料还能写品质，例如“史诗”。
    const words = new Map([["金币", {kind:GOLD, id:0, name:"金币"}], ["点券", {kind:CERA, id:0, name:"点券"}]]);
    const ranks = new Map(grades.map((name, id) => [name + "装备", {kind:GEAR, id, name:name + "装备", rarity:id}]));
    const known = new Map(); // 代码 → 物品；查过但没有的是 null
    const codeOf = line => line.kind === GOLD || line.kind === CERA || line.kind === GEAR && line.id < 8 ? line.name : String(line.id);
    const lookup = (text, material) => words.get(text) ?? (material ? ranks.get(text) ?? ranks.get(text + "装备") : undefined) ?? known.get(text);
    function remember() {
        for (const line of offers.flatMap(row => [...row.costs, row.reward])) if (/^\d+$/.test(codeOf(line))) known.set(codeOf(line), {kind:ITEM, id:line.id, name:line.name, rarity:line.rarity});
    }
    const find = async (text, limit) => (await api("server-items?" + new URLSearchParams({q:text, limit}))).map(row => ({kind:ITEM, id:row.id, name:row.name, rarity:row.rarity ?? 0}));
    async function resolve(text) {
        if (/^\d+$/.test(text) && !known.has(text)) known.set(text, (await find(text, 200)).find(row => String(row.id) === text) ?? null);
    }
    const whole = text => /^\d+$/.test(text = text.replaceAll(",", "")) && Number(text) >= 1 && Number(text) <= MAX ? Number(text) : 0;

    // 写名字时跟在格子下面的候选。
    const menu = el("div", "gm-sheet-menu");
    let picks = [], picked = 0, choose = null, sequence = 0;
    menu.hidden = true;
    document.body.append(menu);
    function closeMenu() { ++sequence; menu.hidden = true; choose = null; }
    function markMenu(at) { picked = (at + picks.length) % picks.length; [...menu.children].forEach((node, n) => node.setAttribute("aria-selected", n === picked)); menu.children[picked].scrollIntoView({block:"nearest"}); }
    const suggest = debounce(async () => {
        const input = document.activeElement, material = input?.dataset?.material === "1", text = input?.value?.trim(), now = ++sequence;
        if (!input?.pick || !text || /^\d+$/.test(text)) return;
        const fixed = [...words.values(), ...(material ? ranks.values() : [])].filter(row => row.name.includes(text));
        const found = await find(text, 30).catch(() => []);
        if (now !== sequence || document.activeElement !== input) return;
        picks = [...fixed, ...found];
        if (!picks.length) { closeMenu(); return; }
        choose = line => { if (line.id && line.kind === ITEM) known.set(String(line.id), line); closeMenu(); input.pick(codeOf(line)); };
        menu.replaceChildren(...picks.map(line => {
            const node = el("div", "gm-sheet-option");
            node.append(el("span", "rarity-" + (line.rarity ?? 0), line.name), el("small", "", line.kind === ITEM ? line.id : ""));
            node.onmousedown = event => { event.preventDefault(); choose(line); };
            return node;
        }));
        const place = input.getBoundingClientRect();
        menu.hidden = false;
        menu.style.left = Math.min(place.left, innerWidth - menu.offsetWidth - 8) + "px";
        menu.style.top = (place.bottom + menu.offsetHeight > innerHeight ? place.top - menu.offsetHeight : place.bottom) + "px";
        markMenu(0);
    });

    // ── 表格 ──
    // 一行的内容放在一个数组里：每种材料两格（代码、数量），然后是奖励代码、奖励数量、概率。
    const REWARD = MATERIALS * 2, CHANCE = REWARD + 2;
    const nextSort = () => Math.max(-1, ...offers.map(row => row.sort)) + 1;
    const percent = chance => String(chance / 100);
    function cellsOf(offer) {
        const cells = Array(CHANCE + 1).fill("");
        offer.costs.forEach((line, n) => { cells[n * 2] = codeOf(line); cells[n * 2 + 1] = String(line.count); });
        cells[REWARD] = codeOf(offer.reward);
        cells[REWARD + 1] = String(offer.reward.count);
        cells[CHANCE] = percent(offer.chance);
        return cells;
    }
    const icon = line => {
        const grade = line?.kind === GEAR && line.id < 8, box = createItemIcon(!line || grade ? 0 : line.kind === GOLD ? 867 : line.kind === CERA ? 133 : line.id, line?.rarity);
        if (!line || grade) box.firstChild.textContent = grade ? "品" : "";
        else if (line.kind === GOLD || line.kind === CERA) box.firstChild.textContent = line.kind === GOLD ? "金" : "券";
        return box;
    };
    const details = new Map(); // 物品编号 → 完整属性
    const detailOf = id => { if (!details.has(id)) details.set(id, getItemDetail(id).catch(error => { details.delete(id); throw error; })); return details.get(id); };
    const kindOf = item => `${grades[item.rarity] ?? "未知"} · ${itemTypeLabels[item.type] || item.type || "物品"}`;

    // 左边是可视化商店，右边是同一页商品的表格：总物品、属性、配方。点左边的物品，右边就跳到那一行并展开。
    function sheet(recipe) {
        const page = el("section", "gm-shop-page"), shelf = el("section", "gm-column gm-shelf"), grid = el("div", "gm-shelf-grid"), foot = el("div", "gm-shelf-foot"), book = el("section", "gm-column gm-book");
        const body = makeGrid(["选择", "获得物品", "属性", recipe ? "消耗材料" : "价格"], "gm-book-rows");
        body.dataset.cards = "";
        body.dataset.widths = "48|52|auto|auto|auto";
        const PAGE = 19, pages = pager(foot, {
            label:recipe ? "回收配方" : "商店商品", size:PAGE, onPage:start => turn(start / PAGE)
        });
        let rows = [], open = null, at = 0, pendingReveal;
        shelf.append(grid, foot);
        book.append(body);
        page.append(shelf, book);

        const isMaterial = column => column < REWARD;
        const blank = row => row.cells.slice(0, CHANCE).every(text => !text.trim()); // 只剩概率也算空行
        const title = column => column === CHANCE ? "概率" : column === REWARD ? "总物品" : column === REWARD + 1 ? "数量" : (recipe ? "材料" : "价格") + (column % 2 ? "数量" : "");
        const nameRow = row => lookup(row.cells[REWARD].trim(), false)?.name ?? "新物品";
        const selection = bulkSwitch({
            host:book, label:recipe ? "回收配方" : "商店商品",
            key:row => row.offer.id, name:row => row.offer.reward.name,
            onLabel:"批量上架", offLabel:"批量下架",
            warning:() => "只改变上架状态，保留价格、配方、限购和兑换记录。逐项保存，出现错误时停止。",
            apply:switchOffers
        });
        const materialsOf = row => { let used = 0; for (let n = 0; n < MATERIALS; n++) if (row.cells[n * 2].trim() || row.cells[n * 2 + 1].trim()) used = n + 1; return recipe ? Math.min(MATERIALS, used + 1) : 1; };

        // 读出一行。problem 是还差什么；bad 是哪一格。
        function read(row) {
            const line = column => {
                const text = row.cells[column].trim(), count = row.cells[column + 1].trim(), item = lookup(text, isMaterial(column));
                if (!text) return {problem:title(column) + "没填", bad:column};
                if (!item) return {problem:item === null || !/^\d+$/.test(text) ? `没有“${text}”这个物品` : "正在查这个代码", bad:column};
                return whole(count) ? {kind:item.kind, id:item.id, name:item.name, rarity:item.rarity, count:whole(count)} : {problem:`${item.name}的数量没填对`, bad:column + 1};
            };
            const reward = line(REWARD), costs = [];
            for (let n = 0; n < MATERIALS; n++) if (row.cells[n * 2].trim() || row.cells[n * 2 + 1].trim()) costs.push(line(n * 2));
            const wrong = [reward, ...costs].find(part => part.problem) ?? (costs.length ? null : {problem:title(0) + "没填", bad:0});
            if (wrong) return wrong;
            const rate = row.cells[CHANCE].trim().replace(/[%％]$/, ""), chance = !recipe || !rate ? 10000 : Math.round(Number(rate) * 100);
            if (!(chance >= 1 && chance <= 10000)) return {problem:"概率填 0.01–100", bad:CHANCE};
            return {costs, reward, chance};
        }
        function mark(row) {
            if (!row.node?.isConnected) return;
            const value = blank(row) ? null : read(row), bad = row.left && row.dirty && value ? value.bad : undefined, problem = row.error || (row.left && row.dirty && value?.problem ? value.problem + "，还没有保存" : "");
            row.node.classList.toggle("bad", !!problem);
            row.note.textContent = problem;
            for (const input of row.node.querySelectorAll("input[data-column]")) {
                const column = Number(input.dataset.column);
                input.classList.toggle("wrong", column === bad);
                if (!input.pick) continue;
                const text = row.cells[column].trim(), item = lookup(text, isMaterial(column)), name = input.parentNode.querySelector(".gm-book-name"), key = item ? codeOf(item) : "";
                name.textContent = item && item.name !== text ? item.name : item === null ? "没有这个代码" : "";
                name.className = "gm-book-name rarity-" + (item?.rarity ?? 0);
                name.title = name.textContent;
                if (input.dataset.shown !== key) { input.dataset.shown = key; input.parentNode.firstChild.replaceWith(icon(item)); }
            }
        }
        async function set(row, column, text) {
            if (row.cells[column] === text) return;
            row.cells[column] = text;
            row.dirty = true;
            row.error = "";
            if (column <= REWARD && column % 2 === 0) await resolve(text.trim()).catch(() => {});
            mark(row);
            if (column === REWARD) describe(row);
            // 最后一种材料填上了，下面再空出一格。
            if (row === open && row.materials && row.materials.children.length < materialsOf(row)) row.materials.append(slot(row, row.materials.children.length * 2));
        }

        // 排队保存：连着改时，每次都带上一次保存后的版本号。
        function commit(row) {
            row.left = true;
            saving = saving.then(async () => {
                if (!rows.includes(row)) return;
                if (blank(row)) { if (row.offer) await remove(row); else { rows.splice(rows.indexOf(row), 1); if (open === row) open = null; draw(); } return; }
                if (!row.dirty) return;
                for (let column = 0; column <= REWARD; column += 2) await resolve(row.cells[column].trim()).catch(() => {});
                const value = read(row);
                if (value.problem) mark(row); else await send(row, value);
                refresh(row);
            });
            return saving;
        }
        function payload(next) {
            const wire = ({kind, id, count}) => ({kind, id, count});
            return {id:next.id, version:next.version, onSale:next.onSale, sort:next.sort, tag:next.tag, recipe,
                chance:next.chance, limit:next.limit, limitCount:next.limitCount, costs:next.costs.map(wire), reward:wire(next.reward)};
        }
        async function send(row, change) {
            const old = row.offer ?? {id:0, version:0, onSale:true, sort:nextSort(), tag:recipe ? 0 : tag, limit:0, limitCount:0}, next = {...old, ...change};
            const was = row.cells.join("\t");
            try {
                const reply = await api("self-loop", payload(next));
                ({offers, tags, jobs} = await api("self-loop"));
                row.offer = offers.find(offer => offer.id === reply.id);
                row.error = "";
                if (row.cells.join("\t") === was) row.dirty = false;
                message(`“${next.reward.name}”已保存，立即生效。`);
                drawTags();
                if (!old.id) draw();
            } catch (error) { row.error = error.message; message(error.message, "error", "没有保存"); }
        }
        // 原接口一次只保存一行。先核对版本、分类和顺序，绝不把编辑框中的半成品作为商品提交。
        function switchOffers(chosen, onSale) {
            if (reload.disabled || page.inert) return false;
            page.inert = actions.inert = true;
            saving = saving.then(async () => {
                const saved = new Set();
                let problem;
                try {
                    const active = new Set(rows);
                    if (chosen.some(row => !active.has(row) || !row.offer || row.dirty || row.error))
                        throw new Error("所选行有未保存的修改或已失效，请先处理后再试。");
                    const current = new Map((await api("self-loop")).offers.map(offer => [offer.id, offer]));
                    const pending = chosen.map(({offer}) => {
                        const latest = current.get(offer.id);
                        if (!latest || latest.recipe !== recipe || latest.version !== offer.version ||
                            latest.sort !== offer.sort || latest.tag !== offer.tag)
                            throw new Error("“" + offer.reward.name + "”已在别处修改，请刷新后重选。");
                        return latest;
                    }).filter(offer => offer.onSale !== onSale);
                    for (const offer of pending) {
                        await api("self-loop", payload({...offer, onSale}));
                        saved.add(offer.id);
                    }
                } catch (error) { problem = error.message; }
                if (saved.size) {
                    // 只更新已确认的行；其他行可能正在编辑，不能整页重新铺数据。
                    try {
                        const fresh = new Map((await api("self-loop")).offers.map(offer => [offer.id, offer]));
                        for (const row of chosen) {
                            if (!saved.has(row.offer.id)) continue;
                            const offer = fresh.get(row.offer.id);
                            if (!offer || offer.onSale !== onSale) throw new Error("货架状态已变化，请刷新后核对。");
                            row.offer = offer;
                            row.cells = cellsOf(offer);
                            refresh(row);
                        }
                        offers = offers.map(offer => saved.has(offer.id) ? fresh.get(offer.id) : offer);
                    } catch (error) { problem = [problem, "请刷新核对。" + error.message].filter(Boolean).join(" "); }
                }
                const result = "已" + (onSale ? "上架" : "下架") + " " + saved.size + " 项。";
                if (problem) message(result + problem, "error");
                else message(saved.size ? result : "所选项目已是目标状态。");
                return !problem;
            }).finally(() => { page.inert = actions.inert = false; });
            return saving;
        }
        async function remove(row) {
            if (row.offer) {
                if (!await GmUI.confirm(`下架“${row.offer.reward.name}”？以前的记录会保留。`)) { row.cells = cellsOf(row.offer); row.dirty = false; draw(); return; }
                if (!await run(`self-loop/${row.offer.id}/delete`, {})) return;
                offers = offers.filter(offer => offer.id !== row.offer.id);
            }
            rows.splice(rows.indexOf(row), 1);
            if (open === row) open = null;
            drawTags();
            draw();
        }

        // ── 表格 ──
        function field(row, column, next) {
            const input = el("input", column === CHANCE || column % 2 ? "count" : "code");
            input.value = row.cells[column];
            input.autocomplete = "off";
            input.spellcheck = false;
            input.dataset.column = column;
            input.setAttribute("aria-label", title(column));
            input.onchange = () => set(row, column, input.value);
            input.onfocus = () => input.select();
            input.onpaste = event => paste(event, row, column);
            input.onkeydown = key;
            if (column === CHANCE) input.placeholder = "100";
            if (column <= REWARD && column % 2 === 0) {
                input.placeholder = "代码或名字";
                input.dataset.material = isMaterial(column) ? "1" : "0";
                input.oninput = suggest;
                input.pick = text => { input.value = text; set(row, column, text); step(input); };
            }
            return input;
        }
        function slot(row, column) {
            const box = el("div", "gm-book-slot");
            box.append(icon(null), field(row, column), el("span", "gm-book-name"), el("span", "gm-book-times", "×"), field(row, column + 1));
            return box;
        }
        // 收起时的公式：图标 + 数量，几种材料用“＋”连起来。
        function part(line) {
            const box = el("span", "gm-book-part");
            box.append(icon(line), el("span", "rarity-" + (line.rarity ?? 0), say(line)));
            return box;
        }
        async function describe(row) {
            const box = row.about, item = lookup(row.cells[REWARD].trim(), false), full = row === open, now = row.asked = {};
            if (!item) { box.replaceChildren(); return; }
            if (item.kind !== ITEM) { box.replaceChildren(el("span", "hint", "货币，直接到账")); return; }
            const detail = await (full ? detailOf(item.id) : getItemDisplay(item.id)).catch(() => null);
            if (row.asked !== now) return;
            if (!detail) { box.replaceChildren(el("span", "hint", "没有读到属性")); return; }
            const facts = [kindOf(detail), detail.level ? "Lv." + detail.level : "", detail.jobLabel].filter(Boolean).join(" · ");
            box.replaceChildren(el("div", "", facts));
            if (!full) return;
            const fields = detail.fields ?? {}, plain = value => Array.isArray(value) ? value.join(" / ") : value;
            const stats = el("div", "gm-book-stats");
            for (const [name, label] of Object.entries(equipmentStatLabels)) if (fields[name]?.length) { const fact = el("span", "", label + " "); fact.append(el("b", "", plain(fields[name]))); stats.append(fact); }
            const texts = [...new Set([detail.description, ...["basic explain", "explain", "level section explain"].map(name => plain(fields[name]))].map(text => text?.trim()).filter(Boolean))];
            box.append(stats, ...texts.map(text => { const line = el("p"); appendItemText(line, text); return line; }));
        }
        function limitLine(row) {
            const box = el("label", "gm-book-limit", "每个账号限购"), period = select("每个账号限购", limits.map((text, value) => [value, text])), times = el("input", "count");
            const change = values => { saving = saving.then(() => send(row, {costs:row.offer.costs, reward:row.offer.reward, chance:row.offer.chance, ...values})).then(() => refresh(row)); };
            period.value = row.offer.limit;
            times.value = row.offer.limitCount || 1;
            times.hidden = !row.offer.limit;
            times.setAttribute("aria-label", "限购次数");
            period.onchange = () => change({limit:Number(period.value), limitCount:period.value === "0" ? 0 : row.offer.limitCount || 1});
            times.onchange = () => { if (whole(times.value)) change({limitCount:whole(times.value)}); else times.value = row.offer.limitCount; };
            box.append(period, times);
            return box;
        }
        function build(row) {
            const goods = el("div", "gm-book-goods"), about = el("div", "gm-book-about"), needs = el("div", "gm-book-needs");
            const check = row.offer ? selection.checkbox(row) : null;
            check?.addEventListener("keydown", event => event.stopPropagation());
            return {
                cells:[check, goods, about, needs],
                mount(node) {
                    Object.assign(row, {node, goods, info:about, needs});
                    paint(row);
                    // VXE 在第一列挂载时通知业务行，表单列稍后才插入。
                    queueMicrotask(() => {
                        if (row.node !== node || !node.isConnected) return;
                        mark(row);
                        if (pendingReveal?.row === row) {
                            pendingReveal.reveal();
                            pendingReveal = null;
                        }
                    });
                }
            };
        }
        // VXE 持有 tr，切换同页的编辑行时只更新单元格内容，失焦监听只绑定一次。
        body.addEventListener("focusout", event => {
            const row = open, node = row?.node;
            if (!node?.contains(event.target)) return;
            closeMenu();
            setTimeout(() => {
                const focus = document.activeElement;
                if (!page.inert && row === open && row.node === node && !node.contains(focus) &&
                    !focus?.closest(".gm-bulk-switch,.gm-bulk-check,.gm-confirm-host")) commit(row);
            });
        });
        function paint(row) {
            const {node, goods, info:about, needs} = row, full = row === open, value = read(row);
            node.onclick = node.onkeydown = null;
            goods.replaceChildren();
            about.replaceChildren();
            needs.replaceChildren();
            row.about = el("div");
            row.note = el("p", "gm-loop-warning");
            row.materials = null;
            node.classList.toggle("gm-row-active", full);
            node.setAttribute("aria-expanded",String(full));
            node.tabIndex = -1;
            about.append(row.about);
            if (full) {
                goods.append(slot(row, REWARD));
                if (row.offer) about.append(limitLine(row));
                if (recipe) {
                    const rate = el("label", "gm-book-rate", "成功概率");
                    rate.append(field(row, CHANCE), el("span", "", "%"), el("small", "hint", "没成功材料也会收走"));
                    needs.append(rate);
                }
                row.materials = el("div", "gm-book-materials");
                for (let n = 0; n < materialsOf(row); n++) row.materials.append(slot(row, n * 2));
                needs.append(row.materials);
            } else {
                const reward = value.reward ?? lookup(row.cells[REWARD].trim(), false), name = el("div", "gm-book-title");
                name.append(el("span", "rarity-" + (reward?.rarity ?? 0), nameRow(row) + (value.reward?.count > 1 ? " ×" + num(value.reward.count) : "")), el("small", "", reward?.kind === ITEM ? reward.id : ""));
                goods.append(icon(reward), name);
                if (value.costs) {
                    const sum = el("div", "gm-book-sum");
                    value.costs.forEach((line, n) => sum.append(...(n ? ["＋"] : []), part(line)));
                    if (value.chance < 10000) sum.append(el("b", "gm-book-chance", percent(value.chance) + "%"));
                    needs.append(sum);
                }
                node.tabIndex = 0;
                node.onclick = () => show(row, false);
                node.onkeydown = event => {
                    if (event.key === "Enter") { event.preventDefault(); show(row, false, true); }
                };
            }
            if (row.offer && !row.offer.onSale) about.prepend(window.GmUI.status("已下架"));
            needs.append(row.note);
            describe(row);
        }

        // ── 可视化商店 ──
        function tile(row) {
            const node = el("div", "gm-shelf-tile"), main = button("", () => show(row), "gm-shelf-item"), text = el("span", "gm-shelf-text"), value = read(row), reward = value.reward ?? lookup(row.cells[REWARD].trim(), false);
            const off = button("×", () => { saving = saving.then(() => remove(row)); }, "gm-shelf-off");
            row.tile = node;
            text.append(el("span", "rarity-" + (reward?.rarity ?? 0), nameRow(row) + (value.reward?.count > 1 ? " ×" + num(value.reward.count) : "")),
                el("small", "", value.costs ? (value.chance < 10000 ? percent(value.chance) + "% · " : "") + value.costs.map(say).join(" + ") : "还没填完"));
            main.append(icon(reward), text);
            off.title = "下架";
            off.setAttribute("aria-label", "下架" + nameRow(row));
            node.append(main, off);
            node.classList.toggle("open", row === open);
            node.classList.toggle("bad", !value.costs);
            if (row.offer && !row.offer.onSale) {
                node.classList.add("off");
                node.append(button("重新上架", () => { saving = saving.then(() => send(row, {costs:row.offer.costs, reward:row.offer.reward, chance:row.offer.chance, onSale:true})).then(() => refresh(row)); }, "gm-shelf-on"));
            }
            if (row.offer) {
                main.title = recipe ? "点开看配方，拖动换顺序" : "点开看配方，拖动换顺序，拖到标签上归类";
                drag(main, {offer:row.offer, recipe}, node);
                drop(node, () => dragging.offer && dragging.recipe === recipe && dragging.offer.id !== row.offer.id,
                    () => reorder("self-loop/order", offers, offers.find(offer => offer.id === dragging.offer.id), offers.find(offer => offer.id === row.offer.id)));
            }
            return node;
        }
        function refresh(row) {
            if (!row.node?.isConnected) return;
            row.tile.replaceWith(tile(row));
            if (row !== open || !row.node.classList.contains("gm-row-active") || !row.node.contains(document.activeElement)) paint(row);
            mark(row);
        }
        function draw() {
            const last = Math.max(0, Math.ceil(rows.length / PAGE) - 1), scroll = [body, grid].map(box => [box, box.scrollTop]);
            at = Math.min(at, last);
            const shown = rows.slice(at * PAGE, (at + 1) * PAGE), plus = button("", () => add(), "gm-shelf-add");
            selection.begin(rows.filter(row => row.offer), shown.filter(row => row.offer));
            plus.append(el("b", "", "＋"), el("span", "", recipe ? "添加配方" : "添加商品"));
            grid.replaceChildren(plus, ...shown.map(tile));
            body.style.setProperty("--gm-row-offset", at * PAGE);
            setRows(body, shown.map(build), `还没有内容，点“＋”${recipe ? "添加配方" : "添加商品"}。`);
            for (const [box, top] of scroll) box.scrollTop = top;
            pages.update(rows.length, at * PAGE);
        }
        function turn(to) { at = to; draw(); body.scrollTop = grid.scrollTop = 0; }
        function show(row, jump = true, focus = false) {
            const old = open;
            open = row;
            at = Math.floor(rows.indexOf(row) / PAGE);
            if (old && old !== row && (old.dirty || blank(old))) commit(old);
            // 同页只换选中的配方和之前展开的行，避免重新创建整页图标和输入框。
            function reveal() {
                if (open !== row || !row.node?.isConnected) return;
                if (jump) body.scrollTop = row.node.offsetTop;
                row.node.scrollIntoView({block:"nearest", inline:"nearest"});
                if (focus) row.goods.querySelector("input[data-column]")?.focus();
            }
            if (!row.node?.isConnected) {
                pendingReveal = {row, reveal};
                draw();
            }
            else {
                if (old && old !== row) refresh(old);
                refresh(row);
                reveal();
            }
        }
        function add() {
            let row = rows.find(other => !other.offer && blank(other));
            if (!row) rows.push(row = {offer:null, cells:Array(CHANCE + 1).fill("")});
            show(row, true, true);
        }
        // 服务端的内容重新铺一遍；填了一半或者没存上的行留着。
        function fill() {
            selection.clear();
            const drafts = rows.filter(row => row.dirty && !blank(row)), kept = new Map(drafts.filter(row => row.offer).map(row => [row.offer.id, row])), was = open;
            const shown = offers.filter(row => row.recipe === recipe && (recipe || (!tag || row.tag === tag) && (job < 0 || row.jobs >> job & 1)));
            rows = [...shown.map(offer => ({cells:cellsOf(offer), ...kept.get(offer.id), offer})), ...drafts.filter(row => !row.offer)];
            open = was && (rows.find(row => row === was || row.offer && row.offer.id === was.offer?.id) ?? null);
            draw();
        }
        // 回车到下一格，最后一格回车就保存。
        function step(input) {
            const all = [...input.closest("tr").querySelectorAll("input[data-column]")], next = all[all.indexOf(input) + 1];
            if (next) next.focus(); else input.blur();
        }
        function key(event) {
            const down = event.key === "ArrowDown", up = event.key === "ArrowUp", enter = event.key === "Enter";
            if (event.isComposing || !enter && (menu.hidden || !down && !up && event.key !== "Escape")) return;
            event.preventDefault();
            if (menu.hidden) step(event.target);
            else if (enter) choose(picks[picked]);
            else if (event.key === "Escape") closeMenu();
            else markMenu(picked + (down ? 1 : -1));
        }
        // 从 Excel 粘贴：第一行填进这一格往后，其余每行新加一件。列的顺序是总物品、数量、（概率、）材料、数量……
        async function paste(event, row, column) {
            const text = event.clipboardData.getData("text/plain").replace(/\r/g, "").replace(/\n$/, "");
            if (!/[\t\n]/.test(text)) return;
            event.preventDefault();
            const places = [REWARD, REWARD + 1, ...(recipe ? [CHANCE] : []), ...Array(recipe ? REWARD : 2).keys()], from = places.indexOf(column), touched = [];
            text.split("\n").forEach((line, n) => {
                const target = n ? {offer:null, cells:Array(CHANCE + 1).fill("")} : row;
                line.split("\t").forEach((value, k) => { if (places[from + k] !== undefined) target.cells[places[from + k]] = value.trim(); });
                Object.assign(target, {dirty:true, error:""});
                if (n) rows.push(target);
                touched.push(target);
            });
            draw();
            for (const target of touched) await commit(target);
            draw();
        }
        return {page, shelf, fill};
    }

    const sell = sheet(false), recycle = sheet(true);
    const tagBar = el("div", "gm-shop-tags"), jobPick = select("按职业筛选", []);
    jobPick.onchange = () => { job = Number(jobPick.value); sell.fill(); };
    sell.shelf.prepend(tagBar);

    // 拖动：source 是正在拖的商品或标签，松手时由目标决定做什么。
    function drag(handle, source, image = handle) {
        handle.draggable = true;
        handle.ondragstart = event => {
            dragging = source;
            event.dataTransfer.setData("text/plain", "");
            event.dataTransfer.effectAllowed = "move";
            event.dataTransfer.setDragImage(image, 10, 10);
        };
        handle.ondragend = () => { dragging = null; };
    }
    function drop(node, accepts, work) {
        node.ondragenter = node.ondragover = event => { if (!dragging || !accepts()) return; event.preventDefault(); node.classList.add("drop"); };
        node.ondragleave = event => { if (!node.contains(event.relatedTarget)) node.classList.remove("drop"); };
        node.ondrop = event => { event.preventDefault(); node.classList.remove("drop"); if (dragging && accepts()) work(); };
    }
    async function reorder(path, rows, from, to) {
        const ids = rows.map(row => row.id);
        ids.splice(rows.indexOf(to), 0, ...ids.splice(rows.indexOf(from), 1));
        await saving;
        await run(path, {ids});
        await load();
    }
    async function move(offer, id) {
        if (offer.tag === id) return;
        await saving;
        await run(`self-loop/${offer.id}/tag`, {tag:id});
        await load();
    }
    function editTag(row) {
        const {box, body:content, foot} = dialog(row ? "标签改名" : "新标签", () => {}), name = el("input"), problem = el("p", "gm-loop-warning");
        name.value = row?.name ?? "";
        name.maxLength = 4;
        name.placeholder = "最多 4 个字，例如：武器";
        name.setAttribute("aria-label", "标签名");
        const submit = button("保存", async () => {
            try {
                const reply = await api("self-loop/tags", {id:row?.id ?? 0, name:name.value});
                tag = reply.id;
                message(reply.message);
                GmUI.closeModal(box);
                await load();
            } catch (error) { problem.textContent = error.message; }
        }, "primary");
        name.onkeydown = event => { if (event.key === "Enter") { event.preventDefault(); submit.click(); } };
        content.append(name, el("p", "hint", "游戏里显示在“商店”右边。那一条不宽，名字越短放得越多。"), problem);
        foot.append(submit);
        name.focus();
    }
    function drawTags() {
        const goods = offers.filter(row => !row.recipe), chosen = tags.find(row => row.id === tag);
        if (!chosen) tag = 0;
        const tab = (id, text) => {
            const node = button(`${text} ${id ? goods.filter(row => row.tag === id).length : goods.length}`, () => { tag = id; drawTags(); sell.fill(); }, "gm-shop-tag");
            node.setAttribute("aria-pressed", tag === id);
            return node;
        };
        const all = tab(0, "全部");
        all.title = "拖到这里就是取消分类";
        drop(all, () => !dragging.recipe && dragging.offer?.tag, () => move(dragging.offer, 0));
        const nodes = tags.map(row => {
            const node = tab(row.id, row.name);
            node.title = "拖动换标签顺序，也可以把商品拖进来";
            drag(node, {tag:row});
            drop(node, () => dragging.offer && !dragging.recipe || (dragging.tag && dragging.tag !== row),
                () => dragging.offer ? move(dragging.offer, row.id) : reorder("self-loop/tags/order", tags, dragging.tag, row));
            return node;
        });
        const tools = !chosen ? [] : [button("改名", () => editTag(chosen)), button("删除标签", async () => {
            if (!await GmUI.confirm(`删除标签“${chosen.name}”？里面的商品不会删除，只是变成没有分类。`)) return;
            await saving;
            await run(`self-loop/tags/${chosen.id}/delete`, {});
            await load();
        }, "danger")];
        jobPick.replaceChildren(new Option("全部职业", -1), ...jobs.map((text, value) => new Option(text, value)));
        jobPick.value = job;
        tagBar.replaceChildren(all, ...nodes, button("＋ 新标签", () => editTag()), ...tools, jobPick);
    }
    // ── 记录 ──
    const log = el("section", "gm-shop-log"), ledgerBox = el("section", "gm-column"), side = el("section", "gm-column gm-shop-side"), ledgerHead = el("div", "gm-column-head");
    const query = search("账号、角色、UID、物品或编号", () => ledger.reset()), state = select("记录状态", [["", "全部"], ...states.map((text, value) => [value, text])]);
    state.onchange = () => ledger.reset();
    ledgerHead.append(el("strong", "", "购买和回收记录"), state, button("刷新", () => load()));
    ledgerBox.append(ledgerHead, query);
    log.append(ledgerBox, side);
    const ledger = list(ledgerBox, {
        label:"购买和回收记录", rowHeight:72, minWidth:380, empty:"还没有人买过或回收过",
        load:(offset, limit) => api("self-loop/exchanges?" + new URLSearchParams({q:query.value.trim(), state:state.value, offset, limit})),
        render(row) {
            const node = el("div", "gm-row"), result = el("small", "gm-row-side", row.state === 1 && !row.reward.count ? "没中" : states[row.state]), won = row.reward.count > 0,
                trade = `交 ${row.costs.map(say).join(" + ")}，${won ? "得 " + say(row.reward) : "没有成功"}`;
            result.dataset.on = row.state === 1;
            result.dataset.state = row.state;
            node.append(el("span", "gm-row-name", `${row.character}（${row.account}）`), result, el("small", "gm-row-meta", trade),
                el("small", "gm-row-meta", `${time(row.created)} · UID ${row.uid} · 编号 ${row.id.slice(0, 8).toUpperCase()}`));
            node.title = [trade, row.reason, "完整编号 " + row.id].filter(Boolean).join("\n");
            if (row.state === 0) result.replaceWith(button("标记已处理", async () => {
                if (!await GmUI.confirm(`${row.character}：${trade}。结果没有确认。\n\n请先看玩家背包：东西扣了但没收到，就用“发送邮件”补一次；已经收到就不用补。\n\n标记后不能再标第二次。确定已核对？`)) return;
                await run(`self-loop/exchanges/${row.id}/handle`, {});
                await load();
            }));
            return node;
        }
    });
    const freezes = el("div", "gm-loop-alerts"), staffRows = el("div"), staffAdd = el("form", "gm-loop-line"), staffName = el("input"), staffSave = el("button", "", "添加");
    staffName.placeholder = "登录账号";
    staffName.setAttribute("aria-label", "可以上架的登录账号");
    staffSave.type = "submit";
    staffAdd.append(staffName, staffSave);
    staffAdd.onsubmit = async event => {
        event.preventDefault();
        if (staffName.value.trim() && await run("self-loop/managers", {account:staffName.value.trim()})) { staffName.value = ""; await load(); }
    };
    side.append(el("strong", "", "冻结的账号"), freezes, el("strong", "", "游戏内管理员"), el("p", "hint", "这些账号在游戏里打开商店，会多出一行“管理”，点几下就能上架和下架。"), staffRows, staffAdd);
    function drawLog(shelf) {
        freezes.replaceChildren(...shelf.freezes.map(row => {
            const node = el("div", "gm-loop-alert");
            node.title = `${row.reason}\n${time(row.created)}`;
            node.append(el("span", "", `${row.account || "未知账号"}（UID ${row.uid}）`), el("small", "", row.reason), button("解冻", async () => {
                if (!await GmUI.confirm(`解冻 ${row.account}（UID ${row.uid}）？\n\n冻结原因：${row.reason}`)) return;
                await run(`self-loop/freezes/${row.uid}/delete`, {});
                await load();
            }));
            return node;
        }));
        if (!shelf.freezes.length) freezes.append(el("p", "hint", "没有"));
        staffRows.replaceChildren(...shelf.managers.map(row => {
            const node = el("div", "gm-loop-manager");
            node.append(el("span", "", `${row.account}（UID ${row.uid}）`), button("移除", async () => { await run(`self-loop/managers/${row.uid}/delete`, {}); await load(); }));
            return node;
        }));
    }

    // ── 顶部 ──
    const pages = {sell:sell.page, recycle:recycle.page, log}, bar = el("div", "gm-shop-bar"), alerts = el("div", "gm-shop-alerts"), power = el("label", "gm-check gm-shop-power"), enabled = el("input"), powerText = el("span");
    enabled.type = "checkbox";
    enabled.disabled = true;
    power.append(enabled, powerText);
    const tabs = [["sell","商店"],["recycle","回收"],["log","记录"]];
    const renderTabs = () => GmUI.widget("sections",bar,{label:"自循环商店",items:tabs,value:view,
        change:show,attr:"data-view",buttonClass:"gm-shop-tab"});
    const reload = button("刷新", () => load());
    const actions = el("div", "gm-tools gm-shop-actions");
    renderTabs();
    actions.append(bar, power, reload);
    panel.append(actions, alerts, ...Object.values(pages));
    const stale = new Set();
    function show(key) {
        view = key;
        renderTabs();
        for (const [name, node] of Object.entries(pages)) node.hidden = name !== key;
        if (stale.delete(key)) (key === "sell" ? sell : recycle).fill();
        if (key === "log") ledger.refresh();
    }
    function drawPower() {
        powerText.textContent = enabled.checked ? "商店营业中" : "商店已关闭";
        power.title = "关闭后停止购买和回收，切换后立即生效";
        power.dataset.on = enabled.checked;
    }
    function drawAlerts(shelf) {
        const nodes = [];
        if (shelf.pending) nodes.push(button(`有 ${shelf.pending} 笔结果没确认，点这里核对`, () => { state.value = "0"; show("log"); ledger.reset(); }));
        if (shelf.freezes.length) nodes.push(button(shelf.freezes.length > 1 ? `有 ${shelf.freezes.length} 个账号被冻结，可能是程序问题，建议先关店查清` : "有 1 个账号被冻结，点这里查看", () => show("log")));
        alerts.replaceChildren(...nodes);
    }
    enabled.onchange = async () => {
        const value = enabled.checked;
        enabled.disabled = true;
        if (!await run("self-loop/enabled", {enabled:value})) enabled.checked = !value;
        drawPower();
        enabled.disabled = false;
    };
    let loaded = false;
    async function load() {
        if (reload.disabled) return;
        reload.disabled = true;
        let shelf;
        try { await saving; shelf = await api("self-loop"); }
        catch (error) { message(error.message, "error"); return; }
        finally { reload.disabled = false; }
        ({offers, tags, jobs} = shelf);
        enabled.checked = shelf.enabled;
        enabled.disabled = false;
        drawPower();
        drawAlerts(shelf);
        remember();
        drawTags();
        stale.add("sell");
        stale.add("recycle");
        drawLog(shelf);
        show(view);
        loaded = true;
    }
    onOpen("self-loop", () => {
        if (!loaded) load();
        else if (view === "log") ledger.refresh();
    });
    if (location.hash === "#self-loop") load();
})();
