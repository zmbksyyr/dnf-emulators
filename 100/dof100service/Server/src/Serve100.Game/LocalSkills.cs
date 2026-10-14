using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSkillRequirement(ushort Id,byte Level);
public sealed record LocalSkillDefinition(ushort Id,bool Active,int RequiredLevel,int Interval,
    ImmutableArray<int> Maximum,ImmutableArray<int> GrowMaximum,ImmutableArray<int> Fitness,
    ImmutableArray<int> SecondFitness,ImmutableArray<int> SecondMaximum,ImmutableArray<int> Costs,
    ImmutableArray<LocalSkillRequirement> Prerequisites,byte FreeLevel,string SourceHash,bool OrdinarySp=true)
{
    public ImmutableArray<int> AwakeningMaximum { get; init; }=[];
    public int Cap(byte level,byte growType)
    {
        int grow=growType&15,stage=growType>>4;
        if((!Fitness.IsEmpty || !SecondFitness.IsEmpty) && !Fitness.Contains(grow) && !SecondFitness.Any(minimum=>stage>=minimum))return 0;
        int max=Indexed(Maximum,grow);
        if(GrowMaximum.Any(value=>value>0))max=Indexed(GrowMaximum,grow);
        else if(!AwakeningMaximum.IsEmpty)max=stage is >=1 and <=3 && grow<=5?AwakeningMaximum[(stage-1)*6+grow]:0;
        else if(!GrowMaximum.IsEmpty)max=0;
        if(!SecondMaximum.IsEmpty)max=Math.Min(max,Indexed(SecondMaximum,stage));
        return level<RequiredLevel ? 0 : Math.Min(byte.MaxValue,Math.Min(max,Interval==0 ? max : 1+(level-RequiredLevel)/Interval));
    }
    private static int Indexed(ImmutableArray<int> values,int index)=>values.Length==1 ? values[0] : index<values.Length ? values[index] : 0;
    public int Cost(int rank)=>rank>0 && !Costs.IsDefaultOrEmpty ? Costs[Math.Min(rank-1,Costs.Length-1)]
        : throw new InvalidDataException("Skill rank or cost is invalid");
}
public interface ILocalSkillCatalog
{
    LocalSkillDefinition? Get(byte job,ushort id);
    ImmutableArray<LocalLearnedSkill> Initial(byte job);
}
public sealed record LocalSkillTrainingEntry(ushort Id,byte Levels,bool Refund);
public sealed record LocalSkillTrainingRequest(byte Tree,byte Mode,ImmutableArray<LocalSkillTrainingEntry> Entries);
public sealed record LocalSkillTrainingPlan(ImmutableArray<LocalLearnedSkill> Skills,ushort Sp,ushort Tp,
    ImmutableArray<LocalLearnedSkill> Changed,byte Tree,byte Mode);
public sealed class LocalSkillRuleException(string message,ushort code) : InvalidOperationException(message)
{ public ushort Code { get; }=code; }

