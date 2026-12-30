"use strict";
// Use only local mock requests. Exercise the real renderers and CSS, including simulated slots and both themes.
const assert = require("node:assert/strict"), fs = require("node:fs"), path = require("node:path");
const {chromium} = require("playwright");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, "../Server/GmWeb"));
const colors = ["ffffff", "68d5ed", "b36bff", "ff00ff", "ffb400", "ff6666", "ff7800", "ffd61d"]
    .map(hex => "rgb(" + hex.match(/../g).map(s => parseInt(s,16)).join(", ") + ")");
const lightText = ["262f40","067086","7041bc","aa238a","94600a","c03948","b84c10","906200"]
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
    const reads = [];
    let release;
    const response = new Promise(resolve => { release = resolve; });
    await page.route("**/*",async route => {
        const request = route.request(), url = new URL(request.url());
        if (url.origin !== "http://127.0.0.1" || request.method() !== "GET") return route.abort();
        if (url.pathname.startsWith("/api/")) {
            const key = url.pathname.slice(5);
            if (url.searchParams.get("details") === "full") {
                const id = Number(key.split("/")[1]);
                reads.push(id);
                // 让模板详情保持在途，单独检查首屏时延及重复进入。
                if (id === 507) await response;
                const item = resources[id]?.detail.item || {id,name:"测试物品"+id};
                if (id === 504) return route.fulfill({json:{kind:"equipment", detail:{
                    item, equipment_type:"title name", minimum_level:1, jobLabel:"全职业",
                    description:"最终伤害 +15%%\n\n持续30秒。",
                    fields:{"physical attack":["60"],"magical attack":["60"],"attack speed":["30"],
                        "hp max":["300"],"hp regen speed":["40"],"stuck":["-2"],"stuck resistance":["20"],
                        "physical critical hit":["12"],"weight":["1"],"flavor text":["<礼包>"]}
                }}});
                return route.fulfill({json:{kind:"stackable", detail:{item,
                    description:"用于强化装备，成功率 <tst::up_color>+10%%", fields:{price:["500"]}}}});
            }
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
        const light = await name.evaluate(el => !el.closest("#gm-item-tooltip") && document.documentElement.dataset.theme==="light");
        assert.equal(await name.evaluate(el => getComputedStyle(el).color), (light ? lightText : colors)[grade], container+" name");
        assert.equal(await name.evaluate(el => getComputedStyle(el).boxShadow), "none", container+" 黑底描边");
        assert.equal(await frame.evaluate(el => getComputedStyle(el).outlineColor), colors[grade], container+" frame");
        assert.equal(await frame.evaluate(el => getComputedStyle(el).outlineStyle), "solid", container+" outline");
    }
    const tip = page.locator("#gm-item-tooltip");
    async function expectNoDetails(target, position) {
        const before = reads.length;
        await target.hover({position});
        await page.waitForTimeout(420);
        assert.equal(reads.length,before,"无关区域不应预读详情："+target);
        assert(!await tip.isVisible(),"无关区域不应显示悬浮框："+target);
    }
    async function expectNameDetails(selector, name) {
        await page.locator(selector).first().hover({position:{x:6,y:9}});
        await tip.getByText(name,{exact:true}).waitFor();
        await page.mouse.move(0,0);
        await tip.waitFor({state:"hidden"});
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
    await expectNoDetails(page.locator('[data-inventory-key="0:9"] .inventory-slot'));
    await expectNameDetails('[data-inventory-key="0:9"] .inventory-name', "测试物品6");
    await go("邮件管理");
    await pair("#mail-records .mail-attachment", "strong", 3);
    await expectNoDetails(page.locator("#mail-records .mail-attachment small").first());
    await expectNameDetails("#mail-records .mail-attachment strong", "测试物品3");
    await go("道具查询");
    await page.fill("#iq-query","搜索");
    await page.click("#iq-search");
    await pair("#iq-summary", "strong", 5);
    await pair(".iq-match", "span.rarity-7:not(.gm-item-icon)", 7);
    await go("物品发送");
    const row = i => '#stack-results [data-item-id="'+(500+i)+'"][data-item-row]';
    for (const theme of ["light","dark"]) {
        await page.evaluate(theme => document.documentElement.dataset.theme=theme,theme);
        const actions = new Map();
        for (let i=0; i<8; ++i) {
            await pair(row(i), ".item-card-name", i);
            const {colors,buttons} = await page.locator(row(i)).evaluate(tr => ({
                colors:[...tr.querySelectorAll("td:not(.send-actions),.item-card-name")].map(n=>getComputedStyle(n).color),
                buttons:[...tr.querySelectorAll(".send-actions button")].map(n=>[n.textContent,getComputedStyle(n).color])
            }));
            assert.equal(new Set(colors).size, 1, theme + " 品级 " + i + " 的序号与物品信息应同色");
            for (const [name,color] of buttons) {
                if (!actions.has(name)) actions.set(name,color);
                assert.equal(color,actions.get(name),theme + " 操作「" + name + "」不能随品级变色");
            }
        }
        assert(actions.has("发送"));
        const sendButton = page.locator(row(4)+" .send-actions button").first();
        await sendButton.hover();
        assert.equal(await sendButton.evaluate(n=>getComputedStyle(n).color),actions.get("发送"));
        await page.mouse.move(0,0);
    }
    await page.evaluate(() => document.documentElement.dataset.theme="light");
    const icon = i => page.locator(row(i)+" .gm-item-icon");
    const label = i => page.locator(row(i)+" .item-card-name");
    for (const selector of [".send-index",".send-id",".send-category",".send-actions button.write"])
        await expectNoDetails(page.locator(row(0)+" "+selector).first());
    const empty = page.locator(row(0)+" .gm-inventory-item");
    const width = await empty.evaluate(node=>node.clientWidth);
    await expectNoDetails(empty,{x:width-6,y:8});
    // 模拟名称占满列宽，移动到文字后面的空白区域同样不能触发。
    await label(1).evaluate(node=>node.style.flex="1");
    await expectNoDetails(label(1),{x:await label(1).evaluate(node=>node.clientWidth-5),y:8});
    await label(1).evaluate(node=>node.style.removeProperty("flex"));
    await page.evaluate(()=>{
        const image = document.createElement("img");
        image.id = "non-item-image";
        image.style.cssText = "position:fixed;inset:5px auto auto 5px;width:30px;height:30px;z-index:100000";
        image.src = "/api/items/812/icon";
        document.body.append(image);
    });
    await expectNoDetails(page.locator("#non-item-image"));
    await page.locator("#non-item-image").evaluate(node=>node.remove());
    await icon(0).hover();
    await page.waitForTimeout(150);
    await page.mouse.move(0,0);
    await page.waitForTimeout(300);
    assert(!reads.includes(500), "快速划过不取详情");
    assert(!await tip.isVisible());
    await icon(7).evaluate(icon => {
        icon.addEventListener("pointerover", () => {
            const start = performance.now(), tip = document.querySelector("#gm-item-tooltip");
            icon.parentElement.querySelector(".item-card-name").addEventListener("pointerover",()=>{
                window.nameEntered = performance.now()-start;
            },{once:true});
            const observer = new MutationObserver(() => {
                if (tip.hidden) return;
                observer.disconnect();
                window.tipDelay = performance.now()-start;
            });
            observer.observe(tip, {attributes:true,attributeFilter:["hidden"]});
        }, {once:true});
    });
    const nameBox = await label(7).boundingBox();
    await icon(7).hover();
    await page.waitForTimeout(165);
    await page.mouse.move(nameBox.x-3,nameBox.y+10);
    await page.mouse.move(nameBox.x+6,nameBox.y+10);
    await tip.waitFor();
    const delay = await page.evaluate(()=>window.tipDelay);
    assert(delay >= 380 && delay < 700, "悬停首帧耗时 "+delay+" ms");
    const entered = await page.evaluate(()=>window.nameEntered);
    assert(entered > 0 && delay-entered < 370,"从图标移入名称不重新计时");
    assert.match(await tip.innerText(), /测试物品7/);
    await page.mouse.move(0,0);
    await tip.waitFor({state:"hidden"});
    await icon(7).hover();
    await tip.waitFor();
    await label(6).hover({position:{x:6,y:10}});
    await tip.getByText("测试物品6",{exact:true}).waitFor();
    release();
    await page.evaluate(()=>getItemDetail(507));
    assert.match(await tip.innerText(),/测试物品6/,"旧物品响应不能覆盖当前详情");
    await label(7).hover({position:{x:6,y:10}});
    await tip.getByText("测试物品7",{exact:true}).waitFor();
    await tip.locator(".tip-text-up").waitFor();
    assert.equal(await tip.locator(".tip-text-up").textContent(), "+10%");
    await pair("#gm-item-tooltip .tooltip-heading", "strong", 7, "img");
    const bg = () => tip.evaluate(el=>getComputedStyle(el).backgroundColor);
    const lightBg = await bg();
    await page.evaluate(()=>{
        const html = document.documentElement;
        html.classList.remove("light");
        html.classList.add("dark");
        html.dataset.theme="dark";
    });
    await pair("#gm-item-tooltip .tooltip-heading", "strong", 7, "img");
    assert.equal(await bg(), lightBg, "客户端式物品框在工作台明暗主题下都使用深色底");
    await page.keyboard.press("Escape");
    await tip.waitFor({state:"hidden"});
    await page.mouse.move(0,0);
    await icon(7).hover();
    await tip.locator(".tip-text-up").waitFor();
    assert.equal(reads.filter(id=>id===507).length,1,"同模板合并请求并复用完成结果");
    await page.mouse.move(0,0);
    await page.keyboard.press("Tab");
    await icon(4).focus();
    await tip.getByText("测试物品4",{exact:true}).waitFor();
    await tip.locator(".tooltip-description").waitFor();
    const detail = await tip.innerText();
    for (const text of ["史诗","称号","0.001kg","力量 60","智力 60","攻击速度 +3%","HP 最大值 +300",
        "每分钟恢复24.00HP","回避率 +2%","命中率 +2%","物理暴击率 +12%","最终伤害 +15%","<礼包>"])
        assert.ok(detail.includes(text),text + " 不匹配 " + detail);
    assert(!detail.includes("%%"));
    assert(detail.indexOf("力量") < detail.indexOf("攻击速度") && detail.indexOf("攻击速度") < detail.indexOf("最终伤害"));
    assert.deepEqual(await tip.evaluate(node=>[node.offsetWidth,node.querySelector("img").offsetWidth,
        getComputedStyle(node.querySelector("p")).lineHeight,getComputedStyle(node.querySelector("strong")).fontWeight]),
        [210,28,"14px","400"]);
    assert.equal(await icon(4).getAttribute("aria-describedby"),"gm-item-tooltip");
    await page.keyboard.press("Escape");
    await tip.waitFor({state:"hidden"});
    await page.evaluate(async()=>{
        await Promise.all(Array.from({length:129}, (_,i)=>getItemDetail(1000+i)));
        await getItemDetail(507);
    });
    assert.equal(reads.filter(id=>id===507).length,2,"淘汰旧模板后重新查询");
    assert.deepEqual(errors,[]);
    console.log("GM item rarity: all eight colors, bag, vault, list, mail, query, send, hover boundaries, keyboard, stale results PASS.", Math.round(delay)+" ms");
}
(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
