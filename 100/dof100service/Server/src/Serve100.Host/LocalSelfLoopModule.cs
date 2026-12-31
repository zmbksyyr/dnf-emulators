using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>内辅“自循环”通道：连接测试、货架、兑换，以及 GM 的上架下架。结果都回一行系统提示。</summary>
public static class LocalSelfLoopModule
{
    private const int MinimumGapMilliseconds=300;
    private sealed class Last {public long At=long.MinValue/2;public LocalSelfLoopDesk? Desk;}

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Func<bool>? enabled=null,SelfLoopStore? shop=null,Action<uint>? prepare=null,
        LocalGmPolicy? policy=null,Func<uint,string?>? names=null,Func<uint,int?>? rarity=null,ILocalQuestCatalog? quests=null,
        LocalShortcutService? shortcuts=null)
    {
        // 客户端会把包体补零到加密块长，靠它挑出真实长度。
        BodyProbes.Register(LocalSelfLoopPackets.Opcode,new ParseBodyProbe(body=>LocalSelfLoopPackets.Validate(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode),new Handler(enabled,shop,prepare,policy,names,rarity,quests,shortcuts));
    }
    private sealed class Handler(Func<bool>? enabled,SelfLoopStore? shop,Action<uint>? prepare,LocalGmPolicy? policy,Func<uint,string?>? names,Func<uint,int?>? rarity,ILocalQuestCatalog? quests,
        LocalShortcutService? shortcuts) : IFrameHandler
    {
        private readonly ConditionalWeakTable<GameSession,Last> recent=new();

        private bool Manages(LocalAccountSnapshot account,ushort character)
            =>policy?.CanUse(account.Account)==true||shop!.Identity(account.Account,character) is {} who&&shop.IsManager(who.Uid);

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            async ValueTask Notice(byte[] body)=>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalServerNoticePackets.Opcode,packet.Sequence,body),token);
            ValueTask Say(string text)=>Notice(LocalServerNoticePackets.SystemLine(text));
            if(LocalSelfLoopPackets.IsBind(packet.Body))
            {
                if(!LocalShortcutService.IsLocal(context))return new("ShortcutBindIgnored");
                LocalShortcutService.Bind(context.Session,LocalSelfLoopPackets.ReadBind(packet.Body));
                return new("ShortcutBound");
            }
            bool warp=LocalSelfLoopPackets.IsWarp(packet.Body);
            bool shortcut=LocalSelfLoopPackets.IsShortcut(packet.Body);
            bool browse=LocalSelfLoopPackets.IsOpen(packet.Body),manage=LocalSelfLoopPackets.IsPick(packet.Body);
            var request=LocalSelfLoopPackets.IsExchange(packet.Body)?LocalSelfLoopPackets.ReadExchange(packet.Body):(LocalSelfLoopRequest?)null;
            uint ping=request is null&&!browse&&!manage&&!warp&&!shortcut?LocalSelfLoopPackets.ReadPing(packet.Body):0;
            // 账号只从连接本身认，包里不带也不信任何身份。
            if(context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account
                ||!LocalEntryRules.Owns(account,context.Session.Id))return new("SelfLoopPingIgnored","No character is selected");
            bool open=enabled?.Invoke()!=false;
            if(!open)
            {
                await Say("内辅已在 GM 工具里关闭。");
                return new("SelfLoopClosed","Assist is off");
            }
            if(shortcut)
            {
                if(!context.Session.Snapshot.Active||!character.Gameplay.Initialized)return new("ShortcutIgnored","Character is not ready");
                if(shortcuts==null){await Say("服务端未启用快捷操作。");return new("ShortcutUnavailable");}
                var action=LocalSelfLoopPackets.ReadShortcut(packet.Body);
                var reply=await shortcuts.RunActionAsync(context,action,token);
                if(reply.Text.Length!=0)await Say(reply.Text);
                return new(reply.Ok?"ShortcutApplied":"ShortcutRejected",$"{action.Id} {action.Action} {reply.Text}");
            }
            if(warp)
            {
                var to=LocalSelfLoopPackets.ReadWarp(packet.Body);
                var moved=(await context.Session.SubmitAsync(new LocalTeleportCommand(packet.Sequence,0,0,LocalAssistTeleportDefinition.List,to.Town,to.Area,to.X,to.Y),token)).Outcome
                    as LocalTeleportOutcome??throw new ProtocolException("Teleport owner omitted its result");
                if(moved.Result==LocalTeleportStatus.LeaseLost)throw new ProtocolException("Teleport account lease lost");
                if(moved.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay)
                    foreach(var p in LocalTeleportModule.Arrival(context,character,moved,quests).ToArray())
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body),token);
                else await Say("现在去不了那里，请确认等级和任务条件，并在城镇里使用。");
                await context.RecordResultAsync("AssistTeleport"+moved.Result,JsonSerializer.Serialize(new {to.Town,to.Area,to.X,to.Y,moved.Reason}));
                return new("AssistTeleport"+moved.Result,moved.Reason);
            }
            var last=recent.GetOrCreateValue(context.Session);
            LocalAssetsSnapshot Assets()=>context.Session.Snapshot.Get<LocalAssetsSnapshot>()??throw new InvalidDataException("请先进入城镇。");
            if(browse||manage)
            {
                if(shop is null){await Say("服务端没有启用自循环商店。");return new("SelfLoopClosed","Shop is absent");}
                try
                {
                    bool manager=Manages(account,character.Id);
                    if(!manager&&(manage||!shop.Enabled())){await Say(manage?"这个账号不能管理商店。":"自循环商店没有开放。");return new("SelfLoopShelfRejected",manage?"Not a manager":"Closed");}
                    byte[] shelf;string? say=null;
                    lock(last)
                    {
                        var desk=last.Desk??=new(shop,names,rarity);
                        if(LocalSelfLoopPackets.IsRecycle(packet.Body))(shelf,say)=desk.Recycle(Assets());
                        else if(browse)shelf=desk.Shop(manager);
                        else (shelf,say)=desk.Pick(LocalSelfLoopPackets.ReadPick(packet.Body),
                            Assets());
                    }
                    await Notice(shelf);
                    if(say is not null)await Say(say);
                    return new(browse?"SelfLoopShelf":"SelfLoopManaged",say);
                }
                catch(InvalidDataException error){await Say(error.Message);return new("SelfLoopShelfRejected",error.Message);}
                catch(System.Data.Common.DbException error){await Say("商店暂时用不了，请稍后再试。");return new("SelfLoopShelfRejected",error.Message);}
            }
            if(request is not {} exchange)
            {
                await Say($"内辅已连上服务端：{character.Name}，编号 {ping}。");
                return new("SelfLoopPing",$"id={ping}");
            }
            // 防连点刷包。真正防重复靠兑换编号，不靠这个间隔。
            long now=Environment.TickCount64;
            lock(last)
            {
                if(now-last.At<MinimumGapMilliseconds)return new("SelfLoopThrottled",exchange.Id.ToString("N"));
                last.At=now;
            }
            var command=new LocalSelfLoopCommand(exchange.Id,exchange.Offer,exchange.Version,exchange.Times);
            bool recycle=exchange.Offer>=LocalSelfLoopDesk.RecycleKey;
            if(recycle)
            {
                (LocalSelfLoopOffer Rule,System.Collections.Immutable.ImmutableArray<LocalItemAsset> Gear,uint Sets)? hit;
                lock(last)hit=last.Desk?.Recycled(exchange.Offer,exchange.Version);
                if(hit is not {} cell){await Say("回收页面已经更新，请重新选。");return new("SelfLoopStale",exchange.Id.ToString("N"));}
                // 交装备的一格就是固定几份；只交材料的由玩家选数量。
                command=new(exchange.Id,(uint)cell.Rule.Id,cell.Rule.Version,cell.Gear.IsEmpty?exchange.Times:cell.Sets){Gear=cell.Gear};
            }
            // 物品资料在进入存档事务之前读好。
            if(shop?.Reward(command.Offer) is {Kind:LocalSelfLoopKind.Item} reward)
                try{prepare?.Invoke(reward.Item);}
                catch(Exception error) when(error is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException)
                {await Say("这件商品暂时不能发放，请联系 GM。");return new("SelfLoopResourceRejected",error.Message);}
            await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
            try
            {
                var effect=await context.Session.SubmitAsync(command,token);
                var outcome=effect.Outcome as LocalGmOutcome??throw new ProtocolException("Unexpected self-loop owner result");
                await context.RecordResultAsync("SelfLoop"+outcome.Result,JsonSerializer.Serialize(new {command.Id,command.Offer,command.Version,command.Times,gear=command.Gear.Select(row=>row.Template.TemplateId),outcome.Reason}));
                if(outcome.Result==LocalGmStatus.LeaseLost)throw new ProtocolException("Self-loop account lease lost");
                if(outcome.Result==LocalGmStatus.Granted&&outcome.Assets is {} assets&&outcome.Account.Selected is {} selected)
                {
                    await LocalAssetsModule.ProjectGameplayAsync(context,packet.Sequence,outcome.Account,assets,token);
                    if(outcome.RefreshSpecialAssets)foreach(var projection in LocalSpecialAssetsModule.BuildProjection(selected,assets,context.PetNames))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body),token);
                }
                await Say(outcome.Reason??"没有兑换成功。");
                // 没换成多半是货架变了，顺便换成最新的一页；回收完装备少了，也要重发。
                if((outcome.Result==LocalGmStatus.Rejected||recycle)&&shop is not null)
                    try
                    {
                        bool manager=Manages(account,character.Id);byte[] fresh;
                        lock(last){var desk=last.Desk??=new(shop,names,rarity);fresh=recycle?desk.Recycle(Assets()).Shelf:desk.Shop(manager);}
                        await Notice(fresh);
                    }
                    catch(System.Data.Common.DbException){ }
                return new("SelfLoop"+outcome.Result,outcome.Reason);
            }
            finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
        }
    }
}
