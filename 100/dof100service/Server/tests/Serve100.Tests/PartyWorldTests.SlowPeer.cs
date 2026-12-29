using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    private static async Task SlowPeer()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var slow=new Peer(1,"SLOW",38,2);
        var mover=new Peer(2,"MOVER",38,2);
        var fast=new Peer(3,"FAST",38,2);
        var guest=new Peer(4,"GUEST",38,0);
        await using var one=slow.Session;
        await using var two=mover.Session;
        await using var three=fast.Session;
        await using var four=guest.Session;
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool pause=false;
        async ValueTask Send(byte[] raw,CancellationToken token)
        {
            if(pause)
            {
                blocked.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            await slow.Send(raw,token);
        }
        await world.RegisterAsync(one,Send,null,19,"slow",11,default);
        await Enter(world,slow);
        foreach(var peer in new[]{mover,fast,guest})
        {
            await Register(world,peer,(uint)(10+peer.Actor),"acc"+peer.Actor);
            await Enter(world,peer);
            peer.Clear();
        }
        slow.Clear();fast.Clear();
        byte[] notice=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,86,0,[0,4,0,12]);
        pause=true;
        var pending=world.SendActorNoticeAsync(four.Id,guest.Actor,one,notice,default).AsTask();
        try
        {
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(1));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(1));
            // The same actor is now really entering. His profile must follow the temporary removal.
            await world.EnterTownAsync(four,guest.View() with {Area=2},guest.Profile(),timeout.Token);
            Check.True(await world.MoveAsync(two,[1,0,2,0,5,8,0],1,timeout.Token));
            Check.True(await world.MoveAsync(two,[3,0,4,0,5,8,0],2,timeout.Token));
            Check.True(fast.Frames().Where(p=>p.Opcode==22).Select(p=>p.Body[2]).SequenceEqual(new byte[]{1,3}));
            Check.True(!pending.IsCompleted&&slow.Frames().Count==0);
        }
        finally{release.TrySetResult();}
        Check.True(await pending);
        // A final notice is a barrier for every preceding world batch on this recipient.
        Check.True(await world.SendActorNoticeAsync(four.Id,guest.Actor,one,notice,default));
        Check.True(slow.Frames().Select(p=>p.Opcode).SequenceEqual(new ushort[]{2,86,6,2,3,23,22,22,86}));

        // Saturation must retire only the blocked session, without dropping and resuming mid-sequence.
        release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            for(int i=0;i<=LocalPartyWorld.MaxPendingWorldFrames;i++)
                Check.True(await world.MoveAsync(two,[1,0,2,0,5,8,0],1,default));
            await one.Completion.WaitAsync(TimeSpan.FromSeconds(2));
            Check.True(!one.Snapshot.Active&&two.Snapshot.Active&&three.Snapshot.Active&&four.Snapshot.Active);
            Check.Equal(LocalPartyWorld.MaxPendingWorldFrames+3,fast.Frames().Count(p=>p.Opcode==22));
        }
        finally{release.TrySetResult();}
    }
}
