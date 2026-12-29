'use strict';
const {answerConfirm} = require('./GmConfirm.cjs');
// 浏览器只读本地网页资源，所有接口和收件人均由本测试提供。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');
const root = path.resolve(process.env.GM_TEST_WEBROOT || path.join(__dirname, '../Server/GmWeb'));

async function check(browser) {
    const page = await browser.newPage({viewport:{width:1536, height:920}, serviceWorkers:'block'});
    page.setDefaultTimeout(4500);
    const errors = [], dialogs = [], writes = [], reads = [], templates = [];
    page.on('pageerror', e => { errors.push(e.message); console.error(e); });
    const old = {custom:[{id:'old', name:'旧版组合', items:[{itemId:105, name:'材料包', count:5}]}],
        stars:['old'], pinned:['old']};
    await page.addInitScript(data => {
        const key = 'gm100.mail-presets.v1';
        if (!localStorage.getItem(key)) localStorage.setItem(key, JSON.stringify(data));
    }, old);
    const accounts = [1,2,3].map(accountId => ({accountId, uid:String(711+accountId), accountName:'模拟账号'+accountId}));
    const characters = ['风行者','林间','另一名在线角色'].map((name, i) => ({...accounts[i], name, id:7+i, cid:String(700+i),
        online:i!==1, classId:i, level:99, revision:['12','47','68'][i], cera:12, gold:1000, experience:0}));
    const wallets = {
        7:{revision:'12',accountRevision:'28'}, 8:{revision:'47',accountRevision:'59'}, 9:{revision:'68',accountRevision:'79'}
    };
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
        const localId = Number(key.split('/')[1]);
        if (key.endsWith('/progress')) json = {level:99, revision:wallets[localId].revision};
        if (key.endsWith('/mail')) json = [];
        if (key.endsWith('/inventory')) json = [{listType:0,itemId:0,category:'金币',count:1000,...wallets[localId]}];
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
            templates.push(id);
            if (id === 999) return route.fulfill({json:{id,grantable:false,refusal:'不能发放此物品'}});
            if (id === 202) return route.fulfill({json:{...catalog.equipment[1], kind:'equipment',grant:'avatar',
                grantable:true, maximumCount:255, abilities:[2,7]}});
            json = {id, kind:id === 201 ? 'equipment' : 'stackable', grant:'mail', grantable:true,
                type:id === 201 ? 'weapon' : 'material', maximumCount:100, name:id === 201 ? '试炼太刀' : '材料包'};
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
    const post = async (button, route) => {
        const response = page.waitForResponse(r => r.url().endsWith('/'+route));
        await button.click();
        if (route==='mail-broadcast') dialogs.push(await answerConfirm(page));
        await response;
        await page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    };
    const sent = button => post(button,'stackable-mail');
    const grant = button => post(button,'manage-items');
    await page.goto('http://127.0.0.1/');
    await page.waitForFunction(() => window.GmSend && window.DNF100GMContext.getCharacter()?.id === 7);
    await el('#workspace > #gm-targets').waitFor();
    await page.locator('.vb-navigation').getByRole('menuitem',{name:'物品发送',exact:true}).click();
    await stack.waitFor();
    await gear.waitFor();
    assert.deepEqual(await el('#stack-results tbody tr').evaluateAll(rows => rows.map(r => r.dataset.kind)),
        ['stackable','equipment','stackable','equipment']);
    assert.equal(await el('#send-prefer-bag').isChecked(), true);
    const box = await el('#send-prefer-bag').boundingBox();
    assert.equal(box.width,box.height);
    assert.equal(await el('#send-recipient-hint').isVisible(),false);
    assert.equal(await el('#stack-results input.stack-quantity:visible').count(),4);
    for (const row of [stack,gear]) {
        assert.equal(await row.locator('.stack-quantity').inputValue(),'1');
        assert.equal(await row.locator('.send-online').innerText(),'在线发送');
    }
    assert.equal(await stack.locator('.send-id').textContent(),'105');
    assert.equal(await stack.locator('.send-index').textContent(),'1');
    assert((await gear.boundingBox()).y > (await stack.boundingBox()).y);
    assert((await stack.boundingBox()).height < 46);
    assert.equal(await el('.gm-stack-table thead').isVisible(), true);
    assert.equal(writes.length,0);
    assert.equal(await el('#send-all').getAttribute('aria-pressed'),'true');
    assert.equal(await el('#stack-results .gm-item-star').count(),0);
    await el('#send-avatar').check();
    await idle();
    assert.deepEqual(await el('#stack-results tbody tr').evaluateAll(rows => rows.map(r => r.dataset.itemId)),['202']);
    await el('#send-stack').check();
    await idle();
    assert.deepEqual(await el('#stack-results tbody tr').evaluateAll(rows => rows.map(r => r.dataset.itemId)),['105','202','106']);
    await click('#send-all');
    await idle();
    assert.equal(await el('#send-filters').isVisible(), false);
    await click('#send-filter');
    await el('#send-stack').check();
    await el('#stack-category').selectOption('material');
    await idle();
    assert.equal(await el('#stack-results tbody tr').count(), 1);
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
    const settings = async row => {
        await row.click({button:'right'});
        await el('#gm-favorite-menu').getByRole('menuitem',{name:'设置发送…',exact:true}).click();
    };
    await stack.locator('.stack-quantity').fill('2');
    await stack.locator('.write').click();
    assert.equal(await el('#equipment-count').inputValue(),'2');
    await el('#equipment-count').fill('3');
    await click('#mail-cancel');
    assert.equal(await stack.locator('.stack-quantity').inputValue(),'3');
    await settings(gear);
    await el('#mail-overlay').waitFor();
    assert.equal(await el('#mail-item-name').textContent(), '试炼太刀');
    await click('#mail-cancel');
    await el('#mail-overlay').waitFor({state:'hidden'});
    await stack.locator('.gm-add-item').click();
    await page.waitForFunction(() => GmBatch.snapshot().items[0]?.count === 3);
    assert.equal(await el('#batch-badge').textContent(),'1');
    assert.equal(await stack.locator('.gm-add-item.in-batch').innerText(),'追加');
    assert.equal(await page.locator('#stack-results .send-actions svg').count(),0);
    assert.equal(await el('#stack-results .gm-item-more').count(),0);
    assert.equal(await el('#stack-results').getByRole('button',{name:'更多',exact:true}).count(),0);
    assert.equal(await gear.locator('.send-equipment-action').innerText(),'发送');
    assert(await stack.locator('.send-actions button').evaluateAll(buttons=>buttons.every(b=>
        parseFloat(getComputedStyle(b).fontSize)>=13 && b.scrollWidth<=b.clientWidth)));
    assert.equal(writes.length, 0);
    const popup = el('#gm-favorite-menu');
    const openItemMenu = async row => {
        await row.click({button:'right'});
        await popup.waitFor();
        const title = popup.locator(':scope > .send-quick-item:first-child');
        assert(await title.isVisible(),'菜单首行应显示当前物品名称');
        assert.equal(await title.textContent(),await row.locator('.item-card-name').textContent());
    };
    await openItemMenu(stack);
    await click('#gm-favorite-menu .gm-item-star');
    await el('#send-prefer-bag').uncheck();
    await stack.locator('.write').click();
    assert.equal(await el('#equipment-count').inputValue(),'3');
    await sent(el('#equipment-send'));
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
    await grant(quick.locator('button.write'));
    assert.equal(writes.at(-1).key,'characters/7/manage-items');
    const {requestId,...body} = writes.at(-1).body;
    assert.ok(requestId);
    assert.deepEqual(body,{action:'add',destination:0,itemId:105,count:1500,revision:'12',accountRevision:'28',autoBag:true});
    await el('#send-recipient').selectOption('online');
    await openMenu('林间','物品发送');
    assert.equal(await el('#send-recipient').inputValue(),'current');
    await settings(gear);
    await el('#equipment-upgrade').fill('12');
    await el('#equipment-forging').fill('3');
    await grant(el('#equipment-send'));
    assert.equal(writes.at(-1).key,'characters/8/manage-items');
    assert.deepEqual(writes.at(-1).body.equipment,{upgradeLevel:12,amplifyType:0,forgingLevel:3});
    full = true;
    await settings(gear);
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
    await stack.locator('.write').click();
    await el('#equipment-count').fill('23');
    await grant(el('#equipment-send'));
    await idle();
    assert.equal(await el('#send-prefer-bag').isChecked(), true);
    assert.equal(await page.evaluate(()=>GmDraftQuantity(105)),23);
    assert.equal(writes.at(-2).key, 'characters/8/manage-items');
    assert.equal(writes.at(-1).key, 'characters/8/stackable-mail');
    assert.equal(writes.at(-1).body.itemId, 105);
    assert.equal(writes.at(-1).body.count, 23);
    assert.match(await el('.gm-feedback p').textContent(), /已自动改发邮件/);
    assert.equal(writes.length,8,'两次容量不足都自动改发了一封邮件');
    assert.equal(await page.locator('.gm-confirm-host').count(),0, '普通单发与加入清单均无需弹窗确认');
    full = false;
    // 选中的是 8，名册首位在线是 7，另有在线角色 9。任何一行快捷操作都不切换工作台目标。
    await page.evaluate(() => {
        window.quickSelectionLog = [];
        document.addEventListener('dnf100:character-selected', () => {
            window.quickSelectionLog.push(DNF100GMContext.getCharacter()?.id);
        });
    });
    const groups = popup.locator('.send-quick-group[role="group"]');
    const action = (kind,n) => popup.locator('[data-recipient="'+kind+'"] > button[role="menuitem"][data-count="'+n+'"]');
    const menu = async row => {
        await openItemMenu(row);
        const firstOnline = characters.find(c=>c.online);
        const targets = [['online','发送在线',firstOnline?.name ?? '无人在线'],['selected','发送选中','林间']];
        const rows = await groups.evaluateAll(nodes=>nodes.map(group=>[group.dataset.recipient,
            [...group.children].map(button=>[button.tagName,button.getAttribute('role'),button.dataset.count,button.disabled,
                ...Array.from(button.children,node=>[node.tagName,node.textContent])])]));
        assert.deepEqual(rows,targets.map(([kind,label,name])=>[kind,[1,10,100,1000].map(n=>
            ['BUTTON','menuitem',String(n),kind==='online'&&!firstOnline,['SPAN',label],['STRONG',name],['SPAN',n+' 个']])]));
        assert.equal(await popup.locator('[role="menuitemradio"],[aria-checked],.send-quick-target').count(),0);
        assert.equal(await popup.locator('button').count(),targets.length*4+2,'快捷按钮外只保留设置发送和收藏');
        assert.equal(await popup.getByRole('menuitem',{name:'设置发送…',exact:true}).count(),1);
        assert.equal(await popup.locator('.gm-item-star').count(),1);
        assert.equal(await popup.getByText('更多',{exact:true}).count(),0);
    };
    const single = async (button,id,route,itemId,count) => {
        const start = writes.length;
        await post(button,route);
        assert.equal(writes.length,start+1,'快捷操作必须只投递一次');
        const {key,body,header} = writes.at(-1);
        assert.deepEqual([key,body.itemId,body.count,header],['characters/'+id+'/'+route,itemId,count,'1']);
        assert.ok(body.requestId);
        if (route === 'manage-items') {
            assert.equal(body.revision,wallets[id].revision);
            assert.equal(body.accountRevision,wallets[id].accountRevision);
        }
        assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter()?.id),8);
        assert(await page.evaluate(()=>window.quickSelectionLog.every(id=>id===8)),'不能先切人再恢复');
    };
    await gear.locator('.stack-quantity').fill('0');
    await gear.locator('.send-equipment-action').click();
    await gear.locator('.send-online').click();
    assert.equal(writes.length,8,'无效行内数量不得发送');
    await gear.locator('.stack-quantity').fill('1');
    await single(gear.locator('.send-equipment-action'),8,'manage-items',201,1);
    assert.deepEqual(writes.at(-1).body.equipment,{upgradeLevel:0,amplifyType:0,forgingLevel:0});
    await stack.locator('.stack-quantity').fill('17');
    await single(stack.locator('.send-online'),7,'manage-items',105,17);
    assert(await el('#mail-overlay').isHidden());
    await menu(stack);
    assert.equal(await popup.getByRole('menuitem',{name:/发送在线\s*风行者\s*1 个/}).count(),1);
    assert.equal(await popup.getByRole('menuitem',{name:/发送选中\s*林间\s*1000 个/}).count(),1);
    assert.equal(await popup.locator(".gm-role-portrait").count(),8);
    assert(await popup.locator(".send-quick-item").evaluate(el=>getComputedStyle(el).backgroundColor!==getComputedStyle(el.parentElement).backgroundColor));
    assert.doesNotMatch(await popup.innerText(),/另一名在线角色/);
    await single(action('online',1),7,'manage-items',105,1);
    await menu(stack);
    await single(action('selected',10),8,'manage-items',105,10);
    assert.equal(writes.at(-1).body.autoBag,true);
    assert(await el('#send-prefer-bag').isChecked());
    await menu(gear);
    await single(action('online',1000),7,'manage-items',201,1);
    assert.deepEqual(writes.at(-1).body.equipment,{upgradeLevel:0,amplifyType:0,forgingLevel:0});
    assert.equal(templates.filter(id=>id===201).length,1,'反复打开装备应复用同一模板');
    full = true;
    await menu(stack);
    await post(action('online',1000),'stackable-mail');
    assert.deepEqual(writes.slice(-2).map(w=>[w.key,w.body.count]),
        [['characters/7/manage-items',100],['characters/7/stackable-mail',100]]);
    assert.match(await el('.gm-feedback p').textContent(), /风行者.*100/);
    await menu(gear);
    await post(action('online',10),'equipment-mail');
    assert.deepEqual(writes.slice(-2).map(w=>[w.key,w.body.count]),
        [['characters/7/manage-items',1],['characters/7/equipment-mail',1]]);
    full = false;
    await el('#send-recipient').selectOption('online');
    assert(await el('#send-prefer-bag').isDisabled());
    await menu(stack);
    await single(action('selected',100),8,'stackable-mail',105,100);
    assert.equal(await el('#send-recipient').inputValue(),'online');
    await el('#send-recipient').selectOption('all');
    await gear.locator('.stack-quantity').fill('4');
    await single(gear.locator('.send-online'),7,'equipment-mail',201,4);
    assert.equal(await el('#send-recipient').inputValue(),'all');
    await gear.locator('.send-equipment-action').click();
    await el('#mail-overlay').waitFor();
    assert.equal(await el('#equipment-count').inputValue(),'4');
    await click('#mail-cancel');
    await menu(gear);
    await single(action('online',100),7,'equipment-mail',201,9);
    assert.equal(await el('#send-recipient').inputValue(),'all');
    assert.equal(await page.locator('.gm-confirm-host').count(),0,'快捷单发不走群发确认');
    // 常规发送仍按顶部范围群发，取消确认不会产生写请求。
    await el('#send-recipient').selectOption('online');
    await stack.locator('.write').click();
    await el('#equipment-count').fill('100');
    const beforeCancel = writes.length;
    await click('#equipment-send');
    dialogs.push(await answerConfirm(page,false));
    assert.match(dialogs.at(-1), /在线角色.*100/);
    assert.equal(writes.length,beforeCancel,'取消群发没有写入');
    if (await el('#mail-overlay').isVisible()) await click('#mail-cancel');
    await el('#send-recipient').selectOption('current');
    assert(await el('#send-prefer-bag').isChecked());
    await el('#send-prefer-bag').uncheck();
    await menu(stack);
    await single(action('online',1000),7,'stackable-mail',105,100);
    await menu(gear);
    await single(action('selected',10),8,'equipment-mail',201,9);
    // 无人在线时保留四档灰色占位，原选中角色的快捷按钮仍可直接发放。
    characters[0].online = characters[2].online = false;
    await page.evaluate(()=>GmTargets.reload());
    for (const row of [stack,gear]) await row.locator('.send-online:disabled').waitFor();
    await menu(stack);
    const unavailable = popup.locator('[data-recipient="online"] > button:disabled');
    assert.equal(await unavailable.count(),4);
    const beforeDisabled = writes.length;
    const gray = await unavailable.evaluateAll(buttons=>{
        // 将主题色统一转成 RGB，允许偏冷的灰色，但不能沿用绿色在线名。
        const ctx=document.createElement('canvas').getContext('2d');
        return buttons.map(button=>{
            ctx.fillStyle=getComputedStyle(button.querySelector('strong')).color;
            ctx.fillRect(0,0,1,1);
            const [r,g,b]=ctx.getImageData(0,0,1,1).data;
            button.click();
            return Math.max(r,g,b)-Math.min(r,g,b)<=48;
        });
    });
    assert.deepEqual(gray,[true,true,true,true],'无人在线的四档名字应为灰色');
    assert.equal(writes.length,beforeDisabled,'禁用入口不能触发发送');
    await single(action('selected',10),8,'stackable-mail',105,10);
    characters[0].online = characters[2].online = true;
    await page.evaluate(()=>GmTargets.reload());
    await menu(stack);
    await single(action('online',1),7,'stackable-mail',105,1);
    await el('#send-prefer-bag').check();
    // 等待模板时原在线角色被替换，本地编号未变但 CID 已改变。不可发给替换角色或回退到选中角色。
    const potion = el('#stack-results [data-item-id="106"][data-kind="stackable"]');
    let releasePotion;
    await page.route('**/api/items/106', route => {
        releasePotion = () => route.fulfill({json:{
            id:106,kind:'stackable',name:'恢复药',grant:'mail',grantable:true,maximumCount:50
        }});
    });
    const beforeChange = writes.length;
    const waiting = page.waitForRequest(r=>r.url().endsWith('/items/106'));
    await menu(potion);
    await action('online',10).click();
    await waiting;
    const originalCID = characters[0].cid;
    characters[0].cid = '9007199254740993';
    await page.evaluate(()=>GmTargets.reload());
    await releasePotion();
    await page.waitForFunction(()=>GmSendSearch.read('items/106').id===106 &&
        !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    assert.equal(writes.length,beforeChange,'收件人身份改变时必须取消，不能向其他角色写入');
    assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter()?.id),8);
    assert(await page.evaluate(()=>window.quickSelectionLog.every(id=>id===8)));
    characters[0].cid = originalCID;
    await page.evaluate(()=>GmTargets.reload());
    await el('#send-avatar').check();
    await idle();
    await menu(el('#stack-results tbody tr[data-item-id="202"]'));
    await action('online',1000).click();
    await el('#equipment-avatar-ability').waitFor();
    assert.equal(await el('#mail-target').innerText(),'风行者');
    assert.equal(await el('#equipment-count').inputValue(),'255');
    assert.equal(writes.length,beforeChange,'多属性时装必须先让用户选择属性');
    await click('#mail-cancel');
    await click('#send-all');
    await idle();
    // 自定义 ID 和列表发送共用同一个表单。未输入 ID 时可以先填写数量。
    const sharedForm = await el('#mail-form').elementHandle();
    const beforeCustom = writes.length;
    assert.equal(await el('#send-custom svg').count(),0);
    assert.doesNotMatch(await el('#send-custom').innerText(),/#/);
    await click('#send-custom');
    assert.deepEqual(await page.getByRole('dialog').evaluateAll(nodes=>nodes.map(node=>node.querySelector("form")?.id)),['mail-form']);
    assert(await sharedForm.evaluate(form=>form===document.getElementById('mail-form')));
    for (const id of ['mail-target','equipment-count','send-code'])
        assert(await el('#mail-form #'+id).isVisible(),id+' 应在打开自定义 ID 时立即可见');
    assert.equal(await el('#mail-target').innerText(),'林间');
    assert(await el('#mail-target .gm-role-portrait').isVisible());
    assert(await el('#mail-form .mail-dialog-header').evaluate(el=>getComputedStyle(el).backgroundColor!==getComputedStyle(el.parentElement).backgroundColor));
    const steps = el('#mail-form .mail-field:has(#equipment-count) + .arad-range .arad-presets');
    await steps.waitFor();
    const quantities = await steps.locator("button").evaluateAll(buttons=>buttons.map(button=>Number(button.dataset.count)));
    assert.deepEqual(quantities,[1,10,100,1000,10000,1000000],"快捷数量与滑块只能共用一组预设");
    assert.equal(await el('#send-code').inputValue(),'');
    assert(await el('#send-code').isEditable());
    assert(await el('#equipment-send').isDisabled());
    await el('#equipment-count').fill('12');
    assert(await el('#equipment-send').isDisabled());
    await el('#send-code').fill('105');
    await el('#mail-item-name').filter({hasText:'材料包'}).waitFor();
    await el('#equipment-send:enabled').waitFor();
    assert.equal(await el('#equipment-count').inputValue(),'12');
    await el('#send-code').clear();
    assert(await el('#equipment-send').isDisabled());
    assert.equal(await el('#mail-item-name').filter({hasText:'材料包'}).isVisible(),false);
    await click('#mail-cancel');
    await el('#mail-overlay').waitFor({state:'hidden'});
    await stack.locator('.write').click();
    await el('#mail-item-name').filter({hasText:'材料包'}).waitFor();
    assert(await sharedForm.evaluate(form=>form===document.getElementById('mail-form')));
    assert.equal(await el('#send-code').inputValue(),'105');
    assert(await el('#send-code').isEditable());
    await el('#equipment-send:enabled').waitFor();
    await click('#mail-cancel');
    await el('#mail-overlay').waitFor({state:'hidden'});
    assert.equal(writes.length,beforeCustom,'清空编号和取消发送不应产生写请求');
    await click('#send-custom');
    await el('#send-code').fill('0');
    assert(await el('#equipment-send').isDisabled());
    await el('#send-code').fill('999');
    await el('#mail-state').filter({hasText:'不能发放'}).waitFor();
    assert(await el('#equipment-send').isDisabled());
    // 先查一个返回很慢的编号，再立即换成时装，旧响应不得覆盖新表单。
    let reply;
    await page.route('**/api/items/700', route => { reply = () => route.fulfill({json:{
        id:700,kind:'stackable',name:'旧物品',grant:'mail',grantable:true,maximumCount:100
    }}); });
    await Promise.all([page.waitForRequest(r=>r.url().endsWith('/items/700')), el('#send-code').fill('700')]);
    await el('#send-code').fill('202');
    await el('#equipment-avatar-ability').waitFor();
    await reply();
    await page.waitForFunction(()=>GmSendSearch.read('items/700').id === 700);
    assert.equal(await el('#mail-item-name').textContent(),'试炼礼帽');
    await el('#send-code').fill('201');
    await el('#equipment-upgrades').waitFor();
    await el('#equipment-upgrade').fill('8');
    await grant(el('#equipment-send'));
    assert.deepEqual(writes.at(-1).body.equipment,{upgradeLevel:8,amplifyType:0,forgingLevel:0});
    await el('#send-prefer-bag').uncheck();
    await click('#send-custom');
    await el('#send-code').fill('105');
    await click('#mail-form .mail-field:has(#equipment-count) + .arad-range [data-count="100"]');
    await sent(el('#equipment-send'));
    assert.deepEqual([writes.at(-1).body.itemId,writes.at(-1).body.count],[105,100]);
    assert.equal(await el('#send-prefer-bag').isChecked(),false);
    assert.equal(await el('#send-recipient').inputValue(),'current');
    // 同一普通发送弹窗内改 ID 后，应按新模板提交，数量和收件人不丢失。
    await stack.locator('.write').click();
    await el('#equipment-count').fill('6');
    await el('#send-code').fill('106');
    await el('#equipment-send:enabled').waitFor();
    await sent(el('#equipment-send'));
    assert.deepEqual([writes.at(-1).body.itemId,writes.at(-1).body.count],[106,6]);
    await el('#send-recipient').selectOption('online');
    await stack.locator('.write').click();
    await el('#equipment-count').fill('10');
    await post(el('#equipment-send'),'mail-broadcast');
    assert.equal(writes.at(-1).body.scope, 'online');
    assert.equal(writes.at(-1).body.count, 10);
    assert.equal(await el('#send-recipient').inputValue(),'online');
    assert.equal(await el('#send-prefer-bag').isChecked(),false);
    await el('#send-recipient').selectOption('all');
    await click('#send-custom');
    await el('#send-code').fill('105');
    await click('#mail-form .mail-field:has(#equipment-count) + .arad-range [data-count="10"]');
    await post(el('#equipment-send'),'mail-broadcast');
    assert.equal(writes.at(-1).body.scope, 'all');
    assert.match(dialogs.at(-1),/全部角色/);
    // 同一挂载点跨断点切换列，不能排出第二张表或丢掉业务按钮。
    await el('#send-recipient').selectOption('current');
    await click('#send-all');
    const writesBeforeResize = writes.length;
    for (const [width,columns] of [[320,4],[1536,8]]) {
        await page.setViewportSize({width,height:900});
        await page.waitForFunction(n=>{
            const grid = document.querySelector('#stack-results');
            const row = grid.querySelector('tr[data-item-id="105"]');
            if (!row || grid.querySelectorAll('.vxe-header--column').length !== n) return false;
            const bounds = grid.getBoundingClientRect();
            return ['.write','.send-online','.stack-quantity'].every(selector=>{
                const rect = row.querySelector(selector)?.getBoundingClientRect();
                return rect?.width > 0 && rect.left >= bounds.left && rect.right <= bounds.right + 1;
            });
        },columns);
        assert.equal(await el('#stack-results .vxe-grid').count(),1);
        await stack.locator('.write').click();
        await el('.gm-modal-frame #mail-form #send-code').waitFor();
        assert.equal(await el('#send-code').inputValue(),'105');
        assert.equal(await el('#mail-form').count(),1);
        await click('#mail-cancel');
        await el('.gm-modal-host').waitFor({state:'detached'});
    }
    assert.equal(writes.length,writesBeforeResize);
    assert.deepEqual(errors, []);
    console.log('GM 统一发放通过，含筛选收藏、右键指定收件人、快捷数量上限、收件人变更保护、入包与回退、装备属性及常规群发。');
}

(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode = 1;});
