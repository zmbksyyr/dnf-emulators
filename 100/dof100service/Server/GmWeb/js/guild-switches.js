(() => {
    "use strict";
    const panel = document.querySelector('[data-panel="guild-hall"]');
    if (!panel || !window.DNF100GMContext) return;
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const autoJoin = byId("ghs-auto-join");
    const blockLeave = byId("ghs-block-leave");
    const refresh = byId("ghs-refresh");
    const targetEl = byId("ghs-target");
    const statusEl = byId("ghs-status");
    let busy = false, hallLoading = false, guildId = null;
    let last = null;

    function setStatus(text, kind) {
        statusEl.textContent = text || "";
        if (kind) statusEl.dataset.kind = kind; else delete statusEl.dataset.kind;
    }
    function controls() {
        const state = context.getStatus();
        autoJoin.disabled = busy || hallLoading || !last || state.busy || !state.adminReady;
        blockLeave.disabled = busy || !last || state.busy || !state.adminReady;
        refresh.disabled = busy;
    }
    function setBusy(next) {
        busy = next;
        controls();
    }
    function render(cfg) {
        last = cfg || null;
        autoJoin.checked = !!last && !!last.autoJoin;
        blockLeave.checked = !!last && !!last.blockLeave;
        if (last && last.autoJoin && last.targetGuildName) {
            targetEl.textContent = `加入 ${last.targetGuildName}（ID ${last.targetGuildId}）`;
        } else if (last && last.autoJoin) {
            targetEl.textContent = "自动入会目标将在有角色上线时确定";
        } else {
            targetEl.textContent = "";
        }
    }
    async function load(quiet) {
        if (busy) return;
        if (!quiet) setStatus("读取中…");
        try {
            setBusy(true);
            const reply = await context.api("/api/guild-settings");
            render(reply);
            setBusy(false);
            if (!quiet) setStatus("");
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "读取开关状态失败。", "error");
        }
    }
    async function save(payload, okText) {
        if (busy) return;
        try {
            setBusy(true);
            setStatus("处理中…");
            const reply = await context.api("/api/guild-settings", payload);
            render(reply);
            setBusy(false);
            setStatus("");
            context.toast(reply.message || okText);
            if (reply && reply.guildsChanged) byId("gh-reload")?.click();
        } catch (error) {
            setBusy(false);
            setStatus(error && error.message ? error.message : "保存失败。", "error");
            await load(true);
        }
    }
    autoJoin.onchange = () => {
        const payload = { autoJoin: autoJoin.checked };
        if (autoJoin.checked && guildId) payload.guildId = guildId;
        save(payload, autoJoin.checked ? "已开启自动入会。" : "已关闭自动入会。");
    };
    blockLeave.onchange = () => {
        save({ blockLeave: blockLeave.checked }, blockLeave.checked ? "已开启禁止退会。" : "已关闭禁止退会。");
    };
    refresh.onclick = () => load(false);
    refresh.textContent = "刷新开关";
    document.querySelector('[data-tab="guild-hall"]')?.addEventListener("click", () => load(false));
    document.addEventListener("dnf100:guild-loading",()=>{ hallLoading = true; guildId = null; controls(); });
    document.addEventListener("dnf100:guild-ready",e=>{ hallLoading = false; guildId = e.detail; controls(); });
    document.addEventListener("dnf100:state-changed",controls);
    controls();
})();
