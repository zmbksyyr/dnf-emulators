"use strict";
(() => {
    const panel = document.querySelector("[data-panel=premiums]");
    const gm = window.DNF100GMContext;
    const day = 86400, forever = 4294967295;
    const groups = [["会员特权",[56,131]],["普通契约",[22,27,84,97]],["魔王之契约",[249,250,251,252,253,254,255]]];
    const names = {8:"商贸许可证",22:"霸王之契约",27:"达人之契约",56:"黑钻会员",84:"成长之契约",97:"晶之契约",121:"特权（名称待确认）",131:"优享礼遇"};
    const effects = {56:"疲劳上限 +21，击杀经验 +5%",131:"可指定期限或永久开通",22:"可穿戴更高等级的装备",
        27:"可提前学习高等级技能",84:"击杀经验 +20%",97:"晶体赋予武器属性"};
    const nameOf = t => names[t.type] || t.name?.replace(/^魔王之契约：/,"") || "契约 #" + t.type;
    const effectOf = t => effects[t.type] || (t.type === 250 ? "每个角色每天 " + t.dailyLimit + " 组" : "每天 " + t.dailyLimit + " 次");
    function make(tag,text,cls) {
        const n = document.createElement(tag);
        if (text != null) n.textContent = text;
        if (cls) n.className = cls;
        return n;
    }
    panel.innerHTML = '<div class="pc-head"><div><div class="pc-name">会员契约 <span>账号共享</span></div>' +
        '<div id="premium-notice" role="status"></div></div><div class="pc-target"><label>当前账号 ' +
        '<select id="premium-account" aria-label="当前账号与角色"></select></label><button id="premium-reload" type="button">刷新</button></div></div>' +
        '<div id="premium-sheet" hidden><div class="pc-scroll"><table id="premium-table" aria-label="账号会员契约"><thead><tr>' +
        '<th>分类</th><th>编号</th><th>契约名称</th><th>权益与次数</th><th>状态</th><th>到期时间（北京时间）</th><th>剩余</th>' +
        '<th colspan="2">操作</th></tr></thead></table></div><div class="pc-foot"><span id="premium-count"></span>' +
        '<button type="button" id="premium-more" aria-controls="premium-archive" aria-expanded="false"></button></div>' +
        '<div id="premium-archive" hidden></div></div>';
    const dialog = make("dialog",null,"pc-dialog");
    dialog.setAttribute("aria-labelledby","premium-title");
    dialog.innerHTML = '<form novalidate><div class="pc-heading"><div><div id="premium-title"></div><div id="premium-owner"></div></div>' +
        '<button type="button" data-cancel aria-label="退出修改">×</button></div><div class="pc-body">' +
        '<div id="premium-term"><div id="premium-field"></div><div class="pc-days" role="group" aria-labelledby="premium-field">' +
        [7,30,90,365].map(n => '<button type="button" data-term="'+n+'">'+n+' 天</button>').join("") +
        '<button type="button" data-term="days">自定义</button></div>' +
        '<div id="premium-extra"><button type="button" data-term="until">指定到期时间</button><button type="button" data-term="forever">永久</button></div>' +
        '<label hidden>自定义天数 <input id="premium-days" data-no-slider type="number" min="1" max="3650" step="1"> 天（1 至 3650）</label>' +
        '<label hidden>北京时间 <input id="premium-until" type="datetime-local" max="2106-02-07T14:28"></label></div>' +
        '<div id="premium-warning" hidden></div><div class="pc-compare" aria-live="polite">' +
        '<span id="premium-from"></span><span id="premium-before"></span><span id="premium-to"></span><span id="premium-after"></span></div>' +
        '<div id="premium-status" role="status"></div></div><div class="pc-footer"><button type="button" data-cancel>取消</button>' +
        '<button type="submit" id="premium-submit">确认</button></div></form>';
    document.body.append(dialog);
    const el = id => document.getElementById("premium-" + id);
    const table = el("table"), picker = el("account"), submit = el("submit");
    const requests = new Map(), pending = new Map();
    let owner, data, loadedAt, draft, seq = 0, saving = false;
    const now = () => data.now + Math.floor((performance.now() - loadedAt) / 1000);
    const time = n => new Date((n + 28800)*1000).toISOString().slice(0,16).replace("T"," ");
    const permanent = t => t.type === 131 && t.until === forever;
    const expiry = t => permanent(t) ? "永久" : t.until ? time(t.until) : "—";
    function left(t) {
        const n = t.until - now();
        if (permanent(t)) return "永久";
        if (!(n > 0)) return "—";
        if (n >= day) return Math.ceil(n/day) + " 天";
        if (n >= 3600) return Math.floor(n/3600) + " 小时";
        return Math.ceil(n/60) + " 分钟";
    }
    const current = () => owner && gm.getCharacter()?.id === owner.id && gm.getCharacter()?.accountId === owner.accountId;
    function reason() {
        const caps = window.GmCapabilities;
        if (caps?.loaded && !caps.implemented("account.premium")) return "本服未开放会员契约。";
        if (!gm.getStatus().adminReady) return "服务未就绪，暂时无法修改。";
        if (!current()) return "角色已切换，请刷新。";
        if (!data.editable || owner.accountOnline || owner.accountPlaying || owner.online)
            return "账号有角色在游戏中，请返回选角或退出游戏后点「刷新」。";
        return "";
    }
    function controls() {
        const locked = saving || gm.getStatus().busy;
        picker.disabled = locked;
        el("reload").disabled = locked || !gm.getCharacter();
        if (!data) return;
        const issue = reason();
        el("notice").textContent = issue || (pending.get(owner.accountId)?.size ?
            "修改已保存，请重新进入角色核对。" : "修改后，请重新进入角色查看效果。");
        for (const b of table.querySelectorAll("button")) b.disabled = locked || !!issue;
        if (draft) preview();
    }
    function more() {
        const hidden = el("archive").hidden;
        el("more").setAttribute("aria-expanded",String(!hidden));
        el("more").textContent = (hidden ? "查看" : "收起") + "未接入的契约（" + el("archive").childElementCount + "）" + (hidden ? "⌄" : "⌃");
    }
    el("more").onclick = () => {el("archive").hidden = !el("archive").hidden; more();};
    function draw() {
        const byId = new Map(data.types.map(t => [t.type,t]));
        const old = data.types.filter(t => t.implemented === false);
        const body = document.createDocumentFragment();
        let count = 0, enabled = 0;
        for (const [category, ids] of groups) {
            const list = ids.map(id => byId.get(id)).filter(t => t && t.implemented !== false);
            const group = make("tbody");
            list.forEach((t, i) => {
                const row = group.insertRow();
                row.dataset.type = t.type;
                if (!i) {
                    const label = make("th",category);
                    label.scope = "rowgroup";
                    label.rowSpan = list.length;
                    row.append(label);
                }
                const on = t.until > now();
                count++;
                if (on) enabled++;
                const state = make("td");
                state.append(make("span",on ? "已开通" : t.until ? "已到期" : "未开通",on ? "pc-green" : ""));
                if (pending.get(owner.accountId)?.has(t.type)) state.append(make("small","待重登"));
                row.append(make("td",t.type),make("td",nameOf(t),"pc-text"),make("td",effectOf(t),"pc-text"),state,
                    make("td",expiry(t)),make("td",left(t),"pc-left"));
                function action(key,text) {
                    const button = make("button",text,key === "open" ? "pc-green" : "");
                    button.type = "button";
                    button.dataset.action = key;
                    button.setAttribute("aria-label",text + nameOf(t));
                    button.onclick = () => edit(t,key);
                    const cell = make("td",null,"pc-action");
                    cell.append(button);
                    row.append(cell);
                }
                action(on ? "renew" : "open",on ? permanent(t) ? "修改" : "续期" : "开通");
                if (on) action("close","关闭");
                else row.append(make("td","—","pc-action"));
            });
            body.append(group);
        }
        table.querySelectorAll("tbody").forEach(n => n.remove());
        table.append(body);
        el("count").textContent = "可管理 " + count + " 项　·　已开通 " + enabled + " 项";
        el("more").hidden = !old.length;
        el("archive").replaceChildren(...old.map(t => {
            const line = make("div");
            line.append(make("span",t.type),make("span",nameOf(t)),make("span","未接入"));
            return line;
        }));
        more();
        el("sheet").hidden = false;
        controls();
    }
    async function load() {
        if (panel.hidden || saving) return;
        const ticket = ++seq;
        if (dialog.open) cancel();
        owner = gm.getCharacter();
        data = null;
        el("sheet").hidden = true;
        const roster = gm.getCharacters();
        picker.replaceChildren(...roster.map(c => new Option((c.accountName || c.accountId) + "　" + c.name +
            (c.online ? " · 游戏中" : " · 离线"),c.id)));
        picker.value = owner?.id ?? "";
        controls();
        el("notice").textContent = owner ? "正在读取会员契约…" : "请先选择角色。";
        if (!owner) return;
        if (owner.accountPlaying || owner.online) pending.delete(owner.accountId);
        try {
            const reply = await api("characters/" + owner.id + "/premiums");
            if (ticket !== seq || !current()) return;
            if (String(reply.characterId) !== String(owner.id) || String(reply.accountId) !== String(owner.accountId))
                throw Error("账号或角色已变化，请刷新后重试。");
            data = reply;
            loadedAt = performance.now();
            draw();
        } catch (e) {
            if (ticket === seq) {data = null; el("notice").textContent = e.message;}
        }
    }
    function preview() {
        const {item,action,term} = draft;
        const close = action === "close", absolute = term === "until", unlimited = term === "forever";
        const custom = term === "days", days = custom ? el("days").valueAsNumber : Number(term);
        const verb = close ? "关闭" : action === "open" ? "开通" : absolute || unlimited || permanent(item) ? "修改" : "续期";
        const at = now(), start = permanent(item) ? at : Math.max(at,item.until || 0);
        const until = close ? 0 : unlimited ? forever : absolute ? Date.parse(el("until").value + "+08:00")/1000 : start + days*day;
        let issue = reason();
        if (!issue && action !== "open" && !(item.until > at)) issue = "该契约已到期，请取消后重新开通。";
        if (!issue && custom && (!Number.isInteger(days) || days < 1 || days > 3650)) issue = "天数须为 1 至 3650 的整数。";
        if (!issue && !close && (!(until > at) || ((item.type === 131 || item.type >= 249) && until > forever))) issue = "请选择未来的有效时间，最晚至 2106-02-07 14:28。";
        if (!issue && !close && until === item.until) issue = "期限未变化，请选择新的期限。";
        el("title").textContent = verb + nameOf(item);
        el("field").textContent = verb === "修改" ? "调整期限" : verb + "时长";
        el("days").parentElement.hidden = !custom;
        el("until").parentElement.hidden = !absolute;
        dialog.querySelectorAll("[data-term]").forEach(b => b.setAttribute("aria-pressed",String(b.dataset.term === term)));
        el("from").textContent = action === "open" ? "开通时间" : "原到期时间";
        el("before").textContent = action === "open" ? time(at) : expiry(item);
        el("to").textContent = close ? "关闭后" : verb + "后到期";
        el("after").textContent = issue ? "—" : close ? "未开通" : unlimited ? "永久" : time(until);
        el("status").textContent = draft.error || issue || (close ? "仅关闭这一项，其他契约不受影响。" :
            verb === "续期" ? "从原到期时间顺延，重新进入角色后生效。" : "按北京时间计算，重新进入角色后生效。");
        submit.textContent = saving ? "保存中…" : "确认" + verb + (close || absolute || unlimited || issue ? "" : " " + days + " 天");
        submit.classList.toggle("pc-green",action === "open");
        submit.disabled = !!issue || saving || gm.getStatus().busy;
        draft.verb = verb;
        draft.change = close || absolute || unlimited ? {until} : {days};
    }
    function edit(item,action) {
        if (reason() || saving || gm.getStatus().busy) return;
        draft = {item,action,term:permanent(item) && action !== "close" ? "until" : "30"};
        const close = action === "close";
        el("owner").textContent = (owner.accountName || owner.accountId) + " · " + owner.name + " · 全角色共享";
        el("term").hidden = close;
        el("extra").hidden = item.type !== 131;
        el("warning").hidden = !close && !permanent(item);
        el("warning").textContent = close ? (permanent(item) ? "将取消永久资格。" : "将清空剩余 " + left(item) + "，无法恢复。") +
            "账号下所有角色都将失去这项权益。" : "将把永久礼遇改为限时礼遇。";
        el("days").value = "30";
        el("until").value = time(Math.min(forever,(permanent(item) ? now() : Math.max(now(),item.until || 0)) + 30*day)).replace(" ","T");
        preview();
        dialog.showModal();
        dialog.querySelector(close ? "button[data-cancel]" : '[data-term][aria-pressed="true"]').focus();
    }
    function cancel() {if (!saving) {draft = null; dialog.close();}}
    dialog.oncancel = e => {e.preventDefault(); cancel();};
    dialog.querySelectorAll("[data-cancel]").forEach(b => b.onclick = cancel);
    dialog.querySelectorAll("[data-term]").forEach(b => b.onclick = () => {
        draft.term = b.dataset.term;
        draft.error = "";
        preview();
        if (draft.term === "days") el("days").select();
    });
    dialog.oninput = () => {draft.error = ""; preview();};
    dialog.querySelector("form").onsubmit = async event => {
        event.preventDefault();
        if (!draft || saving) return;
        preview();
        if (submit.disabled) return;
        const {item,change,verb} = draft;
        const request = {revision:data.revision,type:item.type,expectedUntil:item.until || 0,...change};
        const key = JSON.stringify([owner.id,owner.accountId,request]);
        if (!requests.has(key)) requests.set(key,{requestId:crypto.randomUUID(),...request});
        saving = true;
        dialog.querySelectorAll("input,button").forEach(b => b.disabled = true);
        controls();
        let reload = false;
        try {
            const answer = await api("characters/" + owner.id + "/premium",requests.get(key));
            requests.delete(key);
            if (!pending.has(owner.accountId)) pending.set(owner.accountId,new Set());
            pending.get(owner.accountId).add(item.type);
            message(answer.replay ? "该操作已处理，未重复执行。" : "已保存「" + nameOf(item) + "」" + verb + "设置，请重新进入角色核对。");
            reload = true;
        } catch (e) {
            if (e.confirmed && e.httpStatus < 500 && e.httpStatus !== 408) requests.delete(key);
            draft.error = e.message;
            reload = e.reason === "gm_revision_changed";
            message(e.message,"error");
        } finally {
            saving = false;
            dialog.querySelectorAll("input,button").forEach(b => b.disabled = false);
            if (reload) {
                cancel();
                data = null;
                el("sheet").hidden = true;
                el("notice").textContent = "正在刷新…";
                await refresh();
            }
            controls();
        }
    };
    picker.onchange = () => gm.selectCharacter(picker.value);
    el("reload").onclick = () => refresh();
    new MutationObserver(() => {if (!panel.hidden) load();}).observe(panel,{attributes:true,attributeFilter:["hidden"]});
    document.addEventListener("dnf100:character-selected",load);
    document.addEventListener("dnf100:state-changed",controls);
    setInterval(() => {
        if (!data || panel.hidden || saving) return;
        for (const row of table.querySelectorAll("tbody tr")) {
            const item = data.types.find(t => t.type === Number(row.dataset.type));
            if ((item.until > now()) !== !!row.querySelector("span.pc-green")) {draw();break;}
            const cell = row.querySelector(".pc-left"), remaining = left(item);
            if (cell.textContent !== remaining) cell.textContent = remaining;
        }
        if (draft) preview();
    },1000);
    if (!panel.hidden) load();
})();
