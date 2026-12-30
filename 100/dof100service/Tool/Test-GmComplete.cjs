'use strict';
const {answerConfirm} = require('./GmConfirm.cjs');
// No host, client or player data needed. All reads and writes are synthetic loopback responses.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');
const root = process.env.GM_TEST_WEBROOT ? path.resolve(process.env.GM_TEST_WEBROOT) : path.resolve(__dirname, '../Server/GmWeb');
const tabs = ['overview', 'equip-options', 'cargo', 'stackables', 'weiyang',
    'quests', 'mercenary', 'wedding', 'mail', 'wardrobe', 'gifts', 'clears', 'assist', 'save-values', 'event-center', 'guild-hall', 'market',
    'raid-progress', 'premiums', 'drop-rates', 'dungeon-rules', 'account-manager', 'hot-update', 'item-query', 'self-loop',
    'auction-bot', 'channel-manager', 'pickup-announce'];
const actions = ['grow', 'complete-quests', 'unlock-special-slots', 'set-sp', 'set-tp',
    'expertjob', 'creature-effect', 'reset-skills', 'reset-fatigue', 'pvp-exp', 'pvp-rank'];
const supported = ['character.growtype', 'quest.complete', 'character.unlock', 'character.set-sp',
    'character.set-tp', 'account.black-diamond', 'character.expertjob', 'character.expertjob.view',
    'give.creature-effect', 'character.creature-effect', 'character.reset-skills', 'character.fatigue',
    'character.pvp-exp', 'character.pvp-rank', 'give.weiyang', 'guild.hall', 'adventure.mercenary',
    'adventure.view', 'adventure.exp', 'character.equipment-options', 'account.premium', 'inventory.clear'];
const uid = '9007199254740993', cid = '9223372036854775807';
const status = {serverRunning: true, databaseAvailable: true, gmApi: 'ready', configured: true,
    onlineAdminReady: true, onlineMailReady: true};
const character = {id: 7, uid, cid, accountId: uid, accountName: 'alpha', name: 'Test', classId: 1,
    online: false, revision: '32', level: 60, gold: 900, experience: 25, cera: 100};

