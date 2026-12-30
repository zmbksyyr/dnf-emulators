'use strict';
const {answerConfirm} = require('./GmConfirm.cjs');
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
const artifact = {id:202, name:'测试宠物装备', type:'artifact red', jobs:'1', rarity:3, level:1};
const hat = {id:254, name:'测试帽子', type:'[hat avatar]', jobs:'[swordman]', rarity:2, level:1};
const responses = {
    setup:{configured:true, launcherManaged:true},
    status:{configured:true, serverRunning:true, databaseAvailable:true, gmApi:'ready',
        onlineAdminReady:true, onlineMailReady:true},
    capabilities:{items:[]}, roster:{accounts, characters}, accounts, characters,
    'resource-progress':{state:'idle'}, 'item-labels':{}, 'stackable-types':[],
    'characters/7/progress':{level:99, revision:'12'}, 'characters/7/inventory':[], 'characters/7/mail':[],
    'skin-cards':[{itemId:9001, name:'绑定', attachType:'[account]'}],
    'items/202':{...artifact, kind:'equipment', grant:'creature', grantable:true, maximumCount:56},
    'items/254':{...hat, kind:'equipment', grant:'grant', grantable:true, maximumCount:9},
    equipment:{total:1, items:[weapon]}, stackables:{total:0,items:[]}
};

