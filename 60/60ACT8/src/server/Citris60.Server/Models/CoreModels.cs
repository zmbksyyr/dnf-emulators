namespace Citris60.Server;

public enum TradeFundsFailure
{
    None,
    Cera,
    Gold,
    WinPoints,
}

public enum StoreItemResult
{
    Ok,
    Full,
    Invalid,
    DatabaseError,
}

public enum CreateCharacterResult
{
    Ok,
    Invalid,
    NameExists,
    SlotsFull,
    DatabaseError,
}

public enum DispatchResult
{
    Continue,
    Disconnect,
}

public enum GuildMemberAction
{
    Grade,
    Leave,
    Expel,
    Delegate,
}

public sealed class BlacklistEntry
{
    public string Name { get; set; } = string.Empty;
    public long CreatedAt { get; set; }
}

public sealed class CharacterStats
{
    public uint MaxHp { get; set; }
    public uint MaxMp { get; set; }
    public short Strength { get; set; }
    public short Vitality { get; set; }
    public short Intelligence { get; set; }
    public short Spirit { get; set; }
    public short FireResistance { get; set; }
    public short WaterResistance { get; set; }
    public short DarkResistance { get; set; }
    public short LightResistance { get; set; }
    public uint InventoryLimit { get; set; }
    public short HpRegen { get; set; }
    public short MpRegen { get; set; }
    public ushort MoveSpeed { get; set; }
    public ushort AttackSpeed { get; set; }
    public ushort CastSpeed { get; set; }
    public short HitRecovery { get; set; }
    public short JumpPower { get; set; }
    public uint Weight { get; set; }
    public byte CharacterWeight { get; set; } = 100;

    public CharacterStats Clone() => (CharacterStats)MemberwiseClone();
}

public struct CharacterSkill
{
    public byte Tree;
    public byte Slot;
    public byte SkillId;
    public byte Level;

    public CharacterSkill(byte tree = 0, byte slot = 0, byte skillId = 0, byte level = 0)
    {
        Tree = tree;
        Slot = slot;
        SkillId = skillId;
        Level = level;
    }
}

public struct CharacterQuest
{
    public ushort Id;
    public uint Progress;

    public CharacterQuest(ushort id = 0, uint progress = 1)
    {
        Id = id;
        Progress = progress;
    }
}

public sealed class CharacterItem
{
    public byte Space { get; set; }
    public uint SlotIndex { get; set; }
    public uint ItemKey { get; set; }
    public uint ItemCount { get; set; } = 1;
    public uint Durability { get; set; }
    public uint EnhanceType { get; set; }
    public uint EnhanceValue { get; set; }
    public bool Sealed { get; set; }
    public byte ItemAttr { get; set; }
    public long ExpiresAt { get; set; }
    public uint CreatureUid { get; set; }
    public uint EnchantCard { get; set; }
    public bool CreatureAlive { get; set; }
    public string CreatureName { get; set; } = string.Empty;
    public long QualitySeed { get; set; } = -1;
    public byte[] AvatarSockets { get; set; } = new byte[30];

    public CharacterItem Clone()
    {
        var copy = (CharacterItem)MemberwiseClone();
        copy.AvatarSockets = (byte[])AvatarSockets.Clone();
        return copy;
    }

    public static uint ItemAdditionalInfo(CharacterItem item)
    {
        if (item.ItemKey == 0 || item.ItemKey == uint.MaxValue)
            return item.ItemCount;
        if (item.CreatureUid != 0)
            return item.CreatureUid;
        return item.QualitySeed >= 0 ? (uint)item.QualitySeed : item.ItemCount;
    }
}

public struct ItemLockState
{
    public byte Space;
    public byte State;
    public ushort Slot;
    public uint Remaining;
}

public sealed class QuestItemGrant
{
    public CharacterItem Item { get; set; } = new();
    public uint Begin { get; set; }
    public uint End { get; set; }
    public uint StackLimit { get; set; } = 1;
    public bool Stackable { get; set; }
    public uint ExtraStackBegin { get; set; } = 1;
    public uint ExtraStackEnd { get; set; }

