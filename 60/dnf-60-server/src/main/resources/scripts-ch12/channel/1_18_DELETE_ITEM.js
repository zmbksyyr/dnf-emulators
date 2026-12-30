// @kind protocol
// @scope channel
// @cls 1
// @id 18
// @name DELETE_ITEM
// @title 丢弃物品
// @category 物品
// @desc 请求（C# HandleDeleteItemA12 = A12 Handle_DELETE_ITEM）：u8 空间(0 背包 / 1 时装栏) + u8 条数(1..100) + N×(u16 原因 + u16 槽位 + u32 物品编号 + u32 数量)。原因 1 = 城镇丢弃（PVF [impossible contents] 含 destroy 的不可丢，ItemDef.canDestroy）、2 = 副本中丢弃材料（A12 只允许副本内、可堆叠）。物品锁定、数量不符、编号不符时整体失败。成功回 1:18：u8 1 + u8 空间 + u8 条数 + N×(u16 槽位 + u32 数量)；失败 {0, 23, 空间}。全部校验通过才删除（不会删一半）。

function handle(s, pkt) {
  pkt = require('proto').a12Decrypt(pkt);
  const P = require('proto');
  const inv = require('inventory');
  if (!s.ch) return;
  const space = pkt.u8();
  const n = pkt.u8();
  const fail = (reason, detail) => {
    log.warn('DELETE_ITEM fail space=' + space + ' n=' + n + ' reason=' + reason
      + ' inDungeon=' + P.inDungeon(s) + (detail ? ' ' + detail : ''));
    s.reply(P.C2S.DELETE_ITEM, writer().u8(0).u8(23).u8(space));
  };
  if ((space !== inv.WIRE.BAG && space !== inv.WIRE.AVATAR) || n < 1 || n > 100) return fail('badHeader');
  const dbSpace = inv.wireToSpace(space);
  const slotMin = space === inv.WIRE.AVATAR ? 0 : 3;
  const req = [];
  const seen = new Set();
  for (let i = 0; i < n; i++) req.push({ reason: pkt.u16(), slot: pkt.u16(), itemId: pkt.u32(), amount: pkt.u32() });
  for (const e of req) {
    const row = inv.liveRow(s, dbSpace, e.slot);
    const reqInfo = 'req=' + e.reason + ':' + e.slot + '/' + e.itemId + 'x' + e.amount;
    if (!row) return fail('emptySlot', reqInfo);
    const rowInfo = reqInfo + ' row=' + row.itemId + 'x' + row.count + (inv.isLocked(row) ? ' locked' : '');
    if (row.itemId !== e.itemId) return fail('itemMismatch', rowInfo);
    if (e.slot < slotMin) return fail('badSlot', rowInfo);
    if (seen.has(e.slot)) return fail('dupSlot', rowInfo);
    seen.add(e.slot);
    const def = inv.itemDef(row.itemId);
    const eq = inv.isEquipment(row.itemId);
    if (!def) return fail('noDef', rowInfo);
    if (inv.isLocked(row)) return fail('locked', rowInfo);
    if (!(e.amount > 0) || e.amount > row.count) return fail('badAmount', rowInfo);
    if (eq && e.amount !== 1) return fail('equipAmount', rowInfo);
    if (e.reason === 1) {
      if (!def.canDestroy()) return fail('cantDestroy', rowInfo);
    } else if (e.reason === 2) {
      if (!P.inDungeon(s)) return fail('notInDungeon', rowInfo);
      if (eq) return fail('equipInDungeon', rowInfo);
    } else return fail('badReason', rowInfo);
  }
  const w = writer().u8(1).u8(space).u8(req.length);
  for (const e of req) {
    inv.takeFrom(s, dbSpace, e.slot, e.amount);
    w.u16(e.slot).u32(e.amount);
  }
  s.reply(P.C2S.DELETE_ITEM, w);
  log.info('丢弃物品', JSON.stringify(req));
}