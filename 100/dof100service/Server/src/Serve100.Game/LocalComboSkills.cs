using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalComboGroup(ushort Root,ImmutableArray<ushort> Children);
public sealed record LocalComboChainSaveCommand(byte Page,byte Mode,ImmutableArray<LocalComboGroup> Groups):SessionCommand;

public sealed partial record LocalGameplayProfile
{
    // Native page indices are stable when the ordinary active and other builds swap.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<byte,ImmutableArray<LocalComboGroup>>? ComboChains {get;init;}
}

public static class LocalComboSkills
{
    public static ImmutableArray<LocalComboGroup> Learned(ImmutableArray<LocalComboGroup> groups,
        ImmutableArray<LocalLearnedSkill> skills,ILocalSkillCatalog catalog)
    {
        var learned=skills.Select(s=>s.Id).ToHashSet();
        learned.ExceptWith(groups.Select(g=>g.Root));
        return groups.Select(group=>new LocalComboGroup(group.Root,group.Children
            .Where(id=>learned.Remove(id)&&catalog.Get(9,id) is {Active:true}).ToImmutableArray())).ToImmutableArray();
    }

    public static LocalGameplayProfile Save(byte job,LocalGameplayProfile profile,LocalComboChainSaveCommand request,
        ILocalSkillCatalog catalog)
    {
        if(job!=9||!profile.Initialized||request.Page!=(profile.SkillStyles?.Active??0)||request.Mode!=0)
            throw new LocalSkillRuleException("Combination upload requires the active Dark Knight page",19);
        var preset=catalog.ComboPreset(job);
        if(preset.IsDefaultOrEmpty||request.Groups.IsDefault||request.Groups.Length!=preset.Length
            ||request.Groups.Any(g=>g.Children.IsDefault||g.Children.Length>6)
            ||!request.Groups.Select(g=>g.Root).Order().SequenceEqual(preset.Select(g=>g.Root).Order())
            ||preset.Any(g=>!profile.Skills.Any(s=>s.Id==g.Root)))
            throw new LocalSkillRuleException("Combination upload must name each learned root once",19);
        var groups=Learned(request.Groups.OrderBy(g=>g.Root).ToImmutableArray(),profile.Skills,catalog);
        var saved=profile.ComboChains??ImmutableDictionary<byte,ImmutableArray<LocalComboGroup>>.Empty;
        if(saved.TryGetValue(request.Page,out var previous)&&previous.Length==groups.Length
            &&previous.Zip(groups).All(p=>p.First.Root==p.Second.Root&&p.First.Children.SequenceEqual(p.Second.Children)))
            return profile;
        return profile with {ComboChains=saved.SetItem(request.Page,groups)};
    }

    internal static ImmutableArray<LocalLearnedSkill> Repair(ImmutableArray<LocalLearnedSkill> skills,ILocalSkillCatalog catalog)
    {
        if(skills.IsDefaultOrEmpty)return skills;
        var preset=catalog.ComboPreset(9);
        if(preset.IsDefaultOrEmpty)return skills;
        var rows=skills.ToList();
        var indices=skills.Select((s,i)=>(s.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
        bool changed=false;
        // Only the two known auto-filled layouts also need their ordinary keys corrected.
        bool Matches(ushort[] ids,int start)=>ids.Select((id,i)=>indices.TryGetValue(id,out int index)
            &&skills[index].Slot==start+i).All(x=>x);
        if(Matches([5,8,46,123,169,190,108,118,119,120,121,122],0)
            ||Matches([118,119,120,121,122,123],0)&&Matches([5,8,46,108,169,190],7))
        {
            var initial=catalog.Initial(9).ToDictionary(s=>s.Id,s=>s.Slot);
            // Reserve player-assigned positions (including later learned skills).
            ushort[] generated=[5,8,46,108,169,190,118,119,120,121,122,123];
            var taken=skills.Where(s=>!generated.Contains(s.Id)).Select(s=>s.Slot).ToHashSet();
            foreach(var (id,index) in indices)
            {
                if(!generated.Contains(id))continue;
                ushort slot=initial[id];
                while(taken.Contains(slot))slot++;
                if(slot>254)throw new LocalSkillRuleException("No free combination reserve slot",7);
                taken.Add(slot);
                rows[index]=rows[index] with {Slot=slot};
            }
            changed=true;
        }
        // A customized page keeps its other assignments. Swap only a misplaced
        // root and the skill occupying its dedicated button, including reserve slots.
        for(ushort slot=0;slot<preset.Length;slot++)
        {
            if(!indices.TryGetValue(preset[slot].Root,out int index)||rows[index].Slot==slot)continue;
            int other=rows.FindIndex(s=>s.Slot==slot);
            if(other>=0)rows[other]=rows[other] with {Slot=rows[index].Slot};
            rows[index]=rows[index] with {Slot=slot};
            changed=true;
        }
        return changed?rows.ToImmutableArray():skills;
    }
}
