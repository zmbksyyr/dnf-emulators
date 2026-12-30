"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
// All calls are intercepted. No host, account or broadcast is touched.
const {chromium}=require("playwright"), path=require("node:path"), fs=require("node:fs");
const assert=require("node:assert/strict");
const root=path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname,"../Server/GmWeb"));
async function run(browser,width) {
    const page=await browser.newPage({viewport:{width,height:900},serviceWorkers:"block"});
    page.setDefaultTimeout(4000);
    const role={uid:"105",accountId:105,accountName:"星河旅团",name:"长风破晓",classId:0,id:7,cid:"700",level:100,revision:"1",gold:1000,cera:5,online:true};
    const names=["刃影之歌","阿拉德谋略战第二季","像素勇士大创造","飞空艇传说","累计签到","骑士大竞猜","黄金之沙 神秘之瞳","消暑果汁机","累积在线得好礼","地下城采矿大亨","最强大作战","命运的抉择Ⅱ"];
    const activities=names.map((name,i)=>({eventId:300+i,name,defaultName:name,group:i%3?"同期主打活动":"原生站街与签到",mode:"default",
        defaultEnabled:!!(i%4),effectiveEnabled:!!(i%4),description:"本期活动说明",hasCalendarDetail:true,showInCalendar:true,resettable:true,protocolSummary:"N108",pvfSource:"event/test.evt"}));
    const room={tier:0,tierName:"关闭",fatigueBonus:0,tiers:[{tier:0,name:"关闭",summary:"不增加经验"},{tier:1,name:"史诗网吧",summary:"普通地下城打怪经验加成 20%"}],
        accountProgress:{accountId:105,dayKey:"2026-12-29",onlineSeconds:4800,reachedQqStages:2,timePointPeriodProgress:3}};
    const row={id:1,character:7,name:role.name,characterName:role.name,account:role.accountName,dungeonName:"烈焰格拉卡",dungeon:12,difficulty:1,
        elapsedMilliseconds:65700,time:"2026-12-29T02:00:00Z",cleared:"2026-12-29T02:00:00Z",members:[role],kind:"clear"};
    const data={
        setup:{configured:true,launcherManaged:true},capabilities:{items:[]},status:{configured:true,serverRunning:true,gmApi:"ready",databaseAvailable:true,nativeEditing:true,onlineAdminReady:true,onlineMailReady:true},
        roster:{accounts:[role],characters:[role]},"characters/7/progress":{level:100,revision:"1"},"resource-progress":{state:"idle"},"item-labels":{},
        "event-center":{pcRoom:room,activities,revision:"abc",configVersion:3,accountId:105,nowUnix:1798000000},assist:{enabled:true},
        "clears/settings":{broadcast:true,dungeonWhitelist:false,playerWhitelist:false,rules:[]},
        "pickup-announce":{settings:{enabled:true,template:"[{item}]",rewards:[]},logs:[]},"pickup-announce/events":{total:34,items:[row]}
    };
    const errors=[],writes=[],reads=[],confirmations=[];
    let accept=false, failBatch=false, releaseFailure;
    const failure=new Promise(resolve=>{releaseFailure=resolve;});
    page.on("pageerror",e=>errors.push(e.message));
    if(width<500) await page.addInitScript(()=>localStorage.setItem("gm-arad-theme","dark"));
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url());
        if(url.origin!=="http://127.0.0.1")return route.abort();
        if(!url.pathname.startsWith("/api/")){
            const file=path.resolve(root,url.pathname.slice(1)||"index.html");
            return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
        }
        const key=url.pathname.slice(5);
        if(req.method()==="GET"){
            reads.push(key+url.search);
            if(key==="clears"){
                const start=Number(url.searchParams.get("offset")),size=Number(url.searchParams.get("limit"));
                return route.fulfill({json:{total:17,items:Array.from({length:Math.min(size,17-start)},(_,i)=>
                    ({...row,id:start+i+1,name:role.name+(start+i+1)}))}});
            }
            return route.fulfill({json:data[key]||{}});
        }
        const body=req.postDataJSON();
        writes.push({key,body});
        if(key==="event-center/activities"){
            if(failBatch){
                failBatch=false;
                return failure.then(()=>route.fulfill({status:422,json:{error:"模拟活动保存失败"}}));
            }
            for(const item of body.items){
                const target=activities.find(row=>row.eventId===item.eventId);
                Object.assign(target,item,{name:item.customTitle||target.defaultName,
                    effectiveEnabled:item.mode==="on"||item.mode==="scheduled"});
            }
            data["event-center"].revision="rev-"+(++data["event-center"].configVersion);
            return route.fulfill({json:data["event-center"]});
        }
        if(key==="assist")return route.fulfill({json:body});
        if(key==="clears/settings")return route.fulfill({json:{settings:body}});
        return route.abort();
    });
    const loc=s=>page.locator(s).first(), click=s=>loc(s).click();
    const go=key=>page.evaluate(k=>GmNavigation.routes.get(k).click(),key);
    const tab=name=>page.getByRole("tab",{name,exact:true}).click();
    const bulk=action=>loc("#ec-activity-list .gm-bulk-switch [data-bulk="+action+"]");
    const activity=id=>loc('.ev-activities .vxe-body--row[data-event-id="'+id+'"] input.gm-bulk-check');
    const checked=()=>page.locator(".ev-activities input.gm-bulk-check:checked").count();
    async function checkBulk(){
        const search=loc("#ec-search"), next="#ec-activity-list .gm-ui-pager button:last-child";
        const previous="#ec-activity-list .gm-ui-pager button:first-of-type";
        await search.fill("");
        await bulk("page").click();
        assert.equal(await checked(),10);
        await bulk("invert").click();
        assert.equal(await checked(),0);
        await click(next);
        await activity(310).waitFor();
        assert.equal(await checked(),2,"反选范围包括全部筛选页");
        await bulk("clear").click();
        assert.equal(await checked(),0);
        await click(previous);
        await activity(300).check();
        assert.equal(await bulk("page").getAttribute("aria-checked"),"mixed");
        await search.focus();
        const rowColor = id => activity(id).evaluate(box=>getComputedStyle(box.closest("tr")).backgroundColor);
        assert.notEqual(await rowColor(300),await rowColor(302),"勾选后整行高亮");
        assert.notEqual(await rowColor(301),await rowColor(302),"未选行保留隔行色");
        await click(next);
        await activity(310).check();
        await click(previous);
        assert(await activity(300).isChecked());
        const revision=data["event-center"].revision;
        await bulk("on").click();
        confirmations.push(await answerConfirm(page,accept));
        assert.match(confirmations.at(-1),/定时/);
        assert.equal(writes.length,2,"取消批量操作不提交");
        assert(await activity(300).isChecked());
        accept=true;
        failBatch=true;
        await bulk("on").click();
        confirmations.push(await answerConfirm(page,accept));
        await loc(".ev-activities input.gm-bulk-check:disabled").waitFor();
        assert(await bulk("off").isDisabled());
        releaseFailure();
        await loc(".ev-activities input.gm-bulk-check:enabled").waitFor();
        assert(await activity(300).isChecked(),"保存失败保留选择");
        await bulk("on").click();
        confirmations.push(await answerConfirm(page,accept));
        await loc(".ev-activities input.gm-bulk-check:enabled:not(:checked)").waitFor();
        await page.waitForFunction(()=>!document.querySelector(".ev-activities .gm-bulk-check:checked"));
        assert.equal(writes.length,4,"每次批量保存只提交一组活动");
        assert.deepEqual(writes[2],writes[3],"重试沿用当前配置版本和选择");
        assert.equal(writes[3].body.revision,revision);
        assert.equal(writes[3].body.accountId,105);
        assert.equal(writes[3].body.restoreDefaults,false);
        assert.deepEqual(writes[3].body.items.sort((a,b)=>a.eventId-b.eventId),[
            {eventId:300,mode:"on",customTitle:"活动日历",showInCalendar:false},
            {eventId:310,mode:"on",customTitle:null,showInCalendar:true}
        ],"保留日历字段，已生效的定时和默认开启都改为固定开启");
        await bulk("all").click();
        await click(next);
        assert.equal(await checked(),2);
        await search.fill("阿拉德");
        assert.equal(await checked(),1);
        await bulk("off").click();
        confirmations.push(await answerConfirm(page,accept));
        await loc(".ev-activities .ev-toggle[data-enabled=false]:enabled").waitFor();
        assert.deepEqual(writes[4].body.items.map(item=>[item.eventId,item.mode]),[[301,"off"]],"不修改筛选范围外的活动");
        accept=false;
        await activity(301).check();
        await click("#ec-reload");
        await loc(".ev-activities input.gm-bulk-check:enabled:not(:checked)").waitFor();
        assert.equal(await checked(),0,"刷新清除旧选择");
    }
    async function shot(name){
        await page.waitForTimeout(120);
        if(process.env.GM_SHOTS)await page.screenshot({path:path.join(process.env.GM_SHOTS,"gm-"+width+"-"+name+".png"),animations:"disabled"});
        assert(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),name+" overflow");
    }
    try{
        await page.goto("http://127.0.0.1/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        await go("event-center");
        await loc(".ev-activities button").waitFor();
        await shot("events");
        await click("#ec-activity-list .gm-ui-pager button:last-child");
        await activity(310).waitFor();
        assert.equal(await loc(".ev-activities .vxe-body--row[data-event-id]").getAttribute("data-event-id"),"310");
        await loc("#ec-search").fill("刃影");
        await click(".ev-activities .ev-toggle");
        await loc(".ev-activities .ev-toggle[data-enabled=true]").waitFor();
        assert.equal(writes[0].body.items[0].mode,"on");
        assert.equal(writes[0].body.revision,"abc");
        await loc(".ev-activities .ev-actions").getByRole("button",{name:"设置"}).click();
        await loc(".ev-editor select").selectOption("scheduled");
        await loc(".ev-editor input[type=text]").fill("活动日历");
        await loc(".ev-editor .ev-check input").uncheck();
        await shot("edit");
        await click(".gm-ui-drawer[open] footer button:last-child");
        await loc(".ev-editor").waitFor({state:"hidden"});
        assert.equal(writes[1].body.items[0].customTitle,"活动日历");
        assert(writes[1].body.items[0].endUnix>writes[1].body.items[0].startUnix);
        await click("#ec-restore-defaults");
        confirmations.push(await answerConfirm(page,accept));
        await checkBulk();
        await tab("网吧特权");
        await loc("#ec-pcroom-tiers select").selectOption("1");
        await shot("room");
        await go("assist");
        await loc(".ev-assist .ev-toggle:enabled").waitFor();
        await shot("assist");
        await click(".ev-assist .ev-toggle");
        await loc(".ev-assist .ev-toggle[data-enabled=false]").waitFor();
        assert.deepEqual(writes[5],{key:"assist",body:{enabled:false}});
        await go("pickup-announce");
        await shot("pickup");
        await tab("事件查询");
        await click(".pa-filters button[aria-expanded]");
        await loc("[data-pa-rarity='4']").check();
        await loc("#pa-ev-query:enabled").waitFor();
        assert(reads.some(s=>s.includes("rarities=4")));
        await shot("query");
        await click(".pa-pager .gm-ui-pager button:last-child");
        await loc("#pa-ev-query:enabled").waitFor();
        assert(reads.some(s=>s.includes("offset=30")));
        await go("clears");
        const record=loc(".gm-clear-grid .vxe-body--row"), pageSize=page.locator(".gm-clear-grid .vxe-body--row");
        await loc(".gm-clear-grid .gm-status").waitFor();
        const count=await pageSize.count();
        assert(count>0 && count<17);
        const checkedRecord=record.getByRole("checkbox");
        await checkedRecord.check();
        assert(await loc(".gm-clears .danger").isEnabled());
        await click(".gm-clears .gm-ui-pager button:last-child");
        await loc('.gm-clear-grid input[aria-label="选择 '+role.name+(count+1)+' 的记录"]').waitFor();
        assert.equal(await record.locator(".col--seq").innerText(),String(count+1));
        await click(".gm-clears .gm-ui-pager button:first-of-type");
        await loc('.gm-clear-grid input[aria-label="选择 '+role.name+'1 的记录"]').waitFor();
        assert(await checkedRecord.isChecked(),"翻页后保留已选记录");
        await checkedRecord.uncheck();
        assert(await loc(".gm-clears .danger").isDisabled());
        assert.equal(await record.locator(".gm-clear-actions button").count(),2);
        await shot("clears");
        await tab("播报与名单");
        await click(".ev-rules summary");
        await shot("rules");
        await click(".ev-broadcast button");
        await loc(".ev-broadcast .gm-status[data-tone=muted]").waitFor();
        assert.equal(writes[6].body.broadcast,false);
        assert.equal(writes.length,7);
        assert.deepEqual(errors,[]);
        console.log("GM event controls PASS",width);
    }catch(error){ console.error(width,errors,writes,await page.locator("[data-panel]:visible").first().innerText().catch(()=>""));throw error;}
    finally {await page.close();}
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try{await Promise.all([1440,390].map(width=>run(browser,width)));}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
