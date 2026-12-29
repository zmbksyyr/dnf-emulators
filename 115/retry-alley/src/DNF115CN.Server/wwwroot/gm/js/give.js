// 发放对话框：物品发放页每行点「发放」弹出它，填数量 / 强化 / 增幅后确认即发。
// 发放是本控制台唯一的写入口，走服务端既有的邮件事务（附件进角色邮箱，领取时才走背包事务）。
'use strict';

// 网络重试必须复用同一个请求 ID，否则会重复发货；发放内容变了才换新 ID。
const requestIds = new Map();
let dialogItem = null;
let dialogBusy = false;
let dialogEpoch = 0;
let customOptionSlots = [];
let customOptionsReady = true;

function selectedCustomOptions() {
  return customOptionSlots.map(slot => Number(slot.select.value));
}

function updateGiveReady() {
  const ids = selectedCustomOptions();
  const valid = !ids.length || ids.length === 4 && ids.every(Boolean) && new Set(ids).size === 4;
  $('#give-send').disabled = dialogBusy || !dialogItem || !!dialogItem.reject || !customOptionsReady || !valid;
}

async function loadCustomOptions(item, epoch) {
  try {
    const result = await api(`/items/${item.id}/custom-options`);
    if (epoch !== dialogEpoch || dialogItem !== item) return;
    if (result.required) {
      if (!Array.isArray(result.slots) || result.slots.length !== 4) throw new Error('自定义词条目录不完整');
      const host = $('#give-custom-slots');
      result.slots.forEach((choices, index) => {
        const row = document.createElement('label'); row.className = 'dialog-field';
        const title = document.createElement('span'); title.textContent = `属性 ${index + 1}`;
        const search = document.createElement('input'); search.type = 'search'; search.placeholder = '按说明或词条 ID 搜索';
        const select = document.createElement('select');
        const detail = document.createElement('small'); detail.style.whiteSpace = 'pre-wrap';
        customOptionSlots.push({ select, choices });
        function render() {
          const current = select.value; const query = search.value.trim().toLocaleLowerCase();
          select.replaceChildren();
          const blank = document.createElement('option'); blank.value = ''; blank.textContent = '请选择词条'; select.append(blank);
          choices.filter(choice => String(choice.id) === current || `${choice.id} ${choice.label}`.toLocaleLowerCase().includes(query))
            .forEach(choice => { const option = document.createElement('option'); option.value = choice.id;
              option.textContent = `${choice.id} · ${choice.label}`; option.title = choice.label; select.append(option); });
          select.value = current;
        }
        search.addEventListener('input', render);
        select.addEventListener('change', () => {
          detail.textContent = choices.find(choice => String(choice.id) === select.value)?.label || '';
          updateGiveReady();
        });
        render(); row.append(title, search, select, detail); host.append(row);
      });
      $('#give-custom-options').hidden = false;
    }
    customOptionsReady = true;
    setGiveState(item.reject || '', !!item.reject);
  } catch (error) {
    if (epoch !== dialogEpoch || dialogItem !== item) return;
    customOptionsReady = false;
    setGiveState(`读取词条失败：${error.message}。请关闭后重新打开发放窗口。`, true);
  }
  updateGiveReady();
}

/**
 * 增幅属性。
 * 编号和显示名全部由服务端给出：显示名是客户端串表 <20::amplify_*> 的原文
 * （异次元 力量 / 智力 / 体力 / 精神）。amplifyitem.etc 里的 [physical attack] 之类是内部旧名，
 * 增幅确实加的是那几项，但玩家看到的是力量/智力/体力/精神——**不要在这里按标签字面翻译**。
 */
function amplifyOptions() {
  return (state.runtime && state.runtime.amplificationOptions) || [];
}

/**
 * 这件装备能不能增幅。
 * 只用行里已有的种类/品质/等级先行判断，**判不了的一律放行**交服务端定夺：
 * 规则的唯一出处是 amplifyitem.etc，前端不复制一份。
 */
function amplifyReject(item) {
  if (!state.runtime || !state.runtime.amplification) return '服务端未加载增幅目录';
  if (item.kind !== 'equipment') return '不是装备';
  if (item.rarity != null && item.rarity < 2) return '品质低于稀有，游戏内也不能增幅';
  const minimum = (state.runtime && state.runtime.amplificationMinimumLevel) || 0;
  if (item.level != null && minimum && item.level < minimum) return `装备等级低于 ${minimum}`;
  return null;
}

function isAvatar(item) {
  return typeof item.type === 'string' && item.type.endsWith(' avatar]');
}

