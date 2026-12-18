using System.Collections.Immutable;
using static Dnf100.Multiplayer.Raids.RaidRewardPools100;

namespace Dnf100.Multiplayer.Raids;

internal sealed record OzmaRewardCard100(int Template,int Weight,int Style,ImmutableArray<Pool> Pools);

internal sealed record OzmaRewardPhase100(int MinimumClears,ImmutableArray<OzmaRewardCard100> SquadCards,
    ImmutableArray<OzmaRewardCard100> PartyCards,ImmutableArray<OzmaRewardCard100> ChaosThreeCards,
    ImmutableArray<OzmaRewardCard100> PrivilegeCards);

internal sealed record OzmaRewardCards100(ImmutableArray<OzmaRewardPhase100> Phases,int Currency,int Quantity,
    int AccountCap,int CharacterCap)
{
    internal RaidPlannedReward100[] PlanRegular(int phase,IEnumerable<NativeTradeSelection> seats)
    {
        var cards=Phases[phase-1].SquadCards;
        int total=cards.Sum(card=>card.Weight);
        RaidRewardCurrency100? coin=phase==2?new(Currency,Quantity,AccountCap,CharacterCap):null;
        return seats.OrderBy(seat=>seat.Account).Select(seat=>{
            var card=Pick(cards,total,row=>row.Weight);
            return new RaidPlannedReward100(seat,card.Template,card.Style,DrawItems(card.Pools),coin);
        }).ToArray();
    }

    internal static OzmaRewardCards100 Read(OzmaRaidDefinition raid,Func<int,IReadOnlyList<RaidResourceToken>> readItem,
        IReadOnlyList<RaidResourceToken> limits)
    {
        var account=ReadLimit(limits,"[top raid common coin limit]");
        var character=ReadLimit(limits,"[top raid common coin limit character]");
        if(account.Template!=character.Template||character.Cap>account.Cap||raid.Phases.Length!=2||
           !StacksInAccountInventory(readItem(account.Template)))
            throw new InvalidDataException("CN100 Ozma currency limits or phase count differ");

        var phases=raid.Phases.Select((phase,index)=>new OzmaRewardPhase100(phase.MinimumClears,
            Cards(phase,"squad_item",-1,index==0?100:10_000),Cards(phase,"party_card",-1,index==0?0:100),
            Cards(phase,"party_card",3,index==0?0:100_000),Cards(phase,"privilege_card",-1,index==0?0:100))).ToImmutableArray();
        var final=phases[1];
        var coinPools=final.PartyCards.Concat(final.ChaosThreeCards)
            .Select(card=>card.Pools.Where(pool=>pool.Outcomes.Any(row=>row.Template==account.Template)).ToArray()).ToArray();
        if(coinPools.Length==0||coinPools.Any(pools=>pools is not [{Outcomes:[var coin]}]||coin.Template!=account.Template)||
           coinPools.Select(pools=>pools[0].Outcomes[0].Quantity).Distinct().ToArray() is not [int quantity]||
           quantity>character.Cap)
            throw new InvalidDataException("CN100 Ozma final party cards have inconsistent currency terms");
        return new(phases,account.Template,quantity,account.Cap,character.Cap);

        ImmutableArray<OzmaRewardCard100> Cards(OzmaRaidPhase phase,string kind,int grade,int expectedWeight)
        {
            var rows=phase.Rewards.Where(row=>row.Kind==kind&&row.RawA==grade).ToArray();
            if(rows.Sum(row=>row.RawB)!=expectedWeight||rows.Any(row=>row.RawD>2)||
               rows.Select(row=>row.ItemId).Distinct().Count()!=rows.Length)
                throw new InvalidDataException("CN100 Ozma card table differs for "+kind);
            return rows.Select(row=>new OzmaRewardCard100(row.ItemId,row.RawB,row.RawD,ReadPools(readItem(row.ItemId))))
                .ToImmutableArray();
        }
    }
}
