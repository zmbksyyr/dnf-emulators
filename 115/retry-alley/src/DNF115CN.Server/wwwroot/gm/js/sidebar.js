// 账号与角色选择。角色列表按账号过滤，也支持直接搜角色名。
'use strict';

async function loadAccounts() {
  state.accounts = await api('/accounts');
  renderAccounts();
  await loadCharacters();
}

function renderAccounts() {
  const query = $('#account-search').value.trim().toLowerCase();
  const rows = state.accounts.filter((item) => !query
    || String(item.accountId) === query
    || item.accountName.toLowerCase().includes(query));
  $('#account-count').textContent = `${rows.length} / ${state.accounts.length}`;
  const list = $('#account-list');
  list.replaceChildren();
  for (const account of rows) {
    const li = document.createElement('li');
    li.dataset.accountId = account.accountId;
    if (state.account && state.account.accountId === account.accountId) li.className = 'active';
    const name = document.createElement('span');
    name.className = 'grow-name';
    name.textContent = account.accountName + (account.disabled ? '（已停用）' : '');
    const meta = document.createElement('span');
    meta.className = 'hint';
    meta.textContent = `#${account.accountId} · ${account.characters} 角色`;
    li.append(name, meta);
    list.append(li);
  }
  if (rows.length === 0) list.innerHTML = '<li class="hint">没有匹配的账号</li>';
}

let roleListRevision = 0;
async function loadCharacters() {
  const accountId = state.account ? state.account.accountId : -1;
  const revision = ++roleListRevision;
  const rows = await api('/characters?accountId=' + accountId);
  if (revision !== roleListRevision) return;
  state.characters = rows;
  renderCharacters();
}

function renderCharacters() {
  const query = $('#character-search').value.trim().toLowerCase();
  const rows = state.characters.filter((item) => !query
    || String(item.characterId) === query
    || item.name.toLowerCase().includes(query));
  $('#character-count').textContent = `${rows.length} / ${state.characters.length}`;
  const list = $('#character-list');
  list.replaceChildren();
  for (const character of rows) {
    const li = document.createElement('li');
    li.dataset.characterId = character.characterId;
    if (state.character && state.character.characterId === character.characterId) li.className = 'active';
    const name = document.createElement('span');
    name.className = 'grow-name';
    name.textContent = character.name;
    const meta = document.createElement('span');
    meta.className = 'hint';
    meta.textContent = `#${character.characterId} · Lv${character.level}`;
    li.append(name, meta);
    list.append(li);
  }
  if (rows.length === 0) {
    list.innerHTML = state.account
      ? '<li class="hint">该账号没有角色</li>'
      : '<li class="hint">先选择一个账号</li>';
  }
}

function selectAccount(accountId) {
  state.account = state.accounts.find((item) => item.accountId === accountId) || null;
  state.epoch++;
  state.character = null;
  state.characters = [];
  $('#character-search').value = '';
  renderCharacters();
  clearCollectionViews();
  renderAccounts();
  $('#selection').classList.add('hidden');
  $('#selection-empty').classList.remove('hidden');
  run(loadCharacters);
}

function selectCharacter(characterId) {
  const character = state.characters.find((item) => item.characterId === characterId);
  if (!character) return;
  state.character = character;
  // 从角色反选账号：角色列表可能来自“全部账号”。
  if (!state.account || state.account.accountId !== character.accountId) {
    state.account = state.accounts.find((item) => item.accountId === character.accountId) || state.account;
    renderAccounts();
  }
  state.epoch += 1;
  renderCharacters();
  $('#selection-empty').classList.add('hidden');
  $('#selection').classList.remove('hidden');
  run(refreshCharacterTabs);
  if (pendingTab) { const next = pendingTab; pendingTab = ''; quickTab(next); }
}

async function refreshCharacterTabs() {
  const epoch = state.epoch;
  renderCharacterHeader();
  await Promise.all([
    loadInventory(epoch),
    loadStorage(epoch),
    loadQuests(epoch),
    loadMailbox(epoch),
    loadProgression(epoch),
  ]);
}
