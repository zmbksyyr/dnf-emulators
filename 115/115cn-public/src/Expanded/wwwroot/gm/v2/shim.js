// 1.0.6 GM 前端接到重建服务端：把它的 /api/... 改写到本服务端的 /gm/...，并按玩家登录锁定账号。
'use strict';
(() => {
  const accountId = Number(sessionStorage.getItem('gmPlayerAccountId'));
  if (!accountId) { location.replace('/gm/ui/login.html'); return; }
  if (window.crypto && !crypto.randomUUID) {
    crypto.randomUUID = () => '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, c =>
      (c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> c / 4).toString(16));
  }
  document.addEventListener('DOMContentLoaded', () => {
    const out = document.createElement('button');
    out.type = 'button'; out.className = 'player-logout'; out.textContent = '退出登录';
    out.onclick = () => { sessionStorage.removeItem('gmPlayerAccountId'); location.replace('/gm/ui/login.html'); };
    document.body.append(out);
  });
  const json = (data, status = 200) => new Response(JSON.stringify(data), { status, headers: { 'Content-Type': 'application/json' } });
  const map = (path) => {
    if (path.startsWith('dungeon-rules/drop-')) return '/gm/' + path.slice('dungeon-rules/'.length);
    if (path === 'dungeon-rules/names' || path.startsWith('dungeon-rules/names?')) return null;
    if (path.startsWith('dungeon-rules')) return '/gm/dungeon-difficulty/rules' + path.slice('dungeon-rules'.length);
    if (path.startsWith('activities')) return '/gm/' + path;
    if (path === 'status') return '/gm/tool/health';
    return '/gm/tool/' + path;
  };
  // 图标走 <img src>，不经过 fetch：改写 src 赋值。
  const iconPath = (url) => String(url).replace(/^\/api\/(?:equipment|items|stackables)\/(\d+)\/icon/, '/gm/items/$1/icon');
  const srcDescriptor = Object.getOwnPropertyDescriptor(HTMLImageElement.prototype, 'src');
  Object.defineProperty(HTMLImageElement.prototype, 'src', {
    configurable: true, enumerable: srcDescriptor.enumerable,
    get() { return srcDescriptor.get.call(this); },
    set(value) { srcDescriptor.set.call(this, iconPath(value)); },
  });
  const realSetAttribute = Element.prototype.setAttribute;
  Element.prototype.setAttribute = function (name, value) {
    return realSetAttribute.call(this, name, this instanceof HTMLImageElement && name === 'src' ? iconPath(value) : value);
  };
  const ALL_JOBS = '18446744073709551615'; // 职业位掩码全开：职业限制交给服务端校验。
  const typeLabel = (t) => String(t || '').replace(/^\[|\]$/g, '');
  const browse = async (kind, params) => {
    const q = new URLSearchParams({ kind, q: params.get('q') || '', limit: params.get('limit') || '50', offset: params.get('offset') || '0' });
    if (params.get('type')) q.set('type', params.get('type'));
    const rarity = Number(params.get('rarity')); if (params.has('rarity') && rarity >= 0) q.set('rarity', String(rarity));
    if (Number(params.get('minLevel')) > 0) q.set('minLevel', params.get('minLevel'));
    if (Number(params.get('maxLevel')) > 0) q.set('maxLevel', params.get('maxLevel'));
    const r = await realFetch('/gm/items/browse?' + q, { cache: 'no-store' });
    const data = await r.json();
    if (!r.ok) return json({ error: data.detail || data.error || '物品查询失败' }, r.status);
    const items = data.rows.map(x => ({ id: x.id, name: x.name, level: x.level, rarity: x.rarity, type: x.type, jobs: ALL_JOBS, description: '' }));
    return json({ total: data.total, offset: data.offset, items });
  };
  const items = async (path) => {
    const [route, query = ''] = path.split('?');
    const params = new URLSearchParams(query);
    if (route === 'equipment') return browse('equipment', params);
    if (route === 'stackables') return browse('stackable', params);
    if (route === 'stackable-types') {
      const r = await realFetch('/gm/items/categories', { cache: 'no-store' });
      const data = await r.json();
      return json(data.categories.filter(c => c.kind === 'stackable').map(c => ({ type: c.type, label: typeLabel(c.type), count: c.count })));
    }
    let m = route.match(/^stackables\/(\d+)\/upgrade-levels$/);
    if (m) return json([]);
    m = route.match(/^(?:resources|items)\/(\d+)(?:\/detail)?$/);
    if (m) {
      const r = await realFetch('/gm/items/' + m[1] + '/preview', { cache: 'no-store' });
      if (!r.ok) return json({ kind: 'unknown', detail: null });
      const p = await r.json();
      const item = { id: p.item, name: p.name, rarity: p.rarity, level: p.level, type: typeLabel(p.type), description: (p.texts || []).join('\n') };
      return json({ kind: p.kind === 'equipment' ? 'equipment' : 'stackables', detail: { item, fields: [] } });
    }
    return undefined;
  };
  const realFetch = window.fetch.bind(window);
  window.fetch = async (input, init) => {
    const url = typeof input === 'string' ? input : input.url;
    if (!url.startsWith('/api/')) return realFetch(input, init);
    const path = url.slice(5);
    if (path === 'setup') return json({ configured: true, launcherManaged: true, clientDirectory: '', serverAddress: location.host });
    if (path === 'status') {
      const r = await realFetch('/gm/tool/health', { cache: 'no-store' });
      const h = r.ok ? await r.json().catch(() => ({})) : {};
      return json({ configured: true, serverRunning: r.ok, databaseAvailable: r.ok, onlineMailReady: h.onlineMail === true, onlineAdminReady: h.adminManagement === true });
    }
    if (path.startsWith('resource-progress')) return json({ ready: true, done: true, percent: 100 });
    const itemReply = await items(path);
    if (itemReply) return itemReply;
    let target = map(path);
    if (target === null) return json({});
    // 按角色的请求：服务端要 accountId（原 1.0.6 后端会补），这里补成登录的账号。
    const perCharacter = path.match(/^characters\/(\d+)\/([a-z-]+)/);
    if (perCharacter) {
      const characterId = Number(perCharacter[1]), action = perCharacter[2];
      const method = (init && init.method || 'GET').toUpperCase();
      if (method === 'GET') {
        target += (target.includes('?') ? '&' : '?') + 'accountId=' + accountId;
      } else if (init && typeof init.body === 'string') {
        const body = JSON.parse(init.body);
        let send = { ...body, accountId };
        if (action === 'equipment-mail') {
          target = '/gm/tool/mail';
          send = { accountId, characterId, requestId: body.requestId, itemIds: Array(Math.max(1, Number(body.count) || 1)).fill(body.itemId), equipment: body.equipment };
        } else if (action === 'stackable-mail') {
          target = '/gm/tool/stackable-mail';
          send = { accountId, characterId, requestId: body.requestId, itemId: body.itemId, count: body.count };
        } else if (action === 'weiyang-mail') {
          target = '/gm/tool/weiyang-mail';
          send = { accountId, characterId, requestId: body.requestId, item: body.item };
        }
        init = { ...init, body: JSON.stringify(send) };
      }
    }
    // 账号锁：角色列表只留自己的（只是前端锁）。
    const response = await realFetch(target, init);
    if (perCharacter && perCharacter[2] === 'mail' && response.ok && !(init && init.method && init.method !== 'GET')) {
      const rows = await response.clone().json().catch(() => null);
      if (Array.isArray(rows)) return json(rows.map(m => ({ ...m, id: m.mailId ?? m.id, itemId: m.attachment?.itemId ?? m.itemId, listType: m.attachment?.listType ?? m.listType, count: m.attachment?.count ?? m.count })));
    }
    if (path === 'characters' || path.startsWith('characters?')) {
      const data = await response.clone().json().catch(() => null);
      const pick = (rows) => rows.filter(r => Number(r.accountId) === accountId);
      if (Array.isArray(data)) return json(pick(data), response.status);
      if (data && Array.isArray(data.characters)) return json({ ...data, characters: pick(data.characters) }, response.status);
    }
    return response;
  };
})();
