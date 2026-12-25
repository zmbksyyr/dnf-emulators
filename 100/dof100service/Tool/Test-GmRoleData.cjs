"use strict";
// Mock every request. These tests must not contact a live GM service.
const assert=require("node:assert/strict"), fs=require("node:fs"), path=require("node:path");
const {chromium}=require("playwright");

async function check(browser) {
    const root=path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname,"../Server/GmWeb"));
    const page=await browser.newPage({serviceWorkers:"block",viewport:{width:1440,height:900}});
    const errors=[],reads=[];
    page.setDefaultTimeout(4500);
    page.on("pageerror",error=>errors.push(error.message));
    const account={accountId:1,accountName:"测试",uid:"1"};
    const roster={accounts:[account],characters:[7,8].map(id=>({...account,id,cid:String(id),
        name:"角色"+id,level:100,gold:0,cera:0,revision:"1",classId:0}))};
    const data={roster,setup:{configured:true,launcherManaged:true},capabilities:{items:[{key:"character.reset-skills",implemented:true}]},
        status:{configured:true,gmApi:"ready",nativeEditing:true,serverRunning:true,databaseAvailable:true,onlineAdminReady:true,onlineMailReady:true},
        "resource-progress":{state:"complete"}};
    await page.route("**/*",route=>{
        const req=route.request(), url=new URL(req.url());
        if (url.origin!=="http://gm.test" || req.method()!=="GET") return route.abort();
        if (!url.pathname.startsWith("/api/")) {
            const file=path.resolve(root,url.pathname.slice(1)||"index.html");
            return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
        }
        const key=url.pathname.slice(5);
        const [,id,kind]=key.match(/^characters\/(\d+)\/(inventory|mail|progress)$/)||[];
        if (id) reads.push(id+"/"+kind);
        const json=kind==="mail"?[{id,known:true,count:1,itemId:100,itemName:"信件"+id}]:
            kind==="inventory"?[{listType:3,slot:12,itemId:101,name:"佩剑"+id,equipment:true,count:1}]:
            kind==="progress"?{remainingSp:Number(id)}:data[key]||{};
        return route.fulfill({json});
    });
    const go=tab=>page.locator('.tool-navigation [data-tab="'+tab+'"]').click();
    const select=id=>page.evaluate(id=>DNF100GMContext.selectCharacter(id),id);
    await page.goto("http://gm.test/#inventory");
    assert.equal(new URL(page.url()).hash,"#overview");
    await page.locator(".sim-equipped").getByText("佩剑7").waitFor();
    await page.waitForFunction(()=>document.querySelector('.arad-metric[data-progress-action=set-sp] strong').textContent==="7");
    assert.deepEqual(reads.sort(),["7/inventory","7/progress"]);
    assert.equal(await page.locator('.arad-metric[data-tone=exp]').isDisabled(),true);
    assert.equal(await page.locator('.arad-metric[data-tone=gold]').isEnabled(),true);
    assert.equal(await page.locator("#inventory-grid .inventory-tile").count(),1);
    await page.click("[data-inventory-view=grid]");
    await page.locator("#inventory-grid").getByText("佩剑7").waitFor();
    assert.equal(reads.length,2);
    await go("mail");
    await page.locator("#mail-records").getByText("信件7").waitFor();
    await select(8);
    await page.locator("#mail-records").getByText("信件8").waitFor();
    assert.deepEqual(reads.slice(2),["7/mail","8/mail"]);
    await go("overview");
    await page.locator("#inventory-grid").getByText("佩剑8").waitFor();
    await page.click("[data-inventory-view=list]");
    await page.locator("#inventory-grid.is-list").getByText("佩剑8").waitFor();
    await page.click("[data-inventory-view=simulation]");
    await page.locator(".sim-equipped").getByText("佩剑8").waitFor();
    await page.waitForFunction(()=>document.querySelector('.arad-metric[data-progress-action=set-sp] strong').textContent==="8");
    assert.deepEqual(reads.slice(4).sort(),["8/inventory","8/progress"]);
    const reset=page.locator('.progression-actions [data-progress-action="reset-skills"]');
    await reset.click();
    await page.locator("#progression-status").filter({hasText:"未开放离线洗点"}).waitFor();
    assert.equal(await page.locator("#progression-submit").isDisabled(),true);
    await page.keyboard.press("Escape");
    data.status.offlineProgression=true;
    await page.evaluate(()=>refresh());
    assert.equal(await page.locator('.arad-metric[data-tone=exp]').isEnabled(),true);
    await reset.click();
    await page.locator("#progression-submit:enabled").waitFor();
    await page.keyboard.press("Escape");
    delete data.status.offlineProgression;
    roster.characters[1].online=true;
    await page.evaluate(()=>refresh());
    assert.equal(await page.locator('.arad-metric[data-tone=exp]').isEnabled(),true);
    roster.characters.pop();
    await page.evaluate(async()=>{await refresh(); await refresh();});
    assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter()),null);
    assert.equal(await page.locator("#tool-character").inputValue(),"");
    assert.deepEqual(errors,[]);
    console.log("GM role data: lazy reads, overview simulation, grid & list, role switch + missing target PASS.");
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(error=>{console.error(error);process.exitCode=1;});
