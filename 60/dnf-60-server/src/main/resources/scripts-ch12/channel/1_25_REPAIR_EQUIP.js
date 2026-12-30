// @kind protocol
// @scope channel
// @cls 1
// @id 25
// @name REPAIR_EQUIP
// @title 修理装备
// @category 商业
// @desc 请求：u8 空间（0 背包 / 3 穿戴）+ u16 槽位（0xFFFF = 全部修理：无视 wire，同时修理穿戴栏 0..22 与背包快捷栏 3..8）。费用见 shop.repairCostOf（PVF repairCostAt，按强化等级倍率；为 0 时用 C# 内联公式）。成功回 1:25（DNF.exe sub_422790）：u8 1 + u32 金币 + u8 空间 + u16 槽位；失败 {0,17} 无效/无需修理 / {0,10} 金币不足。修过穿戴栏装备后补发 0:2 mode 1 属性刷新耐久。

function handle(s, pkt) {
  pkt = require('proto').a12Decrypt(pkt);
  const P = require('proto');
  if (!s.ch) { s.reply(P.C2S.REPAIR_EQUIP, writer().u8(0).u8(17)); return; }
  const wire = pkt.u8();
  const slot = pkt.u16();
  const r = require('shop').repair(s, wire, slot);
  if (!r.ok) {
    s.reply(P.C2S.REPAIR_EQUIP, writer().u8(0).u8(r.error));
    log.info('修理失败', 'wire=' + wire, 'slot=' + slot, 'err=' + r.error);
    return;
  }
  s.reply(P.C2S.REPAIR_EQUIP, writer().u8(1).u32(require('inventory').gold(s)).u8(wire).u16(slot));
  if (r.worn) require('charstats').send(s);
  log.info('修理', 'wire=' + wire, 'slot=' + slot, r.count, '件，花费', r.cost);
}