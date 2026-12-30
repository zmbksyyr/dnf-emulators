using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>直接生效道具（C44 / C507）和选角界面背景（C1724，N1767）。</summary>
public static class LocalTagItemModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalTagItemCatalog catalog,LocalPartyWorld? world=null,Action<uint>? prepare=null)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:7 or 8 or 44 or 507}
                ?new(route.Key,new Handler(route.Value,catalog)):route;
        BodyProbes.Register(988,new ParseBodyProbe(body=>{if(body.Length!=4)throw new ProtocolException("Pet seal request must be two U16");}));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,988),new PetSeal(catalog,prepare));
        BodyProbes.Register(251,new ParseBodyProbe(body=>{if(body.Length!=6)throw new ProtocolException("Town effect request must be U32 and U16");}));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,251),new TownEffect(catalog,world));
        BodyProbes.Register(1724,new ParseBodyProbe(body=>{if(body.Length!=3)throw new ProtocolException("Roster background request must be U8 and U16");}));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1724),new Handler(null,catalog));
    }

    // N1767：当前组 U8、编号 U16、数量 U8，每条为组 U8、编号 U16、到期秒 I32。
    public static byte[] ImagesBody(LocalRosterImages images)
    {
        var writer=new PacketWriter().U8(images.Group).U16(images.Number).U8(checked((byte)images.Owned.Length));
        foreach(var image in images.Owned)writer.U8(image.Group).U16(image.Number).U32(int.MaxValue);
        return writer.Bytes();
    }

    // C988：封印胶囊格子 U16、宠物格子 U16，成功时原样返回。
    private sealed class PetSeal(ILocalTagItemCatalog catalog,Action<uint>? prepare):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Body.Length==4;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
            ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(packet.Body),target=BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(2));
            if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay.SpecialAssets.Items
                    .FirstOrDefault(x=>x.Location==7&&x.Slot==target) is {} pet&&catalog.Capsule(pet.Template.TemplateId) is >0 and var capsule)
                prepare?.Invoke(capsule);
            var result=(await context.Session.SubmitAsync(new LocalPetSealCommand(slot,target),token)).Outcome as LocalTagItemOutcome
                ??throw new ProtocolException("Pet seal omitted its result");
            if(result.Assets is not {} assets)
            {
                await Send(1,988,LocalEntryPackets.Failure(20));
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalUseItemRules.Notice(result.Reason)));
                return new("LocalPetSealRejected",result.Reason);
            }
            var character=result.Account!.Selected!;
            await Send(1,988,[1,..packet.Body]);
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            await Send(0,13,LocalSpecialAssetsModule.PetBagPacket(character,assets));
            await Send(0,105,LocalSpecialAssetsPackets.Creatures(character.Gameplay.SpecialAssets.Items.Where(x=>x.Pet is not null)
                .Select(x=>LocalSpecialAssetsModule.CreatureView(x,names:context.PetNames)).ToArray()));
            return new("LocalPetSealed",target.ToString());
        }
    }

    // C251：道具 U32、格子 U16。N219 让同场景玩家一起看到烟火。
    private sealed class TownEffect(ILocalTagItemCatalog catalog,LocalPartyWorld? world):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Body.Length==6;
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            uint item=BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            ushort slot=BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(4));
            var result=catalog.Get(item) is {Kind:LocalTagItemKind.TownEffect}
                ?(await context.Session.SubmitAsync(new LocalTagItemCommand(slot,item),token)).Outcome as LocalTagItemOutcome:null;
            if(result?.Assets is not {} assets)
            {
                await Send(1,251,LocalEntryPackets.Failure(22));
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(
                    result is null?"暂时不能燃放这种烟火，道具已保留。":LocalUseItemRules.Notice(result.Reason)));
                return new("LocalTownEffectRejected",$"{item}; {result?.Reason}");
            }
            await Send(1,251,new PacketWriter().U8(1).U16(slot).U8(0).Bytes());
            byte[] display=new PacketWriter().U16(checked((ushort)result.Account!.Selected!.Id)).U32(item).U8(0).Bytes();
            await Send(0,219,display);
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            if(world!=null)await world.SendToSceneAsync(context.Session,0,219,display,token);
            return new("LocalTownEffectUsed",item.ToString());
            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
        }
    }

    private sealed class Handler(IFrameHandler? inner,ILocalTagItemCatalog catalog):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is null?packet.Body.Length==3:inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode is 7 or 8 or 1724)
            {
                RouteResult? list=inner is null?null:await inner.HandleAsync(packet,context,token);
                if(list is {Outcome:not ("LocalEntryList" or "LocalEntryReturned")})return list;
                var request=inner is null?new LocalRosterImageCommand(packet.Body[0],BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1))):new();
                var view=(await context.Session.SubmitAsync(request,token)).Outcome as LocalTagItemOutcome;
                if(view?.Images is {} images)await Send(0,1767,ImagesBody(images));
                return list??new("LocalRosterImage"+(view?.Status??"Rejected"),view?.Reason);
            }
            ushort slot;uint item;byte[] accepted,rejected;
            if(packet.Opcode==44)
            {
                var use=LocalPotionPackets.Read(packet.Body);
                (slot,item,accepted,rejected)=(use.Slot,use.List==0?use.TemplateId:0,LocalPotionPackets.Accepted(use),LocalPotionPackets.Rejected(use));
            }
            else
            {
                var use=LocalQuestTicketPackets.Read(packet.Body);
                item=use.List==0&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} bag
                    ?LocalItemRules.All(bag).FirstOrDefault(i=>i.Location==0&&i.Slot==use.Slot)?.Template.TemplateId??0:0;
                (slot,accepted,rejected)=(use.Slot,LocalQuestTicketPackets.Accepted(use),LocalQuestTicketPackets.Rejected(use));
            }
            if(item==0||catalog.Get(item) is null or {Kind:LocalTagItemKind.TownEffect})return await inner!.HandleAsync(packet,context,token);
            var result=(await context.Session.SubmitAsync(new LocalTagItemCommand(slot,item),token)).Outcome as LocalTagItemOutcome
                ??throw new ProtocolException("Tag item omitted its result");
            if(result.Assets is not {} assets)
            {
                await Send(1,packet.Opcode,rejected);
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalUseItemRules.Notice(result.Reason)));
                return new("LocalTagItemRejected",$"{item}; {result.Reason}");
            }
            await Send(1,packet.Opcode,accepted);
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            if(result.Kind==LocalTagItemKind.AccountCargo)await Send(0,13,LocalAssetsModule.CargoPacket(assets,12));
            if(result.Oculus is {} oculus)await Send(0,LocalOculusPackets.StateOpcode,LocalOculusModule.RunningState(oculus));
            string? done=result.Kind switch
            {
                LocalTagItemKind.RosterImage=>"已获得特殊背景。返回角色选择，在设置的特殊背景画面中选择使用。",
                LocalTagItemKind.AccountCargo=>$"帐号金库 · 金库已扩展到 {assets.AccountCargoCapacity} 格。",
                _=>null
            };
            if(done is not null)await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(done));
            return new("LocalTagItemUsed",$"{item}; {result.Kind}");

            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
        }
    }
}
