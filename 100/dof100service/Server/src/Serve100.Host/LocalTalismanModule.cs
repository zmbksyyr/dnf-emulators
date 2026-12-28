using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>护石符文：专用栏位、礼盒、穿戴、镶嵌与工坊。共用 19/20/27/44/160 时只接管涉及列表 46 的请求。</summary>
public static class LocalTalismanModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        Func<uint,bool> box,Func<uint,LocalGiftBoxDefinition?> gift)
    {
        foreach(var route in inner)
        {
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1})yield return route;
            else if(route.Key.Opcode is 120 or 143)yield return new(route.Key,new Login(route.Value));
            else if(route.Key.Opcode is 19 or 20 or 27 or 44 or 160)yield return new(route.Key,new Shared(route.Value,box,gift));
            else if(route.Key.Opcode is LocalClassChangePackets.ReplacementOpcode or LocalClassChangePackets.TicketOpcode)
                yield return new(route.Key,new ClassChange(route.Value));
            else yield return route;
        }
        foreach(ushort opcode in LocalTalismanPackets.Opcodes)
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>LocalTalismanPackets.Read(opcode,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Workshop());
        }
    }

    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView character)
    {
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account||character.Id!=account.Selected?.Id
            ||context.Session.Snapshot.Get<LocalTalismanState>() is not {} state||!state.Current(account))return character;
        var worn=state.Rows.Where(x=>x.Worn).Select(View).ToArray();
        if(worn.Length==0)return character;
        var runes=new uint[9];
        foreach(var row in state.Rows.Where(x=>x.Socketed))runes[row.Slot-LocalTalismanRow.FirstSocket]=row.Template;
        return character with {Talismans=worn,SocketedRunes=runes};
    }
    private static LocalTalismanView View(LocalTalismanRow row)=>new(row.Slot,row.Template,row.Sockets.ToArray());
    private static byte[] Wire(LocalTalismanRow row)=>LocalTalismanPackets.Row(row.Slot,row.Template,row.Sockets.AsSpan());
    internal static byte[] Inventory(LocalTalismanState state)
        =>LocalTalismanPackets.Inventory(state.Rows.Where(x=>!x.Worn).OrderBy(x=>x.Slot).Select(Wire).ToArray());
    private static byte[] Worn(LocalTalismanState state,ushort slot)
        =>LocalTalismanPackets.Worn(slot,state.Rows.SingleOrDefault(x=>x.Worn&&x.Slot==slot) is {} row?View(row):null);

    private static ValueTask Send(RouteContext context,WirePacket packet,byte @class,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,@class,opcode,packet.Sequence,body),token);
    private static async ValueTask<LocalTalismanOutcome> Submit(RouteContext context,LocalTalismanCommand command,CancellationToken token)
    {
        var outcome=(await context.Session.SubmitAsync(command,token)).Outcome as LocalTalismanOutcome??new("Unavailable");
        if(outcome.Status=="Lease")throw new ProtocolException("Talisman account owner is retired");
        await context.RecordResultAsync("LocalTalisman"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
            {Action=command.Action.ToString(),Slots=command.Slots.ToArray(),command.Template,outcome.Reason,
                Awards=outcome.Awards.IsDefault?[]:outcome.Awards.Select(x=>new{x.Row.Slot,x.Row.Template,x.Upgraded}).ToArray(),ClientUI="NOT_OBSERVED"}));
        return outcome;
    }
    private static async ValueTask<RouteResult> Finish(RouteContext context,WirePacket packet,LocalTalismanOutcome outcome,CancellationToken token)
    {
        if(outcome is not {Status:"Applied"}&&!string.IsNullOrWhiteSpace(outcome.Reason)&&outcome.Status!="Invalid")
            await Send(context,packet,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.Reason),token);
        return new("LocalTalisman"+outcome.Status,outcome.Reason);
    }

    private sealed class Login(IFrameHandler inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome!="LocalEntryTownReady")return result;
            if((await context.Session.SubmitAsync(new LocalTalismanCommand(LocalTalismanAction.Inventory),token)).Outcome
                is not LocalTalismanOutcome {Status:"Inventory",State:{} state})return result;
            // 换角色时客户端仍留着上一名角色的护石栏，空栏也要覆盖。
            await Send(context,packet,0,13,Inventory(state),token);
            var worn=state.Rows.Where(x=>x.Worn).ToArray();
            foreach(var row in worn)await Send(context,packet,0,14,Worn(state,row.Slot),token);
            // 进城时的 Mode1 早于护石读取，镶嵌的符文只能由 Mode1 应用，补发一次。
            if(worn.Length>0&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} character)
                await Send(context,packet,0,2,LocalActorProjection.Mode1(context,
                    LocalSpecialAssetsModule.Decorate(character,LocalEntryModule.View(character)),true),token);
            return result;
        }
    }

    private sealed class ClassChange(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||context.Session.Snapshot.Get<LocalTalismanState>() is not {} state
                ||!state.Current(account)||!state.Rows.Any(x=>x.Worn))return await inner.HandleAsync(packet,context,token);
            await Send(context,packet,1,packet.Opcode,packet.Opcode==LocalClassChangePackets.ReplacementOpcode
                ?LocalClassChangePackets.ReplacementResult(7,character.Gameplay.ClassReplacementCount):LocalClassChangePackets.Rejected(),token);
            return await Finish(context,packet,new("Rejected","请先卸下护石再变更职业。"),token);
        }
    }

    private sealed class Shared(IFrameHandler inner,Func<uint,bool> box,Func<uint,LocalGiftBoxDefinition?> gift):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var body=packet.Body;
            switch(packet.Opcode)
            {
                case 19 when body.Length>11&&(body[0]==LocalTalismanPackets.List||body[11]==LocalTalismanPackets.List):
                    return await Move(packet,context,token);
                case 20 when body.Length>=10&&LocalInventorySortPackets.Read(body).List==LocalTalismanPackets.List:
                {
                    var outcome=await Submit(context,new(LocalTalismanAction.Sort),token);
                    if(outcome is {Status:"Applied",State:{} state})await Send(context,packet,0,13,Inventory(state),token);
                    await Send(context,packet,1,20,outcome.Status=="Applied"?LocalInventorySortPackets.Accepted(LocalTalismanPackets.List)
                        :LocalInventorySortPackets.Rejected(LocalTalismanPackets.List),token);
                    return await Finish(context,packet,outcome,token);
                }
                case 27:
                {
                    ushort slot=LocalLotteryPackets.Read(body).SourceSlot;
                    if(context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==slot) is not {} source
                        ||!box(source.Template.TemplateId))break;
                    return await Open(packet,context,slot,row=>LocalTalismanPackets.BoxOpened(slot,row),()=>LocalLotteryPackets.Rejected(),token);
                }
                case 44:
                {
                    var use=LocalPotionPackets.Read(body);
                    if(use.List!=0||!box(use.TemplateId))break;
                    return await Open(packet,context,use.Slot,_=>LocalPotionPackets.Accepted(use),()=>LocalPotionPackets.Rejected(use),token);
                }
                case 160 when body.Length==14:
                {
                    ushort slot=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(body);
                    const uint id=LocalTalismanRules.StigmaSelectionBox;
                    if(context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.Any(x=>x.Location==0&&x.Slot==slot&&x.Template.TemplateId==id)!=true
                        ||gift(id) is not {} definition)break;
                    LocalGiftBoxUseRequest use;
                    try{use=LocalCommercePackets.ReadGiftBoxUse(body);}
                    catch(ProtocolException){break;}
                    if(use.Candidates is not [{Items:[var target],Attributes:[]}])break;
                    return await Open(packet,context,slot,_=>LocalCommercePackets.SelectionBoxOpened(id,slot,[new(target,1,0)]),
                        ()=>LocalCommercePackets.Rejected(4),token,new(LocalTalismanAction.Select)
                        {Slots=[slot],Target=target,Selection=new(definition,use.Category,use.Subcategory)});
                }
            }
            return await inner.HandleAsync(packet,context,token);
        }

        private static async ValueTask<RouteResult> Open(WirePacket packet,RouteContext context,ushort slot,Func<byte[],byte[]> accepted,
            Func<byte[]> rejected,CancellationToken token,LocalTalismanCommand? command=null)
        {
            var outcome=await Submit(context,command??new(LocalTalismanAction.Open){Slots=[slot]},token);
            if(outcome is {Status:"Applied",State:{} state,Assets:{} assets,Awards:[var award]})
            {
                // 客户端回调会先扣一个来源礼盒，再插入产物；随后的完整列表使两边一致。
                await Send(context,packet,1,packet.Opcode,accepted(Wire(award.Row)),token);
                await Send(context,packet,0,13,LocalAssetsModule.BagPacket(assets),token);
                await Send(context,packet,0,13,Inventory(state),token);
            }
            else await Send(context,packet,1,packet.Opcode,rejected(),token);
            return await Finish(context,packet,outcome,token);
        }

        private static async ValueTask<RouteResult> Move(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAssetsPackets.ReadMove(packet.Body);
            // C19 可把空格放在前端、物品放在后端：卸下护石，或在栏内和孔位间拖动。
            // 按实际物品方向规划，回包保留客户端的端点顺序。
            bool reverse=dto is {SourceList:46,SourceInstance:0,DestinationInstance:not 0,DestinationList:3 or 17 or 46};
            var command=reverse
                ?new LocalTalismanCommand(LocalTalismanAction.Move){SourceList=dto.DestinationList,DestinationList=dto.SourceList,
                    Slots=[dto.DestinationSlot,dto.SourceSlot],Template=dto.DestinationInstance,ReverseUnequip=true}
                :new LocalTalismanCommand(LocalTalismanAction.Move){SourceList=dto.SourceList,DestinationList=dto.DestinationList,
                    Slots=[dto.SourceSlot,dto.DestinationSlot],Template=dto.SourceInstance};
            var outcome=await Submit(context,command,token);
            if(outcome is not {Status:"Applied",State:{} state})
            {
                await Send(context,packet,1,19,LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList),token);
                return await Finish(context,packet,outcome,token);
            }
            ushort source=reverse?outcome.Destination:dto.SourceSlot,target=reverse?dto.DestinationSlot:outcome.Destination;
            await Send(context,packet,1,19,LocalAssetsPackets.MoveAccepted(dto.SourceList,source,dto.Count,dto.DestinationList,target),token);
            await Send(context,packet,0,13,Inventory(state),token);
            var changed=new HashSet<ushort>();
            foreach(var (list,slot) in new[]{(dto.SourceList,source),(dto.DestinationList,target)})
                if(list!=LocalTalismanPackets.List)changed.Add(slot);
                else if(slot>=LocalTalismanRow.FirstSocket)changed.Add((ushort)(LocalTalismanRow.FirstWorn+(slot-LocalTalismanRow.FirstSocket)/3));
            foreach(ushort slot in changed.Order())await Send(context,packet,0,14,Worn(state,slot),token);
            return await Finish(context,packet,outcome,token);
        }
    }

    private sealed class Workshop:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalTalismanPackets.Read(packet.Opcode,packet.Body);
            var action=request.Op switch
            {
                LocalTalismanOp.Socket=>LocalTalismanAction.Socket,LocalTalismanOp.Unsocket=>LocalTalismanAction.Unsocket,
                LocalTalismanOp.Compound=>LocalTalismanAction.Compound,LocalTalismanOp.AutoCompound=>LocalTalismanAction.AutoCompound,
                LocalTalismanOp.Refine=>LocalTalismanAction.Refine,LocalTalismanOp.Retune=>LocalTalismanAction.Retune,
                LocalTalismanOp.Exchange=>LocalTalismanAction.Exchange,_=>LocalTalismanAction.Upgrade
            };
            var outcome=await Submit(context,new(action){Family=request.Family,Mode=request.Mode,IncludeOwn=request.IncludeOwn,Rarity=request.Rarity,
                Slots=request.Slots.ToImmutableArray(),Template=request.Template,Target=request.Target,ToolSlot=request.ToolSlot,Tool=request.Tool},token);
            if(outcome is not {Status:"Applied",State:{} state,Assets:{} assets,Awards:var awards})
            {
                await Send(context,packet,1,packet.Opcode,LocalTalismanPackets.Rejected(packet.Opcode),token);
                return await Finish(context,packet,outcome,token);
            }
            if(action==LocalTalismanAction.Retune)
            {
                // 重调窗口持有两个槽的物品。ACK1818 只有成功标志，先用 N14 更新余量和三孔，避免 N13 重建整栏。
                ushort slot=request.ToolSlot!.Value;
                var remaining=assets.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==slot);
                var debit=remaining is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot])
                    :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(remaining)]);
                await Send(context,packet,0,14,debit,token);
                await Send(context,packet,0,14,LocalTalismanPackets.Inventory([Wire(awards[0].Row)]),token);
            }
            else
            {
                // 客户端的合成结果窗口按 ACK 里的槽位读取新物品。
                await Send(context,packet,0,13,Inventory(state),token);
                if(action is LocalTalismanAction.Refine or LocalTalismanAction.Exchange or LocalTalismanAction.Upgrade)
                    await Send(context,packet,0,13,LocalAssetsModule.BagPacket(assets),token);
            }
            if(action is LocalTalismanAction.Socket or LocalTalismanAction.Unsocket)
                await Send(context,packet,0,14,Worn(state,(ushort)(LocalTalismanRow.FirstWorn+(request.Slots[0]-LocalTalismanRow.FirstSocket)/3)),token);
            var first=awards.IsDefaultOrEmpty?null:awards[0].Row;
            await Send(context,packet,1,packet.Opcode,action switch
            {
                LocalTalismanAction.Socket=>LocalTalismanPackets.Socketed(request.Slots[0],request.Template),
                LocalTalismanAction.Unsocket=>LocalTalismanPackets.Unsocketed(request.Slots[0]),
                LocalTalismanAction.Compound=>LocalTalismanPackets.Compounded(first!.Slot,first.Template,awards[0].Upgraded),
                LocalTalismanAction.AutoCompound=>LocalTalismanPackets.AutoCompounded(awards.Select(x=>(x.Row.Slot,x.Row.Template,x.Upgraded)).ToArray()),
                LocalTalismanAction.Refine=>LocalTalismanPackets.Refined(first!.Slot,first.Template),
                LocalTalismanAction.Retune=>LocalTalismanPackets.Retuned(),
                _=>LocalTalismanPackets.Upgraded(first!.Slot,first.Template)
            },token);
            if(action is LocalTalismanAction.Compound or LocalTalismanAction.AutoCompound)
                await Send(context,packet,0,13,LocalAssetsModule.BagPacket(assets),token);
            return await Finish(context,packet,outcome,token);
        }
    }
}
