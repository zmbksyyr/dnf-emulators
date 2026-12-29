"use strict";
// Serve only local assets and synthetic GET responses. No live host or player data.
const fs = require("node:fs"), path = require("node:path"), assert = require("node:assert/strict");
const {chromium} = require("playwright");

async function test(browser) {
    const root = path.resolve(__dirname, "../Server/GmWeb");
    const page = await browser.newPage({serviceWorkers:"block", viewport:{width:1120, height:780}});
    const errors = [], writes = [];
    page.setDefaultTimeout(4000);
    page.on("pageerror", error => errors.push(error.message));
    await page.addInitScript(() => {
        window.navClicks = [];
        document.addEventListener("click", e => {
            const link = e.target.closest(".tool-navigation [data-tab]");
            if (link) window.navClicks.push(link.dataset.tab);
        }, true);
    });
    const replies = {
        setup:{configured:true, launcherManaged:true},
        status:{configured:true, nativeEditing:true, serverRunning:true, databaseAvailable:true,
            onlineAdminReady:true, onlineMailReady:true},
        roster:{accounts:[{accountId:1}], characters:[{accountId:1,id:7,name:"模拟角色",level:90,classId:1,revision:"1"}]},
        capabilities:{items:[]}, "resource-progress":{state:"complete"},
        "characters/7/mail":[], "characters/7/inventory":[],
        "characters/7/premiums":{accountId:1,characterId:7,revision:"1",now:1800000000,editable:true,
            types:[{type:56,name:null,implemented:true,active:false,until:0,effects:{}}]},
        "characters/7/cargo":{revision:"1", characterRevision:"1", items:[], editable:true,
            created:true, firstCapacity:24, accountCapacity:8, accountGold:0, characterGold:0},
        stackables:{items:[],total:0}, equipment:{items:[],total:0}
    };
    await page.route("**/*", route => {
        const req = route.request(), url = new URL(req.url());
        if (req.method() !== "GET") { writes.push(url.pathname); return route.abort(); }
        if (url.origin !== "http://gm.test") return route.abort();
        if (url.pathname.startsWith("/api/")) return route.fulfill({json:replies[url.pathname.slice(5)] || {}});
        const file = path.resolve(root, url.pathname.slice(1) || "index.html");
        return file.startsWith(root + path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
    });
    const load = async hash => {
        await page.goto("http://gm.test/?test=" + hash + (hash ? "#" + hash : ""));
        await page.locator("#gm-work-tabs").waitFor({state:"attached"});
    };
    const titles = {overview:"角色总览", stackables:"物品发送", cargo:"仓库", mail:"邮件管理", premiums:"会员契约"};
    const search = page.getByRole("searchbox", {name:"查找功能", exact:true});
    const nav = page.locator(".vb-navigation");
    const go = async id => {
        await search.fill(titles[id]);
        await nav.getByRole("menuitem", {name:titles[id], exact:true}).click();
        await page.locator('[data-panel="' + id + '"]').waitFor();
    };
    const strip = page.locator("#gm-work-tabs");
    const items = strip.locator("[data-tab-item]");
    const tab = id => items.filter({hasText:titles[id]});
    const manage = strip.getByRole("button", {name:"页签管理"});
    const option = name => page.getByRole("menuitem", {name, exact:true});
    const check = async (names, active) => {
        // Wait for Vben's exiting tabs to leave the DOM before counting them.
        await page.waitForFunction(count => document.querySelectorAll("#gm-work-tabs [data-tab-item]").length === count, names.length);
        assert.deepEqual((await items.allTextContents()).map(s => s.trim()), names.map(id => titles[id]));
        assert.equal((await strip.locator("[data-tab-item].is-active").textContent()).trim(), titles[active]);
        await strip.waitFor({state:names.length === 1 ? "hidden" : "visible"});
        assert.equal(await page.locator(".tool-navigation [data-tab].active").getAttribute("data-tab"), active);
        assert.equal(await page.locator("#tool-page").inputValue(), active);
    };
    await load("");
    await check(["overview"], "overview");
    for (const id of ["inventory", "give", "compose"]) {
        assert.equal(await page.locator(`[data-tab="${id}"], [data-panel="${id}"]`).count(), 0);
    }
    await go("cargo");
    await go("mail");
    await page.locator("#mail-compose").click();
    const opened = ["overview","cargo","mail","stackables"];
    await check(opened, "stackables");
    await go("overview");
    await page.locator(".vb-more button").click();
    await option("物品发送").and(page.locator(":not(.vb-navigation *)")).click();
    await check(opened, "stackables");
    await go("cargo");
    await check(opened, "cargo");
    await tab("mail").click();
    assert.deepEqual(await page.evaluate(() => JSON.parse(localStorage.getItem("gm-work-tabs.v1"))),
        {tabs:opened,active:"mail"});
    await load("");
    await check(opened, "mail");
    assert.deepEqual(await page.evaluate(() => window.navClicks), ["mail"]);
    await load("stackables");
    await check(opened, "stackables");
    assert.deepEqual(await page.evaluate(() => window.navClicks), ["stackables"]);
    await tab("mail").click({button:"right"});
    await option("关闭左侧").click();
    await check(["overview","mail","stackables"], "stackables");
    await tab("mail").click({button:"right"});
    await option("关闭右侧").click();
    await check(["overview","mail"], "mail");
    await go("cargo");
    await manage.click();
    await option("关闭其他").click();
    await check(["overview","cargo"], "cargo");
    await tab("cargo").click({button:"middle"});
    await check(["overview"], "overview");
    for (const id of ["premiums", "mail", "cargo", "stackables"]) await go(id);
    await page.setViewportSize({width:430, height:750});
    await page.waitForFunction(() => {
        const scroller = document.querySelector('#gm-work-tabs [data-slot=scroll-area-viewport]');
        return scroller && scroller.scrollWidth > scroller.clientWidth && scroller.clientWidth > 0;
    });
    await strip.locator(".lucide-chevrons-left").waitFor();
    assert(await manage.isVisible());
    assert((await manage.boundingBox()).x < 430);
    await manage.click();
    await option("关闭当前").click();
    await check(["overview","premiums","mail","cargo"], "cargo");
    // 只剩首页时整条页签栏折叠，在关闭全部前检查首页的保护状态。
    await tab("overview").click();
    await manage.click();
    assert(await option("关闭当前").isDisabled());
    await page.keyboard.press("Escape");
    assert.equal(await manage.getAttribute("aria-expanded"), "false");
    await manage.click();
    await option("关闭全部").click();
    await check(["overview"], "overview");
    await page.evaluate(() => {
        localStorage.setItem("gm-work-tabs.v1",JSON.stringify({tabs:["inventory","give","compose","mail"],active:"give"}));
        localStorage.setItem("gm-workbench-favorites",JSON.stringify(["inventory","give","compose","mail"]));
    });
    await load("");
    await check(["overview","stackables","mail"],"stackables");
    await page.getByRole("button", {name:"打开功能导航"}).click();
    const pinned = nav.locator('[role=menu] > [role=menuitem]');
    await pinned.first().waitFor();
    assert.deepEqual((await pinned.allTextContents()).map(s => s.trim()), ["角色总览","物品发送"]);
    for (const key of ["inventory","give","compose"]) {
        await load(key);
        const route=key==="inventory" ? "overview" : "stackables";
        assert.equal(new URL(page.url()).hash, "#"+route);
        await check(["overview","stackables","mail"], route);
    }
    await page.setViewportSize({width:1120,height:780});
    await search.fill("黑钻");
    await search.press("Enter");
    const withPremiums=["overview","stackables","mail","premiums"];
    await check(withPremiums,"premiums");
    assert.equal(new URL(page.url()).hash,"#premiums");
    await go("overview");
    await page.locator("#premium-open").click();
    await check(withPremiums,"premiums");
    await load("premiums");
    await check(withPremiums,"premiums");
    assert.deepEqual(await page.evaluate(() => window.navClicks), ["premiums"]);
    await load("");
    await check(withPremiums,"premiums");
    assert.deepEqual(await page.evaluate(() => window.navClicks), ["premiums"]);
    assert.deepEqual(errors, []);
    assert.deepEqual(writes, []);
    console.log("GM tabs: unique pages, persistent restore, hash priority, close groups, middle click and overflow PASS.");
}
(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await test(browser); } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode = 1; });
