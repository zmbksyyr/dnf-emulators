"use strict";
(() => {
    const {status, button} = GmUI;
    const grid = GmUI.grid(["功能","适用范围","状态","操作"],"ev-assist");
    grid.dataset.cards = "";
    grid.dataset.widths = "50|180|auto|110|144";
    const panel = document.querySelector('[data-panel="assist"]');
    panel.append(grid);
    let enabled, busy = false;
    function render() {
        const known = typeof enabled === "boolean";
        const state = status(!known ? "未读取" : enabled ? "已启用" : "已停用",enabled ? "success" : "muted");
        state.setAttribute("role","status");
        const toggle = button(enabled ? "停用" : "启用", () => update({enabled:!enabled}),"secondary ev-toggle");
        toggle.dataset.enabled = String(enabled);
        toggle.disabled = busy || !known;
        const refresh = button("刷新", () => update());
        refresh.disabled = busy;
        GmUI.setRows(grid,[["游戏内辅","一键拾取、出售、分解、顺图",state,
            {className:"ev-actions",content:[toggle,refresh]}]]);
    }
    async function update(change) {
        if (busy) return;
        busy = true;
        render();
        try {
            const reply = await api("assist",change);
            enabled = reply.enabled;
            if (change) message(reply.message);
        } catch (error) {
            if (!change) enabled = undefined;
            message(error.message,"error");
        } finally {
            busy = false;
            render();
        }
    }
    GmPages.onOpen("assist",() => update());
    if (location.hash === "#assist") update();
})();
