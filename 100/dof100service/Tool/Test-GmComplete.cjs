'use strict';
// No host, client or player data needed. All reads and writes are synthetic loopback responses.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');
const root = path.resolve(__dirname, '../Server/GmWeb');
const tabs = ['overview', 'inventory', 'equip-options', 'cargo', 'give', 'stackables', 'weiyang',
    'quests', 'mercenary', 'wedding', 'mail', 'wardrobe', 'event-center', 'guild-hall', 'market',
    'raid-progress', 'drop-rates', 'dungeon-rules'];
const actions = ['grow', 'complete-quests', 'unlock-special-slots', 'set-sp', 'set-tp',
    'expertjob', 'creature-effect', 'reset-skills', 'reset-fatigue', 'pvp-exp', 'pvp-rank'];
const supported = ['character.growtype', 'quest.complete', 'character.unlock', 'character.set-sp',
    'character.set-tp', 'account.black-diamond', 'character.expertjob', 'character.expertjob.view',
    'give.creature-effect', 'character.creature-effect', 'character.reset-skills', 'character.fatigue',
    'character.pvp-exp', 'character.pvp-rank', 'give.weiyang', 'guild.hall', 'adventure.mercenary',
    'adventure.view', 'adventure.exp', 'character.equipment-options', 'account.premium'];
const uid = '9007199254740993', cid = '9223372036854775807';
const status = {serverRunning: true, databaseAvailable: true, gmApi: 'ready', configured: true,
    onlineAdminReady: true, onlineMailReady: true};
const character = {id: 7, uid, cid, accountId: uid, accountName: 'alpha', name: 'Test', classId: 1,
    online: false, revision: '32', level: 60, gold: 900, experience: 25, cera: 100};

async function test(browser, nativeEditing) {
    const page = await browser.newPage({serviceWorkers: 'block', viewport: {width: 1380, height: 900}});
    const errorText = '该玩法尚未在测试后端接入';
    const missing = {status: 501, json: {error: errorText, notImplemented: true}};
    const errors = [], gets = [], writes = [], finished = [];
    page.on('pageerror', e => errors.push(e.message));
    page.setDefaultTimeout(5000);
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
        'drop-rates': {revision: '8', native: true, equipmentDropPercent: 100}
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
    assert.equal((await page.locator('[data-panel=event-center] > .hint').textContent()).includes('热推送'), !native);
    assert.equal((await page.locator('.drop-form > .hint').textContent()).includes('所有角色生效'), !native);
    assert.equal(await page.locator('.drop-toolbar [type=submit]').textContent(), native ? '保存设置' : '保存并生效');
    const idle = () => page.waitForFunction(() => !DNF100GMContext.getStatus().busy && !GmOperationActivity.pending());
    const go = async tab => {
        await page.locator('[data-tab="' + tab + '"]').click();
        await page.locator('[data-panel="' + tab + '"]').waitFor({state: 'visible'});
    };
    const stamp = (action, expected) => {
        const {key, body, header} = writes.at(-1);
        assert.equal(key, 'characters/7/' + action);
        assert.equal(header, '1');
        assert.match(body.requestId, /^[\da-f]{8}-[\da-f-]{27}$/i);
        assert.deepEqual({...body, requestId: null}, {requestId: null, revision: '32', ...expected});
    };
    if (nativeEditing === true) {
        assert.deepEqual(await page.locator('.arad-sidebar [data-tab]').evaluateAll(els => els.map(e => e.dataset.tab)), tabs);
        assert.deepEqual(await page.locator('.progression-actions [data-progress-action]').evaluateAll(
            els => els.map(e => e.dataset.progressAction)), actions);
        assert.equal(await page.locator('.progression-actions [data-progress-action]:enabled').count(), actions.length);
        // The original premiums module replaces the plain black-diamond button.
        assert.ok(await page.getByRole('button', {name: '会员契约'}).isVisible());
        for (const tab of tabs) await go(tab);
        await go('overview');
        assert.equal(writes.length, 0, 'navigation must never change state');
        await page.locator('.arad-character-open').click();
        await page.locator('[data-adventure-account]').click();
        await page.waitForFunction(() => document.querySelector('#adventure-status').textContent.includes('测试后端'));
        assert.ok(gets.includes('accounts/' + uid + '/adventure'));
        assert.equal(await page.locator('#adventure-owner').textContent(), '账号 alpha');
        await page.keyboard.press('Escape');
        await page.keyboard.press('Escape');
    }
    const modal = page.locator('.arad-value-dialog[open]');
    const cera = page.locator('#cera');
    const submit = page.locator('#cera-form button[type=submit]');
    await page.locator('[data-tone=cera].arad-metric').click();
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
        assert.equal(await page.locator('[data-tone=gold].arad-metric').isDisabled(), true);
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
        assert.match(await reason.textContent(), /所有账号.*选角/);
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
        await page.waitForSelector('[data-drop-key=equipmentDropPercent]:enabled');
        await page.locator('[data-drop-key=equipmentDropPercent]').fill('102');
        let confirmation;
        page.once('dialog', async dialog => { confirmation = dialog.message(); await dialog.accept(); });
        next = {json: {revision: '9', equipmentDropPercent: 102}};
        await page.locator('.drop-toolbar [type=submit]').click();
        await page.waitForFunction(() => document.querySelector('.drop-toolbar [role=status]').textContent === '已保存');
        assert.ok(confirmation.includes('保存全局配置') && !confirmation.includes('所有角色生效'));
        assert.equal(writes.at(-1).key, 'drop-rates');
        assert.equal(writes.at(-1).body.equipmentDropPercent, 102);
        assert.equal(writes.at(-1).body.revision, '8');
    }
    assert.deepEqual(errors, []);
    await page.close();
}

(async () => {
    const browser = await chromium.launch({channel: process.env.GM_TEST_BROWSER_CHANNEL});
    try {
        for (const mode of [true, false, undefined]) await test(browser, mode);
        console.log('GM 18 tabs, 12 progression actions, UID, 3 API modes and rejection handling: PASS');
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
