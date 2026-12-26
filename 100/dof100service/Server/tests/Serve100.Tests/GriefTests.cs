using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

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
    private static readonly Dictionary<string,ImmutableArray<LocalGriefSlot>> Rewards=new()
    {
        ["tower_grief_reward_normal"]=[new("card 3",[new(Ticket(10160931),10000,1)]),new("card 4",[new(Ticket(10160931),10000,1)])],
        ["tower_grief_reward_special"]=[new("card 10",[new(Ticket(10160930),10000,1)])]
    };
    internal static readonly Lazy<LocalDungeonCatalog> Prepared=new(()=>LocalDungeonCatalog.ParseGriefResources(World,Parameters,
        id=>Dungeon(id),map=>Map(DungeonForMap(map),map),MapIndex,_=>true,id=>id==470,Item,Rewards));
    internal static LocalDungeonCatalog Catalog()=>Prepared.Value;
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Grief independent floor catalog admission daily ticket clear and round trip",Resources);
        yield return("Grief tower clear C46 grants once N1267 deadline next floor ticket and death",LocalDungeonSettlementTests.GriefLifecycle);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Grief 100 floors maps AIC boss tickets and disabled drops prepare",Actual);}
    private static Task Resources()
    {
        var catalog=Catalog();var definitions=catalog.PreparedDefinitions();
        Check.Equal(100,definitions.Length);Check.True(definitions.All(row=>row.GriefFloor>0&&row.TowerOfGrief));
        Check.Bytes(Convert.FromHexString("E8030000320000"),LocalGriefPackets.Clear(1000,50,[]));
        Check.Bytes(Convert.FromHexString("103B00000100013412000003000000"),LocalGriefPackets.Clear(15120,1,[new(0x1234,3)]));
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
            id=>Dungeon(id),map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Item));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters,id=>Dungeon(id).Replace("[tower of grief]","[other]",StringComparison.Ordinal),
            map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Item));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters,id=>Dungeon(id).Replace("[required item]\n10161065 1 1 4473 1 1","[required item]\n10161065 1 0 4473 1 1",StringComparison.Ordinal),
            map=>Map(DungeonForMap(map),map),MapIndex,_=>true,_=>true,Item));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildGrief(World,Parameters,id=>Dungeon(id),
            map=>Map(map==100247?5116U:DungeonForMap(map),map),MapIndex,_=>true,_=>true,Item));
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
            id=>aics.Entries.ContainsKey(id),items.Get,LocalDungeonCatalog.PrepareGriefRewards(p,items));
        var now=DateTimeOffset.UtcNow;
        var run=LocalDungeonState.Empty with {Definition=definitions[0]};
        Check.True(LocalGriefRules.Reward(run,now,()=>9999) is null);
        Check.Equal(8U,LocalGriefRules.Reward(run,now,()=>0)!.Items.Single().Count);
        var pot=LocalGriefRules.Reward(run,now,()=>2850)!.Items.Single();
        Check.Equal(10303266U,pot.Template.TemplateId);
        Check.Equal(now.AddDays(1).ToUnixTimeSeconds(),pot.Attributes.ExpiresAt!.Value);
        foreach(int floor in new[]{50,100})
        {
            var special=run with {Definition=definitions[floor-1]};
            Check.Equal(10160930U,LocalGriefRules.Reward(special,now,()=>9999)!.Items.Single().Template.TemplateId);
            Check.Equal(7U,LocalGriefRules.Reward(special,now,()=>0)!.Items.Single(i=>i.Template.TemplateId==10160931).Count);
        }
        Check.Equal(100,definitions.Length);Check.Equal(100,definitions.Sum(row=>row.Rooms.Length));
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
        }
        var quests=new LocalQuestCatalog(p);quests.Prepare();
        Check.Equal(100,new LocalDungeonCatalog(p,quests,itemTemplates:items).PreparedDefinitions().Count(row=>row.GriefFloor>0));
        return Task.CompletedTask;
    }
}
