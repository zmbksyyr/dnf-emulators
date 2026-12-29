using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>网吧礼盒（C1542、C1629）、网吧武器租赁（C485）和优享装备租赁（C1769）。</summary>
public static class LocalRentalModule
{
    private static readonly ushort[] Requests=[485,1542,1629,1769];
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalRentalCatalog catalog,Action<uint> prepare)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:64 or 120 or 143}
                ?new(route.Key,new Handler(route.Value,catalog,prepare)):route;
        BodyProbes.Register(1769,new ParseBodyProbe(body=>{if(body.Length!=17)throw new ProtocolException("Privilege rental request must have 17 bytes");}));
        foreach(ushort op in Requests)
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null,catalog,prepare));
    }

    /// <summary>1/1769：10 组各 12 个位置（列表 U8、格子 U16），第二组为新租赁装备，其余没有变化。</summary>
    public static byte[] PrivilegeBody(IReadOnlyList<ushort> slots)
    {
        var body=new byte[125];
        body[0]=1;
        Array.Fill(body,byte.MaxValue,1,120);
        for(int i=0;i<slots.Count;i++)
        {
            body[37+i*3]=0;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(38+i*3),slots[i]);
        }
        return body;
    }

    private sealed class Handler(IFrameHandler? inner,ILocalRentalCatalog catalog,Action<uint> prepare):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is null?packet.Opcode!=1769||packet.Body.Length==17
            :inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            async Task<LocalRentalOutcome> Submit(LocalRentalCommand command)=>(await context.Session.SubmitAsync(command,token)).Outcome as LocalRentalOutcome
                ??throw new ProtocolException("Rental owner omitted its result");
            async Task Room(LocalPcRoomView? room)
            {
                if(room is not {Tier:>0})return;
                await Send(0,1505,[0,0,0,0,(byte)(room.LoginReady?0:1)]);
                await Send(0,1627,[(byte)(room.BoxReady?0:1)]);
                await Send(0,1740,[(byte)(room.Epic?1:0)]);
            }
            if(inner is not null)
            {
                var result=await inner.HandleAsync(packet,context,token);
                // 商城购买后契约清单会整包重发，网吧档位要跟着补回。
                if(packet.Opcode!=64&&result.Outcome is not ("LocalEntryTownReady" or "LocalEntryOculusReady")
                    ||context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is null)return result;
                var room=(await Submit(new(LocalRentalKind.View))).Room;
                if(room is {Tier:>0})await Send(0,66,LocalPremiumPackets.Status(room.PremiumType,uint.MaxValue));
                if(packet.Opcode!=64)await Room(room);
                return result;
            }
            byte job=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Job??byte.MaxValue;
            LocalRentalCommand? request=(packet.Opcode,packet.Body) switch
            {
                (1542,_)=>new(LocalRentalKind.LoginBox),
                (1629,_)=>new(LocalRentalKind.EpicBox),
                (485,[1,1,0,var choice])=>new(LocalRentalKind.Weapon,job,choice),
                (1769,var body)=>new(LocalRentalKind.Privilege,body[13],body[14],body[15]==1),
                _=>null
            };
            if(request?.Kind is LocalRentalKind.LoginBox)foreach(uint gift in new[]{LocalPcRoomRules.EpicLoginBox,LocalPcRoomRules.LegendaryLoginBox})prepare(gift);
            if(request?.Kind is LocalRentalKind.EpicBox)prepare(LocalPcRoomRules.EpicEquipmentBox);
            if(request?.Kind==LocalRentalKind.Weapon&&catalog.Weapons(job) is var weapons&&request.Choice<weapons.Length)prepare(weapons[request.Choice].Item);
            if(request?.Kind==LocalRentalKind.Privilege)foreach(var piece in catalog.Privilege(job,request.Choice,request.Buff))prepare(piece.Item);
            var done=request is null?new(LocalRentalKind.Weapon,Reason:"请选择一把网吧武器。"):await Submit(request);
            bool box=done.Kind is LocalRentalKind.LoginBox or LocalRentalKind.EpicBox;
            if(done.Assets is not {} assets)
            {
                await Send(1,packet.Opcode,box?[0,19,0,(byte)(done.Claimed?1:3),0,0,0]:LocalEntryPackets.Failure((byte)(packet.Opcode==485?1:20)));
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(done.Reason)));
                if(box)await Room(done.Room);
                return new("LocalRentalRejected",$"{done.Kind}; {done.Reason}");
            }
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            await Send(1,packet.Opcode,box?[1,0,0,0,0]:packet.Opcode==485?[1,0]:PrivilegeBody(done.Slots));
            if(box)await Room(done.Room);
            else await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("租赁装备已放入装备栏，早上 6 点到期。"));
            return new("LocalRentalSaved",done.Kind.ToString());
        }
    }
}
