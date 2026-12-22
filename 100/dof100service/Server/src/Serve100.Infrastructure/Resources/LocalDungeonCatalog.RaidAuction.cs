using System.Collections.Immutable;
using Serve100.Game;
using PvfText=Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog : ILocalRaidAuctionCatalog
{
    public ImmutableArray<LocalRaidLot> DrawAuction(int chaos,Func<int,int> roll)
    {
        if(chaos==0)return [];
        string raid=resources.ReadText("contents/2021/ozma_raid/etc/ozma.etc",Budget);
        string tier=PvfText.Blocks(PvfText.Section(raid,"BIDDING REWARD COUNT"),"HARD").Single(
            row=>row.StartsWith(chaos.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal));
        var counts=PvfText.Integers(PvfText.Section(tier,"RATE LIST"));
        int lots=counts[Pick(counts,0,2,roll(100_000))];
        string phase=PvfText.Blocks(raid,"PHASE")[1];
        const string tag="`bidding_item`";
        var reward=PvfText.Blocks(PvfText.Section(phase,"CLEAR REWARD ITEM"),"STATE REWARD")
            .Where(row=>row.StartsWith(tag,StringComparison.Ordinal)).Select(row=>PvfText.Integers(row[tag.Length..]))
            .Single(fields=>fields[0]==chaos);
        var stackable=resources.ReadCommerceIndex("stackable").Entries;
        var pool=resources.ReadText(stackable[(uint)reward[2]],Budget);
        var items=PvfText.Integers(PvfText.Section(PvfText.Section(pool,"booster info"),"etc"));
        var result=ImmutableArray.CreateBuilder<LocalRaidLot>(lots);
        for(int i=0;i<lots;i++)
        {
            int at=Pick(items,1,3,roll(1_000_000));
            uint id=(uint)items[at];
            string path=stackable[id],text=resources.ReadText(path,Budget);
            var template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Probe(path).Sha256,lotteryCatalogSource:true);
            int opening=PvfText.Scalar(text,"bidding start price",0);
            if(opening<100)throw new InvalidDataException("Missing Ozma auction opening price");
            result.Add(new(template,(uint)items[at+2],opening));
        }
        itemTemplates?.RegisterGiftTemplates(result.Select(row=>row.Template).DistinctBy(t=>t.TemplateId));
        return result.MoveToImmutable();
    }

    private static int Pick(ImmutableArray<int> values,int first,int step,int roll)
    {
        for(int i=first;i<values.Length;i+=step)if((roll-=values[i+1])<0)return i;
        throw new InvalidDataException("Incomplete Ozma auction weights");
    }
}
