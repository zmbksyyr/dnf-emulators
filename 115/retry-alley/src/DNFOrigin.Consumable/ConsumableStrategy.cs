namespace DNFOrigin.Consumable;

/// <summary>What the server should do with a stackable item when the client asks to "use" it.</summary>
public enum ConsumableStrategy
{
    /// <summary>Server grants items taken from the script ([booster info], [package data], ...).</summary>
    Grant = 0,
    /// <summary>Script lists candidate groups; the client must pick one (reply packet not captured yet).</summary>
    Selection = 1,
    /// <summary>Only decrement + acknowledge. The PVF effect is applied by the client.</summary>
    ConsumeOnly = 2,
    /// <summary>The use action lives entirely in the client (throw, disguise toy, music player...).</summary>
    ClientSide = 3,
    /// <summary>Never "used": answering with a reject code instead of an exception.</summary>
    Reject = 4,
    /// <summary>Structure not established yet; fail closed with an explicit code.</summary>
    Unknown = 5,
}

/// <summary>Which parser turns the script into grants for <see cref="ConsumableStrategy.Grant"/> rows.</summary>
public enum ConsumableGrantParser
{
    None = 0,
    BoosterInfo = 1,
    Package = 2,
    GroupedBox = 3,
    LegacyBox = 4,
}


public enum ConsumableRejectCode
{
    None = 0,
    ItemNotUsable = 1,
    RequiresTarget = 2,
    RequiresQuestService = 3,
    StructureUnmapped = 4,
    UnknownStructure = 5,
}

/// <summary>One row of the 79-type matrix, citing where the structure was read.</summary>
public sealed record ConsumableTypeRow(
    string Type,
    int Items,
    ConsumableStrategy Strategy,
    ConsumableGrantParser Parser,
    ConsumableRejectCode Reject,
    string EvidenceGrade,
    string EvidencePath,
    int EvidenceLine,
    string Note);
