"use strict";
(() => {
    // 混排时一页通常能供相邻两屏使用。短时间切回其他分类时复用对应的原始目录页。
    let recent, sequence = 0;
    const jobs = ["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter",
        "at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"];
    const unwrap = value => String(value).trim().replace(/^\[|\]$/g, "");
    function copyOnly(type) {
        if (window.GmCopy?.active) return false;
        const key = type === "skin-card" ? "give.skin-card" : type.startsWith("artifact ") ? "give.creature" : "";
        return !!key && window.GmCapabilities?.implemented?.(key) !== true;
    }
    function fromServer(row) {
        const allowed = String(row.jobs || "").split(",").map(unwrap).filter(Boolean);
        const all = !allowed.length || allowed.includes("all");
        const mask = jobs.reduce((value,name,i) => all || allowed.includes(name) ? value | (1 << i) : value, 0);
        return {...row, type:unwrap(row.type), jobs:String(mask), server:true,
            level:row.level ?? row.minimumLevel ?? 0, durability:"—"};
    }
    function catalogs({stack = true, equipment = true, group = "", stackType = "", type = "",
                       job = "", rarity = "", minLevel = "", maxLevel = ""}, q) {
        const sources = [];
        if (stack) sources.push({kind:"stackable", label:"道具",
            url:"stackables?" + new URLSearchParams({q, type:stackType})});
        if (!equipment || copyOnly(type)) return sources;
        const copy = window.GmCopy?.active;
        if (copy && (type === "avatar" || type.endsWith(" avatar")) && type !== "aurora avatar") {
            // 副本的时装目录按 PVF 职业标签检索，装备索引只收录光环等特殊装扮。
            const params = new URLSearchParams({kind:"equipment", type:"[" + type + "]", q,
                minLevel:minLevel === "" ? 0 : minLevel, maxLevel:maxLevel === "" ? 150 : maxLevel});
            if (rarity !== "") params.set("rarity",rarity);
            if (job !== "") params.set("job","[" + jobs[job] + "]");
            sources.push({kind:"equipment", label:"时装", browse:true, url:"server-items/browse?" + params});
            return sources;
        }
        const skin = type === "skin-card";
        sources.push({kind:"equipment", label:group === "avatar" ? "时装" : "装备", skin,
            lookup:copy && q && !type && job === "" && rarity === "" && minLevel === "" && maxLevel === "" ? q : "",
            url:"equipment?" + new URLSearchParams({q, ...(group ? {group} : {}), type:skin ? "weapon" : type, job:job === "" ? -1 : job,
                rarity:rarity === "" ? -1 : rarity, minLevel:minLevel === "" ? 0 : minLevel,
                maxLevel:maxLevel === "" ? 150 : maxLevel})});
        return sources;
    }

    async function load(source, start, end, limit) {
        if (source.items && (start >= source.total || start === end ||
            (start >= source.start && end <= source.start + source.items.length))) return source;
        const data = await read(source.url + "&offset=" + start + "&limit=" + limit, false, pages);
        let {items, total} = data;
        if (source.browse) items = data.rows.map(fromServer);
        if (source.lookup && !start && !total && window.GmCapabilities?.implemented("give.search")) {
            const matches = await api("server-items?" + new URLSearchParams({q:source.lookup,limit}));
            items = matches.filter(item => item.kind === "equipment").map(fromServer);
            total = items.length;
        }
        if (!Array.isArray(items) || !Number.isSafeInteger(total)) throw Error("目录返回的数据不完整");
        return {...source, start, total, items:items.map(row => ({...row, kind:source.kind, skin:!!source.skin}))};
    }

    // 各接口已按精确、连续、间隔匹配排序。只决定哪一类排在前面，翻页保持同一顺序。
    function priority(source, q) {
        const head = source.items[0];
        if (!q || !head) return 0;
        return String(head.id) === q ? 2 : head.name === q ? 1 : 0;
    }

    async function search(options = {}) {
        const ticket = ++sequence;
        const q = String(options.q ?? "").trim();
        const offset = Math.max(0, Math.trunc(options.offset) || 0);
        const limit = Math.min(200, Math.max(1, Math.trunc(options.limit) || 30));
        let sources = catalogs(options, q), warning;
        if (!sources.length) return {items:[], total:0};
        const key = JSON.stringify([!!window.GmCopy?.active, sources.map(s => [s.url, !!s.skin])]);
        if (recent?.key === key && recent.until > Date.now() && !(recent.warning && offset === 0)) {
            ({sources, warning} = recent);
        }
        function done(items, total) {
            if (ticket === sequence) recent = total ? {key, sources, warning, until:Date.now()+30000} : undefined;
            return warning ? {items, total, warning} : {items, total};
        }
        async function single(source) {
            const page = await load(source, offset, Math.min(offset + limit, source.total ?? Infinity), limit);
            sources = [page];
            const from = offset - page.start;
            return done(page.items.slice(from, from + limit), page.total);
        }
        async function pair(requests) {
            const replies = await Promise.allSettled(requests);
            const failed = replies.findIndex(r => r.status === "rejected");
            if (failed < 0) {
                sources = replies.map(r => r.value);
                return;
            }
            const other = replies[1 - failed];
            if (other.status === "rejected") throw replies[failed].reason;
            warning = sources[failed].label + "查询失败，仅显示" + sources[1 - failed].label +
                "。原因：" + replies[failed].reason.message;
            sources = [other.value];
        }
        if (sources.length === 1) return single(sources[0]);
        if (!sources[0].items) {
            await pair(sources.map(s => load(s, 0, limit, limit)));
            if (sources.length === 1) return single(sources[0]);
            if (priority(sources[1], q) > priority(sources[0], q)) sources.reverse();
        }

        // 交替取两类，短的一类用尽后由另一类补满。直接算出前 n 条中第一类的数量，
        // 因此奇数页长、跳页、尾页和某一类为空都不需要从头读取。
        const [a, b] = sources;
        const total = a.total + b.total;
        if (offset >= total) return done([], total);
        const first = n => Math.min(a.total, Math.max(Math.ceil(n / 2), n - b.total));
        const end = Math.min(total, offset + limit);
        const left = first(offset), right = first(end);
        await pair([load(a, left, right, limit), load(b, offset - left, end - right, limit)]);
        if (sources.length === 1) return single(sources[0]);
        const items = [];
        for (let n = offset; n < end; n++) {
            const count = first(n);
            const takeFirst = first(n + 1) > count;
            const page = sources[takeFirst ? 0 : 1];
            items.push(page.items[(takeFirst ? count : n - count) - page.start]);
        }
        return done(items, total);
    }
    // 只复用静态发放模板、职业套装和外观卡列表。角色状态、存档版本与写请求不进入缓存。
    const templates = new Map(), pages = new Map();
    const keyFor = path => (window.GmCopy?.active ? "copy:" : "live:") + path;
    function read(path, fresh = false, cache = templates) {
        const key = keyFor(path), hit = cache.get(key);
        if (hit?.pending) return hit.pending;
        if (!fresh && hit?.until > Date.now()) return hit.value;
        const entry = {};
        entry.pending = api(path).then(value => {
            if (path.startsWith("items/") && Number(value?.id) !== Number(path.slice(6)))
                throw Error("物品 ID 与返回的模板不符。");
            entry.value = value;
            entry.until = Date.now() + (cache === pages ? 30000 : 60000);
            entry.pending = null;
            if ((value?.grantable === false || (cache === pages && !value?.total)) && cache.get(key) === entry) cache.delete(key);
            return value;
        }).catch(error => {
            if (cache.get(key) === entry) cache.delete(key);
            throw error;
        });
        cache.set(key, entry);
        if (cache.size > (cache === pages ? 16 : 128)) cache.delete(cache.keys().next().value);
        return entry.pending;
    }
    function clear() {
        templates.clear();
        pages.clear();
        recent = undefined;
        ++sequence;
    }
    window.GmSendSearch = {search, copyOnly, read, clear};
    window.document?.getElementById("refresh")?.addEventListener("click", clear);
})();
