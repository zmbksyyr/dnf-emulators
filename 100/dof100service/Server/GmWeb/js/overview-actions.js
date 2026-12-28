// 总览右栏沿用原编辑按钮和页签，切换角色时不发起额外的数据请求。
(() => {
    "use strict";
    if (window.GmCopy?.active) return;
    const side = document.querySelector(".arad-overview-side");
    const metrics = side.querySelector(".arad-metrics");
    const panel = side.querySelector(".gm-progression");
    const actions = panel.querySelector(".progression-actions");
    const header = document.createElement("div");
    header.className = "oa-profile";
    header.innerHTML = `
        <div class="oa-line">
            <h2></h2><span class="oa-online"></span>
            <button type="button" title="刷新角色" aria-label="刷新角色">
                <svg class="ui-icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M20 11a8 8 0 0 0-14-5L3 9m0-6v6h6m-5 4a8 8 0 0 0 14 5l3-3m0 6v-6h-6"/></svg>
            </button>
        </div>
        <div class="oa-meta"><span></span></div>`;
    const refresh = header.querySelector("button");
    refresh.onclick = () => document.getElementById("refresh").click();
    const level = metrics.querySelector('[data-tone="level"]');
    level.querySelector(".arad-metric-label").textContent = "Lv.";
    level.setAttribute("aria-label","设置角色等级");
    header.querySelector(".oa-meta").prepend(level);
    metrics.querySelector('[data-tone="sp"] .arad-metric-label').textContent = "可用 SP";
    side.prepend(header);
    const fatigue = document.createElement("div");
    fatigue.className = "oa-fatigue";
    fatigue.innerHTML = '<span>疲劳值</span><progress aria-label="剩余疲劳值" max="1" value="0"></progress><span>—</span>';
    const bar = fatigue.querySelector("progress");
    metrics.after(fatigue);
    function setProgress(data) {
        const available = data?.fatigue != null && data.fatigueLimit > 0;
        bar.max = available ? data.fatigueLimit : 1;
        bar.value = available ? data.fatigue : 0;
        fatigue.lastElementChild.textContent = available ? data.fatigue + " / " + data.fatigueLimit : "—";
    }
    window.GmOverviewActions = {setProgress};
    function identity() {
        const role = window.DNF100GMContext.getCharacter();
        if (!role) return;
        header.querySelector("h2").textContent = role.name;
        const online = header.querySelector(".oa-online");
        online.classList.toggle("is-online", !!role.online);
        online.textContent = role.online ? "在线" : "离线";
        header.querySelector(".oa-meta > span").textContent = [characterJob(role), GmTarget.display(role)].filter(Boolean).join(" · ");
        refresh.disabled = window.DNF100GMContext.getStatus().busy;
    }
    document.addEventListener("dnf100:character-selected", identity);
    document.addEventListener("dnf100:characters-updated", identity);
    document.addEventListener("dnf100:state-changed", identity);
    identity();

    // 保持原按钮的事件、能力校验与 DOM 顺序，快捷入口只调整视觉顺序。
    const title = panel.querySelector("h3");
    title.textContent = "快捷操作";
    const options = [];
    let section;
    const group = (order, text, fixed = false) => {
        const heading = document.createElement("h4");
        heading.textContent = text;
        heading.style.order = order;
        if (fixed) heading.dataset.fixed = "";
        panel.append(heading);
        section = heading;
    };
    function link(order, tab, text, glyph) {
        const source = document.querySelector('.tool-navigation [data-tab="' + tab + '"]');
        const button = document.createElement("button");
        button.type = "button";
        button.innerHTML = '<span class="arad-glyph">' + uiIcon(glyph) + '</span><span>' + text + '</span>';
        button.style.order = order;
        button.onclick = () => source.click();
        actions.append(button);
        options.push({tab,button,text,section});
    }
    group(10,"角色与成长",true);
    actions.querySelector('[data-progress-action="grow"]').style.order = 11;
    link(12,"quests","任务管理","quests");
    const main = actions.querySelector('[data-progress-action="complete-quests"]');
    main.style.order = 13;
    main.querySelector("span:last-child").textContent = "一键主线";
    main.setAttribute("aria-label","一键完成主线任务");
    actions.querySelector("#premium-open").style.order = 14;
    // 用含当前数值的原生 SP / TP 编辑器替代重复入口。
    for (const point of metrics.querySelectorAll("[data-progress-action]")) {
        point.style.order = 15;
        panel.append(point);
    }
    group(20,"副本与玩法");
    link(21,"raid-progress","攻坚与周常","dungeons");
    link(22,"weiyang","未央幻境","weiyang");
    link(23,"dungeon-rules","副本难度","testing");
    link(24,"mercenary","阿拉德佣兵","activities");
    group(30,"其他");
    link(31,"mail","邮件记录","mail");
    link(32,"equip-options","词条自定义","custom");
    link(33,"save-values","活动与存档","inventory");
    link(34,"wedding","婚姻与心意点","fatigue");
    group(40,"更多角色操作",true);
    for (const extra of actions.querySelectorAll("button.secondary")) {
        if (!extra.querySelector("svg")) {
            const icon = document.createElement("span");
            icon.className = "arad-glyph";
            icon.innerHTML = uiIcon(extra.textContent === "宠物状态" ? "magical" : "testing");
            extra.prepend(icon);
        }
    }

    // 只定制通过总览打开的常用页面，不改变左侧菜单、存档或选择目标。
    const preferences = document.createElement("details");
    preferences.className = "oa-preferences";
    preferences.innerHTML = '<summary>自定义入口</summary><div></div>';
    panel.prepend(preferences);
    const key = "gm100.overview-hidden-pages.v1";
    let hidden = new Set();
    try { hidden = new Set(JSON.parse(localStorage.getItem(key) || "[]")); } catch {}
    function updateGroups() {
        for (const heading of panel.querySelectorAll("h4:not([data-fixed])")) {
            const pages = options.filter(page => page.section === heading);
            heading.hidden = pages.length > 0 && pages.every(page => page.button.hidden);
        }
    }
    for (const {tab,button,text} of options) {
        const choice = document.createElement("label");
        const check = document.createElement("input");
        check.type = "checkbox";
        check.checked = !hidden.has(tab);
        button.hidden = !check.checked;
        check.onchange = () => {
            button.hidden = !check.checked;
            updateGroups();
            if (check.checked) hidden.delete(tab);
            else hidden.add(tab);
            try { localStorage.setItem(key,JSON.stringify([...hidden])); } catch {}
        };
        choice.append(check,text);
        preferences.lastElementChild.append(choice);
    }
    updateGroups();
})();
