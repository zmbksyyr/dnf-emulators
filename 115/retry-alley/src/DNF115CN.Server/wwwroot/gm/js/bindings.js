// 全部事件绑定与启动调用只放这里，最后加载：改了别的脚本也不会断掉绑定链。
'use strict';

let pendingTab = '';
function findRole() {
  const box = $('#character-search'); box.focus(); box.select();
}
function quickTab(name) {
  if (!state.character) {
    pendingTab = name;
    $('#selection-empty').textContent = '请先选角色，选择后会打开对应功能。';
    findRole(); return;
  }
  switchTab(name);
  $('#character-header').scrollIntoView({block:'nearest'});
  if (name === 'browse') { $('#browse-query').focus(); $('#browse-query').select(); }
}
$('#find-role').addEventListener('click', findRole);
$('#all-roles').addEventListener('click', () => { $('#account-search').value = ''; selectAccount(-1); findRole(); });
$('#character-search').addEventListener('keydown', event => {
  if (event.key !== 'Enter' || event.isComposing) return;
  const rows = $$('#character-list li[data-character-id]');
  if (rows.length === 1) selectCharacter(Number(rows[0].dataset.characterId));
});
for (const button of $$('[data-quick]')) button.addEventListener('click', () => quickTab(button.dataset.quick));
$('#open-events').addEventListener('click', () => {
  $('#ops-fold').open = true;
  const target = $('[data-ops="activities"]');
  if (!target.classList.contains('active') || $('#ops-panel').classList.contains('hidden')) target.click();
  target.scrollIntoView({block:'nearest'});
});
for (const preset of $$('[data-preset]')) preset.addEventListener('click', () => {
  $('#browse-form').reset();
  const q = preset.dataset.preset;
  $('#browse-query').value = q;
  applyBrowseFilter({ q, kind:null, type:null, rarity:null, minLevel:0, maxLevel:0, setIndex:null, job:null });
});
function switchTab(name) {
  for (const tab of $$('#tabs .tab')) tab.classList.toggle('active', tab.dataset.tab === name);
  for (const page of $$('.tab-page')) page.classList.toggle('hidden', page.id !== 'tab-' + name);
}
$('#collection-read').addEventListener('click', () => run(readCollections));
$('#storage-space').addEventListener('change', renderStorage);
$('#storage-refresh').addEventListener('click', () => run(() => loadStorage(state.epoch)));
$('#storage-set-capacity').addEventListener('click', () => run(() => mutateStorage('capacity', {space: Number($('#storage-space').value), capacity: Number($('#storage-capacity').value)})));
$('#storage-sort').addEventListener('click', () => run(sortStorage));
$('#storage-move').addEventListener('click', () => run(moveStorage));
$('#storage-deposit').addEventListener('click', () => run(() => mutateStorage('gold', {amount: Number($('#storage-gold').value), deposit: true})));
$('#storage-withdraw').addEventListener('click', () => run(() => mutateStorage('gold', {amount: Number($('#storage-gold').value), deposit: false})));

document.addEventListener('click', (event) => {
  const target = event.target;
  if (!(target instanceof HTMLElement)) return;

  const tab = target.closest('#tabs .tab');
  if (tab) return switchTab(tab.dataset.tab);

  const account = target.closest('#account-list li[data-account-id]');
  if (account) return selectAccount(Number(account.dataset.accountId));

  const character = target.closest('#character-list li[data-character-id]');
  if (character) return selectCharacter(Number(character.dataset.characterId));

  const category = target.closest('#inventory-nav .cat');
  if (category) return selectInventoryCategory(category.dataset.category);

  const group = target.closest('[data-browse-group]');
  if (group) {
    const title = group.dataset.browseGroup;
    if (browseState.expanded.has(title)) browseState.expanded.delete(title);
    else browseState.expanded.add(title);
    return renderCategoryNav();
  }

  const browseCategory = target.closest('[data-browse-type]');
  if (browseCategory) {
    return applyBrowseFilter({
      kind: browseCategory.dataset.browseKind || null,
      type: browseCategory.dataset.browseType || null,
      setIndex: null,
    });
  }

  const send = target.closest('[data-send-item]');
  if (send) {
    const item = browseState.page.rows.find((row) => String(row.id) === send.dataset.sendItem);
    if (item) return run(async () => openGive(item));
  }

  const set = target.closest('[data-set-item]');
  if (set) return run(() => loadSet(set.dataset.setItem));

  const pack = target.closest('[data-package-item]');
  if (pack) return run(() => loadPackage(pack.dataset.packageItem));

  const containers = target.closest('[data-container-item]');
  if (containers) return run(() => loadContainers(containers.dataset.containerItem));

  const fill = target.closest('[data-package-fill]');
  if (fill) return run(() => sendPackage(fill.dataset.packageFill));

  const questReady = target.closest('[data-quest-ready]');
  if (questReady) return run(() => questAction(questReady.dataset.questReady, 'ready'));

  const material = target.closest('[data-material-apply]');
  if (material) {
    const item = material.dataset.materialApply;
    const input = document.querySelector(`[data-material-item="${item}"]`);
    return run(() => setMaterial(item, input ? input.value : 0));
  }

  const cancel = target.closest('[data-cancel-mail]');
  if (cancel) return run(() => cancelMail(cancel.dataset.cancelMail));

  const deletion = target.closest('[data-delete-instance]');
  if (deletion) return run(() => deleteInventory([Number(deletion.dataset.deleteInstance)]));
  const complete = target.closest('[data-complete-quest]');
  if (complete) return run(() => mutateProgression('complete-quest', {value: Number(complete.dataset.completeQuest)}, '完成该主线任务且不发奖励？'));
  const deleteMail = target.closest('[data-delete-mail]');
  if (deleteMail) return run(() => mutateProgression('mail-delete', {mailIds: [Number(deleteMail.dataset.deleteMail)]}, '删除邮件记录并撤销未领附件？已领物品不回收。'));

  const blocked = target.closest('[data-capability]');
  if (blocked) return callCapability(blocked.dataset.capability);
});