async function check(browser) {
    const context = await browser.newContext({offline:true, serviceWorkers:'block', viewport:{width:1366,height:768}});
    const errors = [], writes = [], reads = [];
    let stopped = false;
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
            '<!doctype html><head><meta name="gm-copy" content="manage"><link rel="stylesheet" href="/css/vben-admin.css"><script defer src="/js/gm-components.js"></script><script defer src="/js/vben-admin.js"></script><script defer src="/js/copy-workspace.js"></script></head><body></body>'});
        if (url.pathname === '/gm-copy/state') return route.fulfill({json:{phase:'editing', id:snapshot, live:local, canApply:stopped}});
        if (url.pathname.startsWith('/api/')) {
            const key = url.pathname.slice(5);
            reads.push({origin:url.origin,key,type:url.searchParams.get('type')});
            if (url.origin === local) {
                if (key === 'status') return route.fulfill({json:{...responses.status,nativeEditing:true}});
                if (key === 'capabilities') return route.fulfill({json:{items:['give.skin-card','give.creature','give.avatar'].map(key=>({key,implemented:true}))}});
                if (key === 'roster') return route.fulfill({json:{accounts,characters:characters.map(row=>({...row,online:true}))}});
                if (key === 'characters/7/inventory') return route.fulfill({json:[{revision:String(20+writes.length),accountRevision:'81'}]});
                if (key === 'equipment' && url.searchParams.get('type') === 'artifact red')
                    return route.fulfill({json:{total:1,items:[artifact]}});
            }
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
    const el = selector => page.locator(selector);
    const ready = () => page.waitForFunction(() => window.GmSend && window.GmCapabilities.loaded && window.DNF100GMContext.getCharacter()?.id === 7);
    const send = async (origin, path, button = el('#equipment-send')) => {
        await Promise.all([page.waitForResponse(r => r.url() === origin + path && r.request().method()==='POST'), button.click()]);
        await el('#mail-overlay').waitFor({state:'hidden'});
        await page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    };

    await page.goto(local + '/#stackables');
    await ready();
    assert.equal(await page.evaluate(() => window.GmCopy), undefined);
    assert.equal(await page.evaluate(() => DNF100GMContext.getCharacter().online),true);
    assert.equal(await el('#gm-copy-open').count(),0);
    await el('#send-filter').click();
    await el('#send-equipment').check();
    await el('#send-type').selectOption('artifact red');
    const livePet=el('#stack-results tr[data-item-id="202"]');
    const menu=el('#gm-favorite-menu');
    await livePet.locator('.stack-quantity').fill('2');
    await livePet.locator('.send-equipment-action').click({button:'right'});
    await menu.getByRole('menuitem',{name:'设置发送…'}).click();
    await el('#equipment-send').filter({hasText:'确认放入宠物栏'}).waitFor();
    assert.equal(await el('#equipment-count').inputValue(),'2');
    assert.equal(writes.length,0);
    assert(!reads.some(r => r.key === 'skin-cards'));
    await send(local,'/api/characters/7/manage-items');
    await el('#send-type').selectOption('skin-card');
    await el('#stack-results').getByRole('button',{name:'发外观卡…'}).click({button:'right'});
    // 首位在线和全局选中恰好是同一人，两种发送入口仍分别保留。
    const groups=menu.locator('.send-quick-group[role="group"]');
    assert.deepEqual(await groups.evaluateAll(nodes=>nodes.map(node=>node.dataset.recipient)),['online','selected']);
    for (const label of ['发送在线','发送选中']) {
        const group=menu.getByRole('group',{name:label+' 风行者'});
        assert.deepEqual(await group.getByRole('menuitem').evaluateAll(nodes=>nodes.map(node=>node.dataset.count)),['1','10','100','1000']);
    }
    await menu.getByRole('menuitem',{name:/发送在线\s*风行者\s*1000 个/}).click();
    await el('#skin-card-ticket').waitFor();
    assert.equal(await el('#equipment-count').inputValue(),'1');
    assert.equal(writes.length,1,'快捷发外观卡仍需选择模板');
    await el('#mail-cancel').click();
    await el('#stack-results').getByRole('button',{name:'发外观卡…'}).click();
    await el('#skin-card-ticket option').first().waitFor({state:'attached'});
    assert.equal(await el('#skin-card-ticket').inputValue(),'9001');
    assert.equal(await el('#equipment-count').isDisabled(),true);
    assert.equal(writes.length,1);
    await send(local,'/api/characters/7/manage-items');
    assert.equal(writes.length,2);
    const liveItems=[{itemId:202,count:2},{itemId:9001,count:1,skinWeapon:201}];
    writes.forEach((request,index)=>{
        assert.equal(request.origin,local);
        assert.equal(request.path,'/api/characters/7/manage-items');
        assert.equal(request.headers['x-gm-copy'],undefined);
        assert.deepEqual(request.body,{action:'add',destination:0,...liveItems[index],
            revision:String(20+index),accountRevision:'81',requestId:request.body.requestId});
    });

    // 存档副本由本机独立的管理页进入，不能由本服发放按钮自动切换。
    await page.goto(copy + '/gm-copy?type=skin-card#stackables');
    assert.equal(await page.getByRole('button',{name:'写回需停服'}).isDisabled(),true);
    await page.getByRole('button',{name:'继续编辑'}).click();
    await page.waitForURL(copy + '/?type=skin-card#stackables');
    await ready();
    assert.equal(await page.evaluate(() => GmCopy.active), true);
    assert.equal(await el('#send-type').inputValue(),'skin-card');
    assert.equal(writes.length,2,'打开副本不应触发发放');
    assert.equal(await page.evaluate(() => DNF100GMContext.getCharacter().online),false);
    await el('#stack-results').getByRole('button',{name:'发外观卡…'}).click({button:'right'});
    assert.equal(await el('#stack-results .send-online').count(),0);
    assert.deepEqual(await groups.evaluateAll(nodes=>nodes.map(node=>node.dataset.recipient)),['selected']);
    await menu.getByRole('menuitem',{name:/发送选中\s*风行者\s*1 个/}).click();
    await el('#skin-card-ticket').waitFor();
    assert.equal(writes.length,2);
    await el('#mail-cancel').click();
    await el('#stack-results').getByRole('button',{name:'发外观卡…'}).click();
    await el('#skin-card-ticket option').first().waitFor({state:'attached'});
    assert.equal(await el('#skin-card-ticket').inputValue(),'9001');
    assert.equal(await el('#equipment-count').isDisabled(),true);
    assert.equal(writes.length,2);
    await send(copy,'/api/characters/7/skin-card');
    assert.equal(writes[2].body.ticket,9001);
    assert.equal(writes[2].body.weapon,201);

    await el('#send-type').selectOption('hat avatar');
    const row = el('#stack-results tr[data-item-id="254"]');
    await row.locator('.stack-quantity').fill('2');
    assert.equal(await row.locator('.send-online').count(),0);
    await send(copy,'/api/characters/7/grant',row.locator('.send-equipment-action'));
    assert.equal(await el('#skin-card-ticket').isVisible(),false);
    assert(reads.some(r => r.origin === copy && r.key === 'server-items/browse' && r.type === '[hat avatar]'));
    assert.deepEqual(writes[3].body.itemIds,[254,254]);
    assert.equal(writes[3].body.revision,'12');
    assert.equal(writes[3].body.value,1);
    const copyWrites = writes.slice(2);
    assert.deepEqual(copyWrites.map(w => w.path), ['/api/characters/7/skin-card','/api/characters/7/grant']);
    for (const request of copyWrites) {
        assert.equal(request.origin,copy);
        assert.equal(request.headers['x-gm-copy'],snapshot);
    }
    for (const request of writes) {
        assert.equal(request.method,'POST');
        assert.equal(request.headers['x-gm-request'],'1');
        assert(request.body.requestId);
    }
    assert.equal(new Set(writes.map(request=>request.body.requestId)).size,4);
    // 独立管理页只挂载 Vben 控件。取消整库写回不得产生任何请求。
    stopped = true;
    await page.goto(copy + '/gm-copy');
    const apply = page.getByRole('button',{name:'写回本服…'});
    await apply.click();
    assert.match(await answerConfirm(page,false),/替换本服全部账号和角色/);
    assert.equal(writes.length,4);
    await apply.click();
    const applied = page.waitForResponse(response=>response.url()===copy+'/gm-copy/apply');
    await answerConfirm(page);
    await applied;
    assert.equal(writes.length,5);
    assert.equal(writes.at(-1).headers['x-gm-copy'],snapshot);
    assert.equal(writes.at(-1).headers['x-gm-confirm'],'replace-entire-database');
    assert.equal(await page.locator('.gm-confirm-host').count(),0);
    assert.deepEqual(errors,[]);
    await context.close();
    console.log('网页 GM 本服在线直发与存档副本隔离通过。外观卡与时装使用副本请求标识。');
}

(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(error => {console.error(error); process.exitCode = 1;});
