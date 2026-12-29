using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalProperDungeonModule
{
    // 37.9.13.0 RVA 01289F40 reads 26 bytes, native N1616 template is padded to 32.
    public static byte[] State(LocalProperDungeonState state)
    {
        var data=new byte[32];
        data[0]=4;
        for(int i=0;i<4;i++)BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(1+4*i),state.Clears[i]);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(17),state.Claimed);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(21),state.Bonus?1:0);
        data[25]=(byte)state.Slot;
        return data;
    }

    public static async ValueTask<byte[]> BootstrapAsync(GameSession session,CancellationToken token)
    {
        if(!LocalFestivalCalendar.Active(374))return [];
        try
        {
            var result=await session.SubmitAsync(new LocalProperDungeonCommand(),token);
            return result.Outcome is LocalProperDungeonOutcome {State:{} state}?State(state):[];
        }
        catch(NotSupportedException){return [];}
    }

    // 0128A6D0 sends (374,2), 0128A720 sends (374,1,zero-based week).
    public static bool Accepts(WirePacket packet)=>packet.Opcode==680&&packet.Body.Length is 8 or 12
        &&BitConverter.ToInt32(packet.Body)==374&&BitConverter.ToInt32(packet.Body,4)==(packet.Body.Length==8?2:1);

    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(!Accepts(packet))return new("LocalProperDungeonInvalid","Invalid 374 action");
        var command=new LocalProperDungeonCommand(BitConverter.ToInt32(packet.Body,4),
            packet.Body.Length==12?BitConverter.ToInt32(packet.Body,8):0);
        var result=(await context.Session.SubmitAsync(command,token)).Outcome as LocalProperDungeonOutcome;
        bool ok=result?.Status=="Changed";
        if(result is {Status:"Changed"})
            foreach(var (op,body) in LocalCommerceModule.MailboxProjection(result.Account))await Send(0,op,body);
        await Send(1,680,LocalSideEventsModule.Reply(680,ok,packet.Body));
        if(result?.State is {} state)await Send(0,1616,State(state));
        return new("LocalProperDungeon"+(result?.Status??"Invalid"),result?.Reason);
        ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
    }
}
