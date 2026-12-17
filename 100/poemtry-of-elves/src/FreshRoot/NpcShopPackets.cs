using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    // 100 客户端 op13 list=45（大区共享材料）：[U8 45][U16 count][count × 153B 行]。
    // 110 客户端同类容器为 list45；100 客户端商店的“持有材料(大区)”与购买校验读取该列表。
    // 本服这些材料仍保存在角色背包（state_json.inventory），这里按稳定虚拟槽位 0..49 投影给客户端。
    public static byte[] CommonInventory45(CharRow? row)
    {
        var body = new List<byte> { 45 };
        var items = row == null
            ? new List<(int Slot, long ItemId, long Count)>()
            : CharStore.GetInventory(row)
                .Where(i => NpcShopCatalog.Current.IsAccountCommon(i.ItemId))
                .OrderBy(i => i.ItemId).ThenBy(i => i.Slot)
                .Take(50).ToList();
        Wire.PutU16(body, (ushort)items.Count);
        int virtualSlot = 0;
        foreach (var item in items)
            body.AddRange(UpdateItem14(virtualSlot++, item.ItemId, item.Count).AsSpan(3).ToArray());
        return body.ToArray();
    }
}
