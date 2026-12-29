'use strict';
const $ = id => document.getElementById(id);
const kind = $('kind'), item = $('item'), count = $('count'), quantity = $('quantity');
const codes = $('codes'), results = $('results'), notice = $('notice');
let pending = false, saved = true, lookup = 0;
const needSave = () => !saved && codes.value.length > 0;

function showBatch(text, summary) {
    codes.value = text;
    $('summary').textContent = summary;
    for (const id of ['copy','save','clear']) $(id).disabled = !text;
    saved = !text;
}
function resetLookup() {
    lookup++;
    results.hidden = true;
    results.replaceChildren();
    notice.textContent = '';
}
kind.onchange = () => {
    resetLookup();
    const gold = kind.value === 'gold';
    $('lookup').hidden = item.disabled = gold;
    item.value = $('query').value = '';
    count.max = gold ? 100000000 : 1000000;
    count.value = gold ? 10000 : 1;
};
$('query').oninput = resetLookup;
$('query').onkeydown = event => {
    if (event.key === 'Enter') { event.preventDefault(); $('find').click(); }
};
$('find').onclick = async () => {
    resetLookup();
    const id = lookup;
    const q = $('query').value.trim();
    if (!q) { notice.textContent = '请先输入名称或编号。'; return; }
    notice.textContent = '正在搜索…';
    item.value = '';
    try {
        const query = new URLSearchParams({q, kind: kind.value, limit: '50'});
        const res = await fetch('/api/items/page?' + query, {redirect:'error'});
        if (!res.ok) throw Error();
        const data = await res.json();
        if (lookup !== id) return;
        if (!data.configured) { notice.textContent = '物品索引尚未就绪，请稍后再试。'; return; }
        if (!data.items.length) { notice.textContent = '未找到匹配的物品。'; return; }
        results.add(new Option('请选择物品',''));
        for (const row of data.items) results.add(new Option(row.name + '  ·  ' + row.id, row.id));
        results.hidden = false;
        notice.textContent = '显示前 ' + data.items.length + ' 项，请核对编号后选择。';
    } catch { if (id === lookup) notice.textContent = '查询失败，请检查 GM 服务。'; }
};
results.onchange = () => { item.value = results.value; };
item.oninput = resetLookup;

$('batch').onsubmit = async event => {
    event.preventDefault();
    if (pending || (needSave() && !confirm('上批兑换码尚未保存，仍要生成新的一批吗？'))) return;
    const reward = {itemId: kind.value === 'gold' ? 1 : item.valueAsNumber,
                    count: count.valueAsNumber, quantity: quantity.valueAsNumber};
    lookup++;
    pending = true;
    $('issue').disabled = true;
    notice.textContent = '正在生成…';
    try {
        const res = await fetch('/api/cdk/generate', {
            method:'POST', redirect:'error', headers:{'Content-Type':'application/json'}, body:JSON.stringify(reward)
        });
        const data = await res.json();
        if (!res.ok || !data.ok) { notice.textContent = data.message || '未生成，请检查奖励设置。'; return; }
        const title = reward.itemId === 1 ? '金币' : '物品 #' + reward.itemId;
        showBatch(data.codes.join('\n'), title + ' × ' + reward.count + '  ·  ' + data.codes.length + ' 个码');
        notice.textContent = '生成成功，请及时保存本批兑换码。';
    } catch { notice.textContent = '未收到确认，请先检查服务状态，避免重复生成。'; }
    finally { pending = false; $('issue').disabled = false; }
};
$('copy').onclick = async () => {
    const text = codes.value;
    try {
        await navigator.clipboard.writeText(text);
        if (codes.value === text) { saved = true; notice.textContent = '已复制全部兑换码。'; }
    } catch { codes.select(); notice.textContent = '请按 Ctrl+C 复制。'; }
};
$('save').onclick = () => {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([codes.value + '\n'], {type:'text/plain'}));
    link.download = 'DNF115-CDK-' + Date.now() + '.txt';
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 30000);
    saved = true;
};
$('clear').onclick = () => {
    if (needSave() && !confirm('尚未保存，确认清空显示吗？')) return;
    showBatch('', '本次生成');
    notice.textContent = '';
};
window.addEventListener('beforeunload', e => {
    if (needSave() || pending) { e.preventDefault(); e.returnValue = ''; }
});
window.addEventListener('pagehide', () => showBatch('', '本次生成'));