public static class LocalSkillsRules
{
    public static ImmutableArray<LocalLearnedSkill> SwapSlots(byte job,LocalGameplayProfile profile,byte tree,byte source,byte destination,
        ILocalSkillCatalog catalog,int contextIndex=-1,byte mode=0)
    {
        if(!profile.Initialized || tree is not (0 or 1 or 255) || !OrdinarySlot(source) || !OrdinarySlot(destination)
            || source==destination || contextIndex!=-1 || mode!=0)
            throw new LocalSkillRuleException("Unsupported tree or active slot move",7);
        Validate(profile.Skills);
        var from=profile.Skills.SingleOrDefault(s=>s.Slot==source);var to=profile.Skills.SingleOrDefault(s=>s.Slot==destination);
        if(from is null || catalog.Get(job,from.Id) is not {} fromDefinition
            || destination<14 && !fromDefinition.Active
            || to is not null && (catalog.Get(job,to.Id) is not {} toDefinition || source<14 && !toDefinition.Active)
            || job is 9 or 10 && (destination is 6 or 13 || to is not null && source is 6 or 13))
            throw new LocalSkillRuleException("Learned skills must remain compatible with their final shortcut positions",7);
        return profile.Skills.Select(s=>s==from?s with {Slot=destination}:s==to?s with {Slot=source}:s).ToImmutableArray();
    }
    private static bool OrdinarySlot(byte slot)=>slot<=11 || slot is >=14 and <=254;
    public static void Validate(ImmutableArray<LocalLearnedSkill> skills)
    {
        if(skills.IsDefault || skills.Length>255)throw new InvalidDataException("Invalid learned skill count");
        var ids=new HashSet<ushort>();var slots=new HashSet<ushort>();
        foreach(var skill in skills)
            if(skill is null || skill.Id==0 || skill.Level==0 || skill.Slot>254 || !ids.Add(skill.Id) || !slots.Add(skill.Slot))
                throw new InvalidDataException("Invalid or duplicate learned skill identity/slot");
    }
    public static LocalSkillTrainingPlan Train(byte job,byte level,LocalGameplayProfile profile,
        LocalSkillTrainingRequest request,ILocalSkillCatalog catalog)
    {
        if(!profile.Initialized || job>15 || level==0 || profile.Progression.GrowType>0x3f || (profile.Progression.GrowType&15)>5)
            throw new LocalSkillRuleException("Character gameplay is not initialized",7);
        if(request.Tree is not (0 or 1 or 255) || request.Mode!=0 || request.Entries.IsDefaultOrEmpty || request.Entries.Length>255
            || request.Entries.Any(e=>e is null || e.Id==0 || e.Levels==0) || request.Entries.Select(e=>e.Id).Distinct().Count()!=request.Entries.Length)
            throw new LocalSkillRuleException("Alternate trees/modes or invalid training batch are unsupported",7);
        Validate(profile.Skills);
        long sp=profile.Progression.Sp;
        var next=profile.Skills.ToList();var changed=ImmutableArray.CreateBuilder<LocalLearnedSkill>();
        var reserved=profile.Skills.Select(s=>s.Slot).ToHashSet();
        foreach(var entry in request.Entries)
        {
            var definition=catalog.Get(job,entry.Id) ?? throw new LocalSkillRuleException("Skill is absent from character job",21);
            ValidateDefinition(definition);
            if(!definition.OrdinarySp)throw new LocalSkillRuleException("Special/TP/fixed-level skills are unsupported",7);
            int index=next.FindIndex(s=>s.Id==entry.Id);var previous=index<0 ? null : next[index];
            int before=previous?.Level ?? 0,rank=entry.Refund ? before-entry.Levels : before+entry.Levels;
            if(entry.Refund)
            {
                if(previous is null || rank<definition.FreeLevel)throw new LocalSkillRuleException("Refund would remove a free grant or unpurchased rank",18);
                for(int i=rank+1;i<=before;i++)sp=checked(sp+definition.Cost(i));
            }
            else
            {
                if(rank>definition.Cap(level,profile.Progression.GrowType))throw new LocalSkillRuleException("Skill exceeds character level/profession maximum",217);
                for(int i=before+1;i<=rank;i++)sp=checked(sp-definition.Cost(i));
            }
            ushort slot=previous?.Slot ?? Allocate(reserved,definition.Active);reserved.Add(slot);
            var row=new LocalLearnedSkill(entry.Id,checked((byte)rank),slot);
            if(rank==0)next.RemoveAt(index);else if(index<0)next.Add(row);else next[index]=row;
            changed.Add(row);
        }
        // Final-set validation permits buying a prerequisite and its dependent together,
        // and prevents refunding a prerequisite while keeping its dependent.
        foreach(var row in next)
        {
            var definition=catalog.Get(job,row.Id) ?? throw new LocalSkillRuleException("Saved skill is absent from character job",7);
            foreach(var required in definition.Prerequisites)
                if(!next.Any(s=>s.Id==required.Id && s.Level>=required.Level))throw new LocalSkillRuleException("Required skill is not learned",19);
        }
        if(sp<0)throw new LocalSkillRuleException("Insufficient SP",18);
        if(sp>ushort.MaxValue)throw new LocalSkillRuleException("Refund exceeds SP wire capacity",18);
        var skills=next.OrderBy(s=>s.Id).ToImmutableArray();Validate(skills);
        return new(skills,(ushort)sp,profile.Progression.Tp,changed.ToImmutable(),request.Tree,request.Mode);
    }
    private static ushort Allocate(HashSet<ushort> used,bool active)
    {
        if(active)for(ushort i=0;i<12;i++)if(!used.Contains(i))return i;
        for(ushort i=102;i<=254;i++)if(!used.Contains(i))return i;
        throw new LocalSkillRuleException("No learned skill slot is available",7);
    }
    public static void ValidateDefinition(LocalSkillDefinition d)
    {
        if(d.Id==0 || d.RequiredLevel<1 || d.Interval<0 || d.Maximum.IsDefaultOrEmpty || d.Costs.IsDefaultOrEmpty
            || d.Maximum.Any(n=>n<0) || d.Costs.Any(n=>n<0) || d.GrowMaximum.IsDefault || d.SecondMaximum.IsDefault
            || d.Fitness.IsDefault || d.SecondFitness.IsDefault || d.Prerequisites.IsDefault || d.AwakeningMaximum.IsDefault
            || d.GrowMaximum.Any(n=>n<0) || d.SecondMaximum.Any(n=>n<0)
            || d.Fitness.Any(n=>n is <0 or >5) || d.SecondFitness.Any(n=>n is <0 or >3)
            || !d.AwakeningMaximum.IsEmpty && (d.AwakeningMaximum.Length!=18 || d.AwakeningMaximum.Any(n=>n<0))
            || d.Prerequisites.Any(p=>p.Id==0 || p.Level==0))throw new InvalidDataException("Unsupported PVF skill definition");
    }
}
