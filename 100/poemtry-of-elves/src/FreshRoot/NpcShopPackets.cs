using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class Packets
{
    // 100 客户端 op13 list=45（大区共享材料）：[U8 45][U16 count][count × 153B 行]。
    // 110 客户端同类容器为 list45；100 客户端商店的“持有材料(大区)”与购买校验读取该列表。
    // 本服这些材料仍保存在角色背包（state_json.inventory），这里按稳定虚拟槽位 0..49 投影给客户端。
    public static byte[] CommonInventory45(CharRow? row,int[]? balances=null)
    {
        var body = new List<byte> { 45 };
        var items = row == null
            ? new List<(int Slot, long ItemId, long Count)>()
            : CharStore.GetInventory(row)
                .Where(i => i.ItemId is Stella21.Note or Stella21.Gold || NpcShopCatalog.Current.IsAccountCommon(i.ItemId) || CharStore.IsPvfAccountCommon(i.ItemId))
                .OrderBy(i => i.ItemId).ThenBy(i => i.Slot)
                .ToList();
        if(balances is {Length:4})
        {
            for(int i=0;i<4;i++)
            {
                if(balances[i]<=0)continue;
                long item=490017334+i;
                long total=balances[i]+items.Where(x=>x.ItemId==item).Sum(x=>x.Count);
                items.RemoveAll(x=>x.ItemId==item);
                items.Add((0,item,Math.Min(total,int.MaxValue)));
            }
        }
        // The client reads one balance per item. Coalesce split stacks
        // before allocating the 50 virtual slots.
        items=items.GroupBy(i=>i.ItemId)
            .Select(g=>(Slot:0,ItemId:g.Key,Count:Math.Min((long)uint.MaxValue,g.Sum(i=>i.Count))))
            .OrderByDescending(i=>i.ItemId is Stella21.Note or Stella21.Gold)
            .ThenBy(i=>i.ItemId).Take(50).OrderBy(i=>i.ItemId).ToList();
        Wire.PutU16(body, (ushort)items.Count);
        int virtualSlot = 0;
        foreach (var item in items)
            body.AddRange(UpdateItem14(virtualSlot++, item.ItemId, item.Count).AsSpan(3).ToArray());
        return body.ToArray();
    }

    // 100 客户端 op13 list=44（账号材料栏）：[U8 44][U16 count][count × 153B 行]。
    // [stack in account inventory] 1 的道具（不渝之咏等）按该容器统计持有数量；
    // 服务端仍保存在角色背包（state_json.inventory），这里按虚拟槽位 0..23 投影，
    // 并配合 ItemMain13 过滤掉 list0 中的同一份行，避免客户端出现双份道具。
    public static byte[] AccountMaterialInventory44(CharRow? row)
    {
        var body = new List<byte> { 44 };
        var items = row == null
            ? new List<(long ItemId, long Count)>()
            : CharStore.GetInventory(row)
                .Where(i => CharStore.IsPvfAccountMaterial(i.ItemId))
                .GroupBy(i => i.ItemId)
                .Select(g => (ItemId: g.Key, Count: Math.Min((long)int.MaxValue, g.Sum(x => x.Count))))
                .OrderBy(x => x.ItemId).Take(24)
                .ToList();
        Wire.PutU16(body, (ushort)items.Count);
        int virtualSlot = 0;
        foreach (var item in items)
            body.AddRange(UpdateItem14(virtualSlot++, item.ItemId, item.Count).AsSpan(3).ToArray());
        return body.ToArray();
    }

    // 100 客户端 ACK707 商店限购次数：U8(1) + 4 张表，每表 I32(count) + count×[I32(itemId) + I32(buyCount)]。
    // 组 0/1 = 角色 新/旧，组 2/3 = 账号 新/旧；空表 17B（110CN 才扩成 6 表 25B）。
    public static byte[] ShopPurchaseCounts707(IReadOnlyList<(byte Group, long Product, int Purchased)> counts)
    {
        var body = new List<byte> { 1 };
        for (byte group = 0; group < 4; group++)
        {
            var rows = counts.Where(c => c.Group == group).OrderBy(c => c.Product).ToArray();
            Wire.PutU32(body, (uint)rows.Length);
            foreach (var row in rows)
            {
                Wire.PutU32(body, (uint)row.Product);
                Wire.PutU32(body, (uint)Math.Max(0, row.Purchased));
            }
        }
        return body.ToArray();
    }
}