    public QuestItemGrant Clone()
    {
        var copy = (QuestItemGrant)MemberwiseClone();
        copy.Item = Item.Clone();
        return copy;
    }
}

public sealed class QuestCareerChange
{
    public long AccountId { get; set; }
    public byte Job { get; set; }
    public byte PreviousGrow { get; set; }
    public byte TargetGrow { get; set; }
    public byte RewardType { get; set; } = 1;
    public byte PreviousAwakening { get; set; }
    public uint InitialEndurance { get; set; }
    public List<CharacterSkill> Skills { get; set; } = [];
}

public struct EquipmentEligibility
{
    public uint ItemKey;
    public ushort Slot;
    public ushort MinimumLevel;
    public ushort Allowance;
}

public struct ItemPlacement
{
    public byte OldSpace;
    public byte NewSpace;
    public uint OldSlot;
    public uint NewSlot;
}

/// <summary>s233 降级卸装请求：把穿戴栏（space 3）指定槽位里的物品放回目标容器 [SlotBegin..SlotEnd] 的第一个空槽。</summary>
public struct UnequipGearRequest
{
    public ushort EquipSlot;
    public uint ItemKey;
    public byte TargetSpace;
    public ushort SlotBegin;
    public ushort SlotEnd;
}

/// <summary>s233 降级卸装结果：穿戴栏旧槽位 → 目标容器新槽位。</summary>
public struct UnequipGearMove
{
    public ushort FromSlot;
    public uint ItemKey;
    public byte ToSpace;
    public ushort ToSlot;
}

public struct EntryItemCost
{
    public uint Item;
    public uint Count;
    public bool Consume;
    public uint PreferredItem;
    public uint PreferredCount;
    public bool PreferredConsume;

    public EntryItemCost()
    {
        Item = 0;
        Count = 0;
        Consume = true;
        PreferredItem = 0;
        PreferredCount = 0;
        PreferredConsume = true;
    }
}

public sealed class DungeonEntryCharge
{
    public bool VillageRevenge { get; set; }
    public byte DimensionGroup { get; set; }
    public byte DailyEntryLimit { get; set; }
    public long Account { get; set; }
    public long Character { get; set; }
    public List<EntryItemCost> Costs { get; set; } = [];
    public bool UsesFatigue { get; set; } = true;
    public ushort Used { get; set; }
    public ushort PreviousUsed { get; set; }
    public ushort Remaining { get; set; }
    public ushort Maximum { get; set; }
    public List<CharacterItem> Changed { get; set; } = [];
}

public struct GuildSkillLevel
{
    public byte Id;
    public byte Level;

    public GuildSkillLevel(byte id = 0, byte level = 0)
    {
        Id = id;
        Level = level;
    }
}

public struct GuildSkillPurchase
{
    public byte Id;
    public byte Previous;
    public byte Maximum;
    public ushort RequiredLevel;
    public ushort Points;
    public uint Gold;
}

public struct GuildLevelCost
{
    public uint Experience;
    public uint Gold;
}

public sealed class GuildMemberChange
{
    public uint Guild { get; set; }
    public long Target { get; set; }
    public byte Grade { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public string GuildName { get; set; } = string.Empty;
    public List<long> Members { get; set; } = [];
}

public sealed class GuildRosterMember
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Memo { get; set; } = string.Empty;
    public ushort Level { get; set; }
    public byte Job { get; set; }
    public byte Grow { get; set; }
    public byte Grade { get; set; }
}

