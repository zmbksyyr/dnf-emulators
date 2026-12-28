"use strict";
// Pass a matching client root or ImagePacks2. The page and every API are intercepted;
// Playwright gives the page read-only local File references, not file contents over HTTP.
const assert=require("node:assert/strict"),fs=require("node:fs"),path=require("node:path");
const {chromium}=require("playwright");
const root=path.resolve(__dirname,"../Server/GmWeb");
const dir=path.resolve(process.argv[2]||".");
const packs=/imagepacks2$/i.test(dir)?dir:path.join(dir,"ImagePacks2");
assert(fs.existsSync(path.join(packs,"sprite_item.NPK")),"Pass the client root or ImagePacks2");
const base="http://gm.test";
const iconRows=[
    {id:3033,path:"item/iconmaterial.img",index:9},
    {id:15,path:"item/stackable/cash.img",index:12},
    {id:100050828,path:"item/new_equipment/02_cloth/coat/cloth_coat.img",index:77}
];
const skin=[
    {name:"forest",path:"interface/newstyle/windows/inventory/inventory.img",index:0},
    {name:"cargo-title",path:"interface/newstyle/windows/safe/safe_title/safe_title.img",index:9},
    {name:"cargo-lock",path:"interface/windowcommon.img",index:142}
];
async function check(browser){
    const page=await browser.newPage({viewport:{width:1440,height:960},serviceWorkers:"block"});
    page.setDefaultTimeout(12000);
    const errors=[],unexpected=[];
    page.on("pageerror",e=>errors.push(e.message));
    const character={accountId:5,accountName:"示例",uid:"6666",id:9,name:"甲",classId:0,level:100,online:false};
    const data={
        status:{configured:true,nativeEditing:true,serverRunning:true,databaseAvailable:true,onlineAdminReady:true,onlineMailReady:true},
        roster:{accounts:[character],characters:[character]},accounts:[character],characters:[character],capabilities:{items:[]},
        "characters/9/progress":{level:100,revision:"40"},"characters/9/mail":[],
        "characters/9/inventory":[{listType:0,slot:0,itemId:0,count:1},...iconRows.map((it,i)=>({
            listType:0,slot:9+i,itemId:it.id,name:"图标"+i,category:"装备",kind:"Weapon",count:1,instanceId:"slot"+i}))],
        "resource-progress":{state:"idle"},"wardrobe/0/profile":{motions:[{key:"stand",frames:[{index:0,delay:500}]}]},
        "wardrobe/0/sets":[],"local-assets":iconRows,"local-assets/skin":skin
    };
    await page.route("**/*",route=>{
        const r=route.request(),url=new URL(r.url());
        if(url.origin!==base||r.method()!=="GET"||/\/(icon|frame)$|client-inventory\.css|\.npk/i.test(url.pathname)){
            unexpected.push(r.method()+" "+url.pathname);
            return route.abort();
        }
        if(url.pathname.startsWith("/api/"))return route.fulfill({json:data[url.pathname.slice(5)]??{}});
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.fulfill({status:404,body:""});
    });
    const el=sel=>page.locator(sel);
    const openArt=async()=>{
        await el(".vb-more button").click();
        await page.getByRole("menuitem",{name:/本机贴图|选择客户端/}).click();
    };
    await page.goto(base+"/#inventory");
    await el(".wb-inventory-open").click();
    await page.waitForFunction(()=>inventoryView.rows.length>0&&!inventoryView.loading);
    await el("[data-inventory-view=simulation]").click();
    await openArt();
    await el("#gm-art-files").setInputFiles(packs,{timeout:30000});
    await page.waitForFunction(()=>document.querySelector("#gm-art-open").dataset.state==="ok");
    await el("#gm-art-dialog header button").click();
    const verify=()=>page.waitForFunction(()=>{
        const root=document.querySelector(".bag-window");
        return root&&Array.from(root.querySelectorAll(".sim-scroll img[data-local-item]")).filter(img=>img.naturalWidth>0).length===3&&
            root.querySelector(".sim-doll canvas")?.width>0&&
            ["forest","cargo-title","cargo-lock"].every(name=>getComputedStyle(root).getPropertyValue("--dnf-"+name).includes("blob:"));
    });
    await verify();
    await openArt();
    await page.waitForFunction(()=>document.querySelector("#gm-art-meter").value>0);
    const stats=async()=>el("#gm-art-usage").textContent();
    console.log("local PNG",await stats());
    await el("#gm-art-files").setInputFiles(packs,{timeout:30000});
    await page.waitForFunction(()=>!document.querySelector("#gm-art-choose").disabled);
    await el("#gm-art-dialog header button").click();
    await verify();
    await openArt();
    await page.waitForFunction(()=>/命中 [1-9]/.test(document.querySelector("#gm-art-usage").textContent));
    console.log("reopen",await stats());
    await el("#gm-art-reindex").click();
    await page.waitForFunction(()=>document.querySelector("#gm-art-info").textContent==="本机贴图索引已更新。");
    await el("#gm-art-dialog header button").click();
    await verify();
    await openArt();
    await el("#gm-art-limit").selectOption("0");
    await page.waitForFunction(()=>document.querySelector("#gm-art-meter").value===0);
    assert.deepEqual(errors,[]);
    assert.deepEqual(unexpected,[]);
    // 切回服务端贴图后，重建应只请求当前 GM，不能跳到存档工作区。
    const writes=[];
    await page.route("**/api/resource-progress/retry",route=>{
        writes.push([route.request().method(),route.request().url()]);
        return route.fulfill({json:{state:"complete",stage:"测试索引已更新"}});
    });
    await page.route("**/api/**/icon*",route=>route.fulfill({status:404,body:""}));
    await page.route("**/api/**/frame*",route=>route.fulfill({status:404,body:""}));
    await page.route("**/client-inventory.css*",route=>route.fulfill({contentType:"text/css",body:""}));
    await el("#gm-art-off").click();
    await el("#gm-art-reindex").click();
    await page.waitForFunction(()=>document.querySelector("#gm-art-info").textContent==="测试索引已更新");
    assert.deepEqual(writes,[["POST",base+"/api/resource-progress/retry"]]);
    assert.deepEqual(errors,[]);
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL});
    try{await check(browser);console.log("GM browser local assets: PASS");}
    finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
