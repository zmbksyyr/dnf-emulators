using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalSkillBuild(ImmutableArray<LocalLearnedSkill> Skills,ushort Sp,ushort Tp)
{
    // 普通技能页的 C1904 开关。旧档当前页仍从 Gameplay.SkillSwitches 读取。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<ushort,bool>? SkillSwitches {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<byte>? CommandLocks {get;init;}
    // 决斗场独立预算。0 表示这页还是从普通技能复制来的旧存档，下次进决斗频道时重置。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort SpBudget {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<byte,ImmutableArray<LocalComboGroup>>? ComboChains {get;init;}
}

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalSkillBuild? DuelSkills { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<byte>? CommandLocks {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<ushort,ImmutableArray<byte>>? SkillCommands {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<ushort,bool>? SkillSwitches {get;init;}
}

public sealed record LocalSkillCommandUpdate(ushort Id,ImmutableArray<byte> Keys);

public static class LocalSkillCommands
{
    public const int MaximumEntries=64,MaximumKeys=8;
    public static void Validate(ImmutableDictionary<ushort,ImmutableArray<byte>>? commands)
    {
        if(commands is not {} map)return;
        if(map.Count>MaximumEntries||map.Any(pair=>pair.Key==0||pair.Value.IsDefault
            ||pair.Value.Length>MaximumKeys))throw new InvalidDataException("Invalid skill command configuration");
    }
    // The native save carries the complete desired command list: an empty list
    // clears every custom command, a row with an empty key sequence removes that
    // skill, and duplicate skill rows are rejected. The committed profile is the
    // normalized list, so the ACK, JSON profile and login N19 projection agree.
    public static LocalGameplayProfile Save(LocalGameplayProfile profile,IReadOnlyList<LocalSkillCommandUpdate> entries)
    {
        Validate(profile.SkillCommands);
        if(!profile.Initialized)throw new LocalSkillRuleException("Skill profile is not initialized",7);
        if(entries.Count>MaximumEntries)
            throw new LocalSkillRuleException("Skill command list exceeds its native bound",7);
        if(entries.Select(entry=>entry.Id).Distinct().Count()!=entries.Count)
            throw new LocalSkillRuleException("Skill command list contains duplicate skills",7);
        var learned=profile.Skills.Select(skill=>skill.Id).ToHashSet();
        var map=ImmutableDictionary.CreateBuilder<ushort,ImmutableArray<byte>>();
        foreach(var entry in entries)
        {
            if(entry.Id==0||!learned.Contains(entry.Id))
                throw new LocalSkillRuleException("Skill command requires a learned skill",7);
            if(entry.Keys.IsDefault||entry.Keys.Length>MaximumKeys)
                throw new LocalSkillRuleException("Skill command sequence exceeds its native width",7);
            if(entry.Keys.Length==0)continue;
            map[entry.Id]=entry.Keys;
        }
        var next=map.ToImmutable();
        var before=profile.SkillCommands??ImmutableDictionary<ushort,ImmutableArray<byte>>.Empty;
        bool same=before.Count==next.Count&&next.All(pair=>before.TryGetValue(pair.Key,out var keys)&&keys.SequenceEqual(pair.Value));
        return same?profile:profile with {SkillCommands=next};
    }
}
public static class LocalSkillBuilds
{
    public static bool IsDuel(LocalChannelState? channel)=>channel?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;
    public static LocalSkillBuild Capture(LocalGameplayProfile profile)=>new(profile.Skills,profile.Progression.Sp,profile.Progression.Tp)
        {CommandLocks=profile.CommandLocks,ComboChains=profile.ComboChains};
    public static void Validate(LocalGameplayProfile profile)
    {
        // Historical uninitialized gameplay JSON has no progression yet. Reading
        // it must not invent progress or prevent the database upgrade from reopening.
        if(profile.Progression is {} progression)LocalDungeonLuckRules.Validate(progression);
        else if(profile.Initialized)throw new InvalidDataException("Initialized gameplay profile is missing progression");
        LocalSkillCommandLocks.Validate(profile.CommandLocks);
        LocalSkillCommands.Validate(profile.SkillCommands);
        static bool Invalid(ImmutableDictionary<ushort,bool>? switches)=>switches!=null&&(switches.Count>5||switches.ContainsKey(0));
        if(Invalid(profile.SkillSwitches)||Invalid(profile.SkillStyles?.Other.SkillSwitches))
            throw new InvalidDataException("Invalid skill switches");
        if(profile.DuelSkills is {} duel){LocalSkillsRules.Validate(duel.Skills);LocalSkillCommandLocks.Validate(duel.CommandLocks);}
    }
    // PVF etc/pvpskillpoint.etc：决斗场固定 10770 SP，与普通技能、升级和任务得到的 SP 无关。
    public const ushort DuelSpBudget=LocalDuelTrainingSkillRules.Budget;
    public static LocalGameplayProfile InitializeDuel(byte job,byte level,LocalGameplayProfile profile,ILocalSkillCatalog catalog)
    {
        Validate(profile);
        if(profile.DuelSkills is {SpBudget:DuelSpBudget})return profile;
        var clean=profile with {Skills=catalog.Initial(job),DuelSkills=null,SkillStyles=null,ComboChains=null,
            Progression=profile.Progression with {Sp=DuelSpBudget,Tp=(ushort)Math.Clamp(level-49,0,51)}};
        // 外传职业分支为 0，觉醒后只有高四位非零。
        if(clean.Progression.GrowType!=0)clean=LocalSkillsRules.Advance(job,level,clean,clean.Progression.GrowType,catalog);
        var locks=profile.DuelSkills is {} old?old.CommandLocks:profile.CommandLocks;
        return profile with {DuelSkills=Capture(clean) with {CommandLocks=locks,SpBudget=DuelSpBudget}};
    }
    // 重新计算决斗页时保留它的预算标记。
    public static LocalSkillBuild CaptureDuel(LocalSkillBuild? before,LocalGameplayProfile planned)=>
        Capture(planned) with {SpBudget=before?.SpBudget??0};
    // A temporary rule/projection value only, never published as the character's
    // ordinary build. Shared progression and quest eligibility remain current.
    public static LocalGameplayProfile ForDuel(LocalGameplayProfile profile)
    {
        var build=profile.DuelSkills??Capture(profile);
        LocalSkillsRules.Validate(build.Skills);
        // Ordinary custom command codes are owned by the ordinary skill pages; the
        // duel projection must not carry them into the duel pages or its N19 rows.
        return profile with {Skills=build.Skills,CommandLocks=build.CommandLocks,ComboChains=build.ComboChains,Progression=profile.Progression with {Sp=build.Sp,Tp=build.Tp},DuelSkills=null,SkillStyles=null,SkillCommands=null,SkillSwitches=null};
    }
    public static LocalCharacter Display(LocalCharacter character,bool duel)=>duel?character with {Gameplay=ForDuel(character.Gameplay)}:character;
    public static LocalGameplayProfile SaveDuel(LocalGameplayProfile original,LocalGameplayProfile planned)=>original with {DuelSkills=CaptureDuel(original.DuelSkills,planned)};
    public static LocalGameplayProfile ApplyProgression(LocalGameplayProfile before,LocalProgressionState next)
    {
        var duel=before.DuelSkills;
        // 升级和任务得到的 SP 只进普通技能页；决斗页只跟随 TP。
        if(duel is not null)duel=duel with {
            Tp=checked((ushort)(duel.Tp+next.Tp-before.Progression.Tp))};
        var styles=before.SkillStyles;
        if(styles is not null)styles=styles with {Other=styles.Other with {
            Sp=checked((ushort)(styles.Other.Sp+next.Sp-before.Progression.Sp)),
            Tp=checked((ushort)(styles.Other.Tp+next.Tp-before.Progression.Tp))}};
        return before with {Progression=next,DuelSkills=duel,SkillStyles=styles};
    }
}

public static class LocalSkillCommandLocks
{
    public const int Length=512;
    public static void Validate(ImmutableArray<byte>? value)
    {
        if(value is {} bytes && (bytes.IsDefault || bytes.Length!=Length))throw new InvalidDataException("Invalid native skill command lock configuration");
    }
    public static LocalGameplayProfile Save(LocalGameplayProfile profile,ImmutableArray<byte> value)
    {
        Validate(value);
        if(!profile.Initialized)throw new LocalSkillRuleException("Skill profile is not initialized",7);
        return profile.CommandLocks is {} before && before.AsSpan().SequenceEqual(value.AsSpan())?profile:profile with {CommandLocks=value};
    }
}
