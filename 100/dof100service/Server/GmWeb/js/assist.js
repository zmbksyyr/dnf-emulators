"use strict";
// 内辅总开关，以及启动游戏时会加载秒杀插件的账号。
(() => {
    const {el, button, onOpen} = window.GmPages;
    const panel = document.querySelector('[data-panel="assist"]');
    const box = el("section", "gm-column gm-assist");
    panel.append(box);
    let state = null, busy = false;

    async function save(next) {
        if (busy) return false;
        busy = true;
        try {
            state = await api("plugin/settings", {enabled:state.enabled, accounts:state.accounts, ...next});
            message(state.message);
            return true;
        } catch (error) {
            message(error.message, "error", "没有保存");
            return false;
        } finally { busy = false; draw(); }
    }
    function draw() {
        const head = el("div", "gm-column-head"), power = el("label", "gm-check"), check = el("input");
        check.type = "checkbox";
        check.checked = state.enabled;
        check.onchange = () => save({enabled:check.checked});
        power.append(check, "允许使用内辅");
        head.append(el("strong", "", "内辅管理"), power);

        const group = el("section", "gm-rule-group"), form = el("form", "gm-assist-add"), input = el("input"), names = el("datalist");
        names.id = "gm-assist-accounts";
        names.append(...state.known.filter(name => !state.accounts.includes(name)).map(name => new Option(name, name)));
        input.placeholder = "输入账号名";
        input.setAttribute("aria-label", "要授权的账号");
        input.setAttribute("list", names.id);
        input.required = true;
        const submit = button("添加", null, "");
        submit.type = "submit";
        form.append(input, names, submit);
        form.onsubmit = async event => {
            event.preventDefault();
            const name = input.value.trim();
            if (!name) return;
            if (!await save({accounts:[...state.accounts, name]})) panel.querySelector(".gm-assist-add input").value = name;
        };
        const rows = el("div", "gm-rule-list");
        for (const account of state.accounts) {
            const row = el("div", "gm-rule"), remove = button("移除", () => save({accounts:state.accounts.filter(name => name !== account)}));
            remove.setAttribute("aria-label", `移除 ${account} 的授权`);
            row.append(el("span", "gm-row-name", account), remove);
            rows.append(row);
        }
        if (!state.accounts.length) rows.append(el("p", "gm-paged-empty", "白名单是空的，所有账号都不加载秒杀"));
        group.append(el("strong", "", "秒杀白名单"),
            el("p", "hint", "只有这里的账号启动游戏时才加载秒杀插件（三种秒杀、无敌、速度、无CD、四维）。单机不用账号登录时，账号名是 local。"), form, rows);
        box.replaceChildren(head, el("p", "hint", "内辅包括一键拾取、出售、分解和顺图，不需要加白名单。关闭后内辅和秒杀都不加载。改动在下次启动游戏时生效。连接别人的服务器时不加载秒杀。"), group);
    }
    async function open() {
        try { state = await api("plugin/settings"); draw(); }
        catch (error) { message(error.message, "error"); }
    }
    onOpen("assist", open);
    if (location.hash === "#assist") open();
})();
