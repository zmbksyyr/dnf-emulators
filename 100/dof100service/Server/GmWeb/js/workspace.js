(() => {
    "use strict";
    const context = window.DNF100GMContext;
    const byId = id => document.getElementById(id);
    const page = byId("tool-page"), character = byId("tool-character");
    const nav = document.querySelector("#content > .tabs");
    nav.classList.add("tool-navigation");
    nav.setAttribute("role","navigation");
    nav.setAttribute("aria-label","角色工具功能");
    document.querySelector(".tool-header").after(nav);
    page.closest("label").classList.add("tool-page-picker");
    const tabs = new Map([...nav.querySelectorAll("[data-tab]")].map(node => [node.dataset.tab,node]));

    // 顶栏和邮件记录内的入口共用一个页面，草稿始终由 GmBatch 维护。
    const send = document.createElement("button");
    send.id = "send-mail";
    send.type = "button";
    send.textContent = "发送邮件";
    byId("status").before(send);
    const compose = send.cloneNode(true);
    compose.id = "mail-compose";
    send.onclick = compose.onclick = () => tabs.get("compose").click();
    const actions = document.createElement("div");
    actions.className = "mail-heading-actions";
    const refresh = byId("mail-refresh");
    refresh.replaceWith(actions);
    actions.append(compose,refresh);
    for (const button of document.querySelectorAll(".gm-compose-choices [data-route]")) {
        button.onclick = () => tabs.get(button.dataset.route).click();
    }
    byId("gm-compose-presets").onclick = () => byId("batch-presets").click();
    // 未加入清单的输入随角色切换，不写浏览器存储。已加入的清单仍由 GmBatch 绑定原收件人。
    const drafts = new Map();
    let draftKey, draft;
    function switchDraft(who) {
        const key = who && JSON.stringify([who.accountId,who.uid,who.id,who.cid,who.name]);
        if (key === draftKey) return;
        const inputs = document.querySelectorAll(
            "#gm-compose-code,#gm-compose-count,#batch-code,#batch-count,#batch-text,#stack-results .stack-quantity");
        if (draft) for (const input of inputs) draft.set(input,input.value);
        draftKey = key;
        // 物品搜索重绘时旧输入框可被回收，不会将某一行数量套到另一件物品上。
        draft = key ? drafts.get(key) || new WeakMap() : null;
        if (key) {
            drafts.delete(key);
            drafts.set(key,draft);
            if (drafts.size > 32) drafts.delete(drafts.keys().next().value);
        }
        for (const input of inputs) {
            const value = draft?.get(input) ?? (input.classList.contains("stack-quantity") ? "1" : input.defaultValue);
            if (input.value !== value) input.value = value;
        }
    }
    byId("gm-compose-line").onsubmit = async event => {
        event.preventDefault();
        const code = byId("gm-compose-code"), count = byId("gm-compose-count");
        const value = code.value, quantity = count.value, owner = draft;
        if (!await window.GmBatch.add(value, Number(quantity), "")) return;
        if (owner !== draft) {
            if (owner?.get(code) === value && owner.get(count) === quantity) {
                owner.delete(code);
                owner.delete(count);
            }
        } else if (value === code.value && count.value === quantity) {
            code.value = "";
            count.value = "1";
            if (page.value === "compose") code.focus();
        }
    };

    let previousRows;
    function state() {
        const status = context.getStatus(), who = context.getCharacter();
        character.disabled = !rows.length || status.busy;
        send.disabled = compose.disabled = !who || status.busy;
        byId("mail-compose-recipient").textContent = who
            ? "当前角色：" + who.name + " · 账号 " + (who.accountName || who.accountId) +
                (who.cid == null ? "" : " · CID " + who.cid) + (status.mailReady ? "" : " · 邮件服务暂不可用")
            : "请先选择收件角色";
    }
    function roster() {
        switchDraft(context.getCharacter());
        if (previousRows !== rows) {
            previousRows = rows;
            const choices = rows.map(n => new Option(n.name+" · Lv."+n.level+" · 账号 "+n.accountId,String(n.id)));
            if (!choices.length) choices.push(new Option("暂无角色",""));
            character.replaceChildren(...choices);
        }
        character.value = String(context.getCharacter()?.character_id ?? "");
        state();
    }
    character.onchange = async () => {
        try { await context.selectCharacter(character.value); }
        catch { context.toast("角色暂时无法读取，请重试。",true); }
    };
    document.addEventListener("dnf100:characters-updated", roster);
    document.addEventListener("dnf100:character-selected", roster);
    document.addEventListener("dnf100:state-changed", state);

    const offsets = new Map();
    let current = page.value;
    page.onchange = () => tabs.get(page.value)?.click();
    for (const [key,button] of tabs) button.addEventListener("click", () => {
        const detail = byId("detail");
        if (current !== key) {
            tabs.get(current)?.removeAttribute("aria-current");
            current = page.value = key;
            detail.scrollTop = offsets.get(key) || 0;
        }
        button.setAttribute("aria-current","page");
        history.replaceState(null,"","#"+key);
    });
    // 捕获阶段记录离开前的位置，此时旧面板还没有被隐藏。
    nav.addEventListener("click", event => {
        if (event.target.closest("[data-tab]")) offsets.set(current, byId("detail").scrollTop);
    }, true);
    fetch("/api/setup").then(r => r.json()).then(info => {
        byId("setup-open").hidden = info.launcherManaged === true;
        document.body.classList.toggle("launcher-embedded", info.launcherManaged === true);
    }).catch(() => {});
    const hash = location.hash.slice(1);
    if (tabs.has(hash)) tabs.get(hash).click();
    tabs.get(current)?.setAttribute("aria-current","page");
    roster();
})();
