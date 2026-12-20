using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MercenaryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mercenary request tails, recruitment rows and native status order",Packets);
        yield return("Mercenary token, ruby, gold and free recruitment rules preserve refused state",Recruitment);
        yield return("Mercenary native document retains other roles, calendar fields and active records",NativeDocument);
        yield return("Adventure trait rules support captured stamina level one and initialize only",Traits);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual mercenary PVF pool, prices and grade thresholds",Actual);
    }

    private static Task Packets()
    {
        Check.Equal(0,LocalMercenaryPackets.Read(1800,[0]));
        Check.Equal(2,LocalMercenaryPackets.Read(1801,[2,0,0,0]));
        Check.Equal(0,LocalMercenaryPackets.Read(1805,[]));
        Check.Equal(2,LocalMercenaryPackets.Read(1406,[3,73,106,157,0,2,0,0,0]));
        Check.Equal(-1,LocalMercenaryPackets.Read(1406,[3,74,106,157,0,2,0,0,0]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.Read(1801,[1,0,0]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.Read(1805,[0]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.Read(1406,[3,73,106,157,0,1,0,0,0,1]));
        Check.Bytes([0,1,0],LocalMercenaryPackets.Reply(1801,false));
        Check.Bytes([1,10,0,0,0],LocalMercenaryPackets.Reply(1805,true,10));
        Check.Bytes([1,1,0,0,0,239,3,0,0,1,0,0,0,7,0,0,0,4,0,0,0,1],
            LocalMercenaryPackets.Recruited([(1007,1,7,4,true)]));
        var frames=LocalMercenaryPackets.State([(1007,1,7,4,2,801),(2,0,0,2,1,401)],17,1,true,
            [(25,"A",1,3,4,1,15)],2000000000,true,4,0);
        Check.True(frames.Select(f=>f.Op).SequenceEqual(new ushort[]{1880,1882,1879,1883,1969,1970,1878,1881}));
        Check.True(frames.Select(f=>f.Body.Length).SequenceEqual(new[]{77,146,442,11,8020,2048,12,140}));
        Check.Equal((byte)'A',frames[0].Body[17]);
        Check.Equal(25,BitConverter.ToInt32(frames[0].Body,9));
        Check.Equal(2,BitConverter.ToInt32(frames[1].Body,13));
        Check.Equal(1007,BitConverter.ToInt32(frames[1].Body,82));
        Check.Equal(801,BitConverter.ToInt32(frames[1].Body,130));
        Check.Bytes([17,0,0,0,1,0,0,0,1,1,1],frames[3].Body);
        Check.Equal(30001,BitConverter.ToInt32(frames[4].Body,20));
        Check.Equal(30008,BitConverter.ToInt32(frames[4].Body,4028));
        Check.Equal(2000000000L,BitConverter.ToInt64(frames[4].Body,4036));
        var empty=LocalMercenaryPackets.State([],0,0,false,[],2000000000,false,0,0);
        Check.Equal(6,empty.Length);
        Check.Bytes(new byte[8],empty[1].Body);
        return Task.CompletedTask;
    }

    private static Task Recruitment()
    {
        LocalMercenaryRules rules=new([new(6,7,4)],[8000,1500,450,50],[1,3,5,7],[400,800,1200,1600],
            [[11],[22],[33],[44]],1,100,1,2000,1,10,100,1000,50,20);
        var now=new DateTimeOffset(2026,4,2,5,59,59,TimeSpan.FromHours(8));
        var original=JsonSerializer.Deserialize<LocalMercenaryState>("""{"Normal":{"Tokens":990},"Runs":[{"Region":12}]}""")!;
        var daily=LocalMercenary.Apply(original,1805,0,5000,now,rules)!;
        Check.Equal(10,daily.AddedTokens);
        Check.Equal(1000,daily.State.Tokens);
        Check.Equal(0,LocalMercenary.Apply(daily.State,1805,0,5000,now,rules)!.AddedTokens);
        Check.True(LocalMercenary.Apply(daily.State,1406,21,5000,now,rules)==null);
        var shop=LocalMercenary.Apply(daily.State,1406,20,5000,now,rules)!;
        Check.Equal(20,shop.State.Rubies);
        Check.Equal(0,shop.State.Tokens);
        Check.Equal(20,shop.State.Bought);
        Check.Equal(990,original.Tokens);
        var gold=LocalMercenary.Apply(shop.State,1801,2,5000,now,rules,_=>0)!;
        Check.Equal(3000u,gold.Gold);
        Check.Equal(11,gold.Draws.Length);
        Check.Equal(10,gold.Draws.Count(d=>d.Duplicate));
        Check.Equal(10,gold.State.Capsules);
        Check.Equal(1,gold.State.Roles.Length);
        Check.True(LocalMercenary.Apply(gold.State,1801,2,3000,now,rules)==null);
        Check.True(LocalMercenary.Apply(shop.State,1801,2,1999,now,rules)==null);
        Check.True(LocalMercenary.Apply(shop.State,1801,3,5000,now,rules)==null);
        Check.True(LocalMercenary.Apply(gold.State with {Capsules=100},1801,0,3000,now,rules,_=>0)==null);
        var free=LocalMercenary.Apply(gold.State,1801,1,3000,now,rules,_=>0)!;
        Check.True(free.State.FreeRecruit);
        Check.Equal(20,free.State.Rubies);
        var restored=JsonSerializer.Deserialize<LocalMercenaryState>(JsonSerializer.Serialize(free.State))!;
        Check.Equal(12,restored.Extra!["Runs"][0].GetProperty("Region").GetInt32());
        Check.True(LocalMercenary.Apply(restored with {Rubies=9},1801,1,3000,now,rules)==null);
        var multi=LocalMercenary.Apply(restored,1801,1,3000,now,rules,_=>0)!;
        Check.Equal(10,multi.State.Rubies);
        var single=LocalMercenary.Apply(multi.State,1801,0,3000,now,rules,n=>n==10000?8000:0)!;
        Check.Equal(9,single.State.Rubies);
        Check.Equal(1007,single.Draws.Single().Id);
        Check.Equal((2,802),rules.Project(single.State.Roles.Last() with {Experience=22}));
        var next=LocalMercenary.Apply(single.State,1805,0,3000,now.AddSeconds(1),rules)!;
        Check.Equal(100,next.AddedTokens);
        Check.Equal(0,next.State.GoldRecruits);
        Check.True(next.State.FreeRecruit);
        Check.True(LocalMercenary.Apply(next.State,1406,1,3000,now.AddSeconds(1),rules)==null);
        Check.Equal(0,LocalMercenary.Current(next.State,now.AddMonths(1)).Bought);
        Check.Throws<InvalidDataException>(()=>LocalMercenary.Current(next.State,now));
        return Task.CompletedTask;
    }

    private static Task NativeDocument()
    {
        const string json="""
            {"Week":1797498562,"Day":20261218,"Normal":{"Tokens":100,"LoginDay":20261217,"LimitedClears":1},
             "Roles":[{"Id":7,"Character":852,"Template":0,"Creation":"AB","Grade":4,"Experience":450},
                      {"Id":7,"Character":0,"Template":6,"Job":7,"Branch":4,"Grade":0,"Experience":120,"ReadyAt":912}],
             "Traits":[42],"GoldRecruits":1}
            """;
        LocalMercenaryRules rules=new([new(6,7,4)],[8000,1500,450,50],[1,3,5,7],[400,800,1200,1600],
            [[11],[22],[33],[44]],1,100,1,2000,1,10,100,1000,50,20);
        var state=JsonSerializer.Deserialize<LocalMercenaryState>(json)!;
        var now=new DateTimeOffset(2026,12,18,8,0,0,TimeSpan.FromHours(8));
        var daily=LocalMercenary.Apply(state,1805,0,3000,now,rules)!.State;
        Check.Equal(200,daily.Tokens);
        Check.Equal(20261218,daily.LoginDay);
        Check.True(LocalMercenary.Apply(daily,1801,2,3000,now,rules)==null);
        var bought=LocalMercenary.Apply(daily,1406,2,3000,now,rules)!.State;
        var result=LocalMercenary.Apply(bought,1801,0,3000,now,rules,_=>0)!;
        Check.True(result.Draws.Single().Duplicate);
        Check.Equal(6,result.State.Summoned.Single().CharacterId);
        Check.Equal(2,result.State.Roles.Length);
        var saved=JsonSerializer.SerializeToElement(result.State);
        Check.Equal(1797498562,saved.GetProperty("Week").GetInt32());
        Check.Equal(20261218,saved.GetProperty("Day").GetInt32());
        Check.Equal(1,saved.GetProperty("S9A1RubyBalance").GetInt32());
        Check.Equal(100,saved.GetProperty("Normal").GetProperty("Tokens").GetInt32());
        Check.Equal(1,saved.GetProperty("Normal").GetProperty("LimitedClears").GetInt32());
        Check.Equal(42,saved.GetProperty("Traits")[0].GetInt32());
        Check.Equal("AB",saved.GetProperty("Roles")[0].GetProperty("Creation").GetString());
        Check.Equal(852,saved.GetProperty("Roles")[0].GetProperty("Character").GetInt32());
        Check.Equal(6,saved.GetProperty("Roles")[1].GetProperty("Template").GetInt32());
        Check.Equal(912L,saved.GetProperty("Roles")[1].GetProperty("ReadyAt").GetInt64());
        return Task.CompletedTask;
    }

    private static Task Traits()
    {
        var empty=new LocalAdventureArad();
        Check.Equal(0L,empty.Points);
        Check.True(empty.Traits.SequenceEqual([0,0,0,0]));
        var applied=LocalAdventureAradRules.Apply(empty,1)!;
        Check.True(applied.Traits.SequenceEqual([1,0,0,0]));
        Check.Equal(1L,applied.Points);
        Check.True(LocalAdventureAradRules.Apply(applied,1)==null);
        foreach(int argument in new[]{-1,0,2,3,5})Check.True(LocalAdventureAradRules.Apply(empty,argument)==null);
        var initialized=LocalAdventureAradRules.Apply(applied,4)!;
        Check.True(initialized.Traits.SequenceEqual([0,0,0,0]));
        Check.Equal(0L,LocalAdventureAradRules.Apply(initialized,4)!.Points);
        // Unknown top-level fields survive apply and initialize; only Traits is replaced.
        var native=JsonSerializer.Deserialize<LocalAdventureArad>(
            """{"Traits":[1,0,0,0],"Other":{"Nested":[1,2]},"Season":7}""")!;
        var reset=JsonSerializer.SerializeToElement(LocalAdventureAradRules.Apply(native,4)!);
        Check.Equal(0,reset.GetProperty("Traits")[0].GetInt32());
        Check.Equal(7,reset.GetProperty("Season").GetInt32());
        Check.Equal(2,reset.GetProperty("Other").GetProperty("Nested")[1].GetInt32());
        var missing=JsonSerializer.Deserialize<LocalAdventureArad>("""{"Other":5}""")!;
        Check.Equal(4,LocalAdventureArad.Normalize(missing).Traits.Length);
        Check.Equal(0L,LocalAdventureArad.Normalize(missing).Points);
        Check.Equal(5,JsonSerializer.SerializeToElement(LocalAdventureArad.Normalize(missing)).GetProperty("Other").GetInt32());
        Check.Throws<InvalidDataException>(()=>LocalAdventureArad.Normalize(new LocalAdventureArad{Traits=[0,0,0]}));
        Check.Throws<InvalidDataException>(()=>_=new LocalAdventureArad{Traits=[0,-1,0,0]}.Points);
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var rules=LocalMercenaryCatalog.Load(p);
        Check.Equal(62,rules.Pool.Length);
        Check.True(rules.Ruby is {TemplateId:10316361,Kind:LocalItemKind.Stackable,AccountCommonInventory:false});
        Check.Equal(new LocalMercenaryTemplate(36,4,2),rules.Pool.Single(x=>x.CharacterId==36));
        Check.Equal((1,5368),rules.Project(new(37,36,4,2,0)));
        Check.True(rules.Weights.SequenceEqual(new[]{8100,1720,150,30}));
        Check.True(rules.Duplicates.SequenceEqual(new[]{1,4,8,12}));
        Check.Equal((100000,1,10),(rules.GoldPrice,rules.SinglePrice,rules.MultiPrice));
        Check.Equal((100,10000,100,150),(rules.ConnectTokens,rules.TokenLimit,rules.RubyPrice,rules.RubyLimit));
        return Task.CompletedTask;
    }
}
