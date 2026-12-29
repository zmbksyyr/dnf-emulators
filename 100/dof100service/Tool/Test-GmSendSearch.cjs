'use strict';
// 用内存目录验证组合翻页，不连接服务端或玩家库。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const file = path.resolve(__dirname, '../Server/GmWeb/js/send-search.js');
const source = fs.readFileSync(file, 'utf8');
function setup(stack, equipment, copy = false) {
    const calls = [], fail = new Set();
    const lists = {stackables:stack, equipment};
    const env = {window:{GmCopy:{active:copy},GmCapabilities:{implemented:key=>key==='give.search'}}, URLSearchParams, async api(url) {
        const [route, query] = url.split('?');
        const params = Object.fromEntries(new URLSearchParams(query));
        calls.push({route, ...params});
        if (fail.has(route)) throw Error(route + ' unavailable');
        if (route === 'server-items/browse') return {rows:[{id:8, name:'帽子', type:'[hat avatar]', jobs:'[fighter]'}],total:1};
        if (route === 'server-items') return [{id:9, kind:'equipment', type:'[coat avatar]', minimumLevel:10}];
        const items = lists[route], start = Number(params.offset);
        return {items:items.slice(start, start + Number(params.limit)), total:items.length};
    }};
    vm.runInNewContext(source, env, {filename:file});
    return {calls, fail, ...env.window.GmSendSearch};
}
const rows = (start, count) => Array.from({length:count}, (_, i) => ({id:start + i, name:'模板' + i}));
const ids = page => Array.from(page.items, r => r.id);

async function main() {
    for (const [a, b] of [[0,0], [0,17], [19,0], [5,41], [38,3], [21,22], [22,21]]) {
        const stack = rows(10, a), equipment = rows(100, b);
        const expected = [];
        for (let i = 0; i < Math.max(a, b); i++) {
            if (stack[i]) expected.push(stack[i].id);
            if (equipment[i]) expected.push(equipment[i].id);
        }
        const {search} = setup(stack, equipment);
        for (const limit of [1, 3, 8, 15]) {
            for (const offset of [11, 7, 0, ...Array.from({length:Math.ceil(expected.length / limit)}, (_, i) => i * limit), 100]) {
                const page = await search({offset, limit});
                assert.equal(page.total, expected.length);
                assert.deepEqual(ids(page), expected.slice(offset, offset + limit));
            }
        }
    }
    const {calls, fail, search} = setup(rows(200, 5000), rows(20, 5000));
    const query = {q:' 20 ', limit:5};
    const first = await search(query);
    assert.deepEqual(ids(first), [20,200,21,201,22]);
    assert.equal(first.items[0].kind, 'equipment');
    assert.equal(first.items[1].kind, 'stackable');
    assert.deepEqual(ids(await search({...query, offset:5})), [202,23,203,24,204]);
    assert.equal(calls.length, 2, '相邻两屏复用同一对目录页');
    assert.deepEqual(ids(await search({...query, offset:9001})), [4700,4521,4701,4522,4702]);
    assert.equal(calls.length, 4, '跳页不顺序请求中间页');
    assert(calls.every(c => c.q === '20' && c.limit === '5'));
    calls.length = 0;
    fail.add('stackables');
    await search({stack:false, q:'剑', type:'weapon', job:0, minLevel:85, maxLevel:100, rarity:0, offset:15, limit:5});
    assert.deepEqual(calls, [{route:'equipment', q:'剑', type:'weapon', job:'0', minLevel:'85',
        maxLevel:'100', rarity:'0', offset:'15', limit:'5'}]);
    const partial = await search({q:'剑', limit:5});
    assert.match(partial.warning, /道具/);
    assert.equal(partial.total, 5000);
    assert.deepEqual(ids(partial), [20,21,22,23,24]);
    fail.add('equipment');
    await assert.rejects(search({q:'测试'}), /unavailable/);
    await assert.rejects(search({stack:false}), /equipment/);
    fail.delete('stackables');
    calls.length = 0;
    await search({equipment:false, stackType:'material', limit:5});
    assert.deepEqual(calls, [{route:'stackables', q:'', type:'material', offset:'0', limit:'5'}]);
    assert.match((await search({q:'测试'})).warning, /装备/);
    fail.clear();
    assert.equal((await search({q:'测试'})).total, 10000, '从首页重新查询已恢复的目录');
    const cached = setup(rows(1,20), rows(100,20));
    const current = {limit:10,stack:false};
    await Promise.all([cached.search(current), cached.search(current)]);
    await cached.search({...current,offset:10});
    await cached.search({limit:10,equipment:false});
    await cached.search(current);
    assert.equal(cached.calls.length,3,'并发、回到上一页和切回分类都复用有效目录页');
    cached.clear();
    await cached.search(current);
    assert.equal(cached.calls.length,4, '显式刷新失效');
    const local = setup([], [{id:1, type:'weapon'}]);
    assert.equal((await local.search({stack:false,type:'skin-card'})).total,0);
    assert.equal((await local.search({stack:false,type:'artifact red'})).total,0);
    assert.equal(local.calls.length,0,'本服未接入的独立目录只显示占位');
    const copy = setup([], [{id:1, type:'weapon'}], true);
    const avatar = await copy.search({stack:false,type:'hat avatar',job:1,rarity:0});
    assert.equal(avatar.items[0].type, 'hat avatar');
    assert.equal(avatar.items[0].jobs, '2');
    assert.equal(copy.calls[0].route, 'server-items/browse');
    assert.equal(copy.calls[0].job, '[fighter]');
    assert.equal(copy.calls[0].rarity, '0');
    const card = await copy.search({stack:false,type:'skin-card'});
    assert.equal(card.items[0].skin, true);
    assert.equal(copy.calls.at(-1).type,'weapon');
    assert.equal((await copy.search({stack:false,type:'weapon'})).items[0].skin,false,'同目录切回普通武器不能沿用外观卡操作');
    const unknown = setup([], [], true);
    const serverOnly = await unknown.search({q:'未收录时装'});
    assert.equal(unknown.calls.at(-1).route, 'server-items');
    assert.equal(serverOnly.items[0].type, 'coat avatar');
    assert.equal(serverOnly.items[0].level, 10);
    console.log('GM 混合检索、精确编号、分页、目录缓存、筛选和单类故障测试通过');
}
main().catch(error => {console.error(error); process.exitCode = 1;});
