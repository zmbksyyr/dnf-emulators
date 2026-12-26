// Presets contain only a display name, item IDs and quantities. Never persist
// characters, request IDs, delivery receipts or any other server state.
window.GmPresets = (() => {
    "use strict";
    const storageKey = "gm100.mail-presets.v1";
    const builtIn = {
        id: "returning-adventurer",
        name: "冒险家回归与觉醒升级礼包",
        items: [
            {itemId: 490014512, name: "冒险家回归礼物", count: 1},
            {itemId: 490709666, name: "宇尤的黄金成长胶囊", count: 1},
            {itemId: 10157835, name: "一次觉醒完成券 (含自我觉醒)", count: 1},
            {itemId: 10157836, name: "二次觉醒完成券 (含自我觉醒)", count: 1},
            {itemId: 10314891, name: "三次觉醒任务完成券", count: 1},
            {itemId: 10303917, name: "辅助装备任务完成券", count: 1},
            {itemId: 10303918, name: "魔法石任务完成券", count: 1},
            {itemId: 10162220, name: "外传任务完成券", count: 1},
            {itemId: 490014471, name: "升级券 (Lv95~99)", count: 5}
        ]
    };
    function normalize(rows) {
        if (!Array.isArray(rows) || !rows.length) throw Error("请先添加物品。");
        const byId = new Map();
        for (const [index, row] of rows.entries()) {
            const itemId = Number(row?.itemId);
            const count = Number(row?.count);
            if (!/^\d+$/.test(String(row?.itemId)) || itemId < 1 || itemId > 0xffffffff)
                throw Error("第 " + (index + 1) + " 行物品代码无效。");
            if (!/^\d+$/.test(String(row?.count)) || count < 1 || count > 1000000)
                throw Error("第 " + (index + 1) + " 行数量应为 1 至 1000000 的整数。");
            const existing = byId.get(itemId);
            if (existing) {
                existing.count += count;
                if (existing.count > 1000000) throw Error("#" + itemId + " 合并后数量超过 100 万。");
            } else {
                byId.set(itemId, {itemId, name: String(row.name || "").slice(0, 160), count});
            }
        }
        if (byId.size > 100) throw Error("每批最多 100 种物品，请分批处理。");
        return Array.from(byId.values());
    }
    function parse(text) {
        text = text.trim();
        if (/^[\[{]/.test(text)) {
            let data;
            try { data = JSON.parse(text); } catch { throw Error("无法读取 JSON，请检查组合格式。"); }
            return {name: String(data?.name || "").slice(0, 48), items: normalize(Array.isArray(data) ? data : data?.items)};
        }
        const rows = [];
        for (const [index, line] of text.split(/\r?\n/).entries()) {
            const value = line.trim();
            if (!value || /^#(?!\d)/.test(value)) continue;
            const match = /^#?(\d+)(?:(?:\s*[,，|*×xX]\s*|\s+)(\d+))?$/.exec(value);
            if (!match) throw Error("第 " + (index + 1) + " 行格式错误，请每行填写物品代码和数量。");
            rows.push({itemId: match[1], count: match[2] || 1});
        }
        return {name: "", items: normalize(rows)};
    }

    let cache;
    let problem = "";
    function read() {
        problem = "";
        cache = {custom: [], stars: [], pinned: [], singles: []};
        try {
            const text = localStorage.getItem(storageKey);
            if (!text) return;
            const data = JSON.parse(text);
            if (![data.custom, data.stars, data.pinned].every(Array.isArray)) throw Error();
            cache = {
                custom: data.custom.map(p => ({id: p.id, name: p.name, items: normalize(p.items)})),
                stars: data.stars, pinned: data.pinned,
                singles: (data.singles ?? []).map(single)
            };
        } catch {
            problem = "本地收藏不可读，已暂停保存以免覆盖原数据。可以先导出清单。";
        }
    }
    read();
    function update(change) {
        read();
        if (problem) throw Error(problem);
        const next = structuredClone(cache);
        change(next);
        try { localStorage.setItem(storageKey, JSON.stringify(next)); }
        catch { throw Error("浏览器无法保存收藏，请检查站点存储权限或导出文件。"); }
        cache = next;
    }
    function list() {
        return [builtIn, ...cache.custom].map(p => ({
            ...p, builtIn: p === builtIn, star: cache.stars.includes(p.id), pinned: cache.pinned.includes(p.id)
        })).sort((a,b) => Number(b.pinned) - Number(a.pinned) || Number(b.star) - Number(a.star));
    }
    function save(id, name, rows) {
        name = name.trim();
        if (!name || name.length > 48) throw Error("请填写组合名称（最多 48 个字）。");
        const preset = {id: id || crypto.randomUUID(), name, items: normalize(rows)};
        update(data => {
            if (list().some(p => p.id !== id && p.name === name)) throw Error("组合名称已存在，请换个名称。");
            if (!id) data.custom.unshift(preset);
            else {
                const index = data.custom.findIndex(p => p.id === id);
                if (index < 0) throw Error("原组合不可修改，请另存为新组合。");
                data.custom[index] = preset;
            }
        });
        return preset.id;
    }
    function toggle(key, id) {
        update(data => {
            const ids = data[key];
            if (ids.includes(id)) data[key] = ids.filter(item => item !== id);
            else ids.push(id);
        });
    }
    function remove(id) {
        update(data => {
            data.custom = data.custom.filter(p => p.id !== id);
            data.stars = data.stars.filter(item => item !== id);
            data.pinned = data.pinned.filter(item => item !== id);
        });
    }
    // 单件与组合共用当前站点的收藏库，不保存角色和投递状态。
    function single({id, name, kind, count}) {
        if (kind !== "stackable" && kind !== "equipment") throw Error("请检查收藏物品的类型。");
        const [item] = normalize([{itemId:id, name, count}]);
        return {id:item.itemId, name:item.name, kind, count:item.count};
    }
    function setSingle(id, item) {
        update(data => {
            const index = data.singles.findIndex(row => row.id === id);
            if (!item) data.singles = data.singles.filter(row => row.id !== id);
            else if (index < 0) data.singles.unshift(single(item));
            else data.singles[index] = single(item);
        });
    }
    return {newcomer: builtIn.items, normalize, parse, list, save, toggle, remove, read,
        singles: () => cache.singles, setSingle, issue: () => problem, storageKey};
})();
