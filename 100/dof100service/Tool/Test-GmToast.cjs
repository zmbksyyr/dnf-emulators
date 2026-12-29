"use strict";
// Exercises the built Reka UI Toast and GM message API with a fake clock and mocked HTTP.
const {chromium} = require("playwright");
const assert = require("node:assert/strict");
const path = require("node:path");
const fs = require("node:fs");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, "../Server/GmWeb"));

async function check(browser, width) {
    const page = await browser.newPage({viewport:{width,height:820},serviceWorkers:"block"});
    const errors = [], writes = [];
    const role = {uid:"1",accountId:1,accountName:"测试",id:7,cid:"71",name:"测试玩家",level:100,classId:11,revision:"1",gold:0,cera:0};
    const data = {
        setup:{configured:true,launcherManaged:true}, capabilities:{items:[]},
        status:{configured:true,serverRunning:true,gmApi:"ready",databaseAvailable:true,nativeEditing:true},
        roster:{accounts:[role],characters:[role]}, "characters/7/progress":{level:100,revision:"1"},
        "resource-progress":{state:"idle"}, "item-labels":{}
    };
    page.on("pageerror",e=>errors.push(e.message));
    page.setDefaultTimeout(5000);
    await page.clock.install();
    if (width<500) await page.addInitScript(()=>localStorage.setItem("gm-arad-theme","dark"));
    await page.route("**/*", route=>{
        const request = route.request(), url = new URL(request.url());
        if (url.origin!=="http://127.0.0.1") return route.abort();
        if (request.method()!=="GET") { writes.push(url.pathname); return route.abort(); }
        if (url.pathname.startsWith("/api/")) return route.fulfill({json:data[url.pathname.slice(5)] || {}});
        const file = path.resolve(root,url.pathname.slice(1)||"index.html");
        if (!file.startsWith(root+path.sep)||!fs.existsSync(file)) return route.abort();
        if (file.endsWith("index.html")) {
            // 插入普通同步脚本，源码与散列打包入口都在 Vue 的 defer 入口之前触发。
            const html = fs.readFileSync(file,"utf8");
            const marker = '<script defer src="js/vben-admin.js';
            assert(html.includes(marker));
            return route.fulfill({contentType:"text/html; charset=utf-8",
                body:html.replace(marker,'<script>notifyMessage("模拟首屏错误", "error");</script>' + marker)});
        }
        return route.fulfill({path:file});
    });
    const toast = page.locator(".gm-feedback");
    const close = toast.getByRole("button",{name:"关闭操作提示"});
    const hidden = () => toast.waitFor({state:"hidden"});
    const shown = text => toast.locator("p").filter({hasText:text}).waitFor();
    try {
        await page.goto("http://127.0.0.1/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        await shown("模拟首屏错误");
        assert.equal(await toast.getAttribute("data-tone"),"error");
        assert.equal(await toast.getAttribute("data-state"),"open");
        await page.clock.fastForward(10000);
        assert(await toast.isVisible());
        assert(await toast.locator("button").first().isHidden());
        await close.click();
        await hidden();

        await page.evaluate(()=>message("物品 × 2 已加入清单。","success","已加入清单"));
        await shown("物品 × 2");
        assert.equal(await toast.evaluate(el=>getComputedStyle(el).pointerEvents),"none");
        assert(await toast.locator(".gm-feedback-actions").isHidden());
        await page.clock.fastForward(3900);
        await hidden();
        await page.evaluate(()=>message("回城后投递","warning","等待投递"));
        await shown("回城后投递");
        await page.clock.fastForward(4200);
        assert(await toast.isVisible());
        await page.clock.fastForward(2100);
        await hidden();

        await page.evaluate(()=>{
            message("先前成功");
            message("未能确认操作结果，请检查记录");
        });
        await shown("未能确认");
        assert.equal(await toast.locator("strong").innerText(),"结果未确认");
        assert.equal(await page.locator("#message").textContent(),"未能确认操作结果，请检查记录");
        await page.clock.fastForward(8000);
        assert(await toast.isVisible(),"旧计时器不可关闭新的常驻警告");
        await page.evaluate(()=>document.getElementById("mail-overlay").classList.remove("hidden"));
        await hidden();
        await page.evaluate(()=>document.getElementById("mail-overlay").classList.add("hidden"));
        await shown("未能确认");

        await page.evaluate(()=>{
            const dlg=GmUI.modal();
            dlg.id="test-panel";
            dlg.innerHTML='<form data-modal-close><button type="submit">提交</button></form>';
            document.body.append(dlg);
            GmUI.openModal(dlg);
            window.actions=[];
            const retry=Object.assign(()=>actions.push("retry"),{label:"重试"});
            message("操作失败","error","请检查",[()=>actions.push("mail"),retry]);
        });
        await shown("操作失败");
        assert.equal(await page.locator("#test-panel .gm-feedback").count(),1);
        assert(await toast.evaluate(el=>el.getBoundingClientRect().left>=0 && el.getBoundingClientRect().right<=innerWidth));
        await toast.getByRole("button",{name:"查看邮件"}).click();
        await toast.getByRole("button",{name:"重试"}).click();
        assert.deepEqual(await page.evaluate(()=>actions),["mail","retry"]);
        await page.keyboard.press("Escape");
        await hidden();
        assert(await page.locator("#test-panel").isVisible(),"关闭通知不能提交或关闭对话框");
        await page.evaluate(()=>{
            message("<按钮>无法保存",true);
            GmUI.closeModal(document.getElementById("test-panel"));
        });
        await shown("<按钮>无法保存");
        await close.click();
        await hidden();
        assert.deepEqual(errors,[]);
        assert.deepEqual(writes,[]);
        console.log("GM Toast PASS",width);
    } catch(error) {
        console.error(width, errors, writes, await toast.evaluateAll(nodes=>nodes.map(node=>{
            const result = [node.innerText];
            for (let el=node; el; el=el.parentElement) {
                const style = getComputedStyle(el), rect=el.getBoundingClientRect();
                result.push([el.nodeName,el.className,style.position,style.transform,style.overflow,rect.left,rect.right,rect.top,rect.bottom]);
            }
            return result;
        })));
        throw error;
    } finally { await page.close(); }
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try { await Promise.all([1440,390].map(width=>check(browser,width))); } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
