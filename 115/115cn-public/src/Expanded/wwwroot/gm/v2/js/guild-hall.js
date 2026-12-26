// #2232 test aid: the selected character's guild hall resources (guild-wide). The server keeps the rules and refreshes
// online members; this page only reads, sets the three values against what it read, and ends a running upgrade.
(() => {
  const names = {
    400001060: '公会守护石', 400001061: '公会守护精灵', 400001062: '公会强化机', 400001063: '公会锻造炉',
    400001064: '公会训练教官', 400001065: '公会炼金术师', 400001066: '公会魔法师', 400001067: '公会工程师'
  };
  // Client strings 75956..75960 (grade 0..4).
  const grades = ['初级公会', '中级公会', '高级公会', '守护之翼', '征服之翼'];
  const ranks = { 1: '会长', 2: '副会长', 3: '优秀成员', 4: '普通成员', 5: '成员' };
  const panel = document.querySelector('[data-panel="testing"]');
  const summary = document.getElementById('guild-hall-summary');
  const form = document.getElementById('guild-hall-form');
  const table = document.getElementById('guild-hall-table');
  const body = document.getElementById('guild-hall-npcs');
  const inputs = { experience: document.getElementById('guild-hall-experience'), fund: document.getElementById('guild-hall-fund'),
    crystal: document.getElementById('guild-hall-crystal') };
  let view = null, owner = null, sequence = 0;

  function remaining(end, now) {
    let seconds = Math.max(0, end - now);
    const days = Math.floor(seconds / 86400); seconds %= 86400;
    const hours = Math.floor(seconds / 3600), minutes = Math.floor(seconds % 3600 / 60);
    return days ? `${days}天${hours}小时` : hours ? `${hours}小时${minutes}分` : `${minutes}分`;
  }
  function clear(text) {
    view = null; form.hidden = true; table.hidden = true; body.replaceChildren(); summary.textContent = text;
  }
  function render(data) {
    view = data;
    summary.textContent = `${data.name}（公会 ${data.guild}，本角色${ranks[data.rank] ?? `职级${data.rank}`}）：` +
      `${grades[data.grade] ?? `阶级${data.grade}`} ${data.level}级，经验 ${data.experience}（本阶级满 ${data.gradeFullExperience}，` +
      `表上限 ${data.maximumExperience}），公会资金 ${data.fund}，纯粹的结晶体 ${data.crystal}/${data.crystalLimit}。`;
    inputs.experience.max = data.maximumExperience; inputs.fund.max = data.maximumFund; inputs.crystal.max = data.crystalLimit;
    inputs.experience.value = data.experience; inputs.fund.value = data.fund; inputs.crystal.value = data.crystal;
    body.replaceChildren(...data.npcs.map(npc => {
      const row = document.createElement('tr');
      const upgrade = npc.upgradeEnd <= 0 ? '—' : npc.upgradeEnd <= data.now ? '已到期，待游戏内结算' : `升级中，剩余${remaining(npc.upgradeEnd, data.now)}`;
      const contract = !npc.contract ? '不需要' : npc.contractEnd > data.now ? `剩余${remaining(npc.contractEnd, data.now)}` : '未签约';
      for (const text of [names[npc.npc] ?? String(npc.npc), npc.contract ? '契约' : '免费', `${npc.level}/${npc.maximumLevel}`, upgrade, contract]) {
        const cell = document.createElement('td'); cell.textContent = text; row.append(cell);
      }
      return row;
    }));
    form.hidden = false; table.hidden = false;
  }
  async function load() {
    if (!selected) { clear('请先选择角色。'); return; }
    const id = selected.id, current = ++sequence;
    owner = id; summary.textContent = '正在读取…';
    try {
      const data = await api(`characters/${id}/guild-hall`);
      if (current === sequence) render(data);
    } catch (error) {
      if (current === sequence) clear(error.message);
    }
  }
  async function write(path, payload, done) {
    if (!selected || !view || selected.id !== owner) { message('请先读取当前角色的公会资源。', 'error'); return; }
    busy = true; lock();
    try {
      const data = await api(`characters/${owner}/${path}`, payload);
      render(data); message(done);
    } catch (error) {
      message(error.message, 'error');
      if (error.confirmed && error.httpStatus === 409) await load();
    } finally { busy = false; lock(); }
  }

  document.getElementById('guild-hall-refresh').onclick = load;
  document.getElementById('guild-hall-fill').onclick = () => { if (view) inputs.experience.value = view.gradeFullExperience; };
  form.onsubmit = event => {
    event.preventDefault();
    if (!view) return;
    const value = { experience: Number(inputs.experience.value), fund: Number(inputs.fund.value), crystal: Number(inputs.crystal.value) };
    if (Object.values(value).some(v => !Number.isSafeInteger(v) || v < 0)) { message('请输入非负整数。', 'error'); return; }
    write('guild-hall', { expected: { experience: view.experience, fund: view.fund, crystal: view.crystal }, value },
      '公会资源已保存；在线成员在服务端处理下一个包后收到新数值。');
  };
  document.getElementById('guild-hall-finish').onclick = () => {
    if (!view?.npcs.some(npc => npc.upgradeEnd > 0)) { message('该公会没有进行中的升级。', 'warning'); return; }
    write('guild-hall/finish-upgrade', {}, '升级已到期；服务端处理下一个包后完成，在线成员会收到新等级。');
  };
  document.addEventListener('dnf110:character-selected', () => {
    if (selected?.id === owner) return;
    sequence++; clear('选择角色后点“读取”。');
    if (!panel.hidden) load();
  });
  new MutationObserver(() => { if (!panel.hidden && selected && selected.id !== owner) load(); })
    .observe(panel, { attributes: true, attributeFilter: ['hidden'] });
})();
