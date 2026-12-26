using Serve100.Game;
using System.Collections.Immutable;
using Serve100.Infrastructure.Resources;
using System.Text;

namespace Serve100.Tests;

internal static class GraveTests
{
    internal const string World="[dungeon]\n100002473 -1\n[/dungeon]";
    internal static readonly string[] RankNames=["normal","normal","named","normal","normal","named","normal","normal","named","boss"];
    internal static readonly byte[] RankTypes=[0,0,2,0,0,2,0,0,2,3];
    internal static string Parameters
    {
        get
        {
            var text=new StringBuilder("[monster list]\n");
            for(int index=0;index<20;index++)text.Append($"{100+index} ");
            text.Append("\n[/monster list]\n[monster type by stage]\n");
            for(int index=0;index<10;index++)text.Append($"{index+1} `{RankNames[index]}` ");
            text.Append("\n[/monster type by stage]\n[dungeon index]\n100002473\n[bonus monster index]\n200\n[max stage]\n100\n"
                +"[bonus stage probability]\n1000\n[bonus stage chance]\n1\n[stage time]\n60\n[floor monster upgrade rate]\n");
            for(int floor=0;floor<100;floor++)text.Append($"{floor} {floor*120} 1 1 0 0 ");
            text.Append("\n[/floor monster upgrade rate]\n[reward coin limit]\n1500\n[stage reward]\n");
            for(int floor=1;floor<=100;floor++)text.Append($"{floor} {5000+floor} ");
            text.Append("\n[/stage reward]\n[rank reward]\n10 6001 20 6002 30 6003 40 6004 50 6005 60 6006\n[/rank reward]\n"
                +"[bonus reward]\n[default]\n7001\n[probability]\n1000 7002 7003\n[/probability]\n[/bonus reward]\n"
                +"[start stage balance value]\n10\n");
            return text.ToString();
        }
    }
    internal static uint MapId(int y)=>9001U+(uint)(11-y);
    internal static string Dungeon()
    {
        var text=new StringBuilder("[minimum required level]\n100\n[basis level]\n135\n[limit party count]\n1\n"
            +"[designate dungeon difficulty]\n2\n[coin limit]\n0\n[no fatigue]\n[disable drop item]\n[dungeon type]\n`tower of grave`\n"
            +"[maze info]\n[size]\n1 12\n[greed]\n`II\n");
        for(int row=0;row<10;row++)text.Append("KK\n");
        text.Append("CC`\n[map specification]\n");
        for(int y=11;y>=1;y--)text.Append($"`map` 0 {y} {MapId(y)} ");
        text.Append($"`boss` 0 0 {MapId(0)}\n[/map specification]\n[start map]\n0 11\n[/start map]\n[boss map]\n0 0\n[/boss map]\n");
        return text.ToString();
    }
    internal static string Map(uint map)
    {
        if(map==MapId(11))return "[map name]\n`start`\n";
        return "[monster]\n1 1 0 680 300 0 1 1 `[fixed]` `[normal]`\n[/monster]\n[map name]\n`floor`\n";
    }
    internal static IReadOnlyDictionary<long,string> MapIndex=>Enumerable.Range(0,12).ToDictionary(y=>(long)MapId(y),
        y=>$"Map/Tower_Of_Grave/{MapId(y)}.map");
    internal static readonly Lazy<LocalDungeonCatalog> Prepared=new(()=>LocalDungeonCatalog.ParseGraveResources(World,Parameters,
        _=>Dungeon(),Map,MapIndex,id=>id is >=100 and <300,id=>id==470,
        new(new(LocalGraveRules.Coins,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999,0,1,ushort.MaxValue,new string('A',64)),
            1500,[..Enumerable.Repeat(ImmutableArray.Create(3),100)],ImmutableDictionary<int,int>.Empty.Add(10,9),
            200,0,1,25,0,[],[100])));
    internal static LocalDungeonCatalog Catalog()=>Prepared.Value;
    internal static uint MonsterFor(int floor)=>100U+(uint)((floor-1)%20);
    internal static byte RankFor(int floor)=>RankTypes[(floor-1)%10];
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Grave independent floor catalog admission weekly roster clear and round trip",Resources);
        yield return("Grave tower continuous stages, receipts and death",LocalDungeonSettlementTests.GraveLifecycle);
        yield return("Grave tower weekly cap, rank mail and recovery",LocalDungeonSettlementTests.GraveWeeklyRewards);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Grave 100 floor maps monsters ranks and disabled drops prepare",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var definitions=catalog.PreparedDefinitions();
        Check.Equal(100,definitions.Length);Check.True(definitions.All(row=>row.GraveFloor>0&&row.TowerOfGrief==false));
        for(int floor=1;floor<=100;floor++)
        {
            var definition=catalog.GraveFloor(floor)!;
            Check.Equal((uint)100002473,definition.Id);Check.Equal(floor,definition.GraveFloor);
            Check.Equal((byte)100,definition.MinimumLevel);Check.Equal((byte)135,definition.BasisLevel);
            Check.Equal((byte)2,definition.Difficulty);Check.Equal((ushort)0,definition.EntryFatigueCost);
            Check.Equal((ushort)0,definition.RoomFatigueCost);
            Check.True(definition.DisableDrops&&definition.DisableExperience&&definition.DisableClearReward);
            Check.True(!definition.UsesOrdinaryRewards&&!definition.UsesOrdinaryMonsterDrops);
            int y=floor==100?0:10-(floor-1)%10;
            Check.Equal((byte)0,definition.Start.X);Check.Equal((byte)y,definition.Start.Y);
            Check.Equal((byte)0,definition.BossX);Check.Equal((byte)y,definition.BossY);
            Check.Equal(MapId(y),definition.Start.MapId);Check.Equal(12,definition.Rooms.Length);
            Check.Equal(1,definition.Start.Monsters.Length);
            Check.Equal(MonsterFor(floor),definition.Start.Monsters[0].Code);
            Check.Equal((byte)135,definition.Start.Monsters[0].Level);
            Check.Equal(RankFor(floor),definition.Start.Monsters[0].Type);
            var entrance=definition.Rooms.Single(row=>row.Y==11);
            Check.Equal(0,entrance.Monsters.Length);
            Check.True(definition.Rooms.Where(row=>row.Y!=11).All(row=>row.Monsters.Length==1));
        }
        Check.True(catalog.GraveFloor(0) is null&&catalog.GraveFloor(101) is null);
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrave(World,
            Parameters.Replace("[max stage]\n100","[max stage]\n99",StringComparison.Ordinal),_=>Dungeon(),Map,MapIndex,id=>id is >=100 and <300,id=>id==470));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrave(World,Parameters,_=>Dungeon().Replace("`tower of grave`","`other`",StringComparison.Ordinal),
            Map,MapIndex,id=>id is >=100 and <300,id=>id==470));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrave(World,Parameters,_=>Dungeon(),
            map=>map==MapId(10)?Map(map).Replace("`[normal]`","`[boss]`",StringComparison.Ordinal):Map(map),MapIndex,id=>id is >=100 and <300,id=>id==470));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrave(World.Replace("100002473","100002474",StringComparison.Ordinal),Parameters,
            _=>Dungeon(),Map,MapIndex,id=>id is >=100 and <300,id=>id==470));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=p.ReadIndex("map",1048576);var dungeons=p.ReadIndex("dungeon",1048576);
        var aics=p.ReadIndex("aicharacter",1048576);var monsters=p.ReadIndex("monster",1048576);var worlds=p.ReadIndex("worldmap",1048576);
        var definitions=LocalDungeonCatalog.BuildGrave(p.ReadText(worlds.Entries[100],1048576),
            p.ReadText("etc/dungeonetc/towerofgravedungeoninfo.etc",1048576),id=>p.ReadText(dungeons.Entries[id],1048576),
            id=>p.ReadText(maps.Entries[id],1048576),maps.Entries,id=>monsters.Entries.ContainsKey(id),id=>aics.Entries.ContainsKey(id));
        Check.Equal(100,definitions.Length);
        for(int floor=1;floor<=100;floor++)
        {
            var definition=definitions[floor-1];
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            Check.Equal(floor,definition.GraveFloor);Check.Equal((uint)100002473,definition.Id);
            Check.Equal((byte)100,definition.MinimumLevel);Check.Equal((byte)135,definition.BasisLevel);
            Check.Equal((byte)2,definition.Difficulty);
            Check.Equal((byte)0,definition.Start.X);Check.Equal((byte)(floor==100?0:10-(floor-1)%10),definition.Start.Y);
            Check.Equal(definition.Start.Y,definition.BossY);Check.Equal(12,definition.Rooms.Length);
            Check.Equal(1,definition.Start.Monsters.Length);
            Check.Equal((byte)135,definition.Start.Monsters[0].Level);
            Check.True(definition.Start.Monsters[0].Code is >=109012919 and <=109012949);
            Check.True(definition.Start.Monsters[0].Type is 0 or 2 or 3);
            Check.True(definition.DisableDrops&&definition.DisableExperience&&definition.DisableClearReward);
            Check.Equal((ushort)0,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
            Check.Equal(0,definition.QuestConnections.Count);
        }
        Check.Equal((uint)100003240,definitions[0].Start.MapId);
        Check.Equal((uint)100003249,definitions[9].Start.MapId);
        Check.Equal((uint)100003240,definitions[10].Start.MapId);
        Check.Equal((uint)100003254,definitions[99].Start.MapId);
        Check.Equal((uint)109012919,definitions[0].Start.Monsters[0].Code);
        Check.Equal((byte)0,definitions[0].Start.Monsters[0].Type);
        Check.Equal((byte)2,definitions[2].Start.Monsters[0].Type);
        Check.Equal((byte)3,definitions[9].Start.Monsters[0].Type);
        var rewards=LocalDungeonCatalog.GraveRewards(p,new LocalPvfItemTemplates(p));
        Check.True(rewards.Stages[0].SequenceEqual(new[]{2,3,4})&&rewards.Ranks[60]==51&&rewards.BonusCoins==25);
        Check.Equal(40,rewards.Jars.Length);
        var quests=new LocalQuestCatalog(p);quests.Prepare();
        Check.Equal(100,new LocalDungeonCatalog(p,quests,itemTemplates:new LocalPvfItemTemplates(p)).PreparedDefinitions().Count(row=>row.GraveFloor>0));
        return Task.CompletedTask;
    }
}
