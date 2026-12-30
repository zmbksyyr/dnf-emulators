'use strict';
const {answerConfirm} = require('./GmConfirm.cjs');
// Headless, fully intercepted browser test. No real accounts, mailbox, host or client.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const {chromium} = require('playwright');

async function check(browser) {
    const root = path.resolve(__dirname, '../Server/GmWeb');
    const page = await browser.newPage({viewport:{width:1536, height:920}, serviceWorkers:'block'});
    const errors = [], writes = [], replies = [], reads = [];
    const shot = async name => {
        if (process.env.GM_SHOTS) await page.screenshot({path:path.join(process.env.GM_SHOTS, name+'.png'), animations:'disabled'});
    };
    page.setDefaultTimeout(4500);
    page.on('pageerror', err => { errors.push(err.message); console.error(err); });
    const account = {uid:'9007199254740993', accountId:1, accountName:'测试账号'};
    const other = {uid:'91234', accountId:2, accountName:'冒险家'};
    const role = {classId:1, level:90, experience:20, cera:12, gold:1000, revision:'12'};
    const characters = [
        {...role, ...account, id:7, name:'风行者', online:true, cid:'9223372036854775807'},
        {...role, ...account, id:8, name:'林间', online:false, cid:'882211'},
        {...role, ...other, id:9, name:'星之旅人', online:false, cid:'724001'}
    ];
    const repliesByPath = {
        setup:{configured:true, launcherManaged:true},
        status:{configured:true, serverRunning:true, databaseAvailable:true, gmApi:'ready',
            nativeEditing:true, onlineAdminReady:true, onlineMailReady:true},
        capabilities:{items:[{key:'dungeon.difficulty-catalog',implemented:true},{key:'dungeon.unlock',implemented:true}]},
        characters, accounts:[account, other],
        'dungeon-difficulty/catalog':{prepared:true,total:1,enterable:1,difficulties:['普通','冒险','勇士','王者','地狱'],
            dungeons:[{id:41,name:'战斗迷宫',category:'ordinary',prepared:true,enterable:true,declared:[],monsters:5,supported:[0,1]}]},
        'dungeon-difficulty/details':{prepared:true,details:[{id:41,prepared:true,mazes:[{index:0,ordinary:true,questIds:[55],maps:9}],
            worldmaps:[12],namedMonsters:[210]}]},
        'characters/7/dungeon-difficulty':{dungeonId:41,name:'战斗迷宫',rule:'prepared',ruleNote:'依据本服迷宫',
            supported:[0,1],cleared:[0],clears:[{difficulty:0,count:1,last:1700000000}],unlockable:[],editable:false,
            difficulties:['普通','冒险','勇士','王者','地狱']},
        'stackable-types':[{type:'etc',count:1200}, {type:'waste',count:312},{type:'booster',count:55}],
        'resource-progress':{state:'idle'}, 'item-labels':{}, equipment:{items:[],total:0}
    };
    await page.route('**/*', route => {
        const req = route.request(), url = new URL(req.url());
        if (url.origin !== 'http://127.0.0.1') return route.abort();
        const key = url.pathname.slice(5);
        if (req.method() !== 'GET') {
            writes.push({key, body:req.postDataJSON(), header:req.headers()['x-gm-request']});
            const status = replies.shift() || 'Granted';
            return status === 'abort' ? route.abort() : route.fulfill({json:{status,queued:status==='Queued'}});
        }
        if (url.pathname.startsWith('/api/')) {
            reads.push(key);
            let json = repliesByPath[key];
            if (key === 'roster') json = {accounts:repliesByPath.accounts,characters:repliesByPath.characters};
            if (key.endsWith('/progress')) json = {level:90,revision:'12'};
            if (key.endsWith('/mail') || key.endsWith('/inventory')) json ??= [];
            if (key === 'stackables') {
                const offset = Number(url.searchParams.get('offset'));
                json = {total:1200, items:Array.from({length:30},(_,i)=>({id:offset+i+1,type:'etc',name:'冒险家成长礼盒 '+(offset+i+1)}))};
            }
            if (/^items\/\d+$/.test(key)) {
                const id = Number(key.slice(6));
                json = {id,kind:'stackable',grant:'mail',grantable:id!==999,maximumCount:100,name:'物品 '+id};
            }
            return json ? route.fulfill({json}) : route.fulfill({status:404,json:{error:'测试未配置此项'}});
        }
        const file = path.resolve(root, url.pathname.slice(1) || 'index.html');
        return file.startsWith(root + path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
    });
    const loc = selector => page.locator(selector);
    const click = selector => loc(selector).click();
    const loaded = () => page.waitForFunction(() => window.GmBatch && window.DNF100GMContext.getCharacter()?.id===7);
    const idle = () => page.waitForFunction(() => !document.querySelector('#batch-close').disabled);
    const currentId = () => page.evaluate(() => DNF100GMContext.getCharacter()?.id);
    const preference = key => page.evaluate(k=>localStorage.getItem('gm-layout-'+k),key);
    const sizeNow = async selector => Number(await loc(selector).getAttribute('aria-valuenow'));
    async function drag(selector, dx, dy, touch = false) {
        await loc(selector).hover();
        const box = await loc(selector).boundingBox();
        const x = Math.round(box.x+box.width/2), y = Math.round(box.y+box.height/2);
        if (touch) {
            const session = await page.context().newCDPSession(page);
            try {
                await session.send('Emulation.setTouchEmulationEnabled',{enabled:true});
                await session.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
                await session.send('Input.dispatchTouchEvent',{type:'touchMove',touchPoints:[{x:x+dx,y:y+dy}]});
                await session.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
            } finally {
                await session.send('Emulation.setTouchEmulationEnabled',{enabled:false});
                await session.detach();
            }
        } else {
            await page.mouse.move(x,y);
            await page.mouse.down();
            await page.mouse.move(x+dx,y+dy,{steps:3});
            await page.mouse.up();
        }
    }
    async function checkStripes(selector) {
        await page.mouse.move(0,0);
        const colors=await loc(selector).evaluateAll(rows=>rows.map(row=>getComputedStyle(row).backgroundColor));
        assert.notEqual(colors[0],colors[1],selector+" 隔行底色应不同");
        if(colors.length>2) assert.equal(colors[0],colors[2],selector+" 奇数行底色应一致");
    }
    const pinTargets = async () => {
        await page.keyboard.press('Alt+k');
        await click('#gm-role-picker[open] #gm-target-pin');
        await loc('#workspace > #gm-targets').waitFor();
        assert(await loc('#gm-role-picker').isHidden());
    };
    await page.goto('http://127.0.0.1/');
    await loaded();
    assert.equal(await loc('#gm-log').isVisible(),false);
    assert(await loc('#workspace > #gm-targets').isVisible());
    assert.equal((await loc('#gm-targets').boundingBox()).width,216);
    await drag('#gm-role-width',64,20);
    assert.equal(await sizeNow('#gm-role-width'),280);
    assert.equal(await preference('roleWidth'),'280');
    await loc('#gm-role-width').press('ArrowLeft');
    assert.equal(await preference('roleWidth'),'264');
    await drag('#gm-role-width',-120,0);
    assert.equal(await sizeNow('#gm-role-width'),200);
    await drag('#gm-role-width',360,0);
    assert.equal(await sizeNow('#gm-role-width'),420);
    await loc('#gm-role-width').dblclick();
    assert.equal(await sizeNow('#gm-role-width'),216);
    assert.equal(await preference('roleWidth'),'');
    await page.keyboard.press('Alt+k');
    assert(await loc('#workspace #search').evaluate(el=>document.activeElement===el));
    assert(await loc('#gm-role-picker').isHidden());
    assert.equal(await loc('.gm-target-account .gm-target-no').last().textContent(),'2');
    assert.equal(await loc('.gm-target-role .gm-target-no').last().textContent(),'3');
    assert.equal(await loc('#gm-target-caption').textContent(),'职业');
    assert.equal(await loc('.gm-target-role .gm-target-caption').first().textContent(),'格斗家（女）');
    assert.equal(await loc('.gm-target-role .gm-target-no').last().evaluate(el=>getComputedStyle(el).filter),'grayscale(1)');
    assert.equal(await loc('.gm-target-role .gm-target-no').first().evaluate(el=>getComputedStyle(el).borderColor),
        await loc('.gm-target-account .gm-target-name-text').first().evaluate(el=>getComputedStyle(el).color));
    assert(await loc('.gm-target-role.active .gm-target-no').isVisible());
    assert(await loc('#gm-accounts').evaluate(el=>el.scrollWidth<=el.clientWidth));
    assert(await loc('#gm-target-roles').evaluate(el=>el.scrollWidth<=el.clientWidth));
    await checkStripes('#gm-accounts li');
    assert(await loc('#gm-target-roles li').first().evaluate(el=>getComputedStyle(el,'::after').content.includes('counter(')));
    assert.equal(await loc('.vb-navigation .ui-icon, .arad-overview-side .ui-icon').count(),0);
    await loc('.gm-target-account').first().click({button:'right'});
    await loc('#gm-target-menu').getByText('复制账号 UID',{exact:true}).waitFor();
    await page.keyboard.press('Escape');
    await loc('.gm-target-role').last().click({button:'right'});
    await loc('#gm-target-menu').getByText('邮件管理',{exact:true}).click();
    assert.equal(await currentId(),9);
    assert.equal(await loc('[data-panel=mail]').isVisible(),true);
    await loc('.gm-target-role').first().click();
    await click('[aria-controls=gm-accounts]');
    assert.equal(await loc('#gm-accounts').isVisible(),false);
    await click('[aria-controls=gm-accounts]');
    const firstHeight = await loc('#gm-accounts').evaluate(node=>node.parentElement.offsetHeight);
    await loc('#gm-target-divider').press('ArrowDown');
    assert((await loc('#gm-accounts').evaluate(node=>node.parentElement.offsetHeight)) > firstHeight);
    const share = await sizeNow('#gm-target-divider');
    await drag('#gm-target-divider',0,64,true);
    assert.ok(await sizeNow('#gm-target-divider')>share, '触屏上下拖动账号与角色分隔条');
    assert.equal(Number(await preference('account-share')),await sizeNow('#gm-target-divider'));
    await loc('#gm-target-divider').dblclick();
    assert.equal(await preference('account-share'),'0');
    assert(!reads.includes('characters/8/progress'), 'do not load a progress report for unselected characters');
    repliesByPath['characters/7/mail']=Array.from({length:100},(_,i)=>({id:String(100-i), known:true, itemName:'物品-'+(100-i),itemId:i+1,count:1,createdAt:1700000000}));
    repliesByPath.characters=characters.map(row=>row.id===7?{...row,revision:'13',gold:995}:row);
    await page.waitForFunction(()=>document.querySelector('#mail-total-count').textContent==='100');
    await page.waitForFunction(()=>document.querySelector('#mail-page-input').max>1);
    assert.equal(await page.evaluate(()=>DNF100GMContext.getCharacter().gold),995);
    const visible = await loc('#mail-records tbody tr').count();
    assert(visible>0 && visible<100);
    await checkStripes('#mail-records tbody tr');
    await click('#mail-next');
    assert.equal(await loc('#mail-records .mail-ordinal').first().textContent(),String(visible+1));
    await loc('#mail-page-input').fill('3');
    await loc('#mail-page-input').press('Enter');
    assert.equal(await loc('#mail-records .mail-ordinal').first().textContent(),String(visible*2+1));
    await loc('#mail-query').fill('物品-100');
    assert.equal(await loc('#mail-records tbody tr').count(),1);
    assert.equal(await loc('#mail-page-input').inputValue(),'1');
    await loc('#mail-query').fill('');
    await shot('mail');
    assert(await loc('.mail-table-wrap').evaluate(el=>el.scrollHeight<=el.clientHeight+1));
    const go = async title => {
        const nav = page.locator('.vb-navigation');
        await nav.getByRole('searchbox',{name:'查找功能'}).fill(title);
        await nav.getByRole('menuitem',{name:title,exact:true}).click();
    };
    const more = async name => {
        await click('.vb-more button');
        await page.getByRole('menuitem',{name,exact:true}).click();
    };
    await go('副本难度');
    await loc('.dungeon-rows button').getByText('细节',{exact:true}).click();
    await page.waitForFunction(()=>document.querySelector('.dungeon-detail')?.textContent.includes('关联任务 55'));
    await loc('.dungeon-rows button').getByText('难度记录',{exact:true}).click();
    await page.waitForFunction(()=>document.querySelector('#dungeon-unlock-rows').textContent.includes('1 条'));
    assert.equal(await loc('#dungeon-unlock-submit').isVisible(),false);
    await page.keyboard.press('Escape');
    await go('物品发送');
    await loc('#stack-results .gm-add-item').first().waitFor();
    await shot('catalog');
    assert(await loc('#workspace > #gm-targets').isVisible());
    assert.equal(await loc('.gm-target-account').count(),2);
    assert.equal(await loc('.gm-target-role').count(),3);
    await click('#gm-target-online');
    assert.equal(await loc('.gm-target-account').count(),1);
    assert.equal(await loc('.gm-target-role').count(),1);
    await click('#gm-target-online');
    await loc('#search').fill('林间，uid 91234');
    assert.equal(await loc('.gm-target-account').count(),2);
    assert.equal(await loc('.gm-target-role').count(),2);
    await loc('.gm-target-account').last().click();
    assert.equal(await loc('.gm-target-role').count(),1);
    await click('#gm-target-all');
    assert.equal(await loc('.gm-target-role').count(),2);
    // 上线后自动变成在线，不用刷新，也不改当前目标。
    repliesByPath.characters = characters.map(row => row.id === 9 ? {...row, online:true} : row);
    await page.waitForFunction(() => document.querySelectorAll('.gm-target-role .online').length === 1);
    assert.equal(await currentId(),7);
    await loc('#search').fill('CID:724001');
    assert.equal(await currentId(),7);
    await click('.gm-target-role');
    assert.equal(await currentId(),9);
    await loc('#search').fill('');
    await loc('#stack-page-input').fill('5');
    await loc('#stack-page-input').press('Enter');
    await page.waitForFunction(() => !/礼盒 1(?!\d)/.test(document.querySelector('#stack-results tbody tr').textContent) && document.querySelector('#stack-page-input').value === '5');
    await loc('.gm-add-item').first().click();
    await page.waitForFunction(() => document.querySelector('#batch-badge').textContent==='1');
    await click('#batch-open');
    await loc('#batch-code').fill('999');
    await click('#batch-code-form button[type=submit]');
    await idle();
    assert.match(await loc('#batch-feedback').textContent(), /不支持/);
    await loc('#batch-code').fill('490014471');
    await loc('#batch-count').fill('3');
    await click('#batch-code-form button[type=submit]');
    await idle();
    await click('#batch-paste');
    await loc('#batch-text').fill('490014471 2\n490014512\t1');
    await click('#batch-append');
    await idle();
    assert.match(await loc('#batch-summary').textContent(), /3 种 · 7 件/);
    await loc('#batch-name').fill('测试成长礼');
    await click('#batch-save');
    await click('.gm-preset.is-active .gm-star');
    await click('#batch-pin');
    await click('#batch-stars');
    assert.equal(await loc('.gm-preset').count(),1);
    await page.reload();
    await loaded();
    await loc('#workspace > #gm-targets').waitFor();
    await go('角色总览');
    await more('收藏');
    await click('#batch-presets');
    await click('#batch-stars');
    await click('.gm-preset-load');
    assert.equal(await loc('#batch-name').inputValue(), '测试成长礼');
    assert.match(await loc('#batch-target').textContent(), /风行者/);
    assert.match(await loc('#batch-list').textContent(), /置顶/);
    await loc('#batch-name').fill('新名称');
    await click('#batch-save');
    const savedCount = await loc('.gm-preset').count();
    await click('#batch-copy');
    await answerConfirm(page,false,'取消保存');
    assert.equal(await loc('#batch-name').inputValue(),'新名称');
    assert.equal(await loc('.gm-preset').count(),savedCount);
    await click('#batch-copy');
    await answerConfirm(page,true,'副本');
    assert.equal(await loc('#batch-name').inputValue(), '副本');
    await click('#batch-delete');
    await answerConfirm(page);
    assert.equal(await loc('.gm-preset').count(), 2);
    await loc('#batch-file').setInputFiles({name:'测试.txt',mimeType:'text/plain',buffer:Buffer.from('490014512\t1\r\n490014471\t5\r\n')});
    await answerConfirm(page);
    await page.waitForFunction(() => document.querySelector('#batch-name').value === '测试');
    assert.match(await loc('#batch-summary').textContent(), /2 种 · 6 件/);
    const received = page.waitForEvent('download');
    await click('#batch-export');
    const exported = fs.readFileSync(await (await received).path());
    const file = JSON.parse(exported);
    assert.equal(file.name, '测试');
    assert.deepEqual(file.items.map(row=>[row.itemId,row.count]),[[490014512,1],[490014471,5]]);
    await loc('#batch-file').setInputFiles({name:'导入.json',mimeType:'application/json',buffer:exported});
    await answerConfirm(page);
    await page.waitForFunction(() => !document.querySelector('#batch-close').disabled &&
        document.querySelector('#batch-feedback').textContent.includes('已导入'));
    await loc('#batch-rows .vxe-body--row').nth(1).waitFor();
    assert.equal(await loc('#batch-rows .vxe-body--row').count(),2);
    await loc('.gm-preset-load').filter({hasText:'冒险家回归'}).click();
    await answerConfirm(page);
    await loc('#batch-rows .vxe-body--row').nth(8).waitFor();
    assert.equal(await loc('#batch-rows .vxe-body--row').count(), 9);
    await checkStripes('#batch-rows .vxe-body--row');
    assert.match(await loc('#batch-summary').textContent(), /9 种 · 13 件/);
    const firstBatch = loc('#batch-rows .vxe-body--row').first();
    await loc('#batch-rows .vxe-table--header-wrapper').waitFor();
    assert.equal(await firstBatch.locator('.col--seq').innerText(),'1');
    assert.equal(await firstBatch.evaluate(row=>getComputedStyle(row).display),'table-row');
    await shot('batch');
    await page.setViewportSize({width:320,height:820});
    await loc('#batch-rows .vxe-table--header-wrapper').waitFor({state:'hidden'});
    assert.equal(await firstBatch.evaluate(row=>getComputedStyle(row).display),'grid');
    assert(await firstBatch.evaluate(row=>{
        const icon = row.querySelector('.batch-item').getBoundingClientRect();
        const quantity = row.querySelector('input').getBoundingClientRect();
        const remove = row.querySelector('button').getBoundingClientRect();
        return quantity.width>0 && icon.right<=quantity.left && quantity.bottom<=remove.top && remove.right<=innerWidth;
    }),"手机清单的物品、数量与操作控件不能互相遮挡");
    await shot('batch-mobile');
    await page.setViewportSize({width:1536,height:920});
    await loc('#batch-rows .vxe-table--header-wrapper').waitFor();
    assert.equal(writes.length,0);
    await click('#batch-send');
    await answerConfirm(page,false);
    assert.equal(writes.length,0);
    replies.push('Granted','Queued','abort');
    await click('#batch-send');
    await answerConfirm(page);
    await idle();
    assert.equal(writes.length,3);
    await loc('#batch-rows .vxe-body--row[data-state=unknown]').waitFor();
    assert.equal(await loc('#batch-rows .vxe-body--row[data-state=unknown]').count(),1);
    await click('#batch-send');
    await answerConfirm(page);
    await idle();
    assert.equal(writes.length,10);
    assert.deepEqual(writes[2], writes[3]);
    assert.equal(new Set(writes.map(w=>w.body.requestId)).size,9);
    assert.equal(writes.at(-1).body.count,5);
    assert(writes.every(w=>w.header==='1' && w.key==='characters/7/stackable-mail'));
    assert(await loc('#batch-send').isDisabled());
    await click('#batch-close');
    await more('操作日志');
    assert.equal(await loc('#gm-log-rows li').count(),10);
    await page.evaluate(()=>document.documentElement.dataset.theme='light');
    await shot('log');
    assert.equal(await loc('#gm-log').isVisible(), true);
    const logHeight = await sizeNow('.gm-log-drag');
    await drag('.gm-log-drag',0,-48);
    assert.equal(await sizeNow('.gm-log-drag'),logHeight+48);
    assert.equal(Number(await preference('logHeight')),logHeight+48);
    await loc('.gm-log-drag').press('ArrowDown');
    assert.equal(Number(await preference('logHeight')),logHeight+24);
    await loc('.gm-log-drag').press('ArrowDown');
    await click('#gm-log-hide');
    assert.equal(await loc('#gm-log').isVisible(), false);
    await more('操作日志');
    assert.equal(await loc('#gm-log-rows').isVisible(), true);
    await click('#gm-log-clear');
    assert.equal(await loc('#gm-log-rows li[data-state]').count(),0);
    await click('#gm-log-hide');
    assert.equal(await loc('#gm-log').isVisible(), false);
    await click('#gm-target-collapse');
    assert.equal(await loc('#workspace > #gm-targets').count(),0);
    assert.equal(await page.evaluate(()=>localStorage.getItem("gm-layout-targets")),"closed");
    await click('#gm-target-expand');
    assert(await loc('#workspace > #gm-targets').isVisible());
    assert.equal(await page.evaluate(()=>localStorage.getItem("gm-layout-targets")),"open");
    await click('#gm-target-collapse');
    await pinTargets();
    await go('活动中心与网吧');
    assert.equal(await loc('#workspace > #gm-targets').count(),0);
    await go('物品发送');
    await page.setViewportSize({width:1000, height:720});
    await loc('#workspace > #gm-targets').waitFor();
    await page.setViewportSize({width:960, height:720});
    await loc('#gm-role-picker > #gm-targets').waitFor({state:'attached'});
    await click('.arad-character-open');
    await loc('#gm-role-picker[open]').waitFor();
    assert(await loc('#gm-target-pin').isHidden());
    assert(await loc('.arad-character-dialog #search').isVisible());
    await page.keyboard.press('Escape');
    await loc('#gm-role-picker').waitFor({state:'hidden'});
    await page.setViewportSize({width:425,height:810});
    await click('.arad-character-open');
    await loc('.gm-target-role').filter({hasText:'林间'}).click();
    await loc('#gm-role-picker').waitFor({state:'hidden'});
    assert.equal(await currentId(),8);
    await shot('narrow');
    assert.equal(writes.length,10);
    assert.deepEqual(errors,[]);
    console.log('GM workspace: targets, filters, paging, import, favorites, confirmations, partial retry and responsive layout passed.');
}
(async () => {
    const browser = await chromium.launch({channel:process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try { await check(browser); } finally { await browser.close(); }
})().catch(err => { console.error(err); process.exitCode = 1; });
