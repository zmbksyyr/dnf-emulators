// 共享状态与 HTTP 封装。所有事件绑定集中在 bindings.js，这里只提供函数。
'use strict';

const state = {
  accounts: [],
  characters: [],
  account: null,
  character: null,
  capabilities: [],
  runtime: null,
  // 切角色代次：慢返回的旧请求不能覆盖新角色的视图。
  epoch: 0,
};

const $ = (selector) => document.querySelector(selector);
const $$ = (selector) => Array.from(document.querySelectorAll(selector));

function escapeHtml(value) {
  return String(value ?? '').replace(/[&<>"']/g, (ch) => ({
    '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
  }[ch]));
}

function toast(message, isError) {
  const el = $('#toast');
  el.textContent = message;
  el.className = 'toast' + (isError ? ' err' : '');
  clearTimeout(el._timer);
  el._timer = setTimeout(() => el.classList.add('hidden'), 6000);
}

async function api(path, options) {
  const response = await fetch('/gm' + path, { cache: 'no-store', ...options });
  const text = await response.text();
  let data = null;
  if (text) {
    try {
      data = JSON.parse(text);
    } catch {
      throw new Error(response.ok ? '服务端返回了无法解析的响应' : '请求失败 (' + response.status + ')');
    }
  }
  if (!response.ok) {
    // 501 带着服务端给出的未实现原因，原样显示，不改写成“成功”。
    const detail = data && (data.error || data.detail || data.title);
    const error = new Error(detail || '请求失败 (' + response.status + ')');
    error.status = response.status;
    error.note = data && data.note;
    throw error;
  }
  return data;
}

function post(path, body) {
  return api(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body || {}),
  });
}

async function run(action) {
  try {
    await action();
  } catch (error) {
    toast(error.note ? error.message + '（' + error.note + '）' : error.message, true);
  }
}

function formatTime(seconds) {
  const value = Number(seconds);
  if (!Number.isFinite(value) || value <= 0) return '—';
  const date = new Date(value * 1000);
  if (Number.isNaN(date.getTime())) return '—';
  const parts = new Intl.DateTimeFormat('zh-CN', {
    timeZone: 'Asia/Shanghai', year: 'numeric', month: '2-digit', day: '2-digit',
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
  }).formatToParts(date).reduce((all, part) => {
    if (part.type !== 'literal') all[part.type] = part.value;
    return all;
  }, {});
  return `${parts.year}-${parts.month}-${parts.day} ${parts.hour}:${parts.minute}`;
}

/** 存档里的时间戳是 ISO 文本；解析不了就原样显示，不猜。 */
function formatStamp(text) {
  if (!text) return '—';
  const parsed = Date.parse(text);
  return Number.isNaN(parsed) ? text : formatTime(parsed / 1000);
}

function number(value) {
  return Number(value ?? 0).toLocaleString('zh-CN');
}

function cell(text, className) {
  const td = document.createElement('td');
  td.textContent = text ?? '';
  if (className) td.className = className;
  return td;
}

function row(cells) {
  const tr = document.createElement('tr');
  for (const item of cells) tr.append(item instanceof HTMLElement ? item : cell(item));
  return tr;
}

function fillTable(selector, rows, emptyText) {
  const body = $(selector + ' tbody');
  body.replaceChildren();
  if (rows.length === 0) {
    const columns = $(selector + ' thead tr').children.length;
    const td = cell(emptyText);
    td.colSpan = columns;
    td.className = 'hint';
    body.append(row([td]));
    return;
  }
  for (const item of rows) body.append(item);
}

function keyValues(selector, pairs) {
  const host = $(selector);
  host.replaceChildren();
  for (const [label, value] of pairs) {
    const line = document.createElement('div');
    const left = document.createElement('span');
    left.textContent = label;
    const right = document.createElement('span');
    right.textContent = value;
    line.append(left, right);
    host.append(line);
  }
}
