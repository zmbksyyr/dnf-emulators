using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 魔界大战（频道62）。对照 20261222-002751 成品服帧序：
/// C12(type5)→S12+N9+N1659(招募)；C1644→S1644+N1659(倒计时5秒)+N537；
/// 节点 C15/C16 进普通副本；非最终节点打完 C117→N31→C46，不出结算板，约 3 秒后自动回城；
/// 最终图 C117 后不发 N31 而发 N1659 state3 播动画，C1645→N31→C46→N1661，最后玩家自己 C72 回城。
/// 普通副本命令全部转交原处理器，这里只在外层决定吞掉/替换哪几个通知。
/// </summary>
public static class LocalEvildomWarModule
{
    private static readonly ushort[] Wrapped=[12,15,16,39,42,44,46,72,117,120,143,1645];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null)
    {
        var start=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalEvildomWarPackets.StartOpcode);
        bool hasStart=false;
        foreach(var route in inner)
        {
            if(route.Key==start)hasStart=true;
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1} key
                &&Array.IndexOf(Wrapped,key.Opcode)>=0
                ?new(route.Key,new Handler(route.Value,world)):route;
        }
        if(!hasStart)yield return new(start,new Handler(null,world));
    }

    private static bool InChannel(RouteContext context)=>context.ChannelId==LocalChannelCatalog.EvildomWarId;
    private static LocalEvildomWarState? Current(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;
        return snapshot.Get<LocalEvildomWarState>() is {} state&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&state.Current(account,snapshot.Get<LocalChannelState>())?state:null;
    }
    private static bool NodeRun(RouteContext context,LocalEvildomWarState? state)
        =>state is not null&&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalEvildomWarRules.Gate} run
            &&run.Phase!=LocalDungeonPhase.Idle&&state.Nodes.Any(n=>n.Dungeon==run.Definition?.Id);

    // 连接时钟在倒计时结束和整场耗尽时各推进一次，包括仍在节点内的玩家。
    public static async ValueTask PulseAsync(RouteContext context,Guid challenge,CancellationToken token)
    {
        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
        try
        {
            if(Current(context) is not {Phase:LocalEvildomWarPhase.Countdown or LocalEvildomWarPhase.Running} prior||prior.Challenge!=challenge)return;
            var tick=await context.Session.SubmitAsync(new LocalEvildomWarTickCommand{Challenge=challenge},token);
            if(tick.Outcome is not LocalEvildomWarOutcome {Accepted:true,State:{} state}||state.Challenge!=challenge||state.Phase==prior.Phase)return;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalEvildomWarPackets.SnapshotOpcode,0,
                Snapshot(state,DateTimeOffset.UtcNow)),token);
            if(state.Phase==LocalEvildomWarPhase.Failed&&state.ActiveRun!=Guid.Empty
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalEvildomWarRules.Gate} run&&run.RunId==state.ActiveRun)
            {
                var exit=await context.Session.SubmitAsync(new LocalDungeonReturnCommand(),token);
                if(exit.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} returned)
                    await LocalRevivalModule.SendAsync(returned,context,0,42,token);
            }
        }
        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
    }

    public static byte[] Snapshot(LocalEvildomWarState state,DateTimeOffset now)
    {
        (byte code,byte subtype)=state.Phase switch
        {
            LocalEvildomWarPhase.Recruiting=>(LocalEvildomWarPackets.StateRecruiting,(byte)0),
            LocalEvildomWarPhase.Countdown=>(LocalEvildomWarPackets.StateCountdown,(byte)0),
            LocalEvildomWarPhase.Running=>(LocalEvildomWarPackets.StateRunning,(byte)0),
            LocalEvildomWarPhase.Failed=>(LocalEvildomWarPackets.StateFailed,(byte)2),
            _=>(LocalEvildomWarPackets.StateFinished,(byte)1)
        };
        if(state.Phase==LocalEvildomWarPhase.Recruiting)return LocalEvildomWarPackets.Snapshot(code,subtype,0,[]);
        var rows=state.Nodes.Select((n,i)=>new LocalEvildomWarNodeView(state.Entrance(i),0,n.Kind,
            n.Cleared?(byte)2:n.Dungeon==state.ActiveDungeon||n.Kind==4&&!state.FinalOpen?(byte)1:(byte)0)).ToArray();
        return LocalEvildomWarPackets.Snapshot(code,subtype,state.RemainingSeconds(now),rows);
    }

    private sealed class Handler(IFrameHandler? inner,LocalPartyWorld? world):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var state=Current(context);
            switch(packet.Opcode)
            {
                case 120 or 143 when InChannel(context):
                {
                    var result=await Inner(packet,context,token);
                    var snapshot=context.Session.Snapshot;
                    if(result.Outcome=="LocalEntryTownReady"&&snapshot.Get<LocalAssetsSnapshot>() is {} assets
                        &&snapshot.Get<LocalAccountSnapshot>() is {} account&&assets.Current(account))
                        await Counts(context,packet,LocalEvildomWarAdmission.Read(assets,DateTimeOffset.UtcNow),token);
                    return result;
                }
                case 44 when packet.Body.Length>=11&&BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(7))==LocalEvildomWarAdmission.Ticket:
                {
                    var use=LocalPotionPackets.Read(packet.Body);
                    var ticket=new LocalEvildomWarTicketCommand(new(packet.Sequence,use.Slot,use.List,use.NativeReference,use.TemplateId,use.Reserved));
                    var restored=(await context.Session.SubmitAsync(ticket,token)).Outcome as LocalEvildomWarOutcome;
                    if(restored is not {Status:"Restored",Assets:{} updated})
                    {
                        await Reply(context,packet,44,LocalPotionPackets.Rejected(use),token);
                        return new("LocalEvildomWarTicketRejected",restored?.Reason);
                    }
                    await Reply(context,packet,44,LocalPotionPackets.Accepted(use),token);
                    await Notice(context,packet,13,LocalAssetsModule.BagPacket(updated),token);
                    await Counts(context,packet,LocalEvildomWarAdmission.Read(updated,DateTimeOffset.UtcNow),token);
                    return new("LocalEvildomWarTicketRestored");
                }
                case 12:
                {
                    if(!InChannel(context))break;
                    LocalPartyCreateRequest create;
                    try{create=LocalPartyCreatePackets.Read(packet.Body);}catch(ProtocolException){break;}
                    create=LocalSemiRaidParty.NormalizeCreate(context.ChannelId,create);
                    if(create.SemiRaidType!=5)break;
                    return await CreateAsync(packet,context,create,token);
                }
                case LocalEvildomWarPackets.StartOpcode when InChannel(context):
                    return await StartAsync(packet,context,token);
                case 15 when state is {Phase:LocalEvildomWarPhase.Running or LocalEvildomWarPhase.Countdown}&&InChannel(context):
                {
                    uint target;
                    try{target=LocalDungeonPackets.ReadSelector(packet.Body);}catch(ProtocolException){break;}
                    if(state.Nodes.All(n=>n.Dungeon!=state.Destination(target)))break;
                    return await SelectAsync(packet,context,target,token);
                }
                case 16 when state is {Phase:LocalEvildomWarPhase.Running or LocalEvildomWarPhase.Countdown}&&InChannel(context):
                {
                    uint target;
                    try{target=RequestParser.Enter(packet.Body).Dungeon;}catch(ProtocolException){break;}
                    if(state.Nodes.All(n=>n.Dungeon!=state.Destination(target)))break;
                    return await EnterAsync(packet,context,target,token);
                }
                case 39 when NodeRun(context,state)&&LocalSemiRaidLobbyModule.PendingBoss(context):
                case 117 when NodeRun(context,state):
                    return await BossAsync(packet,context,token);
                case 42 when state is {Phase:LocalEvildomWarPhase.Running}&&NodeRun(context,state):
                {
                    // C42 只结束本次节点。等普通回城提交后立即解除占用并刷新进度板，
                    // 否则客户端仍持有进图时 N1659 的状态 1，无法发出下一次 C15。
                    var returned=await Inner(packet,context,token);
                    if(returned.Outcome=="LocalRevivalReturned")
                    {
                        var tick=await context.Session.SubmitAsync(new LocalEvildomWarTickCommand{Challenge=state.Challenge},token);
                        if(tick.Outcome is LocalEvildomWarOutcome {Accepted:true,State:{} next})
                            await Notify(context,packet,next,token);
                    }
                    return returned;
                }
                case 1645 when state is {Phase:LocalEvildomWarPhase.FinalCleared or LocalEvildomWarPhase.MovieClosed}:
                    return await MovieAsync(packet,context,token);
                case 46 when NodeRun(context,state):
                    return await PlayResultAsync(packet,context,state!,token);
                case 72 when state is {Phase:LocalEvildomWarPhase.Rewarded}:
                {
                    var result=await Inner(packet,context,token);
                    var closed=await context.Session.SubmitAsync(new LocalEvildomWarCloseCommand(),token);
                    if(closed.Outcome is LocalEvildomWarOutcome {Accepted:true,State:{} next})
                    {
                        // 成品服：S72 与城镇刷新之后依次是 N9 移除队伍、N1659（0 行）、N537。
                        await LocalSemiRaidParty.DisbandAsync(world,context,packet.Sequence,token);
                        await Notify(context,packet,next,token);
                        await Counts(context,packet,next.Counts,token);
                    }
                    return result;
                }
            }
            if(inner is null)
            {
                await Reply(context,packet,LocalEvildomWarPackets.StartOpcode,LocalEvildomWarPackets.Rejected(),token);
                return new("LocalEvildomWarRejected","NoRoute");
            }
            return await inner.HandleAsync(packet,context,token);
        }

        private ValueTask<RouteResult> Inner(WirePacket packet,RouteContext context,CancellationToken token)
            =>inner?.HandleAsync(packet,context,token)??ValueTask.FromResult(new RouteResult("LocalEvildomWarNoInner"));

        private async ValueTask<RouteResult> CreateAsync(WirePacket packet,RouteContext context,LocalPartyCreateRequest create,CancellationToken token)
        {
            if(!await LocalSemiRaidParty.CanCreateAsync(world,context,create,token))
            {
                await Reply(context,packet,12,LocalOculusPackets.CommandRejected(),token);
                return new("LocalEvildomWarCreateRejected","NotLeader");
            }
            var result=await context.Session.SubmitAsync(new LocalEvildomWarCreateCommand(create.SemiRaidMode,create.Capacity),token);
            var outcome=result.Outcome as LocalEvildomWarOutcome??throw new ProtocolException("Evildom owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state)
            {
                await Reply(context,packet,12,LocalOculusPackets.CommandRejected(),token);
                await Notice(context,packet,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.Reason switch
                {
                    "Level"=>"魔界大战需要角色达到 95 级（挑战模式 100 级）。",
                    "Capacity" or "Mode"=>"当前版本没有这个魔界大战模式。",
                    "ChallengeActive"=>"魔界大战挑战进行中，结束后才能重新建队。",
                    _=>"当前无法创建魔界大战队伍，请回到城镇后重试。"
                }),token);
                return new("LocalEvildomWarCreateRejected",outcome.Reason);
            }
            await Reply(context,packet,12,LocalOculusPackets.CommandAccepted(),token);
            var character=outcome.Account.Selected!;
            // 与洞察之眼相同的单人 N9 分支，只把半团本类型换成 5、模式按请求原样回写。
            var view=new LocalOculusPartySelfView(9999,character.Id,0,
                context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,character.Id,0,5,0,5,state.Mode,
                new(0,0,0),new(0,0,create.Capacity,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            if(!await LocalSemiRaidParty.CreatedAsync(world,context,create,character.Id,token))
                await LocalPartyWorldModule.SendSoloRosterAsync(context,packet.Sequence,character,LocalPartyPackets.Self(view),token);
            await Notify(context,packet,state,token);
            await Counts(context,packet,state.Counts,token);
            return new("LocalEvildomWarCreated",$"mode={state.Mode}");
        }

        private async ValueTask<RouteResult> StartAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            try{LocalEvildomWarPackets.ReadStart(packet.Body);}
            catch(ProtocolException)
            {
                await Reply(context,packet,LocalEvildomWarPackets.StartOpcode,LocalEvildomWarPackets.Rejected(),token);
                return new("LocalEvildomWarStartRejected","Malformed");
            }
            var recruiting=Current(context);
            var mates=await LocalSemiRaidParty.MemberAsync(world,context,packet,token)?null
                :await LocalSemiRaidParty.ReadyAsync(world,context,packet,recruiting is null?null:async mate=>
                    (await mate.SubmitAsync(new LocalEvildomWarJoinCommand(recruiting,false),token)).Outcome is LocalEvildomWarOutcome {Accepted:false} refused
                        ?refused.Reason??"Scene":null,token);
            if(mates is null)
            {
                await Reply(context,packet,LocalEvildomWarPackets.StartOpcode,LocalEvildomWarPackets.Rejected(),token);
                return new("LocalEvildomWarStartRejected","Party");
            }
            var result=await context.Session.SubmitAsync(new LocalEvildomWarStartCommand(Solo:mates.Count==0),token);
            var outcome=result.Outcome as LocalEvildomWarOutcome??throw new ProtocolException("Evildom owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state)
            {
                await Reply(context,packet,LocalEvildomWarPackets.StartOpcode,LocalEvildomWarPackets.Rejected(),token);
                await LocalSemiRaidParty.SayAsync(context,packet.Sequence,outcome.Reason switch
                {
                    "DailyLimit"=>"今天的魔界大战入场次数已用完。",
                    "WeeklyLimit"=>"本周的魔界大战入场次数已用完。",
                    "Fatigue"=>"魔界大战需要 30 点疲劳值。",
                    _=>"魔界大战未能开始，请确认队伍和角色状态。"
                },token);
                return new("LocalEvildomWarStartRejected",outcome.Reason);
            }
            await Reply(context,packet,LocalEvildomWarPackets.StartOpcode,LocalEvildomWarPackets.Accepted(),token);
            await ShowAsync(context,state,outcome.Status=="Started",token);
            if(outcome.Status=="Started")foreach(var (_,mate) in mates)
                await world!.PostAsync(mate.Session,async(own,ct)=>
                {
                    var joined=(await own.Session.SubmitAsync(new LocalEvildomWarJoinCommand(state,true),ct)).Outcome as LocalEvildomWarOutcome;
                    if(joined is {Accepted:true,State:{} mine})await ShowAsync(own,mine,joined.Status=="Started",ct);
                    else await LocalSemiRaidParty.SayAsync(own,0,"队长已开始，但你当前的状态无法参加本次挑战。",ct);
                },token);

            async ValueTask ShowAsync(RouteContext to,LocalEvildomWarState current,bool started,CancellationToken ct)
            {
                if(started&&Current(to)?.Challenge==current.Challenge)
                    await LocalSemiRaidLobbyModule.WaitingAsync(to,packet.Sequence,world,ct);
                if(to.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character}||Current(to)?.Challenge!=current.Challenge)return;
                await Notice(to,packet,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character)),ct);
                await Notify(to,packet,current,ct);
                await Counts(to,packet,current.Counts,ct);
            }
            // 5 秒后由连接时钟（LocalDeathLifecycle）推进到运行阶段。
            return new("LocalEvildomWarStarted",$"mode={state.Mode}; nodes={string.Join(',',state.Nodes.Select(n=>$"{n.Dungeon}:{n.Kind}"))}");
        }

        private async ValueTask<RouteResult> SelectAsync(WirePacket packet,RouteContext context,uint target,CancellationToken token)
        {
            if(await LocalSemiRaidParty.MemberAsync(world,context,packet,token))
            {
                await Reply(context,packet,15,LocalEntryPackets.Failure(4),token);
                return new("LocalEvildomWarSelectRejected","NotLeader");
            }
            var result=await context.Session.SubmitAsync(new LocalEvildomWarSelectCommand(target),token);
            var outcome=result.Outcome as LocalEvildomWarOutcome??throw new ProtocolException("Evildom owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state)
            {
                await Reply(context,packet,15,LocalEntryPackets.Failure(4),token);
                return new("LocalEvildomWarSelectRejected",$"dungeon={target}; {outcome.Reason}");
            }
            // 成品服：S15、N36、N5（五张节点图的开放位）、N27。
            await Reply(context,packet,15,LocalEntryPackets.Ack(),token);
            await Notice(context,packet,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(outcome.Account.Selected!)),token);
            await Notice(context,packet,5,LocalDungeonPackets.Permissions(state.Nodes.Select((_,i)=>state.Entrance(i)).ToArray(),state.Selectable),token);
            await Notice(context,packet,27,LocalDungeonPackets.SelectorPreparation47(),token);
            return new("LocalEvildomWarSelected",$"dungeon={target}");
        }

        private async ValueTask<RouteResult> EnterAsync(WirePacket packet,RouteContext context,uint target,CancellationToken token)
        {
            if(await LocalSemiRaidParty.MemberAsync(world,context,packet,token)
                ||await LocalSemiRaidParty.ReadyAsync(world,context,packet,null,token) is null)
            {
                await Reply(context,packet,16,LocalDungeonPackets.EntryRejected(),token);
                return new("LocalEvildomWarEnterRejected","Party");
            }
            var result=await context.Session.SubmitAsync(new LocalEvildomWarEnterCommand(target),token);
            var outcome=result.Outcome as LocalEvildomWarOutcome??throw new ProtocolException("Evildom owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state||outcome.Entry is not {} entry)
            {
                await Reply(context,packet,16,LocalDungeonPackets.EntryRejected(),token);
                return new("LocalEvildomWarEnterRejected",$"dungeon={target}; {outcome.Reason}");
            }
            if(world is not null)await world.SetInDungeonAsync(context.Session,true,token);
            var flow=await LocalDungeonFlow.SendAsync(packet,entry,context,token);
            await Notify(context,packet,state,token);
            if(world is not null)await world.StartPartyDungeonAsync(context.Session,entry.Run,token,Follower(state));
            return new("LocalEvildomWarEntered",$"dungeon={target}; run={entry.Run.RunId}; {flow.Outcome}");
        }

        // 队员跟随：用队长的种子和怪物编号建立自己的副本，补发进图帧与进度板。
        private static LocalPartyWorld.PartyFollower Follower(LocalEvildomWarState leader)=>new(
            async(party,mate,token)=>(await mate.Session.SubmitAsync(new LocalEvildomWarFollowCommand(leader,party),token)).Outcome is LocalEvildomWarOutcome {Entry:{} entry}?entry:null,
            async(entry,mate,token)=>
            {
                await LocalDungeonFlow.SendFollowEntryAsync(entry,mate,token);
                if(Current(mate) is {} state)
                    await mate.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalEvildomWarPackets.SnapshotOpcode,0,Snapshot(state,DateTimeOffset.UtcNow)),token);
            });

        // 原处理器确认 Boss 后会发 N115+N31。确认成功时记录节点清除；最终图把 N31 换成 N1659 state3（播通关动画）。
        private async ValueTask<RouteResult> BossAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var frames=new List<byte[]>();
            var result=await Capture(packet,context,frames,token);
            bool cleared=frames.Any(f=>Is(f,0,31));
            LocalEvildomWarOutcome? marked=null;
            if(cleared)
            {
                var response=await context.Session.SubmitAsync(new LocalEvildomWarClearedCommand(),token);
                marked=response.Outcome as LocalEvildomWarOutcome;
            }
            bool final=marked is {Accepted:true,FinalCleared:true};
            foreach(var frame in frames)
                if(!(final&&Is(frame,0,31)))await context.SendAsync(frame,token);
            if(marked is {Accepted:true,State:{} state})
            {
                await Notify(context,packet,state,token);
                // 客户端按 N1659 剑、盾行状态在后续节点应用增益，不重复改角色面板。
                if(context.Session.Snapshot.Get<LocalDungeonState>()?.Definition is {} map
                    &&state.Nodes.Any(n=>n.Dungeon==map.Id&&n.Kind is 2 or 3&&n.Cleared))
                    await LocalSemiRaidParty.SayAsync(context,packet.Sequence,$"魔界大战：当前伤害增加 {state.DamageBuffPercent}%。",token);
            }
            return result with {Detail=$"{result.Detail}; evildom={(marked is {Accepted:true}?final?"FinalCleared":"NodeCleared":"None")}"};
        }

        private static async ValueTask<RouteResult> MovieAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            try{LocalEvildomWarPackets.ReadMovieClosed(packet.Body);}catch(ProtocolException){return new("LocalEvildomWarMovieRejected","Malformed");}
            var result=await context.Session.SubmitAsync(new LocalEvildomWarMovieClosedCommand(),token);
            if(result.Outcome is not LocalEvildomWarOutcome {Accepted:true} outcome)return new("LocalEvildomWarMovieRejected","Phase");
            // 补发之前替换掉的 N31，客户端随后发 C46。重复关闭动画不再补发。
            if(outcome.Status=="MovieClosed")await Notice(context,packet,31,LocalDungeonSettlementPackets.Entry(),token);
            return new("LocalEvildomWar"+outcome.Status);
        }

        private async ValueTask<RouteResult> PlayResultAsync(WirePacket packet,RouteContext context,LocalEvildomWarState state,CancellationToken token)
        {
            if(state.Phase==LocalEvildomWarPhase.FinalCleared)return new("LocalEvildomWarAwaitMovie");
            var frames=new List<byte[]>();
            var result=await Capture(packet,context,frames,token);
            bool completed=frames.Any(f=>Is(f,0,35));
            // 成品服魔界节点不出普通结算板（N34/N35）。
            foreach(var frame in frames)
                if(!Is(frame,0,34)&&!Is(frame,0,35))await context.SendAsync(frame,token);
            if(!completed)return result;
            if(state.Phase==LocalEvildomWarPhase.MovieClosed)
            {
                var rewarded=await context.Session.SubmitAsync(new LocalEvildomWarRewardedCommand(),token);
                if(rewarded.Outcome is LocalEvildomWarOutcome {Accepted:true,State:{} done} outcome)
                {
                    if(outcome.MailId>0)
                    {
                        await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,outcome.Account,token);
                        await LocalSemiRaidParty.SayAsync(context,packet.Sequence,"背包空间不足，魔界大战通关奖励已通过邮件发放。",token);
                    }
                    else if(outcome.Assets is {} bag)await Notice(context,packet,13,LocalAssetsModule.BagPacket(bag),token);
                    else if(outcome.Reason is not null)
                        await Notice(context,packet,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("魔界大战通关奖励未能放入背包，请清理背包后再挑战。"),token);
                    if(outcome.Talismans is {} stones)
                        await Notice(context,packet,13,LocalTalismanPackets.Inventory(stones.Rows.Where(x=>!x.Worn).OrderBy(x=>x.Slot)
                            .Select(row=>LocalTalismanPackets.Row(row.Slot,row.Template,row.Sockets.AsSpan())).ToArray()),token);
                    await Notice(context,packet,LocalEvildomWarPackets.ResultOpcode,LocalEvildomWarPackets.Result(done.ClearMilliseconds,
                        [new LocalEvildomWarMemberRewardView(0,outcome.Rewards.Select(r=>new LocalEvildomWarRewardView(r.Kind,r.Item,r.Count,0)).ToArray())]),token);
                    await Notify(context,packet,done,token);
                    await Counts(context,packet,done.Counts,token);
                }
                return result with {Detail=$"{result.Detail}; evildom=Rewarded"};
            }
            // 非最终节点：短暂停留后按“回城”退出，回到等候区，客户端再选下一个节点。
            await Task.Delay(TimeSpan.FromSeconds(2),token);
            var exit=new WirePacket(packet.Transport,packet.Direction,1,72,packet.Sequence,false,new byte[]{1,3,1},packet.Raw);
            var exitFrames=new List<byte[]>();
            var exited=await Capture(exit,context,exitFrames,token);
            foreach(var frame in exitFrames)
                if(!Is(frame,1,72))await context.SendAsync(frame,token);
            if(Current(context) is {} after)await Notify(context,packet,after,token);
            return result with {Detail=$"{result.Detail}; evildom=AutoReturn {exited.Outcome}"};
        }

        private async ValueTask<RouteResult> Capture(WirePacket packet,RouteContext context,List<byte[]> frames,CancellationToken token)
        {
            var captured=context with {SendAsync=(frame,_)=>{frames.Add(frame);return ValueTask.CompletedTask;}};
            return await Inner(packet,captured,token);
        }
    }

    private static bool Is(byte[] frame,byte cls,ushort opcode)
        =>frame.Length>=3&&frame[0]==cls&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==opcode;
    private static ValueTask Reply(RouteContext context,WirePacket packet,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
    private static ValueTask Notice(RouteContext context,WirePacket packet,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
    private static ValueTask Notify(RouteContext context,WirePacket packet,LocalEvildomWarState state,CancellationToken token)
        =>Notice(context,packet,LocalEvildomWarPackets.SnapshotOpcode,Snapshot(state,DateTimeOffset.UtcNow),token);
    internal static ValueTask Counts(RouteContext context,WirePacket packet,LocalEvildomWarCounts counts,CancellationToken token)
        =>Notice(context,packet,LocalEvildomWarPackets.RemainingOpcode,
            LocalEvildomWarPackets.Remaining(LocalEvildomWarRules.CountDungeon,counts.Daily,counts.Weekly),token);
}
