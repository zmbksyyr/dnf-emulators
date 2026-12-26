'use strict';
// 本服、管理页和副本均在离线环境中运行。只读取网页文件，模拟全部角色、物品和接口。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, '../Server/GmWeb'));
const html = fs.readFileSync(path.join(root,'index.html'),'utf8');
const local = 'http://127.0.0.1', copy = 'http://127.0.0.1:5701';
const snapshot = 'mock-snapshot';
const accounts = [{accountId:1, uid:'712', accountName:'模拟账号'}];
const characters = [{...accounts[0], name:'风行者', id:7, cid:'700', online:false,
    classId:0, level:99, revision:'12', cera:12, gold:1000, experience:0}];
const weapon = {id:201, name:'试炼太刀', type:'weapon', jobs:'1', rarity:4, level:95, durability:30};
const hat = {id:254, name:'测试帽子', type:'[hat avatar]', jobs:'[swordman]', rarity:2, level:1};
const responses = {
    setup:{configured:true, launcherManaged:true},
    status:{configured:true, serverRunning:true, databaseAvailable:true, gmApi:'ready',
        onlineAdminReady:true, onlineMailReady:true},
    capabilities:{items:[]}, roster:{accounts, characters}, accounts, characters,
    'resource-progress':{state:'idle'}, 'item-labels':{}, 'stackable-types':[],
    'characters/7/progress':{level:99, revision:'12'}, 'characters/7/inventory':[], 'characters/7/mail':[],
    'skin-cards':[{itemId:9001, name:'绑定', attachType:'[account]'}],
    'items/254':{...hat, kind:'equipment', grant:'grant', grantable:true, maximumCount:9},
    equipment:{total:1, items:[weapon]}, stackables:{total:0,items:[]}
};

async function check(browser) {
    const context = await browser.newContext({offline:true, serviceWorkers:'block', viewport:{width:1366,height:768}});
    const errors = [], writes = [], reads = [];
    await context.route('**/*', route => {
        const req = route.request(), url = new URL(req.url());
        if (![local,copy].includes(url.origin)) return route.abort();
        if (req.method() !== 'GET') {
            writes.push({origin:url.origin, method:req.method(), path:url.pathname, headers:req.headers(), body:req.postDataJSON()});
            return route.fulfill({json:{status:'Granted', queued:false}});
        }
        if (url.pathname === '/') {
            const body = url.origin === copy ? html.replace('<head>', '<head><meta name="gm-copy" content="mock-snapshot">') : html;
            return route.fulfill({contentType:'text/html; charset=utf-8',body});
        }
        if (url.pathname === '/gm-copy') return route.fulfill({contentType:'text/html; charset=utf-8', body:
            '<!doctype html><head><meta name="gm-copy" content="manage"><script defer src="/js/copy-workspace.js"></script></head><body></body>'});
        if (url.pathname === '/gm-copy/state') return route.fulfill({json:{phase:'editing', id:snapshot, live:local, canApply:false}});
        if (url.pathname.startsWith('/api/')) {
            const key = url.pathname.slice(5);
            reads.push({origin:url.origin,key,type:url.searchParams.get('type')});
            if (key === 'server-items/browse') return route.fulfill({json:{total:1,rows:[hat]}});
            return responses[key] ? route.fulfill({json:responses[key]}) :
                route.fulfill({status:404,json:{error:'未配置模拟响应'}});
        }
        const file = path.resolve(root,url.pathname.slice(1));
        return file.startsWith(root + path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
    });
    const page = await context.newPage();
    page.setDefaultTimeout(5000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('dialog', dialog => { errors.push(dialog.message()); return dialog.dismiss(); });
    const el = selector => page.locator(selector);
    const ready = () => page.waitForFunction(() => window.GmSend && window.DNF100GMContext.getCharacter()?.id === 7);
    const send = async path => {
        await Promise.all([page.waitForResponse(r => r.url() === copy + path), el('#equipment-send').click()]);
        await el('#mail-overlay').waitFor({state:'hidden'});
        await page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    };

    await page.goto(local + '/#stackables');
    await ready();
    assert.equal(await page.evaluate(() => GmCopy.active), false);
    await el('#send-filter').click();
    await el('#send-equipment').check();
    for (const type of ['artifact red','skin-card']) {
        await el('#send-type').selectOption(type);
        await el('#send-warning button').waitFor();
        assert.match(await el('#send-warning').textContent(), /仅副本 · 本服待接入/);
        assert.equal(await el('#stack-results .mini').count(),0,'本服未接入的行不能发放');
    }
    assert.equal(writes.length,0);
    assert(!reads.some(r => r.key === 'skin-cards'));
    await el('#send-warning button').click();
    await page.waitForURL(copy + '/gm-copy?type=skin-card#stackables');
    await page.getByRole('button',{name:'继续编辑'}).click();
    await page.waitForURL(copy + '/?type=skin-card#stackables');
    await ready();
    assert.equal(await page.evaluate(() => GmCopy.active), true);
    assert.equal(await el('#send-type').inputValue(),'skin-card');
    assert.equal(writes.length,0,'打开副本不应触发发放');
    await el('#stack-results').getByRole('button',{name:'发外观卡…'}).click();
    await el('#skin-card-ticket option').first().waitFor({state:'attached'});
    assert.equal(await el('#skin-card-ticket').inputValue(),'9001');
    assert.equal(await el('#equipment-count').isDisabled(),true);
    assert.equal(writes.length,0);
    await send('/api/characters/7/skin-card');
    assert.equal(writes[0].body.ticket,9001);
    assert.equal(writes[0].body.weapon,201);

    await el('#send-type').selectOption('hat avatar');
    const row = el('#stack-results tr[data-item-id="254"]');
    await row.locator('.stack-quantity').fill('2');
    await row.getByRole('button',{name:'发放…'}).click();
    assert.equal(await el('#skin-card-ticket').isVisible(),false);
    await send('/api/characters/7/grant');
    assert(reads.some(r => r.origin === copy && r.key === 'server-items/browse' && r.type === '[hat avatar]'));
    assert.deepEqual(writes[1].body.itemIds,[254,254]);
    assert.equal(writes[1].body.revision,'12');
    assert.deepEqual(writes.map(w => w.path), ['/api/characters/7/skin-card','/api/characters/7/grant']);
    for (const request of writes) {
        assert.equal(request.origin,copy);
        assert.equal(request.method,'POST');
        assert.equal(request.headers['x-gm-request'],'1');
        assert.equal(request.headers['x-gm-copy'],snapshot);
        assert(request.body.requestId);
    }
    assert.notEqual(writes[0].body.requestId,writes[1].body.requestId);
    assert.deepEqual(errors,[]);
    await context.close();
    console.log('网页 GM 副本发放通过。本服占位无写入，保留筛选进入副本，外观卡与时装均携带副本标识。');
}

(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode = 1;});
