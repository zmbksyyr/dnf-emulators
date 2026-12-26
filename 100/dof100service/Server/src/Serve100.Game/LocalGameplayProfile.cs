using System.Collections.Immutable;

namespace Serve100.Game;

// One durable value on LocalCharacter; this is not a second session owner.
public sealed partial record LocalGameplayProfile(ImmutableArray<LocalLearnedSkill> Skills,
    LocalProgressionState Progression, LocalQuestState Quests, bool Initialized=false)
{
    public static LocalGameplayProfile Empty { get; }=new([],LocalProgressionState.Empty,LocalQuestState.Empty);
    public byte ClassReplacementCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTutorialProgress? Tutorial {get;init;}
}
public sealed record LocalLearnedSkill(ushort Id,byte Level,ushort Slot);
// Experience is the durable lifetime counter used by receipts and account rewards.
// Character bars and proficiency are derived together by LocalExperienceBalance.
public sealed record LocalProgressionState(ulong Experience,ushort Sp,ushort Tp,byte GrowType,
    ushort Fatigue,ushort FatigueLimit,long FatigueDay,uint Hp,uint Mp)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LuckPoints {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LuckPlayMinutes {get;init;}
    public static LocalProgressionState Empty { get; }=new(0,0,0,0,156,156,0,0,0);
}
public sealed record LocalActiveQuest(string ObjectiveHash,ImmutableArray<uint> Remaining,
    ImmutableHashSet<string> Receipts,ushort? Answer=null,bool NpcMet=false,uint UsedItemCount=0)
{
    // 只属于本次接取。放弃或交付即移除，不篡改原始计数和剧情凭据。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool GmReady {get;init;}
}
public sealed record LocalQuestState(ImmutableDictionary<ushort,LocalActiveQuest> Active,
    ImmutableDictionary<ushort,byte> Cleared)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyDay {get;init;}
    public static LocalQuestState Empty { get; }=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,
        ImmutableDictionary<ushort,byte>.Empty);
}
