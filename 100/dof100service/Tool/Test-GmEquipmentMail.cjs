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
    get childElementCount() { return this.children.length; }
    style = {setProperty(key, value) { this[key] = String(value); }};
    dataset = {};
    classList = {add() {}, remove() {}};
    append(...nodes) { this.children.push(...nodes); }
    replaceChildren(...nodes) { this.children = nodes; }
    addEventListener() {}
    setAttribute() {}
    focus() {}
    reportValidity() { return true; }
}
const elements = new Map();
function $(selector) {
    if (!elements.has(selector)) elements.set(selector, new Element());
    return elements.get(selector);
}
const weapon = {id: 123, name: '测试武器', type: 'weapon', level: 100, jobs: '[swordman]'};
const detail = {id: 123, grant: 'mail', grantable: true, maximumCount: 1, reinforceMaximum: 31, forgeMaximum: 8};
const writes = [];
const messages = [];
let template = detail, filter, failOnce = false, nextId = 0;
const env = {
    $, URLSearchParams, selected: {id: 2, name: '测试收件人', classId: 1, level: 1},
    onlineMailReady: true, onlineAdminReady: true, busy: false, GmLastStatus: {nativeEditing: false},
    document: {createElement: () => new Element(), querySelector: $, addEventListener() {}},
    crypto: {randomUUID: () => '00000000-0000-4000-8000-' + String(++nextId).padStart(12, '0')},
    lock() { env.updateEquipmentControls(); }, afterMailDelivery() {}, gmSaveText: original => original,
    confirm: () => true, message(...args) { messages.push(args); }, refresh() {},
    async api(route, body) {
        if (body) {
            writes.push({route, body});
            if (failOnce) { failOnce = false; throw new Error('超时'); }
            return body.itemId === 124 ? {status:'Queued'} : {status:'Granted'};
        }
        if (route.startsWith('sets/7')) return {id: 7, count: 2, items: [weapon, {id: 124, type: 'coat', name: '上衣'}]};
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
    const result = $('#item-results').children[0];
    assert.equal(result.style['--row-index'], '1');
    const give = result.children.at(-1).children[0];
    assert.equal(give.textContent, '发放');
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
    const amplify = $('#equipment-amplify');
    give.onclick();
    await flush();
    amplify.value = '3';
    amplify.selectedOptions = [{textContent: '异次元力量'}];
    $('#equipment-upgrade').value = '12';
    $('#equipment-forging').value = '2';
    env.updateEquipmentControls();
    assert.equal($('#equipment-upgrade-label').textContent, '增幅等级');
    failOnce = true;
    await submit();
    assert.equal(amplify.value, '3', 'locking the form must preserve the option on retry');
    await submit();
    assert.equal(writes[1].body.requestId, writes[2].body.requestId);
    assert.deepEqual({...writes[2].body.equipment}, {upgradeLevel: 12, amplifyType: 3, forgingLevel: 2});
    weapon.setId = 7;
    give.onclick();
    await flush();
    amplify.value = '3';
    $('#equipment-upgrade').value = '12';
    $('#equipment-forging').value = '2';
    env.updateEquipmentControls();
    await $('#equipment-set-send').onclick();
    assert.match(messages.at(-1)[0], /已送达 1 件，已排队 1 件/);
    assert.equal(messages.at(-1)[2], '等待投递');
    assert.deepEqual(writes.slice(3).map(x => ({...x.body.equipment})), [
        {upgradeLevel: 12, amplifyType: 3, forgingLevel: 2},
        {upgradeLevel: 12, amplifyType: 3, forgingLevel: 0}
    ]);
    template = {...detail, amplifyRefusal: '该装备不支持增幅'};
    give.onclick();
    await flush();
    assert.equal(amplify.disabled, true);
    assert.equal(amplify.value, '0');
    Object.assign(weapon, {level: 1, rarity: 0, setId: -1});
    template = {...detail, level: 1, rarity: 0, amplifyRefusal: null};
    give.onclick();
    await flush();
    assert.equal(amplify.disabled, false, 'GM mail allows amplification on a level 1 normal weapon');
    amplify.value = '3';
    $('#equipment-upgrade').value = '31';
    env.updateEquipmentControls();
    assert.equal(send.disabled, false);
    const before = writes.length;
    await submit();
    assert.equal(writes.length, before + 1);
    assert.equal(writes[before].route, 'characters/2/equipment-mail');
    assert.equal(writes[before].body.itemId, weapon.id);
    assert.deepEqual({...writes[before].body.equipment}, {upgradeLevel: 31, amplifyType: 3, forgingLevel: 0});
    console.log('GM equipment mail UI: PASS');
}
main().catch(error => { console.error(error); process.exitCode = 1; });
