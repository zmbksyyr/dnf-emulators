(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  let overview, selected = null, detail = null, pending = null, busy = false;
  const message = text => { $('message').textContent = text; };
  function element(tag, text) { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; return e; }
  function lock(value) { busy = value; document.querySelectorAll('button').forEach(b => b.disabled = value); $('retry').disabled = value; }
  async function api(path, body) {
    const r = await fetch(path, { method: body ? 'POST' : 'GET', headers: body ? { 'Content-Type': 'application/json', 'X-GM-Request': '1' } : {}, body: body ? JSON.stringify(body) : undefined });
    const data = await r.json(); if (!r.ok) { const e = new Error(data.error || `请求失败 (${r.status})`); e.status = r.status; throw e; } return data;
  }
  async function refresh() {
    overview = await api('/api/robots');
    const list = $('list'); list.replaceChildren();
    for (const r of overview.robots) { const b = element('button', `${r.name} · Lv.${r.level}\n${r.enabled ? '已配置启用' : '已关闭'}`); b.classList.toggle('selected', r.id === selected); b.onclick = () => run(async () => { selected = r.id; await refresh(); }); list.append(b); }
    if (!overview.robots.length) list.append(element('p', '暂无假人，点击“新建假人”。'));
    if (selected && overview.robots.some(r => r.id === selected)) { detail = await api(`/api/robots/${selected}`); render(); }
    else { selected = null; detail = null; newProfile(); }
  }
  async function run(fn) { if (busy || pending) return; lock(true); try { await fn(); } catch (e) { message(e.message); } finally { lock(false); } }
  async function mutate(action, extra = {}) {
    if (busy || pending) return;
    pending = { id: selected || crypto.randomUUID(), body: { requestId: crypto.randomUUID(), revision: detail?.record.revision || 0, action, ...extra } };
    await sendPending();
  }
  async function sendPending() {
    if (!pending || busy) return; lock(true);
    try { const result = await api(`/api/robots/${pending.id}`, pending.body); selected = result.detail.record.deleted ? null : pending.id; pending = null; $('retry').hidden = true; await refresh(); message(result.replayed ? '原操作已成功保存；本次重试没有重复执行。' : '已保存。'); }
    catch (e) { if (e.status && e.status < 500) { pending = null; $('retry').hidden = true; message(e.message); } else { $('retry').hidden = false; message(`未能确认结果：${e.message}\n请重试原操作；重复请求不会重复发放。`); } }
    finally { lock(false); }
  }
  function jobs(job = 0, growth = 0, awakening = 0) {
    $('job').replaceChildren(...overview.jobs.map(j => new Option(`${j.job} · ${j.name}`, j.job))); $('job').value = job;
    branches(growth, awakening);
  }
  function branches(growth = 0, awakening = 0) {
    const j = overview.jobs.find(j => j.job === +$('job').value); $('growth').replaceChildren(...j.growths.map(g => new Option(`转职 ${g}`, g)));
    if (j.growths.includes(+growth)) $('growth').value = growth;
    else if (detail && detail.record.profile.job === j.job && detail.record.profile.growth === +growth) {
      const stale = new Option(`转职 ${growth}（当前 PVF 不支持，请重新选择）`, growth); stale.disabled = true; $('growth').add(stale); $('growth').value = growth;
    }
    stages(awakening);
  }
  function stages(awakening = 0) { const j = overview.jobs.find(j => j.job === +$('job').value); const growth = +$('growth').value; const values = j.growths.includes(growth) ? [0, ...(j.awakeningStages[growth] || [])] : []; $('awakening').replaceChildren(...values.map(s => new Option(s ? `${s} 次觉醒` : '未觉醒', s))); if (values.includes(+awakening)) $('awakening').value = awakening; }
  function newProfile() { $('title').textContent = '新建假人'; $('managed').hidden = true; $('reset-label').hidden = true; $('name').value = ''; $('level').value = 1; $('job').disabled = false; jobs(); }
  function render() {
    const r = detail.record, p = r.profile; $('managed').hidden = false; $('reset-label').hidden = false; $('title').textContent = `${p.name} · 修订 ${r.revision}`;
    $('name').value = p.name; $('level').value = p.level; jobs(p.job, p.growth, p.awakening); $('job').disabled = true; $('reset-on-save').checked = false;
    $('enable').textContent = r.enabled ? '关闭' : '保存启用意图'; $('runtime').textContent = `${detail.runtime.reason} 城镇：${detail.runtime.townVisible ? '已出场' : '未运行'} / 组队：${detail.runtime.partyReady ? '可用' : '未接入'} / 战斗：${detail.runtime.combatReady ? '可用' : '未接入'}`;
    $('problems').textContent = detail.problems.join('\n'); $('page').value = p.activePage; renderItems(); renderSkills();
  }
  function renderItems() {
    $('inventory').replaceChildren();
    for (const view of detail.items) {
      const i = view.item, row = element('tr'), name = element('td', `#${i.instance} · ${view.name} (${i.item})`), position = element('td', `${i.address.space === 3 ? '穿戴' : '背包'} ${i.address.space}:${i.address.slot}`), actions = element('td'); actions.className = 'actions';
      if (view.wearSlots.length) { const target = element('select'); view.wearSlots.forEach((s, index) => target.add(new Option(`穿戴位 ${s.space}:${s.slot}`, index))); const wear = element('button', '穿戴 / 交换'); wear.onclick = () => mutate('move', { instance: i.instance, ...view.wearSlots[+target.value] }); actions.append(target, wear); }
      if (view.unequipTo) { const bag = element('button', '卸下'); bag.onclick = () => mutate('move', { instance: i.instance, space: view.unequipTo.space, slot: view.unequipTo.slot }); actions.append(bag); }
      const remove = element('button', '移除'); remove.onclick = () => { if (confirm(`从该假人移除 ${view.name}？`)) mutate('remove-item', { instance: i.instance }); }; actions.append(remove);
      if (view.isClone) { const look = element('button', '克隆外观'); look.onclick = () => { const value = prompt('填写本假人同部位普通时装的实例 ID；0 表示清除外观关联。', detail.record.profile.appearanceLinks[i.instance] || '0'); if (value !== null && /^\d+$/.test(value)) mutate('appearance', { instance: i.instance, appearance: +value }); }; actions.append(look); }
      row.append(name, position, actions); $('inventory').append(row);
    }
  }
  function renderSkills() {
    const page = +$('page').value; $('sp').textContent = `剩余 SP：${detail.remainingSp[page]}；活动页：${detail.record.profile.activePage + 1}`; $('skill-rows').replaceChildren();
    for (const s of detail.skills[page]) { const row = element('tr'), cell = element('td'), input = element('input'); input.type = 'number'; input.min = s.minimum; input.max = s.maximum; input.value = s.level; input.dataset.skill = s.id; cell.append(input); row.append(element('td', s.id), element('td', s.passive ? '被动' : '主动'), cell, element('td', `${s.minimum} – ${s.maximum}`)); $('skill-rows').append(row); }
  }
  $('job').onchange = () => branches(); $('growth').onchange = () => stages(); $('page').onchange = renderSkills;
  $('profile').onsubmit = e => { e.preventDefault(); const job = overview.jobs.find(j => j.job === +$('job').value), growth = +$('growth').value; if (!job?.growths.includes(growth)) { message('请选择当前 PVF 支持的转职分支。'); return; } mutate(selected ? 'profile' : 'create', { profile: { name: $('name').value, job: job.job, growth, awakening: +$('awakening').value, level: +$('level').value, resetSkills: $('reset-on-save').checked } }); };
  $('grant').onsubmit = e => { e.preventDefault(); mutate('grant', { item: +$('item-id').value, count: +$('count').value }); };
  $('skills').onsubmit = e => { e.preventDefault(); const page = +$('page').value; const values = [...document.querySelectorAll('[data-skill]')].map(i => ({ id: +i.dataset.skill, level: +i.value })).filter(s => detail.skills[page].find(x => x.id === s.id).level !== s.level); mutate('skills', { page, skills: values }); };
  $('enable').onclick = () => mutate('enable', { enabled: !detail.record.enabled }); $('revalidate').onclick = () => mutate('revalidate');
  $('delete').onclick = () => { if (confirm('删除该假人及其管理入口？玩家角色和物品不受影响。')) mutate('delete'); };
  $('active-page').onclick = () => mutate('active-page', { page: +$('page').value }); $('reset-skills').onclick = () => { if (confirm('重设该假人的两页技能为职业默认值？')) mutate('reset-skills'); };
  $('search').onsubmit = e => { e.preventDefault(); run(async () => { const data = await api(`/api/equipment?q=${encodeURIComponent($('query').value)}&limit=20`); $('search-results').replaceChildren(); for (const item of data.items) { const b = element('button', `${item.name} (${item.id})`); b.onclick = () => { $('item-id').value = item.id; }; $('search-results').append(b); } }); };
  $('reload').onclick = () => run(refresh); $('new').onclick = () => run(async () => { selected = null; detail = null; newProfile(); }); $('retry').onclick = sendPending;
  run(refresh);
})();
