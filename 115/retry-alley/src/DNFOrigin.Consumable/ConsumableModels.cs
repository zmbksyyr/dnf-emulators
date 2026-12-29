namespace DNFOrigin.Consumable;

/// <summary>Where a granted id lives. The [booster info] sub-tag decides the bucket, not the number alone.</summary>
public enum GrantTarget
{
    Stackable = 0,
    Cera = 1,
    Avatar = 2,
    SpecialAvatar = 3,
    Creature = 4,
    Equipment = 5,
    DungeonAndLife = 6,
    Unknown = 7,
}

public sealed record ItemGrant(GrantTarget Target, uint ItemId, int Count, string SourceTag, int SourceLine)
{
    public ItemGrant Merge(ItemGrant other) =>
        Target == other.Target && ItemId == other.ItemId ? this with { Count = Count + other.Count } : this;
}

public sealed record BoosterBranch(uint ItemId, long Weight, int Count, int Line);

public sealed record BoosterGroup(string Category, GrantTarget Target, int Slots, IReadOnlyList<BoosterBranch> Branches, int Line)
{
    public long TotalWeight => Branches.Sum(b => b.Weight);
}

public sealed record BoosterInfo(IReadOnlyList<BoosterGroup> Groups, int Line)
{
    public IReadOnlyList<string> Categories => Groups.Select(g => g.Category).Distinct().ToArray();
}

/// <summary>
/// Several boxes carry more than one block with the same category tag (luckybag_swordman has four
/// [avatar] blocks, luckybag_09 two [etc] blocks). Which block applies is decided by a condition the
/// script never states, so the default takes the first block per category and never over-grants.
/// </summary>
public enum BoosterRollMode
{
    FirstPerCategory = 0,
    AllBlocks = 1,
}

public sealed record SelectionCandidate(uint ItemId, int Count, int Line);

public sealed record SelectionCategory(int Index, string Bucket, GrantTarget Target, IReadOnlyList<SelectionCandidate> Candidates, int Line);

/// <summary>
/// Candidate list handed to the client. <see cref="ReplyPacketKnown"/> is false: the packet the client
/// sends back after the player picks a slot has never been captured, so this module stops at the plan.
/// </summary>
public sealed record SelectionPlan(
    int Slots,
    int DeclaredCategoryCount,
    IReadOnlyList<SelectionCategory> Categories,
    IReadOnlyList<string> Labels,
    int Line)
{
    public bool ReplyPacketKnown => false;
}

/// <summary>[equipment amplify reinforcement ticket] payload, e.g. deed_10equipmentamplify.stk:37 10 100 `fixed` -1.</summary>
public sealed record AmplifyTicketPlan(int TargetLevel, int RatePercent, string Mode, int Trailing, int Line)
{
    public bool EffectVerified => false;
}

public sealed record ConsumableUseRequest(
    string IdempotencyKey,
    long AccountId,
    long CharacterId,
    uint ItemId,
    int Slot,
    int Space,
    int Count,
    int CharacterLevel,
    string Job,
    string Place,
    bool OdysseyCharacter = false)
{
    public static ConsumableUseRequest Simple(string key, uint itemId, int count = 1) =>
        new(key, 1, 1, itemId, 0, 0, count, 100, "[all]", "[village]");
}

public enum ConsumableStatus
{
    Applied = 0,
    PendingSelection = 1,
    PendingTarget = 2,
    Rejected = 3,
    Failed = 4,
    /// <summary>Usable, but the script charges a price the ledger cannot debit yet ([lottery use cost]).</summary>
    PendingCost = 5,
}

/// <summary>Stable reason codes; they never depend on exception text.</summary>
public static class ConsumableReasons
{
    public const string Applied = "APPLIED";
    public const string ConsumeOnly = "CONSUME_ONLY";
    public const string ClientSide = "CLIENT_SIDE";
    public const string PendingSelection = "PENDING_SELECTION";
    public const string PendingTarget = "PENDING_TARGET";
    public const string PendingCost = "PENDING_COST";
    public const string Replay = "REPLAY";

