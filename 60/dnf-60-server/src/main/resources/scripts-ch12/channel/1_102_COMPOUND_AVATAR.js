// @kind protocol
// @scope channel
// @cls 1
// @id 102
// @name COMPOUND_AVATAR
// @title 时装合成
// @category 时装
// @desc A12 Handle_COMPOUND_AVATAR（DNF.exe sub_42BD70 + sub_C14590 + avatar_compound.cpp）。请求 22/32 字节：u16 工具槽 + u16 时装1槽 + u32 时装1 + u16 时装2槽 + u32 时装2 + u32 指定产物 + u16 属性选项 + u8 是否随机 + u8 模式(0普通/1黄金)。成功回 1:102：u8 1 + u8 消耗数 + N×(u8 空间 + u16 槽位 + u32 消耗数量) + u16 结果槽 + u32 物品 + u32 剩余秒数 + u16 属性选项 + u32 30 + 30 字节插槽；失败 {0, err}（22/17 合成材料不足、23 条件不符）。

function handle(s, pkt) {
  pkt = require('proto').a12Decrypt(pkt);
  const inv = require('inventory');
  const rem = pkt.remaining ? pkt.remaining() : 0;
  if (rem < 22) {
    log.warn('时装合成请求长度异常', 'rem=' + rem, pkt.hex());
    s.reply(102, writer().u8(0).u8(17));
    return;
  }
  const req = {
    toolSlot: pkt.u16(),
    firstSlot: pkt.u16(),
    firstItem: pkt.u32(),
    secondSlot: pkt.u16(),
    secondItem: pkt.u32(),
    requestedItem: pkt.u32(),
    option: pkt.u16(),
    random: pkt.u8(),
    mode: pkt.u8(),
  };
  const r = require('avatar').compoundAvatar(s, req);
  if (!r.ok) {
    log.warn('时装合成失败', 'err=' + r.error, 'mode=' + req.mode, 'tool=' + req.toolSlot,
      'f=' + req.firstSlot + '/' + req.firstItem, 's=' + req.secondSlot + '/' + req.secondItem,
      'rnd=' + req.random, 'opt=' + req.option);
    s.reply(102, writer().u8(0).u8(r.error));
    return;
  }
  const w = writer().u8(1).u8(r.consumed.length);
  for (const c of r.consumed) w.u8(c.wire).u16(c.slot).u32(Math.max(1, c.count));
  const res = r.result;
  w.u16(res.slot).u32(res.itemId).u32(inv.avatarRemainingSeconds(res)).u16(res.durability || 0).u32(30).zero(30);
  s.reply(102, w);
  log.info('时装合成成功', 'mode=' + req.mode, 'src=' + req.firstItem + ',' + req.secondItem, 'dst=' + res.itemId, 'slot=' + res.slot, 'opt=' + req.option);
}