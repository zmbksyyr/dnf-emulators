#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R42 command, event, shop permission boundaries; not a Lua VM, stall manager or network handler.</summary>
public static class Cn110ScriptShopR42
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.6-L941", "CN-1.0.5-L1127", "CN-1.0.5-L1128", "CN-1.0.5-L1129", "CN-1.0.5-L1168"};
    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "login","chat","levelup","questturnin","dungeonclear","equip","timer","partyinvite","partyexit"
    };
    public static bool Covers(string? id) => id != null && Entries.Contains(id);
    public static bool SupportsEvent(string? name) => name != null && Supported.Contains(name);
    public static bool CanDispatch(string? name, bool modEnabled, bool ownerAuthorized, bool sceneReady)
        => SupportsEvent(name) && modEnabled && ownerAuthorized && sceneReady;
    public static bool CanAccessPlayerInfo(bool callerAuthorized, bool targetVisible, bool privateFieldRequested)
        => callerAuthorized && targetVisible && !privateFieldRequested;
    public static bool CanOpenStall(bool ownerOnline, bool zoneAuthorized, bool validInventory, bool capabilityEnabled)
        => ownerOnline && zoneAuthorized && validInventory && capabilityEnabled;
    public static bool TryPreviewPurchase(int balance, int unitPrice, int quantity, int stock, out int newBalance)
    {
        newBalance=balance;
        if (balance < 0 || unitPrice <= 0 || quantity <= 0 || stock < quantity) return false;
        long total=(long)unitPrice*quantity;
        if (total > balance) return false;
        newBalance=(int)(balance-total);
        return true;
    }
    public static bool KeepStallVisible(bool sameMap, bool leaseActive, bool ownerStillAllowed)
        => sameMap && leaseActive && ownerStillAllowed;
    public static bool CanRecordDiagnostic(int existingCount, int limit, bool traceAuthorized)
        => traceAuthorized && limit>0 && existingCount>=0 && existingCount<limit;
}
