"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
// 邮件多选删除、装备职业筛选、隔行变色与当前行、修改账号。所有接口都被拦截，不碰真实存档。
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("playwright");
const root=path.resolve(__dirname,"../Server/GmWeb");

async function check(browser){
    const page=await browser.newPage({viewport:{width:1500,height:900},serviceWorkers:"block"});
    page.setDefaultTimeout(5000);
    const errors=[],reads=[],writes=[];
    page.on("pageerror",error=>errors.push(error.message));
    const account={accountId:1,uid:"9007199254740993",accountName:"player01"},solo={accountId:2,uid:"2",accountName:"local"};
    const role={id:7,...account,name:"甲",classId:9,level:100,revision:"12",gold:0,cera:0,online:false};
    const mail=(id,extra={})=>({id:String(id),revision:"12",itemId:1000+id,itemName:"物品"+id,count:1,gold:0,createdAt:1700000000,
        claimed:false,cancelled:false,read:false,deleted:false,saved:false,expired:false,known:true,deletable:true,refusal:null,...extra});
    let mails=[...Array.from({length:30},(_,i)=>mail(i+1)),mail(31,{claimed:true}),mail(32,{saved:true,deletable:false,refusal:"已收藏"})];
    const item=(id,jobLabel)=>({id,name:"深渊之鳞 "+id,level:100,rarity:4,type:"coat",jobLabel,path:""});
    const data={
        status:{configured:true,serverRunning:true,databaseAvailable:true,gmApi:"ready",nativeEditing:true,onlineAdminReady:true,onlineMailReady:true},
        capabilities:{items:["mail.delete","give.search","give.browse"].map(key=>({key,implemented:true}))},
        roster:{accounts:[account,solo],characters:[role]},"resource-progress":{state:"idle"},"item-labels":{},"characters/7/progress":{level:100,revision:"12"},
        stackables:{total:0,items:[]}
    };
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url()),key=url.pathname.slice(5);
        if(url.origin!=="http://127.0.0.1")return route.abort();
        if(req.method()==="POST"){
            const body=req.postDataJSON();writes.push({key,body});
            if(key.endsWith("delete-mail")){mails=mails.map(row=>body.mailIds.includes(row.id)?{...row,deleted:true,deletable:false}:row);}
            if(key==="transfer/rename")account.accountName=role.accountName=body.target;
            return route.fulfill({json:{success:true,message:"已完成",status:"Granted"}});
        }
        if(url.pathname.startsWith("/api/")){
            reads.push(key+url.search);
            if(key==="characters/7/mail")return route.fulfill({json:mails});
            if(key==="equipment"){
                const none=url.searchParams.get("q")==="深渊之灵";
                return route.fulfill({json:none?{total:0,items:[]}:{total:6,items:Array.from({length:6},(_,i)=>item(i+1,"黑暗武士"))}});
            }
            if(key==="server-items")return route.fulfill({json:[{id:9,name:"别的职业",kind:"equipment",type:"[coat]",jobLabel:"圣职者"}]});
            return route.fulfill({json:data[key]??(/inventory$/.test(key)?[]:{})});
        }
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
    });
    const loc=s=>page.locator(s),click=s=>loc(s).click();
    const shot=async name=>{if(process.env.GM_SHOTS)await page.screenshot({path:path.join(process.env.GM_SHOTS,name+".png"),animations:"disabled"});};
    const color=s=>loc(s).evaluate(node=>getComputedStyle(node).backgroundColor);
    await page.goto("http://127.0.0.1/");
    await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
    await loc("#workspace > #gm-targets").waitFor();

    // 离线角色也能批量删除。身份来自本次角色列表，邮件版本由邮箱接口返回。
    const onlineMails=mails;
    mails=Array.from({length:70},(_,i)=>mail(i+101,{revision:"11",deleted:i>=12,deletable:i<12}));
    assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter().online),false);
    await loc('.gm-target-role.active').click({button:'right'});
    await loc('#gm-target-menu').getByText('邮件管理',{exact:true}).click();
    await page.waitForFunction(()=>document.querySelector("#mail-total-count").textContent==="12");
    await click(".mail-select-label");
    assert.match(await loc("#mail-selection").textContent(),/已选 12 封/);
    assert.equal(await loc("#mail-delete-selected").isEnabled(),true);
    await click('[data-mail-filter="deleted"]');
    assert.match(await loc("#mail-selection").textContent(),/共 58 封/);
    assert.equal(await loc("#mail-select-all").isDisabled(),true);
    await click('[data-mail-filter="all"]');
    await click("#mail-select-all");
    await click("#mail-delete-selected");
    await click("#mail-delete-confirm");
    await page.waitForFunction(()=>document.querySelector("#mail-total-count").textContent==="0"&&!DNF100GMContext.getStatus().busy);
    assert.equal(writes.length,1);
    assert.equal(writes[0].key,"characters/7/delete-mail");
    assert.equal(writes[0].body.revision,"11");
    assert.deepEqual(writes[0].body.mailIds,Array.from({length:12},(_,i)=>String(i+101)));
    // 一封正在变化的邮件足以阻止整批提交。刷新保留仍可选择的 ID。
    mails=Array.from({length:70},(_,i)=>mail(i+1,i===69?{deletable:false,refusal:"邮件状态已变化"}:{}));
    await click("#mail-refresh");
    await page.waitForFunction(()=>document.querySelector("#mail-total-count").textContent==="70");
    await click("#mail-select-all");
    await click("#mail-next");
    assert.match(await loc("#mail-selection").textContent(),/已选 70 封/);
    assert.equal(await loc("#mail-records input:not(:checked)").count(),0);
    assert.equal(await loc("#mail-delete-selected").isDisabled(),true);
    assert.match(await loc("#mail-selection").textContent(),/邮件状态已变化/);
    assert.equal(writes.length,1);
    role.online=true;
    mails=onlineMails;
    await page.locator('.vb-bar').getByRole('button',{name:'刷新',exact:true}).click();
    await page.waitForFunction(()=>DNF100GMContext.getCharacter()?.online===true);
    await page.waitForFunction(()=>document.querySelector("#mail-total-count").textContent==="32");
    assert.match(await loc("#mail-selection").textContent(),/已选 31 封/);
    assert.equal(await loc("#mail-delete-selected").isEnabled(),true);
    // 邮件：跨页全选、整行点选、未领取的明确提示、一次请求提交整批。
    await page.waitForFunction(()=>!document.querySelector("#mail-select-all").disabled);
    await click('[data-mail-filter="pending"]');
    assert.equal(await loc("#mail-records input:enabled").count()>0,true);
    await click("#mail-records tbody tr:nth-child(2) .mail-ordinal");
    await click("#mail-records tbody tr:nth-child(3) input");
    assert.match(await loc("#mail-selection").textContent(),/已选 2 封/);
    assert.equal(await loc("#mail-records .mail-row-selected").count(),2);
    assert.equal(await loc("#mail-select-all").evaluate(node=>node.indeterminate),true);
    assert.notEqual(await color("#mail-records tbody tr:nth-child(2)"),await color("#mail-records tbody tr:nth-child(4)"));
    await page.mouse.move(2,2);
    await shot("mail-two");
    await click("#mail-next");
    assert.match(await loc("#mail-selection").textContent(),/已选 2 封/,"翻页保留选择");
    await click("#mail-select-all");
    assert.match(await loc("#mail-selection").textContent(),/已选 30 封/,"全选包含其他页，跳过已收藏");
    await click("#mail-delete-selected");
    assert.match(await loc("#mail-delete-description").textContent(),/30 封邮件.*30 封还没领取.*作废/);
    await shot("mail-confirm");
    await click("#mail-delete-confirm");
    await page.waitForFunction(()=>/共 1 封/.test(document.querySelector("#mail-selection").textContent)); // 只剩已收藏的那封
    assert.equal(writes.length,2);
    assert.equal(writes[1].key,"characters/7/delete-mail");
    const removal=writes[1].body;
    assert.equal(removal.mailIds.length,30);assert.equal(removal.revision,"12");
    assert.equal(new Set(removal.mailIds).size,30);

    // 装备：换职业立刻重新搜索；没有结果就显示没有，不再混入别的职业。
    await loc('.vb-navigation').getByRole('menuitem',{name:'物品发送',exact:true}).click();
    await loc('[data-panel="stackables"]').waitFor();
    await click('#send-filter');
    await loc("#send-equipment").check();
    const settled=()=>loc("#stack-results:not([aria-busy]) tr[data-kind=equipment]").first().waitFor();
    await settled();
    const before=reads.length;
    await loc("#send-job").selectOption({label:"黑暗武士"});
    await settled();
    assert(reads.slice(before).some(key=>key.startsWith("equipment?") && new URLSearchParams(key.split("?")[1]).get("job")==="9"),"切换职业要自动搜索");
    assert(!reads.slice(before).some(key=>key.startsWith("stackables?")),"只筛装备时不查道具目录");
    await page.mouse.move(2,2);
    assert.notEqual(await color("#stack-results tbody tr:nth-child(1)"),await color("#stack-results tbody tr:nth-child(2)"));
    assert(await loc(".gm-stack-table thead").isVisible());
    assert.deepEqual((await loc("#stack-results .send-index").allTextContents()).slice(0,3),["1","2","3"]);
    assert(await loc("#stack-results tbody").evaluate(el=>el.rows[0].offsetTop<el.rows[1].offsetTop && el.rows[0].offsetHeight<=45), "物品表按行紧凑排列");
    await click("#stack-results tbody tr:nth-child(3) td:nth-child(2)");
    await click("#stack-results tbody tr:nth-child(4) td:nth-child(2)");
    assert.equal(await loc("#stack-results .gm-row-active").count(),1);
    await page.mouse.move(2,2);
    assert.notEqual(await color("#stack-results .gm-row-active"),await color("#stack-results tbody tr:nth-child(1)"));
    await shot("equipment");
    await loc("#stack-query").fill("深渊之灵");
    await loc("#stack-query").press("Enter");
    await loc("#stack-results .send-empty").filter({hasText:"没有匹配的物品"}).waitFor();
    assert(!reads.some(key=>key.startsWith("server-items?")),"不得回退到不带职业的搜索");

    // 修改账号：local 不能改，注册账号可以。
    const open=async name=>{
        await page.locator(".gm-target-account").getByText(name,{exact:true}).click({button:"right"});
        await loc("#gm-target-menu").getByText("修改账号",{exact:true}).click();
    };
    await open("local");
    assert.equal(await loc("#transfer-run").isDisabled(),true);
    assert.match(await loc("#transfer-rename-note").textContent(),/单机固定/);
    await click("#gm-transfer header [data-close]");
    await open("player01");
    await loc("#transfer-rename").fill("Bad Name");
    await click("#transfer-run");
    assert.match(await loc("#transfer-result").textContent(),/2～16/);
    await loc("#transfer-rename").fill("player02");
    await shot("rename");
    await click("#transfer-run");
    await answerConfirm(page);
    await loc("#gm-transfer").waitFor({state:"hidden"});
    assert.deepEqual(writes.at(-1),{key:"transfer/rename",body:{...writes.at(-1).body,account:"player01",target:"player02"}});
    await loc(".gm-target-account").getByText("player02",{exact:true}).waitFor();
    assert.deepEqual(errors,[]);
    console.log("GM lists: mail multi-select, batch discard, job filter, shared table style, active row, account rename passed.");
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try{await check(browser);}finally{await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
