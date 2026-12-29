using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public int WatcherGauge {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort PcRoomFatigueBonus {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort FatigueUsedAboveLimit {get;init;}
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
    [property:JsonConverter(typeof(ClearedQuestConverter))]
    ImmutableDictionary<ushort,byte> Cleared)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DailyDay {get;init;}
    public static LocalQuestState Empty { get; }=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty,
        ImmutableDictionary<ushort,byte>.Empty);
}

// A kill changes XP and sometimes active objectives. Keep only the encoding
// of the exact immutable cleared set, using the existing profile contracts.
internal sealed class ClearedQuestConverter:JsonConverter<ImmutableDictionary<ushort,byte>>
{
    private readonly ConditionalWeakTable<ImmutableDictionary<ushort,byte>,byte[]> _encoded=new();
    public override ImmutableDictionary<ushort,byte> Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
        =>JsonSerializer.Deserialize<ImmutableDictionary<ushort,byte>>(ref reader,options)!;
    public override void Write(Utf8JsonWriter writer,ImmutableDictionary<ushort,byte> value,JsonSerializerOptions options)
    {
        if(!ReferenceEquals(options,JsonSerializerOptions.Default)||value.IsEmpty)
        {
            JsonSerializer.Serialize(writer,value,options);
            return;
        }
        // The converter belongs to this property only. A dictionary serialized
        // on its own uses the framework writer, also for equal-size replacements.
        var json=_encoded.GetValue(value,static rows=>JsonSerializer.SerializeToUtf8Bytes(rows));
        writer.WriteRawValue(json,skipInputValidation:true);
    }
}
