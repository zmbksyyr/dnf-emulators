using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SpiritHeavenTests
{
    // Captured 100cn S0/1476 board and S0/1474 timeout timer for seed 0x09B1D73E.
    internal const string CapturedBoardHex=
        "19000000D5507F060018C97F0600000000D2507F060018C97F0600000000DB507F060218C97F0600000000E1507F060118C97F0600000000CC507F060218C97F0600000000DE507F060018C97F0600000000D8507F060018C97F0600000000DF507F060018C97F0600000000E3507F060118C97F0600000000D1507F060118C97F0600000000D3507F060018C97F0600000000DA507F060118C97F060000000000000000000000000000000000E0507F060018C97F0600000000D9507F060018C97F0600000000D6507F060018C97F0600000000E2507F060118C97F0600000000D4507F060118C97F0600000000DD507F060118C97F0600000000CF507F060018C97F0600000000CE507F060218C97F0600000000CB507F060118C97F0600000000DC507F060218C97F0600000000CD507F060018C97F0600000000D0507F060018C97F060000000000000000000000";
    private static readonly (uint Monster,byte Kind)[] CapturedCells=[
        (109007061,0),(109007058,0),(109007067,2),(109007073,1),(109007052,2),
        (109007070,0),(109007064,0),(109007071,0),(109007075,1),(109007057,1),
        (109007059,0),(109007066,1),(0,0),(109007072,0),(109007065,0),
        (109007062,0),(109007074,1),(109007060,1),(109007069,1),(109007055,0),
        (109007054,2),(109007051,1),(109007068,2),(109007053,0),(109007056,0)];
    private static readonly string[] MonsterOrder=[
        "109007051","109007052","109007053","109007054","109007055","109007056","109007057","109007058",
        "109007059","109007060","109007061","109007062","109007064","109007065","109007066","109007067",
        "109007068","109007069","109007070","109007071","109007072","109007073","109007074","109007075"];
    private const string World="[dungeon]\n337 -1\n[/dungeon]";
    private static readonly string Parameters="[boss list]\n"+string.Join(' ',MonsterOrder)+"\n[/boss list]\n[boss type count]\n4\n[named type count]\n8\n"
        +"[passive list]\n109037848 109037848\n[/passive list]\n[passive list hard]\n109037848 109037848\n[/passive list hard]\n"
        +"[soul point]\n5 10 15\n[/soul point]\n[rank info]\n20 40 65 100\n[/rank info]";
    private static string Dungeon()
    {
        var maps=Enumerable.Range(0,25).Select(index=>$"`map` {index%5} {index/5} {550125+index}").ToArray();
        return "[boss rush dungeon]\n[dungeon timeout]\n120 1\n[minimum required level]\n95\n[basis level]\n130\n"
            +"[size]\n5 5\n[greed]\n`JJNNNNNNMM\nLLPPPPPPOO\nLLPPPPPPOO\nLLPPPPPPOO\nDDHHHHHHGG`\n"
            +"[map specification]\n"+string.Join(' ',maps)+"\n[/map specification]\n[start map]\n2 2\n[/start map]\n"
            +"[boss map]\n6 6\n[/boss map]\n[difficulty level]\n1 1 0 0 0\n[limit party count]\n1\n"
            +"[dungeon type]\n`boss rush dungeon`\n[disable drop item]\n[no fatigue]\n[enter without fatigue]\n";
    }
    internal static LocalDungeonCatalog Catalog()=>LocalDungeonCatalog.ParseSpiritHeavenResources(World,Parameters,Dungeon(),_=>"[type]\n`[normal]`\n",_=>true);
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Spirit Heaven 100 board timer timeout protocol vectors",Protocol);
        yield return("Spirit Heaven seeded 5x5 layout and clock transitions",Rules);
        yield return("Spirit Heaven resource policy rejects changed boss-rush markers",Policy);
        yield return("Spirit Heaven entry room timer death timeout and town return keep one run owner",LocalDungeonSettlementTests.SpiritHeavenGameplay);
        yield return("Spirit Heaven real TCP entry board move and room timer",LocalDungeonSettlementTests.SpiritHeavenTcp);
    }
    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Spirit Heaven dungeon 337 boss-rush board, selector and clock prepare",Actual);}
    private static Task Protocol()
    {
        Check.Equal(336,Convert.FromHexString(CapturedBoardHex).Length);
        var cells=CapturedCells.Select((cell,index)=>new LocalSpiritHeavenWireCell(cell.Monster,cell.Kind,
            cell.Monster==0?0U:109037848U,0)).ToArray();
        Check.Bytes(Convert.FromHexString(CapturedBoardHex),LocalSpiritHeavenPackets.Cells(cells));
        Check.Bytes(Convert.FromHexString("78000000000000000000000000000000"),LocalSpiritHeavenPackets.Timer(120));
        Check.Bytes(new byte[8],LocalSpiritHeavenPackets.Timeout());
        Check.Throws<ProtocolException>(()=>LocalSpiritHeavenPackets.Cells(cells[..24]));
        Check.Throws<ProtocolException>(()=>LocalSpiritHeavenPackets.Cells(cells.Select((cell,index)=>index==0?cell with{Monster=0}:cell).ToArray()));
        Check.Throws<ProtocolException>(()=>LocalSpiritHeavenPackets.Timer(2_147_484));
        Check.Throws<ProtocolException>(()=>LocalSpiritHeavenPackets.Cells(cells.Select((cell,index)=>index==0?cell with{Kind=3}:cell).ToArray()));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var catalog=Catalog();var template=catalog.PreparedDefinitions().Single();
        Check.Equal(337U,template.Id);Check.Equal((byte)95,template.MinimumLevel);Check.Equal((byte)130,template.BasisLevel);
        Check.Equal((byte)6,template.BossX);Check.Equal((byte)6,template.BossY);
        Check.True(template.SpiritHeaven is not null&&template.Rooms.Length==25&&template.Start.X==2&&template.Start.Y==2);
        Check.True(template.DisableDrops&&template.DisableClearReward&&template.DisableExperience&&!template.UsesOrdinaryRewards&&template.EntryFatigueCost==0);
        Check.Equal(24,template.SpiritHeaven!.Monsters.Length);
        var bound=LocalSpiritHeavenRules.Bind(template with {Difficulty=0},0x09B1D73E);
        var cells=LocalSpiritHeavenRules.Cells(bound);
        Check.Equal(25,cells.Length);
        for(int index=0;index<25;index++)
        {
            Check.Equal(CapturedCells[index].Monster,cells[index].Monster);
            Check.Equal(CapturedCells[index].Kind,cells[index].Kind);
            Check.Equal(cells[index].Monster==0?0U:109037848U,cells[index].Passive);
        }
        Check.Equal(336,LocalSpiritHeavenPackets.Cells(cells.Select(cell=>new LocalSpiritHeavenWireCell(cell.Monster,cell.Kind,cell.Passive,0)).ToArray()).Length);
        var other=LocalSpiritHeavenRules.Bind(template with {Difficulty=0},0x12345678);
        Check.True(other.Rooms.SelectMany(room=>room.Monsters).Select(monster=>monster.Code).Order()
            .SequenceEqual(template.SpiritHeaven.Monsters.Order()));
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,100,[337],bound,0x09B1D73E);
        var loaded=LocalSpiritHeavenRules.OnLoaded(run,1000,1000);
        Check.Equal(1000L,loaded.SpiritLoadedAtTimestamp);Check.Equal(120U,loaded.SpiritRemainingSeconds);Check.True(!loaded.SpiritTimedOut);
        Check.True(LocalSpiritHeavenRules.Advance(loaded,1000,1000) is null);
        Check.Equal(119U,LocalSpiritHeavenRules.Advance(loaded,2000,1000));
        var ticked=loaded with {SpiritRemainingSeconds=119};
        Check.Equal(1U,LocalSpiritHeavenRules.Advance(ticked,1000+119000,1000));
        var last=ticked with {SpiritRemainingSeconds=1};
        Check.Equal(0U,LocalSpiritHeavenRules.Advance(last,1000+120000,1000));
        Check.True(LocalSpiritHeavenRules.Advance(last with {SpiritTimedOut=true},1000+120000,1000) is null);
        return Task.CompletedTask;
    }
    private static Task Policy()
    {
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildSpiritHeaven(World,Parameters,Dungeon().Replace("`boss rush dungeon`","`other`",StringComparison.Ordinal),_=>"",_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildSpiritHeaven(World,Parameters,Dungeon().Replace("120 1","120 0",StringComparison.Ordinal),_=>"",_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildSpiritHeaven(World,Parameters.Replace("20 40 65 100","20 40 100 65",StringComparison.Ordinal),Dungeon(),_=>"",_=>true));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.BuildSpiritHeaven("[dungeon]\n337 123\n[/dungeon]",Parameters,Dungeon(),_=>"",_=>true));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var maps=p.ReadIndex("map",1048576);var dungeons=p.ReadIndex("dungeon",1048576);var monsters=p.ReadIndex("monster",1048576);var worlds=p.ReadIndex("worldmap",1048576);
        var definitions=LocalDungeonCatalog.BuildSpiritHeaven(p.ReadText(worlds.Entries[100],1048576),
            p.ReadText("etc/dungeonetc/bossrushdungeoninfo.etc",1048576),p.ReadText(dungeons.Entries[337],1048576),
            id=>p.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id));
        Check.Equal(1,definitions.Length);var definition=definitions[0];
        Check.Equal(25,definition.Rooms.Length);Check.Equal(24,definition.SpiritHeaven!.Monsters.Length);
        Check.True(definition.SpiritHeaven.Monsters.Order().SequenceEqual(MonsterOrder.Select(uint.Parse).Order()));
        Check.True(definition.SelectableDifficulties.SequenceEqual(new byte[]{0,1}));
        var bound=LocalSpiritHeavenRules.Bind(definition with {Difficulty=0},0x09B1D73E);
        var cells=LocalSpiritHeavenRules.Cells(bound);
        Check.Bytes(Convert.FromHexString(CapturedBoardHex),LocalSpiritHeavenPackets.Cells(cells.Select(cell=>new LocalSpiritHeavenWireCell(cell.Monster,cell.Kind,cell.Passive,0)).ToArray()));
        var character=new LocalCharacter(1,0,"Spirit",0,95,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
        var quests=new LocalQuestCatalog(p);quests.Prepare();
        var catalog=new LocalDungeonCatalog(p,quests);
        Check.True(catalog.AvailableForCharacter(100,character).Contains(337U));
        Check.True(catalog.GetForCharacter(100,337,character,0,ImmutableArray<ushort>.Empty,0,0x09B1D73E) is not null);
        Check.True(catalog.GetForCharacter(100,337,character,0,ImmutableArray<ushort>.Empty,1,0x09B1D73E) is not null);
        Check.True(catalog.GetForCharacter(100,337,character,0,ImmutableArray<ushort>.Empty,2,0x09B1D73E) is null);
        return Task.CompletedTask;
    }
}
