"use strict";
(() => {
    if(window.GmCopy?.active)return;
    const personal = {
        profile:"名称、等级与职业", skills:"技能加点与技能栏", quests:"任务进度", wallet:"角色金币与代币",
        gear:"穿戴装备与属性", bag:"背包与扩展", storage:"个人仓库", avatar:"时装与外观",
        pet:"宠物及装备", mail:"邮件与附件", dungeon:"副本、疲劳与奖励", extra:"其他角色存档"
    };
    const shared = {
        vault:"账号金库与金币", materials:"共享材料与碎片", cash:"点券、黑钻与特权",
        adventure:"冒险团", common:"共享设置与其他"
    };
    const actions = {export:"导出备份",import:"导入备份",clone:"克隆账号",rename:"修改账号",password:"修改密码"};
    const button = document.createElement("button");
    button.type = "button";
    button.id = "gm-transfer-open";
    button.textContent = "角色备份";
    button.title = "导入 / 导出角色、克隆账号、修改账号和密码";
    button.setAttribute("aria-haspopup", "dialog");
    $(".arad-character-open").after(button);
    const modal = GmUI.modal();
    modal.id = "gm-transfer";
    modal.setAttribute("aria-labelledby","gm-transfer-title");
    modal.innerHTML = `
        <form autocomplete="off" novalidate>
            <header><h2 id="gm-transfer-title">存档与账号管理</h2>
                <button type="button" class="secondary" data-close aria-label="关闭">×</button></header>
            <div id="transfer-target"></div>
            <nav aria-label="存档操作"></nav>
            <main>
                <section data-for="import">
                    <label class="tr-field">备份文件<input id="transfer-file" type="file" accept=".gm100"></label>
                    <label class="tr-field">备份角色<select id="transfer-source" disabled></select></label>
                    <label class="tr-field">写入方式<select id="transfer-mode">
                        <option value="new">新增角色（重名自动加前缀）</option>
                        <option value="overwrite">只覆盖当前角色（自动备份旧数据）</option>
                    </select></label>
                    <p class="hint">支持同版 .gm100 文件。恢复自动备份时，请选择服务端 runtime/gm-restore 下的文件。</p>
                </section>
                <section data-for="export import">
                    <div class="tr-line"><strong>角色个人数据</strong>
                        <button type="button" class="secondary" data-pick="all">全选</button>
                        <button type="button" class="secondary" data-pick="reverse">反选</button>
                        <button type="button" class="secondary" data-pick="none">清空</button></div>
                    <div id="transfer-personal" class="tr-groups"></div>
                    <div class="tr-line"><strong>账号共享数据</strong><small>单独勾选，恢复时影响整个账号</small></div>
                    <div id="transfer-shared" class="tr-groups"></div>
                    <p class="hint" id="transfer-summary"></p>
                </section>
                <section data-for="clone">
                    <p class="hint">将此账号下全部角色和共享数据复制到一个新登录账号。原账号不变，重名角色自动加前缀。</p>
                    <label class="tr-field">新账号<input id="transfer-new-account" autocomplete="off" maxlength="16" placeholder="2～16 位小写字母、数字或下划线"></label>
                </section>
                <section data-for="rename">
                    <p class="hint" id="transfer-rename-note"></p>
                    <label class="tr-field">新账号名<input id="transfer-rename" autocomplete="off" maxlength="16" placeholder="2～16 位小写字母、数字或下划线"></label>
                </section>
                <section data-for="clone password">
                    <label class="tr-field">新密码<input type="password" id="transfer-password" autocomplete="new-password" maxlength="64" placeholder="4～64 位"></label>
                    <label class="tr-field">确认密码<input type="password" id="transfer-repeat" autocomplete="new-password" maxlength="64" placeholder="再输入一次"></label>
                    <p class="hint" data-for="password">仅限本服注册账号；单机 local 不使用密码。修改后原登录票据会失效。</p>
                </section>
            </main>
            <footer>
                <progress hidden aria-label="正在处理"></progress>
                <div id="transfer-result" role="status"></div>
                <button type="button" class="secondary" data-close>关闭</button>
                <button type="submit" id="transfer-run"></button>
            </footer>
        </form>`;
    document.body.append(modal);
    const find = selector => modal.querySelector(selector);
    const form = find("form"), file = find("#transfer-file"), mode = find("#transfer-mode"), source = find("#transfer-source");
    const password = find("#transfer-password"), repeat = find("#transfer-repeat"), destination = find("#transfer-new-account"), renamed = find("#transfer-rename");
    const run = find("#transfer-run"), result = find("#transfer-result"), summary = find("#transfer-summary");
    let action, account, role, working = false, archive, preview;
    const groups = new Map();
    for (const [kind, labels] of [["personal",personal],["shared",shared]]) {
        for (const [key, text] of Object.entries(labels)) {
            const label = document.createElement("label"), check = document.createElement("input");
            check.type = "checkbox";
            check.value = key;
            label.append(check,text);
            find("#transfer-" + kind).append(label);
            groups.set(key, check);
        }
    }
    const picked = () => [...groups].filter(([,input]) => input.checked && !input.disabled).map(([key]) => key);
    function populate(available) {
        for (const [key,input] of groups) {
            input.disabled = !available.includes(key);
            input.checked = !input.disabled && key in personal;
        }
    }
    function status(text = "", error = false) {
        result.textContent = text;
        result.classList.toggle("tr-error", error);
    }
    function update() {
        const selected = picked(), count = selected.filter(key => key in personal).length;
        const single = !!role && source.value !== "-1";
        mode.options[1].disabled = !single;
        if (!single) mode.value = "new";
        mode.disabled = !count || !role || !single;
        const hasShared = selected.some(key => key in shared);
        summary.textContent = "已选个人 " + count + " 项 · 共享 " + (selected.length-count) + " 项。"+
            (action === "export" ? "导出不包含账号密码。" :
            (count ? "新增或跨职业换角需全部个人数据。" : "未选个人数据，不会新增或覆盖角色。")+
            (hasShared ? "将替换勾选的共享数据。" : "账号共享数据不变。"));
        run.textContent = action !== "import" ? actions[action] :
            !count && hasShared ? "恢复共享数据" : mode.value === "overwrite" ? "覆盖当前角色" : "新增导入";
        run.disabled = working || (action === "import" && !preview) ||
            (["password","rename"].includes(action) && account === "local");
    }
    function reset(actionName) {
        action = actionName;
        archive = preview = null;
        form.reset();
        find("main").scrollTop = 0;
        source.replaceChildren(new Option("请先选择 .gm100 文件",""));
        source.disabled = true;
        mode.value = role ? "overwrite" : "new";
        password.value = repeat.value = destination.value = "";
        for (const section of modal.querySelectorAll("[data-for]")) section.hidden = !section.dataset.for.split(" ").includes(action);
        for (const tab of modal.querySelectorAll("[data-action]")) tab.setAttribute("aria-pressed", String(tab.dataset.action === action));
        find("#transfer-rename-note").textContent = account === "local"
            ? "local 是单机固定登录账号，改名后单机会读不到角色，所以不能修改。需要新账号名时请用“克隆账号”。"
            : "只改登录账号名，角色、物品和密码都不变。该账号必须已完全退出游戏，改后用新账号名登录。";
        renamed.disabled = account === "local";
        populate(action === "export" ? [...groups.keys()] : []);
        status();
        update();
    }
    function open(actionName, user, target = null) {
        if (working || busy || window.GmOperationActivity?.pending()) return message("请先等待当前操作完成。","warning");
        if (!user?.accountName) return message("请先选择账号或角色。","warning");
        account = user.accountName;
        role = target ? {...target} : null;
        find("#transfer-target").textContent = "账号 " + account + "　·　" +
            (role ? role.name + "　Lv." + role.level + " " + characterJob(role) + "　ID " + role.id : "全部角色（不可覆盖）");
        reset(actionName);
        GmUI.openModal(modal);
        find('[data-action="'+action+'"]').focus();
    }
    for (const [key,text] of Object.entries(actions)) {
        const tab = document.createElement("button");
        tab.type = "button";
        tab.dataset.action = key;
        tab.className = "secondary";
        tab.textContent = text;
        tab.onclick = () => { if (key !== action) reset(key); };
        find("nav").append(tab);
    }
    for (const pick of modal.querySelectorAll("[data-pick]")) pick.onclick = () => {
        for (const key of Object.keys(personal)) {
            const check = groups.get(key);
            if (!check.disabled) check.checked = pick.dataset.pick === "reverse" ? !check.checked : pick.dataset.pick === "all";
        }
        status();
        update();
    };
    form.oninput = () => { status(); update(); };
    form.onchange = event => {
        if (event.target === groups.get("profile") && event.target.checked && !groups.get("skills").disabled)
            groups.get("skills").checked = true;
        if (event.target === groups.get("skills") && !event.target.checked) groups.get("profile").checked = false;
        update();
    };
    modal.oncancel = event => { if (working) event.preventDefault(); };
    for (const close of modal.querySelectorAll("[data-close]")) close.onclick = () => { if (!working) GmUI.closeModal(modal); };
    modal.onclose = () => {
        password.value = repeat.value = destination.value = file.value = "";
        archive = preview = null;
        source.replaceChildren();
    };
    async function execute(title, task) {
        if (working) return;
        working = true;
        form.inert = true;
        find("progress").hidden = false;
        status(title);
        update();
        try { await task(); }
        catch (error) { status(error.message,true); }
        finally {
            working = false;
            form.inert = false;
            find("progress").hidden = true;
            password.value = repeat.value = "";
            update();
        }
    }
    function read(file) {
        return new Promise((resolve,reject) => {
            const reader = new FileReader();
            reader.onload = () => resolve(reader.result.split(",")[1]);
            reader.onerror = () => reject(Error("无法读取备份文件。"));
            reader.readAsDataURL(file);
        });
    }
    file.onchange = () => execute("正在读取并校验备份…", async () => {
        archive = preview = null;
        source.disabled = true;
        source.replaceChildren();
        populate([]);
        const input = file.files[0];
        if (!input?.size || !/\.gm100$/i.test(input.name) || input.size > 18*1024*1024)
            throw Error("请选择不超过 18 MiB 的 .gm100 备份。");
        const data = await read(input);
        const info = await api("transfer/preview",{data},120000);
        if (!info.roles?.length || !Array.isArray(info.groups)) throw Error("无法读取角色和分类信息。");
        for (const [i,entry] of info.roles.entries())
            source.add(new Option(entry.name+" · Lv."+entry.level+" "+entry.job+" · 物品 "+entry.items+" · 特殊 "+entry.special,String(i)));
        if (info.roles.length > 1) source.add(new Option("全部 "+info.roles.length+" 个角色（仅新增）","-1"));
        source.value = !role && info.roles.length>1 ? "-1" : "0";
        source.disabled = info.roles.length === 1;
        mode.value = role ? "overwrite" : "new";
        archive = data;
        preview = info;
        populate(info.groups);
        status("已读取 "+info.roles.length+" 个角色、"+info.groups.length+" 个分类。");
    });
    function download(data) {
        const raw = atob(data), bytes = new Uint8Array(raw.length);
        for (let i=0; i<raw.length; i++) bytes[i]=raw.charCodeAt(i);
        const url = URL.createObjectURL(new Blob([bytes],{type:"application/octet-stream"}));
        const link = document.createElement("a");
        link.href = url;
        link.download = (role?.name || account + "-全部角色").replace(/[<>:"/\\|?*]/g,"_")+"-"+Date.now()+".gm100";
        link.click();
        setTimeout(()=>URL.revokeObjectURL(url),30000);
    }
    function prepare() {
        const selection = picked(), personalCount = selection.filter(key => key in personal).length;
        const payload = {account,local:role?.id ?? 0};
        if (action === "rename") {
            const target = renamed.value.trim();
            if (!/^[a-z0-9_]{2,16}$/.test(target) || target==="local" || target===account)
                throw Error("请填写新的账号名，限 2～16 位小写字母、数字或下划线。");
            return {account,target};
        }
        if (action === "password" || action === "clone") {
            if (action === "clone") {
                const target = destination.value.trim();
                if (!/^[a-z0-9_]{2,16}$/.test(target) || target==="local" || target===account)
                    throw Error("请填写新的登录账号，限 2～16 位小写字母、数字或下划线。");
                payload.target = target;
            }
            if (password.value.length<4) throw Error("密码长度应为 4～64 位。");
            if (password.value!==repeat.value) throw Error("两次输入的密码不一致。");
            return {account,target:payload.target,password:password.value};
        }
        if (!selection.length) throw Error("请至少选择一项数据。");
        if (selection.includes("profile") && !selection.includes("skills")) throw Error("等级职业需同时选择技能加点。");
        payload.groups = selection;
        if (action === "export") return payload;
        if (!preview || !archive) throw Error("请先选择有效的备份文件。");
        const index = Number(source.value);
        const overwrite = mode.value==="overwrite" && personalCount>0;
        const full = personalCount === Object.keys(personal).length;
        if (personalCount && !overwrite && !full) throw Error("新增需要完整个人数据，部分备份请在目标角色上选择覆盖。");
        if (overwrite && (!role || !preview.roles[index])) throw Error("请选定一个目标和一个来源角色。");
        if (overwrite && selection.includes("skills") && !full && preview.roles[index].job !== jobNames[role.classId])
            throw Error("不能单独导入其他职业的技能，跨职业换角需勾选全部个人数据。");
        return {...payload,index,local:overwrite ? role.id : 0,revision:overwrite ? String(role.revision) : undefined,
            mode:overwrite ? "overwrite" : "new", data:archive};
    }
    form.onsubmit = async event => {
        event.preventDefault();
        if (working || run.disabled) return;
        let payload;
        try { payload = prepare(); } catch (error) { status(error.message,true); return; }
        if (action !== "export") {
            const requested = action, target = role, login = account;
            const scope = action === "rename" ? "把登录账号「"+account+"」改成「"+payload.target+"」" : action === "password" ? "修改账号「"+account+"」的密码" :
                action === "clone" ? "将「"+account+"」的全部角色与共享数据复制到新账号「"+payload.target+"」" :
                "目标账号「"+account+"」\n"+(payload.mode==="overwrite" ? "仅覆盖「"+role.name+"」的已选分类" :
                    payload.groups.some(key=>key in personal) ? "新增所选角色，不覆盖原角色" : "只恢复共享数据")+
                    "\n来源："+source.selectedOptions[0].textContent+"\n共享覆盖："+(payload.groups.filter(key=>key in shared).map(key=>shared[key]).join("、") || "无");
            if (!await GmUI.confirm(scope+"\n确认继续？")) return;
            if (working || run.disabled || action !== requested || role !== target || account !== login) return;
        }
        await execute("正在"+actions[action]+"…", async () => {
            const reply = await api("transfer/"+action,payload,120000);
            password.value = repeat.value = "";
            if (action==="export") {
                if (!reply.data) throw Error("未收到备份文件。");
                download(reply.data);
                status("已生成 "+reply.count+" 个角色的备份，请在浏览器下载中查看。");
                return;
            }
            status(reply.message || "已完成。");
            if (action!=="password") await window.GmTargets.reload(reply.characterId || undefined);
            GmUI.closeModal(modal);
            message(reply.message || "已完成。");
        });
    };
    button.onclick = () => open("export",selected || accountInfo.values().next().value,selected);
    window.GmTransfer = {open};
})();
