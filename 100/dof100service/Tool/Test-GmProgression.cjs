'use strict';
// Serve the shipped UI with synthetic HTTP responses. No running GM or player data needed.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('playwright');

const root = path.resolve(__dirname, '../Server/GmWeb');
const actions = ['set-sp', 'set-tp', 'reset-fatigue', 'reset-skills'];
const capabilities = ['character.set-sp', 'character.set-tp', 'character.fatigue', 'character.reset-skills', 'give.package', 'quest.complete'];

async function test(page) {
    const uid = '9007199254740993', cid = '9223372036854775807', otherCid = '9223372036854775806';
    const character = {id: 1, accountId: uid, accountName: 'alpha', uid, cid, classId: 1, name: 'Town', level: 60, revision: '12', online: true,
        experience: 10, cera: 0, gold: 10};
    const progress = {revision: '12', activeSkillPage: 1, remainingSp: 111, remainingTp: 37,
        maximumRemainingSp: 65535, minimumRemainingSp: 0, maximumRemainingTp: 65535, minimumRemainingTp: 0,
        fatigueUsed: 45, fatigueLimit: 156, customizationUnlocked: true};
    const responses = {
        'setup': {configured: true, launcherManaged: true},
        'status': {configured: true, serverRunning: true, databaseAvailable: true, gmApi: 'ready',
            onlineAdminReady: true, onlineMailReady: true, nativeEditing: false},
        'characters': [character, {...character, id: 2, cid: otherCid, name: 'Offline', online: false},
            {...character, id: 3, uid: null, cid: null, accountId: 2, accountName: 'legacy', name: 'Old', online: false}],
        'accounts': [{accountId: uid, accountName: 'alpha', uid}, {accountId: 2, accountName: 'legacy'}],
        'capabilities': {items: capabilities.map(key => ({key, implemented: true}))},
        'characters/1/progress': progress, 'characters/2/progress': progress,
        'characters/3/progress': {...progress, level: 60, questCount: 2, questIds: [100, 101]},
        'characters/1/cargo': {items: [], created: true, editable: false, firstCapacity: 24, accountCapacity: 8,
            maximumCapacity: 240, accountGold: 43, characterGold: 10},
        'equipment': {items: [], total: 0}, 'stackable-types': [{type: 'booster selection', count: 1}],
        'stackables': {items: [{id: 123, name: 'Box', type: 'booster selection'}], total: 1},
        'items/123/package': {itemId: 123, type: 'booster selection', openable: true, groups: [
            {source: 'selection', index: 0, category: [0, 1], selectCount: 2, members: []}]}
    };
    let failure;
    const writes = [], errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.setDefaultTimeout(5000);
    await page.route('**/*', route => {
        const req = route.request(), url = new URL(req.url());
        if (url.origin !== 'http://127.0.0.1') return route.abort();
        if (req.method() !== 'GET') {
            writes.push([url.pathname, req.postDataJSON(), req.headers()['x-gm-request']]);
            if (failure) {
                const status = failure;
                failure = null;
                return route.fulfill({status, json: {error: '服务端拒绝操作'}});
            }
            return route.fulfill({json: {message: 'OK'}});
        }
        if (url.pathname.startsWith('/api/')) {
            const key = url.pathname.slice(5);
            return route.fulfill({json: responses[key] ?? (/(inventory|mail)$/.test(key) ? [] : {})});
        }
        const file = path.resolve(root, url.pathname.slice(1) || 'index.html');
        return file.startsWith(root + path.sep) && fs.existsSync(file)
            ? route.fulfill({path: file}) : route.fulfill({status: 404, body: ''});
    });
    await page.goto('http://127.0.0.1/');
    await page.waitForFunction(() => window.GmCapabilities?.loaded && window.DNF100GMContext?.getCharacter()?.id === 1);
    const identity = page.locator('.wb-profile');
    await identity.getByText('UID ' + uid + ' · CID ' + cid, {exact: true}).waitFor();
    await identity.getByText('Town', {exact: true}).waitFor();
    await page.keyboard.press('Alt+k');
    await page.locator('#gm-target-pin').click();
    const search = page.locator('#search');
    const names = page.locator('#characters .account-characters .gm-target-role');
    await search.fill('UID:' + uid);
    assert.equal(await names.count(), 2);
    assert.ok((await page.locator('#characters .gm-target-account').getAttribute('title')).includes('UID ' + uid));
    await search.fill('UID:9007199254740992');
    assert.equal(await names.count(), 0);
    await search.fill('cid ' + otherCid);
    assert.equal(await names.count(), 1);
    assert.ok((await names.textContent()).includes('Offline'));
    assert.ok((await names.getAttribute('title')).includes('CID ' + otherCid));
    await search.fill('legacy');
    assert.equal(await names.count(), 1);
    assert.ok(!(await names.getAttribute('title')).includes('CID'));
    await search.fill(cid);
    assert.equal(await names.count(), 1);
    await names.click();
    await page.waitForSelector('.arad-character-dialog', {state: 'hidden'});
    const control = action => page.locator('.progression-actions [data-progress-action="' + action + '"]');
    const select = id => page.evaluate(n => DNF100GMContext.selectCharacter(n), id);
    const submit = page.locator('#progression-submit');
    const idle = () => page.waitForFunction(() => !DNF100GMContext.getStatus().busy);
    assert.equal(await page.locator('.wb .oa-more').count(), 0, '成长功能不再收进更多操作');
    for (const action of actions.filter(name => !name.startsWith('set-')))
        assert.equal(await control(action).isVisible(), true);
    await select(2);
    for (const action of actions) assert.equal(await control(action).isEnabled(), true);
    assert.equal(await page.locator('.arad-metric[data-progress-action=set-tp]').isEnabled(), true);
    await select(1);
    await page.evaluate(() => applyStatus({...GmLastStatus, onlineAdminReady: false}));
    for (const action of actions) assert.equal(await control(action).isDisabled(), true);
    await page.evaluate(() => applyStatus({...GmLastStatus, onlineAdminReady: true}));
    for (const action of actions) {
        const points = action.startsWith('set-');
        const button = points ? page.locator('.arad-metric[data-progress-action=' + action + ']') : control(action);
        assert.equal(await control(action).isEnabled(), true);
        await button.click();
        await page.waitForSelector('#progression-submit:enabled');
        if (points) {
            const input = page.locator('#progression-sp');
            assert.equal(await input.inputValue(), action === 'set-sp' ? '111' : '37');
            assert.match(await page.locator('#progression-summary').innerText(), /第 2 页/);
            await input.fill('65536');
            const count = writes.length;
            await submit.click();
            assert.equal(writes.length, count);
            await input.fill('0');
        }
        if (action === 'set-sp') {
            failure = 503;
            await submit.click();
            await page.waitForFunction(() => document.querySelector('#progression-status').textContent.includes('未能确认'));
            await idle();
        }
        await submit.click();
        await submit.waitFor({state: 'hidden'});
        await idle();
        const [url, body, header] = writes.at(-1);
        assert.equal(url, '/api/characters/1/' + action);
        assert.equal(body.value, points ? 0 : undefined);
        assert.equal(body.revision, '12');
        assert.match(body.requestId, /^[\da-f]{8}-[\da-f-]{27}$/i);
        assert.equal(header, '1');
    }
    assert.deepEqual(writes[0], writes[1]);
    progress.fatigueUsed = 0;
    await control('reset-fatigue').click();
    await page.waitForFunction(() => document.querySelector('#progression-status').textContent.includes('没有消耗疲劳'));
    assert.equal(await submit.isDisabled(), true);
    await page.keyboard.press('Escape');
    const main = control('complete-quests');
    // 在线角色也可预览主线；无可完成任务时禁止的是提交，不是入口。
    const writesBeforePreview = writes.length;
    assert.equal(await main.isEnabled(), true);
    await main.click();
    await page.waitForFunction(() => document.querySelector('#progression-status').textContent.includes('暂无待完成'));
    assert.equal(await submit.isDisabled(), true);
    await page.keyboard.press('Escape');
    assert.equal(writes.length, writesBeforePreview);
    await select(3);
    await main.click();
    await page.waitForSelector('#progression-submit:enabled');
    assert.match(await page.locator('#progression-summary').innerText(), /2 个 Lv.60.*不发放经验/);
    assert.equal(await page.locator('.progression-ids').textContent(), '100, 101');
    await submit.click();
    await submit.waitFor({state: 'hidden'});
    await idle();
    const [mainUrl, mainBody] = writes.at(-1);
    assert.equal(mainUrl, '/api/characters/3/complete-quests');
    assert.deepEqual(Object.keys(mainBody).sort(), ['requestId', 'revision']);
    assert.equal(mainBody.revision, '12');
    responses['characters/3/progress'] = {...progress, level: 60, questCount: 0, questIds: []};
    await main.click();
    await page.waitForFunction(() => document.querySelector('#progression-status').textContent.includes('暂无待完成'));
    assert.equal(await submit.isDisabled(), true);
    await page.keyboard.press('Escape');
    await select(1);
    const nav = page.locator('.vb-navigation');
    await nav.getByRole('searchbox', {name:'查找功能'}).fill('仓库');
    await nav.getByRole('menuitem', {name:'仓库', exact:true}).click();
    await page.locator('[data-panel=cargo]').waitFor();
    await page.waitForFunction(() => document.querySelector('#cargo-gold-meta').textContent.includes('43'));
    assert.equal(await page.locator('#cargo-gold-amount').isDisabled(), true);
    await nav.getByRole('menuitem', {name:'物品发送', exact:true}).click();
    await page.locator('.package-open').click();
    await page.waitForSelector('#package-groups h4');
    assert.match(await page.locator('#package-groups h4').innerText(), /挑 2 件/);
    assert.equal(writes.length, 6);
    assert.deepEqual(errors, []);
}

(async () => {
    const browser = await chromium.launch({channel: process.env.GM_TEST_BROWSER_CHANNEL});
    try {
        await test(await browser.newPage({serviceWorkers: 'block'}));
        console.log('GM UID/CID, progression, cargo and package UI: PASS');
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