/** 打开发放对话框。`item` 是浏览行，字段不全时对应控件就交给服务端判。 */
function openGive(item) {
  const character = requireCharacter();
  dialogItem = item;
  const epoch = ++dialogEpoch;
  customOptionSlots = [];
  customOptionsReady = item.kind !== 'equipment';
  $('#give-custom-slots').replaceChildren();
  $('#give-custom-options').hidden = true;
  $('#give-name').textContent = item.name;
  $('#give-meta').textContent = [
    '#' + item.id,
    typeLabel(item.type),
    item.rarity == null ? null : item.rarityName,
    item.level ? 'Lv.' + item.level : null,
  ].filter(Boolean).join(' · ');
  $('#give-character').textContent = `${character.name}（#${character.characterId}）`;

  const icon = $('#give-icon');
  icon.hidden = !(state.runtime && state.runtime.icons);
  if (!icon.hidden) {
    icon.onerror = () => { icon.hidden = true; };
    icon.src = `/gm/items/${item.id}/icon`;
  }

  $('#give-count').value = 1;
  $('#give-reinforce').value = 0;
  const forging = $('#give-forging');
  const forgingMaximum = state.runtime?.forgingMaximum || 0;
  forging.value = 0;
  forging.max = forgingMaximum;
  forging.disabled = !state.runtime?.forging || item.kind !== 'equipment' || item.type !== '[weapon]';
  $('#give-forging-note').textContent = !state.runtime?.forging ? '服务端未加载锻造目录'
    : item.type !== '[weapon]' ? '锻造仅适用于武器'
    : `0-${forgingMaximum}，上限与武器资格按当前 PVF 校验；名望与强化/增幅取较大值。`;
  $('#give-avatar').value = '';
  $('#give-avatar').placeholder = '自动选择合法属性';
  $('#give-avatar-field').hidden = !isAvatar(item);

  const equipment = item.kind === 'equipment';
  $('#give-equipment').hidden = !equipment;
  const reject = amplifyReject(item);
  const amplify = $('#give-amplify');
  amplify.replaceChildren();
  const none = document.createElement('option');
  none.value = '0';
  none.textContent = '无（纯强化）';
  amplify.append(none);
  for (const choice of amplifyOptions()) {
    const option = document.createElement('option');
    option.value = choice.option;
    option.textContent = choice.label || choice.name;
    option.title = choice.name;
    amplify.append(option);
  }
  amplify.value = '0';
  amplify.disabled = !!reject;
  $('#give-amplify-note').textContent = reject
    || '属性与增幅数值都取自 amplifyitem.etc，与游戏内增幅同一份规则。';

  setGiveState(item.reject || '', !!item.reject);
  $('#give-send').disabled = !!item.reject;
  $('#give-overlay').classList.remove('hidden');
  $('#give-count').focus();
  updateGiveReady();
  if (!customOptionsReady) {
    setGiveState('正在读取装备词条目录…', false);
    void loadCustomOptions(item, epoch);
  }
}

function setGiveState(text, isError) {
  const line = $('#give-state');
  line.textContent = text;
  line.className = 'message' + (text && !isError ? ' ok' : '');
}

function closeGive(force) {
  if (dialogBusy && force !== true) return;
  $('#give-overlay').classList.add('hidden');
  dialogItem = null;
  ++dialogEpoch;
}

/** 对话框里的取值都在这里夹一次，越界不靠浏览器的 min/max 拦。 */
function clamp(selector, low, high) {
  const input = $(selector);
  const parsed = Math.floor(Number(input.value));
  const value = Number.isFinite(parsed) ? Math.min(high, Math.max(low, parsed)) : low;
  input.value = value;
  return value;
}

async function submitGive() {
  if (dialogBusy || !dialogItem) return;
  updateGiveReady();
  if ($('#give-send').disabled) return;
  const character = requireCharacter();
  const item = dialogItem;
  const payload = {
    accountId: character.accountId,
    characterId: character.characterId,
    items: [{
      item: item.id,
      count: clamp('#give-count', 1, 1000000),
      avatarOption: isAvatar(item) && $('#give-avatar').value.trim() !== '' ? clamp('#give-avatar', 0, 255) : null,
      reinforce: item.kind === 'equipment' ? clamp('#give-reinforce', 0, 31) : 0,
      amplifyType: $('#give-amplify').disabled ? 0 : Number($('#give-amplify').value) || 0,
      forging: $('#give-forging').disabled ? 0 : clamp('#give-forging', 0, state.runtime.forgingMaximum),
      customOptionIds: customOptionSlots.length ? selectedCustomOptions() : null,
    }],
  };
  await send(payload, `${item.name} ×${payload.items[0].count}`);
  closeGive(true);
}

/**
 * 一次发放。
 * 同样内容重试复用同一个 requestId，服务端按它防重，所以失败后再点不会变成两封。
 */
async function send(payload, label) {
  const signature = JSON.stringify(payload);
  if (!requestIds.has(signature)) requestIds.set(signature, crypto.randomUUID());
  dialogBusy = true;
  $('#give-send').disabled = true;
  try {
    await post('/mail', { ...payload, requestId: requestIds.get(signature) });
    requestIds.delete(signature);
    toast(`已发放：${label}，去游戏邮箱领取`);
    await Promise.all([loadMailbox(state.epoch), reloadSelectedCharacter()]);
  } catch (error) {
    // 失败时保留 requestId：重试不会变成第二封邮件。
    setGiveState(error.message, true);
    throw error;
  } finally {
    dialogBusy = false;
    updateGiveReady();
  }
}

/** 礼包「整套发放」：该组可发放的成员一次进同一封邮件。 */
async function sendPackageGroup(members) {
  const character = requireCharacter();
  const usable = members.filter((member) => !member.reject);
  if (!usable.length) throw new Error('这一组没有可发放的成员');
  await send({
    accountId: character.accountId,
    characterId: character.characterId,
    items: usable.map((member) => ({
      item: member.item, count: member.count, avatarOption: null, reinforce: 0, amplifyType: 0,
    })),
  }, `${usable.length} 件`);
}

/** 发放后待领取数会变，重新拉一次角色行。 */
async function reloadSelectedCharacter() {
  if (!state.character) return;
  await loadCharacters();
  const current = state.characters.find((item) => item.characterId === state.character.characterId);
  if (current) {
    state.character = current;
    renderCharacterHeader();
  }
}
