using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalConquestTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Adventure conquest PVF, dispatch, timers, withdrawal, rewards and native packets",AdventureStoreTests.Conquest);
    }
}

internal static partial class AdventureStoreTests
{
    internal static async Task Conquest()
    {
        using var scope=LocalAccountContext.Use("adventure09");
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var rules=LocalMercenaryCatalog.Load(pvf);
        var catalog=rules.Conquest!;
        Check.Equal(14,catalog.Stages.Count);
        Check.Equal(17,catalog.Objectives.Length);
        Check.True(catalog.Objectives.Single(r=>r.Id==136).Requires.SequenceEqual(new ushort[]{130,131,132,133,134,135}));
        Check.Equal(62,catalog.Traits.Count);
        Check.True(catalog.Traits[(0,1)].SequenceEqual(new byte[]{1,17,23}));
        Check.Equal(2,catalog.EquipmentPower(10000));
        foreach(var stage in catalog.Stages.Values)
        {
            bool boss=stage.Position==6;
            Check.Equal(boss?8:4,stage.Seats);
            Check.Equal(boss?86400:43200,stage.Duration);
            Check.Equal(boss?1:8,stage.WeeklyLimit);
            Check.Equal(boss?6:stage.Position/2*2,stage.Required.Length);
            Check.True(stage.Required.All(d=>catalog.Stages[d].Area==stage.Area));
        }
        var team=new LocalMercenaryState{Roles=[..rules.Pool.Take(8).Select(x=>new LocalMercenaryRole(
            3001+x.CharacterId,x.CharacterId,x.Job,x.Branch,3))]};
        byte[] StartBody(int dungeon,int first=0,int count=4)
        {
            var writer=new PacketWriter().I32(catalog.Stages[dungeon].Area).I32(dungeon);
            for(int i=0;i<8;i++)writer.I32(i<count?team.Roles[first+i].Id:0).I32(0).I32(0);
            return writer.Bytes();
        }
        byte[] first=StartBody(30001),second=StartBody(30002,4);
        Check.Equal(30001,LocalMercenaryPackets.Read(1833,first));
        Check.Equal(30001,LocalMercenaryPackets.Read(1834,first[..8]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.Read(1833,first[..103]));
        Check.Throws<ProtocolException>(()=>LocalMercenaryPackets.Read(1835,first[..9]));
        Check.True(LocalConquestCatalog.Seats(StartBody(30007,0,8),8).Length==8);
        var duplicate=first.ToArray();
        Array.Copy(duplicate,8,duplicate,20,12);
        var setup=await Create("conquest");
        var path=setup.Fixture.Path;
        await setup.Fixture.Store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        Sql(setup,$"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad','{JsonSerializer.Serialize(team)}','x' FROM s9a1_accounts;
            """);
        var time=new ActivityFixture.Clock();
        async Task<Session> Open()
        {
            var current=await Connect(path,time);
            current.Catalog=rules;
            current.Now=time.Now;
            return current;
        }
        var s=await Open();
        void Elapse(int seconds)=>s.Now=time.Now=time.Now.AddSeconds(seconds);
        async Task Close()=>await s.Fixture.Store.ReleaseOwnerAsync(s.Fixture.Account.OwnerGuid,default);
        string before=Facts(s);
        await s.Send(1833,accepted:false,payload:StartBody(30003));
        await s.Send(1833,accepted:false,payload:StartBody(30001,0,3));
        await s.Send(1833,accepted:false,payload:StartBody(30001,0,8));
        await s.Send(1833,accepted:false,payload:duplicate);
        var forged=first.ToArray();forged[8]=0;
        await s.Send(1833,accepted:false,payload:forged);
        Check.Equal(before,Facts(s));
        await s.Send(1833,payload:first);
        await s.Send(1833,accepted:false,payload:first);
        await s.Send(1833,accepted:false,payload:StartBody(30002));
        await s.Send(1833,accepted:false,payload:StartBody(30008,4));
        await s.Send(1833,payload:second);
        await s.Send(1835,accepted:false,payload:first[..8]);
        await s.Send(1834,payload:second[..8]);
        await s.Send(1834,accepted:false,payload:second[..8]);
        await s.Send(1833,accepted:false,payload:second);
        var state=await s.Read();
        Check.Equal(1,state.Conquest!.Runs.Length);
        Check.Equal(time.Now.ToUnixTimeSeconds()+1200,state.Roles[^1].ReadyAt);
        Elapse(1200);
        await s.Send(1833,payload:second);
        await Close();
        time.Now=time.Now.AddSeconds(40800-1);
        s=await Open();
        await s.Send(1835,accepted:false,payload:first[..8]);
        Elapse(1);
        state=await s.Read();
        var run=state.Conquest!.Runs.Single(r=>r.Dungeon==30001);
        Check.True(run.Ready);
        Check.Equal(1201L,run.Online);
        var day=LocalAdventureRotation.Day(s.Now);
        var frames=LocalMercenaryPackets.State([],0,0,false,[],s.Now.ToUnixTimeSeconds(),
            new(1,LocalAdventureRotation.Normal(day),LocalAdventureRotation.Conquest(day)),
            conquest:LocalAdventureModule.ConquestView(state,rules));
        var body=frames.Single(f=>f.Op==1969).Body;
        Check.Equal(8020,body.Length);
        Check.Equal(1,BitConverter.ToInt32(body,0));
        Check.Equal(2,BitConverter.ToInt32(body,12+68));
        Check.Equal(1,BitConverter.ToInt32(body,212+68));
        Check.Equal(10318825,BitConverter.ToInt32(body,12+176));
        Check.Equal(10318826,BitConverter.ToInt32(body,12+184));
        Check.Equal(3,BitConverter.ToInt32(body,12+192));
        Check.Bytes(first[8..],body[(12+72)..(12+168)]);
        await s.Send(1834,accepted:false,payload:first[..8]);
        string unclaimed=Facts(s);
        var pending=await s.Executor.ExecuteAsync(new LocalAdventureCommand(1835){Payload=first[..8]},s.Fixture.Context,default);
        Check.True(pending.Prepared!=null);
        pending.Prepared!.Dispose();
        Check.Equal(unclaimed,Facts(s));
        await s.Send(1835,payload:first[..8]);
        await s.Send(1835,accepted:false,payload:first[..8]);
        await Close();
        s=await Open();
        state=await s.Read();
        Check.Equal(3,state.Rubies);
        Check.Equal(1,state.Conquest!.Claims[30001]);
        Check.True(state.Conquest.Cleared.SetEquals([30001]));
        Check.Equal(1L,(long)Sql(s,"SELECT progress FROM native_adventure_challenge WHERE challenge_id=113")!);
        foreach(uint id in new uint[]{10318825,10318826})
            Check.Equal(1u,LocalItemRules.All(s.Fixture.Assets).Single(x=>x.Template.TemplateId==id).Count);
        Elapse(1200);
        await s.Send(1835,payload:second[..8]);
        Check.Equal(6,(await s.Read()).Rubies);
        Check.Equal(1L,(long)Sql(s,"SELECT completed FROM native_adventure_challenge WHERE challenge_id=113")!);
        await s.Send(1833,payload:StartBody(30003));
        Elapse(7*86400);
        await s.Send(1835,payload:StartBody(30003)[..8]);
        state=await s.Read();
        Check.Equal(11,state.Rubies);
        Check.True(state.Conquest is {Area:0,Claims.Count:0,Cleared.Count:0,Runs.Length:0});
        await s.Send(1833,accepted:false,payload:StartBody(30003));
        await Close();

        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await using var client=new NativeAdventureClient(s.Fixture,rules,now:()=>time.Now);
            await client.Start();
            await client.Send(1833,first,1880,1882,1969,1970,1833);
            Check.Bytes([1],client.Frames[^1].Body);
            await client.Send(1835,first[..8],1835);
            Check.Bytes([0,1,0],client.Frames.Single().Body);
            await client.Send(1834,first[..8],1880,1882,1969,1970,1834);
            Check.Bytes([1],client.Frames[^1].Body);
            await client.Send(1833,second,1880,1882,1969,1970,1833);
            time.Now=time.Now.AddSeconds(21600);
            await client.Send(1835,second[..8],13,13,1763,1880,1882,1969,1970,1835);
            Check.Bytes([1],client.Frames[^1].Body);
            Check.Equal(1,BitConverter.ToInt32(client.Frames.Single(f=>f.Opcode==1970).Body,4));
            await client.Send(1835,second[..8],1835);
            Check.Bytes([0,1,0],client.Frames.Single().Body);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
