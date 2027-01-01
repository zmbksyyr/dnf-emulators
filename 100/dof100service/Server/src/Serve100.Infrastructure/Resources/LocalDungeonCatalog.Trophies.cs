using System.Collections.Immutable;
using Serve100.Game;
using PvfText=Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private readonly Lazy<LocalRaidTrophyCatalog> _trophies=new(()=>ReadTrophies(resources));
    public LocalRaidTrophyCatalog Trophies=>_trophies.Value;

    private static LocalRaidTrophyCatalog ReadTrophies(PvfResourceProvider source)
    {
        var pools=ImmutableDictionary.CreateBuilder<uint,LocalRaidTrophyPool>();
        var offers=ImmutableDictionary.CreateBuilder<uint,LocalRaidTrophyOffer>();
        var stacks=source.ReadCommerceIndex("stackable").Entries;
        const string tag="`trophy_shop`";
        LocalRaidTrophyOffer Offer(uint sku)
        {
            var text=source.ReadText(stacks[sku],Budget);
            if(PvfText.Integers(PvfText.Section(text,"need material")) is not [10308807,>0 and var price])
                throw new InvalidDataException("Raid trophy requires an explicit Song price");
            uint item=sku,count=1;
            if(text.Contains("[instantly open]",StringComparison.Ordinal))
            {
                var booster=PvfText.Section(text,"booster info");
                if(PvfText.Integers(PvfText.Section(booster,"etc")) is not [1,>0 and var id,10000,>0 and var quantity])
                    throw new InvalidDataException("Unknown raid trophy delivery");
                item=(uint)id;count=(uint)quantity;
            }
            else if(sku!=10316048||PvfText.Scalar(text,"weekly delete item",0)!=4)
                throw new InvalidDataException("Unknown weekly raid trophy");
            var path=stacks[item];
            var template=LocalPvfGiftItemTemplates.Parse(item,false,source.ReadText(path,Budget),source.Probe(path).Sha256,
                lotteryCatalogSource:item==10316048);
            return new(sku,(uint)price,template,count);
        }
        void Read(string path,uint ticket,ImmutableArray<uint> finals,string cost="ENTRY COST",string phase="PHASE")
        {
            string raid=source.ReadText(path,Budget);
            if(PvfText.Integers(PvfText.Section(raid,cost)) is not [var price,1]||price!=ticket)
                throw new InvalidDataException("Raid trophy entrance mismatch");
            string table=PvfText.Section(PvfText.Blocks(raid,phase)[^1],"CLEAR REWARD ITEM");
            var choices=ImmutableArray.CreateBuilder<(int Weight,int Sku)>();
            foreach(string row in PvfText.Blocks(table,"STATE REWARD").Where(r=>r.StartsWith(tag,StringComparison.Ordinal)))
            {
                var fields=PvfText.Integers(row[tag.Length..]);
                if(fields is not ([-1,>0,_,0] or [-1,>0,_,0,0])||fields[2] is 0 or < -1)
                    throw new InvalidDataException("Invalid raid trophy row");
                int sku=fields[2];
                if(sku>0&&!offers.ContainsKey((uint)sku))offers.Add((uint)sku,Offer((uint)sku));
                choices.Add((fields[1],sku));
            }
            if(choices.Count<2||!choices.Any(r=>r.Sku==-1))throw new InvalidDataException("Missing raid trophy pool");
            pools.Add(ticket,new(ticket,finals,choices.ToImmutable()));
        }
        // 只接入本服已支持的普通攻坚终局。希洛克困难单独成池，引导和小队表不接入。
        Read("etc/raid/prey/prey.etc",10308560,[5003]);
        Read("etc/raid/fiendwar_kr/fiendwar.etc",10306760,[291100339,291100364]);
        Read("etc/raid/siroco/siroco.etc",LocalSirocoRun.NormalTicket,[100000269,100000270,100000271]);
        Read("etc/raid/siroco/siroco.etc",LocalSirocoRun.HardTicket,[100000367,100000368,100000369],"HARD ENTRY COST","RAID PHASE OF HARDMODE");
        Read("contents/2021/ozma_raid/etc/ozma.etc",LocalOzmaGuide.Ticket,LocalOzmaRun.NormalThrones);
        return new(pools.ToImmutable(),offers.ToImmutable());
    }
}
