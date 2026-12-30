"use strict";
// 仅载入本机工作台和模拟结果。任何非 GET 请求都拦截并判为失败。
const {chromium} = require("playwright");
const assert = require("node:assert/strict"), fs = require("node:fs"), path = require("node:path");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname,"../Server/GmWeb"));

async function check(browser,width) {
    const page = await browser.newPage({viewport:{width,height:820},serviceWorkers:"block"});
    page.setDefaultTimeout(6000);
    const errors = [], writes = [];
    const role = {uid:"1",id:7,accountId:1,accountName:"测试",cid:"007",name:"测试角色",
        classId:1,level:100,revision:"1",gold:0,cera:0};
    const keys = ["give.package","character.creatures","character.talismans"];
    const data = {
        setup:{configured:true,launcherManaged:true}, capabilities:{items:keys.map(key=>({key,implemented:true}))},
        status:{configured:true,databaseAvailable:true,serverRunning:true,gmApi:"ready",nativeEditing:true},
        roster:{characters:[role],accounts:[role]},"characters/7/progress":{level:100,revision:"1"},
        "resource-progress":{state:"idle"},"item-labels":{},
        "items/123/package":{itemId:123,type:"booster random",openable:false,groups:[
            {source:"random",index:0,draws:1,members:[{itemId:27,name:"碎片",rarity:1,count:5,weight:123,chance:0.25,refusal:"测试拒收"}]}]},
        "characters/7/creatures":{creatures:[{handle:10,template:101,name:"雪球",customName:"泡泡",level:42,
            satiety:60,experience:12000,equipped:true}]},
        "characters/7/talismans":{talismans:1,talismanCapacity:10,runes:0,runeCapacity:10,editable:true,rows:[
            {place:"护石",list:3,slot:2,itemId:91,locked:true,name:"护石测试",sockets:"0000010203000000",identity:"11223344abcdef"}]}
    };
    page.on("pageerror",error=>errors.push(error.stack));
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url());
        if (req.method()!=="GET") { writes.push(req.url()); return route.abort(); }
        if (url.origin!=="http://127.0.0.1") return route.abort();
        if (url.pathname.startsWith("/api/")) return route.fulfill({json:data[url.pathname.slice(5)]||{}});
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
    });
    const loc = selector => page.locator(selector);
    const esc = () => page.keyboard.press("Escape");
    if (width<500) await page.addInitScript(()=>localStorage.setItem("gm-arad-theme","dark"));
    try {
        await page.goto("http://127.0.0.1/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        assert.equal(await loc("dialog").count(),0);
        await page.evaluate(()=>{
            const first=GmUI.modal("first"), second=GmUI.modal("second");
            first.innerHTML='<h3>外层</h3><button id="inner">继续</button><input id="first-field">';
            second.innerHTML='<form data-modal-close><h3>内层</h3><button id="submit" value="accept" autofocus>完成</button></form>';
            const entry=GmUI.button("测试",()=>{
                GmUI.openModal(first);
                first.querySelector("input").focus();
            });
            entry.id="entry";
            entry.style.cssText="position:fixed;left:10px;top:10px;z-index:1000";
            document.body.append(first,second,entry);
            first.querySelector("button").onclick=()=>GmUI.openModal(second);
            first.querySelector("button").oncontextmenu=event=>{
                event.preventDefault();
                const menu = GmUI.el("div","modal-test-menu");
                menu.append(GmUI.button("第一项"),GmUI.button("第二项"));
                GmUI.openMenu(event,menu);
            };
            second.oncancel=e=>{if (window.locked)e.preventDefault()};
            window.locked=true;
            window.openSheet=GmUI.drawer("设置",{beforeClose:async()=>!window.locked});
        });
        const first=loc(".first"),second=loc(".second");
        await loc("#entry").click();
        await loc(".gm-modal-frame .first").waitFor();
        await page.waitForFunction(()=>document.activeElement.id==="first-field");
        await loc("#first-field").fill("保留原值");
        await loc("#inner").click({button:"right"});
        await loc(".gm-menu-surface .modal-test-menu").waitFor();
        await page.keyboard.press("ArrowDown");
        await page.waitForFunction(()=>document.activeElement.textContent==="第二项");
        await esc();
        await loc(".gm-menu-surface").waitFor({state:"detached"});
        assert(await first.isVisible(),"Esc 应只关闭右键菜单");
        await page.waitForFunction(()=>document.activeElement.id==="inner");
        await loc("#inner").click();
        await second.waitFor();
        assert.equal(await loc(".gm-modal-frame[role=dialog]").count(),2);
        await page.getByRole("dialog",{name:"内层",exact:true}).waitFor();
        await page.keyboard.press("Tab");
        assert(await second.evaluate(el=>el.contains(document.activeElement)));
        await esc();
        assert(await second.isVisible(),"写入期间的取消事件应可阻止关闭");
        await page.evaluate(()=>window.locked=false);
        await esc();
        await second.waitFor({state:"hidden"});
        assert.equal(await second.evaluate(el=>el.returnValue),"");
        await page.waitForFunction(()=>document.activeElement.id==="inner");
        await loc("#inner").click();
        await loc("#submit").click();
        assert.equal(await second.evaluate(el=>el.returnValue),"accept");
        assert.equal(await loc("#first-field").inputValue(),"保留原值");
        await esc();
        await first.waitFor({state:"hidden"});
        await page.waitForFunction(()=>document.activeElement.id==="entry");
        await loc("#entry").click();
        assert.equal(await loc("#first-field").inputValue(),"保留原值");
        await esc();
        await first.waitFor({state:"hidden"});
        await page.evaluate(()=>{window.locked=true;openSheet.open()});
        const sheet=loc(".gm-modal-sheet .gm-ui-drawer");
        await sheet.waitFor();
        const rect=await sheet.boundingBox();
        assert(Math.abs(rect.x+rect.width-width)<2 && rect.x>=0,JSON.stringify(rect));
        await esc();
        assert(await sheet.isVisible());
        await page.evaluate(()=>window.locked=false);
        await sheet.getByRole("button",{name:"关闭"}).click();
        await sheet.waitFor({state:"hidden"});
        await page.evaluate(()=>document.querySelector("#gm-art-open").click());
        await loc("#gm-art-dialog header button").click();
        await loc("#gm-art-dialog").waitFor({state:"hidden"});
        if (width<500) {
            await page.keyboard.press("Alt+k");
            await loc("#gm-role-picker .gm-target-search").waitFor();
            await page.waitForFunction(()=>document.activeElement.id==="search");
            await page.mouse.click(2,2);
            await loc("#gm-role-picker").waitFor({state:"hidden"});
        }
        await page.evaluate(()=>GmFavorites.open());
        await loc(".gm-modal-frame #gm-favorites").waitFor();
        assert.notEqual(await page.evaluate(()=>getComputedStyle(document.body).pointerEvents),"none");
        await esc();
        await loc("#gm-favorites").waitFor({state:"hidden"});
        await page.evaluate(()=>GmPackages.open({id:123,name:"随机箱"}));
        await loc("#package-groups .vxe-table").getByText("25%",{exact:true}).first().waitFor();
        assert.match(await loc("#package-groups").innerText(),/碎片/);
        assert.equal(await loc(".package-refused").first().getAttribute("title"),"测试拒收");
        await esc();
        await loc("#package-groups").waitFor({state:"hidden"});
        await page.getByRole("button",{name:"宠物状态",includeHidden:true,exact:true}).evaluate(el=>el.click());
        await loc("#pet-rows .vxe-table").getByText("穿戴中").first().waitFor();
        assert.match(await loc("#pet-rows").innerText(),/12,000/);
        await esc();
        await loc("#pet-rows").waitFor({state:"hidden"});
        await loc(".talisman-open").evaluate(el=>el.click());
        await loc("#talisman-rows .vxe-table").getByText("1 · 2 · 3").first().waitFor();
        assert.equal(await loc('#talisman-rows td[title="11223344abcdef"]').first().innerText(),"11223344");
        await esc();
        await loc(".gm-modal-frame").waitFor({state:"detached"});
        assert.deepEqual(errors,[]);
        assert.deepEqual(writes,[]);
        console.log("GM Dialog, Sheet, detail grids PASS",width);
    } catch(error) {
        console.error(width,errors,writes,await page.evaluate(()=>[document.activeElement?.outerHTML?.slice(0,200),
            [...document.querySelectorAll(".gm-modal-frame")].map(el=>el.innerText.slice(0,300))]));
        throw error;
    } finally { await page.close(); }
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try { for(const width of [1440,390])await check(browser,width); }
    finally {await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
