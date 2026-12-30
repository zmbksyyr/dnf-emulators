// @kind library
// @name avatar
// @title 时装：徽章 / 分解 / 打孔 / 合成
// @category 公共库
// @desc 214 USE_AVATAR_EMBLEM、215 DISJOINT_AVATAR、219 ADD_AVATAR_SOCKET、102 COMPOUND_AVATAR（A12 handlers/avatar_compound.cpp 的请求/回包格式）。本服时装按 C# 放在主背包（wearSlot 0..8），插槽存在物品行 extra（每槽 6 字节：u16 类型 + u32 徽章，最多 5 槽，A12 AvatarSockets 30 字节）。规则文件（徽章类型、分解产物、合成表 etc/compoundavatar.etc）只做了简化实现，见 docs/SCRIPTS_ITEMS.md。

'use strict';

const P = require('proto');
const T = () => require('pvftext');

function inv() { return require('inventory'); }

const MAX_SOCKETS = 5;

/**
 * 取要操作的时装行：时装在时装栏（space 4），旧存档里没迁移的在主背包；按物品编号匹配，避免两个空间的同号槽位串位。
 * @returns {ItemRow|null}
 */
function avatarRow(s, slot, key) {
  const I = inv();
  const a = I.liveRow(s, I.SPACE.AVATAR, slot);
  if (a && a.itemId === key) return a;
  const b = I.liveRow(s, I.SPACE.BAG, slot);
  return b && b.itemId === key ? b : null;
}

function isAvatar(itemId) {
  const d = inv().itemDef(itemId);
  return !!(d && d.isEquipment() && d.wearSlot >= 0 && d.wearSlot <= 8);
}

/** 读插槽：[{type, emblem}]。 */
function sockets(row) {
  const out = [];
  const ex = row && row.extra;
  if (!ex) return out;
  const b = Array.from(ex, x => x & 0xFF);
  for (let i = 0; i + 6 <= b.length && out.length < MAX_SOCKETS; i += 6) {
    out.push({ type: b[i] | (b[i + 1] << 8), emblem: (b[i + 2] | (b[i + 3] << 8) | (b[i + 4] << 16) | (b[i + 5] << 24)) >>> 0 });
  }
  return out;
}

function writeSockets(row, list) {
  const b = [];
  for (const sk of list.slice(0, MAX_SOCKETS)) {
    b.push(sk.type & 0xFF, (sk.type >> 8) & 0xFF, sk.emblem & 0xFF, (sk.emblem >>> 8) & 0xFF, (sk.emblem >>> 16) & 0xFF, (sk.emblem >>> 24) & 0xFF);
  }
  row.extra = b.length ? new Uint8Array(b) : null;
}

/**
 * 219 打孔：消耗打孔道具 1 个，给时装加一个通用插槽（类型 0xFFFF；A12 按时装 [avatar type select] 插槽名决定类型，未移植）。
 * @returns {{ok:boolean, error?:number, rows?:Array}}
 */
function addSocket(s, slot, key, toolSlot) {
  const I = inv();
  if (!s.ch || P.inDungeon(s) || slot === toolSlot) return { ok: false, error: 17 };
  const row = avatarRow(s, slot, key);
  const tool = I.liveRow(s, I.SPACE.BAG, toolSlot);
  if (!row || !isAvatar(key) || !tool || I.isEquipment(tool.itemId)) return { ok: false, error: 17 };
  const list = sockets(row);
  if (list.length >= MAX_SOCKETS) return { ok: false, error: 23 };
  list.push({ type: 0xFFFF, emblem: 0 });
  writeSockets(row, list);
  const t = I.takeFrom(s, I.SPACE.BAG, toolSlot, 1);
  return { ok: true, rows: [row, t] };
}

/**
 * 214 镶嵌徽章：请求 u16 时装槽 + u32 时装编号 + u8 ? + N×(u16 徽章槽 + u32 徽章编号 + u8 插槽序号)（body[6] = N）。
 * 徽章为可堆叠物品，各扣 1；插槽必须存在且当前不是同一徽章。
 * @returns {{ok:boolean, error?:number, used?:Array<{slot:number,left:number}>, rows?:Array}}
 */
