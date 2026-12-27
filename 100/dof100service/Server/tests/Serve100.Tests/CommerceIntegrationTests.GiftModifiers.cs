using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static string ModifierSource=>UpgradeSource.Replace("[equipment]",
        "[booster equipment grade]\n5\n[booster equipment separate]\n3\n[equipment]");

    private static Task GiftModifierRefusals()
    {
        var (account,before)=GiftState();
        var saved=before.Items.Single();
        const string grade="[booster equipment grade]\n5";
        const string forge="[booster equipment separate]\n3";
        string single=ModifierSource.Replace("[booster selection num]\n0","[booster selection num]\n1");
        foreach(string text in new[]{
            ModifierSource.Replace(grade,grade+"\n"+grade),ModifierSource.Replace(grade,grade+" 4"),
            ModifierSource.Replace(grade,"[booster equipment grade]\n3"),ModifierSource.Replace(grade,"[booster equipment grade]\n7"),
            ModifierSource.Replace(forge,forge+"\n"+forge),ModifierSource.Replace(forge,"[booster equipment separate]\n9"),
            ModifierSource.Replace(forge,"[booster equipment separate]\n256"),
            ModifierSource.Replace("20 1","20 1 "+GiftStackId+" 1"),
            ModifierSource.Replace("20 1","20 1 20 1"),single.Replace("20 1","20 1 20 2"),
            ModifierSource.Replace("equipment]","stackable]")})
        {
            var invalid=UpgradeDefinition(text);
            Check.True(invalid.Categories.Single().UnavailableReason is not null);
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],invalid,GiftNow));
        }
        var definition=UpgradeDefinition(ModifierSource);
        var category=definition.Categories.Single();
        var invalidForge=category.Rewards.Single() with {Forge=9};
        var invalidPlan=definition with {Categories=[category with {Rewards=[invalidForge]}]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],invalidPlan,GiftNow));
        Check.True(LocalItemRules.Same(saved,before.Items.Single()));
        return Task.CompletedTask;
    }

    internal static void ActualGiftModifiers(PvfResourceProvider resources)
    {
        var catalog=new LocalPvfGiftBoxCatalog(resources);
        foreach(uint id in new uint[]{490015890,490018657,10314743,10318936,10318941,10005405})
        {
            catalog.Prepare([id]);
            var box=catalog.Get(id)??throw new InvalidDataException($"Missing real gift {id}");
            Check.True(box.Materials.IsEmpty);
            Check.True(box.Categories.All(c=>c.UnavailableReason is null));
            var (account,before)=GiftState(box.Template);
            account=account with {Selected=account.Selected! with {Level=100}};
            var now=GiftNow;
            var initial=LocalGiftBoxRules.Grant(box.Template,1,now);
            before=before with {Items=[before.Items.Single() with {Attributes=initial.Attributes,Raw119=initial.Raw119}]};
            if(id==10314743)
            {
                var options=box.Categories.Single(c=>c.Index==0 && c.SubIndex==0).Rewards;
                Check.Equal(5,options.Length);
                Check.Equal(1,options.Count(row=>row.TemplateId==101000878));
                var expired=DateTimeOffset.FromUnixTimeSeconds(initial.Attributes.ExpiresAt!.Value);
                Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(101000878,0)],box,expired));
            }
            if(id==10318936)
            {
                Check.Equal(3,box.Categories.Count(c=>c.Rewards.All(r=>r.Upgrades.IsEmpty)));
                Check.Equal(5,box.Categories.Count(c=>c.Rewards.All(r=>r.Upgrades is [{Level:10,Weight:1}])));
            }
            int issued=0;
            foreach(var c in box.Categories)
            {
                Check.True(box.SelectionCount is 0 or 1);
                foreach(var row in c.Rewards)
                {
                    ImmutableArray<LocalGiftBoxSelection> choices=box.SelectionCount==0
                        ?c.Rewards.Select(r=>new LocalGiftBoxSelection(r.TemplateId,0)).ToImmutableArray():[new(row.TemplateId,0)];
                    var plan=LocalGiftBoxRules.Plan(account,before,65,choices,box,now,c.Index,c.SubIndex);
                    LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
                    Check.Equal(1,plan.Debits.Length);
                    var items=LocalItemRules.All(plan.Assets).ToArray();
                    Check.Equal(choices.Length,items.Length);
                    foreach(var choice in choices)
                    {
                        var item=items.Single(x=>x.Template.TemplateId==choice.TemplateId);
                        var source=c.Rewards.Single(x=>x.TemplateId==choice.TemplateId);
                        Check.Equal(1u,item.Count);
                        Check.True(LocalItemRules.SupportedNew(item));
                        Check.Equal(item.Attributes.Reinforcement,item.Raw119[10]);
                        Check.Equal(item.Attributes.Forge,item.Raw119[0x57]);
                        Check.Equal(box.SetDisjointInstanceType,item.Attributes.DisjointRestricted);
                        Check.Equal(box.SetBanTransportStone,item.Attributes.BanTransportStone);
                        Check.Equal(box.SetEpicExchangeInstanceType,item.Attributes.EpicExchangeInstance);
                        if(id==490015890)
                        {
                            Check.True(item.Template.TemplateId is >=490015891 and <=490015894);
                            Check.True(source.EquipmentGrade==3 && item.Template.Kind==LocalItemKind.Stackable);
                            Check.Equal(0u,item.Attributes.QualitySeed);
                            Check.True(item.Attributes.Forge==0 && item.Attributes.Reinforcement==0);
                        }
                        else if(id==10318936)
                        {
                            Check.True(source.EquipmentGrade==5 && source.Forge is null && item.Template.Kind==LocalItemKind.Equipment);
                            Check.Equal(LocalQualityBoxRules.TopSeed,item.Attributes.QualitySeed);
                            Check.Equal(c.Index==1 || c.SubIndex==1?(byte)10:(byte)0,item.Attributes.Reinforcement);
                            Check.Equal((byte)0,item.Attributes.Forge);
                        }
                        else
                        {
                            Check.True(item.Template.Kind==LocalItemKind.Weapon);
                            Check.Equal(id switch {10318941=>(byte)12,10005405=>(byte)7,_=>(byte)10},item.Attributes.Reinforcement);
                            Check.Equal(id switch {10318941=>(byte)8,10005405=>(byte)0,_=>(byte)3},item.Attributes.Forge);
                            Check.True(source.Forge==item.Attributes.Forge);
                            if(id==490018657)
                            {
                                Check.True(source.EquipmentGrade==4 && item.Template.DailyDeletion && item.Attributes.DisjointRestricted);
                                var reset=new DateTimeOffset(now.ToOffset(TimeSpan.FromHours(8)).Date.AddHours(6),TimeSpan.FromHours(8));
                                if(reset<=now)reset=reset.AddDays(1);
                                Check.True(item.Attributes.ExpiresAt==reset.ToUnixTimeSeconds());
                                Check.Equal((int)reset.ToUnixTimeSeconds(),BinaryPrimitives.ReadInt32LittleEndian(item.Raw119.AsSpan(56,4)));
                            }
                            if(id==10318941)
                            {
                                Check.True(source.EquipmentGrade==6);
                                Check.Equal(LocalQualityBoxRules.TopSeed,item.Attributes.QualitySeed);
                            }
                        }
                        issued++;
                    }
                    if(box.SelectionCount==0)break;
                }
            }
            if(id==490015890)Check.Equal(4,issued);
            if(id==490018657)Check.Equal(46,issued);
            Check.Equal(id,before.Items.Single().Template.TemplateId);
        }
    }
}
