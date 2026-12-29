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
let template = detail, failOnce = false, nextId = 0;
const env = {
    $, URLSearchParams, selected: {id: 2, name: '测试收件人', classId: 1, level: 1},
    onlineMailReady: true, onlineAdminReady: true, busy: false, GmLastStatus: {nativeEditing: false},
    jobNames: ['鬼剑士（男）','格斗家（女）'],
    document: {createElement: () => new Element(), createDocumentFragment: () => new Element(), querySelector: $, addEventListener() {}},
    crypto: {randomUUID: () => '00000000-0000-4000-8000-' + String(++nextId).padStart(12, '0')},
    lock() { env.updateEquipmentControls(); }, afterMailDelivery() {}, gmSaveText: original => original,
    GmUI: {confirm: async () => true, openModal: el=>el.open=true, closeModal: el=>el.open=false}, message(...args) { messages.push(args); }, refresh() {},
    async api(route, body) {
        if (body) {
            writes.push({route, body});
            if (failOnce) { failOnce = false; throw new Error('超时'); }
            if (route.endsWith('/manage-items')) {
                const note = body.skinWeapon ? " 游戏内刷新未确认，请重新选择角色核对。" : "";
                return {success:true, message:`已添加 ${body.count} 件物品。${note}`, readBack:true};
            }
            return body.itemId === 124 ? {status:'Queued'} : {status:'Granted'};
        }
        if (route.startsWith('sets/7')) return {id: 7, count: 2, items: [weapon, {id: 124, type: 'coat', name: '上衣'}]};
        if (route === 'characters/2/inventory') return [{revision:String(30+writes.length),accountRevision:"81"}];
        if (route === 'skin-cards') return [{itemId:721, attachType:'[account]', name:'外观卡'}];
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
    vm.runInNewContext(fs.readFileSync(path.join(path.dirname(script), 'gm-target.js'), 'utf8'), env);
    vm.runInNewContext(fs.readFileSync(script, 'utf8'), env, {filename: script});
    assert.equal(env.GmSendEquipment.typeLabel('hat avatar'), '时装·帽子');
    assert.equal(env.GmSendEquipment.typeLabel('aurora avatar'), '时装·光环装扮');
    const give = env.GmSendEquipment.actions(weapon, () => 1).children[0];
    assert.equal(give.textContent, '发送…');
    give.onclick();
    assert.equal(send.disabled, true, 'wait for template check');
    await flush();
    assert.equal(send.disabled, false, 'a low-level fighter can receive a swordsman weapon');
    assert.equal(send.textContent,'确认发放');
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
    // 物品发放和管理背包共用本服的版本校验与写入路径。
    assert.equal(env.GmSendEquipment.groups.外观卡['skin-card'],'武器外观卡');
    env.GmCapabilities = {implemented: () => true};
    template = {...detail,grantable:false,refusal:'模板未准备'};
    env.GmSendEquipment.open({...weapon,type:'hat avatar'},give,1);
    await flush();
    assert.equal(send.disabled,true);
    assert.equal($('#mail-state').textContent,'模板未准备');
    env.selected.revision = 13;
    const open = async (row, count) => {
        env.GmSendEquipment.actions({...weapon, ...row}, () => count).children[0].onclick();
        await flush();
    };
    const expected = writes.length;
    env.selected.online = true;
    env.selected.accountPlaying = true;
    env.onlineMailReady = false;
    await open({skin:true,jobs:'1'},1);
    const picker = $('#mail-form .mail-dialog-body').children.at(-1).children[0];
    assert.equal(picker.id,'skin-card-ticket');
    assert.match(picker.children[0].textContent,/账号绑定/);
    picker.value = picker.children[0].value;
    picker.onchange();
    assert.equal(send.disabled,false);
    await submit();
    assert.equal(writes.at(-1).route,'characters/2/manage-items');
    assert.equal(writes.at(-1).body.itemId,721);
    assert.equal(writes.at(-1).body.skinWeapon,123);
    assert.equal(writes.at(-1).body.count,1);
    assert.match(messages.at(-1)[0], /背包，无需到邮箱领取。游戏内刷新未确认/);
    assert.equal(messages.at(-1)[1],'warning');
    for (const [grant,type,maximumCount,count] of [
        ['avatar','hat avatar',255,2], ['creature','creature',160,1], ['creature','artifact red',56,1]]) {
        template = {...detail,grant,maximumCount,abilities:grant==='avatar'?[2,7]:[],lifetimeSeconds:2592000};
        const name = type==='creature'?'迷你赛利亚':type;
        const slot = grant==='avatar'?'时装栏':'宠物栏';
        await open({type,name},count);
        assert.equal(send.textContent,'确认放入'+slot);
        assert.match($('#mail-state').textContent,/有效期 30 天/);
        if (grant==='avatar') $('#mail-form .mail-dialog-body').children.at(-1).children[0].value='7';
        assert.equal(send.disabled,false);
        failOnce = true;
        await submit();
        assert.equal(messages.at(-1)[2],'没有放入');
        await submit();
        assert.deepEqual(messages.at(-1),[`${name} ×${count} 已自动放入「测试收件人」的${slot}，无需到邮箱领取。`,'success','已自动入包']);
        const {route,body} = writes.at(-1);
        assert.deepEqual(body,writes.at(-2).body);
        assert.equal(route,'characters/2/manage-items');
        assert.equal(body.revision,String(30+writes.length-2));
        assert.equal(body.accountRevision,"81");
        assert.equal(body.action,'add');
        assert.equal(body.destination,0);
        assert.equal(body.itemId,123);
        assert.equal(body.count,count);
        assert.equal(body.avatarAbility,grant==='avatar'?7:undefined);
    }
    template = {...detail,grant:'talisman',maximumCount:80};
    await open({type:'talisman'},12);
    assert.equal(send.disabled,false,'在线角色可以直接发护石');
    env.updateEquipmentControls();
    await submit();
    assert.equal(writes.at(-1).route,'characters/2/talisman');
    assert.equal(writes.at(-1).body.value,12);
    assert.equal(writes.length,expected + 8);
    // 入包超时后取消勾选，也必须续发原入包请求，不能改走邮件造成重复。
    env.window.GmSend = {autoBag: () => true, capacityError: () => false};
    env.onlineMailReady = true;
    template = {...detail, grant:'mail', maximumCount:9, amplifyRefusal:null};
    await open({}, 1);
    failOnce = true;
    const beforePending = writes.length;
    await submit();
    assert.equal(writes.at(-1).route,'characters/2/manage-items');
    const pendingBagId = writes.at(-1).body.requestId;
    assert.ok(pendingBagId);
    env.GmSend.autoBag = () => false;
    env.updateEquipmentControls();
    await submit();
    assert.equal(writes.at(-1).route,'characters/2/manage-items');
    assert.equal(writes.at(-1).body.requestId,pendingBagId);
    assert.equal(writes.length,beforePending + 2);
    assert(!writes.slice(beforePending).some(w => w.route.endsWith('equipment-mail')));
    console.log('GM equipment mail UI: PASS');
}
main().catch(error => { console.error(error); process.exitCode = 1; });
