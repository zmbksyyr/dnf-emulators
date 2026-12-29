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
            <div class="catalog-table-scroll"><gm-grid class="gm-grid catalog-table drop-catalog-equipment" data-headings=""></gm-grid></div>
            <p class="hint drop-catalog-candidates"></p>
            <h4>世界掉落 <code class="drop-catalog-source" data-source="world"></code></h4>
            <div class="catalog-table-scroll"><gm-grid class="gm-grid catalog-table drop-catalog-world" data-headings="怪物等级|整表概率（每只怪）|每级条目数"></gm-grid></div>
            <h4>独立掉落 <code class="drop-catalog-source" data-source="independent"></code></h4>
            <div class="drop-catalog-tools">
                <label>筛选<input type="search" class="drop-catalog-filter" placeholder="怪物或物品名称 / ID"></label>
                <p class="hint drop-catalog-count" role="status"></p>
                <div class="drop-catalog-pager"></div>
            </div>
            <div class="catalog-table-scroll"><gm-grid class="gm-grid catalog-table drop-catalog-independent" data-headings="怪物 / APC|物品 / 权重|单次概率|尝试次数 1–4 人|条件|上限"></gm-grid></div>
            <ul class="hint drop-catalog-notes"></ul>
        </div>`;
    panel.append(root);
    const find = selector => root.querySelector(selector);
    const status = find(".drop-catalog-status"), body = find(".drop-catalog-body");
    const sections = [panel.querySelector("#gm-drop-preview"), panel.querySelector(".drop-form"), root];
    const nav = el("div", "drop-views");
    let data, loading = false, page = 0, generation = 0, matches;
    const views = [["0","副本掉落预览"], ["1","倍率设置"], ["2","原始掉落表"]];
    function showView(key, changed = true) {
        const index = Number(key);
        GmUI.widget("sections",nav,{label:"掉落工具",items:views,value:key,change:showView});
        sections.forEach((section,i)=>{ section.hidden = i !== index; });
        if (!changed) return;
        if (index < 2) sections[index].dispatchEvent(new Event("gm-drop-view-open"));
        if (index === 2 && !data) load();
    }
    panel.prepend(nav);
    showView("0",false);

    const rate = (value, scale) => Number((Math.min(1, value / scale) * 100).toFixed(6)) + "%";
    const range = row => row.minimumLevel === row.maximumLevel ? row.minimumLevel : row.minimumLevel + "–" + row.maximumLevel;
    const label = (name, id) => name && !name.startsWith("name_") && name !== String(id) ? name + " · #" + id : "#" + id;
    function equipment() {
        const table = data.equipment, difficulty = Number(find(".drop-catalog-difficulty").value);
        const grid = find(".drop-catalog-equipment");
        GmUI.setHeaders(grid,["等级","基础值",...data.monsterKinds]);
        GmUI.setRows(grid,table.bands.map(row => [
            range(row), row.basis == null ? "—" : row.basis + " / " + table.scale,
            ...row.probabilities.map(values => rate(values[difficulty],table.scale))
        ]));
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
        GmUI.setRows(find(".drop-catalog-world"),bands.map(row =>
            [range(row), rate(row.probability, data.world.scale) + "（" + row.probability + " / " + data.world.scale + "）", row.rows]));
    }
    const filter = find(".drop-catalog-filter");
    const pager = GmUI.pager(find(".drop-catalog-pager"),{
        label:"独立掉落", prefix:"drop-catalog", size:50, always:true, showCount:false,
        onPage:offset=>{page = offset / pager.size; independent()}
    });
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
        if (!data?.independent) return;
        const {rows, names = {}, scale} = data.independent;
        const term = filter.value.trim().toLowerCase();
        const includes = value => value != null && String(value).toLowerCase().includes(term);
        const inPool = entry => includes(entry.item) || includes(names[entry.item]);
        if (matches?.term !== term) {
            const hits = !term ? rows : rows.filter(row => includes(row.monster) || includes(row.monsterName) ||
                (row.item > 0 && (includes(row.item) || includes(row.itemName))) || row.main?.some(inPool) || row.replacement?.some(inPool));
            matches = {term, hits};
        }
        const {hits} = matches;
        const size = pager.size, pages = Math.max(1, Math.ceil(hits.length / size));
        page = Math.max(0, Math.min(page, pages - 1));
        pager.update(hits.length,page * size);
        find(".drop-catalog-count").textContent = `共 ${rows.length} 行 · 匹配 ${hits.length} 行`;
        const body = find(".drop-catalog-independent");
        body.style.setProperty("--gm-row-offset", page * size);
        GmUI.setRows(body,hits.slice(page * size, (page + 1) * size).map(row => {
            const conditions = [];
            if (row.minimumLevel || row.maximumLevel) conditions.push("Lv." + (row.minimumLevel || 1) + "–" + (row.maximumLevel || "不限"));
            if (row.difficulty >= 0) conditions.push("仅" + data.difficulties[row.difficulty]);
            if (row.refusal) conditions.push(row.refusal);
            const denominator = row.scale ?? scale;
            const chance = el("span", "", row.probabilities.map(value => rate(value, denominator)).join(" / "));
            chance.title = "原始门槛 " + row.probabilities.join(" / ") + "，分母 " + denominator;
            return [(row.apc ? "APC " : "") + label(row.monsterName, row.monster), itemCell(row, names),
                chance, row.counts.join(" / "), conditions.join("，") || "不限", row.resultLimit ?? "—"];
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
            const grid = find(".drop-catalog-independent"), headings = GmUI.gridHeaders(grid);
            headings[2] = "单次概率 · " + data.difficulties.join(" / ");
            GmUI.setHeaders(grid,headings);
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
        const version = generation;
        status.textContent = "正在读取本版掉落表…";
        try {
            const result = await api("drop-catalog");
            if (version !== generation) return;
            data = result;
            matches = null;
            render();
            status.textContent = data.origin === "pvf" ? "当前服务端 PVF · 原始规则只读，不代表每件物品实际到账概率。" : "已读取本地静态目录（只读）。";
        } catch (error) {
            if (version !== generation) return;
            data = null;
            status.textContent = error.message;
            status.append(" ", button("重新读取", load), " ", button("查看副本掉落预览", () => showView("0")));
        } finally {
            loading = false;
            if (version !== generation && !root.hidden && !panel.hidden) load();
        }
    }
    find(".drop-catalog-difficulty").onchange = () => { if (data?.equipment) equipment(); };
    filter.oninput = window.GmPages.debounce(() => { page = 0; independent(); }, 120);
    function invalidate() {
        ++generation;
        matches = data = null;
        if (!root.hidden && !panel.hidden) load();
    }
    panel.querySelector(".drop-reload").addEventListener("click", invalidate);
    document.addEventListener("dnf100:operation-finished", event => {
        if (event.detail.path === "drop-rates" && event.detail.state === "success") invalidate();
    });
})();
