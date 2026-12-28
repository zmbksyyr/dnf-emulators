using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.IO.Compression;
namespace FreshRoot;
public static class EquipmentMetadata {
 // 装备元数据统一经 EquipmentCatalog 从 PVF 解析并缓存。
 public static int WornSlot(long id) => EquipmentCatalog.Wear.TryGetValue(id,out var row) ? row[0] : -1;
 public static int SellPrice(long id) => EquipmentCatalog.Wear.TryGetValue(id,out var row) ? row[1] : -1;
 public static int Rarity(long id)=>EquipmentCatalog.Meta.TryGetValue((int)id,out var r)?r[0]:-1;
 public static int Level(long id)=>EquipmentCatalog.Meta.TryGetValue((int)id,out var r)?r[1]:0;
 // Wear corrections do not affect crafting, disassembly or reward eligibility.
 public static int WearLevel(long id) => EquipmentCatalog.Meta.TryGetValue((int)id,out var r)
     ? System.Math.Max(0,r[1]+(r.Length>3?r[3]:0)) : 0;
 public static int Price(long id)=>EquipmentCatalog.Price.TryGetValue((int)id,out var p)?p:-1;
}
