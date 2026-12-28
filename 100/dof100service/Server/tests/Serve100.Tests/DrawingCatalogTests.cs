using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class DrawingCatalogTests
{
    internal static Task Grammar()
    {
        var skill=LocalPvfItemTemplates.ReadDrawingSkill(new("[itemmaking exp limit]\n0 1 20 20\n[itemmaking exp]\n1 3\n[itemmaking level limit]\n2"));
        const string header="[usable job]\n`[all]`\n[minimum itemmaking level]\n`magic stone` 2\n[need material]\n123 99\n";
        LocalDrawingRecipe Read(string fields)=>LocalPvfItemTemplates.ParseDrawing(88,new(header+fields),skill,[]);
        var old=Read("[int data]\n2 101 2 102 3 1 103 4 0");
        var current=Read("[input item]\n101 2 102 3 104 0\n[output item]\n103 4");
        Check.True(old.Materials.SequenceEqual([(101u,2u),(102u,3u)])&&current.Materials.SequenceEqual(old.Materials));
        Check.True(old is {Source:0,Product:103,ProductCount:4,Profession:"magic stone",MakingLevel:2});
        Check.Throws<InvalidDataException>(()=>Read("[int data]\n1 101 2 1 103 4 1 191 1"));
        Check.Throws<InvalidDataException>(()=>Read("[input item]\n101 0\n[output item]\n103 4"));
        Check.Throws<InvalidDataException>(()=>Read("[input item]\n101 1 102\n[output item]\n103 4"));
        return Task.CompletedTask;
    }

    // 全量回放只给内存快照准备恰好够用的材料。真实库的写入、失败回滚和重登另测。
    internal static async Task Replay(LocalPvfItemTemplates items)
    {
        var f=await QuestCinematicTests.Fixture.Create("drawing-catalog");
        var now=DateTimeOffset.UtcNow;
        var errors=new List<string>();
        int completed=0,failedRolls=0;
        foreach(var row in items.DrawingCatalog)
        {
            if(items.DrawingRecipe(row.Paper) is not {} recipe)continue;
            try
            {
                var actor=f.Account.Selected! with {Level=100,Job=(byte)System.Numerics.BitOperations.TrailingZeroCount((uint)recipe.JobMask)};
                if(recipe.SkillRules is {} rules)
                    actor=actor with {Gameplay=actor.Gameplay with {DrawingExperience=ImmutableDictionary<string,int>.Empty
                        .Add(recipe.Profession,rules.Limits[recipe.MakingLevel-1].Experience)}};
                var account=f.Account with {Selected=actor,Characters=[actor]};
                var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
                void Add(uint id,uint count)
                {
                    var template=items.Get(id)!;
                    if(template.Kind==LocalItemKind.Stackable)grants.Add(LocalGiftBoxRules.Grant(template,count,now));
                    else for(uint i=0;i<count;i++)grants.Add(new(template,1,new(12345,template.MaximumDurability)));
                }
                Add(recipe.Paper,1);
                if(recipe.Source!=0)Add(recipe.Source,1);
                long gold=0;
                foreach(var (id,count) in recipe.Materials)
                    if(id==0)gold+=count;else Add(id,count);
                var before=LocalAssetMutations.PlanChange(account,f.Assets,[],grants.ToImmutable(),new(Gold:gold),preferQuickSlots:false);
                // 持久化层通常在提交时分配实例 ID。这里单独构造一份与已落库背包等价的快照。
                before=LocalItemRules.WithItems(before,LocalItemRules.All(before)
                    .Select(i=>i.InstanceId==Guid.Empty?i with {InstanceId=Guid.NewGuid()}:i));
                ushort slot=before.Items.Single(i=>i.Template.TemplateId==recipe.Paper).Slot;
                void Attempt(int draw,bool success)
                {
                    LocalAssetsSnapshot after;
                    ImmutableArray<(ushort Slot,uint Count)> spent;
                    if(recipe.Source==0)
                    {
                        var plan=LocalDrawingCraft.Plan(account,before,null,slot,recipe,items.Get,now,max=>Math.Min(max-1,draw));
                        after=plan.Assets;spent=plan.Result.Spent;Check.Equal(success,plan.Result.Success);
                    }
                    else
                    {
                        var plan=LocalDrawingCraft.PlanEquipmentAssembly(account,before,null,slot,recipe,items.Get,now,draw);
                        after=plan.Assets;spent=plan.Result.Spent;Check.Equal(success,plan.Result.Success);
                    }
                    Check.Equal(f.Assets.Gold,after.Gold);
                    var products=LocalDrawingCraft.Products(before,after,spent);
                    if(success)
                    {
                        Check.True(products.All(p=>p.TemplateId==recipe.Product));
                        Check.Equal((long)recipe.ProductCount,products.Sum(p=>(long)p.Granted));
                    }
                    else
                    {
                        var expected=recipe.Failure.Where(p=>p.Id!=recipe.Source).GroupBy(p=>p.Id)
                            .ToDictionary(g=>g.Key,g=>g.Sum(p=>(long)p.Count));
                        var returned=products.GroupBy(p=>p.TemplateId).ToDictionary(g=>g.Key,g=>g.Sum(p=>(long)p.Granted));
                        Check.Equal(expected.Count,returned.Count);
                        Check.True(expected.All(p=>returned.GetValueOrDefault(p.Key)==p.Value));
                    }
                }
                Attempt(0,true);
                if(recipe.SuccessRate<10000){Attempt(9999,false);failedRolls++;}
                completed++;
            }
            catch(Exception ex){errors.Add(errors.Count==0?$"{recipe.Paper} {ex}":$"{recipe.Paper} {ex.GetType().Name} {ex.Message}");}
        }
        Console.WriteLine($"C25 PVF replay successes={completed} failureBranches={failedRolls} errors={errors.Count}");
        Check.Equal(228,failedRolls);
        if(errors.Count!=0)
        {
            File.WriteAllLines(Path.Combine(Program.Work,"drawing-catalog-errors.txt"),errors);
            throw new InvalidDataException(string.Join(Environment.NewLine,errors.Take(12)));
        }
    }
}
