// Use the same item detail, mail request IDs and operation log as single-item grants.
(() => {
    "use strict";
    const inFlight = new Map();

    function positiveInt(value, max) {
        if (typeof value === "string" && /^\d+$/.test(value.trim())) value = Number(value);
        return Number.isInteger(value) && value > 0 && value <= max ? value : 0;
    }

    async function lookup(code, quantity = 1) {
        const itemId = positiveInt(code, 0xffffffff);
        const count = positiveInt(quantity, 1000000);
        const row = {itemId, count, name: ""};
        if (!itemId) return {...row, error: "物品代码应为 1 至 4294967295 的整数。"};
        if (!count) return {...row, error: "数量应为 1 至 1000000 的整数。"};
        try {
            // Share concurrent lookups, but revalidate the catalog and limit on each send.
            if (!inFlight.has(itemId)) {
                const path = "items/" + itemId;
                const task = window.GmSendSearch?.read(path, true) ?? api(path);
                inFlight.set(itemId, task.finally(() => inFlight.delete(itemId)));
            }
            const detail = await inFlight.get(itemId);
            if (detail?.id !== itemId) return {...row, error: "物品代码与返回的物品信息不符。"};
            row.name = detail.name || "物品 #" + itemId;
            if (detail.grant === "talisman" || detail.grant === "creature") {
                row.error = "需要放入专用栏位，请在物品列表中单独发放。";
            } else if (detail.kind === "equipment") {
                row.error = "请在「物品发送」列表中点击装备旁的「发放…」配置装备。";
            } else if (detail.grantable !== true || detail.kind !== "stackable" || detail.grant !== "mail") {
                row.error = detail.refusal || "代码不存在或不支持普通物品邮件。";
            } else if (!Number.isInteger(detail.maximumCount) || detail.maximumCount < 1) {
                row.error = "无法确认这件物品的邮件数量上限。";
            } else if (count > detail.maximumCount) {
                row.error = "这件物品每封邮件最多发放 " + detail.maximumCount + " 件。";
            }
        } catch (error) {
            row.error = error.message || "物品信息读取失败。";
        }
        return row;
    }

    async function post(id, {itemId, count, requestId}) {
        try {
            const reply = await api("characters/" + id + "/stackable-mail", {requestId, itemId, count});
            if (reply.queued === true || reply.status === "Queued") {
                return {state: "queued", message: reply.message || "请求已保存，等待投递。"};
            }
            if (reply.status === "Granted" || reply.status === "Replay") {
                return {state: "success", message: reply.message || "邮件已送达。"};
            }
            return {state: "unknown", message: "未收到有效的发放回执，请先刷新邮箱核对。"};
        } catch (error) {
            // Mirrors app.js: timeout, server fault or transport failure may follow a committed grant.
            const rejected = error.notImplemented || (error.confirmed && error.httpStatus < 500 && error.httpStatus !== 408);
            return {state: rejected ? "error" : "unknown", message: error.message};
        }
    }

    async function send(items, target, onUpdate, shouldStop = () => false) {
        if (busy || window.GmOperationActivity?.pending()) throw Error("当前操作尚未完成，请稍后再试。");
        if (!target?.id || !selected) throw Error("请先选择收件角色。");
        const {id, name} = target;
        const {accountId = selected.accountId, uid = selected.uid, cid = selected.cid} = target;
        const summary = {success: 0, queued: 0, error: 0, unknown: 0, stopped: false, message: ""};
        function stop(reason) {
            summary.stopped = true;
            summary.message = reason;
            return summary;
        }
        function interrupted() {
            if (shouldStop()) return "已停止，剩余物品未发送。";
            if (!selected || selected.id !== id || selected.name !== name ||
                selected.accountId !== accountId || selected.uid !== uid || selected.cid !== cid) {
                return "收件角色已变化，已停止发送。";
            }
            if (!onlineMailReady || window.GmOperationActivity?.pending()) return "邮件服务暂不可用或有其他操作，已停止发送。";
            return "";
        }

        // Snapshot the confirmed payload. UI callbacks receive the original row, never the wire payload.
        const batch = items.filter(row => row.state !== "success" && row.state !== "queued")
            .map(row => ({row, itemId: row.itemId, count: row.count, requestId: row.requestId}));
        if (!batch.length) throw Error("清单中没有待发送的物品。");
        busy = true;
        try {
            lock();
            const codes = new Set();
            const requests = new Set();
            for (const entry of batch) {
                const reason = interrupted();
                if (reason) return stop(reason);
                const detail = await lookup(entry.itemId, entry.count ?? 0);
                const {itemId, count} = detail;
                const key = JSON.stringify([id, itemId, count]);
                const pending = stackRequests.get(key);
                const requestId = pending || entry.requestId || crypto.randomUUID();
                let issue = detail.error;
                if (!issue && codes.has(itemId)) issue = "代码重复，请先合并相同物品的数量。";
                if (!issue && (requests.has(requestId) || (entry.requestId && pending && pending !== entry.requestId) ||
                    (entry.requestId && !pending && [...stackRequests.values()].includes(entry.requestId)))) {
                    issue = "原请求与当前收件角色或物品不一致，请先核对邮件记录。";
                }
                if (issue) {
                    summary.error++;
                    // A failed local preflight says nothing about a previous unconfirmed POST.
                    const state = entry.row.state === "unknown" ? "unknown" : "error";
                    onUpdate(entry.row, {state, message: issue, requestId: entry.requestId});
                    continue;
                }
                codes.add(itemId);
                requests.add(requestId);
                Object.assign(entry, {itemId, count, key, requestId});
            }
            if (summary.error) return stop("清单校验未通过，本次未发送邮件。");

            for (const entry of batch) {
                const reason = interrupted();
                if (reason) return stop(reason);
                const {row, key, requestId} = entry;
                onUpdate(row, {state: "sending", message: "正在投递…", requestId});
                stackRequests.set(key, requestId);
                const result = await post(id, entry);
                if (result.state !== "unknown") stackRequests.delete(key);
                summary[result.state]++;
                onUpdate(row, {...result, requestId});
                if (result.state === "unknown" || result.state === "error") return stop(result.message);
            }
            summary.message = "已送达 " + summary.success + " 封，已排队 " + summary.queued + " 封。";
            return summary;
        } finally {
            try {
                if (summary.success && selected?.id === id) await refresh();
            } finally {
                busy = false;
                lock();
            }
        }
    }

    window.GmDelivery = {lookup, send};
})();
