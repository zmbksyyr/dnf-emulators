// 分类共用已加载的 inventory，背包、个人仓库、账号金库分别记住搜索条件。
(() => {
    "use strict";
    if (window.GmCopy?.active) return;
    const panel = document.querySelector('[data-panel="overview"]');
    const inventory = panel.querySelector(".inventory-manager");
    const nav = document.querySelector(".tool-navigation");
    const fields = [...inventory.querySelectorAll(".inventory-toolbar :is(input,select)")];
    const views = new Map();
    const manage = inventoryNode("button","仓库管理","secondary");
    manage.type = "button";
    manage.hidden = true;
    manage.title = "仓库扩容、金币存取及转移";
    manage.onclick = () => nav.querySelector("[data-tab=cargo]").click();
    inventory.querySelector(".inventory-heading").append(manage);

    // 角色工作台和背包复用当前角色。只切换可见区，保留搜索、已读数据和原生槽位。
    const grid = panel.querySelector(".arad-overview-grid");
    const header = inventoryNode("header", undefined, "wb-inventory-head");
    const back = inventoryNode("button", "返回角色总览", "wb-back");
    back.type = "button";
    const name = inventoryNode("strong");
    const identity = inventoryNode("span");
    const receiver = inventoryNode("div", undefined, "wb-inventory-owner");
    receiver.append(name, identity);
    header.append(back, inventoryNode("h2", "角色背包"), receiver);
    inventory.prepend(header);
    function updateOwner() {
        const role = window.DNF100GMContext.getCharacter();
        name.textContent = role?.name || "";
        identity.textContent = role ? GmTarget.display(role) : "";
    }
    function showSection(section) {
        grid.dataset.section = section;
        document.getElementById("detail").scrollTop = 0;
        hideItemTooltip();
        if (section === "items") {
            updateOwner();
            window.GmRoleData.open();
            back.focus({preventScroll:true});
        }
    }
    grid.dataset.section = "profile";
    back.onclick = () => {
        showSection("profile");
        grid.querySelector(".wb-inventory-open")?.focus({preventScroll:true});
    };
    document.addEventListener("dnf100:characters-updated", updateOwner);

    // 手机在原控件上展开筛选、批量工具，选择和检索条件仍归 inventory 管理。
    const query = document.getElementById("inventory-query");
    const controls = inventoryNode("div", undefined, "oa-list-controls");
    query.after(controls);
    function disclosure(name, label) {
        const button = inventoryNode("button", label, "secondary");
        button.type = "button";
        button.setAttribute("aria-expanded", "false");
        button.onclick = () => {
            const open = button.getAttribute("aria-expanded") !== "true";
            inventory.dataset.tools = open ? name : "";
            for (const item of controls.children)
                item.setAttribute("aria-expanded", String(open && item === button));
        };
        controls.append(button);
        return button;
    }
    const filter = disclosure("filter", "筛选");
    disclosure("actions", "管理");
    function refreshFilter() {
        const category = inventoryView.group !== "all" && !inventoryView.storage;
        const active = category || fields.some(field => field !== query && field.value);
        filter.textContent = active ? "已筛选" : "筛选";
    }
    document.addEventListener("dnf100:inventory-rendered", refreshFilter);
    refreshFilter();
    window.GmOverview = {
        showSection,
        choose(group) {
            const storage = group === "cargo" || group === "vault" ? group : null;
            if (inventoryView.storage !== storage) {
                views.set(inventoryView.storage, fields.map(el => el.value));
                const next = views.get(storage);
                fields.forEach((el,i) => el.value = next?.[i] ?? "");
                inventoryView.storage = storage;
                inventory.classList.toggle("overview-storage", !!storage);
                manage.hidden = !storage;
                document.getElementById("inventory-refresh").textContent = storage ? "刷新" : "刷新背包";
            }
            inventoryView.group = group;
            inventoryView.chosen = null;
            hideItemTooltip();
        }
    };
    let owner;
    document.addEventListener("dnf100:character-selected", () => {
        updateOwner();
        const next = window.DNF100GMContext.getCharacter()?.id;
        if (owner === next) return;
        owner = next;
        views.clear();
        fields.forEach(el => el.value = "");
    });
    function sync() {
        document.body.classList.toggle("gm-overview", !panel.hidden);
    }
    nav.addEventListener("click", event => {
        const button = event.target.closest("[data-tab]");
        if (!button) return;
        if (grid.dataset.section === "items") showSection("profile");
        sync();
    });
    sync();
})();
