'use strict';
const {answerConfirm} = require('./GmConfirm.cjs');
// 只使用被拦截的本地资源和合成名册，所有请求都由本测试应答。
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const {chromium} = require("playwright");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname,"../Server/GmWeb"));
const accounts = Array.from({length:13},(_,index)=>({
    accountId:index+1, accountName:index?"空账号"+index:"冒险家", cera:1200, assetRevision:"13",
    uid:index ? "114"+index : "9007199254740993",
}));
const characters = ["风行者","剑客"].map((name,i)=>({
    ...accounts[0],id:i+7, cid:i?"8124":"9223372036854775807", name, level:100, classId:1,
    online:!i,revision:"12",experience:50,coin:50,gold:10000,
}));
const guilds = Array.from({length:12},(_,i)=>({
    guildId:i+1, name:i?"风之谷"+i:"月光", memberCount:1, grade:2, level:3, masterName:i?"会长"+i:"风行者",
}));
function guild(id) {
    const person = {characterId:id===1?7:100+id, name:guilds[id-1].masterName, accountId:1, level:100,
        rank:0,adventureLevel:3,trainerStates:id===1 ? [2,3,0,0,2,...Array(11).fill(3)] : [2,3,2,...Array(13).fill(0)],
        contribution:1,weeklyContribution:0,monthlyContribution:0};
    const members = id===1 ? [person,{...person,characterId:8,name:"剑客",trainerStates:[2,...Array(15).fill(0)]}] : [person];
    return {...guilds[id-1],members,memberCount:members.length,todayExperience:10, storageCapacity:24, runningUpgrades:0, experience:100, maximumExperience:99999,
        attendanceFunds:0, publicFunds:50, guildPoints:500, guildCrystal:10, maximumCrystal:200,
        ranking:{currentTotal:1,currentRank:2,lastTotal:0,lastRank:0,previousRank:0,
            items:[{name:"贡献",current:null,last:0,maximum:100,actual:1}]},
        npcs:[{npcId:400001064,level:id===1?4:2,maxLevel:4,isContract:true,contractEndUnix:Math.floor(Date.now()/1000)+3600}],
        commonBenefits:[],smallGroups:[],hongbaos:[],applicationCount:0,cargoUsed:0};
}
async function check(browser) {
    const page = await browser.newPage({viewport:{width:1440,height:900}, serviceWorkers:'block'});
    const errors=[], reads=[], writes=[], settings={autoJoin:false,blockLeave:false};
    const replies={
        setup:{configured:true,launcherManaged:true},
        status:{configured:true,gmApi:"ready",nativeEditing:true,serverRunning:true,databaseAvailable:true,onlineAdminReady:true,onlineMailReady:true},
        capabilities:{items:[{key:"guild.hall",implemented:true}]}, "resource-progress":{state:"idle"},
        roster:{accounts,characters},accounts,characters,"characters/7/progress":{level:100,revision:'12'},
        "characters/7/inventory":[{revision:"12",accountRevision:"27",count:100,listType:0,itemId:0,category:"金币"}],
        "guild-settings":settings, "item-labels":{},equipment:{items:[],total:0},
    };
    page.setDefaultTimeout(4500);
    page.on("pageerror",e=>{errors.push(e.message);console.error(e)});
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url());
        if(url.origin!=="http://gm.test") return route.abort();
        if(!url.pathname.startsWith("/api/")) {
            const file=path.resolve(root,url.pathname.slice(1)||"index.html");
            return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
        }
        const key=url.pathname.slice(5);
        if (req.method()!=="GET") {
            const body=req.postDataJSON();
            writes.push({key,body});
            if(key==="guild-settings") return route.fulfill({json:Object.assign(settings,body)});
            if(key==="guild-hall") return route.fulfill({json:{hall:{...guild(body.guildId),publicFunds:body.publicFunds}}});
            if(key==="guild-hall/trainer") {
                const hall=guild(body.guildId);
                hall.members.find(member=>member.characterId===body.characterId).trainerStates=body.states;
                return route.fulfill({json:{hall,message:"保存成功"}});
            }
            return route.abort();
        }
        reads.push(key);
        if(key==="guild-hall") {
            const id=Number(url.searchParams.get("guildId")) || (url.searchParams.get("localId")==="7"?1:0);
            return route.fulfill({json:{guilds,selected:id?guild(id):null}});
        }
        return replies[key]?route.fulfill({json:replies[key]}):route.fulfill({status:404,json:{error:"测试未配置此项"}});
    });
    const loc=selector=>page.locator(selector);
    const go=key=>page.evaluate(k=>GmNavigation.routes.get(k).click(),key);
    const count=key=>reads.filter(r=>r===key).length;
    const shot=async name=>{
        if(process.env.GM_SHOTS) await page.screenshot({path:path.join(process.env.GM_SHOTS,name+".png"),animations:"disabled"});
    };
    async function fits(selector) {
        const sizes=await loc(selector).evaluate(el=>[el.scrollWidth,el.clientWidth]);
        assert.ok(sizes[0]<=sizes[1]+1,selector+" 水平溢出 "+sizes.join("/"));
    }
    await page.goto("http://gm.test/");
    await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
    assert.equal(count("guild-settings"),0);
    await go("account-manager");
    await loc("#am-list .vxe-body--row .am-avatar").first().waitFor();
    assert.equal(await loc("#gm-targets").isVisible(),false);
    assert.equal(await loc(".am-entry").count(),10);
    assert.equal(await loc("#am-list .am-player").count(),2);
    assert.match(await loc("#am-list").innerText(),/9007199254740993/);
    await shot("accounts");
    await loc(".am-directory .gm-ui-pager button").last().click();
    assert.equal(await loc(".am-entry .am-no").first().textContent(),"11");
    await loc("#am-search").fill("空账号12");
    assert.equal(await loc(".am-entry").count(),1);
    assert.match(await loc("#am-list").innerText(),/暂无角色/);
    await loc(".am-entry").click({button:"right"});
    assert.match(await loc("#gm-target-menu").innerText(),/修改账号/);
    await page.keyboard.press("Escape");
    await loc("#am-online-only").check();
    assert.equal(await loc(".am-entry").count(),0);
    await loc("#am-search").fill("9223372036854775807");
    assert.equal(await loc(".am-player").count(),1);
    await loc(".am-player").click({button:"right"});
    assert.match(await loc("#gm-target-menu").innerText(),/复制 CID/);
    await page.keyboard.press("Escape");
    await page.getByRole("button",{name:"定位当前角色",exact:true}).click();
    await loc("#am-list .vxe-body--row .am-player").nth(1).waitFor();
    assert.equal(await loc(".am-player").count(),2);
    assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter().id),7);
    await page.setViewportSize({width:320,height:820});
    await fits("#am-list"); await fits(".am-table-wrap"); await shot("accounts-mobile");
    await page.setViewportSize({width:1440,height:900});
    const inventories=count("characters/7/inventory");
    await go("guild-hall");
    await loc("#gh-form").waitFor();
    assert.equal(count("guild-settings"),1);
    assert.equal(count("guild-hall"),1);
    assert.equal(count("characters/7/inventory"),inventories);
    assert.equal(await loc("#gh-title").textContent(),"月光");
    await shot("guild");
    await loc('[data-gh="member"]').click();
    await loc("#gh-members .vxe-body--row").nth(1).waitFor();
    assert.equal(await loc("#gh-members .vxe-body--row").count(),2);
    const slots=loc("#gh-slots select"), checks=loc("#gh-slots .gm-bulk-check");
    const values=()=>slots.evaluateAll(items=>items.map(box=>Number(box.value)));
    const apply=async action=>{
        await loc('#gh-trainer [data-bulk="'+action+'"]').click();
        await answerConfirm(page);
    };
    assert.equal(await checks.count(),16);
    assert.ok(await checks.nth(2).isDisabled(),"未购买不能批量启用");
    await checks.first().check();
    await shot("guild-trainer");
    await apply("on");
    assert.deepEqual(await values(),guild(1).members[0].trainerStates,"超过 12 项时不能部分修改草稿");
    await loc("#gh-member").selectOption("8");
    assert.equal(await loc("#gh-slots :checked.gm-bulk-check").count(),0,"切换成员时必须清空勾选");
    await loc("#gh-trainer [data-bulk=all]").click();
    await apply("on");
    assert.deepEqual(await values(),[3,...Array(15).fill(0)],"只修改已购买且开放的格位");
    await checks.first().check();
    await slots.first().selectOption("0");
    assert.ok(await checks.first().isDisabled());
    assert.equal(await loc("#gh-slots :checked.gm-bulk-check").count(),0);
    assert.equal(writes.length,0,"教官批量操作应只更新草稿");
    await loc('[data-gh="supply"]').click();
    await loc("[data-balance]").filter({hasText:"可用公会硬币"}).waitFor();
    assert.equal(count("characters/7/inventory"),inventories+1);
    await loc("#gh-search").fill("会长11");
    await loc(".gh-entry").click();
    await loc("#gh-title").filter({hasText:"风之谷11"}).waitFor();
    assert.match(await loc("#gh-supply [data-balance]").textContent(),/切换/);
    assert.equal(count("characters/7/inventory"),inventories+1);
    assert.equal(count("guild-settings"),1);
    await loc("#ghs-auto-join").check();
    await page.waitForFunction(()=>!document.getElementById("ghs-block-leave").disabled);
    await loc("#ghs-block-leave").check();
    await page.waitForFunction(()=>!document.getElementById("ghs-block-leave").disabled);
    assert.deepEqual(writes,[{key:"guild-settings",body:{autoJoin:true,guildId:12}},{key:"guild-settings",body:{blockLeave:true}}]);
    await loc('[data-gh="resources"]').click();
    await loc("#gh-funds").fill("60");
    await loc("#gh-save").click();
    await page.waitForFunction(()=>!document.getElementById("gh-save").disabled);
    assert.equal(writes.at(-1).key,"guild-hall");
    assert.equal(writes.at(-1).body.guildId,12);
    assert.equal(writes.at(-1).body.publicFunds,60);
    assert.equal(writes.at(-1).body.expectedPublicFunds,50);
    assert.equal(count("guild-hall"),2);
    await loc('[data-gh="member"]').click();
    assert.ok(await checks.nth(2).isDisabled(),"教官等级不足不得修改原有记录");
    await loc("#gh-trainer [data-bulk=all]").click();
    assert.equal(await loc("#gh-slots :checked.gm-bulk-check").count(),2);
    await apply("off");
    const expectedStates=guild(12).members[0].trainerStates, states=[2,2,...expectedStates.slice(2)];
    assert.deepEqual(await values(),states);
    assert.equal(writes.filter(w=>w.key==="guild-hall/trainer").length,0);
    await loc("#gh-trainer button[type=submit]").click();
    await answerConfirm(page);
    await page.waitForFunction(()=>!document.querySelector("#gh-trainer button[type=submit]").disabled);
    assert.deepEqual(writes.at(-1),{key:"guild-hall/trainer",body:{guildId:12,characterId:112,states,expectedStates}});
    await loc("#gh-search").fill("");
    await page.setViewportSize({width:320,height:820});
    for(const pane of ["resources","ranking","facilities","member","records","supply"]) {
        await loc('[data-gh="'+pane+'"]').click();
        await loc('[data-gh-pane="'+pane+'"]').waitFor();
        await fits("#gh-body");
        if(pane==="member") {
            await loc("#gh-trainer .gm-selection-bar").waitFor();
            await fits("#gh-trainer .gm-selection-bar");
            await fits("#gh-slots");
        }
        if(pane==="resources") await shot("guild-mobile");
    }
    const expired=guild(12);
    expired.npcs[0].contractEndUnix=0;
    await page.evaluate(hall=>document.dispatchEvent(new CustomEvent("dnf100:guild-loaded",{detail:hall})),expired);
    await loc('[data-gh="member"]').click();
    assert.equal(await loc("#gh-slots .gm-bulk-check:enabled").count(),0);
    assert.ok(await loc("#gh-trainer-unlock").isDisabled(),"合约到期应保留已购记录并禁用操作");
    assert.deepEqual(await values(),expired.members[0].trainerStates);
    assert.deepEqual(errors,[]);
    await page.close();
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try {await check(browser);console.log("账号、公会目录和作用域校验通过");}
    finally {await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
