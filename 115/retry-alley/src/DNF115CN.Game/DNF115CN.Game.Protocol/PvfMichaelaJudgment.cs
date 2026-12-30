#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Judgment has its own scripts; the normal/hard flag cannot authorize it.</summary>
public sealed record PvfMichaelaJudgment(int MaxChains, int JudgmentDungeon, int SharedHpIndex,
    PvfMichaelaJudgment.Actor Apostle, PvfMichaelaJudgment.Actor Inner, PvfMichaelaJudgment.Actor Truth,
    PvfMichaelaJudgment.Actor LastShow, string ScriptSha, string ObjectsSha, string BuffSha)
{
    public sealed record Clock(int Kind,int Key,int Seconds);
    public sealed record TruthRules(Clock Removal,Clock Show,int[] Converge,int Initial,int Maximum,int PerSecond,int SkipHp,int SkipGauge,int Clamp,int Retreat);
    public required TruthRules Terminal { get; init; }
    public const string Mode = "heroes";
    public const byte Slot = 4;
    public const int ChannelType = 121;
    public sealed record Actor(int Index, string Type, string Symbol, int Location, int Dungeon, int? Boss, int Hp, int[] Locks);

    // [SERVER_POLICY] 56.2.17.0 has a distinct heroes (审判) script. Use an explicit local selector in the
    // existing six-option record. This is not a claim that the native mode-selection UI sends this byte.
    public static string Select(ReadOnlySpan<byte> options)
    {
        if (options.Length != 6) throw new InvalidDataException("Invalid Michaela option count");
        if (options[4] == Slot)
        {
            if (options[0] != 0 || options[1] != 0 || options[2] != 0)
                throw new InvalidDataException("Incompatible Michaela mode options");
            return Mode;
        }
        if (options[4] != 0) throw new InvalidDataException("Unauthored Michaela mode");
        return options[1] == 0 ? "normal" : "hard";
    }
}

