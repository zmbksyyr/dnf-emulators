"use strict";
// 只从本地读取 GM 静态文件，全部 HTTP 请求拦截，不连接游戏服务和数据库。
const {chromium} = require("playwright");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, "../Server/GmWeb"));
const who = {id:7, uid:"6", cid:"11", accountId:6, accountName:"test", name:"甲", level:100, classId:0};
const data = {
    setup:{configured:true,launcherManaged:true},
    status:{serverRunning:true,databaseAvailable:true,configured:true,onlineMailReady:true,onlineAdminReady:true,nativeEditing:true},
    roster:{characters:[who],accounts:[who]}, characters:[who],accounts:[who],capabilities:{items:[]},
    "characters/7/progress":{level:100},"resource-progress":{state:"idle"}
};
const list = (length, project) => Array.from({length}, (_, i) => project(i+1));
const ranked = list(8, i => ({
    id:700+i, name:"测试晶块"+i, rarity:i%5, characters:8, bag:200-i*10, storage:8, equipped:0,
    accountVault:9, mail:10, total:227-i*10
}));
function report({key,q,limit,offset,characterOffset,accountOffset,mailOffset}) {
    const slice = (rows, start=0) => rows.slice(+start,+start + +limit);
    if (key==="item-query/ranking") return {total:ranked.length,items:slice(ranked,offset)};
    const counts = {characters:8,accounts:9,mails:10};
    const account = i => ({accountId:40+i,accountName:"账号"+i});
    const character = i => ({...account(i),cid:String(100+i),name:"角色"+i});
    if (key==="item-query/gold") return {
        success:true,counts:{accounts:9,characters:8},totals:{bagGold:800,vaultGold:90,mailGold:0,total:890},
        characters:slice(list(8,i=>({...character(i),gold:100})),characterOffset),
        accounts:slice(list(9,i=>({...account(i),characters:i===9?0:1,bagGold:i===9?0:100,
            vaultGold:10,mailGold:0,total:i===9?10:110})),accountOffset)
    };
    const matches = q==="晶块" ? ranked.map(({id,name})=>({id,name})) : [];
    const item = ranked.find(row=>row.id===(+q || matches[0]?.id));
    if (!item) return null;
    const portion = i => i===1 ? item.bag-7 : 1;
    return {
        success:true,query:q,matches,item,summary:item,counts,
        characters:slice(list(8,i=>({...character(i),level:100,bag:portion(i),bagSlots:[i],equipped:0,
            storage:1,storageSlots:[3],total:portion(i)+1})),characterOffset),
        accountVault:slice(list(9,i=>({...account(i),sourceLabel:"金库",slot:i,count:1})),accountOffset),
        mails:slice(list(10,i=>({...account(i),mailId:800+i,characterName:"收件人"+i,cid:i,count:1})),mailOffset)
    };
}

