"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
// 本服任务页：仅加载本地 HTML 和生产脚本，角色、读写及丢包全部模拟。
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {chromium} = require("playwright");

async function run() {
    const root = path.resolve(__dirname, "../Server/GmWeb");
    const html = fs.readFileSync(path.join(root, "index.html"), "utf8")
        .replace(/<script\b[\s\S]*?<\/script>|<link\b[^>]*>/gi, "");
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try {
        const page = await browser.newPage({serviceWorkers:"block"});
        const errors = [], dialogs = [], requests = [];
        page.setDefaultTimeout(3500);
        page.on("pageerror", error=>errors.push(error.message));
        const origin = "http://127.0.0.1:5701/";
        await page.route("**/*", route=>{
            const request = route.request();
            if (request.isNavigationRequest() && request.url()===origin)
                return route.fulfill({contentType:"text/html; charset=utf-8",body:html});
            if (["fetch","xhr"].includes(request.resourceType())) requests.push(request.url());
            return route.abort();
        });
        await page.goto(origin+"#quests");
        await page.evaluate(()=>{
            window.selected = {id:42,online:false};
            window.GmLastStatus = {nativeEditing:true};
            window.GmCapabilities = {loaded:true,implemented:key=>["quest.accept","quest.ready"].includes(key)};
            window.refresh = async ()=>{};
            window.writes = [];
            window.lostReply = false;
            const applied = new Set();
            const data = {canEdit:true,online:false,revision:"8",total:6,
                quests:["available","active","active","ready","completed","available"].map((status,index)=>({
                    questId:101+index,name:"任务"+(101+index),grade:"normal",level:1,status,prerequisites:[],
                    trigger:status==="ready"?0:1
                }))};
            window.api = async (url,body)=>{
                if (url!=="characters/42/quests") throw Error("异常路径："+url);
                if (!body) return structuredClone(data);
                writes.push(structuredClone(body));
                if (applied.has(body.requestId)) return {message:"已重放",replay:true};
                if (body.revision!==data.revision) throw Error("角色版本不符");
                for (const id of body.questIds) {
                    const q = data.quests.find(row=>row.questId===id);
                    if (body.action==="accept"&&q.status==="available") q.status="active";
                    else if (body.action==="ready"&&q.status==="active") {
                        q.status="ready";q.gmReady=true;q.trigger=0;
                    } else if (body.action==="complete") {q.status="completed";q.gmReady=false;}
                    else throw Error("错误的操作或目标");
                }
                applied.add(body.requestId);
                data.revision=String(Number(data.revision)+1);
                if (window.lostReply) {window.lostReply=false;throw Error("测试：提交后响应丢失");}
                return {message:"已保存"};
            };
            for(let node=document.querySelector('[data-panel="quests"]');node;node=node.parentElement)
                node.hidden=false;
        });
        await page.evaluate(()=>document.documentElement.dataset.gmWidgetsOnly="");
        await page.addStyleTag({path:path.join(root,"css","vben-admin.css")});
        for (const name of ["gm-components.js","vben-admin.js","copy-workspace.js","quests.js"])
            await page.addScriptTag({path:path.join(root,"js",name)});
        await page.locator('[data-tab="quests"]').dispatchEvent("click");
        const panel = page.locator('[data-panel="quests"]');
        const row = id=>panel.locator("#qm-rows .vxe-body--row").filter({hasText:"任务"+id});
        const button = (id,name)=>row(id).getByRole("button",{name,exact:true});
        const batch = panel.locator('[data-batch="ready"]');
        const writes = ()=>page.evaluate(()=>window.writes);
        await row(101).waitFor();
        assert.equal(await page.locator("#gm-copy-open,.gm-copy-mark").count(),0);
        assert.equal(await panel.getByRole("button",{name:/副本/}).count(),0);
        assert.match(await panel.locator("#qm-hint").innerText(),/离线/);
        await button(101,"接受").click();
        dialogs.push(await answerConfirm(page));
        await button(101,"标记可交").click();
        dialogs.push(await answerConfirm(page));
        assert.match(await row(101).innerText(),/已标记可交/);
        assert.match(dialogs[1],/游戏内交任务领奖/);
        await row(104).getByRole("checkbox").click();
        assert.equal(await batch.isDisabled(),true);
        await panel.locator("#qm-select-page").click();
        await page.evaluate(()=>{window.lostReply=true;});
        await batch.click();
        dialogs.push(await answerConfirm(page));
        await panel.locator("#qm-retry").click();
        assert.equal(await panel.locator("#qm-message").innerText(),"已重放");
        assert.equal(await panel.locator("#qm-retry").isHidden(),true);
        for (const id of [102,103]) assert.match(await row(id).innerText(),/已标记可交/);
        assert.match(await row(104).innerText(),/目标已达成/);
        assert.match(await row(105).innerText(),/已完成/);
        assert.match(await row(106).innerText(),/未接取/);
        await button(101,"完成（无奖励）").click();
        dialogs.push(await answerConfirm(page));
        assert.match(dialogs.at(-1),/无奖励完成/);
        assert.match(await row(101).innerText(),/已完成/);
        const posted=await writes();
        assert.deepEqual(posted.map(r=>[r.action,r.questIds]),[
            ["accept",[101]],["ready",[101]],["ready",[102,103]],["ready",[102,103]],["complete",[101]]
        ]);
        assert.ok(posted[2].requestId);
        assert.deepEqual(posted[2],posted[3]);
        assert.equal(new Set(posted.map(r=>r.requestId)).size,4);
        assert.deepEqual(requests,[]);
        assert.deepEqual(errors,[]);
        console.log("PASS GM live quests: no copy controls, offline accept, single/active-only batch ready, idempotent retry, no-reward complete (mock API)");
    } finally {await browser.close();}
}
run().catch(error=>{console.error(error);process.exitCode=1;});
