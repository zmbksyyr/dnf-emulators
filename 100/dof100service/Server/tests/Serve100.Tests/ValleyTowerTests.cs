using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ValleyTowerTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Valley tower admission levels for Dazzlement and both altars",Rules);
        yield return("Dazzlement rewards and weekly claim",()=>{DazzlementTests.Run();return Task.CompletedTask;});
    }

    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Valley tower actual PVF loads all altar maps and Dazzlement",Actual);
        yield return("Altar full waves, entry receipts, choices and results",LocalDungeonSettlementTests.AltarFlow);
        yield return("Valley tower generic select enter load room clear and boss clear share existing dungeon flow",LocalDungeonSettlementTests.ValleyTowerEntryFlow);
    }

    private static LocalCharacter Character(byte level,bool initialized=true)
        =>new(1,0,"VALLEY",0,level,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
        {
            Gameplay=new LocalGameplayProfile([],LocalProgressionState.Empty,LocalQuestState.Empty,initialized),
        };

    private static Task Rules()
    {
        Check.True(LocalValleyTowerRules.Known(7601)&&LocalValleyTowerRules.Known(11006)&&LocalValleyTowerRules.Known(11007));
        Check.True(!LocalValleyTowerRules.Known(337)&&!LocalValleyTowerRules.Known(5115)&&!LocalValleyTowerRules.Known(100002473));
        Check.True(LocalValleyTowerRules.Enterable(7601));
        foreach(uint altar in new uint[]{11006,11007})
        {
            Check.True(LocalValleyTowerRules.Known(altar)&&LocalValleyTowerRules.Enterable(altar));
            Check.True(LocalValleyTowerRules.Issue(altar).Length==0);
            byte level=altar==11006?(byte)60:(byte)65;
            Check.True(LocalValleyTowerRules.Allowed(Character(level),altar)&&!LocalValleyTowerRules.Allowed(Character((byte)(level-1)),altar));
        }
        Check.True(LocalValleyTowerRules.Allowed(Character(95),7601));
        Check.True(LocalValleyTowerRules.Allowed(Character(255),7601));
        Check.True(!LocalValleyTowerRules.Allowed(Character(94),7601));
        Check.True(!LocalValleyTowerRules.Allowed(Character(95,false),7601));
        Check.True(!LocalValleyTowerRules.Allowed(Character(99),337));
        Check.True(!LocalValleyTowerRules.Allowed(Character(99),0));
        Check.Equal(100,LocalValleyTowerRules.Gate);
        Check.Equal(95,(int)LocalValleyTowerRules.DazzlementMinimumLevel);
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        var catalog=ActualCatalog();

        var definitions=catalog.PreparedDefinitions();
        Check.Equal(3,definitions.Length);
        var dazzle=definitions.Single(d=>d.Id==7601);
        Check.Equal(7601U,dazzle.Id);
        Check.Equal((byte)95,dazzle.MinimumLevel);
        Check.Equal((byte)95,dazzle.BasisLevel);
        Check.Equal((byte)0,dazzle.Difficulty);
        Check.Equal(2,dazzle.Rooms.Length);
        Check.Equal((ushort)0,dazzle.EntryFatigueCost);
        Check.Equal((ushort)0,dazzle.RoomFatigueCost);
        Check.True(dazzle.QuestConnections.IsEmpty);
        Check.True(dazzle.SelectableDifficulties.IsEmpty);
        // 选择器只显示基础入口，实际在入场事务内从 PVF 权重表选取。
        var table=dazzle.Dazzlement!;
        Check.Equal(33,table.Floors.Length);
        Check.True(table.Basic.Select(p=>p.Count).SequenceEqual(new uint[]{4,5,6}));
        Check.Equal(10,table.Floors.Count(f=>f.Dungeon.Rooms.Length==1));
        Check.Equal(3,table.Floors.Count(f=>f.Draws==3));
        foreach(var row in table.Floors)
        {
            var boss=row.Dungeon.Rooms.Single(row.Dungeon.IsBossRoom);
            Check.True(boss.Monsters.Any(m=>m.Type==3)&&boss.Monsters.All(m=>m.BlocksRoom==(m.Type==3)));
            Check.True(row.Weight>0&&row.Drops.Length>0&&row.Dungeon.PartyLimit==1&&row.Dungeon.DisableClearReward);
            LocalMainlineDungeonCatalog.RequireReachable(row.Dungeon);
        }
        Check.True(table.Floors.Single(f=>f.Dungeon.Id==7703).Dungeon.Rooms.Single(r=>r.X==1)
            .Monsters.Any(m=>m.Code==1250&&m.AiScriptIndex is not null&&m.Type==3));
        Check.Equal(450001U,dazzle.Start.MapId);
        Check.Equal(450002U,dazzle.Rooms.Single(room=>room.X==dazzle.BossX&&room.Y==dazzle.BossY).MapId);
        Check.True(dazzle.Start.Monsters.Length>0);
        Check.True(dazzle.Rooms.Single(room=>room.X==dazzle.BossX&&room.Y==dazzle.BossY).Monsters.Any(monster=>monster.Type==3));
        LocalMainlineDungeonCatalog.RequireReachable(dazzle);

        var directory=catalog.ValleyTowerDirectory;
        Check.Equal(3,directory.Length);
        Check.True(directory.Select(row=>row.Id).SequenceEqual(new uint[]{7601,11006,11007}));
        Check.True(directory[0].Enterable&&directory[0].UnsupportedReason.Length==0);
        Check.Equal(LocalValleyTowerKind.Dazzlement,directory[0].Kind);
        Check.True(directory[0].MapIds.SequenceEqual(new uint[]{450001,450002}));
        Check.Equal("无尽的祭坛",directory[1].Name);
        Check.Equal(LocalValleyTowerKind.EndlessAltar,directory[1].Kind);
        Check.Equal((byte)60,directory[1].MinimumLevel);
        Check.Equal((byte)60,directory[1].BasisLevel);
        Check.True(directory[1].MapIds.SequenceEqual(new uint[]{16348,16349,16350,16351,16352,16353,16354}));
        Check.Equal("极限的祭坛",directory[2].Name);
        Check.Equal(LocalValleyTowerKind.UltimateAltar,directory[2].Kind);
        Check.Equal((byte)65,directory[2].MinimumLevel);
        Check.Equal((byte)70,directory[2].BasisLevel);
        Check.True(directory[2].MapIds.SequenceEqual(new uint[]{17030}));
        foreach(var altar in directory.Where(row=>row.Kind!=LocalValleyTowerKind.Dazzlement))
        {
            Check.True(altar.Enterable&&altar.UnsupportedReason.Length==0);
            Check.True(LocalValleyTowerRules.Enterable(altar.Id));
        }

        var high=Character(100);
        Check.True(catalog.AvailableForCharacter(100,high).SequenceEqual(new uint[]{7601,11006,11007}));
        Check.True(catalog.AvailableForCharacter(100,Character(94)).SequenceEqual(new uint[]{11006,11007}));
        Check.True(catalog.AvailableForCharacter(100,Character(100,false)).IsEmpty);
        Check.True(catalog.AvailableForCharacter(101,high).IsEmpty);
        Check.True(catalog.AvailableForCharacter(2,high).IsEmpty);
        Check.True(catalog.GetForCharacter(100,7601,high,0,[],0) is {Id:7601});
        Check.True(catalog.GetForCharacter(100,7601,high,0,[],1) is null);
        Check.True(catalog.GetForCharacter(100,7601,high,0,[],0,0,1) is null);
        Check.True(catalog.GetForCharacter(100,7601,Character(94),0,[],0) is null);
        Check.True(catalog.GetForCharacter(102,7601,high,0,[],0) is null);
        foreach(uint altar in new uint[]{11006,11007})
        {
            Check.True(catalog.GetForCharacter(100,altar,high,0,[],0) is not null);
            Check.True(catalog.Get(100,altar,255) is not null);
            Check.True(catalog.GetForCharacter(100,altar,Character(255),0,[],1) is null);
        }
        Check.True(catalog.Get(100,7601,100) is {Id:7601});
        Check.True(catalog.Get(100,7601,94) is null);
        Check.Equal((byte?)95,catalog.MinimumEntryLevel(100,7601,Character(94)));
        Check.True(catalog.MinimumEntryLevel(100,11006,Character(100))==60);
        return Task.CompletedTask;
    }

    internal static LocalDungeonCatalog ActualCatalog()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=p.ReadIndex("map",1048576);var dungeons=p.ReadIndex("dungeon",1048576);var monsters=p.ReadIndex("monster",1048576);var worlds=p.ReadIndex("worldmap",1048576);
        string world=p.ReadText(worlds.Entries[100],1048576),etc=p.ReadText("etc/towerofdazzlement.etc",1048576);
        Func<uint,string> readDungeon=id=>p.ReadText(dungeons.Entries[id],1048576);
        Func<uint,string> readMap=id=>p.ReadDungeonMapText(maps.Entries[id],1048576);
        // PVF provider is disposed after building: the returned catalog owns only immutable copies.
        return LocalDungeonCatalog.ParseValleyTowerResources(world,etc,maps,readDungeon,readMap,id=>monsters.Entries.ContainsKey(id));
    }
}