function useEmblem(s, slot, key, entries) {
  const I = inv();
  if (!s.ch || P.inDungeon(s) || !entries.length) return { ok: false, error: 17 };
  const row = avatarRow(s, slot, key);
  if (!row || !isAvatar(key)) return { ok: false, error: 17 };
  const list = sockets(row);
  const used = [];
  for (const e of entries) {
    const em = I.liveRow(s, I.SPACE.BAG, e.slot);
    if (!em || em.itemId !== e.emblem || I.isEquipment(em.itemId) || e.socket >= list.length || list[e.socket].emblem === e.emblem) return { ok: false, error: 17 };
    if (used.some(u => u.slot === e.slot) || em.count < 1) return { ok: false, error: 17 };
    used.push({ slot: e.slot, left: em.count - 1 });
  }
  const rows = [row];
  entries.forEach(e => { list[e.socket].emblem = e.emblem; rows.push(I.takeFrom(s, I.SPACE.BAG, e.slot, 1)); });
  writeSockets(row, list);
  return { ok: true, used, rows };
}

/**
 * 215 分解时装：删除时装，按 ItemDef.rollDisjoint 给产物（A12 时装分解规则未移植）；徽章退回背包。
 * @returns {{ok:boolean, error?:number, yields?:Array}}
 */
function disjointAvatar(s, slot, key) {
  const I = inv();
  if (!s.ch || P.inDungeon(s)) return { ok: false, error: 17 };
  const row = avatarRow(s, slot, key);
  if (!row || !isAvatar(key) || I.isLocked(row)) return { ok: false, error: 17 };
  const def = I.itemDef(key);
  if (!def.canDisjoint()) return { ok: false, error: 23 };
  const items = Array.from(def.rollDisjoint(false)).map(x => ({ itemId: x.itemId, count: x.count })).filter(x => x.count > 0);
  for (const sk of sockets(row)) if (sk.emblem) items.push({ itemId: sk.emblem, count: 1 });
  if (!items.length) return { ok: false, error: 23 };
  const snap = I.snapshot(s);
  const space = row.space;
  s.ch.items.remove(space, row.slot);
  const got = I.storeTracked(s, items);
  if (!got) { snap.restore(); return { ok: false, error: 4 }; }
  return { ok: true, yields: got, space };
}

// ---------------------------------------------------------------------------
// 102 COMPOUND_AVATAR（A12 handlers/avatar_compound.cpp + avatar_compound.h）
// ---------------------------------------------------------------------------

const COMPOUND_PARTS = ['hat', 'hair', 'face', 'coat', 'pants', 'shoes', 'neck', 'belt'];
let _compoundCache = null;
let _upperBonusCache = null;

function upperBindCubeBonus() {
  if (_upperBonusCache !== null) return _upperBonusCache;
  const t = T();
  const toks = t.tokens('etc/serverparameter.etc') || [];
  let val = 0;
  for (let i = 0; i + 1 < toks.length; i++) {
    if (toks[i] === '[upper bind cube rate bonus]') {
      const n = t.num(toks[i + 1]);
      val = (n != null && n >= 0 && n <= 10000) ? n : 0;
      break;
    }
  }
  _upperBonusCache = val;
  return val;
}

function compoundTableIndex() {
  if (_compoundCache) return _compoundCache;
  const t = T();
  const map = {};
  const toks = t.tokenize(pvf.text('etc/compoundavatar.etc') || '');
  for (let i = 0; i + 1 < toks.length; i += 2) {
    const id = t.num(toks[i]);
    const file = t.unquote(toks[i + 1]);
    if (id > 0 && file) map[id] = file;
  }
  _compoundCache = { index: map, rules: {} };
  return _compoundCache;
}

