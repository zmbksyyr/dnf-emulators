"use strict";
// 只在发起重建的页面显示进度，不重载其他管理员正在编辑的页面。
(() => {
    let report;
    const poll = GmPolling.create(async () => {
        if (!report) return false;
        const result = await api("resource-progress");
        if (!report) return false;
        if (result.state === "building") {
            const count = result.total ? " · " + result.completed + " / " + result.total : "";
            report(result.stage + count);
        }
        return 1000;
    }, {interval:1000});
    window.GmRefreshServerIcons = async function(onProgress) {
        report = onProgress;
        report("正在检查服务端图标索引…");
        poll.refresh();
        try {
            const result = await api("resource-progress/retry", {}, 120000);
            if (result.state !== "complete") throw Error(result.stage);
            return result.stage;
        } finally {
            report = null;
        }
    };
})();