public sealed partial class PvfMichaelaRaid
{
    private PvfModernRaidCatalog.Phase Judgment(Func<string, PvfCompiledTable> read, string sharedInputs,
        IReadOnlyDictionary<(string Main, string Sub), (int Kind, int Key)> timerIds)
    {
        const string prefix = PvfMichaelaCatalog.Root + "michaelaraid.heroes";
        var script = Owned(read, prefix + ".ctp");
        var objects = Owned(read, prefix + ".object.ctp");
        var buffs = Owned(read, prefix + ".buff.ctp");
        var phase = Child(script, -1, "[PHASE]");
        var dungeonRows = Child(script, phase.Index, "[DUNGEONS]");
        var dungeons = Children(script, dungeonRows.Index, "[DUNGEON INFO]").Select(r => new PvfModernRaidCatalog.Dungeon(
            Positive(Scalar(script, r.Index, "[INDEX]")), OptText(OptChild(script, r.Index, "[TYPE]")), "hide",
            OptScalar(script, r.Index, "[PARTY MAX]") ?? 0, OptScalar(script, r.Index, "[MEMBER RETRY TIME]"),
            OptScalar(script, r.Index, "[RETRY TIME GROUP]"), null, null)).ToArray();
        var locationRows = Children(script, Child(script, phase.Index, "[LOCATIONS]").Index, "[LOCATION INFO]");
        var locations = locationRows.Where(r => OptChild(script, r.Index, "[DUMMY]") == null).Select(r => BuildLocation(script, r)).ToArray();
        var virtualSlots = locationRows.Where(r => OptChild(script, r.Index, "[DUMMY]") != null)
            .Select(r => Scalar(script, r.Index, "[LOCATION INDEX]")).ToHashSet();
        if (!virtualSlots.SetEquals(new[]{100,300}) || !locations.Any(l => l.Index == 1 && l.DungeonIndex == HomeDungeon) ||
            !locations.Any(l => l.Index == 2 && l.DungeonIndex == FieldDungeon) || dungeons.DistinctBy(d=>d.Index).Count() != dungeons.Length ||
            locations.DistinctBy(l=>l.Index).Count() != locations.Length) throw Bad("Inconsistent Judgment location table");
        var triggers = Children(script, phase.Index, "[TRIGGER]");
        var behaviors = Children(script, phase.Index, "[BEHAVIOR]");
        if (triggers.Length == 0 || triggers.Length != behaviors.Length) throw Bad("Judgment rule count mismatch");
        var rules = triggers.Select((row,i) => new PvfModernRaidCatalog.Rule(Sections(script, row, timerIds),
            Sections(script, behaviors[i], timerIds))).ToArray();
        var rows = Children(objects, Child(objects, -1, "[OBJECTS]").Index, "[OBJECT]")
            .ToDictionary(row => Scalar(objects, row.Index, "[INDEX]"));
        var presets = Children(objects, Child(objects, -1, "[OBJECT PRESETS WITH LOCATION]").Index, "[OBJECT PRESET]")
            .ToDictionary(row => Scalar(objects, row.Index, "[INDEX]"), row => Child(objects, row.Index, "[OBJECT LOCATION]").Cells);
        PvfMichaelaJudgment.Actor Actor(int index, int preset, int expectedSlot, string type)
        {
            var row = rows[index];
            var cells = presets[preset];
            if (cells.Length != (preset == 10 ? 4 : 2) || OptText(Child(objects, row.Index, "[TYPE]")) != type ||
                !cells.Chunk(2).Any(pair => pair[0].Text == type && Integer(pair[1]) == expectedSlot)) throw Bad("Invalid Judgment actor preset");
            int dungeon = Scalar(objects, row.Index, "[DUNGEON INDEX]");
            if (!dungeons.Any(d => d.Index == dungeon)) throw Bad("Unbound Judgment dungeon");
            var locks = OptChild(objects,row.Index,"[HP LOCK]")?.Cells.Select(Integer).OrderDescending().ToArray() ?? Array.Empty<int>();
            int hp=Positive(Scalar(objects,row.Index,"[STATIC HP]"));
            if (locks.Any(v=>v<=0 || v>=hp) || locks.Distinct().Count()!=locks.Length ||
                (index==601 && !locks.SequenceEqual(new[]{5000,1000})) || (index==701 && !locks.SequenceEqual(new[]{100})))
                throw Bad("Invalid Judgment HP gate");
            return new(index, type.ToLowerInvariant(), Label(OptText(Child(objects, row.Index, "[STATE SYMBOL]"))!),
                expectedSlot, dungeon, OptScalar(objects, row.Index, "[BOSS INDEX]"), hp, locks);
        }
        var chain = Children(buffs, Child(buffs, -1, "[RAID BUFF]").Index, "[BUFF INFO]")
            .Single(r => OptText(Child(buffs, r.Index, "[TYPE]")) == "chains_of_precepts");
        var boss=rows[701];
        var remove=Child(objects,boss.Index,"[PENDING REMOVE TIMER]");
        var pending=Sections(objects,remove,timerIds).Single();
        if (pending.Name!="set timer" || pending.Integers is not [int kind,int key,3] ||
            !timerIds.TryGetValue(("[TIMER : OBJECT PENDING REMOVE]","[2P_TRUTH_PIERCER]"),out var pendingId) || pendingId!=(kind,key) ||
            !timerIds.TryGetValue(("[TIMER : LAST SHOW]","[DEFAULT]"),out var last) ||
            rules.SelectMany(x=>x.Behavior).Count(x=>x.Name=="set timer" && x.Integers.SequenceEqual(new[]{last.Kind,last.Key,14}))!=1)
            throw Bad("Invalid Judgment terminal timers");
        var truth=Child(objects,boss.Index,"[TRUTH]");
        var converge=Child(objects,boss.Index,"[CONVERGE]");
        int[] times=new[]{"LOADING","BATTLE","COMPILE","SHOW","GROGGY","SECOND BATTLE","END"}.Select(name=>{
            var cells=Child(objects,converge.Index,"["+name+" TIMER]").Cells;
            if(cells.Length!=3 || cells[0].Text!="[TIMER : MICHAELA CONVERGE]" || cells[1].Text!="["+name+"]") throw Bad("Invalid Judgment converge clock");
            return NonNegative(Integer(cells[2]));
        }).ToArray();
        var summon=Child(objects,Child(objects,boss.Index,"[SUMMON EFFECT]").Index,"[SUCCESS]").Cells;
        var leave=Child(objects,Child(objects,boss.Index,"[GIVE UP PARTY EFFECT]").Index,"[SUCCESS]").Cells;
        if(summon.Length!=17 || summon[6].Text!="[TRUTH GAUGE]" || summon[11].Text!="[MAX TRUTH GAUGE]" || summon[15].Text!="CLAMP FAIL GAUGE" ||
            leave.Length!=3 || leave[1].Text!="DEC FAIL GAUGE" || !times.SequenceEqual(new[]{5,125,5,15,10,0,0})) throw Bad("Unrecognized Judgment effects");
        var clocks=new PvfMichaelaJudgment.TruthRules(new(kind,key,3),new(last.Kind,last.Key,14),times,Integer(summon[8]),Positive(Integer(summon[13])),
            Positive(Scalar(objects,truth.Index,"[INC VALUE PER SEC]")),Positive(Scalar(objects,truth.Index,"[PROGRESS SKIP STATIC HP]")),
            Positive(Scalar(objects,truth.Index,"[PROGRESS SKIP TRUTH GAUGE]")),Positive(Integer(summon[16])),Positive(Integer(leave[2])));
        if (clocks is not {Initial:-7,Maximum:200,PerSecond:1,SkipHp:3500,SkipGauge:200,Clamp:4500000,Retreat:300000}) throw Bad("Unexpected Judgment truth rules");
        var data = new PvfMichaelaJudgment(Positive(Scalar(buffs, chain.Index, "[MAX STACK]")),
            Scalar(objects, rows[601].Index, "[JUDGMENT DUNGEON INDEX]"), Scalar(objects, rows[606].Index, "[SHARE HP INFO OBJECT]"),
            Actor(601,10,2,"1P_APOSTLE_MICHAELA"), Actor(606,10,100,"1P_INNER_MICHAELA"),
            Actor(701,20,2,"2P_TRUTH_PIERCER"), Actor(801,30,300,"5P_LAST_SHOW"), script.Sha256, objects.Sha256, buffs.Sha256){Terminal=clocks};
        if (!dungeons.Any(d => d.Index == data.JudgmentDungeon) || data.SharedHpIndex != data.Apostle.Index ||
            data.Apostle.Hp != data.Inner.Hp || data.MaxChains != 3) throw Bad("Incoherent Judgment opening rules");
        string hash = Hash(sharedInputs, data.ScriptSha, data.ObjectsSha, data.BuffSha, "heroes-terminal-v4");
        return new PvfModernRaidCatalog.Phase(1, OptText(Child(script,phase.Index,"[PHASE NAME]")),
            NonNegative(Scalar(script,phase.Index,"[PHASE COIN LIMIT]")), NonNegative(Scalar(script,phase.Index,"[MINIMAL DUNGEON CLEAR COUNT]")),
            dungeons,rules,locations,hash){RaidId=RaidId,Judgment=data};
    }
}
