using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Prepared farming identities; challenge entries are separate resources,
/// not aliases of the ordinary daily special-card entitlement.</summary>
public static class LocalFarmingDungeonRules
{
    // The PVF challenge branches all carry [enter limit anti evil] = 9885.
    // Ordinary farming entries intentionally have no server-side fame gate.
    public const long ChallengeFameRequirement=9885;
    public static ImmutableArray<uint> OrdinaryIds {get;}=[100000002,100000176,100000177,100000178,100000179,100000180,100000181];
    public static ImmutableArray<uint> ChallengeIds {get;}=[100000214,100000212,100000215,100000199,100000209,100000210,100000211];
    public static bool Supported(uint id)=>OrdinaryIds.Contains(id)||ChallengeIds.Contains(id);
    public static bool Challenge(uint id)=>ChallengeIds.Contains(id);
    public static int Gate(uint id)=>Supported(id)?id is 100000002 or 100000214?183:184
        :throw new InvalidDataException("Unknown farming dungeon identity");

    public static long Fame(LocalCharacter character)
    {
        if(character.Stats.Values.TryGetValue("fame",out long stored))
            return Math.Max(0,stored);
        if(character.Level<100)return 0;

        // Existing saves predate a dedicated fame column. Derive a bounded
        // server score from the persisted PVF-qualified worn rows and their
        // saved upgrades so naked/low-level characters cannot enter merely
        // because the native selector remains visible for its warning.
        var worn=character.Worn.Where(i=>i.Location==3&&LocalItemRules.WearSlot(i)).DistinctBy(i=>i.Slot).ToArray();
        return worn.Sum(item=>item.Template.MinimumLevel>=100?650L:0)
            +worn.Sum(item=>(long)item.Attributes.Reinforcement*40
                +(long)item.Attributes.AmplificationValue*40
                +(long)item.Attributes.Forge*40)
            +LocalEquipmentFame.Bonus(worn);
    }

    public static bool ChallengeFameEligible(LocalCharacter character)
        =>Fame(character)>=ChallengeFameRequirement;
}
