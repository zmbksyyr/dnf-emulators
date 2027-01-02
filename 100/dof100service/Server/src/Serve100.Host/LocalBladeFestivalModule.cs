using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBladeFestivalModule
{
    public static byte[] Roster(LocalAccountSnapshot account,LocalBladeBook book)
    {
        var data=new byte[9];
        int index=Array.FindIndex(account.Characters.ToArray(),book.Member);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2),index);
        if(index>=0)
        {
            data[1]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6),book.InitialLevel);
        }
        return data;
    }
    public static byte[] Missions(LocalBladeBook book)
    {
        // 003B25D0 先取 EV851，读模式 0、修炼经验和 0x320 字节的任务数组。
        var data=new byte[808];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4),book.Experience);
        foreach(var (id,value) in book.Progress)
        {
            int offset=8+8*id;
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset),value);
            data[offset+4]=checked((byte)book.Claimed.GetValueOrDefault(id));
        }
        return data;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:4 or 5 or 6 or 8 or 120 or 46 or 26 or 235}
                ?new(route.Key,new Refresh(route.Value)):route;
    }
    private sealed class Refresh(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(!LocalFestivalCalendar.Active(368)||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} owner)return result;
            // N108 creates EV368 with its registration count set to -1. Both the list and
            // selection need N1588 even when the account has never created a Blade.
            bool roster=result.Outcome is "LocalEntryList" or "LocalEntrySelected" or "LocalEntryCreated" or "LocalEntryDeleted";
            if(roster&&!owner.Characters.Any(LocalBladeStory.IsBlade))
            {
                await SendRoster(context,owner,new(),packet.Sequence,token);
                return result;
            }
            bool dismantled=packet.Opcode is 26 or 235&&result.Outcome is "LocalCommerceDisassembled" or "LocalExpertJobApplied" or "LocalExpertServiceApplied"
                &&context.Session.Snapshot.Get<LocalBladeRegistration>()?.Active(owner)==true;
            if(!roster&&(owner.Selected is not {} actor||!LocalBladeStory.IsBlade(actor)
                ||!dismantled&&result.Outcome is not ("LocalEntryTownReady" or "LocalDungeonSettlementCompleted")))return result;
            var effect=await context.Session.SubmitAsync(new LocalBladeFestivalCommand(roster?LocalBladeFestivalAction.Roster:LocalBladeFestivalAction.Visit),token);
            if(effect.Outcome is LocalBladeFestivalOutcome {Book:{} book})
            {
                if(roster)await SendRoster(context,owner,book,packet.Sequence,token);
                else await Push(context,owner,book,packet.Sequence,token);
            }
            return result;
        }
    }
    private static ValueTask SendRoster(RouteContext context,LocalAccountSnapshot owner,LocalBladeBook book,ushort sequence,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1588,sequence,Roster(owner,book)),token);
    private static async ValueTask Push(RouteContext context,LocalAccountSnapshot owner,LocalBladeBook book,ushort sequence,CancellationToken token)
    {
        if(owner.Selected is not {} actor||!LocalBladeStory.IsBlade(actor))return;
        bool member=book.Member(actor);
        var info=new byte[43];
        info[0]=member?(byte)1:(byte)0;
        info[4]=1;
        if(member&&book.Guide)info[10]=1;
        await Send(1589,info);
        await Send(2085,Missions(member?book:new()));
        ValueTask Send(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }

    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        int Field(int offset)=>BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(offset));
        int id=Field(0),action=Field(4);
        LocalBladeFestivalCommand? request=(packet.Opcode,id,action,packet.Body.Length) switch
        {
            (681,368,1,16) when Field(12)==0=>new(LocalBladeFestivalAction.Register,Field(8)),
            (681,368,2,12)=>new(LocalBladeFestivalAction.Guide,Field(8)),
            (680,851,_,8)=>new(LocalBladeFestivalAction.Claim,action),
            _=>null
        };
        var outcome=request==null?null:(await context.Session.SubmitAsync(request,token)).Outcome as LocalBladeFestivalOutcome;
        bool ok=outcome?.Book!=null;
        if(outcome is {Book:{} book})
        {
            if(outcome.Assets!=null)
                foreach(var (opcode,body) in LocalCommerceModule.MailboxProjection(outcome.Account))await Send(0,opcode,body);
            if(request!.Action==LocalBladeFestivalAction.Register)await SendRoster(context,outcome.Account,book,packet.Sequence,token);
            await Push(context,outcome.Account,book,packet.Sequence,token);
        }
        var ack=new byte[ok?45:packet.Opcode==681?47:7];
        if(ok)ack[0]=1;
        else ack[1]=19;
        BinaryPrimitives.WriteInt32LittleEndian(ack.AsSpan(ok?1:3),id);
        if(ok&&request?.Action==LocalBladeFestivalAction.Guide)
        {
            ack[5]=1;
            ack[9]=(byte)request.Value;
        }
        await Send(1,packet.Opcode,ack);
        return new("LocalBladeFestival"+(outcome?.Status??"Invalid"),outcome?.Reason);
        ValueTask Send(byte cls,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
    }
}
