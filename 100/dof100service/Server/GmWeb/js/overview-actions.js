// 保留服务端回执和进度请求的时序，展示交给 Vue 工作台。
(() => {
    "use strict";
    if (window.GmCopy?.active) return;
    window.GmOverviewActions = {
        progress: null,
        setProgress(data) {
            this.progress = data;
            document.dispatchEvent(new Event("dnf100:overview-progress"));
        }
    };
})();
