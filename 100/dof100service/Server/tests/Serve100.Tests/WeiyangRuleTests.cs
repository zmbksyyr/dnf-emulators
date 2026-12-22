using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WeiyangRuleTests
{
    public static IEnumerable<(string Name,Func<Task> Run)> Cases()
    {
        yield return("Weiyang every ticket resolves its PVF dungeon population altars and options",AllTickets);
        yield return("Weiyang compound keeps ranks attachments and two-option virtual jades valid",Compound);
        yield return("Weiyang return settles broken trial and cleared tickets from death receipts",Returns);
    }
    private static LocalWeiyangRules Load(out PvfResourceProvider resources)
    {
        resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        return LocalWeiyangCatalog.Load(resources)??throw new InvalidDataException("Weiyang resources missing");
    }
    private static Task AllTickets()
    {
        var rules=Load(out var resources);
        using var _=resources;
        var random=new Random(7);
        var items=Enumerable.Range((int)LocalWeiyangTicket.First,620).Concat(Enumerable.Range((int)LocalWeiyangTicket.FirstPartyTrial,18))
            .Concat(Enumerable.Range((int)LocalWeiyangTicket.FirstTrial,18)).Select(i=>(uint)i).ToArray();
        foreach(uint item in items)
        {
            var info=LocalWeiyangTicket.Find(item)!.Value;
            var ticket=LocalWeiyangCompass.Create(item,3,Guid.NewGuid(),rules.Data.CreateCompass(item,random));
            Check.True(ticket.Usable,item.ToString());
            LocalWeiyangRoute route;
            try{route=rules.Route(item);}
            catch(Exception error){throw new InvalidDataException($"{item} floor {info.Floor} {info.Kind}: {error.Message}",error);}
            Check.Equal(info.Dungeon,route.Mazes[0].Id);
            Check.True(!LocalWeiyangRules.IsEntrance(info.Dungeon-400000000));
            for(uint seed=1;seed<4;seed++)
            {
                var run=rules.Freeze(seed,ticket);
                Check.True(JsonSerializer.Serialize(run)==JsonSerializer.Serialize(rules.Freeze(seed,ticket)));
                if(info.Special)continue;
                var added=run.Rooms.SelectMany(r=>r.Monsters.Where(m=>m.NativeSpawnIndex>=10000).Select(m=>(r,m))).ToArray();
                int beasts=LocalWeiyangCompassCore.Lines(run.WeiyangOptions).Count(id=>LocalWeiyangRules.Villain(id)!=0);
                Check.Equal((int)info.BaseCount.Common,added.Count(x=>x.m.Type==0));
                Check.Equal(Math.Min(route.Altars.Count,info.BaseCount.Follower+beasts),added.Count(x=>x.m.Type==2));
                Check.True(added.Where(x=>x.m.Type==2).All(x=>route.Altars.Contains((x.r.X,x.r.Y))));
                Check.True(added.Where(x=>x.m.Type==0).All(x=>!route.Altars.Contains((x.r.X,x.r.Y))&&(x.r.X,x.r.Y)!=(run.BossX,run.BossY)));
            }
        }
        return Task.CompletedTask;
    }
    private static Task Compound()
    {
        var rules=Load(out var resources);
        using var _=resources;
        var random=new Random(11);
        uint[] real=[400410171,400410172,400410173,400410174,400410178,400410179,400410180,400410181],
            blank=[..Enumerable.Range(400410000,9).Concat([400410175,400410176,400410177]).Concat(Enumerable.Range(400410182,6)).Select(i=>(uint)i)];
        byte[] Make(uint item,ushort slot)
        {
            var (options,values)=rules.Data.CreateOdd(item,random.Next(1,19),random);
            var core=new byte[153];
            BinaryPrimitives.WriteUInt16LittleEndian(core,slot);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),item);
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),50000);
            if(LocalWeiyangOdd.Sealable(item))core[13]=(byte)random.Next(2);
            BinaryPrimitives.WriteUInt64LittleEndian(core.AsSpan(128),options|values<<32);
            Check.True(LocalWeiyangOdd.Complete(core),item.ToString());
            return core;
        }
        var results=new HashSet<uint>();
        foreach(var (pool,first) in new[]{(real,(ushort)0),(blank,(ushort)100)})
            foreach(uint a in pool)foreach(uint b in pool)for(int i=0;i<12;i++)
            {
                byte[] left=Make(a,first),right=Make(b,(ushort)(first+1));
                var made=LocalWeiyangOdd.Compound(left,right,(byte)(i%2));
                Check.True(LocalWeiyangOdd.Complete(made.Core),$"{a}+{b}");
                uint item=BinaryPrimitives.ReadUInt32LittleEndian(made.Core.AsSpan(2));
                results.Add(item);
                Check.True(made.Count>0&&(made.Gold==0)==(i%2==0));
                if(pool==real)Check.True(LocalWeiyangOdd.Rank(item)>=Math.Min(LocalWeiyangOdd.Rank(a),LocalWeiyangOdd.Rank(b)));
                else Check.True(LocalWeiyangOdd.Power(made.Core) is >=1 and <=200);
                if(!LocalWeiyangOdd.Sealable(a)&&!LocalWeiyangOdd.Sealable(b))Check.True(!LocalWeiyangOdd.Sealable(item));
            }
        Check.True(real.Concat(blank).All(results.Contains),string.Join(",",real.Concat(blank).Except(results)));
        return Task.CompletedTask;
    }
    private static Task Returns()
    {
        var owner=Guid.NewGuid();
        LocalAssetsSnapshot Assets(uint item,ulong options,Guid run,params (byte Type,uint Code,bool Cleared)[] deaths)
        {
            var core=LocalWeiyangCompass.Create(item,4,Guid.NewGuid(),options).Core;
            var assets=new LocalAssetsSnapshot(owner,1,1,1,[]);
            string key=$"weiyang-entry:{run:N}";
            var receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty.Add(key,new(key,JsonSerializer.Serialize(new
                {Source=LocalWeiyangReturn.Source,Character=(ushort)1,RunId=run,Template=item,Core=Convert.ToHexString(core.AsSpan())}),"admitted",1));
            for(int i=0;i<deaths.Length;i++)
            {
                string death=$"dungeon-death:{run:N}:0:{i}";
                receipts=receipts.Add(death,new(death,$$"""{"Type":{{deaths[i].Type}},"Code":{{deaths[i].Code}}}""",
                    $$"""{"DungeonCleared":{{(deaths[i].Cleared?"true":"false")}}}""",2));
            }
            return assets with {Receipts=receipts};
        }
        var run=Guid.NewGuid();
        // 13 阶单人票，带一只恶兽(147)：打掉恶兽、一只随从和三只普通怪后中断。
        uint item=LocalWeiyangTicket.Same(13,LocalWeiyangTicketKind.Solo)[2];
        ulong options=0x93_07_06_05_04_03_02UL;
        var assets=Assets(item,options,run,(2,407000677,false),(2,1,false),(0,1,false),(0,1,false),(0,1,false),(0,407001240,false));
        var open=LocalWeiyangReturn.Open(assets,1,Guid.Empty).Single();
        Check.True(LocalWeiyangReturn.Open(assets,2,Guid.Empty).IsEmpty&&LocalWeiyangReturn.Open(assets,1,run).IsEmpty);
        var (cleared,core)=LocalWeiyangReturn.Settle(assets,open,9);
        var back=new LocalWeiyangCompass(9,LocalWeiyangTicket.Find(item)!.Value.Returned,"x",core!.ToImmutableArray());
        Check.True(!cleared&&back is {Usable:true,Info.Broken:true}&&back.Info.Floor==13);
        Check.True(!core.AsSpan(128,8).Contains((byte)0x93)&&back.Population.Common==36&&back.Population.Follower==1);
        Check.True(LocalWeiyangReturn.Settle(Assets(item,options,run,(3,1,true)),open,0) is {Cleared:true,Core:null});
        var broken=LocalWeiyangReturn.Open(Assets(back.Template,options,run),1,Guid.Empty).Single();
        Check.True(LocalWeiyangReturn.Settle(Assets(back.Template,options,run),broken,0) is {Cleared:false,Core:null});
        var trial=Assets(LocalWeiyangTicket.FirstPartyTrial+4,0x05040302,run);
        var single=LocalWeiyangReturn.Settle(trial,LocalWeiyangReturn.Open(trial,1,Guid.Empty).Single(),0).Core!;
        Check.Equal(LocalWeiyangTicket.FirstTrial+4,BinaryPrimitives.ReadUInt32LittleEndian(single.AsSpan(2)));
        return Task.CompletedTask;
    }
}
