'use strict';
// Exercise the actual market panel and handler with synthetic offers. No running server required.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');

async function test() {
    const root = path.resolve(__dirname, '../Server/GmWeb');
    const html = fs.readFileSync(path.join(root, 'index.html'), 'utf8');
    const start = html.indexOf('<section data-panel="market"');
    const end = html.indexOf('</dialog>', start);
    assert(start > 0 && end > start);
    const browser = await chromium.launch({channel: process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try {
        const page = await browser.newPage();
        const errors = [];
        page.setDefaultTimeout(5000);
        page.on('pageerror', error => errors.push(error.message));
        await page.setContent('<button data-tab="market">交易市场</button>' + html.slice(start, end + 9));
        await page.evaluate(() => {
            document.querySelector('[data-panel=market]').hidden = false;
            window.DNF100GMContext = {getCharacter: () => ({id: 3}), getStatus: () => ({busy: false})};
            window.getItemDisplay = async id => ({name: '测试物品' + id});
            window.calls = [];
            window.api = async (route, body) => {
                calls.push([route, body != null]);
                const query = new URLSearchParams(route.split('?')[1]);
                const mine = query.get('mine') === 'true';
                const size = query.get('offset') === '0' && !mine ? 51 : 1;
                return {now: 100, readOnly: true, canWrite: false, offers: Array.from({length: size}, (_, i) =>
                    ({item: i + 100, quantity: 1, unitPrice: 500, expiresAt: mine ? 99 : 1000, mine: i === 0}))};
            };
        });
        await page.addScriptTag({path: path.join(root, 'js/market.js')});
        await page.click('[data-tab=market]');
        const rows = page.locator('#market-rows tr');
        assert.equal(await rows.count(), 50);
        assert.match(await rows.first().textContent(), /测试物品100 · #100.*本账号/);
        assert.match(await rows.nth(1).textContent(), /其他账号/);
        assert.match(await page.textContent('#market-status'), /仅可查询/);
        assert(await page.isHidden('#market-open-offer'));
        assert.equal(await page.locator('#market-rows button').count(), 0);
        await page.click('#market-next');
        assert.equal(await rows.count(), 1);
        assert(await page.isDisabled('#market-next'));
        assert(await page.isEnabled('#market-previous'));
        await page.selectOption('#market-scope', 'mine');
        assert.match(await rows.first().textContent(), /已到期.*当前角色/);
        assert(await page.isDisabled('#market-previous'));
        await page.fill('#market-item', '100');
        await page.selectOption('#market-venue', 'stall');
        const calls = await page.evaluate(() => window.calls);
        assert.equal(calls[1][0], 'characters/3/market?venue=auction&mine=false&offset=50&item=0');
        assert.equal(calls.at(-1)[0], 'characters/3/market?venue=stall&mine=true&offset=0&item=100');
        assert(calls.every(([, write]) => !write));
        assert.deepEqual(errors, []);
    } finally {
        await browser.close();
    }
}

test().then(() => console.log('GM market read-only mode, ownership, filters and pagination: PASS'))
    .catch(error => { console.error(error); process.exitCode = 1; });
