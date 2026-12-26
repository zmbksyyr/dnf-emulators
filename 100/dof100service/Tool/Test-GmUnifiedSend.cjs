'use strict';
// 浏览器只读本地网页资源，所有接口和收件人均由本测试提供。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, '../Server/GmWeb'));

async function check(browser) {
    const page = await browser.newPage({viewport:{width:1536, height:920}, serviceWorkers:'block'});
    page.setDefaultTimeout(4500);
    const errors = [], dialogs = [], writes = [], reads = [];
    page.on('pageerror', e => { errors.push(e.message); console.error(e); });
    page.on('dialog', d => { dialogs.push(d.message()); return d.dismiss(); });
    const old = {custom:[{id:'old', name:'旧版组合', items:[{itemId:105, name:'材料包', count:5}]}],
        stars:['old'], pinned:['old']};
    await page.addInitScript(data => {
        const key = 'gm100.mail-presets.v1';
        if (!localStorage.getItem(key)) localStorage.setItem(key, JSON.stringify(data));
    }, old);
    const accounts = [{accountId:1, uid:'712', accountName:'模拟账号'}];
    const characters = ['风行者','林间'].map((name, i) => ({...accounts[0], name, id:7+i, cid:String(700+i),
        online:!i, classId:i, level:99, revision:'12', cera:12, gold:1000, experience:0}));
    const replies = {
        setup:{configured:true, launcherManaged:true},
        status:{configured:true, serverRunning:true, databaseAvailable:true, gmApi:'ready',
            nativeEditing:true, onlineAdminReady:true, onlineMailReady:true},
        capabilities:{items:[]}, roster:{accounts, characters}, accounts, characters,
        'resource-progress':{state:'idle'}, 'item-labels':{}, 'stackable-types':[{type:'material', count:1}]
    };
    const catalog = {
        stackables:[{id:105, name:'材料包', type:'material'}, {id:106, name:'恢复药', type:'waste'}],
        equipment:[{id:201, name:'试炼太刀', type:'weapon', jobs:'1', jobLabel:'男鬼剑士',
            rarity:4, level:95, durability:30}]
    };
    await page.route('**/*', route => {
        const req = route.request(), url = new URL(req.url());
        if (url.origin !== 'http://127.0.0.1') return route.abort();
        if (!url.pathname.startsWith('/api/')) {
            const file = path.resolve(root, url.pathname.slice(1) || 'index.html');
            return file.startsWith(root + path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
        }
        const key = url.pathname.slice(5);
        if (req.method() !== 'GET') {
            writes.push({key, body:req.postDataJSON(), header:req.headers()['x-gm-request']});
            return route.fulfill({json:{status:'Granted', queued:false}});
        }
        let json = replies[key];
        if (key.endsWith('/progress')) json = {level:99, revision:'12'};
        if (key.endsWith('/mail') || key.endsWith('/inventory')) json = [];
        if (catalog[key]) {
            const params = Object.fromEntries(url.searchParams);
            reads.push({key, ...params});
            const items = catalog[key].filter(r => (!params.type || r.type === params.type) &&
                (!params.q || r.name.includes(params.q) || String(r.id) === params.q));
            json = {total:items.length, items:items.slice(+params.offset, +params.offset + +params.limit)};
        }
        if (/^items\/\d+$/.test(key)) {
            const id = Number(key.slice(6));
            json = {id, kind:id === 201 ? 'equipment' : 'stackable', grant:'mail', grantable:true,
                maximumCount:100, name:id === 201 ? '试炼太刀' : '材料包'};
        }
        return json ? route.fulfill({json}) : route.fulfill({status:404, json:{error:'模拟未配置'}});
    });
    const el = selector => page.locator(selector);
    const click = selector => el(selector).click();
    const stack = el('#stack-results [data-item-id="105"][data-kind="stackable"]');
    const gear = el('#stack-results [data-item-id="201"][data-kind="equipment"]');
    const favorite = el('.gf-row').filter({hasText:'材料包'});
    const prior = el('.gf-row').filter({hasText:'旧版组合'});
    const idle = () => page.waitForFunction(() => !document.querySelector('#stack-results').hasAttribute('aria-busy'));
    const sent = async button => {
        await Promise.all([page.waitForResponse(r => r.url().endsWith('/stackable-mail')), button.click()]);
        await page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    };
    await page.goto('http://127.0.0.1/');
    await page.waitForFunction(() => window.GmSend && window.DNF100GMContext.getCharacter()?.id === 7);
    await click('[data-tab=stackables]');
    await stack.waitFor();
    await gear.waitFor();
    assert.deepEqual(await el('#stack-results tr').evaluateAll(rows => rows.map(r => r.dataset.kind)),
        ['stackable','equipment','stackable']);
    assert.equal(await el('#send-filters').isVisible(), false);
    await click('#send-filter');
    await el('#send-stack').check();
    await el('#stack-category').selectOption('material');
    await idle();
    assert.equal(await el('#stack-results tr').count(), 1);
    assert.equal(reads.at(-1).type, 'material');
    await click('#stack-reset');
    await el('#send-equipment').check();
    await el('#send-type').selectOption('weapon');
    await el('#send-job').selectOption('0');
    await el('#send-rarity').selectOption('4');
    await el('#send-min').fill('90');
    await el('#send-max').fill('100');
    await el('#send-max').press('Tab');
    await idle();
    const {key,type,job,rarity,minLevel,maxLevel} = reads.at(-1);
    assert.deepEqual([key,type,job,rarity,minLevel,maxLevel], ['equipment','weapon','0','4','90','100']);
    assert.equal(await stack.count(), 0);
    await click('#stack-reset');
    await click('#send-filter');
    await stack.waitFor();
    await gear.getByRole('button',{name:'发放…'}).click();
    await el('#mail-overlay').waitFor();
    assert.equal(await el('#mail-item-name').textContent(), '试炼太刀');
    await click('#mail-cancel');
    await el('#mail-overlay').waitFor({state:'hidden'});
    await stack.locator('.stack-quantity').fill('3');
    await stack.locator('.gm-add-item').click();
    await page.waitForFunction(() => GmBatch.snapshot().items[0]?.count === 3);
    assert.equal(writes.length, 0);
    await stack.locator('.gm-item-star').click();
    await sent(stack.getByRole('button',{name:'发放', exact:true}));
    assert.equal(writes.length, 1);
    await click('#gm-favorites-open');
    assert.equal(await prior.locator('.gf-star').getAttribute('aria-pressed'), 'true');
    assert.match(await prior.textContent(), /置顶/);
    assert.equal(await favorite.locator('input').inputValue(), '3');
    await favorite.locator('input').fill('7');
    await click('.gf-close');
    await click('#gm-favorites-open');
    assert.equal(await favorite.locator('input').inputValue(), '7');
    const initialReads = reads.length;
    await el('.gm-target-role').filter({hasText:'林间'}).click();
    await page.waitForFunction(() => document.querySelector('.gf-target').textContent.includes('林间'));
    await sent(favorite.locator('.gf-send'));
    assert.equal(reads.length, initialReads, '切换收件人不应重新查询物品目录');
    assert.deepEqual(writes.map(w => [w.key, w.body.itemId, w.body.count, w.header]), [
        ['characters/7/stackable-mail',105,3,'1'], ['characters/8/stackable-mail',105,7,'1']]);
    assert(writes[0].body.requestId && writes[0].body.requestId !== writes[1].body.requestId);
    const saved = await page.evaluate(() => JSON.parse(localStorage.getItem('gm100.mail-presets.v1')));
    assert.deepEqual({custom:saved.custom, stars:saved.stars, pinned:saved.pinned}, old);
    assert.equal(saved.singles[0].count, 7);
    assert.deepEqual(dialogs, [], '普通单发与加入清单均无需弹窗确认');
    assert.deepEqual(errors, []);
    console.log('GM 统一发放通过：混合目录、高级筛选、装备弹窗、加入清单、单发、收藏、切换角色和旧组合。');
}

(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
