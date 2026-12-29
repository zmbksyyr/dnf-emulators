"use strict";
(() => {
    const types = new Set(["booster","booster random","cera booster","booster selection","cera package","usable cera package"]);
    const {modal, openModal, closeModal, grid, setRows, el} = GmUI;
    const panel = modal("progression-dialog package-dialog");
    panel.setAttribute("aria-labelledby","package-title");
    panel.innerHTML = `<div class="progression-heading"><h3 id="package-title">礼包组成</h3>
        <button type="button" data-close aria-label="关闭">×</button></div>
        <p id="package-summary" role="status"></p><div id="package-groups" class="package-groups"></div>
        <div class="progression-footer"><button type="button" data-close class="secondary">关闭</button></div>`;
    document.body.append(panel);
    const summary = panel.querySelector("#package-summary"), groups = panel.querySelector("#package-groups");
    let version = 0;
    panel.querySelectorAll("[data-close]").forEach(node => node.onclick = () => closeModal(panel));
    panel.addEventListener("close", () => ++version);
    const count = number => Number(number).toLocaleString("zh-CN");
    const percent = chance => chance == null ? "—" : `${(chance * 100).toLocaleString("zh-CN",{maximumFractionDigits:4})}%`;
    const tag = type => String(type || "").replace(/^\[|\]$/g,"");
    const typeName = type => typeof stackTypes !== "undefined" && stackTypes.find(row => row.type === tag(type))?.label || type;
    const jobs = list => !list?.length || list.includes("[all]") ? "全职业" : list.map(tag).join("、");
    const validName = name => name && !String(name).startsWith("name_") ? name : null;
    const describe = item => validName(item.name) ? `${item.name} · #${item.itemId}` : `（串表无名称）#${item.itemId}`;
    function heading(group) {
        if (group.source === "fixed") return "固定内容：全部给出";
        if (group.source === "random") return `随机组 ${group.index+1}：每开一次按权重抽 ${group.draws} 次`;
        return `自选类 ${group.index+1}（类别 ${(group.category || []).join(" / ")}）：开箱时选这一类，挑 ${group.selectCount} 件`;
    }
    function render(data) {
        const labels = [describe(data), typeName(data.type), data.minimumLevel > 1 ? `${data.minimumLevel} 级以上` : "不限等级", jobs(data.jobs)];
        const reasons = [...new Set(data.groups.flatMap(group => group.members.map(row => row.refusal)).filter(Boolean))];
        summary.textContent = labels.join(" · ") + "。" + (data.openable ? "服务端可以开这只箱子。" :
            `有成员开箱时服务端不收（下面标“不收”），游戏里这只箱子会整箱被拒。原因：${reasons.join("；")}。`);
        for (const group of data.groups) {
            const wrapper = el("section","package-group");
            const random = group.source === "random";
            const list = grid(["物品","数量",...random ? ["权重","每抽概率"] : [],"开箱"]);
            list.dataset.cards = "";
            list.dataset.widths = random ? "48|auto|70|86|100|86" : "48|auto|90|110";
            wrapper.append(el("h4","",heading(group)),list);
            groups.append(wrapper);
            setRows(list,group.members.map(row => {
                const item = el("div","gm-inventory-item"), label = el("span","",describe(row));
                item.append(createItemIcon(row.itemId,row.rarity,label),label);
                const result = row.refusal ? {content:"不收", className:"package-refused", attrs:{title:row.refusal}} : "可入包";
                return [item,count(row.count),...random ? [count(row.weight),percent(row.chance)] : [],result];
            }),"目录里没有成员。");
        }
        if (!data.groups.length) groups.append(el("p","","目录里没有成员。"));
    }
    async function open(item) {
        const capabilities = window.GmCapabilities;
        if (capabilities?.loaded && capabilities.implemented("give.package") !== true) {
            message(`礼包组成未实现：${capabilities.note("give.package") || "服务端尚未提供礼包组成"}`,"warning","未实现");
            return;
        }
        const current = ++version;
        panel.querySelector("#package-title").textContent = `礼包组成：${validName(item.name) || "#" + item.id}`;
        summary.textContent = "正在读取…";
        groups.replaceChildren();
        openModal(panel);
        try {
            const data = await api(`items/${item.id}/package`);
            if (current === version) render(data);
        } catch (error) {
            if (current === version) summary.textContent = error.notImplemented ? `未实现：${error.message}` : error.message;
        }
    }
    window.GmPackages = {isBox:type => window.GmCapabilities?.implemented("give.package") !== false && types.has(tag(type)), open};
})();
