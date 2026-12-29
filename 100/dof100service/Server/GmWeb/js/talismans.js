"use strict";
(() => {
    const heading = document.querySelector(".inventory-manager .inventory-heading");
    if (!heading) return;
    const {modal, openModal, closeModal, button, grid, setRows} = GmUI;
    const panel = modal("progression-dialog package-dialog talisman-dialog");
    panel.setAttribute("aria-labelledby","talisman-title");
    panel.innerHTML = `<div class="progression-heading"><h3 id="talisman-title">护石栏</h3>
        <button type="button" data-close aria-label="关闭">×</button></div>
        <p id="talisman-summary" role="status"></p>
        <div class="progression-footer"><button type="button" data-close class="secondary">关闭</button></div>`;
    const summary = panel.querySelector("#talisman-summary");
    const rows = grid(["位置","物品","孔位气息","实例身份"],"catalog-table");
    rows.id = "talisman-rows";
    rows.dataset.cards = "";
    rows.dataset.widths = "48|154|auto|138|118";
    summary.after(rows);
    document.body.append(panel);
    let owner, version = 0;
    panel.querySelectorAll("[data-close]").forEach(el => el.onclick = () => closeModal(panel));
    panel.addEventListener("close", () => ++version);
    document.addEventListener("dnf100:character-selected", () => {
        if (panel.open && owner !== selected?.id) closeModal(panel);
    });
    const describe = row => row.name && !String(row.name).startsWith("name_")
        ? `${row.name} · #${row.itemId}` : `#${row.itemId}`;
    const sockets = row => row.rune || !row.sockets ? "—"
        : [2,3,4].map(i => parseInt(row.sockets.slice(i*2,i*2+2),16)).join(" · ");
    async function open() {
        const capabilities = window.GmCapabilities;
        if (capabilities?.loaded && capabilities.implemented("character.talismans") !== true) {
            message(`护石栏详情未实现：${capabilities.note("character.talismans") || "服务端尚未提供"}`,"warning","未实现");
            return;
        }
        if (!selected) return message("请先选择角色。","warning");
        const current = ++version;
        owner = selected.id;
        panel.querySelector("#talisman-title").textContent = `护石栏 · ${selected.name}`;
        summary.textContent = "";
        openModal(panel);
        setRows(rows, [], "正在读取…");
        try {
            const data = await api(`characters/${owner}/talismans`);
            if (current !== version) return;
            summary.textContent = `护石页 ${data.talismans} / ${data.talismanCapacity}，符文页 ${data.runes} / ${data.runeCapacity}。`
                + (data.editable ? "" : gmSaveText("当前护石栏只读。","本服只读护石和符文记录，暂不支持直接发放。"));
            setRows(rows,data.rows.map(row => [
                `${row.place} ${row.list === 3 ? "穿戴位 " : "#"}${row.slot}${row.locked ? "（已锁）" : ""}`,
                describe(row),
                {content:sockets(row), attrs:row.sockets ? {title:"原始 8 字节："+row.sockets} : {}},
                {content:row.identity.slice(0,8), attrs:{title:row.identity}}
            ]), "护石栏是空的。");
        } catch (error) {
            if (current !== version) return;
            setRows(rows, [], "读取失败");
            summary.textContent = error.notImplemented ? `未实现：${error.message}` : error.message;
        }
    }
    heading.append(button("护石栏详情", open, "secondary talisman-open"));
})();
