using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBattlePassModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Func<LocalBattlePassDefinition?> definition)
    {
        // 原生 1767/1768/1772 请求体按加密块补齐，末尾字段常为 0；由各解析器判定应用层长度。
        BodyProbes.Register(1767,new ParseBodyProbe(body=>LocalBattlePassPackets.ReadMission(body)));
        BodyProbes.Register(1768,new ParseBodyProbe(body=>LocalBattlePassPackets.ReadClaim(body)));
        BodyProbes.Register(1772,new ParseBodyProbe(body=>LocalBattlePassPackets.ReadSocial(body)));
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new Handler(route.Value,definition,sent)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1767),new Handler(null,definition,sent));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1768),new Handler(null,definition,sent));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1772),new Handler(null,definition,sent));
    }
    private sealed class Projection {public Stamp? Last;}
    private sealed record Stamp(Guid Owner,long Epoch,int Character,LocalBattlePassState State);
    private sealed class Handler(IFrameHandler? inner,Func<LocalBattlePassDefinition?> definition,ConditionalWeakTable<GameSession,Projection> sent):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            async Task Send(byte cls,ushort opcode,byte[] body)=>await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            // 原生客户端进城初始化链：1/1772 必须回 01 + 0/1850/1851/1852/1863，
            // 否则客户端不再继续 1/120→1/1873，城镇停在未就绪状态（传送门不切图）。本地服无冒险团好友，内容为空状态。
            if(packet.Opcode==1772&&Serve100.Protocol.Native.NativeGameCodec.Enabled)
            {
                await Send(1,1772,[1,0]);
                await Send(0,1850,Convert.FromHexString("0000000001000000000000000000000000000000000000000000000000000000"));
                await Send(0,1851,Convert.FromHexString("0100000000000000000000000200000000000000000000000300000000000000000000000500000000000000000000000E00000000000000000000001600000000000000000000001800000000000000000000002300000000000000000000001900000000000000000000004B00000000000000000000001C00000000000000000000002600000000000000000000003100000000000000000000003200000000000000000000004F00000000000000000000005000000000000000000000002F00000000000000000000003000000000000000000000004C00000000000000000000004D00000000000000000000003300000000000000000000003400000000000000000000003500000000000000000000003600000000000000000000003700000000000000000000003800000000000000000000003900000000000000000000003A00000000000000000000005300000000000000000000005400000000000000000000003B00000000000000000000003C00000000000000000000003D00000000000000000000003E00000000000000000000004300000000000000000000004400000000000000000000005100000000000000000000005200000000000000000000004700000000000000000000004800000000000000000000004900000000000000000000004A00000000000000000000000000000000000000"));
                await Send(0,1852,Convert.FromHexString("0000000000000000000000000000000000000000000000000000000000000000"));
                await Send(0,1863,Convert.FromHexString("0000000000000000"));
                return new("LocalBattlePassNativeSocial");
            }
            async Task<bool> RefreshMissions(bool countLogin=false)
            {
                var catalog=definition();var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                var now=DateTimeOffset.UtcNow;
                if(catalog is null||catalog.Missions.Count==0||!catalog.Schedule.Active(now)
                    ||account?.Selected is null||!LocalEntryRules.Owns(account,context.Session.Id)
                    ||account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady))return false;
                var missions=account.Premium.BattlePass.MissionState;
                if(!countLogin&&missions.DailyPeriod==LocalBattlePassMissionRules.DailyPeriod(now)
                    &&missions.WeeklyPeriod==LocalBattlePassMissionRules.WeeklyPeriod(now))return true;
                var effect=await context.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand(countLogin),token);
                var outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass refresh owner omitted outcome");
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                if(outcome.Status is "MissionsRefreshed" or "MissionsCurrent")return true;
                await context.RecordResultAsync("LocalBattlePass"+outcome.Status,outcome.Reason??"Mission refresh failed");return false;
            }
            // Freeze the current period before the wrapped gameplay operation;
            // otherwise its first post-reset fatigue/craft/quest event is lost.
            if(packet.Opcode!=1772)await RefreshMissions();
            RouteResult result;
            if(packet.Opcode==1772)
            {
                // This server has one local account and no adventure-friend owner.
                // Report its actual empty social state; never fabricate friends or award their boosts.
                byte mode;
                try{mode=LocalBattlePassPackets.ReadSocial(packet.Body).Mode;}
                catch(ProtocolException ex)
                {
                    var socialAccount=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    if(socialAccount is not null&&!LocalEntryRules.Owns(socialAccount,context.Session.Id))
                        throw new ProtocolException("Battle Pass account owner is retired");
                    await Send(1,1772,LocalBattlePassPackets.Rejected());
                    await context.RecordResultAsync("LocalBattlePassSocialRejected",ex.Message);
                    return new("LocalBattlePassSocialRejected",ex.Message);
                }
                // 原生进城时的 1/1772(mode 2) 不看赛季，一律回 01 并推空社交状态，客户端收到后才发 1/1873。
                // 本地赛季未开放时若拒绝，客户端会卡在进城加载上。这里不写任何存档，只回读状态。
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&mode==2)
                {
                    var nativeAccount=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    if(nativeAccount is null||!LocalEntryRules.Owns(nativeAccount,context.Session.Id))
                        throw new ProtocolException("Battle Pass account owner is retired");
                    await Send(1,1772,LocalBattlePassPackets.Acknowledged());
                    foreach(var push in Serve100.Protocol.Native.NativeFinishedTemplates.AfterBootstrap.Where(p=>p.Opcode is 1850 or 1851 or 1852))
                        await Send(0,push.Opcode,push.Body);
                    await Send(0,1863,LocalBattlePassPackets.EmptySocial());
                    await context.RecordResultAsync("LocalBattlePassNativeSocialAck","native town-loading social read; no save");
                    return new("LocalBattlePassNativeSocialAck",null);
                }
                var effect=await context.Session.SubmitAsync(new LocalBattlePassSocialReadCommand(),token);
                var outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass social owner omitted outcome");
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                bool nativeOrder=Serve100.Protocol.Native.NativeGameCodec.Enabled;
                if(outcome.Status=="SocialRead"&&!nativeOrder)await Send(0,1863,LocalBattlePassPackets.EmptySocial());
                bool accepted=outcome.Status=="SocialRead"&&mode==2;
                await Send(1,1772,accepted?LocalBattlePassPackets.Acknowledged():LocalBattlePassPackets.Rejected());
                // 1/1772=01 之后推 0/1850、0/1851、0/1852、0/1863，客户端随后才发 1/1873（进城加载完成的前置）。
                if(outcome.Status=="SocialRead"&&nativeOrder)
                {
                    foreach(var push in Serve100.Protocol.Native.NativeFinishedTemplates.AfterBootstrap.Where(p=>p.Opcode is 1850 or 1851 or 1852))
                        await Send(0,push.Opcode,push.Body);
                    await Send(0,1863,LocalBattlePassPackets.EmptySocial());
                }
                if(outcome.Status=="SocialRead"&&!accepted)
                {
                    string message=mode==0?"当前没有可助力的冒险团好友":"收到的助力次数不足";
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message));
                    await context.RecordResultAsync("LocalBattlePassSocialRejected",message);
                    return new("LocalBattlePassSocialRejected",message);
                }
                return new("LocalBattlePass"+outcome.Status,outcome.Reason);
            }
            if(packet.Opcode==1767)
            {
                LocalBattlePassOutcome? outcome=null;string? reason=null;
                try
                {
                    var input=LocalBattlePassPackets.ReadMission(packet.Body);
                    if(!await RefreshMissions())reason="Battle Pass mission period is unavailable";
                    else
                    {
                        SessionCommand command=input.Action==0?new LocalBattlePassShopVisitCommand():
                            new LocalBattlePassMissionClaimCommand((LocalBattlePassMissionGroup)input.Argument,input.MissionId);
                        var effect=await context.Session.SubmitAsync(command,token);
                        outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass mission owner omitted outcome");
                    }
                }
                catch(ProtocolException ex){reason=ex.Message;}
                if(outcome?.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                bool accepted=outcome?.Status is "MissionClaimed" or "ShopVisited" or "ShopVisitCurrent";
                await Send(1,1767,accepted?LocalBattlePassPackets.MissionAcknowledged(packet.Body):LocalBattlePassPackets.Rejected());
                result=new("LocalBattlePass"+(outcome?.Status??"MissionRejected"),outcome?.Reason??reason);
                await context.RecordResultAsync(result.Outcome,result.Detail??"Mission experience and claim committed together");
            }
            else if(packet.Opcode==1768)
            {
                LocalBattlePassOutcome outcome;
                try
                {
                    var input=LocalBattlePassPackets.ReadClaim(packet.Body);
                    var effect=await context.Session.SubmitAsync(new LocalBattlePassClaimCommand(new(input.Action,input.Tier,input.Level)),token);
                    outcome=effect.Outcome as LocalBattlePassOutcome??throw new ProtocolException("Battle Pass owner omitted outcome");
                }
                catch(ProtocolException ex)
                {
                    await Send(1,1768,LocalBattlePassPackets.Rejected());
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalBattlePassFeedback.ClaimFailure(ex.Message)));
                    await context.RecordResultAsync("LocalBattlePassRejected",ex.Message);return new("LocalBattlePassRejected",ex.Message);
                }
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Battle Pass account owner is retired");
                if(outcome.Status=="Claimed")
                {
                    await Send(0,13,LocalAssetsModule.BagPacket(outcome.Assets!));
                    if(outcome.Assets!.Items.Any(i=>i.Location==7))
                        await Send(0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,outcome.Assets));
                }
                await Send(1,1768,outcome.Status=="Claimed"?LocalBattlePassPackets.Acknowledged():LocalBattlePassPackets.Rejected());
                if(outcome.Status!="Claimed")
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalBattlePassFeedback.ClaimFailure(outcome.Reason)));
                await context.RecordResultAsync("LocalBattlePass"+outcome.Status,outcome.Reason??"Account reward and claim committed together");
                result=new("LocalBattlePass"+outcome.Status,outcome.Reason);
            }
            else result=await inner!.HandleAsync(packet,context,token);
            // A rejected or unrelated C4 never creates a login fact. Refresh is
            // an explicit serialized write and finishes before state projection.
            if(packet.Opcode==4&&result.Outcome=="LocalEntrySelected")await RefreshMissions(true);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var catalog=definition();
            if(catalog is null||account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id)
                ||account.Phase is not (LocalEntryPhase.TownReady or LocalEntryPhase.TownLoading))return result;
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,account.Premium.BattlePass);
            var projection=sent.GetOrCreateValue(context.Session);
            // Native claim buttons disable immediately. A rejected or repeated
            // claim still needs the authoritative rows to restore their state.
            if(projection.Last!=stamp||packet.Opcode is 1767 or 1768)
            {
                var pass=LocalBattlePassRules.Bind(stamp.State,catalog);
                // ACK64 hides purchases only for the current client session.
                // Restore the PVF buy-code list after login, and on qualification
                // changes, without resetting other services' purchased codes.
                var previous=projection.Last;
                bool restore=previous is null||previous.Owner!=stamp.Owner||previous.Epoch!=stamp.Epoch;
                if(restore
                    ||previous!.State.Advanced!=pass.Advanced||previous.State.Deluxe!=pass.Deluxe)
                {
                    var codes=new List<uint>(2);
                    if(pass.Deluxe&&(restore||!previous!.State.Deluxe))codes.Add(catalog.BuyCode);
                    if(pass.Advanced&&(restore||!previous!.State.Advanced))codes.Add(checked(catalog.BuyCode+1));
                    if(codes.Count!=0)await Send(0,68,LocalBattlePassPackets.PurchasedCodes(codes));
                }
                await Send(0,1850,LocalBattlePassPackets.Info(pass.Advanced,pass.Level,pass.Experience));
                var missions=pass.MissionState;
                if(missions.Daily.Length==6&&missions.Weekly.Length==6&&missions.Season.Length==30)
                {
                    LocalBattlePassMissionWire[] Rows(IEnumerable<LocalBattlePassMissionProgress> rows)=>rows.Select(row=>
                    {
                        if(!catalog.Missions.TryGetValue(row.Id,out var mission))throw new ProtocolException("Battle Pass mission resource disappeared");
                        return new LocalBattlePassMissionWire(checked((ushort)row.Id),row.Progress,row.Progress>=mission.Target,row.Claimed);
                    }).ToArray();
                    await Send(0,1851,LocalBattlePassPackets.Missions(Rows(missions.Daily),Rows(missions.Weekly),Rows(missions.Season),
                        missions.WeeklyClaims>=catalog.WeeklyMissionRewardLimit));
                }
                await Send(0,1852,LocalBattlePassPackets.Rewards(pass.Claims));
                projection.Last=stamp;
            }
            return result;
        }
    }
}
