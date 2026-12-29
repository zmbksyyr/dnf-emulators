"use strict";
// Use only local mock requests. Exercise the real renderers and CSS, including simulated slots and both themes.
const assert = require("node:assert/strict"), fs = require("node:fs"), path = require("node:path");
const {chromium} = require("playwright");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, "../Server/GmWeb"));
const colors = ["ffffff", "68d5ed", "b36bff", "ff00ff", "ffb400", "ff6666", "ff7800", "ffd61d"]
    .map(hex => "rgb(" + hex.match(/../g).map(s => parseInt(s,16)).join(", ") + ")");
const items = colors.map((_, rarity) => ({id:500+rarity, name:"测试物品"+rarity, rarity, type:"material", level:1}));
const resources = Object.fromEntries(items.map(item => [item.id, {kind:"stackable", detail:{item}}]));
async function check(browser) {
    const page = await browser.newPage({serviceWorkers:"block", viewport:{width:1600,height:1000}});
    page.setDefaultTimeout(5000);
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    const account = {accountId:1, uid:"1", accountName:"player"};
    const role = {...account, id:7, classId:0, cid:"7", name:"角色", level:100, gold:0, cera:0, revision:"1"};
    const data = {
        roster:{accounts:[account],characters:[role]}, setup:{configured:true, launcherManaged:true},
        capabilities:{items:["mail.delete","give.search","give.browse"].map(key => ({key, implemented:true}))},
        status:{configured:true, gmApi:"ready", nativeEditing:true, serverRunning:true, databaseAvailable:true,
            onlineAdminReady:true, onlineMailReady:true},
        "item-labels":{}, "resource-progress":{state:"complete"}, "characters/7/progress":{},
        "characters/7/inventory":[{listType:0,slot:9,itemId:506,quality:0,count:2},
            {listType:2,slot:1,itemId:504,quality:0,count:1}],
        "characters/7/mail":[{id:"1",revision:"1",itemId:503,itemName:"已知名称",count:2,known:true,createdAt:1700000000}],
        stackables:{total:8,items}, equipment:{total:0,items:[]}, resources,
        "item-query":{item:items[5], matches:[{id:507,name:"搜索命中"}]}
    };
    await page.route("**/*",route => {
        const request = route.request(), url = new URL(request.url());
        if (url.origin !== "http://127.0.0.1" || request.method() !== "GET") return route.abort();
        if (url.pathname.startsWith("/api/")) {
            const key = url.pathname.slice(5);
            if (key.endsWith("/icon")) return route.fulfill({contentType:"image/svg+xml",
                body:'<svg xmlns="http://www.w3.org/2000/svg" width="12" height="12"></svg>'});
            return route.fulfill({json:data[key] || resources[key.split("resources/")[1]] || {}});
        }
        const file = path.resolve(root, url.pathname.slice(1) || "index.html");
        return file.startsWith(root+path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
    });
    const nav = page.locator(".vb-navigation");
    async function go(title) {
        await nav.getByRole("searchbox", {name:"查找功能"}).fill(title);
        await nav.getByRole("menuitem", {name:title, exact:true}).click();
    }
    async function pair(container, label, grade, icon=".gm-item-icon") {
        const frame = page.locator(container+" "+icon+".rarity-"+grade).first();
        await frame.waitFor({state:"attached"});
        const name = page.locator(container+" "+label).first();
        assert.equal(await name.evaluate(el => getComputedStyle(el).color), colors[grade], container+" name");
        assert.equal(await frame.evaluate(el => getComputedStyle(el).outlineColor), colors[grade], container+" frame");
        assert.equal(await frame.evaluate(el => getComputedStyle(el).outlineStyle), "solid", container+" outline");
    }
    await page.goto("http://127.0.0.1/#overview");
    await page.locator(".wb-inventory-open").click();
    await pair('[data-inventory-key="0:9"]', ".inventory-name", 6);
    await pair('[data-inventory-key="2:1"]', ".inventory-name", 4);
    for (const [key, grade] of [["0:9",6], ["2:1",4]]) {
        const icon = page.locator('[data-inventory-key="'+key+'"] .gm-item-icon');
        assert.equal(await icon.evaluate(el => getComputedStyle(el,"::after").borderTopColor), colors[grade]);
        assert.equal(await icon.evaluate(el => getComputedStyle(el,"::after").borderTopWidth), "1px");
    }
    await page.click("[data-inventory-view=list]");
    await pair('[data-inventory-key="0:9"]', ".inventory-name", 6);
    await go("邮件管理");
    await pair("#mail-records .mail-attachment", "strong", 3);
    await go("道具查询");
    await page.fill("#iq-query","搜索");
    await page.click("#iq-search");
    await pair("#iq-summary", "strong", 5);
    await pair(".iq-match", "span.rarity-7:not(.gm-item-icon)", 7);
    await go("物品发送");
    const row = i => '#stack-results [data-item-id="'+(500+i)+'"][data-item-row]';
    for (const theme of ["light","dark"]) {
        await page.evaluate(theme => document.documentElement.dataset.theme=theme,theme);
        for (let i=0; i<8; ++i) await pair(row(i), ".item-card-name", i);
    }
    await page.locator(row(7)+" .gm-item-icon").hover();
    await pair("#gm-item-tooltip .tooltip-heading", "strong", 7, "img");
    assert.deepEqual(errors,[]);
    console.log("GM item rarity: all eight colors, bag, vault, list, mail, query, send, tooltip PASS.");
}
(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
