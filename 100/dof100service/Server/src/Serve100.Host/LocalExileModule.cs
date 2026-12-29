using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 流放者山脉（频道71，类型72）。对照成品服两段抓包帧序：
/// C1816→S1816+N36+N1948(倒计时3秒，5行)+N1947+N537×2；
/// 节点 C15/C16 进普通副本，每次关键点后补发 N1948；非最终节点正常 N31→C46→N34/N35 翻牌，客户端自己 C72 回等候区；
/// 最终图 C117 后不发 N31 而发 N1948 state3 播动画，C1645→N31，C46 时发本周翻牌奖励，C71 翻开后补发背包和次数，C72 回城。
/// 普通副本命令全部转交原处理器，这里只在外层补发/替换通知。
/// </summary>
public static class LocalExileModule
{
    public const ushort ChannelId=LocalChannelCatalog.ExileId;
    // N537 两个次数组（普通/单人共用 100000381，引导 100000386），成品服每次都成对下发。
    private static readonly uint[] CountDungeons=[100000381,100000386];
    private static readonly ushort[] Wrapped=[12,15,16,46,71,72,117,507,1645];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null)
    {
        var start=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalExilePackets.StartOpcode);
        bool hasStart=false;
        foreach(var route in inner)
        {
            if(route.Key==start)hasStart=true;
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1} key
                &&(key.Opcode==39||Array.IndexOf(Wrapped,key.Opcode)>=0)
                ?new(route.Key,new Handler(route.Value,world)):route;
        }
        if(!hasStart)yield return new(start,new Handler(null,world));
    }

    internal static ValueTask ResumeCounts(RouteContext context,WirePacket packet,LocalExileState state,CancellationToken token)
        =>Counts(context,packet,state,token);

    private static bool InChannel(RouteContext context)=>context.ChannelId==ChannelId;
    private static LocalExileState? Current(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;
        return snapshot.Get<LocalExileState>() is {} state&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&state.Current(account,snapshot.Get<LocalChannelState>())?state:null;
    }
    private static bool NodeRun(RouteContext context,LocalExileState? state)
        =>state is not null&&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalExileRules.Gate} run
            &&run.Phase!=LocalDungeonPhase.Idle&&state.Nodes.Any(n=>n.Dungeon==run.Definition?.Id);

    // 按场次核对连接时钟，避免上场的超时事件结束新挑战。
    public static async ValueTask PulseAsync(RouteContext context,Guid challenge,CancellationToken token)
    {
        await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
        try
        {
            if(Current(context) is not {Phase:LocalExilePhase.Countdown or LocalExilePhase.Running} prior||prior.Challenge!=challenge)return;
            var tick=await context.Session.SubmitAsync(new LocalExileTickCommand{Challenge=challenge},token);
            if(tick.Outcome is not LocalExileOutcome {Accepted:true,State:{} state}||state.Challenge!=challenge||state.Phase==prior.Phase)return;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalExilePackets.SnapshotOpcode,0,
                Snapshot(state,DateTimeOffset.UtcNow)),token);
            if(state.Phase==LocalExilePhase.Failed&&state.ActiveRun!=Guid.Empty
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalExileRules.Gate} run&&run.RunId==state.ActiveRun)
            {
                var exit=await context.Session.SubmitAsync(new LocalDungeonReturnCommand(),token);
                if(exit.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} returned)
                    await LocalRevivalModule.SendAsync(returned,context,0,42,token);
            }
        }
        finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
    }

    public static byte[] Snapshot(LocalExileState state,DateTimeOffset now)
    {
        (byte code,byte subtype)=state.Phase switch
        {
            LocalExilePhase.Recruiting=>(LocalExilePackets.StateRecruiting,(byte)0),
            LocalExilePhase.Countdown=>(LocalExilePackets.StateCountdown,(byte)0),
            LocalExilePhase.Running=>(LocalExilePackets.StateRunning,(byte)0),
            LocalExilePhase.Failed=>(LocalExilePackets.StateFailed,(byte)2),
            _=>(LocalExilePackets.StateFinished,(byte)1)
        };
        if(state.Phase==LocalExilePhase.Recruiting)return LocalExilePackets.Snapshot(code,subtype,0,0,[]);
        var rows=state.Nodes.Select(n=>new LocalExileNodeView(n.Dungeon,n.Kind,n.Role,
            n.Cleared?(byte)2:n.Dungeon==state.ActiveDungeon||!state.Open(n)?(byte)1:(byte)0)).ToArray();
        return LocalExilePackets.Snapshot(code,subtype,state.RemainingSeconds(now),state.ClearMilliseconds,rows);
    }

    private sealed class Handler(IFrameHandler? inner,LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var state=Current(context);
            switch(packet.Opcode)
            {
                case 12:
                {
                    if(!InChannel(context))break;
                    LocalPartyCreateRequest create;
                    try{create=LocalPartyCreatePackets.Read(packet.Body);}catch(ProtocolException){break;}
                    create=LocalSemiRaidParty.NormalizeCreate(context.ChannelId,create);
                    if(create.SemiRaidType!=7)break;
                    return await CreateAsync(packet,context,create,token);
                }
                case LocalExilePackets.StartOpcode:
                    return await StartAsync(packet,context,token);
                case LocalQuestTicketPackets.UseOpcode:
                {
                    LocalQuestTicketDto use;
                    try{use=LocalQuestTicketPackets.Read(packet.Body);}catch(ProtocolException){break;}
                    if(use.Action is not (LocalExileTicketRules.EntryAction or LocalExileTicketRules.BossAction or LocalExileTicketRules.CardAction))break;
                    var ticket=(await context.Session.SubmitAsync(new LocalExileTicketCommand(use.Slot,use.List,use.Action),token)).Outcome as LocalExileTicketOutcome
                        ??throw new ProtocolException("Exile ticket owner returned an unexpected result");
                    // 动作 198 是通用的“增加特殊奖励次数”，别的副本的券交给原处理器。
                    if(ticket.Status=="Other")break;
                    return await TicketAsync(packet,context,use,ticket,token);
                }
                case 15 when state is {Phase:LocalExilePhase.Running or LocalExilePhase.Countdown}&&InChannel(context):
                {
                    uint target;
                    try{target=LocalDungeonPackets.ReadSelector(packet.Body);}catch(ProtocolException){break;}
                    if(target!=0&&state.Nodes.All(n=>n.Dungeon!=target))break;
                    return await SelectAsync(packet,context,target,token);
                }
                case 16 when state is {Phase:LocalExilePhase.Running or LocalExilePhase.Countdown}&&InChannel(context):
                {
                    uint target;
                    try{target=RequestParser.Enter(packet.Body).Dungeon;}catch(ProtocolException){break;}
                    if(state.Nodes.All(n=>n.Dungeon!=target))break;
                    return await EnterAsync(packet,context,target,token);
                }
                case 39 when NodeRun(context,state)&&LocalSemiRaidLobbyModule.PendingBoss(context):
                case 117 when NodeRun(context,state):
                    return await BossAsync(packet,context,token);
                case 1645 when state is {Phase:LocalExilePhase.FinalCleared or LocalExilePhase.MovieClosed}:
                    return await MovieAsync(packet,context,token);
                case 46 when NodeRun(context,state):
                {
                    LocalExileOutcome? rewarded=null;
                    if(state!.Phase is LocalExilePhase.FinalCleared or LocalExilePhase.Failed)
                        return new("LocalExileResultRejected","Phase");
                    if(state!.Phase==LocalExilePhase.MovieClosed&&!state.Rewarded)
                    {
                        _=LocalDungeonSettlementPackets.ReadPlayResult(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                        var snapshot=context.Session.Snapshot;
                        if(snapshot.Get<LocalAccountSnapshot>() is not {} account||snapshot.Get<LocalDungeonState>() is not {DungeonCleared:true} run
                            ||snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)!=true)
                            return new("LocalExileResultRejected","NoSettlement");
                        rewarded=(await context.Session.SubmitAsync(new LocalExileRewardCommand(),token)).Outcome as LocalExileOutcome;
                    }
                    var result=await Inner(packet,context,token);
                    if(rewarded is {MailId:>0})await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,rewarded.Account,token);
                    if(rewarded is {Accepted:true,Reason:not null})
                    {
                        await Notice(context,packet,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("流放者山脉通关奖励发放失败，本次未扣通关奖励次数。请检查背包和邮箱空间。"),token);
                        result=result with {Detail=$"{result.Detail}; exileReward={rewarded.Reason}"};
                    }
                    if(Current(context) is {} after)await Notify(context,packet,after,token);
                    return result;
                }
                case 71 when state is {Rewarded:true}&&NodeRun(context,state):
                {
                    var result=await Inner(packet,context,token);
                    if(Current(context) is {} after)
                    {
                        await Bag(context,packet,after,token);
                        await Notify(context,packet,after,token);
                        await Counts(context,packet,after,token);
                    }
                    return result;
                }
                case 72 when NodeRun(context,state):
                    return await ExitAsync(packet,context,token);
            }
            if(inner is null)
            {
                await Reply(context,packet,LocalExilePackets.StartOpcode,LocalExilePackets.Rejected(),token);
                return new("LocalExileRejected","NoRoute");
            }
            return await inner.HandleAsync(packet,context,token);
        }

        private ValueTask<RouteResult> Inner(WirePacket packet,RouteContext context,CancellationToken token)
            =>inner?.HandleAsync(packet,context,token)??ValueTask.FromResult(new RouteResult("LocalExileNoInner"));

        private async ValueTask<RouteResult> CreateAsync(WirePacket packet,RouteContext context,LocalPartyCreateRequest create,CancellationToken token)
        {
            if(!await LocalSemiRaidParty.CanCreateAsync(world,context,create,token))
            {
                await Reply(context,packet,12,LocalOculusPackets.CommandRejected(),token);
                return new("LocalExileCreateRejected","NotLeader");
            }
            var result=await context.Session.SubmitAsync(new LocalExileCreateCommand(create.SemiRaidMode,create.Capacity),token);
            var outcome=result.Outcome as LocalExileOutcome??throw new ProtocolException("Exile owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state)
            {
                await Reply(context,packet,12,LocalOculusPackets.CommandRejected(),token);
                await Notice(context,packet,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.Reason switch
                {
                    "Level"=>"流放者山脉需要角色达到 100 级。",
                    "Capacity" or "Mode"=>"当前版本没有这个流放者山脉模式。",
                    "ChallengeActive"=>"流放者山脉挑战进行中，结束后才能重新建队。",
                    "Unavailable" or "Resources"=>"流放者山脉地图资源未加载。",
                    _=>"当前无法创建流放者山脉队伍，请回到城镇后重试。"
                }),token);
                return new("LocalExileCreateRejected",outcome.Reason);
            }
            await Reply(context,packet,12,LocalOculusPackets.CommandAccepted(),token);
            var character=outcome.Account.Selected!;
            var view=new LocalOculusPartySelfView(9999,character.Id,0,
                context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,character.Id,0,7,0,7,state.Mode,
                new(0,0,0),new(0,0,create.Capacity,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            if(!await LocalSemiRaidParty.CreatedAsync(world,context,create,character.Id,token))
                await LocalPartyWorldModule.SendSoloRosterAsync(context,packet.Sequence,character,LocalPartyPackets.Self(view),token);
            await Notify(context,packet,state,token);
            // 建队时先给出真实剩余次数；成品服在进城时下发，这里的时机是本服选择。
            await Counts(context,packet,state,token);
            return new("LocalExileCreated",$"mode={state.Mode}");
        }

        private static async ValueTask<RouteResult> TicketAsync(WirePacket packet,RouteContext context,LocalQuestTicketDto use,
            LocalExileTicketOutcome ticket,CancellationToken token)
        {
            if(ticket is not {Status:"Used",Assets:{} assets,Rule:{} rule})
            {
                await Reply(context,packet,507,LocalQuestTicketPackets.Rejected(use),token);
                await Notice(context,packet,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(ticket.Reason switch
                {
                    "Unused"=>ticket.Kind switch
                    {
                        LocalExileTicketKind.Entry=>"本周还没有消耗流放者山脉入场次数，券已保留。",
                        LocalExileTicketKind.Boss=>"本周还没有领取流放者山脉掉落奖励，券已保留。",
                        _=>"本周还没有领取流放者山脉通关奖励，券已保留。"
                    },
                    "Scene"=>"请回到城镇后再使用流放者山脉次数券。",
                    _=>"流放者山脉次数券使用失败，券已保留。"
                }),token);
                return new("LocalExileTicketRejected",$"{ticket.Kind}; {ticket.Reason}");
            }
            await Reply(context,packet,507,LocalQuestTicketPackets.Accepted(use),token);
            await Notice(context,packet,13,LocalAssetsModule.BagPacket(assets),token);
            await Counts(context,packet,rule,default,token);
            return new("LocalExileTicketUsed",ticket.Kind.ToString());
        }

        private async ValueTask<RouteResult> StartAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            try{LocalExilePackets.ReadStart(packet.Body);}
            catch(ProtocolException)
            {
                await Reply(context,packet,LocalExilePackets.StartOpcode,LocalExilePackets.Rejected(),token);
                return new("LocalExileStartRejected","Malformed");
            }
            var recruiting=Current(context);
            var mates=!InChannel(context)||await LocalSemiRaidParty.MemberAsync(world,context,packet,token)?null
                :await LocalSemiRaidParty.ReadyAsync(world,context,packet,recruiting is null?null:async mate=>
                    (await mate.SubmitAsync(new LocalExileJoinCommand(recruiting,false),token)).Outcome is LocalExileOutcome {Accepted:false} refused
                        ?refused.Reason??"Scene":null,token);
            if(mates is null)
            {
                await Reply(context,packet,LocalExilePackets.StartOpcode,LocalExilePackets.Rejected(),token);
                return new("LocalExileStartRejected","Party");
            }
            var result=await context.Session.SubmitAsync(new LocalExileStartCommand(Solo:mates.Count==0),token);
            var outcome=result.Outcome as LocalExileOutcome??throw new ProtocolException("Exile owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state)
            {
                await Reply(context,packet,LocalExilePackets.StartOpcode,LocalExilePackets.Rejected(),token);
                string? message=outcome.Reason switch
                {
                    "DailyLimit"=>"今天的流放者山脉挑战次数已用完，每天 6 点重置。",
                    "WeeklyLimit"=>"本周的流放者山脉挑战次数已用完，每周四 6 点重置。",
                    "Fatigue"=>$"疲劳值不足，开始流放者山脉需要 {outcome.State?.Rule.Fatigue} 点疲劳。",
                    _=>null
                };
                if(message is not null)
                    await Notice(context,packet,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message),token);
                return new("LocalExileStartRejected",outcome.Reason);
            }
            await Reply(context,packet,LocalExilePackets.StartOpcode,LocalExilePackets.Accepted(),token);
            await ShowAsync(context,outcome.Account.Selected!,state,outcome.Status=="Started",token);
            foreach(var (_,mate) in mates)
                await world!.PostAsync(mate.Session,async(own,ct)=>
                {
                    var joined=(await own.Session.SubmitAsync(new LocalExileJoinCommand(state,true),ct)).Outcome as LocalExileOutcome;
                    if(joined is {Accepted:true,State:{} mine})await ShowAsync(own,joined.Account.Selected!,mine,joined.Status=="Started",ct);
                    else await LocalSemiRaidParty.SayAsync(own,0,"队长已开始，但你当前的状态无法参加本次挑战。",ct);
                },token);

            async ValueTask ShowAsync(RouteContext to,LocalCharacter character,LocalExileState current,bool started,CancellationToken ct)
            {
                var view=LocalEntryModule.View(character);
                if(started&&Current(to)?.Challenge==current.Challenge)
                    await LocalSemiRaidLobbyModule.WaitingAsync(to,packet.Sequence,world,ct);
                await Notice(to,packet,36,LocalEntryPackets.Fatigue(view),ct);
                await Notify(to,packet,current,ct);
                await Counts(to,packet,current,ct);
            }
            // 3 秒后由连接时钟（LocalDeathLifecycle）推进到运行阶段。
            return new("LocalExileStarted",$"mode={state.Mode}; nodes={string.Join(',',state.Nodes.Select(n=>$"{n.Dungeon}:{n.Kind}/{n.Role}"))}");
        }

        private async ValueTask<RouteResult> SelectAsync(WirePacket packet,RouteContext context,uint target,CancellationToken token)
        {
            if(await LocalSemiRaidParty.MemberAsync(world,context,packet,token))
            {
                await Reply(context,packet,15,LocalEntryPackets.Failure(4),token);
                return new("LocalExileSelectRejected","NotLeader");
            }
            var result=await context.Session.SubmitAsync(new LocalExileSelectCommand(target),token);
            var outcome=result.Outcome as LocalExileOutcome??throw new ProtocolException("Exile owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state)
            {
                await Reply(context,packet,15,LocalEntryPackets.Failure(4),token);
                return new("LocalExileSelectRejected",$"dungeon={target}; {outcome.Reason}");
            }
            // 成品服：S15、N36、N5（五张节点图的开放位）、N27。
            await Reply(context,packet,15,LocalEntryPackets.Ack(),token);
            // 原生目标确认后会直接发 C16。此时重复 N27 会重建选图界面。
            if(outcome.Status=="SelectionAcknowledged")return new("LocalExileSelectionAcknowledged",$"dungeon={target}");
            await Notice(context,packet,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(outcome.Account.Selected!)),token);
            await Notice(context,packet,5,LocalDungeonPackets.Permissions(state.Nodes.Select(n=>n.Dungeon).ToArray(),state.Selectable),token);
            await Notice(context,packet,27,LocalDungeonPackets.SelectorPreparation47(),token);
            return new("LocalExileSelected",$"dungeon={target}");
        }

        private async ValueTask<RouteResult> EnterAsync(WirePacket packet,RouteContext context,uint target,CancellationToken token)
        {
            if(await LocalSemiRaidParty.MemberAsync(world,context,packet,token)
                ||await LocalSemiRaidParty.ReadyAsync(world,context,packet,null,token) is null)
            {
                await Reply(context,packet,16,LocalDungeonPackets.EntryRejected(),token);
                return new("LocalExileEnterRejected","Party");
            }
            var result=await context.Session.SubmitAsync(new LocalExileEnterCommand(target),token);
            var outcome=result.Outcome as LocalExileOutcome??throw new ProtocolException("Exile owner returned an unexpected result");
            if(!outcome.Accepted||outcome.State is not {} state||outcome.Entry is not {} entry)
            {
                await Reply(context,packet,16,LocalDungeonPackets.EntryRejected(),token);
                return new("LocalExileEnterRejected",$"dungeon={target}; {outcome.Reason}");
            }
            if(world is not null)await world.SetInDungeonAsync(context.Session,true,token);
            var flow=await LocalDungeonFlow.SendAsync(packet,entry,context,token);
            await Notify(context,packet,state,token);
            if(world is not null)await world.StartPartyDungeonAsync(context.Session,entry.Run,token,Follower(state));
            return new("LocalExileEntered",$"dungeon={target}; run={entry.Run.RunId}; {flow.Outcome}");
        }

        // 队员跟随：用队长的种子和怪物编号建立自己的副本，补发进图帧与进度板。
        private static LocalPartyWorld.PartyFollower Follower(LocalExileState leader)=>new(
            async(party,mate,token)=>(await mate.Session.SubmitAsync(new LocalExileFollowCommand(leader,party),token)).Outcome is LocalExileOutcome {Entry:{} entry}?entry:null,
            async(entry,mate,token)=>
            {
                await LocalDungeonFlow.SendFollowEntryAsync(entry,mate,token);
                if(Current(mate) is {} state)
                    await mate.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalExilePackets.SnapshotOpcode,0,Snapshot(state,DateTimeOffset.UtcNow)),token);
            });

        // 原处理器确认 Boss 后会发 N115+N31。确认成功时记录节点清除；终图把 N31 换成 N1948 state3（播通关动画）。
        private async ValueTask<RouteResult> BossAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var frames=new List<byte[]>();
            var result=await Capture(packet,context,frames,token);
            LocalExileOutcome? marked=null;
            if(frames.Any(f=>Is(f,0,31)))
            {
                var response=await context.Session.SubmitAsync(new LocalExileClearedCommand(),token);
                marked=response.Outcome as LocalExileOutcome;
            }
            bool final=marked is {Accepted:true,FinalCleared:true};
            foreach(var frame in frames)
                if(!(final&&Is(frame,0,31)))await context.SendAsync(frame,token);
            if(marked is {Accepted:true,State:{} state})
            {
                await Notify(context,packet,state,token);
                if(state.Rule.Buff is {} buff&&context.Session.Snapshot.Get<LocalDungeonState>()?.Definition is {} map
                    &&state.Nodes.FirstOrDefault(n=>n.Dungeon==map.Id) is {Kind:0,Cleared:true} cleared)
                {
                    if(cleared.Role==1&&state.PassiveUnlocked)
                        await LocalSemiRaidParty.SayAsync(context,packet.Sequence,$"流放者山脉：已解锁被动增益，伤害增加 {buff.PassivePercent}%。",token);
                    if(cleared.Role==2&&state.ActiveUnlocked)
                        await LocalSemiRaidParty.SayAsync(context,packet.Sequence,$"流放者山脉：已解锁主动增益，使用时伤害增加 {buff.ActivePercent}%，最多 {buff.MaxUses} 次，冷却 {buff.CooldownMs/1000} 秒。",token);
                }
            }
            return result with {Detail=$"{result.Detail}; exile={(marked is {Accepted:true}?final?"FinalCleared":"NodeCleared":"None")}"};
        }

        private static async ValueTask<RouteResult> MovieAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Body.Length!=1||packet.Body[0]!=1)return new("LocalExileMovieRejected","Malformed");
            var result=await context.Session.SubmitAsync(new LocalExileMovieClosedCommand(),token);
            if(result.Outcome is not LocalExileOutcome {Accepted:true} outcome)return new("LocalExileMovieRejected","Phase");
            // 补发之前替换掉的 N31，客户端随后发 C46 进入普通翻牌。重复关闭动画不再补发。
            if(outcome.Status=="MovieClosed")await Notice(context,packet,31,LocalDungeonSettlementPackets.Entry(),token);
            return new("LocalExile"+outcome.Status);
        }

        // C72 两次：先预览（action2），再真正退出（action1）回等候区。每次之后成品服补发 N1948+N1947+N537×2。
        private async ValueTask<RouteResult> ExitAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await Inner(packet,context,token);
            var after=Current(context);
            // 不翻牌直接离开时 C71 没有补过背包。
            if(after is not null)await Bag(context,packet,after,token);
            bool left=context.Session.Snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle};
            if(after is {Phase:LocalExilePhase.MovieClosed or LocalExilePhase.Failed}&&left)
            {
                var closed=await context.Session.SubmitAsync(new LocalExileCloseCommand(),token);
                if(closed.Outcome is LocalExileOutcome {Accepted:true,State:{} reset})
                {
                    // 成品服终图回城：N9 移除队伍，再发 N1948（0 行）和 N1947。失败回城不解散。
                    if(after.Phase==LocalExilePhase.MovieClosed)await LocalSemiRaidParty.DisbandAsync(world,context,packet.Sequence,token);
                    after=reset;
                }
            }
            if(after is not null)
            {
                await Notify(context,packet,after,token);
                await Counts(context,packet,after,token);
            }
            return result;
        }

        private async ValueTask<RouteResult> Capture(WirePacket packet,RouteContext context,List<byte[]> frames,CancellationToken token)
        {
            var captured=context with {SendAsync=(frame,_)=>{frames.Add(frame);return ValueTask.CompletedTask;}};
            return await Inner(packet,captured,token);
        }
    }

    /// <summary>终图结算要展示的奖励（已在 C46 时入包）。只认终图，其它节点照常走普通翻牌。</summary>
    public static IEnumerable<LocalDungeonCardRewardView> CardRows(RouteContext context,LocalDungeonState run)
        =>run.Gate==LocalExileRules.Gate&&Current(context) is {Rewarded:true} state&&state.Nodes.Any(n=>n.Kind==2&&n.Dungeon==run.Definition?.Id)
            ?state.Rewards.Select(r=>new LocalDungeonCardRewardView(r.Item,r.Count)):[];
    private static ValueTask Bag(RouteContext context,WirePacket packet,LocalExileState state,CancellationToken token)
        =>!state.Rewards.IsEmpty&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
            ?Notice(context,packet,13,LocalAssetsModule.BagPacket(assets),token):ValueTask.CompletedTask;

    // N1947 是已用次数（日、周、周 Boss 奖励），N537 是剩余次数；成品服每次都紧跟一条 N1734（剩余翻牌次数）。
    private static ValueTask Counts(RouteContext context,WirePacket packet,LocalExileState state,CancellationToken token)
        =>Counts(context,packet,state.Rule,state.Counts,token);
    /// <summary>GM 改完次数后更新已打开的流放界面；没开过流放界面时不用发，进频道会重新下发。</summary>
    internal static async ValueTask ProjectCountsAsync(RouteContext context,LocalAssetsSnapshot assets,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalExileState>() is not {} state)return;
        var used=LocalExileCounts.Read(assets,DateTimeOffset.UtcNow);
        ValueTask Send(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body),token);
        await Send(LocalExilePackets.CountsOpcode,LocalExilePackets.Counts(used.DailyUsed,used.WeeklyUsed,used.BossUsed));
        foreach(uint dungeon in CountDungeons)
            await Send(LocalEvildomWarPackets.RemainingOpcode,LocalEvildomWarPackets.Remaining(dungeon,
                (byte)Math.Max(0,state.Rule.Daily-used.DailyUsed),(byte)Math.Max(0,state.Rule.Weekly-used.WeeklyUsed)));
    }
    private static async ValueTask Counts(RouteContext context,WirePacket packet,LocalExileEntryRule rule,LocalExileCounts held,CancellationToken token)
    {
        // 界面停留跨过日界或周界时重新统计。
        var used=context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account
            &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets&&assets.Current(account)
            ?LocalExileCounts.Read(assets,DateTimeOffset.UtcNow):held;
        // 不限次数时按没用过显示，客户端才不会拦住入场。
        if(LocalPlayPolicy.Current.UnlimitedEntries)used=used with {DailyUsed=0,WeeklyUsed=0};
        byte daily=(byte)Math.Max(0,rule.Daily-used.DailyUsed),weekly=(byte)Math.Max(0,rule.Weekly-used.WeeklyUsed);
        await Notice(context,packet,LocalExilePackets.CountsOpcode,LocalExilePackets.Counts(used.DailyUsed,used.WeeklyUsed,used.BossUsed),token);
        foreach(uint dungeon in CountDungeons)
            await Notice(context,packet,LocalEvildomWarPackets.RemainingOpcode,LocalEvildomWarPackets.Remaining(dungeon,daily,weekly),token);
        await LocalDungeonSpecialRewardsModule.ProjectAsync(context,packet.Sequence,token);
    }
    private static bool Is(byte[] frame,byte cls,ushort opcode)
        =>frame.Length>=3&&frame[0]==cls&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==opcode;
    private static ValueTask Reply(RouteContext context,WirePacket packet,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
    private static ValueTask Notice(RouteContext context,WirePacket packet,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,packet.Sequence,body),token);
    private static ValueTask Notify(RouteContext context,WirePacket packet,LocalExileState state,CancellationToken token)
        =>Notice(context,packet,LocalExilePackets.SnapshotOpcode,Snapshot(state,DateTimeOffset.UtcNow),token);
}
