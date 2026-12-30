// 能力清单：菜单对齐参考工具的全量功能，未实现项由服务端返回 501 并附原因。
'use strict';

function capability(key) {
  return state.capabilities.find((item) => item.key === key) || null;
}

/** Missing operations are informational only. Never synthesize a write from a catalog row. */
function callCapability(key) {
  const entry = capability(key);
  if (!entry) return toast('未找到管理功能：' + key, true);
  toast(entry.implemented ? '请从对应业务页面选择操作对象。' : entry.label + '：' + entry.note, true);
}

async function loadCapabilities() {
  const data = await api('/capabilities');
  state.capabilities = data.items || [];
  state.runtime = data;

  const status = $('#runtime-status');
  const parts = [
    '存档结构 v' + data.schema,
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
  $('#capability-summary').textContent = `服务端声明 ${done} / ${state.capabilities.length} 项已接入`;
  fillTable('#capability-table', state.capabilities.map((item) => {
    const pill = document.createElement('td');
    const badge = document.createElement('span');
    badge.className = 'pill ' + (item.implemented ? 'ok' : 'no');
    badge.textContent = item.implemented ? '已接入' : (item.key === 'give.direct' ? '策略限制' : '管理台未接入');
    pill.append(badge);
    return row([item.group, item.label, item.method + ' /gm' + item.route, pill, cell(item.note, 'wrap')]);
  }), '没有能力记录');
}

/** 仅展示服务端声明的限制及原因，不产生操作请求。 */
function renderCapabilityButtons() {
  const host = $('#overview-actions');
  host.replaceChildren();
  for (const item of state.capabilities) {
    if (item.implemented || item.method === 'GET') continue;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'mini blocked';
    button.disabled = true;
    button.textContent = item.label + (item.key === 'give.direct' ? '（只允许邮件）' : '（未接入）');
    button.title = item.note;
    host.append(button);
  }
  if (!host.children.length) host.innerHTML = '<span class="hint">没有待接通的写入口。</span>';
}
