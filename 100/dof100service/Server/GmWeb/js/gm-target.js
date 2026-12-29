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
    // 快捷发送只取名单里第一位在线角色。菜单打开后名单变化时，不能把这次点击转给另一个人。
    const identity = role => role && JSON.stringify([role.accountId, role.uid, role.id, role.cid, role.name]);
    const firstOnline = () => window.GmCopy?.active ? null : rows.find(role => role.online);
    function quickRecipients() {
        const online = firstOnline(), choices = [];
        if (online) choices.push({kind:"online", name:online.name, key:identity(online)});
        else if (!window.GmCopy?.active) choices.push({kind:"online", name:"无人在线", disabled:true});
        // 即使两组同名也保留各自入口，校验时分别追踪在线名单和工作台选中项。
        if (selected) choices.push({kind:"selected", name:selected.name, key:identity(selected)});
        return choices;
    }
    function resolveQuick(choice) {
        const role = choice.kind === "online" ? firstOnline() : selected;
        return identity(role) === choice.key ? role : null;
    }
    async function inventoryGrant(base, payload, role = selected) {
        const [wallet] = await api(base + "inventory");
        if (!wallet) throw Error("读取背包版本失败，请刷新后重试。");
        const reason = issue(role, wallet) || wallet.refusal;
        if (reason) throw Error(reason);
        return {...payload, revision:wallet.revision, accountRevision:wallet.accountRevision};
    }
    return {roster, issue, display, matches, inventoryGrant, identity, quickRecipients, resolveQuick};
})();
