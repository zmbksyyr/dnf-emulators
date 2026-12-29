"use strict";
// 用模拟的副本响应检查掉落、图标、删信和背包。拦截所有网络请求。
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {chromium} = require("playwright");

async function run() {
    const root = path.resolve(__dirname, "../Server/GmWeb");
    const html = fs.readFileSync(path.join(root,"index.html"),"utf8")
        .replace(/<script\b[\s\S]*?<\/script>|<link\b[^>]*>/gi,"");
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try {
        const page = await browser.newPage(), errors=[], requests=[];
        page.on("pageerror",error=>errors.push(error.message));
        page.setDefaultTimeout(5000);
        await page.route("**/*", route=>{
            const url = new URL(route.request().url());
            if(url.pathname==="/")return route.fulfill({contentType:"text/html; charset=utf-8",body:html});
            requests.push(url.pathname+url.search);
            if(url.pathname==="/api/resources/27")
                return route.fulfill({json:{kind:"stackables",detail:{item:{name:"测试石"}}}});
            return route.abort();
        });
        await page.goto("http://gm-copy.test/");
        await page.evaluate(()=>{
            document.documentElement.setAttribute("data-gm-widgets-only","");
            window.GmCopy={active:true};
            window.GmCapabilities={implemented:()=>true};
            window.GmCatalogLayout={capacity:()=>8,onResize:()=>{}};
            window.busy=false;
            window.onlineAdminReady=true;
            window.selected={id:7,name:"示例",online:false};
            window.reads=[];
            window.writes=[];
            window.manage=async (action,payload)=>writes.push({action,payload});
            window.api=async route=>{
                reads.push(route);
                if(route==="dungeon-difficulty/catalog")return {dungeons:[
                    {id:42,name:"示例地下城",minimumLevel:80,enterable:true,supported:[1,2]}]};
                if(route.startsWith("drop-preview?"))return {equipmentScale:100,worldScale:100,independentScale:1000,
                    rows:[{monster:610,name:"测试怪物",level:80,kind:"普通",maps:[1001,1002],
                        equipmentOriginal:5,equipmentEffective:10,worldOriginal:2,worldEffective:2,
                        mob:[{name:"测试石",item:27,weight:8}],
                        independent:[{item:0,pool:12,probability:1600,attempts:2,type:1}]}]};
                if(route==="characters/7/mail")return [
                    {id:31,itemId:27,count:2,createdAt:10},{id:20,claimed:true,createdAt:9},
                    {id:18,cancelled:true,createdAt:8}];
                if(route==="characters/7/inventory")return [
                    {listType:0,slot:90,itemId:27,count:3,instance:8,revision:14}];
                throw Error("意外请求 "+route);
            };
            for(const name of ["drop-rates","mail","overview"]){
                for(let node=document.querySelector("[data-panel="+name+"]");node;node=node.parentElement)node.hidden=false;
            }
        });
        for(const file of ["gm-target","gm-components","paged-list","drop-preview","item-icons","mail-manager","inventory"])
            await page.addScriptTag({path:path.join(root,"js",file+".js")});
        await page.addStyleTag({path:path.join(root,"gm-base.css")});
        await page.addStyleTag({path:path.join(root,"css","vben-admin.css")});
        await page.addScriptTag({path:path.join(root,"js","vben-admin.js")});
        await page.evaluate(()=>{
            const view=document.querySelector("#gm-drop-preview");
            view.hidden=false;
            view.dispatchEvent(new Event("gm-drop-view-open"));
        });
        await page.locator("#gm-drop-preview .gm-row").first().click();
        await page.waitForSelector(".gm-drop-item");
        assert.match(await page.textContent(".gm-drop-summary"),/5% → 10%.*2%/);
        assert.match(await page.textContent("#gm-drop-preview"),/权重 8.*余量 60% ×2/);
        await page.locator(".gm-difficulties button").last().click();
        await page.waitForSelector(".gm-drop-item");
        await page.evaluate(async()=>{await loadMail();await loadInventory()});
        assert.equal(await page.textContent("#mail-pending-count"),"1");
        await page.click("#mail-select-all");
        await page.click("#mail-delete-selected");
        await page.click("#mail-delete-confirm");
        await page.waitForFunction(()=>writes.length===1);
        await page.click('[data-inventory-key="0:90"]');
        assert(await page.isHidden("#inventory-batch"));
        await page.click("#inventory-detail [data-inventory-delete]");
        await page.click("#inventory-delete-dialog [value=confirm]");
        await page.waitForFunction(()=>writes.length===2);
        assert.deepEqual(await page.evaluate(()=>writes),[
            {action:"delete-mail",payload:{mailIds:[20,31],discardMailAttachments:true}},
            {action:"delete-item",payload:{listType:0,slot:90,expectedItemId:27,expectedRevision:14}}]);
        assert.deepEqual(await page.evaluate(()=>reads),["dungeon-difficulty/catalog",
            "drop-preview?dungeonId=42&difficulty=1","drop-preview?dungeonId=42&difficulty=2",
            "characters/7/mail","characters/7/inventory"]);
        assert.equal(await page.evaluate(async()=>(await getItemDetail(27)).name),"测试石");
        assert.deepEqual(requests.filter(name=>name.startsWith("/api/resources")),["/api/resources/27"]);
        assert.deepEqual(errors,[]);
        console.log("GM 副本掉落、图标、邮件、背包测试通过。");
    } finally {
        await browser.close();
    }
}
run().catch(error=>{console.error(error);process.exitCode=1});
