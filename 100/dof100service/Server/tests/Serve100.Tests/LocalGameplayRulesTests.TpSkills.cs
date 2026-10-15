using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    internal static IEnumerable<(string,Func<Task>)> TpSkillCases()
    {
        yield return("Gameplay TP grammar separate balances final prerequisites refunds reset and replacement",TpSkills);
        yield return("Gameplay TP insufficient points caps invalid costs and protected ranks reject atomically",TpSkillRefusals);
    }
    internal sealed class TpSkillsCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job!=0?null:id switch
        {
            10=>new(id,true,1,0,[5],[],[],[],[],[10],[],0,"SYNTHETIC"),
            20=>new(id,false,1,0,[3],[],[],[],[],[0],[new(10,1)],0,"SYNTHETIC",false){TpCosts=[1,2,3]},
            _=>null
        };
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public bool SupportsBranch(byte job,byte grow)=>job==0 && grow is 1 or 2;
    }
    private static LocalGameplayProfile TpProfile(ushort tp=6)=>Profile(20) with
        {Skills=[],Progression=Profile(20).Progression with {Tp=tp,GrowType=1}};
    private static LocalGameplayProfile ApplyTp(LocalGameplayProfile before,LocalSkillTrainingPlan plan)=>before with
        {Skills=plan.Skills,Progression=before.Progression with {Sp=plan.Sp,Tp=plan.Tp}};
    private static Task TpSkills()
    {
        const string text="[type]\n`[passive]`\n[required level]\n50\n[maximum level]\n5\n[feature skill type]\n1\n[special purchase cost]\n1 2\n[/special purchase cost]\n";
        var parsed=LocalSkillCatalog.Parse(20,text);
        Check.True(parsed.UsesTp && parsed.Purchasable && !parsed.OrdinarySp);
        Check.Equal(1,parsed.TpCost(1));Check.Equal(2,parsed.TpCost(5));Check.Equal(0,parsed.Cost(2));
        var catalog=new TpSkillsCatalog();var before=TpProfile();
        foreach(byte mode in new byte[]{0,1})
        {
            var learned=LocalSkillsRules.Train(0,100,before,new(0,mode,[new(20,3,false),new(10,1,false)]),catalog);
            Check.Equal((ushort)10,learned.Sp);Check.Equal((ushort)0,learned.Tp);
            var after=ApplyTp(before,learned);
            var partial=LocalSkillsRules.Train(0,100,after,new(1,0,[new(20,2,true)]),catalog);
            Check.Equal((ushort)5,partial.Tp);Check.Equal(learned.Sp,partial.Sp);
            var reset=LocalSkillResetRules.Reset(0,100,after,0,catalog);
            Check.True(reset.Skills.IsEmpty);Check.Equal((ushort)20,reset.Sp);Check.Equal((ushort)6,reset.Tp);
            var repeat=LocalSkillResetRules.Reset(0,100,ApplyTp(after,reset),1,catalog);
            Check.True(repeat.Changed.IsEmpty);Check.Equal(reset.Tp,repeat.Tp);
            var replacement=LocalClassReplacementSkills.Replace(0,100,after,2,catalog);
            Check.True(replacement.Skills.IsEmpty);Check.Equal((ushort)20,replacement.Progression.Sp);Check.Equal((ushort)6,replacement.Progression.Tp);
            SkillError(19,()=>LocalSkillsRules.Train(0,100,after,new(0,0,[new(10,1,true)]),catalog));
        }
        Check.Equal((ushort)6,before.Progression.Tp);Check.True(before.Skills.IsEmpty);
        return Task.CompletedTask;
    }
    private static Task TpSkillRefusals()
    {
        var catalog=new TpSkillsCatalog();var before=TpProfile();
        SkillError(18,()=>LocalSkillsRules.Train(0,100,TpProfile(5),new(0,1,[new(10,1,false),new(20,3,false)]),catalog));
        SkillError(217,()=>LocalSkillsRules.Train(0,100,before,new(0,0,[new(10,1,false),new(20,4,false)]),catalog));
        SkillError(19,()=>LocalSkillsRules.Train(0,100,before,new(0,0,[new(20,1,false)]),catalog));
        var paid=ApplyTp(before,LocalSkillsRules.Train(0,100,before,new(0,0,[new(10,1,false),new(20,1,false)]),catalog));
        var overflow=paid with {Progression=paid.Progression with {Tp=ushort.MaxValue}};
        SkillError(18,()=>LocalSkillResetRules.Reset(0,100,overflow,0,catalog));
        SkillError(18,()=>LocalClassReplacementSkills.Replace(0,100,overflow,2,catalog));
        SkillError(18,()=>LocalSkillsRules.Train(0,100,paid,new(0,0,[new(20,2,true)]),catalog));
        var tp=catalog.Get(0,20)!;
        Check.Throws<InvalidDataException>(()=>LocalSkillsRules.ValidateDefinition(tp with {OrdinarySp=true}));
        Check.Throws<InvalidDataException>(()=>LocalSkillsRules.ValidateDefinition(tp with {TpCosts=[-1]}));
        Check.Throws<InvalidDataException>(()=>LocalSkillsRules.ValidateDefinition(tp with {Costs=[10]}));
        var free=new DefinitionSkillsCatalog(catalog.Get(0,10)!,tp with {FreeLevel=1});
        SkillError(18,()=>LocalSkillsRules.Train(0,100,paid,new(0,0,[new(20,1,true)]),free));
        foreach(string extra in new[]{"[fixed level skill]\n","[feature skill type]\n2\n"})
        {
            var special=LocalSkillCatalog.Parse(30,"[type]\n`[passive]`\n[required level]\n1\n[maximum level]\n5\n[special purchase cost]\n2\n[/special purchase cost]\n"+extra);
            Check.True(!special.Purchasable);
            SkillError(217,()=>LocalSkillsRules.Train(0,100,before,new(0,0,[new(30,1,false)]),new DefinitionSkillsCatalog(special)));
        }
        Check.True(before.Skills.IsEmpty);Check.Equal((ushort)6,before.Progression.Tp);
        return Task.CompletedTask;
    }
}
