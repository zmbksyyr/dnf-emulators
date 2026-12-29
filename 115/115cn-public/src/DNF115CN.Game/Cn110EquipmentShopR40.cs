#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
public static class Cn110EquipmentShopR40
{
 private static readonly HashSet<string> Entries=new(StringComparer.OrdinalIgnoreCase){"CN-1.0.8-L735", "CN-1.0.8-L736", "CN-1.0.8-L737", "CN-1.0.8-L740", "CN-1.0.8-L751", "CN-1.0.8-L752", "CN-1.0.8-L753", "CN-1.0.8-L764", "CN-1.0.8-L765", "CN-1.0.8-L770", "CN-1.0.8-L777", "CN-1.0.8-L778", "CN-1.0.8-L779"};
 public static bool Covers(string id)=>Entries.Contains(id);
 public static bool TransformKeepsTicketState(bool transformed)=>transformed;
 public static int AppearanceCooldownSeconds=>30;
 public static bool ShopRefreshesAfterPurchase(bool committed)=>committed;
 public static bool InventoryStatePersists(bool saved)=>saved;
 public static bool BoundaryRequiresLiveValidation=>true;
}
