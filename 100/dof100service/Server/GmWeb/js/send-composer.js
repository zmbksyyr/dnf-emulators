// 目录、右键和自定义 ID 共用一张发放表单。这里仅组装入口与数量控件，提交仍走原有发放流程。
window.GmSendComposer = (() => {
    "use strict";
    const custom = $("#send-custom"), field = $("#send-code-field"), code = $("#send-code");
    const count = $("#equipment-count");
    const quickCounts = [1, 10, 100, 1000];
    count.dataset.quickCounts = quickCounts.join(",");
    let version = 0;
    function invalidate() {
        ++version;
        delayedRead.cancel();
    }
    function reset() {
        invalidate();
        field.hidden = code.disabled = true;
        code.value = "";
    }
    function begin(row, direct) {
        reset();
        if (direct || row?.skin) return;
        field.hidden = code.disabled = false;
        code.value = row?.id ?? "";
    }
    function choose() {
        invalidate();
        const token = version, raw = code.value.trim(), id = Number(raw);
        GmSendEquipment.changeItem(null);
        const state = $("#mail-state");
        if (!raw) return;
        if (!/^\d+$/.test(raw) || !Number.isInteger(id) || id < 1 || id > 0xffffffff) {
            state.textContent = "请输入 1 至 4294967295 的整数。";
            return;
        }
        delayedRead(token,id,state);
    }
    const delayedRead = GmUI.debounce(async (token,id,state) => {
        state.textContent = "正在读取物品…";
        try {
            const info = await GmSendSearch.read("items/" + id);
            if (token !== version) return;
            if (!info.grantable || !["equipment","stackable"].includes(info.kind)) {
                state.textContent = info.refusal || "未找到可发放的物品。";
                return;
            }
            GmSendEquipment.changeItem(info);
        } catch (error) {
            if (token === version) state.textContent = error.message || "读取物品失败。";
        }
    }, 160);
    custom.onclick = () => GmSendEquipment.open(null, custom);
    code.oninput = choose;
    code.onkeydown = event => {
        if (event.key !== "Enter" || event.isComposing) return;
        event.preventDefault();
        if (!$("#equipment-send").disabled) count.select();
    };
    // 行内和右键快捷发送共用同一入口，不切换全局选角或群发范围。
    async function quickSend(item, trigger, value, choice) {
        if (!choice || !GmTarget.resolveQuick(choice)) {
            message("收件角色已变化，请重新选择。", "warning");
            return;
        }
        if (item.kind === "equipment") return GmSendEquipment.open(item, trigger, value, {direct:true, recipient:choice});
        if (!await GmUI.confirm(`确认向「${choice.name}」发送「${item.name}」× ${value}？`)) return;
        return GmSend.dispatch(item, value, choice);
    }
    function menu(event, item, getCount, open, quick) {
        hideItemTooltip();
        const scope = GmSendScope.get();
        const choices = GmTarget.quickRecipients();
        const locked = !choices.length || !GmSend.canSend();
        const trigger = event.currentTarget;
        GmFavorites.menu(event, item, getCount, (root, hide) => {
            const title = GmUI.el("div", "send-quick-item", trigger.querySelector(".item-card-name")?.textContent || item.name);
            title.id = "send-quick-item-name";
            window.setItemRarity?.(title, item.rarity);
            root.setAttribute("aria-labelledby", title.id);
            root.append(title);
            const run = action => {
                hide();
                if (scope !== GmSendScope.get() || !trigger.isConnected || !trigger.getClientRects().length) return;
                if (quick) GmUI.closeModal(quick);
                action();
            };
            function command(label, fn) {
                const b = GmUI.button(label, () => run(fn), "");
                b.setAttribute("role", "menuitem");
                b.disabled = locked;
                return b;
            }
            for (const choice of choices) {
                const label = choice.kind === "online" ? "发送在线" : "发送选中";
                const role = !choice.disabled && GmTarget.resolveQuick(choice);
                const group = GmUI.el("div", "send-quick-group");
                group.dataset.recipient = choice.kind;
                group.setAttribute("role", "group");
                group.setAttribute("aria-label", label + " " + choice.name);
                if (choice.disabled) group.setAttribute("aria-disabled", "true");
                for (const value of quickCounts) {
                    const button = command("", () => quickSend(item, trigger, value, choice));
                    if (choice.disabled) button.disabled = true;
                    button.dataset.count = value;
                    const name = GmUI.el("strong", "", choice.name);
                    if (role) name.prepend(GmTargets.portrait(role));
                    button.append(GmUI.el("span", "", label), name, GmUI.el("span", "", value + " 个"));
                    group.append(button);
                }
                root.append(group);
            }
            root.append(command("设置发送…", open));
        });
    }
    return {menu, quickSend, begin, reset, active: () => !field.hidden};
})();
