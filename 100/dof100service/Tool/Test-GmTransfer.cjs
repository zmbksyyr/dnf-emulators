"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
// Browser-only contract test. No live account, database or game client.
const assert = require("node:assert/strict");
const fs = require("node:fs"), path = require("node:path");
const {chromium} = require("playwright");
const root = path.resolve(__dirname, "../Server/GmWeb");

async function check(browser) {
    const page = await browser.newPage({viewport:{width:1366,height:768}, serviceWorkers:"block"});
    page.setDefaultTimeout(5000);
    const errors = [], requests = [], reads = [];
    page.on("pageerror", error => { errors.push(error.message); console.error(error); });
    const shot = name => process.env.GM_SHOTS && page.screenshot({path:path.join(process.env.GM_SHOTS,name+".png"),animations:"disabled"});
    const account = {accountName:"alpha",accountId:1,uid:"9223372036854775806"};
    const role = {...account,id:7,name:"风行",classId:0,level:80,revision:"9007199254740995",gold:1,cera:2,experience:3};
    const roster = {accounts:[account],characters:[role,{...role,id:8,name:"林间"}]};
    const personal = ["profile","skills","quests","wallet","gear","bag","storage","avatar","pet","mail","dungeon","extra"];
    const preview = {groups:[...personal,"vault"],roles:[
        {name:"星空",job:"圣职者（男）",level:99,items:80,special:13},
        {name:"星夜",job:"鬼剑士（男）",level:60,items:31,special:9}
    ]};
    const pack = Buffer.from([0,255,64,99,20,7]);
    const data = {
        setup:{configured:true,launcherManaged:true},
        status:{configured:true,serverRunning:true,databaseAvailable:true,nativeEditing:true,onlineAdminReady:true,onlineMailReady:true},
        capabilities:{items:[]}, roster, "resource-progress":{state:"idle"}, "item-labels":{}
    };
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url()),key=url.pathname.slice(5);
        if(url.origin!=="http://127.0.0.1")return route.abort();
        if(req.method()==="POST"){
            const body=req.postDataJSON();
            requests.push({key,body,header:req.headers()["x-gm-request"]});
            let json={message:"已保存"};
            if(key==="transfer/export")json={count:1,data:pack.toString("base64")};
            if(key==="transfer/preview")json=preview;
            if(key==="transfer/import"){
                json.characterId=body.local;
                if(body.mode==="new"&&body.groups.includes("profile")){
                    roster.characters.push({...role,id:27,name:"新角色"});
                    json.characterId=27;
                }
            }
            return route.fulfill({json});
        }
        if(url.pathname.startsWith("/api/")){
            reads.push(key);
            return route.fulfill({json:data[key]??(/\/(inventory|mail)$/.test(key)?[]:{})});
        }
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
    });
    const loc=s=>page.locator(s), click=s=>loc(s).click(), tab=action=>click("#gm-transfer [data-action="+action+"]");
    const selected=()=>loc("#gm-transfer .tr-groups input:checked").evaluateAll(list=>list.map(el=>el.value));
    const run=async()=>{
        await click("#transfer-run");
        await answerConfirm(page);
        await loc("#gm-transfer").waitFor({state:"hidden"});
    };
    const load=async()=>{
        await loc("#transfer-file").setInputFiles({name:"sample.gm100",mimeType:"application/octet-stream",buffer:pack});
        await loc("#transfer-run:enabled").waitFor();
    };
    const openTransfer=async()=>{
        await click(".vb-more button");
        await page.getByRole("menuitem",{name:"角色备份",exact:true}).click();
    };
    await page.goto("http://127.0.0.1/");
    await loc("#workspace .gm-target-role.active").waitFor();
    await openTransfer();
    assert.deepEqual(await selected(),personal);
    await click('[data-pick="reverse"]');
    assert.deepEqual(await selected(),[]);
    await click('[data-pick="all"]');
    const download=page.waitForEvent("download");
    await click("#transfer-run");
    assert.deepEqual(fs.readFileSync(await(await download).path()),pack);
    assert.deepEqual(requests.at(-1).body,{account:"alpha",local:7,groups:personal});
    await tab("import");
    await load();
    assert.deepEqual(await selected(),personal);
    assert.equal(await loc("#transfer-mode").inputValue(),"overwrite");
    await shot("transfer");
    await run();
    assert.deepEqual(requests.at(-1).body,{account:"alpha",local:7,revision:role.revision,mode:"overwrite",
        index:0,groups:personal,data:pack.toString("base64")});
    await loc(".gm-target-role").last().click({button:"right"});
    await loc("#gm-target-menu").getByText("导入 / 覆盖该角色").click();
    await load();
    await click('[data-pick="none"]');
    await click('[value="avatar"][type=checkbox]');
    await run();
    assert.equal(requests.at(-1).body.local,8);
    assert.deepEqual(requests.at(-1).body.groups,["avatar"]);
    await loc(".gm-target-account").click({button:"right"});
    await loc("#gm-target-menu").getByText("导入为新角色").click();
    await load();
    assert.equal(await loc("#transfer-source").inputValue(),"-1");
    await run();
    assert.equal(requests.at(-1).body.index,-1);
    assert.equal(requests.at(-1).body.mode,"new");
    assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter().id),27);
    await openTransfer();
    await tab("import");
    await load();
    await click('[data-pick="none"]');
    await click('#transfer-shared [value="vault"]');
    await run();
    assert.equal(requests.at(-1).body.local,0);
    assert.deepEqual(requests.at(-1).body.groups,["vault"]);
    for(const action of ["clone","password"]){
        await openTransfer();
        await tab(action);
        if(action==="clone")await loc("#transfer-new-account").fill("other");
        const sample="sample-"+action;
        await loc("#transfer-password").fill(sample);
        await loc("#transfer-repeat").fill(sample);
        await run();
        assert.equal(requests.at(-1).key,"transfer/"+action);
        assert.equal(await loc("#transfer-password").inputValue(),"");
        assert.equal(await loc("#transfer-repeat").inputValue(),"");
        assert(!(await loc("#gm-log").innerText()).includes(sample));
    }
    assert(requests.every(entry=>entry.header==="1"));
    const persisted = await page.evaluate(()=>JSON.stringify([localStorage,sessionStorage,GmOperationActivity.history()]));
    for (const value of ["sample-password","sample-clone",pack.toString("base64")])
        assert(!persisted.includes(value), "credentials and archives must not be retained in browser storage or logs");
    // Performance check: many characters, unchanged poll, then an incremental rename.
    const start=Date.now(), before=reads.length;
    const extras=Array.from({length:500},(_,i)=>({...role,id:100+i,name:"测试"+i}));
    roster.characters.push(...extras);
    await page.evaluate(()=>GmTargets.refresh());
    await page.waitForFunction(()=>document.querySelectorAll(".gm-target-role").length===503);
    const elapsed=Date.now()-start;
    await page.evaluate(()=>{
        window.firstRole=document.querySelector(".gm-target-role");
        document.querySelector("#gm-target-roles").scrollTop=190;
    });
    extras.at(-1).name="改名测试";
    await page.evaluate(()=>GmTargets.refresh());
    await page.waitForFunction(()=>document.querySelector("#gm-target-roles li:last-child").textContent.includes("改名测试"));
    assert(await page.evaluate(()=>window.firstRole===document.querySelector(".gm-target-role") &&
        document.querySelector("#gm-target-roles").scrollTop===190));
    const details=reads.slice(before).filter(key=>key.endsWith("/progress"));
    assert.equal(details.length,0);
    assert.deepEqual(errors,[]);
    console.log("GM transfer: download, preview, single overwrite, selective import, account import, shared data, clone, password passed.");
    await page.evaluate(()=>GmNavigation.routes.get("overview").click());
    await page.waitForFunction(()=>document.querySelectorAll(".wb-roles button[aria-pressed]").length===12);
    await page.locator(".wb-roles .gm-ui-pager button").last().click();
    await page.locator(".wb-roles").getByText("测试12",{exact:true}).waitFor();
    await page.evaluate(()=>GmNavigation.routes.get("account-manager").click());
    await page.locator("#am-list .gm-ui-pager button").last().click();
    assert.equal(await page.locator("#am-list .am-player").count(),12);
    assert.equal(await page.locator("#am-list").evaluate(el=>el.style.getPropertyValue("--gm-row-offset")),"12");
    await page.locator("#am-list").dispatchEvent("gm:locate-account");
    await page.locator("#am-list tr.is-selected").waitFor();
    assert.deepEqual(errors,[]);
    console.log("Synthetic 503-character roster rendered in "+elapsed+" ms (intercepted); no extra progress requests, stable rows and scroll.");
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try{await check(browser)}finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
