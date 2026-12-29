'use strict';
// Use the real workbench with deterministic, account-scoped replies. No player DB.
const { chromium } = require("playwright");
const assert = require("node:assert/strict");
const fs = require("node:fs"), path = require("node:path");
const root = path.resolve(__dirname, "../Server/GmWeb");

async function test(page) {
    const errors = [], writes = [];
    page.on("pageerror", e => errors.push(e.message));
    page.setDefaultTimeout(6000);
    const roles = [1,2,3].map(id => ({
        id, name:"角色"+id, uid:id===3?"2":"1", accountId:id===3?"2":"1", accountName:id===3?"bravo":"alpha",
        revision:"12", online:id===3, level:100, cid:String(id), classId:1, experience:0, cera:0, gold:0
    }));
    const accounts = [roles[0],roles[2]].map(({accountId,accountName,uid})=>({accountId,accountName,uid}));
    const now = 1798452000, day = 86400;
    const types = [56,131,22,27,84,97,249,250,251,252,253,254,255,29].map(type=>({
        type, implemented:type!==29, name:type===254?"魔王之契约：自动修理":"服务"+type,
        until:type===27?now-day:0, dailyLimit:6
    }));
    const responses = {
        setup:{configured:true,launcherManaged:true},status:{configured:true,serverRunning:true,databaseAvailable:true,
            gmApi:"ready",onlineAdminReady:true,onlineMailReady:true,nativeEditing:true},
        capabilities:{items:[{key:"account.premium",implemented:true}]},roster:{characters:roles,accounts},
        accounts,characters:roles,equipment:{items:[],total:0},"stackable-types":[]
    };
    let conflict = false;
    await page.route("**/*",route=>{
        const req=route.request(),u=new URL(req.url());
        if(u.origin!=="http://127.0.0.1")return route.abort();
        if(!u.pathname.startsWith("/api/")){
            const file=path.resolve(root,u.pathname.slice(1)||"index.html");
            return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
        }
        const key=u.pathname.slice(5), id=Number(key.split("/")[1]),role=roles[id-1];
        if(key.endsWith("/premiums"))
            return route.fulfill({json:{...role,characterId:id,now,types,editable:true}});
        if(req.method()==="POST"){
            const body=req.postDataJSON(),t=types.find(x=>x.type===body.type);
            writes.push({key,body,header:req.headers()["x-gm-request"]});
            if(conflict){conflict=false;return route.fulfill({status:409,json:{error:"数据已改变",reason:"gm_revision_changed"}})}
            t.until=body.until??Math.max(now,t.until)+body.days*day;
            role.revision=String(+role.revision+1);
            return route.fulfill({json:{success:true,detail:{after:{until:t.until}}}});
        }
        return route.fulfill({json:responses[key]??(/(inventory|mail)$/.test(key)?[]:{})});
    });
    await page.goto("http://127.0.0.1/#premiums");
    const get=s=>page.locator(s), row=n=>get('#premium-table tr[data-type="'+n+'"]');
    const click=(n,a)=>row(n).locator('[data-action="'+a+'"]').click();
    const confirm=async()=>{await get("#premium-submit").click();await get(".pc-dialog").waitFor({state:"hidden"});await row(56).waitFor()};
    await row(56).waitFor();
    assert.equal(await get("#premium-table tbody tr").count(),13);
    await get("#premium-more").click();
    assert.equal(await get("#premium-archive > div").count(),1);
    assert.match(await row(27).innerText(),/已到期/);
    await click(56,"open");
    await get('[data-term="days"]').click();
    await get("#premium-days").fill("0");
    assert(await get("#premium-submit").isDisabled());
    await get("#premium-days").fill("12");
    await confirm();
    await row(56).locator('span.pc-green').waitFor();
    assert.equal(writes[0].body.days,12);
    assert.equal(writes[0].body.expectedUntil,0);
    assert.equal(writes[0].header,"1");
    assert.doesNotMatch(await row(56).innerText(),/待重登/);
    await click(56,"renew");await get('[data-term="7"]').click();await confirm();
    assert.equal(writes[1].body.expectedUntil,now+12*day);
    assert.equal(writes[1].body.revision,"13");
    assert.equal(types[0].until,now+19*day);
    await click(56,"close");await page.keyboard.press("Escape");
    assert.equal(writes.length,2);
    await get("#premium-account").selectOption("2");
    await click(56,"close");await confirm();
    assert.equal(writes[2].key,"characters/2/premium");
    assert.equal(writes[2].body.until,0);
    assert.equal(writes[2].body.expectedUntil,now+19*day);
    await row(56).locator('button.pc-green').waitFor();
    await click(131,"open");await get('[data-term="forever"]').click();await confirm();
    assert.equal(writes[3].body.until,4294967295);
    await click(131,"renew");await get("#premium-until").fill("2027-03-01T08:00");await confirm();
    assert.equal(writes[4].body.until,Date.UTC(2027,2,1)/1000);
    conflict=true;await click(254,"open");await confirm();
    assert.match(await row(254).innerText(),/未开通/);
    assert.equal(new Set(writes.map(w=>w.body.requestId)).size,6);
    await get("#premium-account").selectOption("3");await row(56).waitFor();
    assert.ok(await get("#premium-table button:enabled").count()>0);
    assert.doesNotMatch(await get("#premium-notice").innerText(),/选角/);
    await click(56,"open"); await confirm();
    assert.equal(writes.at(-1).key,"characters/3/premium");
    assert.deepEqual(errors,[]);
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL,headless:true});
    try{await test(await browser.newPage({viewport:{width:1600,height:950}}));console.log("PASS GM premiums table, modal, account, renewal, cancel, close, privilege, conflict and online state");}
    finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
