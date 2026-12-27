using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAncientHeroLuckyBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalGmOperatorService? announcements=null)
    {
        // Native frames are block-padded with trailing zeros: C1829 ends with the
        // selected index (0 for a single open) and the C1830/C1831 opaque prefixes may end
        // in zero, so without probes the transport trims them and the parser rejects.
        BodyProbes.Register(1829,new ParseBodyProbe(body=>LocalAncientHeroLuckyBoxPackets.ReadOpen(body)));
        BodyProbes.Register(1830,new ParseBodyProbe(body=>LocalAncientHeroLuckyBoxPackets.ReadFinish(body)));
        BodyProbes.Register(1831,new ParseBodyProbe(LocalAncientHeroLuckyBoxPackets.ReadGaugeQuery));
        foreach(var route in inner)
            yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1829),new OpenHandler(announcements));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1830),new FinishHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1831),new GaugeQueryHandler());
    }

    private sealed class OpenHandler(LocalGmOperatorService? announcements):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalAncientHeroLuckyBoxPackets.ReadOpen(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalAncientHeroLuckyBoxOpenCommand(packet.Sequence,request.Mode,
                request.SourceSlot,request.SourceTemplateId,request.SelectedBoxIndex),token);
            var outcome=effect.Outcome as LocalAncientHeroLuckyBoxOutcome
                ??throw new ProtocolException("Ancient hero lucky-box owner omitted its outcome");
            if(outcome.Result==LocalAncientHeroLuckyBoxStatus.LeaseLost)
                throw new ProtocolException("Ancient hero lucky-box account owner is retired");
            var frames=new List<byte[]>();
            void Add(byte cls,ushort opcode,byte[] body)=>frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body));
            bool opened=outcome.Result==LocalAncientHeroLuckyBoxStatus.Opened;
            if(opened && outcome.BeforeAssets is {} before && outcome.Assets is {} committed)
            {
                // ACK1829 reads the source count. Compare the same transaction's slots so merged
                // rewards carry absolute counts and an emptied source keeps its place in slot order.
                var prior=LocalItemRules.All(before).ToDictionary(row=>(row.Location,row.Slot));
                var after=LocalItemRules.All(committed).ToDictionary(row=>(row.Location,row.Slot));
                var changed=prior.Keys.Union(after.Keys).Where(key=>!prior.TryGetValue(key,out var old)
                    || !after.TryGetValue(key,out var current) || !LocalItemRules.Same(old,current)).ToArray();
                var ordinary=changed.Where(key=>key.Location==0).OrderBy(key=>key.Slot).ToArray();
                var delta=new PacketWriter().U8(0).U16(checked((ushort)ordinary.Length));
                foreach(var key in ordinary)
                    delta.Raw(after.TryGetValue(key,out var item)
                        ?ItemCore.Widen(LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(item))):ItemCore.Empty(key.Slot));
                Add(0,14,delta.Bytes());
                if(changed.Any(key=>key.Location==LocalItemRules.CommonInventoryLocation))
                    Add(0,13,LocalAssetsModule.CommonInventoryPacket(committed));
                if(changed.Any(key=>key.Location==7))
                    Add(0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,committed));
            }
            else if(outcome.Assets is {} assets)
            {
                // Retain full recovery projections for failures, replay and owners without a pre-image.
                Add(0,13,LocalAssetsModule.BagPacket(assets));
                Add(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
                if(assets.Items.Any(row=>row.Location==7))
                    Add(0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
            }
            Add(1,1829,opened?LocalAncientHeroLuckyBoxPackets.Opened(request.Mode,request.SelectedBoxIndex,
                checked((int)outcome.Assets!.TreasureGauge),outcome.Results.Select(row=>new LocalAncientHeroLuckyBoxReward(
                    row.BoxType,row.ResultGrade,row.TemplateId,row.Count,row.LimitedTemplateId,row.LimitedCount)).ToArray())
                :LocalAncientHeroLuckyBoxPackets.Rejected());
            if(outcome.Assets is {} projected)
                Add(0,1987,LocalAncientHeroLuckyBoxPackets.TreasureGauge(checked((int)projected.TreasureGauge)));
            if(!opened)Add(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(Failure(outcome.Reason)));
            if(outcome.Mailed)Add(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("背包空间不足，圣者遗物箱奖励已寄往邮箱。"));
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(outcome.Mailed)await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,outcome.Account,token);
            if(opened&&announcements is not null&&outcome.Account.Selected is {} actor)
                foreach(uint item in outcome.NoticeItems)
                    await announcements.BroadcastNativeNoticeAsync(outcome.Account,
                        LocalGiftNoticePackets.NamedGift(actor.Name,request.SourceTemplateId,item),false,token);
            await context.RecordResultAsync("LocalAncientHeroLuckyBox"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {request.Mode,request.SourceSlot,request.SourceTemplateId,request.SelectedBoxIndex,outcome.Reason,
                TreasureGauge=outcome.Assets?.TreasureGauge,ClientUI="NOT_OBSERVED"}));
            return new("LocalAncientHeroLuckyBox"+outcome.Result,outcome.Reason);
        }
    }

    private sealed class FinishHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            _=LocalAncientHeroLuckyBoxPackets.ReadFinish(packet.Body);
            //1830 is the client's animation completion, never a second asset transaction.
            var effect=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
            if(effect.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat})
                throw new ProtocolException("Ancient hero lucky-box finish from retired account");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1830,packet.Sequence,
                LocalAncientHeroLuckyBoxPackets.Finished()),token);
            return new("LocalAncientHeroLuckyBoxFinished");
        }
    }

    private static bool CanShowGauge(SessionSnapshot snapshot,Guid session)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        var run=snapshot.Get<LocalDungeonState>();
        return account is {Phase:LocalEntryPhase.TownReady,Selected:{}} && LocalEntryRules.Owns(account,session)
            && !(run?.Current(account)==true && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready);
    }

    // N1987 只在遗物箱界面打开后（C1831）和开箱后发。界面没开时发，客户端会访问坏指针直接崩溃。
    private static ValueTask SendGauge(RouteContext context,ushort sequence,LocalAssetsSnapshot assets,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1987,sequence,
            LocalAncientHeroLuckyBoxPackets.TreasureGauge(checked((int)assets.TreasureGauge))),token);

    private sealed class GaugeQueryHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalAncientHeroLuckyBoxPackets.ReadGaugeQuery(packet.Body);
            var session=context.Session;
            if(!CanShowGauge(session.Snapshot,session.Id))return new("LocalAncientHeroLuckyBoxGaugeIgnored");
            // A town move can advance the character revision since the last inventory projection.
            var effect=await session.SubmitAsync(new LocalAssetsReadCommand(),token);
            if(effect.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.LeaseLost})
                throw new ProtocolException("Ancient hero lucky-box gauge query from retired account");
            if(effect.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} assets})
                return new("LocalAncientHeroLuckyBoxGaugeUnavailable");
            var snapshot=session.Snapshot;
            if(!CanShowGauge(snapshot,session.Id) || snapshot.Get<LocalAccountSnapshot>() is not {} account
                || !assets.Current(account) || assets.AccountRevision!=account.AssetRevision)
                return new("LocalAncientHeroLuckyBoxGaugeIgnored");
            await SendGauge(context,packet.Sequence,assets,token);
            return new("LocalAncientHeroLuckyBoxGauge");
        }
    }


    internal static string Failure(string? reason)=>"圣者遗物箱开启失败："+(reason switch
    {
        "Asset destination category is full"=>"物品栏对应分类空间不足，请整理背包后再开启。",
        "Mail visible/summary capacity exceeded" or "Visible mailbox is full" or "System mail identity or attachment capacity is invalid"
            =>"背包和邮箱都已满，请先领取信件或整理背包后再开启。",
        "Carried inventory weight would exceed the character limit"=>"获得奖励后会超过角色负重上限。",
        "Complete lucky-box resources are unavailable"=>"圣者遗物箱奖池或奖励配置尚未准备完整。",
        "Lucky-box opening requires Seria's resource-backed room"=>"请在赛丽亚房间开启。",
        "Lucky-box source identity, quantity, expiry or qualification is unavailable"=>"箱子的数量、期限或使用资格不符合要求。",
        "Lucky-box source is absent"=>"背包中没有对应的圣者遗物箱。",
        "Lucky-box account gauge exceeds the PVF maximum"=>"账号宝物能量超出配置范围，请联系服主处理。",
        "Lucky-box source, mode or selected index is invalid"=>"箱子来源、开启方式或所选位置不正确。",
        "Commit rolled back"=>"保存失败，本次开启已回滚。",
        null or ""=>"服务端未提供具体原因。",
        // Business reasons only, never exception stacks, private paths or packet prefixes.
        _=>new string(reason.Take(160).Select(c=>char.IsControl(c)?' ':c).ToArray())
    });
}
