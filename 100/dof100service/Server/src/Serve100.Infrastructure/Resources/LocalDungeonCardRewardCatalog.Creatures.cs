using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCardRewardCatalog
{
    private sealed record PreparedCreaturePool(ImmutableArray<LocalDungeonDropCandidate> Values);
    internal static ImmutableArray<LocalDungeonDropCandidate> PrepareCreatureCandidates(PvfResourceProvider resources)
        =>resources.Cached("card-creatures","all",()=>new PreparedCreaturePool(ReadCreatureCandidates(resources))).Values;
    private static ImmutableArray<LocalDungeonDropCandidate> ReadCreatureCandidates(PvfResourceProvider resources)
    {
        var result=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>();
        // Equipment indexes contain ordinary, creature and unsupported entries.
        // Do not infer type from a local path or replace a selected missing item.
        foreach(var entry in resources.ReadCommerceIndex("equipment").Entries)
        {
            try
            {
                string script=resources.ReadText(entry.Value,Budget);
                string type=LocalGameplayResourceText.Section(script,"equipment type").Trim();
                if(!System.Text.RegularExpressions.Regex.IsMatch(type,@"^`\[(?:creature|artifact red|artifact blue|artifact green)\]`(?:\s|$)"))continue;
                var candidate=LocalDungeonDropCatalog.ReadEquipmentCandidate(resources,checked((uint)entry.Key),entry.Value,script);
                if(candidate.Creature&&candidate.CreationWeight>0)result.Add(candidate);
            }
            catch(InvalidDataException){ }
        }
        return result.ToImmutable();
    }
}
