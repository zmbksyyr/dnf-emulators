'use strict';
// Run the shipped delivery code in a VM with no network, DOM or player data.
const assert = require('node:assert/strict');
const {randomUUID} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const target = {id: 7, name: '测试角色', accountId: 3, uid: '9007199254740993', cid: '9223372036854775807'};
const pair = () => [{itemId: 11, count: 1}, {itemId: 22, count: 5}];
const update = (row, status) => Object.assign(row, status);
const catalog = new Map(), replies = [], writes = [];
const env = {
    selected: {...target}, onlineMailReady: true, busy: false,
    stackRequests: new Map(), crypto: {randomUUID}, lock() {}, refresh() {},
    async api(route, body) {
        if (!body) {
            const id = Number(route.match(/^items\/(\d+)$/)?.[1]);
            return {id, name: '物品 ' + id, kind: 'stackable', grant: 'mail', grantable: true,
                maximumCount: 10, ...catalog.get(id)};
        }
        writes.push({route, ...body});
        const reply = replies.shift() ?? 'Granted';
        if (reply instanceof Error) throw reply;
        if (typeof reply === 'number') {
            throw Object.assign(Error('请求失败'), {confirmed: true, httpStatus: reply});
        }
        return {status: reply, queued: reply === 'Queued'};
    }
};
env.window = env;
const script = path.resolve(__dirname, '../Server/GmWeb/js/batch-delivery.js');
vm.runInNewContext(fs.readFileSync(script, 'utf8'), env, {filename: script});
const {lookup, send} = env.GmDelivery;

async function main() {
    assert.equal((await lookup('0011', '1')).itemId, 11);
    for (const [id, count] of [[0, 1], [2 ** 32, 1], ['1e2', 1], [11, 0], [11, 1.5], [11, 11]]) {
        assert.ok((await lookup(id, count)).error);
    }
    for (const invalid of [{id: 99}, {kind: 'equipment'}, {kind: 'unknown'}, {grantable: false},
        {grant: 'talisman'}, {grant: 'creature'}, {maximumCount: 4}]) {
        catalog.set(22, invalid);
        assert.equal((await send(pair(), target, update)).error, 1);
    }
    catalog.clear();
    assert.equal((await send([pair()[0], pair()[0]], target, update)).error, 1);
    for (const changed of [{uid: '9007199254740992'}, {cid: '9223372036854775806'}, {accountId: 9}]) {
        assert.ok((await send(pair(), {...target, ...changed}, update)).stopped);
    }
    assert.equal(writes.length, 0, 'validate every row and the entire recipient identity before writing');

    const rows = pair();
    replies.push('Granted', 'Queued');
    const sending = send(rows, target, update);
    await assert.rejects(send(pair(), target, update), /尚未完成/);
    const batch = await sending;
    assert.equal(batch.success, 1);
    assert.equal(batch.queued, 1);
    assert.deepEqual(rows.map(row => row.state), ['success', 'queued']);
    await assert.rejects(send(rows, target, update), /没有待发送/);
    assert.deepEqual(writes.map(({itemId, count}) => ({itemId, count})), pair());
    assert.notEqual(writes[0].requestId, writes[1].requestId);

    for (const failure of [Error('连接中断'), 408, 503]) {
        const items = pair(), before = writes.length;
        replies.push(failure);
        assert.equal((await send(items, target, update)).unknown, 1);
        assert.equal(writes.length, before + 1, 'an unknown result stops subsequent grants');
        const first = writes.at(-1);
        assert.equal(items[0].requestId, first.requestId);
        assert.equal((await send([{...items[0], count: 4}], target, update)).error, 1);
        replies.push('Replay', 'Queued');
        assert.equal((await send(items, target, update)).success, 1);
        assert.deepEqual(writes.at(-2), first, 'retry must use exactly the same mail request');
        assert.equal(env.stackRequests.size, 0);
    }
    replies.push(409);
    const rejected = await send(pair(), target, update);
    assert.equal(rejected.error, 1);
    assert.equal(rejected.success, 0);
    assert.equal(env.stackRequests.size, 0);

    for (const action of ['switch', 'stop']) {
        let cancelled = false;
        const before = writes.length;
        const result = await send(pair(), target, (row, status) => {
            if (status.state !== 'success') return;
            if (action === 'switch') env.selected = {...target, id: 8};
            else cancelled = true;
        }, () => cancelled);
        assert.ok(result.stopped);
        assert.equal(writes.length, before + 1);
        assert.equal(env.busy, false);
        env.selected = {...target};
    }
    assert.ok(writes.every(write => write.route === 'characters/7/stackable-mail'));
    console.log('GM batch delivery: validation, recipient lock, queue, retry and cancellation passed.');
}
main().catch(error => { console.error(error); process.exitCode = 1; });
