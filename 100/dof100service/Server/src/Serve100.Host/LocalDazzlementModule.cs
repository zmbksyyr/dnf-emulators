using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDazzlementModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalPvfItemTemplates items)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143 or 35 or 36 or 16 or 39 or 42 or 72}
                ?new(route.Key,new Handler(route.Value,items)):route;
        BodyProbes.Register(1584,new ParseBodyProbe(body=>Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1584),new Handler(null,items));
    }

    public static ImmutableArray<LocalDazzlementChoice> Read(ReadOnlySpan<byte> body)
    {
        if(body.Length==46)body=body[13..];
        if(body.Length!=33||body[0]!=4)throw new ProtocolException("Invalid Dazzlement claim");
        var slots=ImmutableArray.CreateBuilder<LocalDazzlementChoice>(4);
        for(int i=1;i<33;i+=8)
            slots.Add(new(BinaryPrimitives.ReadInt32LittleEndian(body[i..]),BinaryPrimitives.ReadUInt32LittleEndian(body[(i+4)..])));
        return slots.MoveToImmutable();
    }

    public static byte[] Result(LocalDazzlementEntry e,uint elapsed)
    {
        bool key=LocalDazzlement.Keys(e.Depth)>LocalDazzlement.Keys(e.Depth-1);
        var w=new PacketWriter().U32(elapsed).U32(0).U8((byte)(1+e.Prizes.Length+(key?1:0)))
            .U32(LocalDazzlement.Material).U32(e.Fixed);
        foreach(var p in e.Prizes)w.U32(p.Item).U32(p.Count);
        if(key)w.U32(LocalDazzlement.Key).U32(1);
        return w.Bytes();
    }

    public static byte[] Window(LocalDazzlementBoard board)
    {
        var box=board.Box;
        var w=new PacketWriter().U8(3).I32(board.CurrentDepth).U8(Flag(box.CanTake(board.Day)))
            .I32(board.ClearedToday?1:0).U8(Flag(box.Week<LocalDazzlement.Week(board.Day))).U8(4);
        w.U8(Flag(box.Depth>0&&box.Fixed==0)).U8(1).U32(LocalDazzlement.Material).U32(box.Fixed);
        for(int i=1;i<=3;i++)
        {
            var chosen=box.Items.FirstOrDefault(p=>p.ClaimedSlot==i);
            w.U8(Flag(chosen!=null)).U8(Flag(i<=box.Keys)).U32(chosen?.Item??0).U32(chosen?.Count??0);
        }
        w.U16((ushort)box.Items.Length);
        foreach(var p in box.Items)w.U32(p.ClaimedSlot==0?p.Item:uint.MaxValue).U32(p.ClaimedSlot==0?p.Count:0);
        return w.Bytes();
    }
    private static byte Flag(bool yes)=>yes?(byte)1:(byte)0;
    private sealed class Handler(IFrameHandler? inner,LocalPvfItemTemplates items):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is null?packet.Body.Length is 33 or 46:inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            ValueTask Send(byte cls,ushort op,byte[] bytes)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,bytes),token);
            ValueTask Text(string msg)=>Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(msg));
            async Task Publish(LocalDazzlementBoard board)
            {
                var roster=new PacketWriter().U8((byte)board.Seats.Length);
                foreach(var seat in board.Seats)roster.Block(Encoding.UTF8.GetBytes(seat.Name)).U8(Flag(seat.Day==board.Day));
                await Send(0,1596,roster.Bytes());
                await Send(0,1593,Window(board));
            }
            if(inner is null)
            {
                var choices=Read(packet.Body);
                if(session.Snapshot.Get<LocalDazzlementPage>() is {} current)
                {
                    try
                    {
                        LocalDazzlement.Select(current.View,choices,out var selected);
                        foreach(var p in selected)items.PrepareGm(p.Item);
                    }
                    catch(InvalidDataException e)
                    {
                        await Send(1,1584,LocalEntryPackets.Failure(20));
                        await Text(e.Message);
                        return new("LocalDazzlementRejected");
                    }
                    if((await session.SubmitAsync(new LocalDazzlementCommand(choices),token)).Outcome is
                        LocalDazzlementOutcome {Board:{} claimed,Assets:{} assets,Account:{} account})
                    {
                        await Send(1,1584,[1]);
                        await LocalAssetsModule.ProjectGameplayAsync(context,packet.Sequence,account,assets,token);
                        await Publish(claimed);
                        return new("LocalDazzlementClaimed");
                    }
                }
                await Send(1,1584,LocalEntryPackets.Failure(20));
                await Text("贮藏箱奖励未领取，请检查背包空位并重新查看贮藏箱。");
                return new("LocalDazzlementRejected");
            }
            var before=session.Snapshot.Get<LocalDungeonState>();
            var result=await inner.HandleAsync(packet,context,token);
            var run=session.Snapshot.Get<LocalDungeonState>();
            if(packet.Opcode==16&&run is {DazzlementEntry:{} entered,Phase:LocalDungeonPhase.Loading}&&before?.RunId!=run.RunId)
                await Text($"眩惑之塔 · 地下 {entered.Depth} 层");
            bool won=packet.Opcode==39&&before is {DungeonCleared:false,DazzlementEntry:not null}&&run is {DungeonCleared:true};
            if(won||result.Outcome is "LocalEntryTownReady" or "LocalEntryTownAreaChanged"||
                before?.DazzlementEntry!=null&&packet.Opcode is 42 or 72&&run?.Phase==LocalDungeonPhase.Idle)
                if((await session.SubmitAsync(new LocalDazzlementCommand(),token)).Outcome is LocalDazzlementOutcome {Board:{} board})
                    await Publish(board);
            return result;
        }
    }
}
