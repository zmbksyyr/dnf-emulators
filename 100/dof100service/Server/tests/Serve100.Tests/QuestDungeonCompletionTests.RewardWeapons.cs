using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class QuestDungeonCompletionTests
{
    private const string LightSword="[usable job]\n`[swordman]` `[demonic swordman]` `[at swordman]`\n[/usable job]\n[minimum level]\n25\n[equipment type]\n`[weapon]` 23\n[durability]\n48\n[attach type]\n`[free]`\n[required job skill]\n`[swordman]` 33 `[demonic swordman]` 33 `[at swordman]` 95\n[/required job skill]\n";
    private static async Task RewardWeaponPermissions()
    {
        LocalItemRequirementToken[] native=[new(3,0,"[required job skill]"),new(6,0,"[swordman]"),new(0,33),
            new(6,0,"[demonic swordman]"),new(0,33),new(6,0,"[at swordman]"),new(0,95),new(3,0,"[/required job skill]")];
        var lightSword=LocalPvfItemTemplates.Parse(101040193,true,LightSword,new('A',64),native);
        Check.Equal(LocalItemKind.Weapon,lightSword.Kind);Check.True(lightSword.WeaponQualification.Verified);
        Check.True(lightSword.WeaponQualification.Jobs.SequenceEqual(new LocalWeaponJobSkill[]{new(0,33),new(9,33),new(11,95)}));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040193,true,LightSword,new('A',64)));
        foreach(string text in new[]{LightSword.Replace("33","34"),LightSword.Replace("95","33"),
            LightSword.Replace("[at swordman]` 95","[at swordman]` 95 `[fighter]` 34"),
            LightSword.Replace("25","1"),LightSword+"[required skill]\n33\n",LightSword+"[expiry]\n1\n",
            LightSword[..LightSword.IndexOf("[required job skill]",StringComparison.Ordinal)]})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040193,true,text,new('A',64),native));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040194,true,LightSword,new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(101040193,false,LightSword,new('A',64)));
        var f=await Fixture.Create("rewardrules");var c=f.Account.Selected!;
        foreach(var rule in new (uint Item,byte Job,ushort Skill)[]{(101040193,0,33),(101040193,9,33),(101040193,11,95),
            (102030225,1,34),(102030225,7,34),(106040148,3,91),(106040148,8,91),(106040148,10,91),(109040035,6,83)})
        {
            var wearer=c with {Job=rule.Job,Gameplay=c.Gameplay with {Skills=[]}};
            Check.True(!LocalQuestRewardWeapons.CanEquip(rule.Item,wearer));
            Check.True(!LocalQuestRewardWeapons.CanEquip(rule.Item,wearer with {Gameplay=wearer.Gameplay with {Skills=[new(rule.Skill,0,255)]}}));
            Check.True(LocalQuestRewardWeapons.CanEquip(rule.Item,wearer with {Gameplay=wearer.Gameplay with {Skills=[new(rule.Skill,1,255)]}}));
        }
    }
    private static async Task CaptiveReward()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalQuestCatalog(provider);catalog.Prepare([3198]);var q=catalog.Get(3198)!;
        Check.True(q.UnsupportedReason is null&&q.Kind==LocalQuestKind.ClearMap&&q.Data.SequenceEqual(new[]{53364}));
        var items=new LocalPvfItemTemplates(provider);items.Prepare(catalog.RewardTemplateIds);
        foreach(uint id in catalog.RewardTemplateIds)Check.True(items.Get(id) is not null);
        var f=await Fixture.Create("captivereward");f.Catalog=new LocalGameplayRulesTests.QuestCatalog(q,Objective with {Id=3197});
        var c=f.Account.Selected! with {Level=33,Gameplay=f.Account.Selected!.Gameplay with
            {Skills=[],Progression=f.Account.Selected!.Gameplay.Progression with {GrowType=1},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3197,1)}}};
        c=LocalQuestsRules.Accept(c,f.Assets,q,f.Catalog);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,53364,[new(1,1,3)]);
        f.Run=f.Run with {Room=room,Definition=new(21,24,1,0,0,room){Rooms=[room],ResourceHash=new('A',64),QuestConnections=[3198]}};
        var executor=new LocalQuestsExecutor(f.Store,f.Catalog,new LocalGameplayRulesTests.ProgressionCatalog(),items.Get,new FoundationExecutor());
        ValueTask<CommandEffect> Claim()=>executor.ExecuteAsync(new LocalQuestCompleteCommand(3198),f.Context(),default);
        Rejected(await Claim());await f.Kill();
        Check.Equal(0U,LocalQuestsRules.Remaining(f.Account.Selected!,f.Assets,q,f.Catalog));
        var before=f.Assets;long revision=f.Account.Selected!.Revision;
        var pending=await Claim();Check.True(pending.Prepared is not null);pending.Prepared!.Dispose();
        Sql(f.File,"CREATE TRIGGER captive_reward_failure BEFORE INSERT ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'reward rollback'); END");
        try{Rejected(await Claim(),LocalGameplayStatus.PersistenceFailure);}
        finally{Sql(f.File,"DROP TRIGGER captive_reward_failure");}
        await f.Reload();Check.Equal(revision,f.Account.Selected!.Revision);Check.True(LocalItemRules.SameAssets(before,f.Assets));
        f.Adopt(Commit(await Claim()));
        var sword=f.Assets.Weapons.Single();Check.Equal(101040193U,sword.Weapon.TemplateId);
        Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3198]);
        Check.True(!f.Account.Selected.Gameplay.Quests.Active.ContainsKey(3198));
        Check.True(f.Assets.Receipts.ContainsKey("quest:3198"));
        await f.Reconnect();f.Adopt(Commit(await Claim()));
        Check.Equal(1,f.Assets.Weapons.Length);Check.Equal(sword.Weapon.InstanceId,f.Assets.Weapons.Single().Weapon.InstanceId);
        var move=new LocalAssetMove(1,0,sword.Slot,sword.Weapon.TemplateId,1,3,12,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(f.Account,f.Assets,move with
            {SourceList=3,SourceSlot=12,SourceTemplate=0,DestinationList=0,DestinationSlot=sword.Slot,DestinationTemplate=sword.Weapon.TemplateId,Count=0}));
        // Moving into storage is permitted without the wear skill, retaining the UID.
        var storage=LocalAssetsRules.Plan(f.Account,f.Assets,move with {DestinationList=2,DestinationSlot=0});
        Check.Equal(sword.Weapon.InstanceId,storage.Next.Weapons.Single().Weapon.InstanceId);
        c=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {Skills=[new(33,1,255)]}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var equipped=LocalAssetsRules.Plan(f.Account,f.Assets,move);
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,equipped.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reload();Check.Equal(sword.Weapon.InstanceId,f.Assets.Equipped!.InstanceId);
    }
}
