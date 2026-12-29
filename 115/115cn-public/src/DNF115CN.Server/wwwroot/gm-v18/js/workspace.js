(() => {
  const context = window.DNF110GMContext;
  const byId = id => document.getElementById(id);
  const page = byId('tool-page'), character = byId('tool-character');
  const navigation = document.querySelector('#content > .tabs');
  navigation.classList.add('tool-navigation');
  navigation.setAttribute('role', 'navigation');
  navigation.setAttribute('aria-label', '角色工具功能');
  document.querySelector('.tool-header').after(navigation);
  page.closest('label').classList.add('tool-page-picker');
  const compose = document.createElement('button');
  compose.id = 'send-mail'; compose.type = 'button'; compose.textContent = '发送邮件';
  byId('status').before(compose);
  const composeDialog = document.createElement('dialog');
  composeDialog.id = 'mail-compose-dialog'; composeDialog.className = 'progression-dialog mail-compose-dialog';
  composeDialog.setAttribute('aria-labelledby', 'mail-compose-title');
  composeDialog.innerHTML = '<form method="dialog"><div class="progression-heading"><h3 id="mail-compose-title">发送邮件</h3>' +
    '<button value="cancel" class="secondary" aria-label="关闭发送邮件">×</button></div>' +
    '<p id="mail-compose-recipient"></p><div class="mail-compose-choices"></div>' +
    '<p class="hint">选择附件类型，挑选物品后确认发送。发放的物品会进入游戏邮箱。</p></form>';
  document.body.append(composeDialog);
  for (const [tab, label, description] of [
    ['give', '装备和武器', '选择装备，也可设置强化、增幅与锻造'],
    ['stackables', '物品、材料与礼盒', '搜索物品名称或编号，填写发放数量'],
    ['wardrobe', '时装搭配', '试穿后发送整套或单件装扮']
  ]) {
    const choice = document.createElement('button'); choice.type = 'button';
    const title = document.createElement('strong'); title.textContent = label;
    const hint = document.createElement('span'); hint.textContent = description;
    choice.append(title, hint);
    choice.onclick = () => { composeDialog.close(); document.querySelector('[data-tab="' + tab + '"]').click(); };
    composeDialog.querySelector('.mail-compose-choices').append(choice);
  }
  function openCompose() {
    const recipient = context.getCharacter();
    if (!context.getStatus().mailReady || context.getStatus().busy) return;
    if (!recipient) return;
    byId('mail-compose-recipient').textContent = '收件角色：' + recipient.name;
    composeDialog.showModal();
  }
  compose.onclick = openCompose;
  const mailCompose = compose.cloneNode(true); mailCompose.id = 'mail-compose'; mailCompose.onclick = openCompose;
  const mailActions = document.createElement('div'); mailActions.className = 'mail-heading-actions';
  const mailRefresh = byId('mail-refresh');
  mailRefresh.replaceWith(mailActions); mailActions.append(mailCompose, mailRefresh);
  const preview = () => byId('wardrobe-avatar-preview').studioPreview;
  const tray = document.querySelector('.wardrobe-tray');
  tray.insertBefore(byId('wardrobe-current-detail'), tray.querySelector('.wardrobe-tray-heading'));
  tray.insertBefore(byId('wardrobe-preview-slots'), byId('wardrobe-current-detail'));
  function fitWorkspace() {
    if (!document.body.classList.contains('studio-mode')) return;
    const workspace = document.querySelector('.wardrobe-workspace'), stage = document.querySelector('.wardrobe-stage');
    const narrow = innerWidth <= 850;
    // A narrow page scrolls vertically; keep room for the canvas below its wrapped toolbar.
    const height = Math.max(narrow ? 520 : 250, Math.floor(innerHeight - workspace.getBoundingClientRect().top - 12));
    workspace.style.height = narrow ? 'auto' : height + 'px';
    stage.style.height = narrow ? height + 'px' : '100%';
    stage.classList.toggle('short-stage', height < 480);
    if (preview()) preview().dirty = true;
  }
  new ResizeObserver(fitWorkspace).observe(document.querySelector('.wardrobe-header'));
  window.addEventListener('resize', fitWorkspace);
  function characters() {
    const current = context.getCharacter()?.character_id;
    const options = context.getCharacters();
    character.replaceChildren();
    for (const item of options) {
      const option = document.createElement('option');
      option.value = String(item.id); option.textContent = item.name + ' · Lv.' + item.level + ' · 账号 ' + item.accountId;
      option.selected = String(item.id) === String(current); character.append(option);
    }
    if (!options.length) { const option = document.createElement('option'); option.textContent = '暂无角色'; character.append(option); }
    controls();
  }
  function controls() {
    character.disabled = !context.getCharacters().length || context.getStatus().busy;
    compose.disabled = mailCompose.disabled = !context.getCharacter() || !context.getStatus().mailReady || context.getStatus().busy;
    if (composeDialog.open) {
      if (!context.getCharacter() || !context.getStatus().mailReady || context.getStatus().busy) composeDialog.close();
      else byId('mail-compose-recipient').textContent = '收件角色：' + context.getCharacter().name;
    }
  }
  character.onchange = async () => {
    try { await context.selectCharacter(character.value); }
    catch { context.toast('角色暂时无法读取，请重试。', true); }
  };
  document.addEventListener('dnf110:characters-updated', characters);
  document.addEventListener('dnf110:character-selected', characters);
  document.addEventListener('dnf110:state-changed', controls);
  const pageScroll = new Map(); let lastPage = page.value;
  page.onchange = () => document.querySelector('[data-tab="' + page.value + '"]')?.click();
  for (const button of document.querySelectorAll('[data-tab]')) button.addEventListener('click', () => {
    pageScroll.set(lastPage, byId('detail').scrollTop);
    page.value = button.dataset.tab; lastPage = page.value;
    for (const tab of navigation.querySelectorAll('[data-tab]')) {
      if (tab === button) tab.setAttribute('aria-current', 'page');
      else tab.removeAttribute('aria-current');
    }
    document.body.classList.toggle('studio-mode', page.value === 'wardrobe');
    byId('detail').scrollTop = pageScroll.get(page.value) || 0;
    requestAnimationFrame(fitWorkspace);
    history.replaceState(null, '', '#' + page.value);
    if (preview()) preview().dirty = true;
  });
  byId('wardrobe-focus').onclick = () => {
    const focused = document.querySelector('.wardrobe-lab').classList.toggle('is-focused');
    byId('wardrobe-focus').textContent = focused ? '显示衣橱' : '专注预览';
    byId('wardrobe-focus').setAttribute('aria-pressed', String(focused));
    requestAnimationFrame(fitWorkspace);
  };
  byId('wardrobe-fit').onclick = () => preview()?.fit();
  byId('wardrobe-play').onclick = () => {
    const renderer = preview(); if (!renderer) return;
    renderer.setPlaying(!renderer.playing);
    byId('wardrobe-play').textContent = renderer.playing ? '暂停' : '播放';
  };
  byId('wardrobe-background').onchange = () => {
    byId('wardrobe-avatar-preview').style.background =
      { dark: '#121821', gray: '#73787e', light: '#eeece6' }[byId('wardrobe-background').value];
  };
  byId('wardrobe-play').textContent = matchMedia('(prefers-reduced-motion: reduce)').matches ? '播放' : '暂停';
  fetch('/api/setup').then(response => response.json()).then(config => {
    byId('setup-open').hidden = config.launcherManaged === true;
    document.body.classList.toggle('launcher-embedded', config.launcherManaged === true);
  }).catch(() => {});
  const requested = location.hash.slice(1);
  if ([...page.options].some(option => option.value === requested)) { page.value = requested; page.onchange(); }
  navigation.querySelector('[data-tab="' + page.value + '"]')?.setAttribute('aria-current', 'page');
  characters();
})();