function parseCompoundRule(text) {
  const t = T();
  const toks = t.tokenize(text || '');
  const rule = {
    valid: false,
    grade: 0,
    upperGrade: 0,
    parts: COMPOUND_PARTS.map(() => ({ rate: 0, upperRate: 0, rare: [], normal: [] })),
    materials: [],
    upperMaterials: [],
  };
  for (let i = 0; i < toks.length; i++) {
    const tag = toks[i];
    if (tag === '[grade]' || tag === '[upper grade]') {
      const n = t.num(toks[++i]);
      if (n == null || n < 0) return rule;
      if (tag === '[grade]') rule.grade = n; else rule.upperGrade = n;
    } else if (tag === '[rare rate]' || tag === '[upper rare rate]') {
      const upper = tag === '[upper rare rate]';
      const end = upper ? '[/upper rare rate]' : '[/rare rate]';
      for (++i; i < toks.length && toks[i] !== end; i += 2) {
        const pName = t.unquote(toks[i]);
        const pIdx = COMPOUND_PARTS.indexOf(pName);
        const rate = t.num(toks[i + 1]);
        if (pIdx < 0 || rate == null || rate < 0 || rate > 10000) return rule;
        if (upper) rule.parts[pIdx].upperRate = rate; else rule.parts[pIdx].rate = rate;
      }
      if (i >= toks.length) return rule;
    } else {
      const isMat = tag === '[material]';
      const isUpperMat = tag === '[material_upper]';
      let pIdx = -1;
      if (!isMat && !isUpperMat) {
        pIdx = COMPOUND_PARTS.findIndex(n => tag === '[' + n + ' avatar]');
        if (pIdx < 0) continue;
      }
      const count = t.num(toks[++i]);
      if (count == null || count < 0 || count > 10000) return rule;
      const end = '[/' + tag.substring(1);
      let rows = 0;
      for (++i; i < toks.length && toks[i] !== end; i += 2, rows++) {
        const item = t.num(toks[i]);
        const weight = t.num(toks[i + 1]);
        if (!item || !weight || weight <= 0) return rule;
        if (isMat) rule.materials.push({ itemId: item, count: weight });
        else if (isUpperMat) rule.upperMaterials.push({ itemId: item, count: weight });
        else if (rows < count) rule.parts[pIdx].rare.push({ itemId: item, weight });
        else rule.parts[pIdx].normal.push({ itemId: item, weight });
      }
      if (i >= toks.length || rows < count || ((isMat || isUpperMat) && rows !== count)) return rule;
    }
  }
  rule.valid = rule.grade > 0 && rule.upperGrade > 0 && rule.materials.length > 0;
  return rule;
}

function compoundRuleForJob(job) {
  const c = compoundTableIndex();
  const key = Number(job) + 1;
  if (Object.prototype.hasOwnProperty.call(c.rules, key)) return c.rules[key];
  const file = c.index[key];
  if (!file) { c.rules[key] = null; return null; }
  const text = pvf.text('etc/' + file) || pvf.text('etc/' + file.toLowerCase()) || '';
  const r = parseCompoundRule(text);
  c.rules[key] = r.valid ? r : null;
  return c.rules[key];
}

function readAvatarAbilityCount(itemId) {
  const t = T();
  const toks = t.itemTokens(itemId) || [];
  let count = 0;
  for (let i = 0; i < toks.length; i++) {
    if (toks[i] !== '[avatar select ability]') continue;
    for (++i; i < toks.length && toks[i] !== '[/avatar select ability]';) {
      const width = toks[i] === '`[SKILL_LEVEL]`' ? 4 : 3;
      if (toks.length - i < width) return -1;
      count++;
      i += width;
    }
    if (i >= toks.length) return -1;
  }
  return count;
}

function pickWeighted(pool) {
  let total = 0;
  for (const r of pool) total += r.weight;
  if (total <= 0) return 0;
  let roll = util.random(0, total - 1);
  for (const r of pool) {
    if (roll < r.weight) return r.itemId;
    roll -= r.weight;
  }
  return 0;
}

/**
 * 102 时装合成（A12 Handle_COMPOUND_AVATAR）。
 * @param {Session} s
 * @param {{toolSlot:number, firstSlot:number, firstItem:number, secondSlot:number, secondItem:number, requestedItem:number, option:number, random:number, mode:number}} req
 * @returns {{ok:boolean, error?:number, consumed?:Array<{wire:number,slot:number,count:number}>, result?:Object}}
 */
