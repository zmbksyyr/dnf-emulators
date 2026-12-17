'use strict';
// Exercise the shipped equipment page with a local DOM and API fixture. No live GM calls.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const {setImmediate: flush} = require('node:timers/promises');

class Element {
    value = '';
    children = [];
    dataset = {};
    classList = {add() {}, remove() {}};
    append(...nodes) { this.children.push(...nodes); }
    replaceChildren(...nodes) { this.children = nodes; }
    addEventListener() {}
    setAttribute() {}
    focus() {}
}
const elements = new Map();
function $(selector) {
    if (!elements.has(selector)) elements.set(selector, new Element());
    return elements.get(selector);
}
const weapon = {id: 123, name: '测试武器', type: 'weapon', level: 100, jobs: '[swordman]'};
const detail = {id: 123, grant: 'mail', grantable: true, maximumCount: 1, reinforceMaximum: 31, forgeMaximum: 8};
const writes = [];
let template = detail, filter;
const env = {
    $, URLSearchParams, selected: {id: 2, name: '测试收件人', classId: 1, level: 1},
    onlineMailReady: true, onlineAdminReady: true, busy: false, GmLastStatus: {nativeEditing: false},
    document: {createElement: () => new Element(), querySelector: $, addEventListener() {}},
    crypto: {randomUUID: () => '00000000-0000-4000-8000-000000000001'},
    lock() {}, afterMailDelivery() {}, gmSaveText: original => original,
    async api(route, body) {
        if (body) { writes.push({route, body}); return {}; }
        if (route === 'item-labels') return {};
        if (route.startsWith('equipment?')) {
            filter = new URLSearchParams(route.split('?')[1]);
            return {items: [weapon], total: 1};
        }
        assert.equal(route, 'items/123');
        if (template instanceof Error) throw template;
        return template;
    }
};
env.window = env;
const submit = () => $('#mail-form').onsubmit({preventDefault() {}});
const send = $('#equipment-send');

async function main() {
    const script = path.resolve(__dirname, '../Server/GmWeb/js/equipment.js');
    vm.runInNewContext(fs.readFileSync(script, 'utf8'), env, {filename: script});
    await flush();
    assert.equal(filter.get('job'), '-1');
    const give = $('#item-results').children[0].children.at(-1).children[0];
    give.onclick();
    assert.equal(send.disabled, true, 'wait for template check');
    await flush();
    assert.equal(send.disabled, false, 'a low-level fighter can receive a swordsman weapon');
    await submit();
    assert.equal(writes[0].route, 'characters/2/equipment-mail');
    assert.equal(writes[0].body.itemId, weapon.id);
    assert.equal(writes[0].body.count, 1);
    for (const blocked of [{...detail, grantable: false}, new Error('目录不可用'), {...detail, grant: 'grant'}]) {
        template = blocked;
        weapon.jobs = '1';
        give.onclick();
        await flush();
        assert.equal(send.disabled, true);
        await submit();
    }
    template = detail;
    give.onclick();
    await flush();
    assert.equal(send.disabled, false, 'a mismatched numeric mask must not block mail either');
    $('#equipment-count').value = 2;
    env.updateEquipmentControls();
    assert.equal(send.disabled, true, 'template quantity still applies');
    await submit();
    assert.equal(writes.length, 1, 'blocked submissions must not reach the API');
    console.log('GM equipment mail UI: PASS');
}
main().catch(error => { console.error(error); process.exitCode = 1; });
