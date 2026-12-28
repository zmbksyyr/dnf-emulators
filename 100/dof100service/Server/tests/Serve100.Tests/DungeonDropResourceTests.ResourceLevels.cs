using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropResourceTests
{
    // Gold and the equipment channel both trigger on every eligible roll.
    // Each one-grade window contains a distinct rarity-1 weapon.
    private static string ResourceGround(string windows)=>NativeGround
        .Replace("1 5 10000 10000 10000 10000 0","1 135 10000 0 10000 0 0",StringComparison.Ordinal)
        .Replace("5 0 3",windows,StringComparison.Ordinal);

    private static LocalDungeonDropCandidate LevelWeapon(byte level)
        =>Candidate(1000u+level,Equipment.Replace("[rarity]\n0","[rarity]\n1",StringComparison.Ordinal)) with {Grade=level};

    private static LocalDungeonDefinition ResourceDungeon(byte level)
        =>Definition(level) with {Id=880000u+level,BasisLevel=5};

    private static LocalDungeonState LevelRun(LocalDungeonDefinition definition)
        =>new(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[definition.Id],definition)
            {RunId=RunId,Room=definition.Start,ActorFirst=402,RewardLevel=5};

    private static Task ResourceDropLevels()
    {
        byte[] levels=[2,5,101,105,115,120,130,134,135];
        var definitions=levels.Select(ResourceDungeon).ToArray();
        string gold="[gold drop ref table]\n"+string.Join(' ',levels.Select(level=>$"{level} {2000+level} 0"));
        var ground=ResourceGround(string.Join(' ',levels.Select(level=>$"{level} 0 1")));
        var catalog=LocalDungeonDropCatalog.Parse(gold,ground,levels.Select(LevelWeapon),definitions.Reverse());
        Check.True(catalog.PreparedLevels.SequenceEqual(levels));
        foreach(var definition in definitions)
        {
            var monster=definition.Start.Monsters[0];
            var run=LevelRun(definition);
            var rewards=catalog.Roll(run,402,monster);
            Check.Equal(2,rewards.Length);
            Check.Equal(2000u+monster.Level,rewards.Single(r=>r.Template is null).Gold);
            Check.Equal(1000u+monster.Level,rewards.Single(r=>r.Template is not null).Template!.TemplateId);
            Check.True(rewards.SequenceEqual(catalog.Roll(run,402,monster)));
        }
        return Task.CompletedTask;
    }

    private static Task MissingDropRows()
    {
        var complete=ResourceDungeon(5);
        var noGold=ResourceDungeon(101);
        var noWindow=ResourceDungeon(105);
        var neither=ResourceDungeon(130);
        var noRate=ResourceDungeon(135) with {BasisLevel=136};
        string gold="[gold drop ref table]\n"+string.Join(' ',Enumerable.Range(1,136)
            .Where(level=>level is not (101 or 130)).Select(level=>$"{level} {level+50} 0"));
        var ground=ResourceGround("5 0 1 101 0 1 135 0 1");
        var catalog=LocalDungeonDropCatalog.Parse(gold,ground,
            [LevelWeapon(5),LevelWeapon(101),LevelWeapon(105),LevelWeapon(130),LevelWeapon(135)],
            [complete,noGold,noWindow,neither,noRate]);
        Check.True(catalog.PreparedLevels.SequenceEqual(new byte[]{5,101,105,130,135}));
        var rewards=catalog.Roll(LevelRun(noGold),402,noGold.Start.Monsters[0]);
        Check.Equal(1101U,rewards.Single(r=>r.Template is not null).Template!.TemplateId);
        Check.Equal(152U,rewards.Single(r=>r.IsGold).Gold); // Slot 101 holds level 102.
        var preview=catalog.Preview(noGold,noGold.Start,noGold.Start.Monsters[0]);
        Check.Equal(1d,preview.GoldChance);Check.Equal(152U,preview.GoldMinimum);
        Check.True(preview.Items.Any(p=>p.Item==1101&&p.Chance>0));
        var coins=catalog.Roll(LevelRun(noWindow),402,noWindow.Start.Monsters[0]).Single();
        Check.Equal(155U,coins.Gold);Check.True(coins.Template is null);
        var coinPreview=catalog.Preview(noWindow,noWindow.Start,noWindow.Start.Monsters[0]);
        Check.True(coinPreview.GoldChance>0&&coinPreview.Items.IsEmpty);
        Check.Equal(182U,catalog.Roll(LevelRun(neither),402,neither.Start.Monsters[0]).Single().Gold);
        Check.True(catalog.Roll(LevelRun(noRate),402,noRate.Start.Monsters[0]).IsEmpty);
        var both=catalog.Roll(LevelRun(complete),402,complete.Start.Monsters[0]);
        Check.Equal(2,both.Length);
        Check.Equal(55U,both.Single(r=>r.Template is null).Gold);
        Check.Equal(1005U,both.Single(r=>r.Template is not null).Template!.TemplateId);
        // Missing rows must not mask a detached definition or a mismatched room actor.
        Check.Throws<InvalidDataException>(()=>catalog.Roll(LevelRun(noGold),403,noGold.Start.Monsters[0]));
        Check.Throws<InvalidDataException>(()=>catalog.Roll(LevelRun(noGold),402,complete.Start.Monsters[0]));
        var altered=neither with {ResourceHash=new string('B',64)};
        Check.Throws<InvalidDataException>(()=>catalog.Roll(LevelRun(altered),402,altered.Start.Monsters[0]));
        return Task.CompletedTask;
    }

    private static Task GoldTableEdges()
    {
        var low=ResourceDungeon(2);
        var zero=ResourceDungeon(4);
        var high=ResourceDungeon(201) with {BasisLevel=201};
        const string gold="[gold drop ref table]\n3 31 0 4 0 9 5 55 0";
        var catalog=LocalDungeonDropCatalog.Parse(gold,NativeGoldGround,[Candidate()],[low,zero,high]);
        foreach(var (d,amount) in new[]{(low,31U),(zero,1U),(high,55U)})
        {
            var m=d.Start.Monsters[0];
            var run=LevelRun(d);
            var rewards=catalog.Roll(run,402,m);
            Check.Equal(amount,rewards.Single().Gold);
            Check.True(rewards.SequenceEqual(catalog.Roll(run,402,m)));
            var preview=catalog.Preview(d,d.Start,m);
            Check.Equal(1d,preview.GoldChance);
            Check.Equal(amount,preview.GoldMinimum);Check.Equal(amount,preview.GoldMaximum);
            Check.True(preview.Items.IsEmpty);
        }
        return Task.CompletedTask;
    }
}
