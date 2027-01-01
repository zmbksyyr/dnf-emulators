using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(ILocalQuestCatalog? quests=null)
    {
        BodyProbes.Register(FiendBossOpcode,new ParseBodyProbe(body=>ReadFiendBoss(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,FiendBossOpcode),new FiendBossHandler(quests));
        var handler=new Handler();
        foreach(ushort op in new ushort[]{CreateOpcode,QueryOpcode,LeaveOpcode,InspectOpcode,StartOpcode,SearchOpcode,SanityReportOpcode})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>Parse(op,body,0)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }

    private static LocalRaidCommand Parse(ushort op,ReadOnlySpan<byte> body,byte channel)
    {
        byte group=LocalChannelInformationPackets.ServerGroup;
        switch(op)
        {
            case CreateOpcode:
                var request=ReadCreate(body);
                return new(LocalRaidAction.Create,group,channel,Options:new(request.Raid,request.Title,
                    request.Option0,request.Option1,request.Option2,request.Filter));
            case QueryOpcode:return new(LocalRaidAction.Query,group,channel,ReadQuery(body));
            case LeaveOpcode:return new(LocalRaidAction.Leave,group,channel,ReadLeave(body));
            case InspectOpcode:return new(LocalRaidAction.Inspect,group,channel,ReadInspect(body));
            case StartOpcode:ReadStart(body);return new(LocalRaidAction.Start,group,channel);
            case SearchOpcode:ReadSearch(body);return new(LocalRaidAction.Search,group,channel);
            case SanityReportOpcode:return new(LocalRaidAction.Sanity,group,channel,ReadGuideSanity(body));
            default:throw new ProtocolException("Unknown raid request");
        }
    }

    // Both entry points share a high water mark, never a second roster.
    private static long _number;
    internal static ushort Next()=>checked((ushort)((Interlocked.Increment(ref _number)-1)%65534+1));

    private sealed class Handler(LocalPartyWorld? world=null):IFrameHandler
    {

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalRaidCommand command;
            try{command=Parse(packet.Opcode,packet.Body,LocalActorProjection.Channel(context));}
            catch(ProtocolException)
            {
                if(packet.Opcode is SearchOpcode or SanityReportOpcode)return new("LocalRaidMalformed");
                await Ack(packet.Opcode==QueryOpcode?Rejected(2):Rejected());
                return new("LocalRaidMalformed");
            }
            if(command.Action==LocalRaidAction.Create)
            {
                if(context.Session.Snapshot.Get<LocalRaidState>() is {Key:>0} current
                    &&(current.Timer!=null||current.Options!=command.Options))
                {
                    await Ack(Rejected(41));
                    return new("LocalRaidRejected");
                }
                command=command with {AllocateNumber=Next};
            }
            if(command.Action==LocalRaidAction.Start&&await TryStartPhaseAsync(context,packet.Sequence,token))
                return new("LocalRaidPhaseTwo");
            var result=await context.Session.SubmitAsync(command,token);
            if(result.Outcome is not LocalRaidOutcome outcome)throw new ProtocolException("Missing raid outcome");
            var c=outcome.Leader;
            LocalRaidMember Leader()=>new(c!.Id,c.Name,c.Job,c.Gameplay.Progression.GrowType,c.Level);
            switch(outcome.Status)
            {
                case "Sanity":
                {
                    var body=GuideSanity(c!.Id,outcome.Next!.Sanity,outcome.Next.SanityLimit);
                    await Notice(SanityOpcode,body);
                    foreach(var (peer,_) in OnlineMembers(context))
                        if(peer.Session!=context.Session&&Connected.TryGetValue(peer.Session,out var member)
                            &&member.Team?.State.Instance==outcome.Next.Instance)
                            await Directory.Notify(member,SanityOpcode,body);
                    break;
                }
                case "Searched":
                    var filter=ReadSearch(packet.Body);
                    byte[] rows=EmptySearch();
                    if(filter.Offset==0&&outcome.Listing is {} listed&&listed.Raid==filter.Raid
                        &&listed.Title.Contains(filter.Title,StringComparison.OrdinalIgnoreCase))
                        rows=SingleSearch(outcome.Key,new(listed.Raid,listed.Title,listed.Option0,
                            listed.Option1,listed.Option2,listed.Filter),Leader(),outcome.ListingStarted);
                    await Notice(SearchResultOpcode,rows);break;
                case "Created" or "Replayed":
                    var options=command.Options!;
                    await Notice(RosterOpcode,Roster(outcome.Key,new(options.Raid,options.Title,options.Option0,
                        options.Option1,options.Option2,options.Filter),Leader()));
                    await Ack(Created(outcome.Key));
                    await Area();break;
                case "Inspected":await Ack(Inspection(outcome.Key,Leader()));break;
                case "Queried":
                    // 只回显已经开战的引导角色；尚在倒计时和普通模式不能新增绑定。
                    byte[]? binding=null;
                    if(c!=null&&context.Session.Snapshot.Get<LocalRaidState>() is {Timer.Running:true} raid
                        &&raid.Key==outcome.Key&&raid is {ValidSiroco:true,Siroco.Single:true} or {ValidOzma:true,Guide.Normal:false})
                        binding=CurrentGuideBinding(raid.ValidSiroco,c.Name);
                    foreach(var row in QueryNotifications(c?.Id,outcome.GuideReady,outcome.TicketCount,binding))await Notice(row.Opcode,row.Body);
                    await Ack(QueryAccepted());break;
                case "Left":
                    await Ack(Left());
                    await Notice(RosterOpcode,Removed(outcome.Key));
                    if(command.Channel==45)await Notice(FiendStateOpcode,FiendState(0));else await Notice(StateOpcode,ClearedState());
                    await Area();break;
                case "Resumed":
                    await Ack(StartAccepted());
                    await Notice(RosterOpcode,RosterBytes(context,outcome.Next!,true));
                    await BoardAsync(context,packet.Sequence,token,resuming:true);
                    break;
                case "Starting":
                    await Ack(StartAccepted());
                    await Notice(581,StartNotice());
                    if(command.Channel==45)await Notice(FiendStateOpcode,FiendState(1));else await Notice(StateOpcode,StartingState());
                    break;
                case "AdmissionUnavailable":await Ack(StartRejected());await Explain();break;
                default:if(packet.Opcode is not (SearchOpcode or SanityReportOpcode))await Ack(Rejected());await Explain();break;
            }
            return new("LocalRaid"+outcome.Status);

            ValueTask Ack(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                1,packet.Opcode,packet.Sequence,body),token);
            ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                0,op,packet.Sequence,body),token);
            // 原生拒绝只有“当前状态下无法入场”，随后把具体原因写进同一个公告窗口。
            ValueTask Explain()=>outcome.Refusal is {} reason
                ?Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(reason)):ValueTask.CompletedTask;
            async ValueTask Area()
            {
                var point=outcome.Channel!.Position!;
                var actor=LocalEntryModule.View(c!) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
                await Notice(23,LocalEntryPackets.Area(actor));
                await Notice(24,LocalEntryPackets.Town(actor));
                if(world!=null&&LocalPartyWorld.CompanionRaidChannel(context.ChannelId)&&!LocalPartyWorld.RaidChannel(context.ChannelId))
                    await world.UpdateTownAsync(context.Session,actor,token);
                await Notice(CountersOpcode,Counters());
            }
        }
    }
}
