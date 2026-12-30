"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
// 全部拦截，禁止访问实际 GM。检查服务设置、分区草稿、分页和窄屏。
const {chromium} = require("playwright");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, "../Server/GmWeb"));

async function run(browser, width) {
    const page = await browser.newPage({viewport:{width, height:900}, serviceWorkers:"block"});
    page.setDefaultTimeout(5000);
    const errors = [], writes = [], reads = [];
    page.on("pageerror", error => errors.push(error.message));
    if (width < 600) await page.addInitScript(() => localStorage.setItem("gm-arad-theme", "dark"));
    const who = {id:7, uid:"6", cid:"11", accountId:6, accountName:"test", name:"甲", level:100, classId:0};
    const mail = {enabled:true, title:"欢迎", body:"邮件正文", gold:10, items:[]};
    const gifts = [{id:8, enabled:true, active:true, name:"开服礼", starts:"2026-01-01T15:16:31.000Z",
        perAccount:true, newMail:mail, oldMail:{...mail,title:"回归礼"},delivered:2}];
    const channels = Array.from({length:15}, (_,i) => ({
        id:19+i, type:2, name:"频道 " + (19+i), port:7000+i, enabled:true, required:!i
    }));
    const offer = {id:1,version:9,sort:1,onSale:true,tag:0,jobs:0,limit:1,limitCount:2,recipe:false,chance:10000,
        costs:[{kind:1,id:0,count:999,name:"金币"}], reward:{kind:2,id:0,count:5,name:"点券"}};
    const offers = Array.from({length:21}, (_,i)=>({...offer,id:i+1,sort:i+1}));
    offers.push({...offer,id:22,recipe:true,chance:6600},{...offer,id:23,recipe:true,chance:9900,onSale:false});
    const bot = {config:{intervalSeconds:300},items:[{itemId:123,name:"魔法石",kind:"equipment",
        targetCount:8,batchSize:1,referencePrice:555,dailyQuota:9,unsoldFallbackPercent:5}],logs:["运行正常"]};
    const pool = {id:1,label:"B 级",entries:Array.from({length:11},(_,i)=>({
        itemId:100+i,name:"礼物"+i,count:1,weight:i===0?100000:0
    }))};
    const data = {
        setup:{configured:true,launcherManaged:true},
        status:{serverRunning:true,databaseAvailable:true,configured:true,onlineMailReady:true,onlineAdminReady:true,nativeEditing:true},
        roster:{characters:[who],accounts:[who]}, characters:[who],accounts:[who],capabilities:{items:[]},
        "characters/7/progress":{level:100},"resource-progress":{state:"idle"},
        "gifts/settings":{dailyCharacterLimit:5}, gifts,
        "gifts/8/claims":{total:1,items:[{state:"delivered",characterName:"角色甲",account:"test",new:true}]},
        channels:{channels,total:15,enabled:15}, "auction-bot":bot,
        "hot-update":{sellOverrides:Array.from({length:14}, (_,i)=>({scopeType:"global",itemId:310+i,sellGold:99}))},
        "hot-update/lucky-box/catalog":{boxes:[{boxItemId:556,name:"圣者遗物箱",pools:[pool],grades:[90000,10000,0,0]}]},
        "self-loop":{enabled:true,offers,tags:[],jobs:[],managers:[],freezes:[]},
        "self-loop/exchanges":{total:0,items:[]}
    };
    await page.route("**/*", route => {
        const request=route.request(), url=new URL(request.url());
        if (url.origin!=="http://gm.test") return route.abort();
        if (url.pathname.startsWith("/api/")) {
            const key=url.pathname.slice(5);
            if (request.method()==="GET") {
                reads.push(key);
                return route.fulfill({json:data[key] ?? {}});
            }
            const body=request.postDataJSON();
            writes.push({key,body});
            if (key==="gifts") return route.fulfill({json:{id:body.id || 9,message:"已保存"}});
            if (key.startsWith("auction-bot/")) return route.fulfill({json:{state:bot,message:"已保存"}});
            if (key==="channels") {
                channels.forEach(ch=>ch.enabled=body.enabled.includes(ch.id));
                return route.fulfill({json:data.channels});
            }
            if (key==="self-loop") {
                const current=offers.find(row=>row.id===body.id);
                if (!current || current.version!==body.version)
                    return route.fulfill({status:409,json:{error:"商品已被修改"}});
                current.onSale=body.onSale;
                current.version++;
                return route.fulfill({json:{id:current.id,message:"已保存"}});
            }
            return route.fulfill({json:{message:"已保存"}});
        }
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.fulfill({status:404,body:""});
    });
    const find = selector => page.locator(selector);
    const go = async key => {
        await page.evaluate(key=>window.GmNavigation.routes.get(key).click(), key);
        await find('[data-panel="'+key+'"]').waitFor();
    };
    const check = async key => {
        const result = await find('[data-panel="'+key+'"]').evaluate(el=>[el.clientWidth, el.scrollWidth]);
        assert(result[1]<=result[0]+1, key+" 宽度 "+result.join("/"));
        if (process.env.GM_SHOTS) await page.screenshot({path:path.resolve(process.env.GM_SHOTS,"tools-"+width+"-"+key+".png")});
    };
    const tab = name => page.getByRole("tab",{name,exact:true}).click();
    const bulk = async (key, accept=true) => {
        const action=find(".gm-bulk-switch:visible [data-bulk="+key+"]");
        await action.click();
        if (key==="on" || key==="off") await answerConfirm(page,accept);
        if (key==="on" || key==="off")
            await page.waitForFunction(()=>!document.querySelector(".gm-shop-page[inert]")&&!window.GmOperationActivity.pending());
    };
    const posted = async n => {
        await page.waitForFunction(()=>!window.GmOperationActivity.pending());
        assert.equal(writes.length,n);
        return writes[n-1].body;
    };
    try {
        await page.goto("http://gm.test/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        for (const key of ["auction-bot","hot-update","gifts","channels","self-loop"]) assert(!reads.includes(key),key);
        await go("gifts");
        await find(".gf-table .gf-link").first().waitFor();
        await check("gifts");
        assert.equal(await find(".gm-gift-form:visible").count(),0);
        await find(".gf-table .gf-link").last().click();
        await find(".gf-editor[open]").waitFor();
        if(process.env.GM_SHOTS)await page.screenshot({path:path.resolve(process.env.GM_SHOTS,"tools-"+width+"-gift-edit.png")});
        await find(".gf-tabs button").last().click();
        await find(".gm-gift-mail:visible input[type=text]").fill("老角色礼物");
        await find(".gf-editor footer .primary").click();
        await find(".gf-editor[open]").waitFor({state:"hidden"});
        const gift = await posted(1);
        assert.equal(gift.newMail.title,"欢迎");
        assert.equal(gift.oldMail.title,"老角色礼物");
        assert.equal(gift.starts,gifts[0].starts);
        await find(".gf-table input[type=checkbox]:not(.gm-bulk-check)").uncheck();
        const toggle = await posted(2);
        assert.equal(toggle.enabled,false);
        assert.equal(toggle.oldMail.title,"回归礼");
        await find(".gf-table .gf-link").first().click();
        await find(".gf-claims .vxe-body--row").getByText("角色甲").waitFor();
        await tab("创建角色上限");
        assert.equal(await find("#gcl-limit").inputValue(),"5");
        await go("channel-manager");
        await find("#cm-rows .vxe-body--row").nth(11).waitFor();
        assert.equal(await find("#cm-rows .vxe-body--row").count(),12);
        const enabled=find("#cm-rows input:not(.gm-bulk-check)");
        assert(await enabled.first().isDisabled());
        assert.equal(await find("#cm-rows .gm-bulk-check").count(),11);
        await enabled.nth(1).uncheck();
        await check("channel-manager");
        await go("overview");await go("channel-manager");
        assert(!await enabled.nth(1).isChecked());
        await find("#cm-query").fill("频道 2");
        await find("#cm-rows .gm-bulk-check").first().check();
        await bulk("invert");
        assert.equal(await find("#cm-rows .gm-bulk-check:checked").count(),9);
        await bulk("off",false);
        assert(await enabled.nth(1).isChecked());
        await bulk("off");
        assert.equal(await find("#cm-rows input:checked").count(),0);
        await find("#cm-query").fill("");
        await bulk("all");
        await page.getByRole("navigation",{name:"频道分页"}).getByText("下一页").click();
        assert.equal(await find("#cm-rows .gm-bulk-check:checked").count(),3);
        await bulk("clear");
        await find("#cm-save").click();
        const channel = await posted(3);
        assert.deepEqual(channel.enabled,[19,30,31,32,33]);
        await go("hot-update");
        await find("#hot-sell-rows .vxe-body--row").first().waitFor();
        assert(!reads.includes("hot-update/lucky-box/catalog"));
        assert.equal(await find("#hot-sell-rows .vxe-body--row").count(),10);
        await find(".hot-scroll:has(#hot-sell-rows)").getByText("下一页").click();
        await find("#hot-sell-rows .vxe-body--row").first().getByText("#320",{exact:true}).waitFor();
        assert.equal(await find("#hot-sell-rows .vxe-body--row").count(),4);
        await check("hot-update");
        await find('[data-hot-tab=saint]').click();
        await find(".hot-saint-row").first().waitFor();
        assert.equal(await find(".hot-saint-row").count(),10);
        await find(".hot-scroll:has(#hot-saint-rows)").getByText("下一页").click();
        await find(".hot-saint-row").nth(1).waitFor({state:"detached"});
        assert.equal(await find(".hot-saint-row").count(),1);
        await go("auction-bot");
        await find("#ab-interval:enabled").waitFor();
        await find("#ab-interval").fill("432");
        await check("auction-bot");
        await tab("补货清单");
        await find("#ab-items button").first().click();
        assert(await find("#ab-new-batch").isDisabled());
        await find("#ab-new-target").fill("12");
        await find("#ab-add").click();
        await tab("运行设置");
        await find("#ab-save-config").click();
        assert.equal((await posted(4)).intervalSeconds,432);
        await tab("补货清单");
        await find("#ab-save-items").click();
        assert.equal((await posted(5)).items[0].targetCount,12);
        await go("self-loop");
        const book = find(".gm-shop-page:visible gm-grid.gm-book-rows");
        const offersOnPage = book.locator(".vxe-body--row");
        const editor = offersOnPage.filter({has:find(".gm-book-slot")});
        await offersOnPage.first().waitFor();
        await check("self-loop");
        assert.equal(await find(".gm-shop-page[hidden] .gm-book-rows .vxe-body--row").count(),0);
        const pick = find(".gm-shop-page:visible .gm-bulk-check");
        assert(await pick.first().evaluate(box =>
            box.getBoundingClientRect().right < box.closest("tr").querySelector(".gm-book-goods").getBoundingClientRect().left
        ),"勾选框和商品栏不能重叠");
        const saleWrites = () => writes.filter(row=>row.key.startsWith("self-loop"));
        await pick.first().check();
        assert.equal(await editor.count(),0);
        await page.getByRole("navigation",{name:"商店商品分页"}).getByText("下一页").click();
        await offersOnPage.first().locator(".col--seq").getByText("20",{exact:true}).waitFor();
        await pick.last().check();
        await bulk("off");
        assert.deepEqual(saleWrites().map(row=>row.body.id),[1,21]);
        const item=saleWrites()[0].body;
        assert.deepEqual(item,{id:1,version:9,sort:1,onSale:false,tag:0,recipe:false,limit:1,limitCount:2,chance:10000,
            costs:[{kind:1,id:0,count:999}],reward:{kind:2,id:0,count:5}});
        await pick.last().check();
        await bulk("on");
        assert.equal(saleWrites()[2].body.version,10);
        assert.equal(saleWrites()[2].body.onSale,true);
        await find(".gm-shop-tab[data-view=recycle]").click();
        await bulk("all");
        await bulk("off");
        assert.equal(saleWrites().length,4);
        assert.equal(saleWrites()[3].body.recipe,true);
        assert.equal(saleWrites()[3].body.chance,6600);
        await offersOnPage.first().press("Enter");
        await editor.waitFor();
        const rewardInput = editor.locator(".gm-book-goods input.code");
        assert(await rewardInput.evaluate(el=>el===document.activeElement),"回车展开并聚焦首格");
        await rewardInput.press("Enter");
        assert(await editor.locator(".gm-book-goods input.count").evaluate(el=>el===document.activeElement));
        const draft=editor.locator('input[data-column="1"]');
        await draft.fill("");
        await pick.last().check();
        await bulk("on");
        assert.equal(await draft.inputValue(),"");
        assert.equal(saleWrites()[4].body.id,23);
        await pick.first().check();
        await bulk("on");
        assert.equal(saleWrites().length,5,"未保存的草稿不能参与批量写入");
        await bulk("clear");
        await pick.last().check();
        offers.at(-1).version++;
        await bulk("off");
        assert.equal(saleWrites().length,5,"检测到版本冲突时停止");
        assert(saleWrites().every(row=>row.key==="self-loop"),"批量操作不能删除条目");
        // 校验失败保留草稿；修正后离开编辑行，只提交这一份配方。
        await draft.focus();
        await draft.blur();
        await editor.locator("input.wrong").waitFor();
        assert.match(await editor.locator(".gm-loop-warning").innerText(),/数量没填对/);
        assert.equal(saleWrites().length,5);
        await draft.fill("773");
        const saved = page.waitForResponse(r=>r.url().endsWith("/api/self-loop") && r.request().method()==="POST");
        await draft.blur();
        await saved;
        assert.equal(saleWrites().length,6);
        assert.equal(saleWrites()[5].body.id,22);
        assert.equal(saleWrites()[5].body.costs[0].count,773);
        await find(".gm-shop-page:visible .gm-shelf-add").click();
        await page.waitForFunction(()=>document.activeElement.matches(".gm-book-goods input.code"));
        assert.equal(await rewardInput.inputValue(),"");
        assert.equal(saleWrites().length,6,"空行不会自动提交");
        gifts.push({...gifts[0],id:9,name:"回归礼"}, {...gifts[0],id:10,name:"停用",enabled:false});
        await go("gifts");
        await tab("赠送活动");
        await find(".gf-table .gm-bulk-check").nth(2).waitFor();
        const before = writes.length;
        await bulk("all");
        await bulk("off",false);
        assert.equal(writes.length,before,"取消不提交");
        await bulk("off");
        await page.waitForFunction(()=>!document.querySelector(".gf-campaigns[inert]"));
        assert.deepEqual(writes.slice(before).map(x=>[x.key,x.body.id,x.body.enabled]),[["gifts",8,false],["gifts",9,false]]);
        assert.deepEqual(writes.at(-1).body.oldMail,gifts[1].oldMail);
        assert.equal(await find(".gf-table .gm-bulk-check:checked").count(),0);
        await bulk("all");
        gifts[1].name="其他管理员刚改名";
        await bulk("off");
        await page.waitForFunction(()=>!document.querySelector(".gf-campaigns[inert]"));
        assert.equal(writes.length,before+2,"检测到活动已修改时不覆盖新内容");
        assert.deepEqual(errors,[]);
        console.log(width,"GM service settings PASS");
    } catch (error) {
        console.error(errors,reads.slice(-10));
        throw error;
    } finally {await page.close();}
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL});
    try {await Promise.all([1440,320].map(width=>run(browser,width)));} finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
