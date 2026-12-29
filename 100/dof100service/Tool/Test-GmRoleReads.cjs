"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
// 合成两组名册，在拦截的 HTTP 路由内延迟旧响应，验证切人、连续点击和写入后刷新。
const assert=require("node:assert/strict");
const fs=require("node:fs"), path=require("node:path");
const {chromium}=require("playwright");
const root=path.resolve(process.env.GM_TEST_WEBROOT||path.join(__dirname,"../Server/GmWeb"));
async function test(browser){
    const page=await browser.newPage({viewport:{width:1500,height:930},serviceWorkers:"block"});
    page.setDefaultTimeout(5000);
    const errors=[],reads=[],writes=[],waiting=new Map();
    const count=key=>reads.filter(k=>k===key).length;
    function hold(key){
        let start, release;
        const started=new Promise((resolve,reject)=>{
            const timer=setTimeout(()=>reject(Error("没有读取 "+key)),5000);
            start=()=>{clearTimeout(timer);resolve()};
        });
        const gate=new Promise(resolve=>release=resolve);
        waiting.set(key,()=>{start();return gate});
        return {started,release};
    }
    const accounts=[1,2].map(accountId=>({accountId,uid:String(accountId),accountName:"账号"+accountId}));
    const characters=accounts.map((a,i)=>({...a,id:i+1,level:100,online:false,classId:0,rev:1,revision:"1",name:"玩家"+(i+1),cid:String(i+91)}));
    const capabilities=["character.wedding.view","character.wedding.edit","adventure.mercenary","give.weiyang","account.premium","raid.quotas-reset"];
    const replies={
        setup:{configured:true,launcherManaged:true},
        status:{configured:true,gmApi:"ready",nativeEditing:true,serverRunning:true,databaseAvailable:true,onlineAdminReady:true,onlineMailReady:true},
        capabilities:{items:capabilities.map(key=>({key,implemented:true}))},roster:{accounts,characters},accounts,characters,
        "resource-progress":{state:"idle"},"item-labels":{},equipment:{items:[],total:0},"stackable-types":[],
        "items/91":{name:"讨伐奖励"},
        "weiyang/catalog":{maximumCount:9,compasses:[{floor:1,item:17,name:"远古司南"}],
            floors:[{floor:1,oddPowerRequire:3,optionCount:8,generation:true}],
            odds:[{kind:"real",rarityName:"史诗",name:"辟邪玉",item:21,colors:["real","real"],sealable:true,options:2}],
            oddOptions:[{name:"all attack bonus",kind:"real",color:"real",minimum:1,maximum:10,id:123}]}
    };
    for(const role of characters){
        const id=role.id,key="characters/"+id+"/",base={accountId:id,characterId:id,revision:"1",editable:true};
        replies[key+"progress"]={level:100,revision:"1"};
        replies[key+"mail"]=replies[key+"inventory"]=[];
        replies[key+"mercenary"]={...base,roles:[{id:1,characterId:role.cid,job:0,experience:100}],capsules:1,
            runs:[{region:1,dungeon:2,members:[1],rewardItem:91,bonusItem:91,rewardCount:1,bonusCount:5}],parties:[]};
        replies[key+"wedding"]={...base,stateLabel:"已结婚",partnerName:"伴侣"+id,lovePoints:id,maxLovePoints:100};
        replies[key+"premiums"]={...base,now:1800000000,types:[{type:56,implemented:true,until:0}]};
        replies[key+"dungeon-quotas"]={...base,updatedAt:"2026-12-01T00:00:00Z",day:"2026-12-01",week:"2026-11-26",
            quotas:[{name:"攻坚",key:"raid:1",category:"raid",scope:"role",dailyLimit:1,dailyUsed:1},
                {name:"周常",key:"weekly:1",category:"weekly",scope:"account",activeRun:true}]};
        replies[key+"save-values"]={...base,groups:[{key:"wallet",title:"钱包",scope:"角色",fields:[
            {key:"wallet:mileage",label:"积分",type:"int",min:0,max:100000,value:id}]},
            {key:"other",title:"其他",scope:"账号",fields:[]}],tables:[{name:"items",rows:500}]};
        replies[key+"save-table"]={total:500,columns:[{name:"value"}],
            rows:Array.from({length:500},(_,n)=>({id:String(n+1),cells:[id+"-"+n]}))};
    }
    page.on("pageerror",e=>{console.error(e);errors.push(e.message)});
    await page.route("**/*",async route=>{
        const req=route.request(),url=new URL(req.url());
        if(url.origin!=="http://127.0.0.1")return route.abort();
        if(!url.pathname.startsWith("/api/")){
            const file=path.resolve(root,url.pathname.slice(1)||"index.html");
            return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
        }
        const key=url.pathname.slice(5);
        if(req.method()!=="GET"){
            const payload=req.postDataJSON();
            writes.push({key,payload});
            if(key.endsWith("/wedding"))replies[key].lovePoints=payload.lovePoints;
            return route.fulfill({json:key.endsWith("weiyang-mail")?{queued:true,status:"Queued"}:{success:true,message:"模拟已保存"}});
        }
        reads.push(key);
        if(waiting.has(key))await waiting.get(key)();
        return replies[key]?route.fulfill({json:replies[key]}):route.fulfill({status:404,json:{error:"测试未配置"}});
    });
    const loc=selector=>page.locator(selector);
    const go=key=>page.evaluate(k=>GmNavigation.routes.get(k).click(),key);
    const role=id=>page.evaluate(id=>DNF100GMContext.selectCharacter(id),id);
    const enterTwice=key=>page.evaluate(k=>{const target=GmNavigation.routes.get(k);target.click();target.click()},key);
    await page.goto("http://127.0.0.1/");
    await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===1);
    const reward=hold("items/91");
    await enterTwice("mercenary");
    await loc("#mercenary-roles").filter({hasText:"玩家1"}).waitFor({state:"attached"});
    await reward.started;
    assert.equal(count("characters/1/mercenary"),1);
    assert.equal(count("items/91"),1);
    await role(2);
    await loc("#mercenary-roles").filter({hasText:"玩家2"}).waitFor({state:"attached"});
    reward.release();
    await loc("#mercenary-runs").filter({hasText:"讨伐奖励 × 5"}).waitFor({state:"attached"});
    assert.equal(count("items/91"),1);
    const old=hold("characters/2/wedding");
    await enterTwice("wedding");
    await old.started;
    await role(1);
    await loc("#wedding-partner").filter({hasText:"伴侣1"}).waitFor({state:"attached"});
    const oldDone=page.waitForResponse(r=>r.url().endsWith("/characters/2/wedding"));
    old.release();await oldDone;
    assert.equal(count("characters/2/wedding"),1);
    await loc("#wedding-love-points").fill("15");
    await loc("#wedding-love-form").evaluate(form=>form.requestSubmit());
    await loc("#wedding-status").filter({hasText:"已保存"}).waitFor();
    assert.equal(writes.at(-1).key,"characters/1/wedding");
    await enterTwice("raid-progress");
    await loc('[data-quota-key="raid:1"]').waitFor();
    assert.equal(count("characters/1/dungeon-quotas"),1);
    assert.equal(await loc('[data-quota-key="weekly:1"]').isDisabled(),true);
    assert.equal(await loc('[data-quota-reset="all"]').isDisabled(),true);
    await loc('[data-quota-key="raid:1"]').click();
    await answerConfirm(page);
    await page.waitForFunction(()=>document.querySelector('[data-quota-key="raid:1"]:enabled'));
    assert.equal(count("characters/1/dungeon-quotas"),2);
    assert.deepEqual(writes.at(-1).payload.keys,["raid:1"]);
    await enterTwice("save-values");
    await loc(".sv-field input").waitFor();
    assert.equal(count("characters/1/save-values"),1);
    await loc(".sv-field input").fill("-1");
    await loc('#sv-groups [data-key="other"]').click();
    assert.equal(await loc("#sv-save").isDisabled(),true);
    await loc("#sv-undo").click();
    await loc('#sv-groups [data-key="@tables"]').click();
    await loc(".sv-table").waitFor();
    await loc(".sv-table .vxe-body--row").nth(20).waitFor();
    assert.equal(await loc(".sv-table .vxe-body--row").count(),21);
    const first=loc(".sv-table input").first();
    await first.fill("保留草稿");
    await loc("#sv-fields .gm-ui-pager button").last().click();
    await page.waitForFunction(()=>document.querySelector(".sv-table input")?.value==="1-20");
    assert.equal(await first.inputValue(),"1-20");
    await loc("#sv-fields .gm-ui-pager button").first().click();
    await page.waitForFunction(()=>document.querySelector(".sv-table input")?.value==="保留草稿");
    assert.equal(await first.inputValue(),"保留草稿");
    await role(2);
    await page.waitForFunction(()=>document.querySelector(".sv-table input")?.value==="2-0");
    assert.equal(count("characters/1/save-table"),1);
    await enterTwice("premiums");
    await loc("#premium-table tbody tr").waitFor();
    assert.equal(count("characters/2/premiums"),1);
    await enterTwice("weiyang");
    await loc('#wy-preview h3').waitFor();
    assert.equal(count("weiyang/catalog"),1);
    await loc('[data-wy-kind="real"]').click();
    assert.equal(await loc("#wy-options select").count(),2);
    await loc("#wy-send").click();
    await answerConfirm(page);
    await loc(".gm-feedback").filter({hasText:"等待投递"}).waitFor();
    assert.equal(writes.at(-1).key,"characters/2/weiyang-mail");
    assert.equal(writes.at(-1).payload.item.oddOptions.length,2);
    const catalog=hold("weiyang/catalog");
    await loc("#wy-reload").click();
    await catalog.started;
    assert.equal(await loc("#wy-send").isDisabled(),true);
    assert.equal(await loc("#wy-item option").count(),0);
    replies["weiyang/catalog"].directOnly=true;
    catalog.release();
    await loc("#wy-preview h3").waitFor();
    assert.equal(await loc("#wy-route").inputValue(),"direct");
    assert.equal(await loc('[data-wy-kind="real"]').isDisabled(),true);
    await loc("#wy-send").click();
    await answerConfirm(page);
    await page.waitForFunction(()=>!document.getElementById("wy-send").disabled);
    assert.equal(writes.at(-1).key,"characters/2/weiyang");
    assert.equal(writes.at(-1).payload.item.item,17);
    assert.equal(writes.at(-1).payload.revision,"1");
    assert.deepEqual(errors,[]);
    await page.close();
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try{await test(browser); console.log("角色页请求合并、切人、存档分页与未央发放回执校验通过");}
    finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
