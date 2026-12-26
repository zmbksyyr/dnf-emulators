// 能力清单：菜单对齐参考工具的全量功能，未实现项由服务端返回 501 并附原因。
'use strict';

function capability(key) {
  return state.capabilities.find((item) => item.key === key) || null;
}

/** 未实现的功能照样发请求：拒绝理由必须来自服务端，不在前端硬编码。 */
function callCapability(key) {
  const entry = capability(key);
  if (!entry) {
    toast('未知功能：' + key, true);
    return;
  }
  const route = entry.route
    .replace('{id}', state.character ? state.character.characterId : 0)
    .replace('{quest}', 0);
  run(async () => {
    const result = entry.method === 'GET'
      ? await api(route)
      : await post(route, { accountId: state.account && state.account.accountId });
    toast(entry.label + '：已完成');
    return result;
  });
}

async function loadCapabilities() {
  const data = await api('/capabilities');
  state.capabilities = data.items || [];
  state.runtime = data;

  const status = $('#runtime-status');
  const parts = [
    '存档 ' + data.database + ' (schema v' + data.schema + ')',
    data.content ? 'PVF 内容库已加载' : 'PVF 内容库未启用',
    data.strings ? 'PVF串表按需缓存' : '串表缺失，显示脚本引用',
    data.pvf ? 'PVF ' + data.pvf.substring(0, 12) : '审计数据',
    data.mail ? '邮件发放可用' : '邮件发放未启用',
  ];
  status.textContent = parts.join(' · ');
  status.className = 'status' + (data.content && data.mail ? '' : ' bad');

  renderCapabilityTable();
  renderCapabilityButtons();
}

function renderCapabilityTable() {
  const done = state.capabilities.filter((item) => item.implemented).length;
  $('#capability-summary').textContent = `已实现 ${done} / ${state.capabilities.length}`;
  fillTable('#capability-table', state.capabilities.map((item) => {
    const pill = document.createElement('td');
    const badge = document.createElement('span');
    badge.className = 'pill ' + (item.implemented ? 'ok' : 'no');
    badge.textContent = item.implemented ? '已实现' : '未实现';
    pill.append(badge);
    return row([item.group, item.label, item.method + ' /gm' + item.route, pill, cell(item.note, 'wrap')]);
  }), '没有能力记录');
}

/** 概览页把未实现的写入口都列出来，点了显示服务端的拒绝原因。 */
function renderCapabilityButtons() {
  const host = $('#overview-actions');
  host.replaceChildren();
  for (const item of state.capabilities) {
    if (item.implemented || item.method === 'GET') continue;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'mini blocked';
    button.dataset.capability = item.key;
    button.textContent = item.label;
    button.title = item.note;
    host.append(button);
  }
  if (!host.children.length) host.innerHTML = '<span class="hint">没有待接通的写入口。</span>';
}