public sealed class GuildState
{
    public List<GuildSkillLevel> Skills { get; set; } = [];
    public uint Id { get; set; }
    public uint Experience { get; set; }
    public uint Funds { get; set; }
    public uint Points { get; set; }
    public long Master { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public ushort Members { get; set; }
    public ushort SkillPoints { get; set; }
    public byte Level { get; set; }
    public byte Rank { get; set; }
    public byte ViceMasters { get; set; }
    public byte MemberGrade { get; set; }
}

public sealed class GuildRoster
{
    public uint Id { get; set; }
    public uint Points { get; set; }
    public string Name { get; set; } = string.Empty;
    public List<GuildRosterMember> Members { get; set; } = [];
}

public sealed class FriendEntry
{
    public long CharacterId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ushort Level { get; set; }
    public byte Job { get; set; }
    public byte Grow { get; set; }
    public bool BlocksOwner { get; set; }
}

public sealed class CreatureRecord
{
    public uint Uid { get; set; }
    public uint ItemKey { get; set; }
    public uint Experience { get; set; }
    public byte Level { get; set; }
    public double Stomach { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool NoCharge { get; set; }
}

public sealed class CharacterRecord
{
    public long VillageSiegeGhostUntil { get; set; }
    public uint[] AvatarLooks { get; set; } = new uint[9];
    public uint GuildId { get; set; }
    public byte GuildLevel { get; set; }
    public string GuildName { get; set; } = string.Empty;
    public byte[] DimensionRemaining { get; set; } = new byte[3];
    public byte RevengeRemaining { get; set; }
    public long CharacterId { get; set; }
    public ushort Slot { get; set; }
    public string Name { get; set; } = string.Empty;
    public byte Job { get; set; }
    public byte GrowType { get; set; }
    public byte AwakeningType { get; set; }
    public byte ExpertJob { get; set; }
    public uint ExpertExperience { get; set; }
    public uint ExpertRevision { get; set; }
    public uint ExpertMachineLevel { get; set; } = 1;
    public uint ExpertEndurance { get; set; }
    public byte ExpertGiveupCount { get; set; }
    public byte Level { get; set; } = 1;
    public uint Exp { get; set; }
    public uint Gold { get; set; }
    public bool BlackDiamond { get; set; }
    /// <summary>是否持有生效中的旧版三契约（account_premiums service_id 9/10/11）：premiumlist [inventory limit] 50 → 负重上限 +50%。</summary>
    public bool InventoryLimitPremium { get; set; }
    public bool PrivateStoreEnabled { get; set; }
    public uint BlacklistPoints { get; set; }
    public uint CofPoints { get; set; }
    public uint RevivalCoins { get; set; }
    public uint WinPoints { get; set; }
    public uint PvpExperience { get; set; }
    public uint PvpWins { get; set; }
    public uint PvpLosses { get; set; }
    public uint PvpDraws { get; set; }
    public byte PvpGrade { get; set; }
    public byte Town { get; set; } = 1;
    public byte Area { get; set; } = 1;
    public ushort X { get; set; } = 474;
    public ushort Y { get; set; } = 336;
    public byte Direction { get; set; } = 5;
    public CharacterStats Stats { get; set; } = new();
    public ushort Fatigue { get; set; } = 156;
    public ushort MaxFatigue { get; set; } = 156;
    public ushort UsedFatigue { get; set; }
    public ushort CumulativeFatigue { get; set; }
    public ushort FatigueBuff { get; set; }
    public long FatigueDay { get; set; }
    public byte DisguiseType { get; set; }
    public ushort DisguiseTargetId { get; set; }
    public long DisguiseExpiresAt { get; set; }
    public ushort[] SkillPoints { get; set; } = new ushort[2];
    public byte SkillStyle { get; set; } = byte.MaxValue;
    public List<CharacterSkill> Skills { get; set; } = [];
    public List<GuildSkillLevel> GuildSkills { get; set; } = [];
    public List<CharacterQuest> Quests { get; set; } = [];
    public List<byte> CompletedModules { get; set; } = [];
    public ushort Emotion { get; set; }
    public byte Stamina { get; set; } = 100;
    public long StaminaUpdatedAt { get; set; }
    public bool TutorialCompleted { get; set; } = true;

