using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPrivilegeModule
{
    private sealed record Stamp(Guid Owner,long Epoch,int Character,LocalPrivilegeState State,bool Active,int Day);
    private sealed class Projection {public Stamp? Last;public Guid BuffRun;public long BuffExpiry;}
    private static readonly ConditionalWeakTable<GameSession,Projection> Sent=new();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Action<uint> prepare,
        Func<DateTimeOffset>? clock=null,ILocalQuestCatalog? quests=null,ILocalPrivilegeRentalCatalog? rentals=null,Action<IEnumerable<uint>>? prepareItems=null)
    {
        BodyProbes.Register(LocalPrivilegePackets.PanelOpcode,new ParseBodyProbe(body=>LocalPrivilegePackets.ReadClaim(body)));
        BodyProbes.Register(LocalPrivilegePackets.TeleportOpcode,new ParseBodyProbe(body=>LocalPrivilegePackets.ReadTeleport(body)));
        BodyProbes.Register(LocalPrivilegePackets.RentOpcode,new ParseBodyProbe(body=>LocalPrivilegePackets.ReadRent(body)));
        clock??=()=>DateTimeOffset.UtcNow;
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new Handler(route.Value,prepare,clock,quests,rentals,prepareItems)):route;
        foreach(ushort opcode in new[]{LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.TeleportOpcode,LocalPrivilegePackets.RentOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(null,prepare,clock,quests,rentals,prepareItems));
    }

    // N1632 的 26 字节面板；末字节“今日可租”= Renter==0 或 Renter==当前角色（仅特权有效时为 1）。
    internal static byte[] PanelBody(LocalAccountSnapshot account,DateTimeOffset now)
    {
        var state=account.Premium.Privilege;bool active=state.Active(now);
        bool eligible=account.Selected is {} selected&&LocalPrivilegeRules.RentEligible(state,selected.Id,now);
        return LocalPrivilegePackets.Panel(active,checked((uint)state.ExpiresAt),LocalPrivilegeRules.DailyReady(state,now),
            (uint)state.Days,state.Claimed,LocalPrivilegeRules.Season,
            (uint)Math.Max(0,(state.ExpiresAt-now.ToUnixTimeSeconds()+86399)/86400),eligible);
    }

    internal static async ValueTask ProjectAsync(RouteContext context,LocalAccountSnapshot account,DateTimeOffset now,
        ushort sequence,CancellationToken token,bool panel=true)
    {
        var projection=Sent.GetOrCreateValue(context.Session);
        var state=account.Premium.Privilege;
        bool active=state.Active(now);
        var run=context.Session.Snapshot.Get<LocalDungeonState>();
        bool wanted=active&&run is {Phase:LocalDungeonPhase.Ready,Definition:{} dungeon}&&run.RunId!=Guid.Empty
            &&LocalPrivilegeRules.HasDungeonBuff(dungeon.Id);
        Guid next=wanted?run!.RunId:Guid.Empty;
        long expiry=wanted?state.ExpiresAt:0;
        ValueTask Send(ushort opcode,byte[] body)
            =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
        if(next!=projection.BuffRun||expiry!=projection.BuffExpiry)
        {
            if(projection.BuffRun!=Guid.Empty)
                await Send(LocalPrivilegePackets.BuffRemoveOpcode,LocalPrivilegePackets.BuffRemove(LocalPrivilegeRules.DungeonBuff));
            if(wanted)
                await Send(LocalPrivilegePackets.BuffAddOpcode,LocalPrivilegePackets.BuffAdd(LocalPrivilegeRules.DungeonBuff,checked((uint)expiry)));
            projection.BuffRun=next;
            projection.BuffExpiry=expiry;
        }
        if(!panel)return;
        await Send(LocalPrivilegePackets.PanelOpcode,PanelBody(account,now));
        projection.Last=new Stamp(account.OwnerGuid,account.Epoch,account.Selected!.Id,state,active,LocalPrivilegeRules.Day(now));
    }

    private sealed class Handler(IFrameHandler? inner,Action<uint> prepare,
        Func<DateTimeOffset> clock,ILocalQuestCatalog? quests,ILocalPrivilegeRentalCatalog? rentals,Action<IEnumerable<uint>>? prepareItems):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            ValueTask Text(string text)=>Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(text));
            async Task<LocalPrivilegeOutcome> Submit(int tier)
            {
                var effect=await context.Session.SubmitAsync(new LocalPrivilegeCommand(tier),token);
                var outcome=effect.Outcome as LocalPrivilegeOutcome??throw new ProtocolException("Privilege owner omitted its result");
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Privilege account owner is retired");
                return outcome;
            }
            // 登录后的首次进城已由 LocalTownInventory 回收到期租件；面板/租赁入口再兜底一次，
            // 覆盖特权中途到期或客户端一直停在同一场景的情况。只删带租赁标记且已到期的件。
            var leaseNow=clock();
            var snapshotAccount=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(packet.Opcode is LocalPrivilegePackets.PanelOpcode or LocalPrivilegePackets.RentOpcode
                &&snapshotAccount?.Selected is not null&&LocalEntryRules.Owns(snapshotAccount,context.Session.Id)
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} snapshotAssets
                &&LocalInventoryExpiryRules.HasExpiredLease(snapshotAssets,leaseNow))
            {
                var expiry=await context.Session.SubmitAsync(new LocalInventoryExpiryCommand(),token);
                if(expiry.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,ApplyAccount:true,Assets:{} cleaned})
                {
                    await Send(0,13,LocalAssetsModule.WornPacket(cleaned));
                    await Send(0,13,LocalAssetsModule.BagPacket(cleaned));
                }
            }
            var result=inner is not null?await inner.HandleAsync(packet,context,token)
                :packet.Opcode==LocalPrivilegePackets.RentOpcode?await Rent()
                :packet.Opcode==LocalPrivilegePackets.TeleportOpcode?await Teleport():await Claim();
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is null||!LocalEntryRules.Owns(account,context.Session.Id)){Sent.Remove(context.Session);return result;}
            // 从未购买过的账号不多发任何包。
            if(account.Premium.Privilege==LocalPrivilegeState.Empty)
            {
                if(inner is null&&packet.Opcode==LocalPrivilegePackets.PanelOpcode)
                    await Send(0,LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.Panel(false,0,false,0,0,LocalPrivilegeRules.Season,0));
                return result;
            }
            var projection=Sent.GetOrCreateValue(context.Session);
            if(account.Phase!=LocalEntryPhase.TownReady||context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
            {
                await ProjectAsync(context,account,clock(),packet.Sequence,token,panel:false);
                return result;
            }
            var now=clock();int day=LocalPrivilegeRules.Day(now);
            if(account.Premium.Privilege.Active(now)&&account.Premium.Privilege.LastDay<day)
            {
                var visit=await Submit(LocalPrivilegeRules.Visit);
                await context.RecordResultAsync("LocalPrivilegeVisit"+visit.Status,visit.Reason??"Login day recorded");
                account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            }
            var state=account.Premium.Privilege;bool active=state.Active(now);
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,account.Selected!.Id,state,active,day);
            var last=projection.Last;
            if(last==stamp&&packet.Opcode!=LocalPrivilegePackets.PanelOpcode&&projection.BuffRun==Guid.Empty)return result;
            // 进城时的角色包已带标志；只有在城内购买或到期才需要重发自己的外观。
            if(last is not null&&last.Character==stamp.Character&&last.Active!=active||last is null&&packet.Opcode==64&&active)
                await Send(0,2,LocalActorProjection.Mode0(context,LocalEntryModule.View(account.Selected)));
            await ProjectAsync(context,account,now,packet.Sequence,token,last!=stamp||packet.Opcode==LocalPrivilegePackets.PanelOpcode);
            return result;

            async Task<RouteResult> Rent()
            {
                LocalPrivilegeOutcome? outcome=null;string? reason=null;
                LocalPrivilegeRentRequest? request=null;
                try
                {
                    var read=LocalPrivilegePackets.ReadRent(packet.Body);
                    request=new(read.Job,read.Index,read.Buff,read.Auto);
                }
                catch(ProtocolException ex){reason=ex.Message;}
                var now=clock();
                // 换日先登记（与普通包一致）：成功后租用计划从已重置的 Renter/Main/Buff 开始，
                // 即使随后被拒也不会让旧租用角色挡住新一天或留下旧日资格。
                var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if(request is not null&&before?.Selected is not null&&LocalEntryRules.Owns(before,context.Session.Id)
                    &&before.Phase==LocalEntryPhase.TownReady&&before.Premium.Privilege.Active(now)
                    &&before.Premium.Privilege.LastDay<LocalPrivilegeRules.Day(now))
                {
                    var visit=await Submit(LocalPrivilegeRules.Visit);
                    await context.RecordResultAsync("LocalPrivilegeVisit"+visit.Status,visit.Reason??"Login day recorded");
                }
                if(request is not null&&reason is null)
                {
                    if(rentals is null)reason="Privilege rental catalog is unavailable";
                    else
                    {
                        var pieces=rentals.Find(request.Job,request.Index,request.Buff);
                        if(pieces.IsDefaultOrEmpty)
                            reason=request.Buff?"Privilege rental buff option is unavailable":"Privilege rental option is unavailable";
                        else
                        {
                            try
                            {
                                if(prepareItems is not null)await Task.Run(()=>prepareItems(pieces.Select(p=>p.Item).Distinct()),token);
                                else foreach(uint id in pieces.Select(p=>p.Item).Distinct())prepare(id);
                                var effect=await context.Session.SubmitAsync(new LocalPrivilegeCommand(LocalPrivilegeRules.Rent,request),token);
                                outcome=effect.Outcome as LocalPrivilegeOutcome??throw new ProtocolException("Privilege owner omitted its result");
                                if(outcome.Status=="LeaseLost")throw new ProtocolException("Privilege account owner is retired");
                                reason=outcome.Reason;
                            }
                            catch(InvalidDataException ex){reason=ex.Message;}
                        }
                    }
                }
                bool ok=outcome?.Status=="Saved"&&outcome.Slots.Length==12;
                if(ok)
                {
                    // 客户端先刷新背包/穿戴，再收 125B 的 1769 成功体，最后是刷新后的 N1632 面板。
                    var assets=outcome!.Assets!;
                    await Send(0,13,LocalAssetsModule.WornPacket(assets));
                    await Send(0,13,LocalAssetsModule.BagPacket(assets));
                    await Send(1,LocalPrivilegePackets.RentOpcode,LocalPrivilegePackets.RentAccepted(outcome.Slots.AsSpan()));
                }
                else
                    await Send(1,LocalPrivilegePackets.RentOpcode,LocalPrivilegePackets.RentRejected());
                var after=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                if(after?.Selected is not null&&LocalEntryRules.Owns(after,context.Session.Id))
                {
                    var panelNow=clock();
                    await Send(0,LocalPrivilegePackets.PanelOpcode,PanelBody(after,panelNow));
                    var projection=Sent.GetOrCreateValue(context.Session);
                    var state=after.Premium.Privilege;
                    projection.Last=new Stamp(after.OwnerGuid,after.Epoch,after.Selected.Id,state,state.Active(panelNow),LocalPrivilegeRules.Day(panelNow));
                }
                if(ok)
                {
                    var end=LocalPrivilegeLeaseRules.End(outcome!.Account.Premium.Privilege,clock());
                    var clockText=DateTimeOffset.FromUnixTimeSeconds(end).ToOffset(TimeSpan.FromHours(8));
                    await Text($"优享租赁 · {(request!.Buff?"增益":"主")}装备 12 件已放入装备栏，{clockText:MM/dd HH:mm} 到期"+
                        (request.Auto?"，穿戴结果以原窗口为准":""));
                    LocalItemGainNoticeModule.Settle(context.Session);
                }
                else
                    await Text("优享租赁 · "+RentReason(reason));
                await context.RecordResultAsync("LocalPrivilegeRent"+(outcome?.Status??"Rejected"),reason??"Lease committed");
                return new("LocalPrivilegeRent"+(outcome?.Status??"Rejected"),reason);
            }
            async Task<RouteResult> Claim()
            {
                LocalPrivilegeOutcome? outcome=null;string? reason=null;
                try
                {
                    var (group,key)=LocalPrivilegePackets.ReadClaim(packet.Body);
                    int tier=group==0&&key==0?LocalPrivilegeRules.Daily:-3;
                    if(group==1)for(int i=0;i<LocalPrivilegeRules.Rewards.Length;i++)if(LocalPrivilegeRules.Rewards[i].Days==key)tier=i;
                    if(tier==-3)reason="Unknown privilege reward selection";
                    else
                    {
                        uint box=tier==LocalPrivilegeRules.Daily?LocalPrivilegeRules.DailyBox:LocalPrivilegeRules.Rewards[tier].Box;
                        await Task.Run(()=>prepare(box),token);
                        outcome=await Submit(tier);reason=outcome.Reason;
                    }
                }
                catch(ProtocolException ex) when(ex.Message.StartsWith("Invalid privilege claim",StringComparison.Ordinal)){reason=ex.Message;}
                catch(InvalidDataException ex){reason=ex.Message;}
                bool ok=outcome?.Status=="Saved";
                await Send(1,LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.Claimed(ok));
                if(ok)await Send(0,13,LocalAssetsModule.BagPacket(outcome!.Assets!));
                else await Text("优享礼遇 · "+reason switch
                {
                    "Privilege service is not active"=>"特权未生效或已到期。",
                    "Privilege daily reward is already claimed"=>"今天的礼盒已经领过，早上 6 点后再来。",
                    "Privilege login days are insufficient"=>"累计登录天数还不够。",
                    "Privilege login reward is already claimed"=>"这个累计礼盒已经领过。",
                    "Asset destination category is full"=>"背包已满。",
                    _=>"请在城镇重试。"
                });
                await context.RecordResultAsync("LocalPrivilegeClaim"+(outcome?.Status??"Rejected"),reason??"Reward and claim committed together");
                return new("LocalPrivilegeClaim"+(outcome?.Status??"Rejected"),reason);
            }
            async Task<RouteResult> Teleport()
            {
                var origin=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                LocalTeleportOutcome? outcome=null;string? reason=null;
                try
                {
                    var use=LocalPrivilegePackets.ReadTeleport(packet.Body);
                    var effect=await context.Session.SubmitAsync(new LocalTeleportCommand(packet.Sequence,0,LocalPrivilegeRules.TemplateId,
                        LocalPrivilegeTeleportDefinition.List,use.Town,use.Area,use.X,use.Y),token);
                    outcome=effect.Outcome as LocalTeleportOutcome??throw new ProtocolException("Teleport owner omitted its result");
                    if(outcome.Result==LocalTeleportStatus.LeaseLost)throw new ProtocolException("Teleport account lease lost");
                    reason=outcome.Reason;
                }
                catch(ProtocolException ex) when(ex.Message.StartsWith("Invalid privilege teleport",StringComparison.Ordinal)){reason=ex.Message;}
                bool ok=outcome?.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
                await Send(1,LocalPrivilegePackets.TeleportOpcode,LocalPrivilegePackets.Teleported(ok,reason=="Privilege teleport is cooling down"));
                if(ok)
                {
                    var actor=LocalEntryModule.View(outcome!.Account.Selected!);
                    await Send(0,23,LocalEntryPackets.Area(actor));
                    foreach(var p in LocalQuestsModule.ScenePackets(origin,outcome.Account.Selected!,outcome.Assets,
                        context.Session.Snapshot.Get<LocalChannelState>(),quests))await Send(0,p.Opcode,p.Body);
                    await Send(0,24,LocalEntryPackets.Town(actor));
                }
                await context.RecordResultAsync("LocalPrivilegeTeleport"+(outcome?.Result.ToString()??"Rejected"),reason??"Town move committed");
                return new("LocalPrivilegeTeleport"+(outcome?.Result.ToString()??"Rejected"),reason);
            }
        }
    }

    private static string RentReason(string? reason)=>reason switch
    {
        "Privilege service is not active"=>"特权未生效或已到期。",
        "Privilege service requires a ready town"=>"请在城镇内租赁。",
        "Privilege rental job differs from the current character"=>"只能租赁当前角色职业的套装。",
        "Privilege rental option is unavailable"=>"本职业没有这个租赁选项。",
        "Privilege rental buff option is unavailable"=>"本职业的该选项没有增益套装。",
        "Privilege rental catalog is unavailable"=>"租赁配置尚未就绪。",
        "Privilege rental request is missing"=>"租赁请求不完整。",
        "Privilege rental package is invalid"=>"租赁包配置无效。",
        "Privilege rental is reserved by another character today"=>"今天已由账号内其他角色租赁，早 6 点后可重新选择角色。",
        "Privilege rental option is already rented today"=>"今天已租用这套装备，请查看装备栏和穿戴位置。",
        "Privilege rental has no remaining lease time"=>"特权剩余时间不足，无法租赁。",
        "Privilege rental source is locked"=>"原租赁装备已锁定，请先解锁。",
        "Privilege rental equipment template is unavailable"=>"租赁装备在当前客户端资源中不存在。",
        "Asset destination category is full"=>"背包空间不足，需要 12 个空格。",
        "Invalid privilege rent length"=>"租赁请求格式无效。",
        null or ""=>"请稍后重试。",
        _=>reason
    };
}
