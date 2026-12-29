"use strict";
(() => {
    const root = document.getElementById("gh-supply");
    if (!root) return;
    const coinId = 490011648, levels = [[200,300000],[400,500000],[600,800000],[1000,1500000]];
    const fmt = n => n.toLocaleString("zh-CN");
    const role = () => window.DNF100GMContext.getCharacter();
    root.classList.add("ec-card");
    root.innerHTML = `
        <header class="ec-card-head">
            <div><h3>角色补给</h3><p class="hint">发至当前角色背包，不扣公会资金。</p></div>
            <div><button type="button" class="secondary" data-switch>切换角色</button>
            <button type="button" class="secondary" data-read>刷新余额</button></div>
        </header>
        <strong data-balance></strong>
        <form class="guild-hall-form">
            <div class="ec-pcroom-footer" data-levels><span>按单个 Buff 解锁费用补缺</span></div>
            <div class="drop-defaults">
                <label>追加公会硬币<input data-no-slider name="coins" type="number" min="0" max="4294967295" value="0" required></label>
                <label>追加金币<input data-no-slider name="gold" type="number" min="0" max="2147483647" value="0" required></label>
            </div>
            <div class="ec-pcroom-footer"><button type="submit">发到角色背包</button><span class="hint" role="status" data-result></span></div>
        </form>`;
    const el = s => root.querySelector(s), form = el("form"), {coins,gold} = form.elements;
    const balance = el("[data-balance]"), note = el("[data-result]");
    let hall, snapshot, serial = 0, writing = false;
    const matches = who => who && hall?.members?.some(m => String(m.characterId) === String(who.id) && m.name === who.name);
    const current = who => matches(who) && role()?.id === who.id && role()?.cid === who.cid && role()?.accountId === who.accountId;

    function controls() {
        const status = window.DNF100GMContext.getStatus();
        const blocked = writing || status.busy;
        el("[data-switch]").disabled = el("[data-read]").disabled = blocked;
        for (const field of form.elements) field.disabled = blocked || !snapshot || !status.adminReady;
    }
    async function read(who) {
        const rows = await api("characters/" + who.id + "/inventory");
        const wallet = rows.find(inventoryIsWallet);
        if (!wallet) throw Error("未读取到角色钱包。");
        const held = rows.filter(r => r.listType === 0 && r.itemId === coinId && !r.locked && !r.expired);
        return {who, coins:held.reduce((sum,r) => sum + r.count,0), gold:wallet.count,
            revision:wallet.revision, accountRevision:wallet.accountRevision, refusal:wallet.refusal};
    }
    async function load() {
        const seq = ++serial, who = role();
        snapshot = null;
        coins.value = gold.value = "0";
        note.textContent = "";
        controls();
        if (!matches(who)) {
            balance.textContent = "请切换到此公会的角色后再补给。";
            return;
        }
        balance.textContent = "正在读取「" + who.name + "」背包…";
        try {
            const data = await read(who);
            if (seq !== serial || !current(who)) return;
            balance.textContent = who.name + " · 可用公会硬币 " + fmt(data.coins) + " 枚 · 金币 " + fmt(data.gold);
            if (data.refusal || !data.accountRevision) note.textContent = data.refusal || "当前背包不支持直接发放。";
            else snapshot = data;
        } catch (e) { if (seq === serial) balance.textContent = e.message; }
        if (seq === serial) controls();
    }
    levels.forEach(([cost, fee], i) => {
        const button = document.createElement("button");
        button.type = "button";
        button.className = "secondary";
        button.textContent = "Lv." + (i+1) + " · " + cost + " 枚 / " + fee/10000 + " 万";
        button.onclick = () => {
            coins.value = Math.max(0, cost - snapshot.coins);
            gold.value = Math.max(0, fee - snapshot.gold);
            note.textContent = +coins.value || +gold.value ? "已填入差额，确认后才发放。" : "余额已足够，无需补给。";
        };
        el("[data-levels]").append(button);
    });
    form.onsubmit = async event => {
        event.preventDefault();
        const start = snapshot, seq = serial, status = window.DNF100GMContext.getStatus();
        if (writing || status.busy || !status.adminReady || !start || !current(start.who) || !form.reportValidity()) return;
        const count = coins.valueAsNumber, amount = gold.valueAsNumber, who = start.who;
        if (!count && !amount) { note.textContent = "请填写追加数量，或选择教官等级补缺。"; return; }
        if (start.gold + amount > 2147483647) { note.textContent = "追加后金币不能超过 2,147,483,647。"; return; }
        if (!await GmUI.confirm("给「" + hall.name + "」的「" + who.name + "」追加公会硬币 " + fmt(count) + " 枚、金币 " + fmt(amount) + "？")) return;
        if (writing || seq !== serial || start !== snapshot || !current(who) || window.DNF100GMContext.getStatus().busy) return;
        writing = busy = true;
        lock(); controls();
        const path = "characters/" + who.id + "/";
        let result = "", failed = false;
        try {
            note.textContent = "正在核对背包并发放…";
            let data = await read(who);
            if (seq !== serial || !current(who) || data.coins !== start.coins || data.gold !== start.gold || data.refusal)
                throw Error(data.refusal || "角色或余额已变更，未发放，请重新核对。");
            if (count) {
                const reply = await api(path + "manage-items", {action:"add", itemId:coinId, count, destination:0,
                    revision:data.revision, accountRevision:data.accountRevision, requestId:crypto.randomUUID()});
                result = reply.message + " ";
                if (reply.readBack === false) throw Error("请核对硬币后再补金币。");
                if (amount) data = await read(who);
            }
            if (amount) {
                if (seq !== serial || !current(who) || data.gold !== start.gold || data.refusal)
                    throw Error("角色或钱包已变化，未追加金币。");
                const reply = await api(path + "gold",{value:data.gold+amount, revision:data.revision, requestId:crypto.randomUUID()});
                result += reply.message;
            }
        } catch (e) { failed = true; result += e.message + " 请核对余额后再操作。"; }
        finally {
            window.GmRoleData.invalidate();
            snapshot = null;
            writing = busy = false;
            lock(); controls();
        }
        message(who.name + "：" + result,failed ? "error" : "success");
        if (seq === serial && current(who)) await load();
    };
    el("[data-switch]").onclick = () => document.querySelector(".arad-character-open")?.click();
    el("[data-read]").onclick = load;
    document.addEventListener("dnf100:guild-loading",() => { ++serial; hall = snapshot = null; controls(); });
    document.addEventListener("dnf100:guild-loaded",e => {
        hall = e.detail;
        if (!root.hidden) load();
    });
    document.addEventListener("dnf100:guild-supply-open",()=>{ if (hall && !snapshot) load(); });
    document.addEventListener("dnf100:state-changed",controls);
    controls();
})();
