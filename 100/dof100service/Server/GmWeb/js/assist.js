"use strict";
// 内辅总开关。
(() => {
    const {el, onOpen} = window.GmPages;
    const box = el("section", "gm-column gm-assist"), head = el("div", "gm-column-head"), power = el("label", "gm-check"), check = el("input");
    check.type = "checkbox";
    check.disabled = true;
    power.append(check, "允许使用内辅");
    head.append(el("strong", "", "内辅管理"), power);
    box.append(head, el("p", "hint", "控制一键拾取、出售、分解和顺图，立即生效。秒杀是单独的插件，客户端里有 DnfDebug.dll 就能用，不受这个开关影响。"));
    document.querySelector('[data-panel="assist"]').append(box);
    check.onchange = async () => {
        const enabled = check.checked;
        check.disabled = true;
        try { message((await api("assist", {enabled})).message); }
        catch (error) { check.checked = !enabled; message(error.message, "error", "没有保存"); }
        check.disabled = false;
    };
    async function open() {
        try { check.checked = (await api("assist")).enabled; check.disabled = false; }
        catch (error) { message(error.message, "error"); }
    }
    onOpen("assist", open);
    if (location.hash === "#assist") open();
})();
