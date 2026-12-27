#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R41 partial port: transaction guards, not inventory handlers or item resources.</summary>
public static class Cn110EquipmentWorkshopR41
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.7-L871", "CN-1.0.7-L874", "CN-1.0.7-L875", "CN-1.0.7-L876", "CN-1.0.7-L877", "CN-1.0.7-L878", "CN-1.0.7-L880", "CN-1.0.6-L1013", "CN-1.0.6-L1014", "CN-1.0.6-L1015", "CN-1.0.6-L1016", "CN-1.0.6-L1020", "CN-1.0.6-L1024", "CN-1.0.6-L1025", "CN-1.0.6-L1026", "CN-1.0.6-L1027", "CN-1.0.6-L1028", "CN-1.0.6-L1031", "CN-1.0.6-L1060", "CN-1.0.6-L1061"};
    public static bool Covers(string id) => id != null && Entries.Contains(id);
    public static bool TryPreviewConsumption(int possessed, int required, bool confirmed, out int remaining)
    {
        remaining = possessed;
        if (!confirmed || possessed < 0 || required <= 0 || possessed < required) return false;
        remaining = possessed - required;
        return true;
    }
    public static bool CanTransform(bool owned, bool matchingSlot, bool sourceResolved, bool confirmed)
        => owned && matchingSlot && sourceResolved && confirmed;
    public static bool PreserveSelectedItem(bool operationCommitted) => !operationCommitted;
    public static bool CanRepeatReward(bool alreadyIssued, bool duplicateRequest) => !alreadyIssued && !duplicateRequest;
    public static bool IsValidProgressStep(int current, int next, int maximum)
        => maximum >= 0 && current >= 0 && current <= maximum && next >= current && next <= maximum;
    public static bool CanClaimPack(bool actualItemExists, bool inventoryOrMailAvailable)
        => actualItemExists && inventoryOrMailAvailable;
    public static int EffectiveGrowthQuality(int knownQuality, int maxQuality)
        => Math.Clamp(knownQuality, 0, Math.Max(0,maxQuality));
}
