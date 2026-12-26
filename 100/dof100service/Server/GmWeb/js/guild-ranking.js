"use strict";
(() => {
    const el = id => document.getElementById(id);
    const form = el("gr-form"), rows = el("gr-items"), previous = el("gr-previous"), save = el("gr-save");
    const rank = value => value > 0 ? `第 ${value} 名` : "无名次";
    const fmt = value => value.toLocaleString("zh-CN");
    const tools = document.createElement("div");
    tools.className = "ec-toolbar";
    tools.innerHTML = `
        <select aria-label="分配点数的月份" id="gr-period"><option value="current">本月</option><option value="last">上月</option></select>
        <input type="number" min="0" step="1" data-no-slider id="gr-target" aria-label="目标总点数" style="width:11em">
        <button type="button" class="secondary" id="gr-distribute" title="按各项上限的比例分配，替换所选月份的全部六项">按总分分配</button>
        <button type="button" class="secondary" id="gr-full">一键满分</button>
        <button type="button" class="secondary" id="gr-auto">本月恢复按实际</button>
        <button type="button" class="secondary" id="gr-copy">本月复制到上月</button>`;
    const preview = document.createElement("p");
    preview.setAttribute("role", "status");
    form.prepend(tools, preview);
    const period = el("gr-period"), target = el("gr-target");
    previous.dataset.noSlider = "";
    let guild = null, saving = false, fields = [];

    function input(item, i, month) {
        const box = document.createElement("input");
        const last = month === "last";
        Object.assign(box, {name: month + i, type: "number", min: "0", max: String(item.maximum), step: "1",
            required: last, value: item[month] ?? ""});
        box.dataset.noSlider = "";
        box.setAttribute("aria-label", item.name + (last ? "上月点数" : "本月覆盖点数"));
        if (!last) box.placeholder = "按实际 " + item.actual;
        return box;
    }
    const currentValue = f => f.current.value === "" ? f.item.actual : Number(f.current.value);
    function update() {
        if (!guild) return;
        const current = fields.reduce((sum, f) => sum + currentValue(f), 0);
        const last = fields.reduce((sum, f) => sum + Number(f.last.value), 0);
        const overrides = fields.filter(f => f.current.value !== "").length;
        const changed = fields.some(f => f.current.value !== String(f.item.current ?? "") || f.last.value !== String(f.item.last))
            || previous.value !== String(guild.ranking.previousRank);
        preview.textContent = fields.some(f => !f.current.validity.valid || !f.last.validity.valid)
            ? "请按各项上限填写非负整数，上月点数不能留空。"
            : `${changed ? "未保存 · " : ""}本月 ${fmt(current)} 点（${overrides} 项手动覆盖） · 上月 ${fmt(last)} 点${last ? "" : "（游戏名次显示为 —）"} · 单月上限 ${fmt(Number(target.max))} 点`;
    }
    function writable() {
        return guild && !saving && window.DNF100GMContext?.getStatus?.()?.adminReady === true;
    }
    function sync() {
        save.disabled = !writable();
    }
    function fill(month, values) {
        fields.forEach((f, i) => { f[month].value = values[i] ?? ""; });
        update();
    }
    function distribute() {
        if (!guild || saving) return;
        if (!target.reportValidity() || target.value === "") {
            if (target.value === "") { message("请先输入目标总点数。", "error"); target.focus(); }
            return;
        }
        // 用累计值取整后的差额分配，保证合计精确且各项不超上限。
        const ratio = Number(target.value) / Number(target.max);
        let capacity = 0, allocated = 0;
        fill(period.value, fields.map(({item}) => {
            capacity += item.maximum;
            const subtotal = Math.round(capacity * ratio);
            const score = subtotal - allocated;
            allocated = subtotal;
            return score;
        }));
    }
    el("gr-distribute").onclick = distribute;
    el("gr-full").onclick = () => fill(period.value, fields.map(f => f.item.maximum));
    el("gr-auto").onclick = () => fill("current", []);
    el("gr-copy").onclick = () => {
        if (fields.every(f => f.current.reportValidity())) fill("last", fields.map(currentValue));
    };
    target.addEventListener("keydown", e => {
        if (e.key === "Enter") { e.preventDefault(); distribute(); }
    });
    form.addEventListener("input", update);
    function render() {
        const ranking = guild.ranking;
        el("gr-summary").textContent = `已保存：本月 ${fmt(ranking.currentTotal)} 点，预计${rank(ranking.currentRank)}；上月 ${fmt(ranking.lastTotal)} 点，${rank(ranking.lastRank)}。游戏大字名次按上月总分排序。快捷操作只填表，点击「保存排名点数」后生效。`;
        previous.value = ranking.previousRank;
        target.max = String(ranking.items.reduce((sum, item) => sum + item.maximum, 0));
        target.value = "";
        target.placeholder = "目标总分 0–" + target.max;
        period.value = "current";
        fields = ranking.items.map((item, i) => ({item, current: input(item, i, "current"), last: input(item, i, "last")}));
        rows.replaceChildren(...fields.map(({item, current, last}) => {
            const row = document.createElement("tr");
            for (const content of [item.name, fmt(item.maximum), fmt(item.actual), current, last]) {
                const cell = document.createElement("td");
                cell.append(content);
                row.append(cell);
            }
            return row;
        }));
        update();
        sync();
    }
    function reset() {
        guild = null;
        fields = [];
        sync();
    }
    document.addEventListener("dnf100:guild-loading", reset);
    document.addEventListener("dnf100:character-selected", reset);
    document.addEventListener("dnf100:state-changed", sync);
    document.addEventListener("dnf100:guild-loaded", event => {
        reset();
        guild = event.detail;
        form.hidden = !guild?.ranking;
        if (!form.hidden) render();
    });
    sync();
    form.addEventListener("submit", async event => {
        event.preventDefault();
        if (!writable()) return;
        const selected = guild;
        const body = {guildId: selected.guildId, previousRank: Number(previous.value), expected: selected.ranking};
        for (const box of rows.querySelectorAll("input")) body[box.name] = box.value === "" ? null : Number(box.value);
        saving = true;
        sync();
        const controls = form.querySelectorAll("input, select, button[type=button]");
        for (const control of controls) control.disabled = true;
        try {
            const reply = await api("guild-hall/ranking", body);
            if (guild !== selected) return;
            document.dispatchEvent(new CustomEvent("dnf100:guild-edited", {detail:reply.hall}));
            message(`公会「${guild.name}」的排名点数已保存，重新打开公会窗口即可看到。`);
        } catch (error) {
            if (guild === selected) message(error.message, "error");
        } finally {
            for (const control of controls) control.disabled = false;
            saving = false;
            sync();
        }
    });
})();
