'use strict';
// Exercise the actual market panel and handler with synthetic offers. No running server required.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {chromium} = require('playwright');

async function test() {
    const root = path.resolve(__dirname, '../Server/GmWeb');
    const browser = await chromium.launch({channel: process.env.GM_TEST_BROWSER_CHANNEL || undefined});
    try {
        const page = await browser.newPage({serviceWorkers:'block'});
        const errors = [], calls = [];
        page.setDefaultTimeout(5000);
        page.on('pageerror', error => errors.push(error.message));
        const role = {uid:'3', accountId:3, accountName:'测试', name:'旅客', classId:0,
            id:3, cid:'300', level:100, revision:'1', gold:1000, cera:5, online:true};
        const data = {
            setup:{configured:true, launcherManaged:true}, capabilities:{items:[]},
            status:{configured:true, serverRunning:true, gmApi:'ready', databaseAvailable:true,
                nativeEditing:true, onlineAdminReady:true, onlineMailReady:true},
            roster:{accounts:[role], characters:[role]},
            'characters/3/progress':{level:100, revision:'1'}, 'resource-progress':{state:'idle'}
        };
        // 加载正式工作台和 Vben 分页组件。请求仅从本地静态资源或模拟结果中读取。
        await page.route('**/*', route=>{
            const req = route.request(), url = new URL(req.url());
            if (url.origin !== 'http://127.0.0.1') return route.abort();
            if (!url.pathname.startsWith('/api/')) {
                const file = path.resolve(root, url.pathname.slice(1) || 'index.html');
                return file.startsWith(root+path.sep) && fs.existsSync(file) ? route.fulfill({path:file}) : route.abort();
            }
            const key = url.pathname.slice(5);
            if (key === 'characters/3/market' || req.method() !== 'GET') calls.push([key+url.search, req.method() !== 'GET']);
            if (req.method() !== 'GET') return route.abort();
            if (key !== 'characters/3/market') return route.fulfill({json:data[key] || {}});
            const mine = url.searchParams.get('mine') === 'true';
            const size = url.searchParams.get('offset') === '0' && !mine ? 51 : 1;
            return route.fulfill({json:{now:100, readOnly:true, canWrite:false, offers:Array.from({length:size}, (_,i)=>
                ({item:i+100, quantity:1, unitPrice:500, expiresAt:mine ? 99 : 1000, mine:i===0}))}});
        });
        await page.goto('http://127.0.0.1/');
        await page.waitForFunction(()=>window.DNF100GMContext?.getCharacter()?.id===3);
        await page.evaluate(() => {
            window.getItemDisplay = async id => ({name:'测试物品' + id});
            GmNavigation.routes.get('market').click();
        });
        const rows = page.locator('#market-rows .vxe-body--row');
        await rows.first().waitFor();
        assert.equal(await rows.count(), 50);
        assert.match(await rows.first().textContent(), /测试物品100 · #100.*本账号/);
        assert.match(await rows.nth(1).textContent(), /其他账号/);
        assert.match(await page.textContent('#market-status'), /仅供查询/);
        assert(await page.isHidden('#market-open-offer'));
        assert.equal(await page.locator('#market-rows button').count(), 0);
        await page.locator('[data-slot="pagination"] #market-next').click();
        await rows.first().locator('.col--seq').filter({hasText:/^51$/}).waitFor();
        assert.equal(await rows.count(), 1);
        assert(await page.isDisabled('#market-next'));
        assert(await page.isEnabled('#market-previous'));
        await page.selectOption('#market-scope', 'mine');
        await rows.first().filter({hasText:"当前角色"}).waitFor();
        assert.match(await rows.first().textContent(), /已到期.*当前角色/);
        assert(await page.isDisabled('#market-previous'));
        await page.fill('#market-item', '100');
        await page.selectOption('#market-venue', 'stall');
        await rows.first().waitFor();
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
