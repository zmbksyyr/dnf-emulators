using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGuildDonationTests
{
    private sealed class GuildFile(LocalGuildState initial):ILocalGuildStore
    {
        private string _json=JsonSerializer.Serialize(initial);
        public bool Reject;
        public LocalGuildState Load()=>JsonSerializer.Deserialize<LocalGuildState>(_json)!;
        public void Save(LocalGuildState state)
        {
            if(Reject)throw new IOException("test guild file write failed");
            _json=JsonSerializer.Serialize(state);
        }
    }
    private sealed class Other:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("Other"));
    }
    internal static async Task Donation()
    {
        await using var f=await ActivityFixture.New("guild-donation",(store,inner,_)=>new LocalGuildFeeExecutor(store,inner));
        var actor=f.Account.Selected!;
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:200000-f.Assets.Gold),nextCharacter:actor);
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,actor,next,default))
        {w.Commit();await f.Reseed(w.ProposedAccount);}
        LocalGuild Guild(long created=99)=>new(){Id=35,Name="捐款",CreatedAt=created,
            Members=[new(){Id=actor.Id,Grade=LocalGuildRules.MemberGrade,Name=actor.Name,Account=f.Account.Account}]};
        var file=new GuildFile(new(){Guilds=[Guild()]});
        LocalGuild Saved()=>file.Load().Guilds.Single();
        IFrameHandler Start(GuildFile source)
        {
            var service=new LocalGuildService(source,null,NullLogger.Instance,f.Time){DonationStore=f.Store};
            return service.DonationRoutes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,17),new Other())]).Single().Value;
        }
        var handler=Start(new GuildFile(new()));
        async Task Send(ushort seq,string text,string outcome="GuildDonationRejected",byte mode=2)
        {
            f.Frames.Clear();
            var body=new PacketWriter().U8(mode).Raw(new byte[6]).Block(CodePagesEncodingProvider.Instance.GetEncoding(54936)!.GetBytes(text)).Bytes();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,17,seq,body),TransportKind.Game,PacketDirection.ClientToServer);
            var result=await handler.HandleAsync(packet,f.Context,default);
            Check.True(result.Outcome==outcome,$"C17 #{seq} {result.Outcome} {result.Detail}");
            Check.Equal(outcome=="GuildDonation",f.Frames.Any(p=>p.Opcode==13));
        }
        await Send(1,"公会捐款 10000");
        handler=Start(file);
        await Send(2,"公会捐款说明","Other");
        await Send(3,"公会捐款 -1");
        await Send(4,"公会捐款 0");
        await Send(5,"公会捐款 200001");
        await Send(6,"公会捐款 4294967296");
        Check.Equal(200000L,f.Assets.Gold);
        await Send(7,"公会捐款 10000","GuildDonation",6);
        await Send(7,"公会捐款 10000");
        Check.Equal(10000u,Saved().PublicFunds);
        Check.Equal(190000L,f.Assets.Gold);
        file.Reject=true;
        await Send(8,"公会捐款 3000","GuildDonation");
        Check.Equal(10000u,Saved().PublicFunds);
        Check.Equal(187000L,(await f.Store.ReadAssetsAsync(f.Account,default)).Gold);
        Check.Equal(13000L,(await f.Store.ReadGuildDonationsAsync(default)).Single().Total);
        file.Reject=false;
        handler=Start(file);
        await Send(9,"公会捐款 1000001");
        Check.Equal(13000u,Saved().PublicFunds);
        Check.Equal(13000L,Saved().DonationsApplied);
        var changed=file.Load();changed.Guilds.Single().PublicFunds-=2000;file.Save(changed);
        handler=Start(file);
        await Send(10,"公会捐款 1000","GuildDonation");
        Check.Equal(12000u,Saved().PublicFunds);
        Check.Equal(14000L,Saved().DonationsApplied);
        var recreated=Guild(100);recreated.PublicFunds=999990;file.Save(new(){Guilds=[recreated]});
        handler=Start(file);
        await Send(11,"公会捐款 11");
        await Send(12,"公会捐款 10","GuildDonation");
        await Send(13,"公会捐款 1");
        Check.Equal(1000000u,Saved().PublicFunds);
        Check.Equal(10L,Saved().DonationsApplied);
        Check.Equal(185990L,(await f.Store.ReadAssetsAsync(f.Account,default)).Gold);
    }
}