// 悬停说明：图标和名称都触发；离开行就收起。
document.addEventListener('mouseover', (event) => {
  const holder = event.target instanceof HTMLElement ? event.target.closest('[data-preview-item]') : null;
  if (holder) showPreview(holder.dataset.previewItem, event.clientX, event.clientY);
});
document.addEventListener('mouseout', (event) => {
  const holder = event.target instanceof HTMLElement ? event.target.closest('[data-preview-item]') : null;
  if (holder) hidePreview();
});
document.addEventListener('scroll', hidePreview, true);

$('#account-search').addEventListener('input', renderAccounts);
$('#character-search').addEventListener('input', renderCharacters);
$('#btn-refresh').addEventListener('click', () => run(async () => {
  await loadCapabilities();
  await loadAccounts();
  if (state.character) await refreshCharacterTabs();
  toast('已刷新');
}));

$('#browse-form').addEventListener('submit', (event) => {
  event.preventDefault();
  applyBrowseFilter({
    q: $('#browse-query').value.trim(),
    rarity: $('#browse-rarity').value === '' ? null : Number($('#browse-rarity').value),
    minLevel: Number($('#browse-min').value) || 0,
    maxLevel: Number($('#browse-max').value) || 0,
    job: $('#browse-job').value || null,
  });
});

$('#browse-reset').addEventListener('click', () => {
  $('#browse-query').value = '';
  $('#browse-rarity').value = '';
  $('#browse-job').value = '';
  $('#browse-min').value = '';
  $('#browse-max').value = '';
  applyBrowseFilter({ q: '', kind: null, type: null, rarity: null, minLevel: 0, maxLevel: 0, setIndex: null, job: null });
});

$('#browse-prev').addEventListener('click', () =>
  run(() => loadBrowse(browseState.page.offset - browseState.page.limit)));
$('#browse-next').addEventListener('click', () =>
  run(() => loadBrowse(browseState.page.offset + browseState.page.limit)));
$('#browse-page-size').addEventListener('change', () => {
  browseState.page.limit = Number($('#browse-page-size').value) || 50;
  run(() => loadBrowse(0));
});

// 发放对话框：遮罩、取消、Esc 都只是关闭；确认才发。
$('#give-close').addEventListener('click', () => closeGive());
$('#give-cancel').addEventListener('click', () => closeGive());
$('#give-overlay').addEventListener('click', (event) => {
  if (event.target === $('#give-overlay')) closeGive();
});
document.addEventListener('keydown', (event) => {
  if (event.key === 'Escape' && !$('#give-overlay').classList.contains('hidden')) closeGive();
});
$('#give-form').addEventListener('submit', (event) => {
  event.preventDefault();
  run(submitGive);
});

$('#btn-level').addEventListener('click', () => run(setLevel));
$('#btn-gold').addEventListener('click', () => run(setGold));
$('#btn-cash').addEventListener('click', () => run(creditCash));
$('#btn-quest-accept').addEventListener('click', () => run(acceptQuestFromInput));
$('#btn-cancel-pending').addEventListener('click', () => run(cancelPendingMail));
// 写入口表单只用按钮提交，避免回车误触。
$('#write-form').addEventListener('submit', (event) => event.preventDefault());

$('#btn-progression').addEventListener('click', () => run(async () => { pendingProgression = null; await refreshCharacterTabs(); }));
for (const key of ['name','expertjob','progress','honor','guild-honor','oath'])
    $('#set-' + key).addEventListener('click', () => run(() => applyProfile(key)));
  $('#write-growth').addEventListener('change', renderAwakening);
$('#btn-growth').addEventListener('click', () => run(() => mutateProgression('growtype', {value: Number($('#write-growth').value), awakening: Number($('#write-awakening').value)}, '设置所选转职与觉醒？实际变化时重置两页技能，装备与客户端设置保留。')));
$('#btn-unlock').addEventListener('click', () => run(() => mutateProgression('unlock-special-slots', {}, '解锁辅助装备、魔法石和耳环槽？')));
$('#btn-sp').addEventListener('click', () => run(() => mutateProgression('add-sp', {value: Number($('#write-sp').value)}, '增加所填SP？此操作累加，重发同一请求不重复增加。')));
$('#btn-customization').addEventListener('click', () => run(() => mutateProgression('add-customization', {value: Number($('#write-customization').value)}, '增加技能定制点？')));
$('#btn-main-quests').addEventListener('click', () => run(() => mutateProgression('complete-main-quests', {}, `完成PVF规划的 ${progressionView?.mainQuests.length || 0} 条当前及低等级主线？不发放经验、物品或金币奖励。`)));
$('#btn-inventory-clear').addEventListener('click', () => run(() => {
  if (!inventoryCategory || inventoryCategory === 'shared') throw new Error('请先选择具体背包分类，共享余额使用独立入口');
  return deleteInventory(inventoryView.rows.filter(i => i.category === inventoryCategory).map(i => i.instance));
}));

run(async () => {
  await loadCapabilities();
  await loadAccounts();
  if (state.runtime && state.runtime.index) {
    await loadCategories();
    await loadBrowse(0);
  }
});
