using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class GriefTests
{
    internal const string World="[dungeon]\n5115 -1\n[/dungeon]";
    internal static string Parameters
    {
        get
        {
            var text=new StringBuilder("[enterable count]\n2\n[account enterable max count]\n1\n[min Level]\n90\n[top layer]\n100\n");
            text.Append("[each layer matching dungeon]\n");
            for(int floor=1;floor<=100;floor++)text.Append($"{floor} {5114+floor} -1 ");
            text.Append("\n[/each layer matching dungeon]\n[each layer dungeon anti evil value]\n");
            for(int floor=1;floor<=100;floor++)text.Append($"{floor} 5445 ");
            text.Append("\n[/each layer dungeon anti evil value]\n[each layer dungeon clear reward]\n1 49 `tower_grief_reward_normal` 50 50 `tower_grief_reward_special` "
                +"51 99 `tower_grief_reward_normal` 100 100 `tower_grief_reward_special`\n[/each layer dungeon clear reward]\n");
            return text.ToString();
        }
    }
    internal static uint MapId(int floor)=>100246U+(uint)floor;
    internal static uint DungeonForMap(uint map)=>LocalGriefRules.Dungeon((int)(map-100246U));
    internal static string Map(uint dungeon,uint map)=>$"[dungeon]\n{dungeon}\n[/dungeon]\n[ai character]\n470 613 240 0 `[monster]` `[boss]` 0 0\n[/ai character]\n";
    internal static string Dungeon(uint id)
    {
        int floor=LocalGriefRules.Floor(id);
        return $"[minimum required level]\n90\n[basis level]\n90\n[limit party count]\n1\n[coin limit]\n0\n[no fatigue]\n[tower of grief]\n"
            +"[required item]\n10161065 1 1 4473 1 1\n[/required item]\n[maze info]\n[size]\n1 1\n[greed]\n`BB`\n[start map]\n0 0\n[/start map]\n"
            +"[boss map]\n0 0\n[/boss map]\n";
    }
    internal static IReadOnlyDictionary<long,string> MapIndex=>Enumerable.Range(1,100).ToDictionary(floor=>(long)MapId(floor),
        floor=>$"Map/TowerOfGrief_Down/{MapId(floor)}_001.map");
    internal static LocalItemTemplate Ticket(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,9999999,0,1,ushort.MaxValue,new('D',64));
    internal static LocalItemTemplate? Item(uint id)=>id is 4473 or 10161065?Ticket(id):null;
    internal const uint Piece=10160931;
    private const string Cards="""
        [cardslot specific reward table]
        [table]
        `tower_grief_reward_normal` `card 2` 10160931 1250 3 `card 2` 771 750 2 `card 8` 10160931 4000 5
        [/table]
        [table]
        `tower_grief_reward_special` `card 4` 772 10000 7
        [/table]
        [/cardslot specific reward table]
        """;
    private static readonly ImmutableArray<LocalDungeonClearRewardSource.CardSlotRewardTable> Tables=
        LocalDungeonClearRewardSource.ReadCardSlotRewardTables(Cards);
    internal static readonly Lazy<LocalDungeonCatalog> Prepared=new(()=>LocalDungeonCatalog.ParseGriefResources(World,Parameters,
        id=>Dungeon(id),map=>Map(DungeonForMap(map),map),MapIndex,_=>true,id=>id==470,Tables,Item,
        id=>id==470?"[minimum info]\n`蓝色银光` 0 2 2 1 110":""));
    internal static LocalDungeonCatalog Catalog()=>Prepared.Value;
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Grief independent floor catalog admission daily ticket clear and round trip",Resources);
        yield return("Grief PVF floor ranges select named slots, weights, quantities and blank tails",Rewards);
        yield return("Grief tower entry clear receipt return next floor daily ticket death and paused settlement",LocalDungeonSettlementTests.GriefLifecycle);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Grief 100 floors maps AIC boss tickets and disabled drops prepare",Actual);}
    private sealed class Rolls(params int[] values):Random
    {
        private int index;
        public override int Next(int maxValue){Check.Equal(10000,maxValue);return values[index++];}
    }
    private static Task Rewards()
    {
        var floor=Catalog().PreparedDefinitions()[0];
        ImmutableArray<LocalValleyPrize> Roll(int a,int b)=>LocalValleyRewards.GriefPrizes(floor,new Rolls(a,b));
        Check.Equal(new LocalValleyPrize(Piece,8),Roll(1249,3999).Single());
        Check.Equal(new LocalValleyPrize(771,2),Roll(1250,4000).Single());
        Check.Equal(new LocalValleyPrize(771,2),Roll(1999,9999).Single());
        Check.True(Roll(2000,4000).IsEmpty);
        var moved=Parameters.Replace("1 49 `tower_grief_reward_normal` 50 50","1 47 `tower_grief_reward_normal` 48 50",StringComparison.Ordinal);
        var floors=LocalDungeonCatalog.BuildGrief(World,moved,Dungeon,map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Tables,Item);
        Check.Equal(new LocalValleyPrize(772,7),LocalValleyRewards.GriefPrizes(floors[47],new Rolls(9999)).Single());
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,moved,Dungeon,map=>Map(DungeonForMap(map),map),
            MapIndex,_=>true,_=>true,Tables.RemoveAt(1),Item));
        return Task.CompletedTask;
    }
    private static Task Resources()
    {
        var catalog=Catalog();var definitions=catalog.PreparedDefinitions();
        Check.Equal(100,definitions.Length);Check.True(definitions.All(row=>row.GriefFloor>0&&row.TowerOfGrief));
        Check.True(definitions.All(row=>row.GriefMasterName=="蓝色银光"));
        var unnamed=LocalDungeonCatalog.BuildGrief(World,Parameters,Dungeon,map=>Map(DungeonForMap(map),map),
            MapIndex,_=>true,_=>true,Tables,Item,_=>"[minimum info]\n` ` 0");
        Check.True(unnamed.All(row=>row.GriefMasterName is null));
        Check.Equal((uint)5115,definitions[0].Id);Check.Equal((uint)5214,definitions[99].Id);
        Check.Equal((uint)100247,definitions[0].Start.MapId);Check.Equal((uint)100346,definitions[99].Start.MapId);
        foreach(var definition in definitions)
        {
            Check.Equal(1,definition.Rooms.Length);Check.Equal((byte)90,definition.MinimumLevel);
            Check.Equal((ushort)0,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
            Check.True(definition.DisableDrops&&definition.DisableExperience&&definition.DisableClearReward);
            Check.True(!definition.UsesOrdinaryRewards&&!definition.UsesOrdinaryMonsterDrops);
            var boss=definition.Rooms[0].Monsters.Single();
            Check.Equal((uint)470,boss.Code);Check.Equal((byte)3,boss.Type);Check.Equal((byte)90,boss.Level);
            Check.Equal((byte)0,boss.AiScriptIndex);Check.True(boss.NativeSpawnIndex is null);
            Check.Equal("10161065:1:1,4473:1:1",string.Join(',',definition.GriefTickets.Select(t=>$"{t.Item}:{t.Count}:{t.Mode}")));
        }
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters.Replace("top layer]\n100","top layer]\n99",StringComparison.Ordinal),
            id=>Dungeon(id),map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Tables,Item));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters,id=>Dungeon(id).Replace("[tower of grief]","[other]",StringComparison.Ordinal),
            map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Tables,Item));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters,id=>Dungeon(id).Replace("[required item]\n10161065 1 1 4473 1 1","[required item]\n10161065 1 0 4473 1 1",StringComparison.Ordinal),
            map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Tables,Item));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters,id=>Dungeon(id),
            map=>Map(map==100247?5116U:DungeonForMap(map),map),MapIndex,_=>true,_=>true,Tables,Item));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=p.ReadIndex("map",1048576);var dungeons=p.ReadIndex("dungeon",1048576);var aics=p.ReadIndex("aicharacter",1048576);
        var worlds=p.ReadIndex("worldmap",1048576);var items=new LocalPvfItemTemplates(p);items.Prepare([10161065,4473]);
        Check.True(items.Get(10161065) is {Kind:LocalItemKind.Stackable}&&items.Get(4473) is {Kind:LocalItemKind.Stackable});
        var definitions=LocalDungeonCatalog.BuildGrief(p.ReadText(worlds.Entries[100],1048576),p.ReadText("etc/towerofgrief.etc",1048576),
            id=>p.ReadText(dungeons.Entries[id],1048576),id=>p.ReadDungeonMapText(maps.Entries[id],1048576),maps.Entries,id=>true,
            id=>aics.Entries.ContainsKey(id),items.GriefTables,items.Get,id=>p.ReadText(aics.Entries[id],1048576));
        items.PrepareValleyTowers();
        Check.True(items.GriefTables.SelectMany(t=>t.Rewards).All(row=>items.Get(row.Item)!=null));
        Check.Equal(100,definitions.Length);Check.Equal(100,definitions.Sum(row=>row.Rooms.Length));
        Check.True(definitions.All(row=>!string.IsNullOrWhiteSpace(row.GriefMasterName)));
        Check.Equal("蓝色银光",definitions[0].GriefMasterName!);
        Check.Equal("安",definitions[12].GriefMasterName!);
        Check.Equal("天龙吟",definitions[96].GriefMasterName!);
        Check.Equal("哼哼哒",definitions[99].GriefMasterName!);
        foreach(var definition in definitions)
        {
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            Check.True(definition.GriefFloor>0&&definition.TowerOfGrief&&definition.EntryFatigueCost==0&&definition.RoomFatigueCost==0);
            Check.Equal((uint)LocalGriefRules.Dungeon(definition.GriefFloor),definition.Id);
            Check.Equal((uint)(100246+definition.GriefFloor),definition.Start.MapId);
            Check.True(definition.Rooms[0].Monsters.Any(monster=>monster.Type==3&&monster.Code>0));
            Check.Equal((byte)90,definition.MinimumLevel);
            Check.Equal("10161065:1:1,4473:1:1",string.Join(',',definition.GriefTickets.Select(t=>$"{t.Item}:{t.Count}:{t.Mode}")));
            Check.Equal(definition.GriefFloor is 50 or 100?"tower_grief_reward_special":"tower_grief_reward_normal",definition.GriefRewardTable);
            Check.Equal(8,definition.GriefRewardSlots.Length);
            var drawn=LocalValleyRewards.GriefPrizes(definition,new Rolls(0,0,0,0,0,0,0,0));
            bool special=definition.GriefFloor is 50 or 100;
            Check.Equal(special?7u:8u,drawn.Single(p=>p.Item==Piece).Count);
            Check.Equal(special,drawn.Contains(new LocalValleyPrize(10160930,1)));
        }
        var quests=new LocalQuestCatalog(p);quests.Prepare();
        Check.Equal(100,new LocalDungeonCatalog(p,quests,itemTemplates:items).PreparedDefinitions().Count(row=>row.GriefFloor>0));
        return Task.CompletedTask;
    }
}
