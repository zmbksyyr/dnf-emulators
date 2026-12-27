#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110MineBattleR33(PvfGameContent live,PvfAdventureTemplates templates,Cn110MineWeekStoreR33 store,TimeSpan offset)
{
    public sealed record Run(Cn110MineWeekStoreR33.Entry Entry,uint Bag);
    public sealed record Stage(int Dungeon,uint Bag);
    public Cn110MineWeekStoreR33 Store => store;
    private readonly Lazy<Stage[][]> presets = new(()=>Read(live));
    private readonly Dictionary<int,QuestAdventureProfile> profiles=new();

    public static (int Tier,bool Start)? Parse(byte[] title)
    {
        var text=title.AsSpan();
        if (text.Length==10 && text[..9].SequenceEqual("#mine go "u8) && text[9] is >=49 and <=51)
            return (text[9]-48,true);
        if (text.Length==12 && text[..11].SequenceEqual("#mine view "u8) && text[11] is >=49 and <=51)
            return (text[11]-48,false);
        return null;
    }

    public static int Week(DateTimeOffset now,TimeSpan offset)
    {
        var date=DateOnly.FromDateTime(now.ToOffset(offset).AddHours(-6).Date);
        return date.DayNumber-((int)date.DayOfWeek+3)%7;
    }
    public int CurrentWeek(DateTimeOffset now)=>Week(now,offset);
    public int PresetIndex(int week)
    {
        var choices = presets.Value;
        return Math.Abs(week / 7) % choices.Length;
    }
    public Stage Route(int tier,int cleared,int week)
    {
        if (tier is <1 or >3 || cleared is <0 or >3 || week<0) throw new ArgumentOutOfRangeException();
        var choices=presets.Value;
        return choices[(week/7)%choices.Length][(tier-1)*4+cleared];
    }
    private static Stage[][] Read(PvfGameContent live)
    {
        const string root="contents/2025/bleedingmine/etc/";
        var rules=live.Source.ReadCompiledTable(root+"bleedingmine.ctp");
        var rewards=live.Source.ReadCompiledTable(root+"bleedingminerewardscript.ctp");
        var nodes=rules.Records.ToLookup(r=>r.Parent);
        static int Int(PvfCompiledCell c)=>c.Number is double n && n>=0 && n<=int.MaxValue && n==Math.Truncate(n)
            ? (int)n : throw new InvalidDataException("矿区资源数值无效。");
        int Field(int parent,string name)=>Int(nodes[parent].Single(r=>r.Name==name).Cells.Single());
        var bags=rewards.Named("[dungeon clear reward]").Single().Cells.Chunk(2).ToDictionary(
            pair=>Int(pair[0]),pair=>pair.Length==2 ? Int(pair[1]) : throw new InvalidDataException("矿区奖袋目录不完整。"));
        if (bags.Count!=12 || !Enumerable.Range(0,12).All(i=>bags.TryGetValue(i,out int item) &&
            item>0 && live.Documents.Index("stackable").ContainsKey(item))) throw new InvalidDataException("矿区奖袋未登记。");
        var result=new List<Stage[]>();
        foreach (var preset in rules.Named("[bleeding mine dungeon preset data]").OrderBy(r=>Field(r.Index,"[index]")))
        {
            if (Field(preset.Index,"[index]")!=result.Count) throw new InvalidDataException("矿区预设序号不连续。");
            var stages=new Stage[12];
            foreach(var data in nodes[preset.Index].Where(r=>r.Name=="[data]"))
            {
                int tier=nodes[data.Index].Single(r=>r.Name=="[difficulty]").Cells.Single().Text switch {
                    "easy"=>0,"medium"=>1,"hard"=>2,_=>throw new InvalidDataException("未知矿区档位。")
                };
                int seq=Field(data.Index,"[sequence]"), id=Field(data.Index,"[dungeon index]");
                if (seq>3 || stages[tier*4+seq]!=null || !live.Documents.Index("dungeon").ContainsKey(id))
                    throw new InvalidDataException("矿区关卡缺失或重复。");
                stages[tier*4+seq]=new(id,(uint)bags[tier*4+seq]);
            }
            if (stages.Any(s=>s==null) || stages.Select(s=>s.Dungeon).Distinct().Count()!=12)
                throw new InvalidDataException("矿区四关路线不完整。");
            result.Add(stages);
        }
        if (result.Count<2) throw new InvalidDataException("矿区周轮换表不完整。");
        return result.ToArray();
    }

    public QuestAdventureProfile Profile(int dungeon)
    {
        lock(profiles)
        {
            if (!profiles.TryGetValue(dungeon,out var profile))
            {
                var built=new PvfAdventureBuilder(live,templates).BuildLegacyRaid(dungeon,0,0,templates.Ordinary).Profile;
                if (!built.UsesGraph || built.Rooms.Length==0 || !built.Rooms[^1].Map.Records.Any(r=>
                    !built.Rooms[^1].NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
                    throw new InvalidDataException("本关首领房缺少可核验的通关目标。");
                profile=built with {NoFatigue=true,DisableExperience=true,DisableDrop=true,DisableCardReward=true,
                    NoClearGold=true,Experience=0};
                profiles.Add(dungeon,profile);
            }
            return profile;
        }
    }
}
