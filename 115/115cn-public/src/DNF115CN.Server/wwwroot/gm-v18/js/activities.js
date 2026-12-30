(() => {
  'use strict';
  // 活动管理：全部 PVF 活动的开关、定时与日历显示。名称、窗口与开关状态都来自服务端，页面只保存未提交的输入。
  const tab = document.createElement('button'); tab.className = 'tab'; tab.dataset.tab = 'activities'; tab.textContent = '活动管理';
  (document.querySelector('[data-tab="drop-rates"]') || document.querySelector('[data-tab="dungeon-rules"]')).after(tab);
  const option = document.createElement('option'); option.value = 'activities'; option.textContent = '活动管理';
  document.getElementById('tool-page').append(option);
  const panel = document.createElement('section'); panel.dataset.panel = 'activities'; panel.className = 'activity-manager'; panel.hidden = true;
  panel.innerHTML = `
    <header class="am-head">
      <div><h2>活动管理</h2><p class="am-stats" aria-live="polite">正在读取…</p></div>
      <div class="am-actions"><label class="am-search">搜索<input type="search" placeholder="名称、代号、ID 或路径"></label>
        <button type="button" class="am-reload">重新读取</button></div>
    </header>
    <p class="am-banner">开启后服务端立即向在线角色下发活动表（副本内的角色回城后刷新），客户端显示活动按钮与活动日历。
      各活动的玩法、奖励领取等协议尚未接通，只能先确认显示；接通后在此逐项标注。</p>
    <div class="am-toolbar">
      <label>状态<select class="am-status">
        <option value="">全部</option><option value="active">当前生效</option><option value="calendar">日历显示</option>
        <option value="gm">GM 已开启</option><option value="scheduled">定时</option><option value="default">服务端默认</option>
        <option value="off">已关闭</option><option value="inactive">未开启</option></select></label>
      <label>类型<select class="am-region"><option value="">全部</option></select></label>
      <label>分类<select class="am-category"><option value="">全部</option><option value="2">商城/礼包</option>
        <option value="3">普通活动</option><option value="4">内容玩法</option></select></label>
      <span class="am-count"></span>
      <span class="am-bulk"><button type="button" class="am-bulk-on">开启筛选结果</button><button type="button" class="am-bulk-off">关闭筛选结果</button></span>
    </div>
    <div class="am-reason"><label>操作原因<input maxlength="60" value="GM 活动管理"></label><span>写入服务端日志，便于核对是谁在何时切换了活动。</span></div>
    <p class="am-message" role="status"></p>
    <div class="am-grid"></div>
    <footer class="am-foot"></footer>`;
  const neighbour = document.querySelector('[data-panel="drop-rates"]');
  if (neighbour) neighbour.after(panel); else document.getElementById('content').append(panel);
  const $ = selector => panel.querySelector(selector);
  const categories = { 2: '商城/礼包', 3: '普通活动', 4: '内容玩法' };
  // ★ 2026-10-20：PVF 活动英文代号 → 国服语义中文翻译（来源 activity_cn.py，仅当无自定义日历名时使用）
  const ACTIVITY_CN = {
    'ThreeBuffEvent': '三倍BUFF活动',
    'FatigueSpeedUpEvent': '疲劳值加速活动',
    'King_Of_Pick': '选择之王',
    'EventObject': '活动对象',
    'NpcAniDecoSeasonEvent': 'NPC动画装饰赛季活动',
    'NewbieFestival': '新星庆典',
    'NameDefense': '名字保卫战',
    'HiddenMissionEvent': '隐藏任务活动',
    'CountDownEvent': '倒计时活动',
    'NexonPlayEvent': 'Nexon联玩活动',
    'HoneyTime': '蜜糖时刻',
    'AssaultReady': '突击准备',
    'JuiceMarketSeason6': '果汁市场S6',
    'NoticeLiveContentEvent': '直播内容公告活动',
    'MakingHamburgEvent': '制作汉堡活动',
    'BoostUpLostLand': '失落之地加速成长',
    'Harmony': '调和',
    'NewJobDailyEvent': '新职业每日活动',
    'TimeAttendance': '限时签到',
    'TarotCard': '塔罗牌',
    'MakethHalloween': '万圣节制作',
    'WanderingBandTown': '流浪乐团小镇',
    'MiracleThousandSeasNote': '奇迹千海笔记',
    'DailySelectMission': '每日选择任务',
    'NewFriendHighFiveEvent': '新朋友击掌活动',
    'DirtyBlood': '污秽之血',
    'ChildrenDay': '儿童节活动',
    'EmPCRoomProperDungeonEvent': '网吧专属副本活动',
    'Spacetime': '时空',
    'CSATCheerup': '高考应援',
    'NewAradPass': '新阿拉德通行券',
    'PresentForMintai': '敏泰的礼物',
    'ReverseHotTime': '反向热点时刻',
    'SecurityEvent': '安全活动',
    'AnotherWorldEvent': '异世界活动',
    'AttendanceWar': '签到大战',
    'LiaLab2': '莉亚实验室2',
    'ReturnUserAccessEvent': '回归用户活动',
    'EventCharacterMission': '活动角色任务',
    'Summer2021Attendance': '2021夏日签到',
    '16thEvent': '16周年活动',
    'LegendOfBits': '比特传说',
    'TimeAttendanceRandomPick': '限时签到随机抽',
    'dalbi': '达尔比',
    'Halloween': '万圣节',
    'SafeAmplifySyndrome': '安全增幅活动',
    'PrepareSummerSpecialShow': '夏日特别秀准备',
    'MonthlyItemRewardEvent': '月度物品奖励活动',
    'VenusRankingEvent': '维纳斯排行活动',
    'BoostUp': '成长加速',
    'BroadcastMessage': '广播消息',
    'MiracleNavigation': '奇迹导航',
    'PcRoomContractPremium': '网吧契约特权',
    '20thSeriaThanksWeb': '20周年赛丽亚感谢祭',
    'WarmWinter': '暖冬',
    'KeiraInvent': '凯拉研究',
    'CrystalBall': '水晶球',
    'TravelWithHiman': '与希曼同行',
    'CPA': 'CPA活动',
    'Arcana': '秘仪',
    'SpecialPcRoomMiniGame': '网吧特别小游戏',
    'DropsLuckyBox': '掉落幸运盒',
    'RepairCouponChangeScale': '修理券变更活动',
    'OracleResearchDgn': '神谕研究副本',
    'VideoGuide': '视频引导',
    'OneMoreSupplyEvent': '再来一份补给活动',
    'MouseCursorDeco': '鼠标指针装扮',
    'SuddenItemShop': '突击物品商店',
    'DropOnDayOfTheWeekEvent': '星期掉落活动',
    'RedHorseDefence': '赤马防守',
    'RelayAttendanceCheckWithDanjin': '丹津接力签到',
    'AradResidentCenter': '阿拉德居民中心',
    'Poppingquiz': '弹跳问答',
    'DunningCrew': '催收小队',
    'Runrunrun': '跑跑跑',
    'puzzle': '拼图',
    'BBQ': 'BBQ烧烤',
    'TrinityMission': '三位一体任务',
    'RememberSkectchBook': '记忆速写本',
    'OracleResearch': '神谕研究',
    'HideAndSeek': '捉迷藏',
    'TropicalVacance': '热带假期',
    'GoldGameSystem': '金游戏系统',
    'AradFishingKing': '阿拉德钓鱼王',
    'OceanExplorer': '海洋探险家',
    'chn_DailyAttendanceAnytimeEvent': '国服每日随时签到活动',
    'PCroom': '网吧活动',
    'BookOfGenesis': '创世之书',
    'SuitDay': '时装日',
    'EpicRoad': '史诗之路',
    'package': '礼包',
    'BookOfNightmareCloister': '噩梦回廊之书',
    'PurifyMaleficEnergyEvent': '净化凶煞能量活动',
    'BuliangrenMinigame': '不良人小游戏',
    'ChangeDisguise': '更换装扮',
    'ArtificialGodPromotionalEvent': '人造神宣传事件',
    'Drop_Copy': '掉落复制',
    'RandomTownNpcShopEvent': '随机城镇NPC商店活动',
    'SAOdungeon': 'SAO副本',
    'NewbieParty': '新手派对',
    'DragonRoad': '龙之路',
    'NewBuffEvent': '新BUFF活动',
    'Secret_Shop': '秘密商店',
    'MoonLight': '月光',
    'OnDay': '在线日',
    'PassEventSystem': '通行活动系统',
    'SeasonLevelSystemExpBuff': '赛季等级系统经验加成',
    'SurpriseReward': '惊喜奖励',
    'WanderingBandPackage': '流浪乐团礼包',
    'CurrencyDungeon': '货币副本',
    'ApocalypseRanking': '启示录排行',
    'PickPoison': '剧毒挑选',
    'Special_Delivery_New': '特别快递',
    'WeeklyHigherClass': '每周更高阶级',
    'DelezieRaidHardBidding': '狄雷吉攻坚困难竞拍',
    'Summer_Restaurant': '夏日餐厅',
  };
  const activityDisplayName = row => row.title || ACTIVITY_CN[row.name] || row.name;
  let view = null, busy = false, drafts = new Map();

  const pad = value => String(value).padStart(2, '0');
  const dateText = seconds => { const d = new Date(seconds * 1000); return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`; };
  const timeText = seconds => { const d = new Date(seconds * 1000); return `${pad(d.getHours())}:${pad(d.getMinutes())}`; };
  const stamp = seconds => seconds ? `${dateText(seconds)} ${timeText(seconds)}` : '—';
  const extension = path => (path.split('.').pop() || '').toUpperCase();
  function element(tag, className, text) { const node = document.createElement(tag); if (className) node.className = className; if (text !== undefined) node.textContent = text; return node; }
  function message(text, tone = '') { const line = $('.am-message'); line.textContent = text; line.dataset.tone = tone; }

  async function request(body) {
    const response = await fetch('/api/activities', body ? { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-GM-Request': '1' },
      body: JSON.stringify(body) } : {});
    let data = null; try { data = await response.json(); } catch { /* handled below */ }
    if (!response.ok || !data) { const error = Error(data?.error || '服务端未完成操作，请重新读取后核对。'); error.status = response.status; throw error; }
    return data;
  }
  async function run(action, success) {
    if (busy) return; busy = true; panel.setAttribute('aria-busy', 'true'); controls();
    try { await action(); if (success) message(success, 'ok'); }
    catch (error) {
      message(error.message, 'error');
      // Another GM change or a schedule edge won the revision; reread so the next click uses fresh revisions.
      if (error.status === 409) { try { view = await request(); render(); } catch { /* keep the error visible */ } }
    }
    finally { busy = false; panel.removeAttribute('aria-busy'); controls(); }
  }
  const reload = () => run(async () => { view = await request(); render(); });
  async function apply(changes, success) {
    const reason = $('.am-reason input').value.trim();
    await run(async () => { view = await request({ changes, reason }); for (const change of changes) drafts.delete(change.id); render(); }, success);
  }

  function status(row) {
    const now = view.serverTime;
    if (row.active && row.detailed) return [row.calendar ? '当前已开启（日历显示）' : '当前已开启（不进日历）', 'on'];
    if (row.active) return ['当前已开启（服务端默认，未进日历）', 'on'];
    if (row.mode === 'scheduled') return row.startsAt > now ? ['定时等待开始', 'wait'] : ['定时已结束', 'off'];
    if (row.mode === 'off') return ['已关闭', 'off'];
    return ['未开启', 'off'];
  }
  function matches(row) {
    const query = $('.am-search input').value.trim().toLowerCase(), state = $('.am-status').value;
    if (query && !`${row.id} ${row.name} ${activityDisplayName(row)} ${row.code} ${row.path} ${row.hint} ${row.title ?? ''}`.toLowerCase().includes(query)) return false;
    if ($('.am-region').value && row.region !== $('.am-region').value) return false;
    if ($('.am-category').value && String(row.category) !== $('.am-category').value) return false;
    return !state || {
      active: row.active, calendar: row.active && row.detailed && row.calendar, gm: row.mode === 'on', scheduled: row.mode === 'scheduled',
      default: row.default && row.mode === 'default', off: row.mode === 'off', inactive: !row.active
    }[state];
  }
  function draft(row) {
    if (!drafts.has(row.id)) {
      const hour = Math.ceil(view.serverTime / 3600) * 3600;
      const start = row.mode === 'scheduled' ? row.startsAt : hour, end = row.mode === 'scheduled' ? row.endsAt : hour + 86400;
      drafts.set(row.id, { startDate: dateText(start), startTime: timeText(start), endDate: dateText(end), endTime: timeText(end),
        title: row.title ?? '', calendar: row.calendar });
    }
    return drafts.get(row.id);
  }
  function seconds(date, time) { const value = new Date(`${date}T${time || '00:00'}`).getTime(); return Number.isFinite(value) ? Math.floor(value / 1000) : NaN; }

  function card(row) {
    const node = element('article', 'am-card'); node.dataset.id = row.id;
    const [stateText, tone] = status(row), edit = draft(row);
    const head = element('div', 'am-card-head');
    const title = element('h3', '', activityDisplayName(row));
    if (row.name) title.title = 'PVF 名称：' + row.name + (ACTIVITY_CN[row.name] ? `（${ACTIVITY_CN[row.name]}）` : '');
    const toggle = element('button', row.active ? 'am-toggle on' : 'am-toggle', row.active ? '关闭' : '开启'); toggle.type = 'button';
    toggle.onclick = () => apply([{ id: row.id, action: row.active ? 'off' : 'on', expectedRevision: row.revision }],
      `${row.name}（${row.id}）已${row.active ? '关闭' : '开启'}，在线角色处理下一帧后刷新。`);
    head.append(title, toggle);
    const chips = element('div', 'am-chips');
    chips.append(element('span', 'am-chip', `活动 ID ${row.id} · ${row.region} · ${categories[row.category] ?? '分类 ' + row.category}`),
      element('span', 'am-badge', extension(row.path)), element('span', 'am-state ' + tone, stateText));
    const path = element('p', 'am-path', row.path.toLowerCase());
    path.append(element('span', '', row.id === 4171
      ? ' • 命运抉择Ⅱ：开启后可进入副本，按实际完成的阶段结算。'
      : ' • 活动开关与日历不代表对应玩法和奖励已开启。'));
    const checks = element('p', 'am-checks');
    for (const [label, ok, detail] of [
      ['脚本', row.form === 'ok', { ok: '', unsupported: '加密', absent: '缺失' }[row.form]],
      ['名称', row.nameSource !== '代号', '代号'], ['日历窗口', !!row.window, '无'], ['PVF时段', row.periodStartsAt != null, '未声明'], ['实时刷新', true, '']])
      checks.append(element('span', ok ? 'ok' : 'no', `${label} ${ok ? '✓' : detail}`));
    checks.title = [`名称来源：${row.nameSource}`, row.hint && `参考文本：${row.hint}`, `日历窗口：${row.window || '无'}（${row.windowSource || '未找到'}）`]
      .filter(Boolean).join('\n');
    const period = element('p', 'am-period', row.periodStartsAt != null
      ? `活动时段：PVF ${stamp(row.periodStartsAt)} — ${stamp(row.periodEndsAt)}` : '活动时段：PVF 未声明');
    const plan = element('p', 'am-plan', row.mode === 'scheduled' ? `定时计划：${stamp(row.startsAt)} — ${stamp(row.endsAt)}`
      : row.mode === 'on' ? `定时计划：未设置（立即模式，${stamp(row.startsAt)} 起开启）`
      : '定时计划：未设置（立即模式）');
    const schedule = element('div', 'am-schedule');
    for (const [label, dateKey, timeKey] of [['开始', 'startDate', 'startTime'], ['结束', 'endDate', 'endTime']]) {
      const line = element('label', '', label);
      const date = element('input'); date.type = 'date'; date.value = edit[dateKey]; date.oninput = () => edit[dateKey] = date.value;
      const time = element('input'); time.type = 'time'; time.step = 60; time.value = edit[timeKey]; time.oninput = () => edit[timeKey] = time.value;
      line.append(date, time); schedule.append(line);
    }
    const save = element('button', 'am-save', '保存定时'); save.type = 'button';
    save.onclick = () => {
      const startsAt = seconds(edit.startDate, edit.startTime), endsAt = seconds(edit.endDate, edit.endTime);
      if (!(startsAt < endsAt)) { message('请填写有效的开始和结束时间，结束需晚于开始。', 'error'); return; }
      apply([{ id: row.id, action: 'schedule', expectedRevision: row.revision, startsAt, endsAt }],
        `${row.name}（${row.id}）定时已保存，服务端按时自动开关并刷新在线角色。`);
    };
    const display = element('div', 'am-display');
    const name = element('input'); name.maxLength = 32; name.placeholder = row.name; name.value = edit.title; name.oninput = () => edit.title = name.value;
    name.setAttribute('aria-label', '日历显示名称');
    const showLabel = element('label', 'am-check'); const show = element('input'); show.type = 'checkbox'; show.checked = edit.calendar;
    show.onchange = () => edit.calendar = show.checked; showLabel.append(show, document.createTextNode('显示到活动日历'));
    const saveDisplay = element('button', '', '保存显示'); saveDisplay.type = 'button';
    saveDisplay.onclick = () => apply([{ id: row.id, action: 'display', expectedRevision: row.revision, title: edit.title.trim(), calendar: edit.calendar }],
      `${row.name}（${row.id}）的日历显示已保存。`);
    const displayActions = element('div', 'am-display-actions'); displayActions.append(showLabel, saveDisplay);
    display.append(element('span', '', '日历名称'), name, displayActions);
    const foot = element('div', 'am-card-foot');
    foot.append(element('span', '', `服务端修订 ${row.revision} · 最后确认 ${stamp(row.updatedAt)}`));
    if (row.mode !== 'default') {
      const reset = element('button', 'am-reset', '恢复默认'); reset.type = 'button';
      reset.title = row.default ? '恢复为服务端默认开启（不带日历详情）' : '恢复为未开启';
      reset.onclick = () => apply([{ id: row.id, action: 'reset', expectedRevision: row.revision }], `${row.name}（${row.id}）已恢复默认。`);
      foot.append(reset);
    }
    if (row.id === 877) {
      title.textContent = '神驹保卫战 · 已保护';
      toggle.textContent = '禁止开启';
      toggle.dataset.protected = 'true';
      save.dataset.protected = 'true';
      plan.textContent = '此活动会导致商店图标空白，已停止下发。若图标仍为空，请完全退出并重启游戏。';
    }
    foot.append(save);
    node.append(head, chips, path, checks, period, plan, schedule, display, foot,
      element('p', 'am-note', '立即开关会清除定时计划；保存定时后由服务端自动切换并刷新在线角色。'));
    return node;
  }
  function render() {
    if (!view) return;
    const regions = [...new Set(view.activities.map(row => row.region))];
    const select = $('.am-region'), selected = select.value;
    select.replaceChildren(new Option('全部', ''), ...regions.map(region => new Option(region, region)));
    select.value = regions.includes(selected) ? selected : '';
    const rows = view.activities.filter(matches);
    $('.am-grid').replaceChildren(...rows.map(card));
    const active = view.activities.filter(row => row.active), calendar = active.filter(row => row.detailed && row.calendar);
    const scheduled = view.activities.filter(row => row.mode === 'scheduled');
    $('.am-stats').textContent = view.catalogReady
      ? `PVF 活动 ${view.activities.length} 个 · 当前生效 ${active.length} · 日历显示 ${calendar.length} · 定时 ${scheduled.length} · 服务端默认 ${view.activities.filter(row => row.default).length}`
      : '当前 PVF 活动目录不可用，只能下发服务端默认活动。';
    $('.am-count').textContent = `显示 ${rows.length} / ${view.activities.length} 个活动`;
    $('.am-foot').textContent = `已列出全部 ${view.activities.length} 个 PVF 活动；当前生效 ${active.length} 个（日历显示 ${calendar.length} 个）。` +
      (view.fixedDefaults.length ? `后台开关 ${view.fixedDefaults.join('、')} 不在 PVF 活动表，保持服务端默认开启。` : '') +
      ` 服务端时间 ${stamp(view.serverTime)}。`;
    controls();
  }
  function controls() {
    panel.querySelectorAll('button,select,input').forEach(control => {
      if (control.closest('.am-search') || control.closest('.am-reason') || control.closest('.am-toolbar label')) return;
      control.disabled = control.dataset.protected === 'true' || busy || (!view && !control.classList.contains('am-reload'));
    });
  }
  function bulk(on) {
    const selected = view?.activities.filter(matches) ?? [];
    const skip = on && selected.some(row => row.id === 877) ? '已跳过活动 877，避免商店图标空白。' : '';
    const rows = selected.filter(row => on ? row.id !== 877 && (!row.active || !row.detailed) : row.active);
    if (!rows.length) { message(on ? skip || '筛选结果都已开启。' : '筛选结果都未开启。'); return; }
    if (!confirm(`${on ? '开启' : '关闭'}当前筛选的 ${rows.length} 个活动？${skip}在线角色会立即收到新的活动表。`)) return;
    apply(rows.slice(0, 300).map(row => ({ id: row.id, action: on ? 'on' : 'off', expectedRevision: row.revision })),
      `已${on ? '开启' : '关闭'} ${Math.min(rows.length, 300)} 个活动。`);
  }

  $('.am-reload').onclick = reload;
  $('.am-bulk-on').onclick = () => bulk(true);
  $('.am-bulk-off').onclick = () => bulk(false);
  for (const control of ['.am-search input', '.am-status', '.am-region', '.am-category'])
    $(control).addEventListener(control.endsWith('input') ? 'input' : 'change', render);
  tab.onclick = () => {
    document.querySelectorAll('[data-panel]').forEach(p => p.hidden = p !== panel);
    document.querySelectorAll('[data-tab]').forEach(button => { button.classList.toggle('active', button === tab); button.removeAttribute('aria-current'); });
    tab.setAttribute('aria-current', 'page'); document.getElementById('tool-page').value = 'activities';
    document.body.classList.remove('studio-mode'); history.replaceState(null, '', '#activities');
    if (!view && !busy) reload();
  };
  if (location.hash === '#activities') tab.click();
})();
