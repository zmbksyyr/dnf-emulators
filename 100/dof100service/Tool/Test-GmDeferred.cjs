"use strict";
// 本地页面和模拟数据。拦截全部网络请求，禁止写操作。
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {chromium} = require("playwright");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, "../Server/GmWeb"));

async function check(browser) {
    const page = await browser.newPage({viewport:{width:1440,height:900}, serviceWorkers:"block"});
    page.setDefaultTimeout(5500);
    const role = {uid:"105", accountId:105, accountName:"旅团", name:"角色", classId:0,
        id:7, cid:"700", level:100, revision:"1", gold:1000, cera:5, online:true};
    const dungeon = {id:41, name:"战斗迷宫", category:"ordinary", prepared:true, enterable:true,
        declared:[], monsters:5, supported:[0,1]};
    const data = {
        setup:{configured:true, launcherManaged:true},
        capabilities:{items:[{key:"dungeon.difficulty-catalog", implemented:true},{key:"drop.catalog", implemented:true}]},
        status:{configured:true, serverRunning:true, gmApi:"ready", databaseAvailable:true,
            nativeEditing:true, onlineAdminReady:true, onlineMailReady:true},
        roster:{accounts:[role], characters:[role]},
        "characters/7/progress":{level:100, revision:"1"},
        "resource-progress":{state:"idle"},
        "dungeon-difficulty/catalog":{prepared:true, total:70, enterable:70, difficulties:["普通","冒险"],
            dungeons:Array.from({length:70}, (_,i)=>({...dungeon, id:41+i, name:dungeon.name+i}))},
        "dungeon-difficulty/details":{details:[{id:41, prepared:true,
            mazes:[{index:0, ordinary:true, questIds:[55], maps:9}], worldmaps:[12], namedMonsters:[210]}]},
        "characters/7/quests":{revision:"2", canEdit:true, quests:Array.from({length:7000}, (_,i)=>({
            status:"active", questId:1+i, grade:"normal", level:90, name:"史诗任务"+i, prerequisites:[7000]}))},
        "characters/7/market":{readOnly:true, offers:[{item:12, name:"物品", quantity:7, unitPrice:23, expiresAt:100}]},
        "drops/dungeons":{total:1, items:[{...dungeon, difficulties:[0,1]}]},
        "drops/dungeons/41/monsters":{total:1, items:[{code:1, level:42, type:0, rooms:1, name:"首领"}]},
        "drops/dungeons/41/items":{total:0, items:[], channels:[], sources:[]},
        "drop-catalog":{difficulties:["普通"],worldDropPercent:100,independent:{scale:100,rows:
            Array.from({length:53},(_,i)=>({monster:100+i,item:200+i,difficulty:-1,probabilities:[5],counts:[1]}))}},
        "drop-rates":{revision:"1", equipmentDropPercent:110}
    };
    const errors = [], reads = [], writes = [];
    const count = key => reads.filter(s=>s===key).length;
    page.on("pageerror", e=>errors.push(e.message));
    await page.route("**/*", async route=>{
        const req = route.request(), url = new URL(req.url());
        if (url.origin !== "http://127.0.0.1") return route.abort();
        if (!url.pathname.startsWith("/api/")) {
            const file = path.resolve(root, url.pathname.slice(1) || "index.html");
            return file.startsWith(root+path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
        }
        const key = url.pathname.slice(5);
        if (req.method() !== "GET") {
            writes.push(key);
            return route.abort();
        }
        reads.push(key);
        if (key === "drops/dungeons/41/monsters" && url.searchParams.get("difficulty") === "1" && count(key) === 2)
            return route.fulfill({status:503, json:{error:"测试读取失败"}});
        return route.fulfill({json:data[key] || {}});
    });
    const loc = s => page.locator(s).first(), click = s => loc(s).click();
    const go = key => page.evaluate(k=>GmNavigation.routes.get(k).click(), key);
    try {
        await page.goto("http://127.0.0.1/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        // 一次事件循环内重复请求，避免依赖模拟接口的返回速度。
        await page.evaluate(()=>{
            GmNavigation.routes.get("quests").click();
            document.querySelector("#qm-refresh").click();
        });
        await loc("#qm-rows input").waitFor();
        assert.equal(count("characters/7/quests"), 1);
        assert.match(await loc("#qm-rows details").textContent(), /史诗任务6999/);
        await click("#qm-rows summary");
        await click("#qm-rows input");
        assert.match(await loc("#qm-count").textContent(), /已选 1 项/);
        await click("#qm-select-page");
        assert.equal(await page.locator("#qm-rows input:checked").count(), 30);
        await click("#qm-clear");
        assert.equal(await page.locator("#qm-rows input:checked").count(), 0);
        assert(await loc("#qm-rows details").evaluate(node=>node.open));
        await loc('#qm-page-input').fill("3");
        await loc('#qm-page-input').press("Enter");
        assert.match(await loc("#qm-rows strong").textContent(), /史诗任务60$/);
        await click('[data-slot=pagination] #qm-prev');
        assert.match(await loc("#qm-rows strong").textContent(), /史诗任务30$/);
        assert.equal(count("characters/7/quests"), 1);
        await page.evaluate(()=>{
            GmNavigation.routes.get("market").click();
            for (let i=0; i<5; i++) document.querySelector("#market-filter").requestSubmit();
        });
        await loc("#market-rows .vxe-body--row").waitFor();
        assert.equal(count("characters/7/market"), 1);
        await page.evaluate(()=>document.querySelector("#market-filter").requestSubmit());
        await loc("#market-rows .vxe-body--row").waitFor();
        assert.equal(count("characters/7/market"), 2, "已完成的交易市场查询不可复用");

        await go("dungeon-rules");
        await loc(".dungeon-rows button").waitFor();
        const grid = loc("#dungeon-grid");
        assert.deepEqual(await grid.locator("thead th.vxe-header--column").allTextContents(),
            ["序号", "ID", "副本", "等级（最低 / 基准）", "分类", "怪物种类", "装载难度", "目录状态", "操作"]);
        async function checkFirstDungeon(ordinal, id) {
            const result = await grid.evaluate(table=>{
                const first = table.querySelector(".vxe-body--row");
                const [seq, id] = first.cells;
                const text = document.createRange();
                text.selectNodeContents(id);
                return {
                    fields:[...first.cells].slice(0,3).map(cell=>cell.textContent),
                    counter:getComputedStyle(seq,"::after").content,
                    top:table.querySelector(".vxe-table--body-inner-wrapper").scrollTop,
                    width:seq.getBoundingClientRect().width,
                    gap:text.getBoundingClientRect().top - table.querySelector("thead tr").cells[1].getBoundingClientRect().bottom
                };
            });
            assert.deepEqual(result.fields, [String(ordinal), String(id), "战斗迷宫"+(id-41)]);
            assert.equal(result.counter, "none", "独立序号列不应叠加公共行号");
            assert.equal(result.top, 0);
            assert.ok(result.width >= 48 && result.gap >= 6, "副本序号应独占一列，首行与表头留出间距");
        }
        await checkFirstDungeon(1,41);
        assert.ok(await loc(".dungeon-next").evaluate(button=>button.scrollWidth<=button.clientWidth+1),
            "分页按钮应完整显示中文标签");
        assert.equal(await page.locator(".dungeon-detail-row").count(), 0);
        assert.equal(count("dungeon-difficulty/details"), 0);
        await click(".dungeon-rows button");
        await loc(".dungeon-detail").waitFor();
        assert.ok(await loc(".dungeon-detail-row").evaluate(el=>el.clientWidth >= el.closest("gm-grid").clientWidth * .85), "VXE 展开内容应覆盖整行");
        assert.equal(await grid.locator(".dungeon-index").nth(1).textContent(), "2");
        await click(".dungeon-rows button");
        await click(".dungeon-rows button");
        assert.equal(count("dungeon-difficulty/details"), 1);
        assert.ok(await grid.evaluate(table=>{
            const scroller = table.querySelector(".vxe-table--body-inner-wrapper");
            scroller.scrollTop = 250;
            const heading = table.querySelector("thead tr").cells[0];
            return scroller.scrollTop>0 && Math.abs(heading.getBoundingClientRect().bottom-scroller.getBoundingClientRect().top)<=2;
        }), "滚动副本列表时表头应固定在列表顶部");
        await click(".dungeon-next");
        await checkFirstDungeon(51,91);
        await loc(".dungeon-query").fill("战斗迷宫68");
        await page.waitForFunction(()=>document.querySelectorAll(".dungeon-rows .vxe-body--row").length===1);
        assert.match(await loc(".dungeon-rows").innerText(), /战斗迷宫68/);
        await checkFirstDungeon(1,109);
        await page.setViewportSize({width:390,height:844});
        await loc('#dungeon-grid td[data-column="序号"]').waitFor();
        assert.equal(await loc('#dungeon-grid td[data-column="ID"]').textContent(), "109");
        assert.ok(await grid.evaluate(table=>table.scrollWidth<=table.clientWidth+1), "窄屏副本字段不应横向溢出");
        await page.setViewportSize({width:1440,height:900});
        data["dungeon-difficulty/catalog"].prepared = false;
        Object.assign(data["dungeon-difficulty/catalog"].dungeons[68], {prepared:false,declared:[true,false]});
        await click(".dungeon-reload");
        await grid.getByRole("columnheader", {name:"DGN 难度开关"}).waitFor();
        assert.deepEqual((await grid.locator("thead th.vxe-header--column").allTextContents()).slice(5,8), ["DGN 难度开关","档案允许","入口状态"]);
        assert.deepEqual((await grid.locator("tbody td").allTextContents()).slice(5,8), ["普通","普通、冒险","可开"]);

        await go("drop-rates");
        const boss = "#gm-drop-preview .gm-column:nth-child(2) .gm-row";
        const firstDungeon = "#gm-drop-preview .gm-row";
        await loc(firstDungeon).waitFor();
        assert.equal(count("drop-rates"), 0);
        await click(firstDungeon);
        await loc(boss).waitFor();
        await click(firstDungeon);
        await click(boss);
        await loc(".gm-drop-summary").waitFor();
        assert.equal(count("drops/dungeons/41/monsters"), 1);
        assert.equal(count("drops/dungeons/41/items"), 1);
        await click(".gm-difficulties button:last-child");
        await page.getByText("测试读取失败", {exact:true}).waitFor();
        await click(firstDungeon);
        await loc(boss).waitFor();
        assert.equal(count("drops/dungeons/41/monsters"), 3, "失败后重试同一副本");
        await page.getByRole("button", {name:"倍率设置"}).click();
        const rate = loc("[data-drop-key=equipmentDropPercent]:enabled");
        await rate.fill("255");
        await go("market");
        await go("drop-rates");
        assert.equal(await rate.inputValue(), "255");
        assert.equal(count("drop-rates"), 1);
        await page.getByRole("button",{name:"原始掉落表"}).click();
        await loc(".drop-catalog-independent tbody tr").waitFor();
        await click(".drop-catalog-next");
        assert.equal(await page.locator(".drop-catalog-independent tbody tr").count(),3);
        await loc(".drop-catalog-filter").fill("201");
        await page.waitForFunction(()=>document.querySelector(".drop-catalog-independent tbody").rows.length===1);
        assert.equal(await loc("#drop-catalog-page-input").inputValue(),"1");
        assert.equal(count("drop-catalog"),1);
        assert.equal(await page.locator('.gm-confirm-host').count(),0);
        assert.deepEqual(errors, []);
        assert.deepEqual(writes, []);
        console.log("PASS GM deferred reads: 7000 quests, duplicate market reads, lazy dungeon details, drop retry and drafts.");
    } catch (error) {
        console.error({errors, reads, writes});
        throw error;
    } finally { await page.close(); }
}
(async()=>{
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
