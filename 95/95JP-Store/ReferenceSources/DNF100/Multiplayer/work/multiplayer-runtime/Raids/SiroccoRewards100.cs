using System.Collections.Immutable;
using static Dnf100.Multiplayer.Raids.RaidRewardPools100;

namespace Dnf100.Multiplayer.Raids;

internal sealed class SiroccoRewards100
{
    private sealed record Card(int Template,int Weight,int Style,ImmutableArray<Pool> Pools);
    private sealed record Phase(ImmutableArray<Card> Cards,RaidRewardCurrency100? Currency);
    private readonly Phase[] phases;

    internal SiroccoRewards100(ImmutableArray<SiroccoRaidPhase100> source,Func<int,IReadOnlyList<RaidResourceToken>> readItem,
        IReadOnlyList<RaidResourceToken> limits)
    {
        var account=ReadLimit(limits,"[top raid common coin limit]");
        var character=ReadLimit(limits,"[top raid common coin limit character]");
        if(source.Length!=2||account.Template!=character.Template||character.Cap>account.Cap||
           !StacksInAccountInventory(readItem(account.Template)))
            throw new InvalidDataException("CN100 Sirocco account currency terms differ");
        phases=source.Select((phase,index)=>ReadPhase(phase,index==1)).ToArray();

        Phase ReadPhase(SiroccoRaidPhase100 phase,bool final)
        {
            var rows=phase.BaseClearRewards;
            var cards=rows.Where(row=>row.Kind=="squad_item").ToArray();
            if(cards.Length==0||cards.Any(row=>row.RawA!=-1||row.RawD is <0 or >2||row.RawE!=0)||
               cards.Select(row=>row.ItemId).Distinct().Count()!=cards.Length||
               cards.Sum(row=>row.RawB)!=(final?10_000:100))
                throw new InvalidDataException("CN100 Sirocco squad reward table differs");
            RaidRewardCurrency100? currency=null;
            var party=rows.Where(row=>row.Kind=="party_card").ToArray();
            if(final)
            {
                if(party is not [{RawA:-1,RawB:100,RawD:0,RawE:0} card]||
                   ReadPools(readItem(card.ItemId)) is not [{Outcomes:[var coin]}]||
                   coin.Template!=account.Template||coin.Quantity>character.Cap)
                    throw new InvalidDataException("CN100 Sirocco final party card differs");
                currency=new(coin.Template,coin.Quantity,account.Cap,character.Cap);
            }
            else if(party.Length!=0)throw new InvalidDataException("CN100 Sirocco first phase has an unexpected party card");
            return new(cards.Select(row=>new Card(row.ItemId,row.RawB,row.RawD,ReadPools(readItem(row.ItemId)))).ToImmutableArray(),currency);
        }
    }

    internal RaidPlannedReward100[] Plan(int phase,IEnumerable<NativeTradeSelection> owners)
    {
        var source=phases[phase-1];
        int sum=source.Cards.Sum(card=>card.Weight);
        return owners.OrderBy(owner=>owner.Account).Select(owner=>
        {
            var selected=Pick(source.Cards,sum,card=>card.Weight);
            return new RaidPlannedReward100(owner,selected.Template,selected.Style,DrawItems(selected.Pools),source.Currency);
        }).ToArray();
    }

    internal (int[] Containers,int[] Items,RaidRewardCurrency100? Currency) Describe(int phase)
    {
        var source=phases[phase-1];
        return (source.Cards.Select(card=>card.Template).ToArray(),
            source.Cards.SelectMany(card=>card.Pools).SelectMany(pool=>pool.Outcomes)
                .Select(row=>row.Template).Distinct().Order().ToArray(),source.Currency);
    }
}
