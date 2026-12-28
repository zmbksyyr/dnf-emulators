using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 黑鸦之境（73 号频道，半团本 type8，地下城 100002663 难度 2）。对照成品服 20261222-002751 conn3 已解密帧序：
/// <list type="bullet">
/// <item>建队 C12(type8) → S12 01 + N9（类型 8、模式 6）。</item>
/// <item>开始 C1851（空体，之前没有 C15/C16）→ S1851 01 + N2002 state1 + N27/N5/N2/N2/N28，N29 前插 N2003/4/5，之后 N2002 state2。</item>
/// <item>战斗中每次 S37 加载完成和 S39 怪物结算后补发 N2003/N2004/N2005/N2002。</item>
/// <item>没打完时 C72 直接回等候区，离场次数加一；再 C15/C16 从同一房间继续，计时和进度保留。</item>
/// <item>Boss 倒下 C117 → N279/N280/N115/N31 + N2002 state3（播动画）；动画前的第一个 C46 不回，
///   C1645 → 再发 N31，第二个 C46 → 普通翻牌 + N2002 state4；两次 C72 回城后复位。</item>
/// </list>
/// 普通模式（模式 0，地下城 100000521）可组队：队长开始或再进，队员一起跟随；入场和奖励收据跨会话。
/// </summary>
public static class LocalBlackCrowModule
{
    public const ushort ChannelId=LocalChannelCatalog.BlackCrowId;
    public const byte SemiRaidType=8;
    private static readonly ushort[] Wrapped=[12,15,16,37,39,40,41,42,43,45,46,69,70,71,72,117,507,1645];

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        Func<LocalBlackCrowRules?> rules,LocalPartyWorld? world=null)
    {
        var taken=new HashSet<RouteKey>();
        foreach(var route in inner)
        {
            taken.Add(route.Key);
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1} key
                &&Array.IndexOf(Wrapped,key.Opcode)>=0
                ?new(route.Key,new Handler(route.Value,rules,world)):route;
        }
        foreach(ushort op in new[]{LocalBlackCrowPackets.StartOpcode,LocalBlackCrowPackets.UseApcOpcode,LocalBlackCrowPackets.ResetSkillsOpcode})
        {
            RouteKey key=new(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            if(taken.Add(key))yield return new(key,new Handler(null,rules,world));
        }
    }

    private static LocalBlackCrowState? Current(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;
        return snapshot.Get<LocalBlackCrowState>() is {} state&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&state.Current(account,snapshot.Get<LocalChannelState>())?state:null;
    }
    private static bool InDungeon(RouteContext context,LocalBlackCrowState? state)
        =>state is {Active:true}&&context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} run&&run.RunId==state.ActiveRun;

    public static byte[] Progress(LocalBlackCrowState state,LocalBlackCrowRules rules,LocalDungeonState? run,DateTimeOffset now,bool starting=false)
    {
        var board=state.Board(rules,run);
        byte code=starting?LocalBlackCrowPackets.StateReady:state.Phase switch
        {
            LocalBlackCrowPhase.Cleared or LocalBlackCrowPhase.MovieClosed=>LocalBlackCrowPackets.StateCleared,
            LocalBlackCrowPhase.Settled=>LocalBlackCrowPackets.StateSettled,
            _=>LocalBlackCrowPackets.StateRunning
        };
        return LocalBlackCrowPackets.Progress(new(code,code>LocalBlackCrowPackets.StateRunning?(byte)1:(byte)0,
            starting?0:state.ElapsedSeconds(now),board.DarkKnights,board.Followers,rules.CoinLimit,state.CoinsUsed,
            state.ClearMilliseconds,state.Leaves,state.LeftAtUnixSeconds));
    }

    private static async ValueTask Board(RouteContext context,ushort sequence,LocalBlackCrowState state,LocalBlackCrowRules rules,
        bool progress,CancellationToken token)
    {
        var run=context.Session.Snapshot.Get<LocalDungeonState>();
        var board=state.Board(rules,run);
        static LocalBlackCrowApcView View(LocalBlackCrowApcRow row)=>new(row.Uid,row.Code,row.Used,row.Total);
        await Notice(context,sequence,LocalBlackCrowPackets.FlagsOpcode,LocalBlackCrowPackets.Flags(rules.Linear),token);
        await Notice(context,sequence,LocalBlackCrowPackets.RescuableOpcode,
            LocalBlackCrowPackets.Rescuable(rules.SelectMap,rules.SelectApc,rules.FixMap,state.FixApc?.Code??0),token);
        await Notice(context,sequence,LocalBlackCrowPackets.RescuedOpcode,
            LocalBlackCrowPackets.Rescued(board.Current is {} current?View(current):null,board.Rescued.Select(View).ToArray()),token);
        if(progress)await Notice(context,sequence,LocalBlackCrowPackets.ProgressOpcode,Progress(state,rules,run,DateTimeOffset.UtcNow),token);
    }
    public static IEnumerable<LocalDungeonCardRewardView> CardRows(RouteContext context,LocalDungeonState run)
        =>run.Gate==LocalBlackCrowRules.Gate&&Current(context) is {Rewarded:true} state&&state.ActiveRun==run.RunId
            ?state.Rewards.Select(r=>new LocalDungeonCardRewardView(r.Item,r.Count)):[];

    // 四个面板引用同一份入场收据和周奖励次数。
    private static async ValueTask Counts(RouteContext context,ushort sequence,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalAssetsSnapshot>() is not {} assets||snapshot.Get<LocalAccountSnapshot>() is not {} account||!assets.Current(account))return;
        var counts=LocalBlackCrowCounts.Read(assets,DateTimeOffset.UtcNow);
        foreach(uint dungeon in LocalBlackCrowCounts.Dungeons)
            await Notice(context,sequence,LocalEvildomWarPackets.RemainingOpcode,
                LocalEvildomWarPackets.Remaining(dungeon,counts.DailyRemaining,counts.WeeklyRemaining),token);
        await LocalDungeonSpecialRewardsModule.ProjectAsync(context,sequence,token);
    }

    public static async ValueTask PulseAsync(RouteContext context,Guid activeRun,LocalBlackCrowRules? catalog,CancellationToken token)
    {
        if(Current(context) is not {} before||before.ActiveRun!=activeRun||catalog?.For(before.Mode) is null)return;
        var result=await context.Session.SubmitAsync(new LocalBlackCrowTimeoutCommand(activeRun),token);
        if(result.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} returned)
            await LocalRevivalModule.SendAsync(returned,context,0,42,token);
        else if(result.Outcome is not LocalBlackCrowOutcome {Status:"Expired"})return;
        await Notice(context,0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("黑鸦之境挑战时间已到，挑战失败。"),token);
        await Counts(context,0,token);
    }
    /// <summary>死亡计时到点由连接时钟送回等候区后，补推停放进度。</summary>
    public static async ValueTask ReturnedAsync(RouteContext context,LocalBlackCrowRules? catalog,CancellationToken token)
    {
        if(Current(context) is not {Active:true} state||catalog?.For(state.Mode)?.Maze(state.MazeIndex) is not {} rules)return;
        await Board(context,0,state,rules,true,token);
        await Counts(context,0,token);
    }

    private static bool Is(byte[] frame,byte cls,ushort opcode)
        =>frame.Length>=3&&frame[0]==cls&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1))==opcode;
    private static ValueTask Notice(RouteContext context,ushort sequence,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    private static ValueTask Reply(RouteContext context,WirePacket packet,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
    private static async ValueTask<LocalBlackCrowOutcome> Submit(RouteContext context,SessionCommand command,CancellationToken token)
        =>(await context.Session.SubmitAsync(command,token)).Outcome as LocalBlackCrowOutcome
            ??throw new ProtocolException("Black Purgatory owner returned an unexpected result");

    private sealed class Handler(IFrameHandler? inner,Func<LocalBlackCrowRules?> source,LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(Current(context) is {} pending&&pending.Expired(DateTimeOffset.UtcNow))
            {
                await LocalRevivalModule.ProjectionGate(context.Session).WaitAsync(token);
                try{await PulseAsync(context,pending.ActiveRun,source(),token);}
                finally{LocalRevivalModule.ProjectionGate(context.Session).Release();}
                if(packet.Opcode!=12)return new("LocalBlackCrowExpired");
            }
            if(packet.Opcode==507&&packet.Body.Length==19
                &&LocalQuestTicketPackets.Read(packet.Body) is {List:0,Action:282 or 283 or 198} action)
            {
                var ticket=new LocalBlackCrowTicketCommand(packet.Sequence,action.Slot,action.Action);
                var response=(await context.Session.SubmitAsync(ticket,token)).Outcome as LocalBlackCrowTicketOutcome;
                if(response is {Status:"Other"})return await Inner(packet,context,token);
                if(response is not {Status:"Restored",Assets:{} bag})
                {
                    await Reply(context,packet,507,LocalQuestTicketPackets.Rejected(action),token);
                    return new("LocalBlackCrowTicketRejected",response?.Status);
                }
                await Reply(context,packet,507,LocalQuestTicketPackets.Accepted(action),token);
                await Notice(context,packet.Sequence,13,LocalAssetsModule.BagPacket(bag),token);
                await Counts(context,packet.Sequence,token);
                return new("LocalBlackCrowTicketRestored");
            }
            if(packet.Opcode is LocalBlackCrowPackets.StartOpcode or LocalBlackCrowPackets.UseApcOpcode or LocalBlackCrowPackets.ResetSkillsOpcode)
                LocalEntryPackets.ReadEmptyRequest(packet.Body);
            if(packet.Opcode==LocalBlackCrowPackets.StartOpcode)return await StartAsync(packet,context,token);
            if(packet.Opcode==LocalBlackCrowPackets.UseApcOpcode)return await UseApcAsync(packet,context,token);
            if(packet.Opcode==LocalBlackCrowPackets.ResetSkillsOpcode)return await ResetSkillsAsync(packet,context,token);
            if(packet.Opcode==12)
            {
                try{if(LocalSemiRaidParty.NormalizeCreate(context.ChannelId,LocalPartyCreatePackets.Read(packet.Body))
                    is {SemiRaidType:SemiRaidType} create)return await CreateAsync(packet,context,create,token);}
                catch(ProtocolException){}
                return await Inner(packet,context,token);
            }
            var state=Current(context);
            if(state is not {Active:true}||source()?.For(state.Mode)?.Maze(state.MazeIndex) is not {} rules)return await Inner(packet,context,token);
            bool inside=InDungeon(context,state);
            switch(packet.Opcode)
            {
                case 15 when state.Parked is not null&&Target(()=>LocalDungeonPackets.ReadSelector(packet.Body)):
                    return await SelectAsync(packet,context,token);
                case 16 when state.Parked is not null&&Target(()=>RequestParser.Enter(packet.Body).Dungeon):
                    return await ResumeAsync(packet,context,rules,token);
                case 40 when inside&&state.Mode==LocalBlackCrowRules.GuideMode&&state.Phase==LocalBlackCrowPhase.Running:
                {
                    // 引导 20261224-015539 #980–986：S40 成功在战况之前。等死亡提交后再确认，
                    // 保留通用死亡通知 N32；重复、过期或拒绝的报告不产生新的确认或战况。
                    var frames=new List<byte[]>();
                    var result=await Inner(packet,context with{SendAsync=(f,_)=>{frames.Add(f);return ValueTask.CompletedTask;}},token);
                    bool died=result.Outcome=="LocalRevivalDead";
                    if(died)await Reply(context,packet,40,LocalBlackCrowPackets.Accepted(),token);
                    foreach(var frame in frames)await context.SendAsync(frame,token);
                    return died?await Push(result,false):result;
                }
                case 37 or 39 or 41 when inside:
                {
                    var result=await Inner(packet,context,token);
                    // C117 可能先于最后的 C39 到达。通用结算在补齐死亡收据时补发 N31，此时同样必须进入动画阶段。
                    var snapshot=context.Session.Snapshot;
                    if(state.Phase==LocalBlackCrowPhase.Running&&snapshot.Get<LocalDungeonState>() is {DungeonCleared:true} run
                        &&run.RunId==state.ActiveRun&&snapshot.Get<LocalAccountSnapshot>() is {} account
                        &&snapshot.Get<LocalDungeonSettlementState>() is {ResultSent:false} settlement&&settlement.Current(account,run))
                        await Submit(context,new LocalBlackCrowClearedCommand(),token);
                    return await Push(result,false);
                }
                case 71 when inside:
                {
                    var result=await Inner(packet,context,token);
                    if(!state.Rewards.IsEmpty&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} bag)
                        await Notice(context,packet.Sequence,13,LocalAssetsModule.BagPacket(bag),token);
                    return await Push(result,true);
                }
                case 42 when inside:
                    return await Push(await Inner(packet,context,token),true);
                case 117 when inside&&state.Phase==LocalBlackCrowPhase.Running:
                {
                    var frames=new List<byte[]>();
                    var result=await Inner(packet,context with{SendAsync=(f,_)=>{frames.Add(f);return ValueTask.CompletedTask;}},token);
                    foreach(var frame in frames)await context.SendAsync(frame,token);
                    if(!frames.Any(f=>Is(f,0,31)))return result;
                    await Submit(context,new LocalBlackCrowClearedCommand(),token);
                    return await Push(result,false);
                }
                // 成品服不回动画前的 C46；动画关闭后客户端会再发一次。
                case 46 when inside&&state.Phase is LocalBlackCrowPhase.Running or LocalBlackCrowPhase.Cleared:
                    return new("LocalBlackCrowResultDeferred","WaitingForMovie");
                case 46 when inside&&state.Phase==LocalBlackCrowPhase.MovieClosed:
                {
                    LocalDungeonSettlementPackets.ReadPlayResult(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                    var reward=await Submit(context,new LocalBlackCrowRewardCommand(),token);
                    if(!reward.Accepted)
                        await Notice(context,packet.Sequence,LocalServerNoticePackets.Opcode,
                            LocalServerNoticePackets.Announcement("黑鸦之境翻牌奖励未能入包，本周奖励次数未扣除。"),token);
                    if(reward.MailId>0)
                    {
                        await Notice(context,packet.Sequence,LocalServerNoticePackets.Opcode,
                            LocalServerNoticePackets.Announcement("背包空间不足，黑鸦之境翻牌奖励已通过邮件发放。"),token);
                        await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,reward.Account,token);
                    }
                    var result=await Inner(packet,context,token);
                    if(result.Outcome is "LocalDungeonSettlementCompleted" or "LocalDungeonSettlementResultReplay")
                        await Submit(context,new LocalBlackCrowSettledCommand(),token);
                    return await Push(result,false);
                }
                case 1645 when inside&&state.Phase is LocalBlackCrowPhase.Cleared or LocalBlackCrowPhase.MovieClosed:
                {
                    var closed=await Submit(context,new LocalBlackCrowMovieClosedCommand(),token);
                    // 队友先关闭动画时已经补过 N31，自己再关闭一次不重复补。
                    if(closed.Accepted)await Notice(context,packet.Sequence,31,LocalDungeonSettlementPackets.Entry(),token);
                    return new("LocalBlackCrow"+closed.Status,closed.Reason);
                }
                case 72 when inside&&state.Phase==LocalBlackCrowPhase.Running:
                    return await LeaveAsync(packet,context,token,Push);
                case 72 when inside:
                {
                    var result=await Push(await Inner(packet,context,token),true);
                    if(!InDungeon(context,Current(context)))await Submit(context,new LocalBlackCrowCloseCommand(),token);
                    return result;
                }
            }
            return await Inner(packet,context,token);

            bool Target(Func<uint> read){try{return read()==rules.Dungeon.Id;}catch(ProtocolException){return false;}}
            async ValueTask<RouteResult> Push(RouteResult result,bool counts)
            {
                if(Current(context) is {Active:true} after)
                {
                    await Board(context,packet.Sequence,after,rules,true,token);
                    if(counts)await Counts(context,packet.Sequence,token);
                }
                return result;
            }
        }

        private ValueTask<RouteResult> Inner(WirePacket packet,RouteContext context,CancellationToken token)
            =>inner?.HandleAsync(packet,context,token)??ValueTask.FromResult(new RouteResult("LocalBlackCrowNoInner"));

        // 20261224-0430：N9 为模式 6，N28 为单人地下城，N2002 已在 state2；
        // 此时重复创建和开始均回 23。停放在等候区的挑战仍走原有流程。
        private static bool InActiveSingle(RouteContext context)
            =>Current(context) is {Mode:LocalBlackCrowRules.SingleMode,Phase:LocalBlackCrowPhase.Running} state
                &&InDungeon(context,state);

        private async ValueTask<RouteResult> CreateAsync(WirePacket packet,RouteContext context,LocalPartyCreateRequest create,CancellationToken token)
        {
            if(create.SemiRaidMode==LocalBlackCrowRules.SingleMode&&InActiveSingle(context))
            {
                await Reply(context,packet,12,LocalBlackCrowPackets.Rejected(23),token);
                return new("LocalBlackCrowCreateRejected","ChallengeActive");
            }
            if(create.SemiRaidMode!=LocalBlackCrowRules.PartyMode&&create.Capacity!=1
                ||!await LocalSemiRaidParty.CanCreateAsync(world,context,create,token))
            {
                await Reply(context,packet,12,LocalOculusPackets.CommandRejected(),token);
                return new("LocalBlackCrowCreateRejected","NotLeader");
            }
            var outcome=context.ChannelId==ChannelId?await Submit(context,new LocalBlackCrowCreateCommand(create.SemiRaidMode),token):null;
            if(outcome is not {Accepted:true})
            {
                await Reply(context,packet,12,LocalOculusPackets.CommandRejected(),token);
                await Notice(context,packet.Sequence,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome?.Reason switch
                {
                    null=>"请先进入黑鸦之境频道再建队。",
                    "Level"=>"黑鸦之境需要角色达到 100 级。",
                    "Mode"=>"当前资源不支持该黑鸦之境模式。",
                    "ChallengeActive"=>"黑鸦之境挑战进行中，结束后才能重新建队。",
                    "Resources"=>"黑鸦之境地图资源未加载。",
                    _=>"当前无法创建黑鸦之境队伍，请回到城镇后重试。"
                }),token);
                return new("LocalBlackCrowCreateRejected",outcome?.Reason??"Channel");
            }
            await Reply(context,packet,12,LocalOculusPackets.CommandAccepted(),token);
            var character=outcome.Account.Selected!;
            // 成品服 N9：难度 5、类型 8、模式原样，人数取建队请求。
            var view=new LocalOculusPartySelfView(9999,character.Id,0,
                context.NativeChannelInformation?LocalActorProjection.Channel(context):(byte)0,0,character.Id,0,5,0,SemiRaidType,
                create.SemiRaidMode,new(0,0,0),new(0,0,create.Capacity,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
            if(!await LocalSemiRaidParty.CreatedAsync(world,context,create,character.Id,token))
                await LocalPartyWorldModule.SendSoloRosterAsync(context,packet.Sequence,character,LocalPartyPackets.Self(view),token);
            return new("LocalBlackCrowCreated",$"mode={create.SemiRaidMode};capacity={create.Capacity}");
        }

        private async ValueTask<RouteResult> StartAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(InActiveSingle(context))
            {
                await Reply(context,packet,packet.Opcode,LocalBlackCrowPackets.Rejected(23),token);
                return new("LocalBlackCrowRejected","ChallengeActive");
            }
            if(await ReadyMatesAsync(packet,context,Current(context),token) is not {} mates)
            {
                await Reply(context,packet,packet.Opcode,LocalBlackCrowPackets.Rejected(20),token);
                return new("LocalBlackCrowRejected","Party");
            }
            if(Current(context) is {Phase:LocalBlackCrowPhase.Recruiting})
                await LocalSemiRaidLobbyModule.WaitingAsync(context,packet.Sequence,world,token);
            var outcome=await Submit(context,new LocalBlackCrowStartCommand(Solo:mates.Count==0),token);
            if(outcome is not {Accepted:true,State:{} state,Entry:{} entry}||source()?.For(state.Mode)?.Maze(state.MazeIndex) is not {} rules)
            {
                await Reply(context,packet,packet.Opcode,LocalBlackCrowPackets.Rejected(20),token);
                if(outcome.Reason is "DailyLimit" or "WeeklyLimit")
                    await Notice(context,packet.Sequence,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                        outcome.Reason=="DailyLimit"?"黑鸦之境今日入场次数已用完。":"黑鸦之境本周入场次数已用完。"),token);
                return new("LocalBlackCrowRejected",outcome.Reason);
            }
            await Reply(context,packet,packet.Opcode,LocalBlackCrowPackets.Accepted(),token);
            await Notice(context,packet.Sequence,LocalBlackCrowPackets.ProgressOpcode,Progress(state,rules,null,DateTimeOffset.UtcNow,starting:true),token);
            await Notice(context,packet.Sequence,27,LocalDungeonPackets.SelectorPreparation47(),token);
            await EnteredAsync(packet,context,entry,state,rules,acknowledge:false,token);
            return new("LocalBlackCrowStarted",$"run={entry.Run.RunId}; apc={state.FixApc?.Code}");
        }

        private async ValueTask<RouteResult> SelectAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(await LocalSemiRaidParty.MemberAsync(world,context,packet,token))
            {
                await Reply(context,packet,15,LocalEntryPackets.Failure(4),token);
                return new("LocalBlackCrowSelectRejected","NotLeader");
            }
            var outcome=await Submit(context,new LocalBlackCrowSelectCommand(),token);
            if(!outcome.Accepted)
            {
                await Reply(context,packet,15,LocalEntryPackets.Failure(4),token);
                return new("LocalBlackCrowSelectRejected",outcome.Reason);
            }
            // 成品服 #3236～#3239：S15、N36、N5、N27。
            await Reply(context,packet,15,LocalEntryPackets.Ack(),token);
            await Notice(context,packet.Sequence,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(outcome.Account.Selected!)),token);
            await Notice(context,packet.Sequence,5,LocalDungeonPackets.Permissions([outcome.State!.Parked!.Definition!.Id]),token);
            await Notice(context,packet.Sequence,27,LocalDungeonPackets.SelectorPreparation47(),token);
            return new("LocalBlackCrowSelected");
        }

        private async ValueTask<RouteResult> ResumeAsync(WirePacket packet,RouteContext context,LocalBlackCrowRules rules,CancellationToken token)
        {
            if(await ReadyMatesAsync(packet,context,Current(context),token) is null)
            {
                await Reply(context,packet,16,LocalDungeonPackets.EntryRejected(),token);
                return new("LocalBlackCrowResumeRejected","Party");
            }
            var outcome=await Submit(context,new LocalBlackCrowResumeCommand(),token);
            if(outcome is not {Accepted:true,State:{} state,Entry:{} entry})
            {
                await Reply(context,packet,16,LocalDungeonPackets.EntryRejected(),token);
                return new("LocalBlackCrowResumeRejected",outcome.Reason);
            }
            await EnteredAsync(packet,context,entry,state,rules,acknowledge:true,token);
            return new("LocalBlackCrowResumed",$"run={entry.Run.RunId}; room={entry.Run.Room!.X},{entry.Run.Room.Y}; leaves={state.Leaves}");
        }

        private async ValueTask<IReadOnlyList<(string Name,RouteContext Context)>?> ReadyMatesAsync(WirePacket packet,RouteContext context,LocalBlackCrowState? state,CancellationToken token)
            =>await LocalSemiRaidParty.MemberAsync(world,context,packet,token)?null
                :await LocalSemiRaidParty.ReadyAsync(world,context,packet,state is null?null:async mate=>
                    (await mate.SubmitAsync(new LocalBlackCrowFollowCommand(state,null),token)).Outcome is LocalBlackCrowOutcome {Accepted:false} refused
                        ?refused.Reason??"Scene":null,token);

        private async ValueTask EnteredAsync(WirePacket packet,RouteContext context,LocalDungeonOutcome entry,LocalBlackCrowState state,
            LocalBlackCrowRules rules,bool acknowledge,CancellationToken token)
        {
            if(world is not null)await world.SetInDungeonAsync(context.Session,true,token);
            await SendEntryAsync(packet,context,entry,state,rules,acknowledge,token);
            if(world is not null)
                await world.StartPartyDungeonAsync(context.Session,entry.Run,token,new(
                    async(party,mate,ct)=>(await Submit(mate,new LocalBlackCrowFollowCommand(state,party),ct)) is {Accepted:true,Entry:{} follow}?follow:null,
                    async(follow,mate,ct)=>
                    {
                        if(Current(mate) is not {} mine)return;
                        // 与队长开局相同的进图帧；队员没发过请求，序号用 0，也不回应答。
                        await Notice(mate,0,LocalBlackCrowPackets.ProgressOpcode,Progress(mine,rules,null,DateTimeOffset.UtcNow,starting:true),ct);
                        await Notice(mate,0,27,LocalDungeonPackets.SelectorPreparation47(),ct);
                        await SendEntryAsync(packet with {Sequence=0},mate,follow,mine,rules,acknowledge:false,ct);
                    }));
        }

        // 普通进图帧原样使用，只在 N29 前后插进度板；C1851 开局没有 C16，去掉 S16。
        private static async ValueTask SendEntryAsync(WirePacket packet,RouteContext context,LocalDungeonOutcome entry,LocalBlackCrowState state,
            LocalBlackCrowRules rules,bool acknowledge,CancellationToken token)
        {
            await LocalBlackCrowEliteModule.EnterAsync(context,packet.Sequence,state,entry.Run,token);
            var frames=new List<byte[]>();
            await LocalDungeonFlow.SendAsync(packet,entry,context with{SendAsync=(f,_)=>{frames.Add(f);return ValueTask.CompletedTask;}},token);
            foreach(var frame in frames)
            {
                if(!acknowledge&&Is(frame,1,16))continue;
                bool room=Is(frame,0,29);
                if(room)await Board(context,packet.Sequence,state,rules,false,token);
                await context.SendAsync(frame,token);
                if(room)await Notice(context,packet.Sequence,LocalBlackCrowPackets.ProgressOpcode,Progress(state,rules,entry.Run,DateTimeOffset.UtcNow),token);
            }
            await Counts(context,packet.Sequence,token);
        }

        // 没打完就离开。普通结算执行器只认通关后的 C72，所以这里走回城命令并停放副本。
        private async ValueTask<RouteResult> LeaveAsync(WirePacket packet,RouteContext context,CancellationToken token,
            Func<RouteResult,bool,ValueTask<RouteResult>> push)
        {
            // 解析异常必须抛出去：TcpServer 靠它换更长的补零长度重试。
            var exit=LocalDungeonSettlementPackets.ReadExit(packet.Body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
            if(exit.Action==2)
            {
                await Reply(context,packet,72,LocalDungeonSettlementPackets.Exit(2,exit.Option),token);
                return await push(new("LocalBlackCrowLeavePreview"),true);
            }
            var response=await context.Session.SubmitAsync(new LocalDungeonReturnCommand(),token);
            if(response.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} returned)
            {
                await Reply(context,packet,72,LocalDungeonSettlementPackets.ExitRejected(exit.Option,4),token);
                return new("LocalBlackCrowLeaveRejected",(response.Outcome as LocalRevivalOutcome)?.Reason);
            }
            await Reply(context,packet,72,LocalDungeonSettlementPackets.Exit(1,exit.Option),token);
            await LocalRevivalModule.SendAsync(returned,context,packet.Sequence,72,token);
            return await push(new("LocalBlackCrowLeft",$"leaves={returned.BlackCrow?.Leaves}"),true);
        }

        private async ValueTask<RouteResult> UseApcAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var outcome=await Submit(context,new LocalBlackCrowUseApcCommand(),token);
            var used=outcome is {Accepted:true,State:{} state}&&source()?.For(state.Mode)?.Maze(state.MazeIndex) is {} rules
                ?state.Board(rules,context.Session.Snapshot.Get<LocalDungeonState>()).Rescued.SingleOrDefault():null;
            // 单人尚未营救时 N2005 为空，S1852 回 23；不套用到次数耗尽、冷却或目标错误。
            bool notRescued=outcome is {Reason:"NoApc",State:{Mode:LocalBlackCrowRules.SingleMode,ApcUses.IsEmpty:true}};
            await Reply(context,packet,packet.Opcode,used is null?LocalBlackCrowPackets.Rejected(notRescued?(ushort)23:(ushort)8)
                :LocalBlackCrowPackets.ApcUsed(used.Code,used.Used),token);
            return new("LocalBlackCrowApc"+outcome.Status,outcome.Reason);
        }

        private static async ValueTask<RouteResult> ResetSkillsAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var outcome=await Submit(context,new LocalBlackCrowResetSkillsCommand(),token);
            await Reply(context,packet,packet.Opcode,outcome is {Accepted:true,State:{} state}
                ?LocalBlackCrowPackets.SkillsReset(state.SkillResets):LocalBlackCrowPackets.Rejected(7),token);
            return new("LocalBlackCrowSkills"+outcome.Status,outcome.Reason);
        }
    }
}
