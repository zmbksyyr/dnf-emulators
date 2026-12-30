'use strict';
const {answerConfirm} = require('./GmConfirm.cjs');
// Intercept every request. No real service or player data.
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const {chromium} = require('playwright');

async function run(browser) {
    const page = await browser.newPage({viewport:{width:1536,height:864},serviceWorkers:'block'});
    const root = path.resolve(__dirname, '../Server/GmWeb');
    const errors = [], writes = [], replies = ['Granted','abort','Replay','Queued'];
    const characters = [1,2].map(id=>({id,name:'角色'+id,uid:'220',cid:String(id),accountId:2,
        accountName:'测试',level:90,gold:50,cera:0,experience:1,classId:1,revision:'1'}));
    page.setDefaultTimeout(4000);
    page.on('pageerror', err => { errors.push(err.message); console.error(err); });
    await page.route('**/*', async route => {
        const req = route.request(), url = new URL(req.url());
        if (url.origin !== 'http://127.0.0.1') return route.abort();
        if (!url.pathname.startsWith('/api/')) {
            const file = path.resolve(root,url.pathname.slice(1) || 'index.html');
            return file.startsWith(root + path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
        }
        const key = url.pathname.slice(5);
        if (req.method() !== 'GET') {
            writes.push({key,body:req.postDataJSON()});
            const status = replies.shift();
            return !status || status === 'abort' ? route.abort() : route.fulfill({json:{status}});
        }
        if (/^items\/\d+$/.test(key)) {
            const id = Number(key.slice(6));
            await new Promise(resolve=>setTimeout(resolve,30));
            return route.fulfill({json:{id,kind:'stackable',grant:'mail',name:'物品'+id,grantable:id>0,maximumCount:10}});
        }
        const mock = {
            status:{configured:true,serverRunning:true,databaseAvailable:true,gmApi:'ready',
                nativeEditing:true,onlineAdminReady:true,onlineMailReady:true},
            setup:{configured:true,launcherManaged:true}, capabilities:{items:[]},
            roster:{accounts:[characters[0]],characters}, 'resource-progress':{state:'idle'},
            'stackable-types':[{type:'etc',count:4}], equipment:{total:0,items:[]},
            stackables:{total:4,items:[0,1,2,3].map(id=>({id,name:id?'物品'+id:'金币',type:'etc'}))}
        };
        return route.fulfill({json:mock[key] ?? (key.endsWith('/progress')?{level:90,revision:'1'}:[])});
    });
    const state = () => page.evaluate(()=>GmBatch.snapshot());
    const wait = () => page.waitForFunction(()=>window.GmBatch && window.DNF100GMContext?.getCharacter()?.id===1);
    await page.goto('http://127.0.0.1/');
    await wait();
    await page.evaluate(()=>document.querySelector('[data-tab=stackables]').click());
    await page.waitForSelector('#stack-results tbody tr');
    assert.equal(await page.locator('#stack-results tbody tr').first().locator('.gm-add-item, .write').count(),0);
    const pendingInputs = () => page.evaluate(()=>['#batch-code','#batch-count','#batch-text']
        .map(s=>document.querySelector(s).value).concat(GmDraftQuantity(1) ?? 1));
    const draftQuantity = async (previous, count) => {
        await page.locator('#stack-results tbody tr[data-item-id="1"] button.write').click();
        await page.locator('#equipment-send:enabled').waitFor();
        assert.equal(await page.inputValue('#equipment-count'),String(previous));
        await page.fill('#equipment-count',String(count));
        await page.click('#mail-cancel');
        assert.equal(await page.evaluate(()=>GmDraftQuantity(1)),count);
        assert.equal(writes.length,0);
    };
    await draftQuantity(1,9);
    // 批量窗口未提交的按码输入、粘贴内容和发送弹窗数量均按角色保存。
    await page.click('#batch-open');
    await page.fill('#batch-code','2');
    await page.fill('#batch-count','7');
    await page.click('#batch-paste');
    await page.fill('#batch-text','1 4');
    await page.evaluate(()=>DNF100GMContext.selectCharacter('2'));
    assert.deepEqual(await pendingInputs(),['','1','',1]);
    await page.fill('#batch-code','3');
    await page.evaluate(()=>DNF100GMContext.selectCharacter('1'));
    assert.deepEqual(await pendingInputs(),['2','7','1 4',9]);
    await page.fill('#batch-code','');
    await page.fill('#batch-text','');
    await page.click('#batch-close');
    await draftQuantity(9,1);
    const clicks = page.evaluate(()=>Promise.all(Array.from({length:10},(_,i)=>GmBatch.add(i+1,1,'物品'+(i+1)))));
    await page.waitForFunction(()=>GmBatch.snapshot().pending>0);
    assert.equal(await page.evaluate(()=>GmBatch.remove(1)),false);
    assert.ok((await clicks).every(Boolean));
    assert.equal((await state()).items.length,10);
    await page.evaluate(()=>{for(let i=4;i<=10;i++) GmBatch.remove(i)});
    await page.locator('#stack-results .gm-add-item').evaluateAll(buttons=>buttons.forEach(button=>button.click()));
    await page.waitForFunction(()=>!GmBatch.snapshot().locked);
    assert.deepEqual((await state()).items.map(row=>row.count),[2,2,2]);
    await page.evaluate(()=>DNF100GMContext.selectCharacter('2'));
    await page.evaluate(()=>GmBatch.open());
    assert.equal(await page.locator('#batch-send').isDisabled(),true);
    assert.equal((await state()).recipient.id,1);
    await page.click('#batch-rebind');
    await answerConfirm(page);
    assert.equal((await state()).recipient.id,2);
    assert.equal(writes.length,0);
    // 第二个角色保留着尚未加入的代码，必须先处理这一行。
    assert.equal(await page.inputValue('#batch-code'),'3');
    assert.equal(await page.locator('#batch-send').isDisabled(),true);
    await page.fill('#batch-code','');
    // Escape closes just the confirmation. A background role change cancels it without a write.
    const confirm = page.getByRole('alertdialog');
    await page.click('#batch-send');
    await confirm.waitFor();
    await page.keyboard.press('Escape');
    await confirm.waitFor({state:'hidden'});
    assert.equal(await page.locator('#batch-send').isVisible(),true);
    assert.equal(writes.length,0);
    await page.click('#batch-send');
    await confirm.waitFor();
    await page.evaluate(()=>DNF100GMContext.selectCharacter('1'));
    await confirm.waitFor({state:'hidden'});
    assert.equal(writes.length,0);
    assert.equal((await state()).recipient.id,2);
    await page.evaluate(()=>DNF100GMContext.selectCharacter('2'));
    // Two events in the same tick must not enqueue a second request for approval.
    await page.click('#batch-send');
    await page.locator('#batch-send').evaluate(button=>button.click());
    assert.equal(await confirm.count(),1);
    await answerConfirm(page);
    await page.waitForFunction(()=>!GmBatch.snapshot().locked);
    assert.equal(await confirm.count(),0);
    assert.equal(writes.length,2);
    assert.equal((await state()).items[1].state,'unknown');
    await page.reload();
    await wait();
    assert.equal((await state()).blocked,true);
    assert.equal((await state()).canRemove,false);
    await page.evaluate(()=>DNF100GMContext.selectCharacter('2'));
    await page.evaluate(()=>GmBatch.open());
    await page.click('#batch-send');
    await answerConfirm(page);
    await page.waitForFunction(()=>!GmBatch.snapshot().locked);
    assert.equal(writes.length,4);
    assert.deepEqual(writes[1],writes[2]);
    assert.ok(writes.every(w=>w.key==='characters/2/stackable-mail'));
    assert.deepEqual((await state()).items.map(row=>row.state),['success','success','queued']);
    assert.deepEqual(errors,[]);
    console.log('GM batch: rapid clicks, wallet, binding, confirmation, reload and retry passed.');
}
(async()=>{
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL||undefined});
    try {await run(browser);} finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1});