function compoundAvatar(s, req) {
  const I = inv();
  if (!s.ch || P.inDungeon(s)) return { ok: false, error: 17 };
  if (req.toolSlot < 3 || req.toolSlot > 231 || req.firstSlot > 104 || req.secondSlot > 104 ||
      req.firstSlot === req.secondSlot || !req.firstItem || !req.secondItem ||
      req.option > 99 || (req.random !== 0 && req.random !== 1) || (req.mode !== 0 && req.mode !== 1)) {
    return { ok: false, error: 17 };
  }
  const first = avatarRow(s, req.firstSlot, req.firstItem);
  const second = avatarRow(s, req.secondSlot, req.secondItem);
  const tool = I.liveRow(s, I.SPACE.BAG, req.toolSlot);
  if (!first || !second || !tool) return { ok: false, error: 22 };
  if (I.isLocked(first) || I.isLocked(second)) return { ok: false, error: 23 };

  const fDef = I.itemDef(first.itemId);
  const sDef = I.itemDef(second.itemId);
  if (!fDef || !sDef || !fDef.isEquipment() || !sDef.isEquipment()) return { ok: false, error: 23 };

  const job = Number(s.ch.job);
  const rule = compoundRuleForJob(job);
  if (!rule || fDef.wearSlot < 0 || fDef.wearSlot > 7 || fDef.wearSlot !== sDef.wearSlot) {
    return { ok: false, error: 23 };
  }
  if (!fDef.usableBy(job) || !sDef.usableBy(job)) return { ok: false, error: 23 };

  const fRarity = Number(fDef.rarity || 0);
  const sRarity = Number(sDef.rarity || 0);
  const fGrade = Number(fDef.grade || 0);
  const sGrade = Number(sDef.grade || 0);
  if (fRarity > 1 || sRarity > 1 || fGrade !== sGrade) return { ok: false, error: 23 };

  const now = server.unix;
  const fExp = Number(first.expireAt || 0);
  const sExp = Number(second.expireAt || 0);
  if ((fExp === 0) !== (sExp === 0)) return { ok: false, error: 23 };
  if (fExp > 0 && (fExp <= now + 5 || sExp <= now + 5)) return { ok: false, error: 23 };

  const upper = req.mode === 1;
  const mats = upper ? rule.upperMaterials : rule.materials;
  if (!mats.length || tool.itemId !== mats[0].itemId || tool.count < mats[0].count) {
    return { ok: false, error: 22 };
  }
  if (fGrade !== rule.grade && fGrade !== rule.upperGrade) return { ok: false, error: 23 };

  const part = rule.parts[fDef.wearSlot];
  if (!part || !part.rare.length || !part.normal.length) return { ok: false, error: 23 };

  let resultItem = 0;
  if (req.random === 1) {
    let rate = fGrade === rule.grade ? part.rate : part.upperRate;
    if (upper) rate = Math.min(10000, rate + upperBindCubeBonus());
    const pool = util.random(0, 9999) < rate ? part.rare : part.normal;
    resultItem = pickWeighted(pool);
  } else {
    const match = part.normal.find(x => x.itemId === req.requestedItem);
    resultItem = match ? match.itemId : 0;
  }
  if (!resultItem) return { ok: false, error: 23 };

  const rDef = I.itemDef(resultItem);
  if (!rDef || !rDef.isEquipment() || Number(rDef.space) !== 1 ||
      rDef.wearSlot !== fDef.wearSlot || !rDef.usableBy(job)) {
    return { ok: false, error: 23 };
  }
  const abilities = readAvatarAbilityCount(resultItem);
  if (abilities < 0 || (abilities > 0 ? req.option >= abilities : req.option !== 0)) {
    return { ok: false, error: 23 };
  }

  const snap = I.snapshot(s);
  const toolNeed = mats[0].count;
  const toolLeft = tool.count - toolNeed;
  const fSpace = first.space, fSlot = first.slot;
  const sSpace = second.space, sSlot = second.slot;
  I.takeFrom(s, I.SPACE.BAG, req.toolSlot, toolNeed);
  s.ch.items.remove(fSpace, fSlot);
  s.ch.items.remove(sSpace, sSlot);

  const dstSlot = I.firstEmptyIn(s.ch, I.SPACE.AVATAR, I.SLOTS.AVATAR[0], I.SLOTS.AVATAR[1]);
  if (dstSlot < 0) { snap.restore(); return { ok: false, error: 4 }; }
  const expireAt = fExp > 0 ? (fExp + sExp - now) : 0;
  const created = s.ch.items.put([I.SPACE.AVATAR, dstSlot], I.putValues({
    itemId: resultItem,
    count: 1,
    upgrade: 0,
    durability: req.option,
    grade: Number(rDef.grade || 0),
    expireAt,
    extra: null,
  }));
  const consumed = [
    { wire: I.spaceToWire(I.SPACE.BAG), slot: req.toolSlot, count: toolNeed },
    { wire: I.spaceToWire(fSpace), slot: fSlot, count: 1 },
    { wire: I.spaceToWire(sSpace), slot: sSlot, count: 1 },
  ];
  return { ok: true, consumed, result: created };
}

module.exports = {
  MAX_SOCKETS, isAvatar, sockets, writeSockets, addSocket, useEmblem, disjointAvatar,
  compoundRuleForJob, compoundAvatar,
};