async function test(browser, nativeEditing, layoutWidth) {
    const small = layoutWidth < 1000;
    const page = await browser.newPage({serviceWorkers: 'block', hasTouch: small, isMobile: small,
        viewport: {width: layoutWidth || 1380, height: small ? 844 : 900}});
    const errorText = '该玩法尚未在测试后端接入';
    const missing = {status: 501, json: {error: errorText, notImplemented: true}};
    const errors = [], gets = [], writes = [], finished = [];
    page.on('pageerror', e => errors.push(e.message));
    page.setDefaultTimeout(layoutWidth ? 10000 : 5000);
    if (layoutWidth) {
        page.on('console', log => { if (log.type() === 'error' && /TypeError|ReferenceError|SyntaxError/.test(log.text())) errors.push(log.text()); });
        if (layoutWidth === 320) await page.addInitScript(() => localStorage.setItem('gm-arad-theme','dark'));
    }
    await page.exposeFunction('testFinished', event => finished.push(event));
    await page.addInitScript(() => document.addEventListener('dnf100:operation-finished', e => window.testFinished(e.detail)));
    const responses = {
        status: {...status, nativeEditing},
        setup: {configured: true, launcherManaged: true},
        capabilities: {maximumLevel: 100, maximumCera: 2147483647, items: supported.map(key => ({key, implemented: true}))},
        characters: [character], accounts: [{accountId: uid, uid, accountName: 'alpha'}],
        'characters/7/progress': {revision: '32', level: 60, activeSkillPage: 0,
            remainingSp: 200, maximumRemainingSp: 65535, minimumRemainingSp: 0,
            bonusTp: 12, totalTp: 47, maximumBonusTp: 65535, minimumBonusTp: 0,
            remainingTp: 37, minimumRemainingTp: 0, maximumRemainingTp: 65535,
            fatigueUsed: 30, fatigueLimit: 156, customizationUnlocked: true},
        'characters/7/inventory': [], 'characters/7/mail': [],
        'characters/7/cargo': {revision: '32', characterRevision: '32', items: [], editable: true,
            created: true, firstCapacity: 24, accountCapacity: 8, accountGold: 50, characterGold: 900},
        'equipment': {items: [], total: 0}, 'item-labels': {}, 'stackables': {items: [], total: 0},
        'stackable-types': [], 'resource-progress': {state: 'idle'},
        'drop-rates': {revision: '8', native: true, equipmentDropPercent: 100},
        gifts: [], 'gifts/settings': {dailyCharacterLimit: 3},
        'clears/settings': {broadcast:false, dungeonWhitelist:false, playerWhitelist:false, rules:[]}
    };
    let next;
    await page.route('**/*', route => {
        const req = route.request(), url = new URL(req.url());
        if (url.origin !== 'http://127.0.0.1') return route.abort();
        if (url.pathname.startsWith('/api/')) {
            const key = url.pathname.slice(5);
            if (req.method() === 'GET') {
                gets.push(key + url.search);
                return route.fulfill(Object.hasOwn(responses, key) ? {json: responses[key]} : missing);
            }
            writes.push({key, body: req.postDataJSON(), header: req.headers()['x-gm-request']});
            const reply = next ?? missing;
            next = null;
            return route.fulfill(reply);
        }
        const file = path.resolve(root, url.pathname.slice(1) || 'index.html');
        return file.startsWith(root + path.sep) && fs.existsSync(file)
            ? route.fulfill({path: file}) : route.fulfill({status: 404, body: ''});
    });
    await page.goto('http://127.0.0.1/');
    await page.waitForFunction(() => window.GmCapabilities?.loaded && window.DNF100GMContext?.getCharacter()?.id === 7);
    const native = nativeEditing === true;
    assert.equal((await page.locator('[data-panel=event-center] > .hint').textContent()).includes('只保存配置'), true);
    assert.equal((await page.locator('.drop-form > .hint').textContent()).includes('所有角色生效'), true);
    assert.equal(await page.locator('.drop-toolbar [type=submit]').textContent(), '保存并生效');
    const idle = () => page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    const navigation = page.locator('.vb-navigation');
    const search = navigation.getByRole('searchbox', {name:'查找功能', exact:true});
    const go = async tab => {
        if (small) await page.locator('[aria-label="打开功能导航"]').first().click();
        const title = await page.locator('.tool-navigation [data-tab="' + tab + '"]').getAttribute('data-gm-title');
        await search.fill(title);
        await navigation.getByRole('menuitem', {name:title, exact:true}).click();
        await page.locator('[data-panel="' + tab + '"]').waitFor({state: 'visible'});
        assert.equal(await page.locator('#tool-page').inputValue(), tab);
    };
    if (layoutWidth) {
        if (layoutWidth === 320) assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
        assert.deepEqual(await page.evaluate(()=>Object.keys(GmUI.pages).sort()), [...tabs].sort());
        for (const tab of tabs) {
            await go(tab);
            const panel = page.locator('[data-panel="'+tab+'"]');
            assert(await panel.evaluate(el => el.dataset.view === GmUI.pages[el.dataset.panel].view),
                tab+' 缺少公共页面定义');
            if (await panel.evaluate(el => !!GmUI.pages[el.dataset.panel].scope)) {
                assert.equal(await page.locator('#workspace > #gm-targets').count(),0,tab+' 全服页不应出现第二份玩家栏');
            }
            if (tab === 'save-values' && layoutWidth === 1440) {
                assert(await panel.evaluate(el=>el.querySelector('#sv-fields').getBoundingClientRect().left >=
                    el.querySelector('#sv-groups').getBoundingClientRect().right),'存档分类应位于编辑区左边');
            }
            if (tab === 'stackables') {
                assert(await panel.locator('#send-prefer-bag').isVisible(),layoutWidth+'px 优先入包必须可见');
                assert(await panel.locator('#batch-open').isVisible(),layoutWidth+'px 清单入口必须可见');
            }
            if (tab !== 'overview') {
                await page.locator('.vp-scope').waitFor({state:'visible'});
                assert((await page.locator('.vp-scope').innerText()).trim(), tab+' 缺少角色或范围');
                assert(await panel.evaluate(el => !!el.closest('.vp-card')), tab+' 未纳入功能页');
            }
            const subTabs = panel.locator('.vs-tabs [role="tab"]');
            for (const button of await subTabs.all()) {
                await button.click();
                assert.equal(await button.getAttribute('aria-selected'), 'true');
                assert.equal(await panel.locator('.vs-pane:visible').count(), 1, tab+' 的内容区应互斥');
            }
            const check = await panel.evaluate(async el => {
                await new Promise(resolve => requestAnimationFrame(()=>requestAnimationFrame(resolve)));
                const detail = document.querySelector('#detail');
                const issues = [];
                for (const node of [document.documentElement, detail, el, document.querySelector('.vb-bar')])
                    if (node.scrollWidth > node.clientWidth+1) issues.push([node.id || node.className,node.scrollWidth,node.clientWidth]);
                if (['stackables','mail'].includes(el.dataset.panel) && el.clientHeight < detail.clientHeight * .75)
                    issues.push(['列表高度',el.clientHeight,detail.clientHeight]);
                return issues;
            });
            assert.deepEqual(check, [], layoutWidth+'px '+tab+' 布局异常 '+JSON.stringify(check));
        }
        assert.deepEqual(errors, []);
        assert.equal(writes.length, 0, '页面和内部标签切换不应写入');
        const consistency = await page.evaluate(()=>{
            const panel = document.getElementById("content");
            const probe = document.createElement("span");
            probe.style.backgroundColor = "var(--gm-table-head)";
            document.body.append(probe);
            const color = getComputedStyle(probe).backgroundColor;
            probe.remove();
            const headers = [...panel.querySelectorAll("gm-grid .vxe-grid .vxe-header--column")];
            const native = [...document.querySelectorAll("dialog,table")].filter(el=>!el.closest("gm-grid .vxe-grid"));
            const wrong = headers.filter(el=>getComputedStyle(el).backgroundColor!==color)
                .map(el=>el.closest("[data-panel]")?.dataset.panel);
            const overlays = [...document.querySelectorAll("[data-gm-modal] > header,[data-gm-modal] > form > header,[data-gm-modal] > .progression-heading,#mail-form > .mail-dialog-header")];
            return { native:native.map(el=>el.outerHTML.slice(0,96)), wrong:[...new Set(wrong)], count:headers.length, dialogs:overlays.length,
                inconsistentDialogs:overlays.filter(el=>getComputedStyle(el).backgroundColor!==color).map(el=>el.parentElement.id),
                legacy:panel.querySelectorAll(".gm-ui-pager:not([hidden]):not(:has(.gm-ui-pages))").length };
        });
        assert.deepEqual(consistency.native,[],"不允许业务页另建原生表格或对话框");
        assert(consistency.count>0 && consistency.dialogs>0);
        assert.deepEqual(consistency.wrong,[],layoutWidth+"px 表头背景未使用主题色");
        assert.deepEqual(consistency.inconsistentDialogs,[],layoutWidth+"px 弹窗标题背景未使用主题色");
        assert.equal(consistency.legacy,0,"可见分页栏必须挂载 Vben Pagination");
        await page.close();
        console.log(layoutWidth+'px, '+tabs.length+' GM pages and settings tabs: PASS');
        return;
    }
    const stamp = (action, expected) => {
        const {key, body, header} = writes.at(-1);
        assert.equal(key, 'characters/7/' + action);
        assert.equal(header, '1');
        assert.match(body.requestId, /^[\da-f]{8}-[\da-f-]{27}$/i);
        assert.deepEqual({...body, requestId: null}, {requestId: null, revision: '32', ...expected});
    };
    if (nativeEditing === true) {
        assert.deepEqual(await page.locator('.tool-navigation [data-tab]').evaluateAll(els => els.map(e => e.dataset.tab).sort()), [...tabs].sort());
        assert.deepEqual(await page.locator('.progression-actions [data-progress-action]').evaluateAll(
            els => els.map(e => e.dataset.progressAction)), actions);
        assert.equal(await page.locator('.progression-actions [data-progress-action]:enabled').count(), actions.length);
        // The overview shortcut and sidebar route share a single, read-only-on-open tab.
        await page.locator('#premium-open').click();
        await page.locator('[data-panel="premiums"]').waitFor({state: 'visible'});
        assert.equal(await page.locator('[data-gm-modal][open]').count(), 0);
        assert.equal(await page.locator('#tool-page').inputValue(), 'premiums');
        assert.equal(await page.locator('#gm-work-tabs').getByText('会员契约',{exact:true}).count(), 1);
        for (const tab of tabs) await go(tab);
        await go('overview');
        assert.equal(writes.length, 0, 'navigation must never change state');
        await page.keyboard.press('Alt+k');
        await page.locator('#workspace #search:focus').waitFor();
        await page.locator('[data-adventure-account]').click();
        await page.waitForFunction(() => document.querySelector('#adventure-status').textContent.includes('测试后端'));
        assert.ok(gets.includes('accounts/' + uid + '/adventure'));
        assert.equal(await page.locator('#adventure-owner').textContent(), '账号 alpha');
        await page.keyboard.press('Escape');
    }
    const modal = page.locator('.arad-value-dialog[open]');
    const cera = page.locator('#cera');
    const submit = page.locator('#cera-form button[type=submit]');
    const beforeHiddenSubmit = writes.length;
    for (const id of ['gold','exp','level','cera'])
        await page.locator('#'+id+'-form').evaluate(form=>form.requestSubmit());
    await idle();
    assert.equal(writes.length,beforeHiddenSubmit,'关闭的数值弹窗不得提交');
    await page.locator('[data-tone=cera].arad-metric').click();
    await page.locator('#gold-form').evaluate(form=>form.requestSubmit());
    await idle();
    assert.equal(writes.length,beforeHiddenSubmit,'打开其他弹窗也不能提交隐藏表单');
    assert.equal(await cera.inputValue(), nativeEditing === false ? '' : '100');
    await cera.fill('135');
    if (nativeEditing === true) {
        for (const reply of [missing, {status: 200, json: {error: errorText, success: false}}]) {
            next = reply;
            await submit.click();
            await page.waitForFunction(() => document.querySelector('#cera-form .arad-value-response').textContent.includes('测试后端'));
            await idle();
            assert.ok(await modal.isVisible());
        }
        next = {status: 200, json: {}};
        await submit.click();
        await page.waitForFunction(() => document.querySelector('#cera-form .arad-value-response').textContent.includes('未能确认'));
        await idle();
        assert.ok(await modal.isVisible());
        assert.ok(!finished.some(event => event.state === 'success'));
    }
    next = {json: {message: '测试保存成功'}};
    await submit.click();
    await modal.waitFor({state: 'hidden'});
    await idle();
    stamp('cera', nativeEditing === false ? {amount: 135} : {value: 135});
    if (nativeEditing === true) assert.deepEqual(writes.at(-1), writes.at(-2), 'retry the same unconfirmed request');
    if (nativeEditing === false) {
        assert.equal(await page.locator('[data-tone=gold].arad-metric').isEnabled(), true);
        assert.equal(await page.locator('[data-tone=level].arad-metric').isEnabled(), true);
    } else {
        await page.locator('.arad-metric[data-progress-action=set-tp]').click();
        await page.waitForSelector('#progression-submit:enabled');
        assert.equal(await page.locator('#progression-sp').inputValue(), '12');
        await page.locator('#progression-sp').fill('20');
        next = {json: {message: '测试保存成功'}};
        await page.locator('#progression-submit').click();
        await page.waitForSelector('#progression-submit', {state: 'hidden'});
        await idle();
        stamp('set-tp', nativeEditing ? {value: 20, bonus: true} : {value: 20});
    }
    if (native) {
        const progress = responses['characters/7/progress'];
        const grow = page.locator('.progression-actions [data-progress-action=grow]');
        const branch = page.locator('#progression-branch'), stage = page.locator('#progression-awakening');
        const saveGrow = page.locator('#progression-submit'), reason = page.locator('#progression-status');
        const openGrow = async patch => {
            Object.assign(progress, patch);
            await grow.click();
            await branch.waitFor({state: 'visible'});
        };
        const beforeGrow = writes.length;
        assert.equal(await grow.getAttribute('data-closed'), null);
        await openGrow({growType: 1, subGrowType: 1, growIssue: '请先处理进行中的觉醒任务。', editable: true,
            branches: [{id: 1, name: '气功师', awakenings: [0, 1, 2, 3]},
                {id: 2, name: '散打', awakenings: [0, 1, 2]}, {id: 3, name: '街霸', awakenings: [0]}]});
        assert.equal(await reason.textContent(), progress.growIssue);
        assert.ok(await saveGrow.isDisabled());
        await page.keyboard.press('Escape');
        await openGrow({growIssue: '', editable: false});
        // 当前版本支持在线转职；服务端未提供具体锁定原因时不应要求全服下线。
        assert.equal(await reason.textContent(), '暂时不能修改，请刷新后重试。');
        assert.ok(await saveGrow.isDisabled());
        await page.keyboard.press('Escape');
        await openGrow({editable: true});
        assert.equal(await branch.inputValue(), '1');
        assert.equal(await stage.inputValue(), '1');
        assert.ok(await saveGrow.isDisabled(), 'an unchanged target must not reset skills');
        assert.match(await page.locator('#progression-summary').textContent(), /两页.*技能栏.*决斗.*SP.*TP/);
        assert.deepEqual(await stage.locator('option:disabled').evaluateAll(opts => opts.map(o => o.value)), ['2', '3']);
        await stage.selectOption('0');
        assert.ok(await saveGrow.isEnabled());
        await stage.selectOption('1');
        assert.ok(await saveGrow.isDisabled());
        await branch.selectOption('3');
        assert.equal(await stage.inputValue(), '', 'never silently downgrade to an available stage');
        assert.ok(await saveGrow.isDisabled());
        await page.keyboard.press('Escape');
        await openGrow({growType: 0, subGrowType: 0});
        assert.equal(await branch.inputValue(), '', 'do not preselect the first branch for an unadvanced character');
        assert.ok(await stage.isDisabled());
        assert.ok(await saveGrow.isDisabled());
        assert.equal(writes.length, beforeGrow);
        await branch.selectOption('2');
        assert.deepEqual(await stage.locator('option').evaluateAll(opts => opts.map(o => o.value)), ['0', '1', '2']);
        await stage.selectOption('1');
        next = {json: {message: '测试保存成功'}};
        await saveGrow.click();
        await saveGrow.waitFor({state: 'hidden'});
        await idle();
        assert.equal(writes.length, beforeGrow + 1);
        stamp('grow', {value: 2, slot: 1});

        await go('drop-rates');
        await page.getByRole('button', {name: '倍率设置'}).click();
        await page.waitForSelector('[data-drop-key=equipmentDropPercent]:enabled');
        await page.locator('[data-drop-key=equipmentDropPercent]').fill('102');
        let confirmation;
        next = {json: {revision: '9', equipmentDropPercent: 102}};
        await page.locator('.drop-toolbar [type=submit]').click();
        confirmation = await answerConfirm(page);
        await page.waitForFunction(() => document.querySelector('.drop-toolbar [role=status]').textContent === '已保存并生效');
        assert.ok(confirmation.includes('保存全局掉落与疲劳') && confirmation.includes('对所有角色生效'));
        assert.equal(writes.at(-1).key, 'drop-rates');
        assert.equal(writes.at(-1).body.equipmentDropPercent, 102);
        assert.equal(writes.at(-1).body.revision, '8');

        const weapon = {itemId: 123, name: '测试剑', listType: 0, slot: 9, count: 1, category: '装备',
            instanceId: '146dddb6-7dc9-499e-8640-835672725001', revision: '33', onlineEditable: true, deletable: true,
            upgradeEditable: true, upgradeLevel: 3, forgingLevel: 2, canForge: true};
        const potion = {itemId: 456, name: '测试药', listType: 0, slot: 10, count: 8, category: '消耗品',
            instanceId: '146dddb6-7dc9-499e-8640-835672725002', revision: '33', onlineEditable: true, deletable: true};
        const replacement = '146dddb6-7dc9-499e-8640-835672725003';
        responses.characters = [{...character, online: true}];
        responses['characters/7/inventory'] = [weapon, potion,
            {...potion, slot: 11, instanceId: '1337', deletable: false, refusal: '不可删除'},
            {...potion, slot: 12, instanceId: '1338', listType: 1, category: '装扮'},
            {...potion, slot: 13, instanceId: '1339', onlineEditable: false}];
        responses['items/123'] = {id: 123, name: weapon.name, grant: 'mail', maximumCount: 1, grantable: true,
            reinforceMaximum: 31, forgeMaximum: 8};
        responses['items/456'] = {id: 456, name: potion.name, grant: 'mail', maximumCount: 9, grantable: true};
        await page.evaluate(() => refresh());
        await go('overview');
        await page.locator('.wb-inventory-open').click();
        const view = name => page.locator('[data-panel=overview] [data-inventory-view="' + name + '"]');
        assert.equal(await view('simulation').getAttribute('aria-pressed'), 'true');
        await view('list').click();
        assert.ok(await page.locator('#inventory-grid.is-list').isVisible());
        await view('grid').click();
        assert.equal(await view('grid').getAttribute('aria-pressed'), 'true');
        const tile = slot => page.locator('[data-inventory-key="0:' + slot + '"]');
        const remove = page.locator('#inventory-detail [data-inventory-delete]');
        await tile(13).click();
        assert.ok(await remove.isDisabled());
        await tile(9).click();
        const edit = page.locator('[data-inventory-upgrade]');
        const upgrade = page.locator('#inventory-upgrade-dialog');
        const level = upgrade.locator('[name=upgradeLevel]'), forge = upgrade.locator('[name=forgingLevel]');
        const save = upgrade.locator('[type=submit]');
        await edit.click();
        assert.equal(await level.inputValue(), '3');
        assert.equal(await forge.inputValue(), '2');
        assert.ok(await save.isDisabled());
        await level.fill('32');
        assert.ok(await save.isDisabled());
        await level.fill('10');
        await forge.fill('8');
        const before = writes.length;
        // A replacement in the same slot with the same template must invalidate the open form.
        responses['characters/7/inventory'][0] = {...weapon, instanceId: replacement};
        await page.evaluate(() => loadInventory());
        assert.ok(await upgrade.isHidden());
        assert.equal(writes.length, before);
        await edit.click();
        await level.fill('12');
        await forge.fill('7');
        next = {json: {message: '强化修改成功'}};
        await save.click();
        await idle();
        stamp('upgrade-item', {listType: 0, slot: 9, expectedItemId: 123, instanceId: replacement,
            revision: '33', upgradeLevel: 12, forgingLevel: 7});

        await tile(10).click();
        await remove.click();
        next = {json: {message: '删除成功'}};
        const deleted = page.waitForResponse(r => r.url().endsWith('/delete-item'));
        await page.locator('#inventory-delete-dialog [data-inventory-delete]').click();
        await deleted;
        await idle();
        const entry = {listType: 0, slot: 10, expectedItemId: 456, instanceId: potion.instanceId};
        stamp('delete-item', {...entry, revision: '33', expectedRevision: '33'});
        await page.locator('#inventory-query').fill('测试药');
        const batch = page.locator('#inventory-batch-dialog');
        await page.locator('#inventory-batch').click();
        assert.equal(await batch.locator('.inventory-batch-list input').count(), 1);
        assert.ok(await batch.locator('[type=submit]').isDisabled());
        await batch.locator('[data-all]').check();
        await batch.locator('[type=submit]').click();
        await answerConfirm(page,false);
        assert.equal(writes.length, before + 2);
        await page.keyboard.press('Escape');
        await page.locator('#inventory-batch').click();
        assert.equal(await batch.locator('input:checked').count(), 0);
        await batch.locator('[data-all]').check();
        next = {json: {message: '已删除 1 格'}};
        await batch.locator('[type=submit]').click();
        confirmation = await answerConfirm(page);
        await idle();
        assert.match(confirmation, /Test.*1 格.*不可恢复/);
        stamp('clear-inventory', {items: [entry], revision: '33'});
        await page.locator('.wb-back').click();
        assert.ok(await page.locator('.wb-inventory-open').isVisible());

        const options = responses['characters/7/equipment-options'] = {online: true, editable: false,
            revision: '34', refusal: '请回到城镇', items: [{list: 0, slot: 9, itemId: 123, instanceId: replacement,
                name: weapon.name, locationLabel: '背包', upgrade: 3, changeAbility: {slots: [{currentOption: 0, requiredRemodel: 0,
                    choices: [{id: 1, label: '测试词条'}]}]}}]};
        await go('equip-options');
        const eoSave = page.locator('#eo-save');
        await page.waitForFunction(() => document.querySelector('#eo-write-hint').textContent.includes('回到城镇'));
        assert.ok(await eoSave.isDisabled());
        options.editable = true;
        options.refusal = '';
        options.items.push(
            {list: 0, slot: 10, itemId: 124, name: '锁定装备', locked: true, locationLabel: '背包'},
            {list: 3, slot: 6, itemId: 125, name: 'name_125', locationLabel: '穿戴', upgrade: 5,
                savedOptions: {forge: 2, durability: 40, grades: 0}});
        await page.locator('#eo-reload').click();
        await page.waitForSelector('#eo-save:enabled');
        const eoItems = page.locator('#eo-list .eo-item');
        assert.equal(await eoItems.count(), 3);
        await eoItems.nth(1).click();
        assert.equal(await page.locator('#eo-detail-badge').textContent(), '已锁定');
        assert.ok(await eoSave.isDisabled());
        await eoItems.nth(2).click();
        assert.equal(await page.locator('#eo-detail-title').textContent(), '装备 #125');
        assert.ok(await page.locator('#eo-sections .eo-attributes').isVisible());
        assert.ok(await eoSave.isHidden());
        await page.locator('#eo-editable').check();
        assert.equal(await eoItems.count(), 1);
        assert.equal(await page.locator('#eo-detail-title').textContent(), weapon.name);
        await page.locator('#eo-search').fill('125');
        assert.equal(await eoItems.count(), 0);
        assert.ok(await eoSave.isDisabled());
        await page.locator('#eo-search').clear();
        await page.locator('#eo-sections .eo-shortcut').click();
        assert.equal(await page.locator('#eo-sections select').inputValue(), '1');
        await page.locator('#eo-reset').click();
        assert.equal(await page.locator('#eo-sections select').inputValue(), '0');
        await page.locator('#eo-sections select').selectOption('1');
        next = {json: {message: '词条已保存，未能回读。', readBack: false}};
        await eoSave.click();
        await idle();
        stamp('equipment-options', {list: 0, slot: 9, itemId: 123, instanceId: replacement,
            revision: '34', changeAbilityOptions: [1]});
        assert.equal(await page.locator('.gm-feedback').getAttribute('data-tone'), 'warning');

        responses.equipment = {items: [{id: 123, name: weapon.name, type: 'weapon', level: 100,
            jobs: '[swordman]', rarity: 4}], total: 1};
        responses.stackables = {items: [{id: 456, name: potion.name, type: 'item'}], total: 1};
        await go('stackables');
        await page.locator('#send-prefer-bag').uncheck();
        const gear = page.locator('#stack-results tr[data-kind=equipment][data-item-id="123"]');
        const stack = page.locator('#stack-results tr[data-kind=stackable][data-item-id="456"]');
        await gear.locator('.send-equipment-action').click({button: 'right'});
        await page.locator('#gm-favorite-menu').getByRole('menuitem', {name: '设置发送…'}).click();
        next = {status: 503, json: {error: '未确认回执'}};
        await page.locator('#equipment-send').click();
        await idle();
        const retryId = writes.at(-1).body.requestId;
        assert.equal(await page.locator('.gm-feedback strong').textContent(), '结果未确认');
        next = {json: {message: '回城后投递', status: 'Queued', queued: true}};
        await page.locator('#equipment-send').click();
        await idle();
        assert.equal(writes.at(-1).key, 'characters/7/equipment-mail');
        assert.equal(writes.at(-1).body.requestId, retryId);
        assert.equal(writes.at(-1).body.itemId, 123);
        assert.equal(await page.locator('.gm-feedback strong').textContent(), '等待投递');
        assert.match(await page.locator('.gm-feedback p').textContent(), /回城后投递/);
        assert.match(await page.locator('.operation-history li').first().textContent(), /已排队/);
        assert.ok(await page.locator('.gm-feedback button').first().isHidden());
        await stack.getByRole('button', {name: '发送', exact: true}).click();
        await page.locator('#equipment-count').fill('5');
        next = {json: {message: '已投递', status: 'Granted', queued: false, mailId: 99}};
        const delivered = page.waitForResponse(r => r.url().endsWith('/stackable-mail'));
        await page.locator('#equipment-send').click();
        await delivered;
        await idle();
        assert.equal(writes.at(-1).key, 'characters/7/stackable-mail');
        assert.equal(writes.at(-1).body.count, 5);
        assert.equal(writes.at(-1).body.itemId, 456);
        assert.equal(await page.locator('.gm-feedback strong').textContent(), '邮件已发送');
        assert.ok(await page.locator('.gm-feedback button').first().isVisible());

        const second = {...character, id: 8, name: 'Second', accountId: '8', accountName: 'beta'};
        responses.characters.push(second);
        responses['characters/8/inventory'] = [{...weapon, onlineEditable: false, canForge: false, forgingLevel: 0}];
        responses['characters/8/mail'] = [];
        await page.evaluate(() => refresh());
        const beforeSwitch = writes.length;
        // The catalog lookup may finish after the operator has changed the selected character.
        await page.evaluate(() => GmSendSearch.clear());
        await page.route('**/api/items/456', async route => {
            await page.evaluate(() => DNF100GMContext.selectCharacter(8));
            await route.fulfill({json: responses['items/456']});
        }, {times: 1});
        const lookup = page.waitForResponse(r => r.url().endsWith('/items/456'));
        await stack.getByRole('button', {name: '发送', exact: true}).click();
        await (await lookup).finished();
        await page.locator('#mail-overlay').waitFor({state: 'hidden'});
        await go('overview');
        await page.locator('.wb-inventory-open').click();
        await view('grid').click();
        assert.equal(await page.evaluate(() => DNF100GMContext.getCharacter().id), 8);
        assert.equal(await page.locator('.gm-confirm-host').count(),0);
        assert.equal(writes.length, beforeSwitch);
        await tile(9).click();
        await edit.click();
        assert.ok(await forge.isHidden());
        await level.fill('8');
        next = {json: {message: '离线修改成功'}};
        await save.click();
        await idle();
        assert.equal(writes.at(-1).key, 'characters/8/upgrade-item');
        assert.equal(writes.at(-1).body.forgingLevel, 0);
        assert.equal(writes.at(-1).body.instanceId, weapon.instanceId);
        assert.equal(writes.length, beforeSwitch + 1);
    }
    assert.deepEqual(errors, []);
    await page.close();
}

(async () => {
    const browser = await chromium.launch({channel: process.env.GM_TEST_BROWSER_CHANNEL});
    try {
        if (process.argv.includes('--layouts')) {
            for (const width of [320,390,1440]) await test(browser,true,width);
            return;
        }
        for (const mode of [true, false, undefined]) await test(browser, mode);
        console.log('GM '+tabs.length+' tabs, '+actions.length+' progression actions, UID, 3 API modes and rejection handling: PASS');
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