    public CharacterRecord Clone()
    {
        var copy = (CharacterRecord)MemberwiseClone();
        copy.AvatarLooks = (uint[])AvatarLooks.Clone();
        copy.DimensionRemaining = (byte[])DimensionRemaining.Clone();
        copy.Stats = Stats.Clone();
        copy.SkillPoints = (ushort[])SkillPoints.Clone();
        copy.Skills = [.. Skills];
        copy.GuildSkills = [.. GuildSkills];
        copy.Quests = [.. Quests];
        copy.CompletedModules = [.. CompletedModules];
        return copy;
    }
}

public sealed class DungeonMonsterDefinition
{
    public ushort TemplateId { get; set; }
    public ushort Level { get; set; }
    public bool IsBoss { get; set; }
    public bool DummyBoss { get; set; }
    public byte Kind { get; set; }
    public bool RelativeLevel { get; set; } = true;
    public int LevelParameter { get; set; }
    public int Z { get; set; }
    public byte RandomDropCount { get; set; } = 1;
    public byte SpecificDropCount { get; set; } = 1;
    public short SpecialObjectIndex { get; set; } = -1;
    public byte State { get; set; }
    public ushort HellWave { get; set; }
    public ushort HellGroup { get; set; }
    public ushort HellExperience { get; set; } = 1;
    public uint PlacementIndex { get; set; } = uint.MaxValue;
    public ushort Camp { get; set; } = 100;
    public int X { get; set; }
    public int Y { get; set; }
    public byte CountMode { get; set; }
    public List<uint> ChampionFeatures { get; set; } = [];

    public DungeonMonsterDefinition Clone()
    {
        var copy = (DungeonMonsterDefinition)MemberwiseClone();
        copy.ChampionFeatures = [.. ChampionFeatures];
        return copy;
    }
}

public struct TutorialRewardEntry
{
    public uint TutorialIndex;
    public uint ItemId;
    public uint Count;
}

public struct QuestRoomOverride
{
    public ushort Map;
    public ushort Quest;
    public byte X;
    public byte Y;
}

public sealed class BossHuntCondition
{
    public ushort Monster { get; set; }
    public uint Required { get; set; }
    public uint Killed { get; set; }
    public List<(byte X, byte Y)> Rooms { get; set; } = [];
}

public sealed class TutorialDungeonDefinition
{
    public byte MazeIndex { get; set; }
    public string MazeScript { get; set; } = string.Empty;
    public bool Valid { get; set; }
    public float ExperienceWeight { get; set; } = 1.0f;
    public byte BasisLevel { get; set; }
    public ushort DungeonId { get; set; }
    public ushort MapId { get; set; }
    public byte StartX { get; set; }
    public byte StartY { get; set; }
    public byte BossX { get; set; }
    public byte BossY { get; set; }
    public byte HellDifficulty { get; set; }
    public bool HellEnabled { get; set; }
    public bool Reload { get; set; }
    public List<DungeonMonsterDefinition> Monsters { get; set; } = [];

    public TutorialDungeonDefinition Clone()
    {
        var copy = (TutorialDungeonDefinition)MemberwiseClone();
        copy.Monsters = Monsters.Select(m => m.Clone()).ToList();
        return copy;
    }
}

public sealed partial class AccountTrade
{
    public long AccountId { get; set; }
    public uint CeraCost { get; set; }
    public uint CeraCredit { get; set; }
    public uint WinPointsCost { get; set; }
    public uint RevivalCredit { get; set; }
    public uint CeraBalance { get; set; }
    public uint WinPointsBalance { get; set; }
    public uint RevivalBalance { get; set; }
    public bool RequireEmptyRevival { get; set; }
    public bool UnlockSkillStyle { get; set; }
    public bool CommitLetheSkillDecision { get; set; }
    public bool LetheSnapshotCreated { get; set; }
    public bool RequireGm { get; set; }
    public uint LimitGroup { get; set; }
    public ushort CargoIncrease { get; set; }
    public ushort CargoTargetCapacity { get; set; }
    public ushort CargoRequiredCapacity { get; set; }
    public ushort CargoCapacity { get; set; }
    public TradeFundsFailure FundsFailure { get; set; } = TradeFundsFailure.None;
    public bool MaterialShortage { get; set; }
    public byte ConsumeGmEffect { get; set; }
    public int TutorialModule { get; set; } = -1;
    public bool TutorialAlreadyCompleted { get; set; }
}
