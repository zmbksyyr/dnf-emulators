using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private static async Task AdventureVisit()
    {
        var setup=await Create("visit");
        var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        await using var world=new LocalPartyWorld(new LocalPartyOptions{EnableUdp=false},new ServerOptions(),NullLogger.Instance);
        GameSession Client(string account)=>new(8,new LocalAdventureExecutor(store,Rules,
            new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()))){Account=account};
        await using var viewer=Client("visitor01");
        await using var target=Client("visitor02");
        async Task<LocalCharacterView> Enter(GameSession session,string name,string group)
        {
            await session.SubmitAsync(new LocalLoginCommand());
            await session.SubmitAsync(new LocalListCommand());
            await session.SubmitAsync(new LocalCreateCommand(0,name));
            await session.SubmitAsync(new LocalSelectCommand(0));
            await session.SubmitAsync(new LocalTownSyncCommand());
            await session.SubmitAsync(new LocalTownSyncCommand());
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            using(LocalAccountContext.Use(session.Account))
                Check.True(await store.NameAdventureAsync(account,group,false,Start,default));
            var c=account.Selected!;
            await world.RegisterAsync(session,(_,_)=>ValueTask.CompletedTask,null,19,session.Account,c.Id,default);
            var view=new LocalCharacterView(c.Id,c.Name,c.Job,c.Level,0,1,new byte[92],true,38,2,450,234,5,3){Channel=19};
            await world.EnterTownAsync(session,view,LocalEntryPackets.Mode0(view,true),default);
            return view;
        }
        var me=await Enter(viewer,"访客甲","FirstTeam");
        var other=await Enter(target,"团长乙","SecondTeam");
        Sql(setup,"""
            UPDATE native_adventure_account SET experience=500000031 WHERE name='SecondTeam';
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT account_id,'adventure_expedition','{"Honor":27,"Valor":19,"ConsecutiveLoginDays":9}','2030-01-01'
            FROM native_adventure_account WHERE name='SecondTeam';
            """);
        var handler=LocalAdventureModule.Routes(Rules,world).Single(r=>r.Key.Opcode==1395).Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(viewer,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task<byte[]> Request()
        {
            frames.Clear();
            var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1395,51,
                [(byte)other.Id,(byte)(other.Id>>8),..new byte[14]]),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            Check.True(frames.Single() is {Class:1,Opcode:1395,Sequence:51});
            return frames.Single().Body;
        }
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var visible=await Request();
            Check.Equal((byte)1,visible[0]);
            Check.Equal(other.Id,BitConverter.ToUInt16(visible,1));
            Check.Equal(2u,BitConverter.ToUInt32(visible,19));
            Check.Equal(31UL,BitConverter.ToUInt64(visible,27));
            Check.True(visible.AsSpan().IndexOf("SecondTeam"u8)>=0);
            Check.Equal(0u,BitConverter.ToUInt32(visible,19+20));
            Check.Equal(0u,BitConverter.ToUInt32(visible,19+5272));
            Check.Equal(0u,BitConverter.ToUInt32(visible,19+5280));
            Check.Equal(me.Id,viewer.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id);
            await world.UpdateTownAsync(target,other with {Area=3},default);
            Check.Bytes(LocalEntryPackets.Failure(7),await Request());
            await world.UpdateTownAsync(target,other,default);
            Check.Bytes(visible,await Request());
            await world.DisconnectAsync(target,default);
            Check.Bytes(LocalEntryPackets.Failure(7),await Request());
        }
        finally{NativeGameCodec.Enabled=native;}
    }
}
