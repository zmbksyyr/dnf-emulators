"use strict";
// Test the real widget and editor with mock data. No server or player writes.
const {chromium} = require("playwright"), assert = require("node:assert/strict");
const path = require("node:path"), fs = require("node:fs");
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname,"../Server/GmWeb"));

async function check(browser,width) {
    const page = await browser.newPage({viewport:{width,height:820},serviceWorkers:"block"});
    const errors=[], writes=[];
    const role={id:7,uid:"100",cid:"101",accountId:100,accountName:"测试账号",name:"测试",classId:1,level:80,
        gold:100,cera:30,revision:"2",online:true};
    const data={
        setup:{configured:true,launcherManaged:true},capabilities:{items:[]},
        status:{configured:true,databaseAvailable:true,serverRunning:true,gmApi:"ready",nativeEditing:true},
        roster:{characters:[role],accounts:[role]},"resource-progress":{state:"idle"},"item-labels":{},
        "characters/7/progress":{level:80,revision:"2"}
    };
    page.on("pageerror",error=>errors.push(error.message));
    page.setDefaultTimeout(5000);
    if(width<500)await page.addInitScript(()=>localStorage.setItem("gm-arad-theme","dark"));
    await page.route("**/*",route=>{
        const req=route.request(),url=new URL(req.url());
        if(url.origin!=="http://127.0.0.1")return route.abort();
        if(req.method()!=="GET"){ writes.push(req.url()); return route.abort(); }
        if(url.pathname.startsWith("/api/"))return route.fulfill({json:data[url.pathname.slice(5)]||{}});
        const file=path.resolve(root,url.pathname.slice(1)||"index.html");
        return file.startsWith(root+path.sep)&&fs.existsSync(file)?route.fulfill({path:file}):route.abort();
    });
    try {
        await page.goto("http://127.0.0.1/");
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===7);
        assert.equal(await page.locator("html").getAttribute("data-theme"),width<500?"dark":"light");
        await page.evaluate(()=>{
            const wrapper=document.createElement("section");
            wrapper.id="test-numeric";
            wrapper.style.cssText="position:fixed;top:5px;left:5px;z-index:5000;background:white";
            wrapper.innerHTML='<label>数量<input id="test-value" type="number" min="1" max="10001" step="3" value="22"></label>';
            document.body.append(wrapper);
            window.edits=[];
            for(const type of ["input","change"])wrapper.addEventListener(type,e=>edits.push([type,e.target.value]));
        });
        const input=page.locator("#test-value"), open=page.locator("#test-numeric .arad-number-open");
        const dialog=page.locator("[data-gm-modal].arad-number-dialog"), draft=dialog.locator("#arad-number-value");
        const slider=dialog.getByRole("slider"), submit=dialog.getByRole("button",{name:"应用数值"});
        const saved=()=>page.evaluate(()=>edits);
        const closed=()=>dialog.waitFor({state:"hidden"});
        await open.click();
        assert.equal(await slider.getAttribute("aria-valuenow"),"22");
        assert.deepEqual(await dialog.locator(".arad-presets button").allTextContents(),["1","100","1,000","10,000"]);
        await dialog.getByRole("button",{name:"100",exact:true}).click();
        assert.equal(await draft.inputValue(),"100");
        assert.equal(await input.inputValue(),"22");
        await slider.press("End");
        assert.equal(await draft.inputValue(),"10000","上限不是合法步长时向下对齐");
        await dialog.getByRole("button",{name:"取消"}).click();
        await closed();
        assert.deepEqual(await saved(),[]);
        await open.click();
        await slider.press("ArrowRight");
        assert.equal(await draft.inputValue(),"25");
        await draft.fill("31");
        assert.equal(await slider.getAttribute("aria-valuenow"),"31");
        await submit.click();
        await closed();
        assert.equal(await input.inputValue(),"31");
        assert.deepEqual(await saved(),[["input","31"],["change","31"]]);
        await input.evaluate(el=>{
            Object.assign(el,{min:"0.1",max:"0.3",step:"0.1",value:"0.2"});
            GmNumeric.open(el);
        });
        await slider.press("End");
        assert.equal(await draft.inputValue(),"0.3");
        await draft.fill("0.26");
        await submit.click();
        assert(await dialog.isVisible(),"不合法的步长不能应用");
        await page.keyboard.press("Escape");
        await closed();
        await input.evaluate(el=>{el.step="any";GmNumeric.open(el)});
        await slider.press("ArrowRight");
        assert.equal(await draft.inputValue(),"0.21");
        await input.evaluate(el=>{el.readOnly=true;document.querySelector(".arad-number-dialog form").requestSubmit()});
        await closed();
        await page.locator("#test-numeric .arad-number-open:disabled").waitFor();
        assert.equal(await input.inputValue(),"0.2");
        await input.evaluate(el=>{el.readOnly=false;GmNumeric.open(el)});
        await draft.fill("0.25");
        await page.evaluate(()=>{
            const read=DNF100GMContext.getCharacter;
            DNF100GMContext.getCharacter=()=>({id:8});
            document.dispatchEvent(new Event("dnf100:character-selected"));
            DNF100GMContext.getCharacter=read;
        });
        await closed();
        assert.equal(await input.inputValue(),"0.2");
        assert.equal((await saved()).length,2,"取消、只读、角色切换不应提交");
        await input.evaluate(el=>el.dataset.noSlider="");
        await open.waitFor({state:"detached"});
        await input.evaluate(el=>{
            delete el.dataset.noSlider;
            GmNumeric.open(el);
            el.remove();
        });
        await closed();
        await open.waitFor({state:"detached"});
        assert.equal((await saved()).length,2,"来源输入框被移除时不能继续应用");

        await page.evaluate(()=>{
            const panel=GmUI.modal();
            panel.id="panel-range";
            panel.innerHTML='<label>属性<input type="number" min="0" max="1000" value="5"></label>';
            document.body.append(panel);
            GmUI.openModal(panel);
        });
        const panel=page.locator("#panel-range"), panelInput=panel.locator("input");
        await panel.getByRole("slider").waitFor();
        assert.equal(await panel.locator(".arad-number-open").count(),0);
        await panel.getByRole("button",{name:"100",exact:true}).click();
        assert.equal(await panelInput.inputValue(),"100");
        const track=await panel.locator(".gm-number-track").boundingBox();
        assert(track.width>80 && track.x>=0 && track.x+track.width<=width);
        await page.mouse.move(track.x+track.width*.1,track.y+track.height/2);
        await page.mouse.down();
        // Reka 在第一次移动时记录抓取位置。按实际拖动的密度采样，避免每步跨过 13% 的轨道。
        await page.mouse.move(track.x+track.width*.75,track.y+track.height/2,{steps:20});
        await page.mouse.up();
        const dragged=Number(await panelInput.inputValue());
        assert(dragged>650 && dragged<850,"连续拖动滑块应同步数值，实际为 "+dragged);
        await panelInput.evaluate(el=>Object.assign(el,{step:"2",max:"80",value:"42"}));
        await panel.locator('[role=slider][aria-valuemax="80"][aria-valuenow="42"]').waitFor();
        await panel.getByRole("slider").press("ArrowLeft");
        assert.equal(await panelInput.inputValue(),"40");
        await panelInput.evaluate(el=>el.disabled=true);
        await panel.locator('[role=slider][aria-disabled=true]').waitFor();
        assert(await panel.locator(".arad-presets button").first().isDisabled());
        await panel.evaluate(el=>{window.detached=el.querySelector(".arad-range");el.remove()});
        await page.waitForFunction(()=>!detached.querySelector("[role=slider]"));
        assert.equal(await page.evaluate(()=>!!detached._vnode),false,"移除表单须卸载 Vue 滑块");
        assert.deepEqual(errors,[]);
        assert.deepEqual(writes,[]);
        console.log("GM numeric PASS",width);
    } catch(e) {
        console.error(width,errors,writes,await page.locator("[data-gm-modal][open]").allInnerTexts());
        throw e;
    } finally { await page.close(); }
}
(async()=>{
    const browser=await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try { await Promise.all([1440,390].map(width=>check(browser,width))); } finally { await browser.close(); }
})().catch(e=>{console.error(e);process.exitCode=1;});
