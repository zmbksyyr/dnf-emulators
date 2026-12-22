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
        yield return("Adventure trait rules spend one point per level across four slots",Traits);
        yield return("Adventure squad parties, one run per connection and stale run replacement",Squads);
        yield return("Adventure daily attributes are stable for a game day and stay in their groups",Rotation);
        yield return("Adventure experience accrues valor crystals with remainder and cap",Valor);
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
        LocalMercenaryPackets.DailyAttributes daily=new(3,[..Enumerable.Range(1,8).Select(i=>new byte[]{(byte)i,15,20})],
            [..Enumerable.Range(1,14).Select(i=>i%7==0?new byte[]{(byte)i,16,21,9,22}:[(byte)i,16,21])]);
        var frames=LocalMercenaryPackets.State([(1007,1,7,4,2,801),(2,0,0,2,1,401)],17,1,true,
            [(25,"A",1,3,4,1,15)],2000000000,daily,new Dictionary<int,byte[]>{[4]=[..new byte[21],30,..new byte[47]]});
        Check.True(frames.Select(f=>f.Op).SequenceEqual(new ushort[]{1880,1882,1879,1883,1969,1970}));
        Check.True(frames.Select(f=>f.Body.Length).SequenceEqual(new[]{77,146,442,11,8020,2048}));
        Check.Equal((byte)'A',frames[0].Body[17]);
        Check.Equal(25,BitConverter.ToInt32(frames[0].Body,9));
        Check.Equal(2,BitConverter.ToInt32(frames[1].Body,13));
        Check.Equal(1007,BitConverter.ToInt32(frames[1].Body,82));
        Check.Equal(801,BitConverter.ToInt32(frames[1].Body,130));
        Check.Bytes([17,0,0,0,1,0,0,0,1,1,1],frames[3].Body);
        Check.Equal(30001,BitConverter.ToInt32(frames[4].Body,20));
        Check.Equal(30008,BitConverter.ToInt32(frames[4].Body,4028));
        Check.Equal(2000000000L,BitConverter.ToInt64(frames[4].Body,4036));
        Check.Equal(4,BitConverter.ToInt32(frames[2].Body,4+4*73));
        Check.Equal(30,BitConverter.ToInt32(frames[2].Body,4+4*73+4+21));
        // N1969 行内 +48 起为属性，每区第七个地下城有五项。
        Check.Equal((1,16,21,0),(BitConverter.ToInt32(frames[4].Body,60),BitConverter.ToInt32(frames[4].Body,64),
            BitConverter.ToInt32(frames[4].Body,68),BitConverter.ToInt32(frames[4].Body,72)));
        Check.Equal((7,22),(BitConverter.ToInt32(frames[4].Body,1260),BitConverter.ToInt32(frames[4].Body,1276)));
        Check.Equal(8,BitConverter.ToInt32(frames[4].Body,4068));
        var regions=LocalMercenaryPackets.Regions(daily);
        Check.Equal(140,regions.Length);
        Check.Bytes(Convert.FromHexString("0300000000000000010000001127000008000000010000000000000000000000010F14"),regions[..35]);
        var empty=LocalMercenaryPackets.State([],0,0,false,[],2000000000,daily);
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
        static int Set(int index,int level)=>LocalAdventureAradRules.Argument(index,level);
        // 7 级冒险团共 7 点：1 级 + 5 级后剩 1 点。
        var first=LocalAdventureAradRules.Apply(empty,Set(0,1),7)!;
        var applied=LocalAdventureAradRules.Apply(first,Set(1,5),7)!;
        Check.True(applied.Traits.SequenceEqual([1,5,0,0]));
        Check.Equal(6L,applied.Points);
        Check.True(LocalAdventureAradRules.Apply(applied,Set(0,2),7)!.Traits.SequenceEqual([2,5,0,0]));
        Check.True(LocalAdventureAradRules.Apply(empty,Set(3,7),7)!.Traits.SequenceEqual([0,0,0,7]));
        foreach(int argument in new[]{-1,0,Set(0,1),Set(1,4),Set(0,3),Set(2,2),Set(4,1),Set(5,1)})
            Check.True(LocalAdventureAradRules.Apply(applied,argument,7)==null);
        var initialized=LocalAdventureAradRules.Apply(applied,4,7)!;
        Check.True(initialized.Traits.SequenceEqual([0,0,0,0]));
        Check.Equal(0L,LocalAdventureAradRules.Apply(initialized,4,7)!.Points);
        // Unknown top-level fields survive apply and initialize; only Traits is replaced.
        var native=JsonSerializer.Deserialize<LocalAdventureArad>(
            """{"Traits":[1,0,0,0],"Other":{"Nested":[1,2]},"Season":7}""")!;
        var reset=JsonSerializer.SerializeToElement(LocalAdventureAradRules.Apply(native,4,1)!);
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

    private static Task Squads()
    {
        LocalMercenaryRules rules=new([new(6,7,4)],[8000,1500,450,50],[1,3,5,7],[400,800,1200,1600],
            [[11],[22],[33],[44]],1,100,1,2000,1,10,100,1000,50,20);
        var now=new DateTimeOffset(2026,12,22,1,33,45,TimeSpan.FromHours(8));
        var state=new LocalMercenaryState{Roles=[new(7,6,7,4,0),new(1007,6,7,4,1)]};
        LocalSquadContext first=new("a",42,[42,43]),second=first with {Lease="b"};
        static byte[] Party(int slot,string name,params (int Mercenary,uint Character)[] seats)
        {
            var body=new byte[80];
            BitConverter.TryWriteBytes(body,slot);
            System.Text.Encoding.ASCII.GetBytes(name).CopyTo(body,4);
            for(int i=0;i<seats.Length;i++)
            {
                BitConverter.TryWriteBytes(body.AsSpan(25+12*i),seats[i].Mercenary);
                BitConverter.TryWriteBytes(body.AsSpan(29+12*i),seats[i].Character==0?0:1);
                BitConverter.TryWriteBytes(body.AsSpan(33+12*i),seats[i].Character);
            }
            return body;
        }
        LocalMercenaryResult? Save(LocalMercenaryState before,byte[] body)
            =>LocalMercenary.Apply(before,1798,BitConverter.ToInt32(body),0,now,rules,payload:body,squad:first);
        var row=Party(1,"team",(1007,0),(0,42),(0,0),(7,0));
        state=Save(state,row)!.State;
        Check.True(state.Parties.Single() is {Slot:1,Name:"team"} saved&&saved.Members.SequenceEqual([1007L,1000042,0,7]));
        Check.Bytes(row[4..73],LocalMercenary.WriteParty(state.Parties.Single()));
        state=Save(state,Party(4,"",(7,0)))!.State;
        // 同一佣兵可以在多个队里；重存的队排到最后，初始化的队保留四个 0。
        state=Save(state,Party(1,""))!.State;
        Check.True(state.Parties.Select(p=>p.Slot).SequenceEqual([4,1])&&state.Parties[1].Members.SequenceEqual([0L,0,0,0]));
        Check.True(Save(state,Party(2,"",(8,0)))==null);
        Check.True(Save(state,Party(2,"",(0,99)))==null);
        Check.True(Save(state,Party(2,"",(7,42)))==null);
        var json=JsonSerializer.SerializeToElement(state);
        Check.Equal("""[{"Slot":4,"Members":[7,0,0,0],"Name":""},{"Slot":1,"Members":[0,0,0,0],"Name":""}]""",json.GetProperty("Parties").GetRawText());

        var battle=new byte[72];
        battle[0]=1;battle[4]=1;
        battle[20]=1;battle[24]=42;
        BitConverter.TryWriteBytes(battle.AsSpan(20+12*3+8),1007);
        var run=LocalMercenary.Apply(state,1793,1,0,now,rules,payload:battle,squad:first)!.State;
        var active=run.Normal.Run!;
        Check.Equal(("a",42L,now.ToUnixTimeSeconds()),(active.Lease,active.Claimant,active.Started));
        Check.True(active.Members.SequenceEqual([1000042L,1007]));
        Check.Bytes(LocalAdventureRotation.Normal(new DateOnly(2026,12,21))[0],active.Attributes!);
        Check.Equal(42L,JsonSerializer.SerializeToElement(run).GetProperty("Normal").GetProperty("Run").GetProperty("Claimant").GetInt64());
        Check.True(LocalMercenary.Apply(run,1793,1,0,now,rules,payload:battle,squad:first)==null);
        Check.Equal("b",LocalMercenary.Apply(run,1793,1,0,now,rules,payload:battle,squad:second)!.State.Normal.Run!.Lease);
        battle[0]=9;
        Check.True(LocalMercenary.Apply(state,1793,9,0,now,rules,payload:battle,squad:first)==null);
        battle[0]=1;battle[24]=99;
        Check.True(LocalMercenary.Apply(state,1793,1,0,now,rules,payload:battle,squad:first)==null);
        var ended=LocalMercenary.Apply(run,1794,2,0,now.AddSeconds(61),rules,squad:first)!;
        Check.Equal(61,ended.AddedTokens);
        Check.True(ended.State.Normal.Run is null&&ended.State.Tokens==run.Tokens);
        Check.True(LocalMercenary.Apply(ended.State,1794,2,0,now,rules,squad:first)==null);
        return Task.CompletedTask;
    }

    private static Task Rotation()
    {
        var day=LocalAdventureRotation.Day(new DateTimeOffset(2026,12,22,5,59,59,TimeSpan.FromHours(8)));
        Check.Equal(new DateOnly(2026,12,21),day);
        Check.Equal(20261221,LocalAdventureRotation.DayKey(day));
        Check.Equal(3,LocalAdventureRotation.LimitedRegion(day));
        for(int n=0;n<400;n++)
        {
            var at=day.AddDays(n);
            var normal=LocalAdventureRotation.Normal(at);
            var conquest=LocalAdventureRotation.Conquest(at);
            var expedition=LocalAdventureRotation.Expedition(at);
            Check.True(LocalAdventureRotation.LimitedRegion(at) is >=1 and <=8);
            Check.True(normal.Length==8&&normal.Select(r=>r[0]).Distinct().Count()==8
                &&normal.All(r=>r[0] is >=1 and <=14&&r[1] is >=15 and <=19&&r[2] is >=20 and <=23));
            Check.True(conquest.Select(r=>r.Length).SequenceEqual([3,3,3,3,3,3,5,3,3,3,3,3,3,5]));
            Check.True(expedition.Select(r=>r.Length).SequenceEqual([1,2,3,4,4,4])&&expedition[0][0]==0xFF);
            Check.True(conquest.Concat(expedition[1..]).All(r=>r.Distinct().Count()==r.Length&&r.All(a=>a is >=1 and <=23)));
            Check.True(normal.Zip(LocalAdventureRotation.Normal(at)).All(p=>p.First.SequenceEqual(p.Second)));
        }
        return Task.CompletedTask;
    }

    private static Task Valor()
    {
        // 成品服存档的累计值；冒险硬币和荣耀不参与。
        Check.Equal((212u,13146384L),LocalAdventureShop.Accrue(0,0,0,3193146384));
        Check.Equal((210u,13146384L),LocalAdventureShop.Accrue(210,13146384,3193146384,3193146384));
        Check.Equal((211u,0L),LocalAdventureShop.Accrue(210,13146384,3193146384,3195000000));
        Check.Equal((250u,5L),LocalAdventureShop.Accrue(249,0,0,45_000_005));
        Check.Equal((3u,7L),LocalAdventureShop.Accrue(3,7,100,50));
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
