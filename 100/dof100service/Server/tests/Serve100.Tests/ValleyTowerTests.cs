using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ValleyTowerTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Valley tower admission levels cover Dazzlement and both altars",Rules);
        yield return("Altar prize draw follows the round progress and never leaves an empty page",AltarDraw);
    }

    internal static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Valley tower actual PVF builds Dazzlement static floors and enterable altar directory",Actual);
        yield return("Altar prizes from the actual PVF pay gold and grantable items",ActualPrizes);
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
        foreach(var (altar,level) in new (uint,byte)[]{(11006,60),(11007,65)})
        {
            Check.True(LocalValleyTowerRules.Enterable(altar)&&LocalValleyTowerRules.Altar(altar)&&LocalValleyTowerRules.Owned(altar));
            Check.True(LocalValleyTowerRules.Allowed(Character(level),altar)&&!LocalValleyTowerRules.Allowed(Character((byte)(level-1)),altar));
        }
        Check.True(!LocalValleyTowerRules.Altar(7601)&&LocalValleyTowerRules.Owned(100002473)&&!LocalValleyTowerRules.Owned(5115));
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

    private sealed class Rolls(params int[] values):Random
    {
        private int at;
        public override int Next(int maxValue)=>values[at++%values.Length];
    }
    private static Task AltarDraw()
    {
        var rules=LocalAltarPrizeCatalog.Rules.Parse("[reward item prob]\n50 47 100\n[reward gold weight]\n7\n");
        Check.Equal(new LocalAltarPrizeCatalog.Rules(50,47,100,7),rules);
        Check.Throws<InvalidDataException>(()=>LocalAltarPrizeCatalog.Rules.Parse("[reward item prob]\n50 60 100\n[reward gold weight]\n7\n"));
        var item=LocalGiftBoxRules.Grant(GriefTests.Ticket(9),1,DateTimeOffset.UnixEpoch);
        LocalAltarPrizePlan Draw(int round,int rounds,LocalAssetGrant? grant,params int[] rolls)
            =>LocalAltarPrizeCatalog.Draw(rules,round,rounds,new Rolls(rolls),()=>100,()=>grant);
        // 打满时 0–499 金币、500–969 物品、其余为空。
        var plan=Draw(15,15,item,0,499,500,969,970);
        Check.Equal(8,plan.Cards.Length);Check.Equal(400u,plan.Gold);Check.Equal(4,plan.Grants.Length);
        Check.Equal(new LocalValleyPrize(0,100),plan.Cards[0]);Check.Equal(new LocalValleyPrize(9,1),plan.Cards[2]);
        // 七轮时概率按七成计算。
        plan=Draw(7,7,item,349,350,678,679);Check.Equal(300u,plan.Gold);Check.Equal(5,plan.Grants.Length);
        // 全部落空也要有一件。
        foreach(var empty in new[]{Draw(15,15,item,999),Draw(15,15,null,500)})
        {Check.Equal(new LocalValleyPrize(0,100),empty.Cards.Single());Check.Equal(100u,empty.Gold);Check.True(empty.Grants.IsEmpty);}
        return Task.CompletedTask;
    }
    private static Task ActualPrizes()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var cards=new LocalDungeonCardRewardCatalog(p,new LocalPvfItemTemplates(p));cards.Prepare();
        var altar=new LocalAltarPrizeCatalog(p,cards);Check.Equal(new LocalAltarPrizeCatalog.Rules(50,47,100,7),altar.Prepare());
        var random=new Random(1);var now=DateTimeOffset.UtcNow;
        foreach(var (level,rounds) in new (byte,int)[]{(60,15),(70,7)})
        {
            var seen=new HashSet<uint>();int equipment=0;
            for(int n=0;n<300;n++)
            {
                var plan=altar.Draw(level,rounds,rounds,200,now,random);
                Check.True(plan.Cards.Length is >=1 and <=10);
                foreach(var grant in plan.Grants)
                {
                    seen.Add(grant.Template.TemplateId);if(grant.Template.Kind!=LocalItemKind.Stackable)equipment++;
                    Check.True(LocalItemRules.ValidTemplate(grant.Template),"Invalid altar prize "+grant.Template.TemplateId);
                    var row=LocalBindingOnWearRules.Unseal(new LocalItemAsset(Guid.Empty,grant.Template,1,LocalItemRules.BagLocation(grant.Template),
                        LocalItemRules.BagFirstSlot(grant.Template),grant.Attributes,grant.Raw119,[]));
                    Check.True(LocalItemRules.SupportedNew(row),"Altar prize cannot enter the bag "+grant.Template.TemplateId);
                    Check.True(grant.Detail.IsDefaultOrEmpty&&grant.Attributes.Enchantment==0,"Altar prize cannot be mailed "+grant.Template.TemplateId);
                }
            }
            Console.WriteLine($"Altar {level}: items={seen.Count} equipment={equipment} gold={altar.Draw(level,rounds,rounds,200,now,random).Gold}");
            Check.True(seen.Count>20&&equipment>0);
        }
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        var catalog=ActualCatalog();

        var definitions=catalog.PreparedDefinitions();
        Check.Equal(1,definitions.Length);
        var dazzle=definitions.Single();
        Check.Equal(7601U,dazzle.Id);
        Check.Equal((byte)95,dazzle.MinimumLevel);
        Check.Equal((byte)95,dazzle.BasisLevel);
        Check.Equal((byte)0,dazzle.Difficulty);
        Check.Equal(2,dazzle.Rooms.Length);
        Check.Equal((ushort)0,dazzle.EntryFatigueCost);
        Check.Equal((ushort)0,dazzle.RoomFatigueCost);
        Check.True(dazzle.QuestConnections.IsEmpty);
        Check.True(dazzle.SelectableDifficulties.IsEmpty);
        // Local deterministic policy: first generically constructible normal variant (7601 base).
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
        Check.True(directory[1].MapIds.SequenceEqual(new uint[]{16351,16352,16353}));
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

        // 祭坛只有选图许可，没有通用定义：波次不能由通用加载器承载。
        var high=Character(100);
        Check.True(catalog.AvailableForCharacter(100,high).SequenceEqual(new uint[]{7601,11006,11007}));
        Check.True(catalog.AvailableForCharacter(100,Character(94)).SequenceEqual(new uint[]{11006,11007}));
        Check.True(catalog.AvailableForCharacter(100,Character(64)).SequenceEqual(new uint[]{11006}));
        Check.True(catalog.AvailableForCharacter(100,Character(59)).IsEmpty);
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
            Check.True(catalog.GetForCharacter(100,altar,high,0,[],0) is null);
            Check.True(catalog.Get(100,altar,255) is null);
            Check.True(catalog.GetForCharacter(100,altar,Character(255),0,[],0) is null);
        }
        Check.True(catalog.Get(100,7601,100) is {Id:7601});
        Check.True(catalog.Get(100,7601,94) is null);
        Check.Equal((byte?)95,catalog.MinimumEntryLevel(100,7601,Character(94)));
        Check.Equal((byte?)60,catalog.MinimumEntryLevel(100,11006,Character(59)));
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

