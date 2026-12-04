using System.Text.Json;

namespace Dnf100.Multiplayer.Raids;

internal static class OzmaBiddingChecks
{
    internal static void Wire()
    {
        using var wire=new NativeWire(Enumerable.Range(0,334).Select(i=>(byte)i).ToArray());
        const ushort bid=RaidBiddingClient100Wire.BidOpcode;
        var manual=Convert.FromHexString("01902C1100");
        byte[] frame=wire.EncodeRequest(bid,1,manual);
        Check(RaidBiddingClient100Wire.ReadBid(wire.Decode(bid,frame.AsSpan(13)))==new RaidBiddingClient100Wire.BidRequest(true,1_125_520),
            "C1901 manual bid amount and padding");
        manual[0]=0;
        Check(RaidBiddingClient100Wire.ReadBid(manual)==new RaidBiddingClient100Wire.BidRequest(false,1_125_520),"C1901 automatic bid flag");
        Reject(()=>RaidBiddingClient100Wire.ReadBid([0,1,0,0]));
        Reject(()=>RaidBiddingClient100Wire.ReadBid([0,1,0,0,0,1]));
        Reject(()=>RaidBiddingClient100Wire.ReadBid([2,1,0,0,0]));
        Reject(()=>RaidBiddingClient100Wire.ReadBid([0,0,0,0,128]));
        Reject(()=>RaidBiddingClient100Wire.ReadBid([0,0,0,0,0]));
        Reject(()=>RaidBiddingClient100Wire.ReadBid([..manual,..new byte[16]]));
        Check(RaidBiddingClient100Wire.Start(1047,9,1_000_000).AsSpan().SequenceEqual(
            Convert.FromHexString("170400000900000040420F00")),"N2067 three fields");
        Check(RaidBiddingClient100Wire.Items([new(1047,2),new(1062,3,1)]).AsSpan().SequenceEqual(
            Convert.FromHexString("02000000170400000200000000260400000300000001")),"N2068 packed item rows");
        Check(RaidBiddingClient100Wire.JoinState([new(3,true),new(5,false)]).AsSpan().SequenceEqual(
            Convert.FromHexString("02000000030001050000")),"N2069 participant widths");
        Check(RaidBiddingClient100Wire.BidUpdate(5,"小魔女",1,1_125_520,10,1_125_520,RaidBiddingClient100Wire.BidStatus.Sold)
            .AsSpan().SequenceEqual(Convert.FromHexString("01050006000000D0A1C4A7C5AE01902C11000A000000902C110001")),"C1901 SOLD with CP936 character name");
        Check(RaidBiddingClient100Wire.BidUpdate(0,null,2,0,0,0,RaidBiddingClient100Wire.BidStatus.Unsold)
            .AsSpan().SequenceEqual(Convert.FromHexString("010000000000000200000000000000000000000002")),"C1901 UNSOLD with empty name block");
        Reject(()=>RaidBiddingClient100Wire.JoinState([new(5,true),new(5,false)]));
        Reject(()=>RaidBiddingClient100Wire.Items([new(1047,0)]));
        Reject(()=>RaidBiddingClient100Wire.BidUpdate(0,null,1,100,0,100,RaidBiddingClient100Wire.BidStatus.Sold));
        Reject(()=>RaidBiddingClient100Wire.BidUpdate(18,"",0,100,0,100,RaidBiddingClient100Wire.BidStatus.Leading));
        Reject(()=>RaidBiddingClient100Wire.BidUpdate(18,new string('名',16),0,100,0,100,RaidBiddingClient100Wire.BidStatus.Leading));
        Console.WriteLine(JsonSerializer.Serialize(new{ozmaBiddingWirePassed=true,bid,notices=new[]{2067,2068,2069},
            matchedOriginalReaders=true,assetWrites=false,originalClientUiTested=false}));
    }

    internal static void Resources(string raidPath,string poolFolder)
    {
        var raid=RaidResourceTokens.Read(raidPath);
        string clientFile=File.ReadAllText(Path.Combine(poolFolder,"contents_2021_ozma_raid_etc_biddingsystem.cos.txt"));
        var pools=new Dictionary<int,RaidResourceToken[]>();
        var rules=OzmaBiddingRules.Read(raid,clientFile,LoadPool);
        Check((rules.StartDelay,rules.BreakTime,rules.WaitTime,rules.WarningTime,rules.MailDays)==(30,15,18,2,15),
            "Live CN100 resource timing");
        Check(pools.Keys.Order().SequenceEqual(Enumerable.Range(490021318,3)),"Final phase configured booster IDs");
        int[] first=[490021626,490021745,490021746],last=[490021387,490021751,490021751];
        Check(rules.Draw(0,_=>throw new InvalidDataException("Chaos zero used the raid loot RNG")).IsEmpty,"Chaos zero offers no lots");
        for(int chaos=1;chaos<=3;chaos++)
        {
            var minimum=rules.Draw(chaos,_=>0);
            Check(minimum.Length==chaos&&minimum.All(x=>x.Template==first[chaos-1]&&x.Count==1),"First weighted choice for this tier");
            var maximum=rules.Draw(chaos,total=>total-1);
            Check(maximum.Length==chaos+2&&maximum.All(x=>x.Template==last[chaos-1]&&x.Count==1),"Last weighted choice for this tier");
            var middle=rules.Draw(chaos,total=>total==100_000?50_000:0);
            Check(middle.Length==chaos+1,"Lot-count probability boundary");
        }
        var price=rules.Client;
        Check(price.WindowSeconds==15&&price.MinimumOpeningGold==100&&price.BidMultiplier==1.05m&&price.MinimumRaiseGold==10_000,
            "Original client price terms");
        Check(price.MinimumOffer(100,0)==100&&price.MinimumOffer(100,100_000)==110_000&&
            price.MinimumOffer(100,1_000_001)==1_050_002&&price.MinimumOffer(100,int.MaxValue) is null,
            "C1901 opening, floor, rounded increase and cap");
        Reject(()=>price.MinimumOffer(99,0));
        Reject(()=>rules.Draw(1,total=>total));
        Reject(()=>OzmaBiddingRules.Read(raid,clientFile,id=>LoadPool(id)[..^5]));
        Reject(()=>OzmaBiddingRules.Read(raid,clientFile.Replace("[bidding break time] 15","[bidding break time] 1",StringComparison.Ordinal),LoadPool));
        Console.WriteLine(JsonSerializer.Serialize(new{ozmaBiddingResourcesPassed=true,
            delays=new[]{rules.StartDelay,rules.BreakTime,rules.WaitTime,rules.WarningTime},rules.MailDays,
            poolTemplates=pools.Keys.Order(),weightedBoundaries=true,configuredTiers=new[]{1,2,3},price,minimumOfferChecked=true,
            actualPvfTokens=true,assetWrites=false,raidClearTested=false}));

        RaidResourceToken[] LoadPool(int id)
        {
            if(!pools.TryGetValue(id,out var tokens))
            {
                tokens=RaidResourceTokens.Read(Path.Combine(poolFolder,FormattableString.Invariant($"stackable_490021001_chn_{id}.stk.json")));
                pools.Add(id,tokens);
            }
            return tokens;
        }
    }

    private static void Reject(Action parse)
    {
        try{parse();}
        catch(InvalidDataException){return;}
        throw new InvalidDataException("An invalid Ozma auction case was accepted");
    }

    private static void Check(bool value,string name)
    {
        if(!value)throw new InvalidDataException(name);
    }
}
