// 本地角色编号用于命令路由，原生 UID/CID 始终保留为文本。
window.GmTarget = (() => {
    "use strict";
    const key = role => String(role.uid ?? role.accountId ?? role.accountName);
    const text = value => value == null ? null : String(value);
    function roster(characters) {
        const playing = new Set(characters.filter(role => role.online).map(key));
        return characters.map(role => ({
            ...role, uid:text(role.uid), cid:text(role.cid), accountPlaying:role.accountOnline ?? playing.has(key(role))
        }));
    }
    function issue(role, data) {
        if (!role) return "请先选择角色。";
        if (window.GmCopy?.active && role.accountPlaying) return "该账号正在使用，无法写入存档副本。";
        if (data?.editable === false) return data.refusal || data.issue || "此项当前只读。";
        return "";
    }
    function display(character) {
        if (character?.uid == null) return "";
        return "UID " + character.uid + " · CID " + (character.cid ?? "未映射");
    }
    function matches(character, query) {
        // Preserve every digit of the decimal strings returned by the server.
        const filter = /^(uid|cid)\s*(?:[:：=]\s*|\s+)([0-9]+)$/i.exec(query);
        if (filter) return character[filter[1].toLowerCase()] === filter[2];
        return [character.name, character.classId == null ? "" : characterJob(character), character.accountName, character.accountId,
            character.uid, character.cid].join(" ").toLowerCase().includes(query);
    }
    async function inventoryGrant(base, payload) {
        const [wallet] = await api(base + "inventory");
        if (!wallet) throw Error("读取背包版本失败，请刷新后重试。");
        const reason = issue(selected, wallet) || wallet.refusal;
        if (reason) throw Error(reason);
        return {...payload, revision:wallet.revision, accountRevision:wallet.accountRevision};
    }
    return {roster, issue, display, matches, inventoryGrant};
})();
