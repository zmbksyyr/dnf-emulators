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
        stackables:[{id:105, name:'材料包', type:'material', rarity:1}, {id:106, name:'恢复药', type:'waste',rarity:0}],
        equipment:[{id:201, name:'试炼太刀', type:'weapon', jobs:'1', jobLabel:'男鬼剑士',
            rarity:4, level:95, durability:30}, {id:202, name:'试炼礼帽', type:'hat avatar', rarity:2, level:1}]
    };
    let full = false;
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
            if (full && key.endsWith('/manage-items'))
                return route.fulfill({status:409, json:{error:'背包空间不足', reason:'cargo_full'}});
            return route.fulfill({json:{status:'Granted', queued:false}});
        }
        let json = replies[key];
        if (key.endsWith('/progress')) json = {level:99, revision:'12'};
        if (key.endsWith('/mail')) json = [];
        if (key.endsWith('/inventory')) json = [{revision:'12',accountRevision:'28'}];
        if (catalog[key]) {
            const params = Object.fromEntries(url.searchParams);
            reads.push({key, ...params});
            const items = catalog[key].filter(r => (!params.type || r.type === params.type) &&
                (!params.group || (params.group === 'avatar') === r.type.endsWith('avatar')) &&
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
    await page.keyboard.press('Alt+k');
    await click('#gm-role-picker[open] #gm-target-pin');
    await el('#workspace > #gm-targets').waitFor();
    await page.locator('.vb-navigation').getByRole('menuitem',{name:'物品发送',exact:true}).click();
    await stack.waitFor();
    await gear.waitFor();
    assert.deepEqual(await el('#stack-results tr').evaluateAll(rows => rows.map(r => r.dataset.kind)),
        ['stackable','equipment','stackable','equipment']);
    assert.equal(await el('#send-prefer-bag').isChecked(), true);
    assert.equal(await el('#send-all').getAttribute('aria-pressed'),'true');
    assert.equal(await el('#stack-results .gm-item-star').count(),0);
    await el('#send-avatar').check();
    await idle();
    assert.deepEqual(await el('#stack-results tr').evaluateAll(rows => rows.map(r => r.dataset.itemId)),['202']);
    await el('#send-stack').check();
    await idle();
    assert.deepEqual(await el('#stack-results tr').evaluateAll(rows => rows.map(r => r.dataset.itemId)),['105','202','106']);
    await click('#send-all');
    await idle();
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
    await gear.getByRole('button',{name:'发送…'}).click();
    await el('#mail-overlay').waitFor();
    assert.equal(await el('#mail-item-name').textContent(), '试炼太刀');
    await click('#mail-cancel');
    await el('#mail-overlay').waitFor({state:'hidden'});
    await stack.locator('.stack-quantity').fill('3');
    await stack.locator('.gm-add-item').click();
    await page.waitForFunction(() => GmBatch.snapshot().items[0]?.count === 3);
    assert.equal(writes.length, 0);
    await stack.click({button:'right'});
    await click('#gm-favorite-menu .gm-item-star');
    await el('#send-prefer-bag').uncheck();
    await sent(stack.getByRole('button',{name:'发送', exact:true}));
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
    await click('.gf-close');
    await el('#send-recipient').selectOption('all');
    assert.equal(await el('#send-prefer-bag').isDisabled(),true);
    const openMenu = async (name,action) => {
        await el('.gm-target-role').filter({hasText:name}).click({button:'right'});
        await el('#gm-target-menu').getByRole('menuitem',{name:action,exact:true}).click();
    };
    await openMenu('风行者','快速入包');
    await el('#gm-quick-bag input[type=search]').fill('105');
    const quick = el('#gm-quick-bag tr[data-item-id="105"]');
    await quick.locator('input').fill('1500');
    const grant = async button => {
        await Promise.all([page.waitForResponse(r => r.url().endsWith('/manage-items')), button.click()]);
        await page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    };
    await grant(quick.locator('button.write'));
    assert.equal(writes.at(-1).key,'characters/7/manage-items');
    const {requestId,...body} = writes.at(-1).body;
    assert.ok(requestId);
    assert.deepEqual(body,{action:'add',destination:0,itemId:105,count:1500,revision:'12',accountRevision:'28',autoBag:true});
    await el('#send-recipient').selectOption('online');
    await openMenu('林间','物品发送');
    assert.equal(await el('#send-recipient').inputValue(),'current');
    await gear.getByRole('button',{name:'发送…'}).click();
    await el('#equipment-upgrade').fill('12');
    await el('#equipment-forging').fill('3');
    await grant(el('#equipment-send'));
    assert.equal(writes.at(-1).key,'characters/8/manage-items');
    assert.deepEqual(writes.at(-1).body.equipment,{upgradeLevel:12,amplifyType:0,forgingLevel:3});
    full = true;
    await gear.getByRole('button',{name:'发送…'}).click();
    await el('#equipment-upgrade').fill('11');
    await el('#equipment-forging').fill('4');
    await grant(el('#equipment-send'));
    await el('#mail-overlay').waitFor({state:'hidden'});
    assert.equal(writes.at(-2).key, 'characters/8/manage-items');
    assert.equal(writes.at(-1).key, 'characters/8/equipment-mail');
    assert.equal(writes.at(-1).body.itemId, 201);
    assert.deepEqual(writes.at(-1).body.equipment, {upgradeLevel:11,amplifyType:0,forgingLevel:4});
    assert.match(await el('.gm-feedback p').textContent(), /已自动改发邮件/);
    assert.equal(await el('#send-prefer-bag').isChecked(), true);
    await stack.locator('input').fill('23');
    await grant(stack.locator('button.write'));
    await idle();
    assert.equal(await el('#send-prefer-bag').isChecked(), true);
    assert.equal(await stack.locator('input').inputValue(),'23');
    assert.equal(writes.at(-2).key, 'characters/8/manage-items');
    assert.equal(writes.at(-1).key, 'characters/8/stackable-mail');
    assert.equal(writes.at(-1).body.itemId, 105);
    assert.equal(writes.at(-1).body.count, 23);
    assert.match(await el('.gm-feedback p').textContent(), /已自动改发邮件/);
    assert.equal(writes.length,8,'两次容量不足都自动改发了一封邮件');
    assert.deepEqual(dialogs, [], '普通单发与加入清单均无需弹窗确认');
    assert.deepEqual(errors, []);
    console.log('GM 统一发放通过，含多选筛选、右键收藏、切换角色、快速入包、装备属性、容量不足自动改邮件及原收件流程。');
}

(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
