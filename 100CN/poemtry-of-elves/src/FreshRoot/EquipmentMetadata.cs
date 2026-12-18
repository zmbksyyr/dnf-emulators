using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.IO.Compression;
namespace FreshRoot;
public static class EquipmentMetadata {
 // Snapshot of [equipment type] and shop sale price from the client PVF.
 private static readonly Lazy<Dictionary<long,int[]>> WearSale = new(() => {
     using var f = typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.wear-sale.json.gz")!;
     using var z = new GZipStream(f,CompressionMode.Decompress);
     return JsonSerializer.Deserialize<Dictionary<long,int[]>>(z)!;
 });
 public static int WornSlot(long id) => WearSale.Value.TryGetValue(id,out var row) ? row[0] : -1;
 public static int SellPrice(long id) => WearSale.Value.TryGetValue(id,out var row) ? row[1] : -1;
 private static readonly Lazy<Dictionary<int,int[]>> Data=new(()=>{using var f=typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.equipment-meta.json.gz")!;using var z=new GZipStream(f,CompressionMode.Decompress);return JsonSerializer.Deserialize<Dictionary<int,int[]>>(z)!;});
 public static int Rarity(long id)=>Data.Value.TryGetValue((int)id,out var r)?r[0]:-1;
 public static int Level(long id)=>Data.Value.TryGetValue((int)id,out var r)?r[1]:0;
 private static readonly Lazy<Dictionary<int,int>> PriceData=new(()=>{using var f=typeof(EquipmentMetadata).Assembly.GetManifestResourceStream("FreshRoot.equipment-price.json.gz")!;using var z=new GZipStream(f,CompressionMode.Decompress);return JsonSerializer.Deserialize<Dictionary<int,int>>(z)!;});
 public static int Price(long id)=>PriceData.Value.TryGetValue((int)id,out var p)?p:-1;
}
