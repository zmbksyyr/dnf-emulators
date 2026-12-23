"use strict";
// All API calls intercepted: no live database or game process.
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("playwright");
const root=path.resolve(__dirname,"../Server/GmWeb");

async function check(browser) {
    const page=await browser.newPage({viewport:{width:1440,height:900},serviceWorkers:"block"});
    const errors=[],writes=[],gets=[];
    page.on("pageerror",err=>{errors.push(err.message);console.error(err);});
    page.setDefaultTimeout(4500);
    const account={accountId:5,uid:"9007199254740993",accountName:"示例"};
    const character={...account,id:9,classId:0,level:100,name:"甲",revision:"40",online:false,gold:0,cera:0};
    const version={revision:"40",accountRevision:"9007199254740995"};
    const stack=(listType,slot)=>({...version,listType,slot,itemId:103,name:"红药",category:"消耗品",kind:"Stackable",count:4,
        stackLimit:100,manageable:true,instanceId:"instance-"+listType+"-"+slot});
    const avatar={...stack(3,1),name:"大衣",itemId:201,kind:"Avatar",count:1};
    const inventory=[
        {...version,itemId:0,category:"金币",listType:0,slot:0,count:0},stack(0,5),stack(0,6),stack(2,1),stack(12,1),
        {...stack(0,9),name:"测试剑",itemId:110,kind:"Weapon",category:"装备",count:1,upgradeLevel:12,forgingLevel:6,
            durability:40,maxDurability:50,amplificationType:0,amplificationValue:0,qualitySeed:50,enchantment:22},
        {...stack(7,1),name:"宠物",kind:"Pet",satiety:90,petName:"团子",count:1},avatar
    ];
    const cargo={editable:true,created:true,firstCapacity:24,accountCapacity:8,maximumCapacity:240,revision:version.accountRevision,
        characterRevision:version.revision,items:inventory.filter(row=>[2,12].includes(row.listType)).map(row=>({...row,space:row.listType}))};
    const data={
        status:{configured:true,nativeEditing:true,serverRunning:true,databaseAvailable:true,onlineAdminReady:true,onlineMailReady:true},
        roster:{accounts:[account],characters:[character]},accounts:[account],characters:[character],capabilities:{items:[]},
        "characters/9/progress":{level:100,revision:"40"},"characters/9/mail":[],"characters/9/inventory":inventory,
        "characters/9/cargo":cargo,"server-items":[{id:103,name:"红药"}],"resource-progress":{state:"idle"},
        "wardrobe/0/profile":{motions:[]},"wardrobe/0/sets":[],
        "wardrobe/0/items":{total:1,items:[{id:201,part:"coat",name:"大衣"}]},
        "wardrobe/0/items/201":{id:201,name:"大衣",part:"coat",look:null}
    };
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url());
        if (url.origin!=="http://127.0.0.1") return route.abort();
        if (url.pathname.startsWith("/api/")) {
            const key=url.pathname.slice(5);
            if (req.method()==="POST") {
                writes.push([key,req.postDataJSON()]);
                return route.fulfill({json:{success:true,message:"已保存"}});
            }
            gets.push(key+url.search);
            return route.fulfill({json:data[key]??{}});
        }
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.fulfill({status:404,body:""});
    });
    await page.goto("http://127.0.0.1/");
    const get=selector=>page.locator(selector);
    const go=tab=>get('[data-tab="'+tab+'"]').click();
    const tile=key=>get('[data-inventory-key="'+key+'"]');
    const choose=action=>get('.item-manager-actions:visible [data-item-action="'+action+'"]').click();
    const field=name=>get('#item-manager-dialog [name="'+name+'"]');
    const save=async action=>{
        const count=writes.length;
        await get("#item-manager-dialog [type=submit]").click();
        await page.waitForFunction(()=>!busy&&!GmOperationActivity.pending());
        assert.equal(writes.length,count+1);
        const [key,body]=writes.at(-1);
        assert.equal(key,"characters/9/manage-items");
        assert.equal(body.action,action);
        assert.equal(body.revision,version.revision);
        assert.equal(body.accountRevision,version.accountRevision);
        assert.ok(body.requestId);
        return body;
    };
    await go("inventory");
    await tile("0:5").waitFor();
    // The legacy server returns category=材料 even for tickets and account collections.
    assert.deepEqual(await page.evaluate(()=>[
        ...[3,8,9,64,65,68,120,121,176,177,232,233,288,289,360,367].map(slot=>
            inventoryGroup({listType:0,slot,kind:"Stackable",category:"材料"})),
        ...[2,3,7,12,38,44,45,46].map(listType=>inventoryGroup({listType,slot:65,category:"材料"}))
    ]),["quick","quick","equipment","equipment","consumable","consumable","consumable","material","material","quest","quest",
        "subjob","subjob","emblem","emblem","crystal","cargo","worn","pet","vault","medal","collection","common","talisman"]);
    assert.equal(await tile("0:5").locator(".item-number").innerText(),"1");
    assert.ok(gets.includes("resources?ids=103,110,201&summary=1"),"one resource fetch per distinct template list");
    await tile("0:5").click();
    await tile("0:6").click({modifiers:["Control"]});
    await page.evaluate(()=>loadInventory(true));
    await choose("update");
    await field("count").fill("22");
    const update=await save("update");
    assert.equal(update.count,22);
    assert.deepEqual(update.items.map(row=>row.slot),[5,6]);
    await tile("0:9").dblclick();
    await field("durability").fill("49");
    const gear=await save("update");
    assert.equal(gear.durability,49);
    assert.ok(!Object.hasOwn(gear,"upgradeLevel"));
    await tile("7:1").dblclick();
    await field("petName").fill("新名字");
    assert.equal((await save("update")).petName,"新名字");
    await tile("0:5").click({button:"right"});
    await get(".item-context-menu button").filter({hasText:"移动"}).click();
    assert.equal((await save("move")).destination,2);
    await choose("add");
    await get(".item-picker input").fill("红药");
    await get(".item-picker section button").click();
    await field("destination").selectOption("12");
    const created=await save("add");
    assert.equal(created.itemId,103);
    assert.equal(created.destination,12);
    await go("cargo");
    const vault=get('[data-cargo-key="12:1"]');
    await vault.dblclick();
    await field("count").fill("8");
    const changed=await save("update");
    assert.equal(changed.items[0].instanceId,"instance-12-1");
    await get('[data-cargo-key="2:1"]').click();
    await choose("copy");
    assert.equal((await save("copy")).items[0].listType,2);
    await vault.click();
    await choose("delete");
    assert.equal((await save("delete")).items[0].listType,12);
    await get('[data-cargo-key="2:1"]').click();
    await choose("replace");
    await field("itemId").fill("120");
    assert.equal((await save("replace")).itemId,120);
    await go("wardrobe");
    await get('#fitting-items [data-item="201"]').waitFor();
    await get("#fitting-worn").click();
    await get("#fitting-equipped button").waitFor();
    page.once("dialog",dialog=>dialog.accept());
    await get("#fitting-grant").click();
    await page.waitForFunction(()=>!busy&&!GmOperationActivity.pending());
    assert.deepEqual(writes.at(-1)[1].itemIds,[201]);
    assert.equal(writes.at(-1)[0],"characters/9/manage-items");
    assert.deepEqual(errors,[]);
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL});
    try {await check(browser);console.log("GM item management & wardrobe UI: PASS");}
    finally {await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
