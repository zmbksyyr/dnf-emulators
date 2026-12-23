"use strict";
(() => {
    const panel = document.querySelector('[data-panel="drop-rates"]');
    if (!panel) return;
    const {el, button} = window.GmPages;
    const root = el("section", "drop-catalog");
    root.id = "gm-drop-tables";
    root.hidden = true;
    root.setAttribute("aria-label", "本版掉落表");
    root.innerHTML = `
        <p class="hint drop-catalog-status" role="status"></p>
        <div class="drop-catalog-body" hidden>
            <h4>普通装备 <code class="drop-catalog-source" data-source="equipment"></code></h4>
            <div class="drop-catalog-tools"><label>难度<select class="drop-catalog-difficulty"></select></label><p class="hint drop-catalog-scale"></p></div>
            <div class="catalog-table-scroll"><table class="catalog-table drop-catalog-equipment"><thead></thead><tbody></tbody></table></div>
            <p class="hint drop-catalog-candidates"></p>
            <h4>世界掉落 <code class="drop-catalog-source" data-source="world"></code></h4>
            <div class="catalog-table-scroll"><table class="catalog-table drop-catalog-world">
                <thead><tr><th>怪物等级</th><th>整表概率（每只怪）</th><th>每级条目数</th></tr></thead><tbody></tbody></table></div>
            <h4>独立掉落 <code class="drop-catalog-source" data-source="independent"></code></h4>
            <div class="drop-catalog-tools">
                <label>筛选<input type="search" class="drop-catalog-filter" placeholder="怪物或物品名称 / ID"></label>
                <p class="hint drop-catalog-count" role="status"></p>
                <button type="button" class="secondary drop-catalog-prev">上一页</button>
                <button type="button" class="secondary drop-catalog-next">下一页</button>
            </div>
            <div class="catalog-table-scroll"><table class="catalog-table drop-catalog-independent">
                <thead><tr><th>怪物 / APC</th><th>物品 / 权重</th><th>单次概率</th><th>尝试次数<br>1–4 人</th><th>条件</th><th>上限</th></tr></thead>
                <tbody></tbody></table></div>
            <ul class="hint drop-catalog-notes"></ul>
        </div>`;
    panel.append(root);
    const find = selector => root.querySelector(selector);
    const status = find(".drop-catalog-status"), body = find(".drop-catalog-body");
    const sections = [panel.querySelector("#gm-drop-preview"), panel.querySelector(".drop-form"), root];
    const nav = el("div", "drop-views");
    nav.setAttribute("role", "group");
    nav.setAttribute("aria-label", "掉落工具");
    let data, loading = false, page = 0;
    const views = ["副本掉落预览", "倍率设置", "原始掉落表"].map((text, index) =>
        button(text, () => {
            sections.forEach((section, i) => {
                section.hidden = i !== index;
                views[i].setAttribute("aria-pressed", String(i === index));
            });
            if (index === 0) sections[0].dispatchEvent(new Event("gm-drop-view-open"));
            if (index === 2 && !data) load();
        }));
    nav.append(...views);
    panel.prepend(nav);
    sections.forEach((section, i) => {
        section.hidden = i !== 0;
        views[i].setAttribute("aria-pressed", String(i === 0));
    });

    const rate = (value, scale) => Number((Math.min(1, value / scale) * 100).toFixed(6)) + "%";
    const range = row => row.minimumLevel === row.maximumLevel ? row.minimumLevel : row.minimumLevel + "–" + row.maximumLevel;
    const label = (name, id) => name && !name.startsWith("name_") && name !== String(id) ? name + " · #" + id : "#" + id;
    function line(...values) {
        const tr = el("tr");
        for (const value of values) tr.insertCell().append(value);
        return tr;
    }
    function equipment() {
        const table = data.equipment, difficulty = Number(find(".drop-catalog-difficulty").value);
        const head = el("tr");
        head.append(...["等级", "基础值", ...data.monsterKinds].map(name => el("th", "", name)));
        find(".drop-catalog-equipment thead").replaceChildren(head);
        find(".drop-catalog-equipment tbody").replaceChildren(...table.bands.map(row =>
            line(range(row), row.basis == null ? "—" : row.basis + " / " + table.scale,
                ...row.probabilities.map(values => rate(values[difficulty], table.scale)))));
        find(".drop-catalog-scale").textContent = "单人 · 已乘难度与种类系数，未乘全服倍率。读取时装备倍率 " + data.equipmentDropPercent + "%。";
        find(".drop-catalog-candidates").textContent = table.candidates?.length ?
            "生成权重大于 0 的装备候选：" + table.candidates.map(item => item.name + " " + item.count.toLocaleString("zh-CN") + " 件").join(" · ") :
            "未加载装备候选池，仅显示原始概率。";
    }
    function world() {
        const bands = [];
        for (const row of data.world.levels) {
            const last = bands.at(-1);
            if (last && last.maximumLevel + 1 === row.minimumLevel && last.probability === row.probability && last.rows === row.rows)
                last.maximumLevel = row.maximumLevel;
            else bands.push({...row});
        }
        find(".drop-catalog-world tbody").replaceChildren(...bands.map(row =>
            line(range(row), rate(row.probability, data.world.scale) + "（" + row.probability + " / " + data.world.scale + "）", row.rows)));
    }
    const prev = find(".drop-catalog-prev"), next = find(".drop-catalog-next"), filter = find(".drop-catalog-filter");
    function itemCell(row, names) {
        if (!row.main?.length) return row.mode === 1 ? "列表按权重抽（" + row.pool + " 行）" :
            row.item > 0 ? label(row.itemName, row.item) : "—";
        const details = el("details");
        details.append(el("summary", "", "权重列表（" + row.main.length + "）"));
        const show = (title, entries) => {
            details.append(el("strong", "", title));
            for (const entry of entries) details.append(el("div", "", label(names[entry.item], entry.item) + " × " + entry.weight));
        };
        details.ontoggle = () => {
            if (!details.open || details.childElementCount > 1) return;
            show("基础权重", row.main);
            if (row.replacement?.length) show("地狱替换 · 副本 " + row.dungeonConditions.join("、"), row.replacement);
        };
        return details;
    }
    function independent() {
        const {rows, names = {}, scale} = data.independent;
        const term = filter.value.trim().toLowerCase();
        const includes = value => value != null && String(value).toLowerCase().includes(term);
        const inPool = entry => includes(entry.item) || includes(names[entry.item]);
        const hits = !term ? rows : rows.filter(row => includes(row.monster) || includes(row.monsterName) ||
            (row.item > 0 && (includes(row.item) || includes(row.itemName))) || row.main?.some(inPool) || row.replacement?.some(inPool));
        const size = 50, pages = Math.max(1, Math.ceil(hits.length / size));
        page = Math.max(0, Math.min(page, pages - 1));
        prev.disabled = page === 0;
        next.disabled = page === pages - 1;
        find(".drop-catalog-count").textContent = `共 ${rows.length} 行 · 匹配 ${hits.length} 行 · 第 ${page + 1} / ${pages} 页`;
        find(".drop-catalog-independent tbody").replaceChildren(...hits.slice(page * size, (page + 1) * size).map(row => {
            const conditions = [];
            if (row.minimumLevel || row.maximumLevel) conditions.push("Lv." + (row.minimumLevel || 1) + "–" + (row.maximumLevel || "不限"));
            if (row.difficulty >= 0) conditions.push("仅" + data.difficulties[row.difficulty]);
            if (row.refusal) conditions.push(row.refusal);
            const denominator = row.scale ?? scale;
            const chance = el("span", "", row.probabilities.map(value => rate(value, denominator)).join(" / "));
            chance.title = "原始门槛 " + row.probabilities.join(" / ") + "，分母 " + denominator;
            return line((row.apc ? "APC " : "") + label(row.monsterName, row.monster), itemCell(row, names),
                chance, row.counts.join(" / "), conditions.join("，") || "不限", row.resultLimit ?? "—");
        }));
    }
    function render() {
        for (const source of root.querySelectorAll(".drop-catalog-source"))
            source.textContent = data[source.dataset.source]?.source ?? "目录未提供这张表";
        const difficulty = find(".drop-catalog-difficulty");
        const selected = difficulty.selectedIndex;
        difficulty.replaceChildren(...data.difficulties.map((name, i) => new Option(name, String(i))));
        if (selected >= 0 && selected < difficulty.length) difficulty.selectedIndex = selected;
        if (data.equipment) equipment();
        if (data.world) world();
        if (data.independent) {
            find(".drop-catalog-independent th:nth-child(3)").textContent = "单次概率 · " + data.difficulties.join(" / ");
            independent();
        }
        find(".drop-catalog-notes").replaceChildren(...(data.notes || []).map(text => el("li", "", text)),
            el("li", "", "读取时世界掉落倍率 " + data.worldDropPercent + "%，未计入原表。"));
        body.hidden = false;
    }
    async function load() {
        if (loading) return;
        body.hidden = true;
        const caps = window.GmCapabilities;
        if (caps?.loaded && !caps.implemented("drop.catalog")) {
            status.textContent = "未实现：" + (caps.note("drop.catalog") || "服务端尚未提供掉落目录");
            return;
        }
        loading = true;
        status.textContent = "正在读取本版掉落表…";
        try {
            data = await api("drop-catalog");
            render();
            status.textContent = data.origin === "pvf" ? "当前服务端 PVF · 原始规则只读，不代表每件物品实际到账概率。" : "已读取本地静态目录（只读）。";
        } catch (error) {
            data = null;
            status.textContent = error.message;
            status.append(" ", button("重新读取", load), " ", button("查看副本掉落预览", () => views[0].click()));
        } finally { loading = false; }
    }
    find(".drop-catalog-difficulty").onchange = () => { if (data?.equipment) equipment(); };
    filter.oninput = () => { page = 0; independent(); };
    prev.onclick = () => { page--; independent(); };
    next.onclick = () => { page++; independent(); };
    panel.querySelector(".drop-reload").addEventListener("click", () => { data = null; });
    document.addEventListener("dnf100:operation-finished", event => {
        if (event.detail.path === "drop-rates" && event.detail.state === "success") data = null;
    });
})();
