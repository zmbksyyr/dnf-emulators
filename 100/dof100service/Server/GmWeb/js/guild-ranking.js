"use strict";
(() => {
    const el = id => document.getElementById(id);
    const rows = el("gr-items"), previous = el("gr-previous"), save = el("gr-save");
    const rank = value => value > 0 ? `第 ${value} 名` : "无名次";
    let guild = null;

    function input(name, maximum, value, required) {
        const box = document.createElement("input");
        Object.assign(box, {name, type: "number", min: "0", max: String(maximum), step: "1", required, value: value ?? ""});
        if (!required) box.placeholder = "按实际";
        return box;
    }
    function render() {
        const ranking = guild.ranking;
        el("gr-summary").textContent = `当月 ${ranking.currentTotal} 点，预计${rank(ranking.currentRank)}；上月 ${ranking.lastTotal} 点，${rank(ranking.lastRank)}。`;
        previous.value = ranking.previousRank;
        rows.replaceChildren(...ranking.items.map((item, i) => {
            const row = document.createElement("tr");
            for (const content of [item.name, String(item.maximum), String(item.actual),
                input("current" + i, item.maximum, item.current, false), input("last" + i, item.maximum, item.last, true)]) {
                const cell = document.createElement("td");
                cell.append(content);
                row.append(cell);
            }
            return row;
        }));
    }
    document.addEventListener("dnf100:guild-loaded", event => { guild = event.detail; render(); });
    el("gr-form").addEventListener("submit", async event => {
        event.preventDefault();
        const body = {guildId: guild.guildId, previousRank: Number(previous.value)};
        for (const box of rows.querySelectorAll("input")) body[box.name] = box.value === "" ? null : Number(box.value);
        save.disabled = true;
        try {
            const reply = await api("guild-hall/ranking", body);
            guild = reply.hall;
            render();
            message(`公会「${guild.name}」的排名点数已保存，重新打开公会窗口即可看到。`);
        } catch (error) { message(error.message, "error"); }
        finally { save.disabled = false; }
    });
})();
