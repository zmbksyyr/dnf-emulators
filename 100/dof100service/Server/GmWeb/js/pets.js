"use strict";
(() => {
    const actions = document.querySelector(".gm-progression .progression-actions");
    if (!actions) return;
    const {modal, openModal, closeModal, button, grid, setRows} = GmUI;
    const panel = modal("progression-dialog package-dialog pet-dialog");
    panel.setAttribute("aria-labelledby", "pet-title");
    panel.innerHTML = `<div class="progression-heading"><h3 id="pet-title">宠物状态</h3>
        <button type="button" data-close aria-label="关闭">×</button></div>
        <p id="pet-owner"></p>
        <p id="pet-status" role="status"></p>
        <div class="progression-footer"><button type="button" id="pet-reload" class="secondary">重新读取</button>
        <button type="button" data-close class="secondary">关闭</button></div>`;
    const rows = grid(["实例","宠物","等级","经验","饱食度","位置"],"catalog-table");
    rows.id = "pet-rows";
    rows.dataset.cards = "";
    rows.dataset.widths = "48|90|auto|64|90|74|124";
    const status = panel.querySelector("#pet-status");
    status.before(rows);
    document.body.append(panel);
    let owner, version = 0;
    panel.querySelectorAll("[data-close]").forEach(el => el.onclick = () => closeModal(panel));
    panel.addEventListener("close", () => ++version);
    document.addEventListener("dnf100:character-selected", () => {
        if (panel.open && owner !== selected?.id) closeModal(panel);
    });
    const position = pet => pet.equipped ? "穿戴中" : pet.list === 7 ? `宠物栏第 ${pet.slot} 格`
        : pet.list == null ? "—" : `栏 ${pet.list} / ${pet.slot}`;
    async function read() {
        const current = ++version;
        const capabilities = window.GmCapabilities;
        if (capabilities?.loaded && capabilities.implemented("character.creatures") !== true) {
            status.textContent = `未实现：${capabilities.note("character.creatures") || "服务端尚未提供宠物状态"}`;
            setRows(rows, [], "无法读取");
            return;
        }
        status.textContent = "";
        setRows(rows, [], "正在读取…");
        try {
            const data = await api(`characters/${owner}/creatures`);
            if (current !== version) return;
            setRows(rows,data.creatures.map(pet => {
                const name = pet.customName ? `${pet.customName}（${pet.name || "#" + pet.template}）` : pet.name || `宠物 #${pet.template}`;
                return [pet.handle, `${name} · #${pet.template}`, `Lv.${pet.level}`,
                    Number(pet.experience).toLocaleString("zh-CN"), pet.satiety, position(pet)];
            }), "这个角色还没有已孵化的宠物。");
            status.textContent = data.creatures.length ? `共 ${data.creatures.length} 只已孵化宠物（只读）` : "";
        } catch (error) {
            if (current !== version) return;
            setRows(rows, [], "读取失败");
            status.textContent = error.notImplemented ? `未实现：${error.message}` : error.message;
        }
    }
    panel.querySelector("#pet-reload").onclick = read;
    actions.append(button("宠物状态", () => {
        if (!selected) return;
        owner = selected.id;
        panel.querySelector("#pet-owner").textContent = selected.name;
        openModal(panel);
        read();
    }));
})();
