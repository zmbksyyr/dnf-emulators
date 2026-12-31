using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SirocoPacketTests
{
    private const uint Start=0x60000000;
    private static readonly LocalRaidMember Leader=new(735,"队长",9,0x25,100);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Siroco guide opens the central gate, updates the selected actor and counts down without Ozma notices",Guide);
        yield return("Siroco ordinary gates and guide branches reflect the current floor without crediting skipped nodes",Floors);
        yield return("Siroco second phase closes the true coffins until available and stops its clock on victory",Second);
        yield return("Siroco hard boards list 17 and 14 maps and mirror the ordinary floors",Hard);
        yield return("Siroco C654 accepts only bounded coffin damage and publishes a single N570 symbol",Damage);
        yield return("Siroco phase two roster carries the started phase-one flag from the CN100 C658 reply",PhaseTwoRoster);
    }

    private static HashSet<uint> Maps(params uint[] ids)=>new(ids);

    private static Task PhaseTwoRoster()
    {
        var request=new LocalRaidCreateRequest(6,"solo",0,0,0,7);
        var opening=LocalRaidPackets.Roster(0x01430004,request,Leader,started:true);
        var second=LocalRaidPackets.Roster(0x01430004,request,Leader,started:true,startedPhase:1);
        static byte Flag(byte[] body)
        {
            for(int i=0;i<body.Length-2;i++)if(body[i]==6&&body[i+1]==2)return body[i+2];
            throw new InvalidOperationException("Roster started header not found");
        }
        Check.Equal((byte)0,Flag(opening));Check.Equal((byte)1,Flag(second));
        return Task.CompletedTask;
    }
    private static Dictionary<int,int> Symbols(byte[] body)
    {
        var reader=new PacketReader(body);
        Check.Equal((byte)89,reader.U8());
        var symbols=new Dictionary<int,int>();
        for(int i=0;i<89;i++)symbols.Add(reader.I32(),reader.I32());
        reader.End();
        return symbols;
    }

    private static Task Guide()
    {
        var cleared=Maps();
        var open=Maps(100000387);
        var start=LocalRaidPackets.SirocoNotices(new(Start,0),Leader,0,cleared,open,true,false,opening:true).ToArray();
        Check.True(start.Select(row=>row.Opcode).SequenceEqual(new ushort[]{570,572,584,574,1615,1330}));
        var values=Symbols(start[0].Body);
        Check.True(values.Where(row=>row.Value!=0).Select(row=>row.Key).SequenceEqual(new[]{107,204,205,206}));
        Check.Bytes(Convert.FromHexString("001083E2F5050084E2F5050385E2F5050386E2F5050387E2F5050288E2F5050289E2F505028AE2F50502"+
            "8BE2F505028CE2F505028DE2F505028EE2F505028FE2F5050290E2F5050291E2F5050292E2F5050200000000"),start[1].Body);
        Check.Bytes([0,0x60,9,0,0],start[2].Body);
        Check.Bytes([2,0,..new byte[14]],start[3].Body);
        Check.Bytes(Convert.FromHexString("010006000000010004000000B6D3B3A400000000"),start[4].Body);
        Check.Bytes([1,0xDF,2,..new byte[13]],start[5].Body);
        Check.Equal(0,cleared.Count);

        var inside=new LocalRaidClock(Start,264,100000387);
        var entry=LocalRaidPackets.SirocoNotices(inside,Leader,0,cleared,open,true,false,entered:true,status:true).ToArray();
        Check.True(entry.Select(row=>row.Opcode).SequenceEqual(new ushort[]{571,572,584,1330}));
        Check.Bytes(Convert.FromHexString("0183E2F5050101DF02"),entry[0].Body);
        Check.Bytes(Convert.FromHexString("83E2F505"),entry[1].Body[^4..]);
        Check.Bytes([0,0x58,8,0,0],entry[2].Body);
        Check.Bytes(start[5].Body,entry[3].Body);
        var loaded=LocalRaidPackets.SirocoNotices(inside,Leader,0,cleared,open,true,false,status:true);
        Check.True(loaded.Select(row=>row.Opcode).SequenceEqual(new ushort[]{572,584,1330}));
        var expired=LocalRaidPackets.SirocoNotices(new(Start,2400),Leader,0,cleared,open,true,false).ToArray();
        Check.True(expired.Select(row=>row.Opcode).SequenceEqual(new ushort[]{572,584}));
        Check.Bytes(new byte[5],expired[1].Body);
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.SirocoNotices(inside,Leader,0,cleared,open,false,false));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.SirocoNotices(inside with {CurrentDungeon=100000388},Leader,0,cleared,open,true,false));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.SirocoNotices(new(Start,1),Leader,0,cleared,open,true,false,entered:true));
        return Task.CompletedTask;
    }

    private static Task Floors()
    {
        var ordinary=LocalRaidPackets.SirocoNotices(new(Start,0),Leader,0,Maps(),Maps(100000231,100000232,100000233,100000234),
            false,false,opening:true).ToArray();
        Check.True(ordinary.All(n=>n.Opcode!=1615));
        Check.Bytes(Convert.FromHexString("0010E7E1F50500E8E1F50500E9E1F50500EAE1F50500"),ordinary[1].Body[..22]);
        Check.Equal(0,Symbols(ordinary[0].Body)[204]);
        Check.Equal(0,Symbols(ordinary[0].Body)[232]);
        Check.Bytes(Convert.FromHexString("079F8601002C0100602C010000"),LocalRaidPackets.SirocoGateTimer(Start,300));
        var solo=new LocalSirocoRun(false){SoloGateRanks=[1,2,3,4]};
        Check.True(solo.RanksFor(100000233).SequenceEqual([3,2,1,4]));
        // 撤退后换门不消耗顺位，第四门先通关时第一门改为第四顺位。
        var ranks=solo.RanksFor(100000234);
        Check.True(ranks.SequenceEqual([4,2,3,1]));
        var picked=LocalRaidPackets.SirocoNotices(new(Start,30,100000234),Leader,0,Maps(),
            Maps(100000231,100000232,100000233,100000234),false,false,changed:true,gateRanks:ranks);
        var rankSymbols=Symbols(picked.Single(n=>n.Opcode==570).Body);
        Check.True(Enumerable.Range(232,4).Select(id=>rankSymbols[id]).SequenceEqual(ranks));
        Check.True(Enumerable.Range(203,4).All(id=>rankSymbols[id]==0));
        solo=solo with {Cleared=[100000234],SoloGateRanks=ranks};
        Check.True(solo.RanksFor(100000233).SequenceEqual([4,3,2,1]));
        Check.True(solo.RanksFor(100000234).SequenceEqual(ranks));
        var progress=LocalRaidPackets.SirocoNotices(new(Start,70),Leader,0,Maps(100000232),Maps(100000231,100000233,100000234),
            false,false,changed:true).ToArray();
        Check.Equal(1,Symbols(progress[0].Body)[204]);
        Check.Equal((byte)3,progress[1].Body[11]);
        foreach(uint route in new uint[]{0,1})
        {
            var next=LocalRaidPackets.SirocoNotices(new(Start,180),Leader,0,Maps(100000387,100000394),
                Maps(100000395+route,100000397+route),true,false,changed:true).ToArray();
            var values=Symbols(next[0].Body);
            Check.Equal(2,values[201]);
            Check.Equal((int)route,values[129]);
            byte[] board=next[1].Body;
            Check.Equal((byte)2,board[6]);
            Check.Equal((byte)0,board[46+5*route]);
            Check.Equal((byte)3,board[51-5*route]);
        }
        return Task.CompletedTask;
    }

    private static Task Hard()
    {
        static Dictionary<uint,byte> Board(byte[] body)
        {
            var reader=new PacketReader(body);reader.U8();
            int count=reader.U8();
            var rows=new Dictionary<uint,byte>();
            for(int i=0;i<count;i++)rows.Add(reader.U32(),reader.U8());
            Check.Equal(0u,reader.U32());reader.End();
            return rows;
        }
        (Dictionary<uint,byte> Maps,Dictionary<int,int> Symbols) View(LocalSirocoRun run)
        {
            var rows=LocalRaidPackets.SirocoNotices(new(Start,0),Leader,run.Phase,run.Cleared,run.Available(0).ToHashSet(),
                false,run.Finished,changed:true,hard:true).ToArray();
            return(Board(rows.Single(r=>r.Opcode==572).Body),Symbols(rows[0].Body));
        }
        var run=new LocalSirocoRun(false,true);
        var gates=View(run);
        Check.True(gates.Maps.Count==17&&gates.Maps.ContainsKey(100000374)&&!gates.Maps.ContainsKey(100000549));
        Check.Equal(4,gates.Maps.Count(m=>m.Value==0));
        run=run with {Cleared=[100000343,100000344,100000345,100000346]};
        Check.Equal(1,View(run).Symbols[201]);
        run=run with {Cleared=run.Cleared.Add(100000350)};
        var third=View(run);
        Check.True(third.Symbols[201]==2&&third.Maps[100000351]==0&&third.Maps[100000354]==0&&third.Maps[100000357]==2);
        run=run with {Cleared=run.Cleared.Union([100000353u,100000354u,100000355u,100000357u,100000358u])};
        var last=View(run);
        Check.True(run.Phase==0&&last.Symbols[201]==3&&last.Maps[100000374]==0&&last.Maps[100000353]==2);
        Check.Equal((1,1),(last.Symbols[217],last.Symbols[218]));
        run=run with {Cleared=run.Cleared.Add(100000374)};
        var second=View(run);
        Check.True(run.Phase==1&&second.Maps.Count==14&&second.Symbols[201]==4&&second.Maps[100000359]==0);
        run=run with {Cleared=run.Cleared.Union([100000359u,100000360u,100000361u,100000362u,100000363u])};
        Check.Equal((5,1,0),(View(run).Symbols[201],View(run).Symbols[219],View(run).Symbols[220]));
        run=run with {Cleared=run.Cleared.Union([100000365u,100000366u,100000370u])};
        Check.True(View(run).Symbols[230]==1&&View(run).Maps[100000367]==0);
        run=run with {Cleared=run.Cleared.Add(100000368)};
        Check.True(run.Finished&&View(run).Symbols[231]==1&&View(run).Maps[100000367]==3);
        Check.True(!new LocalSirocoRun(false){Cleared=[100000367]}.Finished);
        return Task.CompletedTask;
    }

    private static Task Second()
    {
        var second=LocalRaidPackets.SirocoNotices(new(Start,0),Leader,1,Maps(100000401),Maps(100000403),true,false,changed:true).ToArray();
        Check.True(second.Select(row=>row.Opcode).SequenceEqual(new ushort[]{570,572,584,574}));
        var symbols=Symbols(second[0].Body);
        Check.Equal(4,symbols[201]);
        Check.Equal(10000,symbols[226]);
        Check.Bytes(Convert.FromHexString("010E93E2F5050094E2F5050395E2F5050396E2F50503"),second[1].Body[..22]);
        Check.Bytes([0,0x60,9,0,0],second[2].Body);
        Check.Bytes([2,1,..new byte[14]],second[3].Body);

        var last=LocalRaidPackets.SirocoNotices(new(Start,165),Leader,1,Maps(100000403,100000409),Maps(100000414,100000415),
            true,false,changed:true).ToArray();
        Check.Equal(6,Symbols(last[0].Body)[201]);
        Check.Bytes(Convert.FromHexString("9BE2F505019CE2F505019DE2F505019EE2F505009FE2F50500A0E2F50501"),last[1].Body[42..^4]);
        var matching=LocalRaidPackets.SirocoNotices(new(Start,191),Leader,1,Maps(100000272),Maps(100000273,100000274),
            false,false,changed:true).ToArray();
        var forms=Symbols(matching[0].Body);
        Check.Equal((0,1,2),(forms[221],forms[222],forms[223]));
        Check.Equal(forms[221],forms[224]);
        Check.Equal(1,forms[230]);
        Check.Bytes(Convert.FromHexString("0DE2F505010EE2F505010FE2F50501"),matching[1].Body[42..57]);
        foreach(bool single in new[]{true,false})
        {
            var result=LocalRaidPackets.SirocoNotices(new(Start,500),Leader,1,single?Maps(100000414,100000416,100000411):Maps(100000269),
                Maps(),single,true,changed:true).ToArray();
            Check.True(result.Select(row=>row.Opcode).SequenceEqual(new ushort[]{570,572}));
            var values=Symbols(result[0].Body);
            Check.Equal(0,values[226]);
            Check.Equal(single?0:1,values[231]);
            Check.Equal((byte)3,result[1].Body[46]);
            if(!single)Check.Bytes(Convert.FromHexString("0DE2F505030EE2F505030FE2F50503"),result[1].Body[42..57]);
        }
        return Task.CompletedTask;
    }

    private static Task Damage()
    {
        var lethal=Convert.FromHexString("E30000001027000000");
        foreach(int length in new[]{9,12,16})
        {
            var body=new byte[length];
            lethal.CopyTo(body,0);
            Check.Equal((227u,10000u),LocalRaidPackets.ReadSirocoDamage(body));
            body[^1]=1;
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSirocoDamage(body));
        }
        Check.Equal((228u,1u),LocalRaidPackets.ReadSirocoDamage(Convert.FromHexString("E40000000100000000")));
        Check.Equal((229u,5000u),LocalRaidPackets.ReadSirocoDamage(Convert.FromHexString("E50000008813000000")));
        Check.Bytes(Convert.FromHexString("01E300000010270000"),LocalRaidPackets.SirocoDamage(227,10000));
        foreach(int length in new[]{0,8,10,11,13,15,17})
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSirocoDamage(lethal.Concat(new byte[8]).Take(length).ToArray()));
        foreach(var (symbol,damage) in new (uint,uint)[]{(225,1),(226,1),(230,1),(231,1),(227,0),(228,10001),(229,uint.MaxValue)})
        {
            var body=new PacketWriter().U32(symbol).U32(damage).U8(0).Bytes();
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSirocoDamage(body));
            Check.Throws<ProtocolException>(()=>LocalRaidPackets.SirocoDamage(symbol,damage));
        }
        // 成品服希洛克普通单人抓包 #506/#507、#1290/#1291：守门 Boss 倒下后四个守门符号全部置 1，本门在后。
        Check.Equal((203u,1u),LocalRaidPackets.ReadSirocoDamage(Convert.FromHexString("CB0000000100000000000000")));
        Check.Bytes(Convert.FromHexString("04CC00000001000000CD00000001000000CE00000001000000CB00000001000000"),LocalRaidPackets.SirocoGuardianDefeated(203));
        Check.Bytes(Convert.FromHexString("04CB00000001000000CC00000001000000CE00000001000000CD00000001000000"),LocalRaidPackets.SirocoGuardianDefeated(205));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSirocoDamage(Convert.FromHexString("CB0000000200000000000000")));
        Check.Throws<ProtocolException>(()=>LocalRaidPackets.ReadSirocoDamage(Convert.FromHexString("CF0000000100000000000000")));
        Check.Equal(4,LocalSirocoRun.Siblings(false,100000233).Length);
        Check.Equal(1,LocalSirocoRun.Siblings(false,100000238).Length);
        Check.Equal(1,LocalSirocoRun.Siblings(true,100000233).Length);
        Check.True(LocalSirocoRun.Siblings(false,100000246).SequenceEqual([100000245u,100000246u]));
        // 团本进度存库：Siroco 队伍状态 JSON 往返，计时按开团 Unix 秒换算回本进程。
        var time=TimeProvider.System;
        uint startedAt=checked((uint)(time.GetUtcNow().ToUnixTimeSeconds()-600));
        var raid=new Serve100.Game.LocalRaidState((67u<<16)|3,new(6,"攻坚",0,0,0,7))
        {
            Instance=Guid.NewGuid(),Timer=new(0,startedAt,595),
            Siroco=new LocalSirocoRun(false){Cleared=[100000231,100000232,100000238],SoloGateRanks=[2,1,3,4],LastRun=Guid.NewGuid()}
        };
        Check.True(raid.ValidSiroco);
        string json=Serve100.Host.LocalRaidModule.SerializeProgress(67,raid,[("local",new(1,"勇士",3,1,100),1,Guid.Empty,0)]);
        var back=Serve100.Host.LocalRaidModule.DeserializeProgress(json,time)??throw new InvalidOperationException("round trip");
        Check.Equal(67,back.Channel);Check.Equal(raid.Key,back.State.Key);Check.Equal(raid.Instance,back.State.Instance);
        Check.True(back.State.ValidSiroco);Check.Equal(raid.LastRun,back.State.LastRun);
        Check.True(back.State.Siroco!.Cleared.SetEquals(raid.Siroco!.Cleared));
        Check.True(back.State.Siroco.SoloGateRanks.SequenceEqual(raid.Siroco.SoloGateRanks));
        Check.Equal(595,back.State.Timer!.Reported);Check.True(back.State.Timer.Elapsed(time) is >=599 and <=601);
        Check.Equal("勇士",back.Seats.Single().Actor.Name);
        Check.True(Serve100.Host.LocalRaidModule.DeserializeProgress(json.Replace("\"Version\":1","\"Version\":2"),time) is null);
        return Task.CompletedTask;
    }
}