    public const string ConfigMissing = "REJECT_CONFIG_MISSING";
    public const string Empty = "REJECT_EMPTY";
    public const string BadCount = "REJECT_BAD_COUNT";
    public const string LevelTooLow = "REJECT_LEVEL";
    public const string JobForbidden = "REJECT_JOB";
    public const string CharacterTypeForbidden = "REJECT_CHARACTER_TYPE";
    public const string WrongPlace = "REJECT_PLACE";
    public const string Expired = "REJECT_EXPIRED";
    public const string ItemNotUsable = "REJECT_ITEM_NOT_USABLE";
    public const string RequiresTarget = "REJECT_REQUIRES_TARGET";
    public const string RequiresQuestService = "REJECT_REQUIRES_QUEST_SERVICE";
    public const string UnknownStructure = "REJECT_UNKNOWN_STRUCTURE";
    public const string UnknownType = "REJECT_UNKNOWN_TYPE";
    public const string EmptyBox = "REJECT_EMPTY_BOX";
    public const string FeatureDisabled = "REJECT_FEATURE_DISABLED";
    public const string GrantFailed = "REJECT_GRANT_FAILED";
    public const string BadSelection = "REJECT_BAD_SELECTION";
    public const string Duplicate = "REJECT_DUPLICATE_KEY";
    /// <summary>Boost capsule used by a character already at the server level cap (nothing to do).</summary>
    public const string AtLevelCap = "REJECT_AT_CAP";
}

public sealed record ConsumableOutcome(
    ConsumableStatus Status,
    ConsumableStrategy Strategy,
    string Type,
    string Reason,
    IReadOnlyList<ItemGrant> Grants,
    SelectionPlan? Selection,
    AmplifyTicketPlan? Ticket,
    string Evidence,
    bool Replayed = false,
    string Detail = "")
{
    public bool Consumed { get; init; }
}

/// <summary>Rollout switches so the module can be enabled type-family by type-family.</summary>
public sealed class ConsumableOptions
{
    /// <summary>DFO_CONSUMABLE_BOOSTER: [booster]/[cera booster]/[booster random]/[smart drop]/[booster item crafting]/[dungeon and life booster].</summary>
    public bool EnableBoosterGrant { get; init; }
    /// <summary>DFO_CONSUMABLE_SELECTION: [booster selection].</summary>
    public bool EnableSelection { get; init; }
    /// <summary>DFO_CONSUMABLE_PACKAGE: [usable cera package]/[cera package].</summary>
    public bool EnablePackageGrant { get; init; }
    /// <summary>DFO_CONSUMABLE_LEGACYBOX: [stackable legacy] (triples only, semantics unproven).</summary>
    public bool EnableLegacyBox { get; init; }
    /// <summary>DFO_CONSUMABLE_ACK: ConsumeOnly/ClientSide families (decrement + acknowledge only).</summary>
    public bool EnableAcknowledge { get; init; }
    /// <summary>DFO_CONSUMABLE_CAPSULE: [action type] `[boost up mode capsule]` raises the character to the level cap.</summary>
    public bool EnableCapsule { get; init; }
    /// <summary>DFO_CONSUMABLE_AMPLIFY: [equipment amplify reinforcement ticket] answers "pick equipment in the amplify UI", never consumed.</summary>
    public bool EnableAmplify { get; init; }
    /// <summary>
    /// DFO_CONSUMABLE_ENCHANT: the eight enchant/gem/card/ticket/effect families
    /// ([auto enchant], [flag gem], [monster tarot card], [scale effect], [gold kaleido],
    /// [primeval legacy item change tickets], [multi upgradable legacy], [only effect]).
    /// </summary>
    public bool EnableEnchantGem { get; init; }

    /// <summary>
    /// DFO_CONSUMABLE_UPGRADE: the ten strengthen/amplify/recipe/creature families
    /// ([upgrade limit cube], [item upgrad buff usual|amplify upgrade], [dungeon and life recipe],
    /// [dungeon and life booster], [booster item crafting], [aeterna recipe], [creature expitem]).
    /// </summary>
    public bool EnableUpgradeFamily { get; init; }
    
    public bool IgnoreExpiration { get; init; }

    /// <summary>How repeated same-category blocks inside one [booster info] are treated.</summary>
    public BoosterRollMode BoosterMode { get; init; } = BoosterRollMode.FirstPerCategory;

    public static ConsumableOptions Disabled => new();

    public static ConsumableOptions AllEnabled => new()
    {
        EnableBoosterGrant = true,
        EnableSelection = true,
        EnablePackageGrant = true,
        EnableLegacyBox = true,
        EnableAcknowledge = true,
        EnableCapsule = true,
        EnableAmplify = true,
        EnableEnchantGem = true,
        EnableUpgradeFamily = true,
        IgnoreExpiration = true,
    };
}
