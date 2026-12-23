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
        "characters/7/mail":[], "characters/7/inventory":[]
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
        await page.locator("#gm-work-tabs").waitFor();
    };
    const go = id => page.evaluate(id => document.querySelector('.tool-navigation [data-tab="' + id + '"]').click(), id);
    const tab = id => page.locator('[data-work-tab="' + id + '"]');
    const manage = page.locator("#gm-work-tabs-manage");
    const option = name => page.getByRole("menuitem", {name, exact:true});
    const check = async (names, active) => {
        assert.deepEqual(await page.locator("[data-work-tab]").evaluateAll(items => items.map(b => b.dataset.workTab)), names);
        assert.equal(await page.locator("#gm-work-tabs [aria-current=page]").getAttribute("data-work-tab"), active);
        assert.equal(await page.locator(".tool-navigation [data-tab].active").getAttribute("data-tab"), active);
        assert.equal(await page.locator("#tool-page").inputValue(), active);
    };
    await load("");
    await check(["overview"], "overview");
    await go("inventory");
    await go("mail");
    await page.locator("#mail-compose").click();
    await page.locator("#send-mail").click();
    await check(["overview","inventory","mail","compose"], "compose");
    await go("inventory");
    const opened = ["overview","inventory","mail","compose"];
    await check(opened, "inventory");
    await tab("mail").click();
    assert.deepEqual(await page.evaluate(() => JSON.parse(localStorage.getItem("gm-work-tabs.v1"))),
        {tabs:opened,active:"mail"});
    await load("");
    await check(opened, "mail");
    assert.deepEqual(await page.evaluate(() => window.navClicks), ["mail"]);
    await load("compose");
    await check(opened, "compose");
    assert.deepEqual(await page.evaluate(() => window.navClicks), ["compose"]);
    await tab("mail").click({button:"right"});
    await option("关闭左侧").click();
    await check(["overview","mail","compose"], "compose");
    await tab("mail").click({button:"right"});
    await option("关闭右侧").click();
    await check(["overview","mail"], "mail");
    await go("inventory");
    await manage.click();
    await option("关闭其他").click();
    await check(["overview","inventory"], "inventory");
    await tab("inventory").click({button:"middle"});
    await check(["overview"], "overview");
    for (const id of ["mail", "inventory", "compose"]) await go(id);
    await page.setViewportSize({width:430, height:750});
    await page.locator("#gm-work-tabs .work-prev").waitFor();
    assert(await manage.isVisible());
    assert((await manage.boundingBox()).x < 430);
    await manage.click();
    await option("关闭当前").click();
    await check(["overview","mail","inventory"], "inventory");
    await manage.click();
    await option("关闭全部").click();
    await check(["overview"], "overview");
    await manage.click();
    assert(await option("关闭当前").isDisabled());
    await page.keyboard.press("Escape");
    assert.equal(await manage.getAttribute("aria-expanded"), "false");
    assert.deepEqual(errors, []);
    assert.deepEqual(writes, []);
    console.log("GM tabs: unique pages, persistent restore, hash priority, close groups, middle click and overflow PASS.");
}
(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await test(browser); } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode = 1; });
