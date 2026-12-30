"use strict";
const {answerConfirm} = require('./GmConfirm.cjs');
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
    const nav=get('.vb-navigation');
    const go=async tab=>{
        const title={overview:"角色总览",wardrobe:"暖暖搭配房"}[tab];
        await nav.getByRole("searchbox",{name:"查找功能"}).fill(title);
        await nav.getByRole("menuitem",{name:title,exact:true}).click();
        await get('[data-panel="'+tab+'"]').waitFor();
        if (tab==="overview") await get(".wb-inventory-open").click();
    };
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
    await go("overview");
    await get('[data-inventory-view="grid"]').click();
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
    assert.equal(await nav.getByRole("menuitem",{name:"仓库",exact:true}).isVisible(),false);
    await get('#inventory-groups [data-group="cargo"]').click();
    await get('.inventory-heading').getByText('仓库管理',{exact:true}).click();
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
    await get("#fitting-grant").click();
    await answerConfirm(page);
    await page.waitForFunction(()=>!busy&&!GmOperationActivity.pending());
    assert.deepEqual(writes.at(-1)[1].itemIds,[201]);
    assert.equal(writes.at(-1)[0],"characters/9/manage-items");
    // 模拟视图按存档槽位显示，切换或改变选区不能写入，背包全选不包含快捷栏。
    const before=writes.length;
    await go("overview");
    await get('[data-inventory-view="simulation"]').click();
    await tile("0:9").waitFor();
    assert.equal(await get(".sim-scroll .sim-slot").count(),56);
    assert.equal(await get(".sim-scroll .sim-slot").first().getAttribute("data-inventory-key"),"0:9");
    assert.equal(await get(".sim-belt [data-inventory-key]").count(),2);
    assert.equal(await nav.isVisible(),true);
    assert.deepEqual(await get(".bag-window").evaluate(frame=>[frame.offsetWidth,frame.offsetHeight]),[256,558]);
    assert.equal(await get(".bag-pin").isVisible(),true);
    const space=scope=>get('#inventory-groups [data-group="'+scope+'"]').click();
    assert.equal(await get(".overview-spaces").count(),0);
    const readsBefore=gets.filter(path=>/\/(inventory|cargo)$/.test(path)).length;
    const preview=get(".vault-preview");
    const bagBox=await get(".bag-window").boundingBox(), vaultBox=await preview.boundingBox();
    assert.equal(bagBox.y,vaultBox.y);
    assert.ok(bagBox.x+bagBox.width<=vaultBox.x);
    assert.equal(await get("#inventory-detail").isVisible(),false);
    assert.equal(await get(".inventory-toolbar").isVisible(),false);
    assert.equal(await preview.locator(".vault-footer,.vault-meter,.vault-coins").count(),0);
    assert.equal(await tile("2:1").getAttribute("data-sim-key"),"2:1");
    await preview.locator('[data-vault="12"]').click();
    assert.equal(await tile("2:1").count(),0);
    await tile("12:1").dblclick();
    assert.equal(await field("count").inputValue(),"4");
    await page.keyboard.press("Escape");
    await preview.locator('[data-sim-key="12:0"]').click({button:"right"});
    await get(".item-context-menu button").filter({hasText:"添加物品"}).click();
    assert.equal(await field("destination").inputValue(),"12");
    await page.keyboard.press("Escape");
    await preview.locator('[data-vault="2"]').click();
    await get('[data-inventory-view="list"]').click();
    await space("cargo");
    assert.ok(await get('#inventory-grid').evaluate(el=>el.classList.contains('is-list')));
    assert.deepEqual(await get("#inventory-grid [data-inventory-key]").evaluateAll(
        entries=>entries.map(entry=>entry.dataset.inventoryKey)),["2:1"]);
    await get("#inventory-query").fill("无匹配");
    await space("vault");
    assert.equal(await get("#inventory-query").inputValue(),"");
    assert.deepEqual(await get("#inventory-grid [data-inventory-key]").evaluateAll(
        entries=>entries.map(entry=>entry.dataset.inventoryKey)),["12:1"]);
    await space("cargo");
    assert.equal(await get("#inventory-query").inputValue(),"无匹配");
    await space("all");
    await get('[data-inventory-view="simulation"]').click();
    assert.equal(await get("#tool-page").inputValue(),"overview");
    assert.equal(await get(".sim-scroll .sim-slot").count(),56);
    assert.equal(gets.filter(path=>/\/(inventory|cargo)$/.test(path)).length,readsBefore);
    assert.equal(writes.length,before);
    await get(".bag-search").click();
    const selectAll=get(".item-manager-actions:visible input[type=checkbox]");
    await selectAll.check();
    assert.deepEqual(await get('.bag-window [data-inventory-key][aria-pressed="true"]').evaluateAll(
        tiles=>tiles.map(tile=>tile.dataset.inventoryKey)),["0:9"]);
    await selectAll.uncheck();
    await get(".sim-sections").first().getByText("宠物",{exact:true}).click();
    assert.equal(await get(".sim-scroll .sim-slot").nth(1).getAttribute("data-inventory-key"),"7:1");
    await get(".sim-sections").first().getByText("物品栏",{exact:true}).click();
    await get(".sim-sections").last().getByText("材料",{exact:true}).click();
    assert.equal(await get(".bag-materials .sim-slot").count(),6);
    assert.equal(await get('.bag-materials [data-sim-key="0:363"]').count(),1);
    await get(".bag-swap").click();
    assert.equal(await get('.bag-materials [data-sim-key="0:369"]').count(),1);
    await get(".sim-sections").last().getByText("装备",{exact:true}).click();
    assert.equal(await get(".bag-materials").count(),0);
    await get('[data-inventory-view="list"]').click();
    await tile("0:5").waitFor();
    assert.equal(await nav.getByRole("menuitem",{name:"仓库",exact:true}).isVisible(),false);
    await get('#inventory-groups [data-group="cargo"]').click();
    await get('.inventory-heading').getByText('仓库管理',{exact:true}).click();
    await vault.waitFor();
    await get('[data-cargo-view="simulation"]').click();
    assert.equal(await get('[data-cargo-grid="2"] .sim-slot').count(),24);
    assert.equal(await get('[data-cargo-grid="12"] .sim-slot').count(),8);
    assert.equal(await vault.getAttribute("data-sim-slot"),"1");
    assert.equal(await vault.isVisible(),false);
    await get('.vault-tab[data-vault="12"]').click();
    assert.equal(await vault.isVisible(),true);
    assert.equal(await get('[data-cargo-grid="2"]').isVisible(),false);
    assert.ok(await get('[data-cargo-grid="12"] .is-locked:visible').count()>0);
    await get(".item-manager-actions:visible input[type=checkbox]").check();
    assert.equal(await get('[data-cargo-grid="2"] [aria-pressed=true]').count(),0);
    await get(".item-manager-actions:visible input[type=checkbox]").uncheck();
    await get('[data-cargo-view="management"]').click();
    assert.equal(await get(".cargo-columns .sim-slot").count(),0);
    assert.equal(writes.length,before);
    // 新版服务允许带锁改属性、显式解锁以及原位管理穿戴；仍须传入原实例和槽位。
    inventory[0].wornManagement=true;
    const worn={...inventory.find(r=>r.itemId===110),listType:3,slot:12,instanceId:"worn-12",
        locked:true,unlockable:true,qualitySeed:0};
    inventory.push(worn);
    await go("overview");
    await space("all");
    await page.evaluate(()=>loadInventory(true));
    await tile("3:12").dblclick();
    await field("upgradeLevel").fill("16");
    await field("amplificationType").selectOption("1");
    assert.equal(await get("#item-manager-dialog [type=submit]").isDisabled(),true);
    await field("amplificationValue").fill("15");
    const lockedEdit=await save("update");
    assert.equal(lockedEdit.upgradeLevel,16);
    assert.ok(!("qualitySeed" in lockedEdit));
    await tile("3:12").click();
    await choose("unlock");
    assert.equal((await save("unlock")).items[0].instanceId,"worn-12");
    worn.locked=worn.unlockable=false;
    await page.evaluate(()=>loadInventory(true));
    await tile("3:12").click();
    await choose("unequip");
    assert.deepEqual((await save("unequip")).items,[{listType:3,slot:12,instanceId:"worn-12",expectedItemId:110}]);
    assert.deepEqual(errors,[]);
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL});
    try {await check(browser);console.log("GM item management & wardrobe UI: PASS");}
    finally {await browser.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