async function run(browser,width) {
    const page = await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"});
    page.setDefaultTimeout(5000);
    const failures = [], reads = [];
    let block = null;
    const started = new Date("2026-06-01T08:00:00Z");
    await page.clock.setFixedTime(started);
    page.on("pageerror",error=>failures.push(error.message));
    if (width<500) await page.addInitScript(()=>localStorage.setItem("gm-arad-theme","dark"));
    await page.route("**/*", async route => {
        const request = route.request(), url = new URL(request.url());
        if (url.origin!=="http://gm.test") return route.abort();
        if (url.pathname.startsWith("/api/")) {
            const key = url.pathname.slice(5);
            if (!key.startsWith("item-query")) return route.fulfill({json:data[key]??{}});
            if (request.method()!=="GET") {
                failures.push("非查询请求 " + key);
                return route.abort();
            }
            const params = {key,...Object.fromEntries(url.searchParams)};
            reads.push(params);
            const response = report(params);
            if (block && params.q===block.q) {
                await block.resume;
            }
            return response ? route.fulfill({json:response}) :
                route.fulfill({status:404,json:{success:false,message:"物品不存在"}});
        }
        const file = path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file) ? route.fulfill({path:file}) :
            route.fulfill({status:404,body:""});
    });
    const find = selector => page.locator(selector);
    const go = key => page.evaluate(key=>window.GmNavigation.routes.get(key).click(), key);
    const next = name => page.getByRole("navigation",{name:name+"分页"}).getByText("下一页").click();
    const switchTo = async name => {
        const tab = page.getByRole("tab",{name,exact:true});
        await tab.waitFor();
        if (await tab.getAttribute("aria-selected")!=="true") await tab.click();
    };
    const table = async (key, count, first) => {
        await switchTo(({characters:"持有角色",vault:"账号金库",mails:"邮件附件",
            "gold-accounts":"账号汇总","gold-characters":"角色明细"})[key]);
        const rows = find("#iq-"+key+" .vxe-body--row");
        await rows.first().getByText(first,{exact:true}).waitFor();
        assert.equal(await rows.count(),count,key);
    };
    const showing = id => find("#iq-summary").getByText("ID "+id,{exact:true}).waitFor();
    const check = async key => {
        const dimensions = await find('[data-panel=item-query]').evaluate(panel=>[panel.clientWidth,panel.scrollWidth]);
        assert(dimensions[1]<=dimensions[0]+1,key+" 宽度 "+dimensions.join("/"));
        if (process.env.GM_SHOTS) await page.screenshot({path:path.resolve(process.env.GM_SHOTS,"query-"+width+"-"+key+".png")});
    };
    const search = async text => {
        await find("#iq-query").fill(text);
        await find("#iq-query").press("Enter");
    };
    try {
        await page.goto("http://gm.test/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        assert.deepEqual(reads,[]);
        await go("item-query");
        await showing(701);
        assert.deepEqual(reads,[{key:"item-query/ranking",offset:"0",limit:"5"},{key:"item-query",q:"701",limit:"6"}]);
        await find("#iq-ranking .vxe-body--row").nth(4).waitFor();
        assert.equal(await find("#iq-ranking .vxe-body--row").count(),5);
        await check("ranking");
        await go("overview"); await go("item-query");
        await showing(701);
        assert.equal(reads.length,2,"有效快照内重进不应重新查询");
        await next("物品排行");
        await showing(706);
        assert.equal(reads.at(-2).offset,"5");
        await find('#iq-ranking .vxe-body--row[data-id="706"]').waitFor();
        assert.equal(await find("#iq-ranking .vxe-body--row").count(),3);
        await find("#iq-ranking .iq-open").nth(1).click();
        await showing(707);
        await find('#iq-ranking .vxe-body--row[data-id="707"][aria-selected=true]').waitFor();
        assert.equal(await find('#iq-ranking .vxe-body--row[aria-selected=true]').getAttribute("data-id"),"707");
        await next("持有角色");
        await table("characters",2,"角色7");
        await table("vault",6,"账号1");
        await next("账号金库");
        await table("vault",3,"账号7");
        await table("mails",6,"收件人1");
        await next("邮件附件");
        await table("mails",4,"收件人7");
        await table("characters",2,"角色7");
        await table("vault",3,"账号7");
        assert.deepEqual(reads.at(-1),{key:"item-query",q:"707",characterOffset:"6",accountOffset:"6",mailOffset:"6",limit:"6"});
        await find("#iq-gold").click();
        await table("gold-accounts",6,"账号1");
        assert.match(await find("#iq-gold-summary").innerText(),/890/);
        await check("gold");
        await next("账号金币");
        await table("gold-accounts",3,"账号7");
        await switchTo("角色明细");
        await next("角色金币");
        await table("gold-characters",2,"角色7");
        await table("gold-accounts",3,"账号7");
        assert.deepEqual(reads.at(-1),{key:"item-query/gold",characterOffset:"6",accountOffset:"6",limit:"6"});
        await search("晶块");
        await showing(701);
        assert.equal(await find("#iq-matches button").count(),8);
        await check("matches");
        await find("#iq-matches button").nth(2).click();
        await showing(703);
        assert.equal(reads.at(-1).q,"703");
        assert.equal(await find("#iq-matches button").count(),8);
        await switchTo("持有角色");
        await next("持有角色");
        await table("characters",2,"角色7");
        await Promise.all([page.waitForResponse(r=>r.url().includes("item-query?")&&r.url().includes("refresh=1")),find("#iq-reload").click()]);
        assert.deepEqual(reads.at(-1),{key:"item-query",q:"703",characterOffset:"6",limit:"6",refresh:"1"});
        await go("overview");
        await page.clock.setFixedTime(new Date(+started+21000));
        await Promise.all([page.waitForResponse(r=>r.url().includes("item-query?")&&r.url().includes("q=703")),go("item-query")]);
        assert.equal(reads.at(-1).refresh,undefined);
        // 控制返回次序，两个相同请求共用一次读取，旧结果不能覆盖后选中的物品。
        let release;
        block = {q:"704",resume:new Promise(resolve=>{release=resolve;})};
        await Promise.all([page.waitForRequest(r=>r.url().includes("q=704")),search("704")]);
        await find("#iq-search").click();
        await search("705");
        await showing(705);
        const done = page.waitForResponse(r=>r.url().includes("q=704"));
        release();
        await (await done).finished();
        await page.waitForFunction(()=>!window.GmOperationActivity.pending());
        assert.equal(reads.filter(r=>r.q==="704").length,1);
        await showing(705);
        await find("#iq-clear").click();
        await showing(701);
        await find("#iq-reload").click();
        await showing(701);
        assert.equal(reads.at(-2).refresh,"1");
        assert.equal(reads.at(-1).refresh,"1");
        assert.deepEqual(failures,[]);
        console.log(width,"item query PASS",reads.length,"requests");
    } catch(error) {
        console.error(width,failures,reads.slice(-4));
        throw error;
    } finally {await page.close();}
}
(async()=>{
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL});
    try { await Promise.all([1440,320].map(width=>run(browser,width))); }
    finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
