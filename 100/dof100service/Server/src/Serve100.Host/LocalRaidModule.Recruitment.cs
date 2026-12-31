using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Multiplayer(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,SqliteStateStore store,TimeProvider? clock=null,LocalPartyWorld? world=null)
    {
        var routes=inner.ToDictionary(x=>x.Key,x=>x.Value);
        var directory=Worlds.GetValue(store,_=>new Directory(store,clock??TimeProvider.System));
        directory.World=world;
        var leave=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,13);
        if(routes.TryGetValue(leave,out var party))routes[leave]=new PartyLeaveRefresh(party);
        foreach(ushort op in new ushort[]{10,11,CreateOpcode,LeaveOpcode,QueryOpcode,StartOpcode,InspectOpcode,
            SearchOpcode,WaitingOpcode,ManageOpcode,ModifyOpcode,RejoinOpcode,ApplyOpcode,MapOrderRequest})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,op);
            var innerHandler=routes.GetValueOrDefault(key);
            if(innerHandler is Handler)innerHandler=new Handler(world);
            var handler=new RecruitmentHandler(directory,innerHandler,BodyProbes.For(op));
            routes[key]=handler;
            BodyProbes.Register(op,handler);
        }
        return routes;
    }

    // C657 自退后客户端还会发 C13。保留原队伍处理与 ACK，只在随后的首次退队成功时刷新目录。
    private sealed class PartyLeaveRefresh(IFrameHandler party):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await party.HandleAsync(packet,context,token);
            if(LocalPartyWorld.RaidChannel(context.ChannelId)&&Connected.TryGetValue(context.Session,out var peer)
                &&peer.SelfLeaveAt is {} left)
            {
                peer.SelfLeaveAt=null;
                if(result.Outcome=="LocalPartyLeaveLeft")await peer.Directory.AfterLeave(peer,left);
            }
            return result;
        }
    }

    private sealed class RecruitmentHandler(Directory directory,IFrameHandler? inner,IBodyProbe? probe):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)
        {
            var body=packet.Body;
            try
            {
                switch(packet.Opcode)
                {
                    case 10 when body.Length>=3&&body[2]==10:ReadRaidInvitation(body);break;
                    case 11 when body.Length>=3&&body[2]==10:ReadRaidDecision(body);break;
                    case SearchOpcode:ReadRecruitmentSearch(body);break;
                    case InspectOpcode:ReadInformation(body);break;
                    case WaitingOpcode:ReadWaiting(body);break;
                    case ManageOpcode:ReadManagement(body);break;
                    case ModifyOpcode:ReadModification(body);break;
                    case ApplyOpcode:ReadApplication(body);break;
                    case RejoinOpcode:ReadRejoin(body);break;
                    case MapOrderRequest:ReadMapOrder(6,body);break;
                    default:return probe?.Accepts(packet)==true;
                }
                return true;
            }
            catch(ProtocolException){return probe?.Accepts(packet)==true;}
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 引导频道没有真人招募名册，先单独解析当前连接可见的智能队友。
            if(packet.Opcode==10&&packet.Body.Length>=3&&packet.Body[2]==10
                &&LocalPartyWorld.CompanionRaidChannel(context.ChannelId)&&directory.World is {} world)
            {
                var (actor,value)=ReadRaidInvitation(packet.Body);
                if(await world.TryCompanionInviteAsync(context.Session,new(actor,10,value,0,0),packet.Sequence,token))
                    return new("LocalRaidCompanionInvite");
            }
            if(LocalPartyWorld.RaidChannel(context.ChannelId)&&Connected.TryGetValue(context.Session,out var peer)
                &&(packet.Opcode is not (10 or 11)||packet.Body.Length>=3&&packet.Body[2]==10))
                return await directory.Request(peer,packet,inner,token);
            return inner!=null?await inner.HandleAsync(packet,context,token):new("LocalRaidUnavailable");
        }
    }

    private sealed partial class Directory
    {
        private static ValueTask Explain(Peer p,string? reason)=>reason is null?ValueTask.CompletedTask:
            Notify(p,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(reason));

        public async ValueTask AfterLeave(Peer p,long left)
        {
            await gate.WaitAsync();
            try
            {
                if(p.Free&&time.GetElapsedTime(left)<TimeSpan.FromSeconds(5))await Snapshot(p,true);
            }
            finally{gate.Release();}
        }

        private byte[] WaitingRows(Peer p)=>Waiting(Same(p).Where(q=>q.Waiting).OrderBy(q=>q.Id).Select(q=>(q.Id,q.Type)).ToArray());
        private IEnumerable<Lobby> Listed(Peer p)=>lobbies.Values.Where(t=>t.Channel==p.Channel&&t.Leader.Online is {Live:true});
        private async ValueTask Snapshot(Peer p,bool includeWaiting)
        {
            await Notify(p,ListOpcode,Records(Listed(p).Select(t=>t.Listing()).ToArray()));
            if(p.Team is {} team)await Notify(p,RosterOpcode,team.RosterBody);
            if(includeWaiting)await Notify(p,WaitingListOpcode,WaitingRows(p));
        }
        private static ValueTask Profile(Peer recipient,Peer source)=>Notify(recipient,2,LocalActorProjection.Mode0(
            source.Context,LocalEntryModule.View(source.Context.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!)));

        public async ValueTask<RouteResult> Request(Peer p,WirePacket packet,IFrameHandler? inner,CancellationToken token)
        {
            ushort op=packet.Opcode;
            async ValueTask<RouteResult> Reply(byte[] body)
            {
                await p.Send(op,body,packet.Sequence,1);
                return new(body[0]==1?"LocalRaidAccepted":"LocalRaidRejected");
            }
            ValueTask<RouteResult> No()=>Reply(op is 10 or 11?RaidPeerRejected():op==InspectOpcode?InformationFailure(0,0):Rejected());
            await gate.WaitAsync(token);
            try
            {
                await Expire();
                if(!p.Live)return new("LocalRaidRetired");
                var body=packet.Body;
                var team=p.Team;
                bool leader=team!=null&&team.Leader.Online==p;
                // 67 频道也允许单人引导。引导不进公开招募目录，后续操作沿用单人团处理。
                if(team==null&&inner!=null&&(op==QueryOpcode||
                    op is CreateOpcode or LeaveOpcode or StartOpcode or InspectOpcode or SearchOpcode
                    &&p.Context.Session.Snapshot.Get<LocalRaidState>() is {ValidSiroco:true,Siroco.Single:true}
                        or {ValidOzma:true,ResumedGuide:true,Guide.Normal:false} or {ValidClassic:true,Classic.Single:true}))
                    return await inner.HandleAsync(packet,p.Context,token);
                switch(op)
                {
                    case MapOrderRequest:
                        if(leader&&team!.State is {Timer.Running:true,Finished:false})
                            await Order(team,p.Type,ReadMapOrder(p.Type,body));
                        return new("LocalRaidMapOrder");
                    case WaitingOpcode:
                        if(ReadWaiting(body)!=p.Type)return await No();
                        bool add=p.Free&&!p.Waiting;
                        var ok=await Reply([1]);await Snapshot(p,!add);
                        if(add)await WaitingFor(p,true);
                        return ok;
                    case CreateOpcode:
                    {
                        var req=ReadRecruitmentCreate(body);
                        if(req.Raid!=p.Type)return await No();
                        if(p.Offer!=0||team!=null&&(!leader||team.State.Timer!=null||LocalRaidModule.Request(team.State)!=req))
                            return await Reply(Rejected(41));
                        if(!p.Free&&!leader)return await No();
                        if(p.Channel is 45 or 50 or 67&&req.Option0==1&&inner!=null)
                        {
                            var solo=await inner.HandleAsync(packet,p.Context,token);
                            if(solo.Outcome=="LocalRaidCreated")
                            {
                                await Cancel(i=>i.From==p||i.To==p);
                                await WaitingFor(p,false);
                            }
                            return solo;
                        }
                        var result=await p.Context.Session.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Create,
                            LocalChannelInformationPackets.ServerGroup,(byte)p.Channel,Options:new(req.Raid,req.Title,
                                req.Option0,req.Option1,req.Option2,req.Filter),AllocateNumber:NextNumber),token);
                        if(result.Outcome is not LocalRaidOutcome {Status:"Created" or "Replayed"} made)
                        {
                            var refused=await No();
                            await Explain(p,(result.Outcome as LocalRaidOutcome)?.Refusal);
                            return refused;
                        }
                        if(made.Next is {} state)
                        {
                            await Cancel(i=>i.From==p||i.To==p);
                            await WaitingFor(p,false);
                            team=p.Team=new Lobby(p,state);lobbies.Add(state.Key,team);
                        }
                        await Publish(team!);
                        var ack=await Reply(Created(made.Key));await Area(p);return ack;
                        ushort NextNumber()
                        {
                            ushort number;
                            do{number=Next();}while(lobbies.ContainsKey(((uint)p.Channel<<16)|number));
                            return number;
                        }
                    }
                    case SearchOpcode:
                    {
                        if(ReadRecruitmentSearch(body) is not {} filter)return new("LocalRaidSearchClosed");
                        var matches=Listed(p).Where(t=>t.State.Timer==null&&(t.State.Options!.Filter&filter.RecruitRoles)!=0
                            &&t.State.Options.Title.Contains(filter.Title,StringComparison.OrdinalIgnoreCase)).OrderBy(t=>t.Key).ToArray();
                        uint offset=Math.Min((uint)matches.Length,filter.Offset);
                        var page=matches.Skip((int)offset).Take(33).Select(t=>(t.Listing(),t.Active.Length)).ToArray();
                        await p.Send(SearchResultOpcode,SearchResults((uint)matches.Length,offset,page),packet.Sequence);
                        return new("LocalRaidSearched");
                    }
                    case InspectOpcode:
                    {
                        var request=ReadInformation(body);
                        var found=Listed(p).SingleOrDefault(t=>t.Key==request.Key);
                        if(found==null)return await Reply(InformationFailure(request.Mode,request.Key));
                        foreach(var other in found.Active.Where(x=>x!=p))await Profile(p,other);
                        var ack=await Reply(Information(request.Mode,found.Listing(),found.Rows()));
                        if(found==team&&found.State.Timer is {Running:true})
                        {
                            // 重开本团看板只刷新查询者。先撤销已显示的小队，再按操作 2 整组回放。
                            foreach(var (marker,node) in found.Orders)
                                await Notify(p,MapOrderNotice,MapOrder(p.Type,new(false,marker,node)));
                            await Notify(p,RosterOpcode,found.RosterBody);
                            var rooms=found.Rooms;
                            await Notify(p,ParticipationOpcode,Participation(rooms.Select(r=>(r,(byte)0))
                                .Concat(rooms.Select(r=>(r,(byte)2))).ToArray()));
                            await Notify(p,SquadStatusOpcode,SquadStatus(rooms));
                        }
                        return ack;
                    }
                    case ApplyOpcode:
                    {
                        var (keys,withdraw)=ReadApplication(body);
                        if(withdraw)
                        {
                            await Cancel(i=>i.From==p&&i.Application&&keys.Contains(i.Team.Key));
                            return await Reply([1]);
                        }
                        var targets=new List<Lobby>();
                        foreach(uint key in keys)
                        {
                            if(!lobbies.TryGetValue(key,out var lobby)||!lobby.Accepts(p)||p.Offer!=0)return await No();
                            var prior=invitations.SingleOrDefault(i=>i.From==p&&i.To==lobby.Leader.Online);
                            if(prior==null)targets.Add(lobby);
                            else if(!prior.Application||prior.Team!=lobby)return await No();
                        }
                        if(invitations.Count(i=>i.From==p)+targets.Count>20)return await No();
                        if(targets.Count==0)return await Reply([1]);
                        if(p.Context.Session.Snapshot.Get<LocalAssetsSnapshot>() is not {} bag)return await No();
                        var row=Applicant(p.Actor,LocalChannelInformationPackets.ServerGroup,(byte)p.Channel,checked((uint)bag.Coin));
                        foreach(var lobby in targets)
                        {
                            var captain=lobby.Leader.Online!;
                            invitations.Add(new(lobby,p,captain,0,row,Now+30));
                            await Profile(captain,p);
                            await Notify(captain,ApplicantOpcode,row);
                        }
                        return await Reply([1]);
                    }
                    case 10:
                    {
                        var request=ReadRaidInvitation(body);
                        var target=Same(p).SingleOrDefault(x=>x.Id==request.Actor);
                        var lobby=team??target?.Team;
                        if(lobby==null||target==null||target==p||team!=null&&!leader||
                            !lobby.Accepts(team==null?p:target))return await No();
                        var receiver=team==null?lobby.Leader.Online!:target;
                        var existing=invitations.SingleOrDefault(i=>i.From==p&&i.To==receiver);
                        if(existing!=null)return !existing.Application&&existing.Token==request.Token&&existing.Team==lobby
                            ?await Reply([1]):await No();
                        invitations.Add(new(lobby,p,receiver,request.Token,null,Now+30));
                        await Profile(receiver,p);
                        await Notify(receiver,7,RaidPeerNotice(p.Id,request.Token,true));
                        return await Reply([1]);
                    }
                    case 11:
                    {
                        var decision=ReadRaidDecision(body);
                        var invite=invitations.SingleOrDefault(i=>i.To==p&&i.From.Id==decision.Actor);
                        if(invite==null||(invite.Application?decision.Declined||decision.Token>1:
                            decision.Token!=0&&decision.Token!=invite.Token))return await No();
                        var lobby=invite.Team;
                        var entrant=lobby.Leader.Online==p?invite.From:p;
                        await Cancel(i=>i==invite);
                        if(invite.Application?decision.Token==1:decision.Declined)
                        {
                            if(invite.Application)return await Reply(RaidDecisionAccepted(decision.Actor));
                            await Notify(invite.From,8,RaidPeerNotice(p.Id,invite.Token,false));return new("LocalRaidDeclined");
                        }
                        if(!lobby.Accepts(entrant)||entrant.Offer!=0||!await Bind(entrant,lobby.State,true))return await No();
                        entrant.Team=lobby;lobby.Seats.Add(new(entrant));
                        await Cancel(i=>i.From==entrant||i.To==entrant);
                        await WaitingFor(entrant,false);await Publish(lobby);await Costs(lobby);
                        await Profile(invite.From,p);
                        await Notify(invite.From,8,RaidPeerNotice(p.Id,invite.Token,false));
                        var ack=await Reply(RaidDecisionAccepted(decision.Actor));await Area(entrant);return ack;
                    }
                    case ManageOpcode when team!=null:
                    {
                        var (operation,actor,argument)=ReadManagement(body);
                        var seat=team.Seats.SingleOrDefault(s=>s.Online?.Id==actor);
                        if(seat==null||!leader&&!(operation==0&&team.State.Timer!=null&&seat.Online==p))return await No();
                        if(operation==0&&argument<=team.Capacity/4)
                        {
                            if(argument!=0&&team.Seats.Count(s=>s!=seat&&s.Squad==argument)>=4)return await No();
                            seat.Squad=(byte)argument;
                        }
                        else if(operation==1&&argument==0&&team.State.Timer==null)
                        {
                            team.Seats.Remove(seat);team.Seats.Insert(0,seat);await Cancel(i=>i.Team==team);
                        }
                        else return await No();
                        await Publish(team);return await Reply([1]);
                    }
                    case ModifyOpcode when leader:
                    {
                        var request=ReadModification(body);
                        if(request.Type!=p.Type)return await No();
                        var next=team!.State with {Options=team.State.Options! with {Title=request.Title,Filter=request.RecruitRoles}};
                        foreach(var member in team.Active)if(!await Bind(member,next))return await No();
                        team.State=next;await Publish(team);return await Reply([1]);
                    }
                    case QueryOpcode when team!=null:
                        ReadQuery(body);
                        await Costs(team);
                        foreach(var row in QueryStatusNotifications())await Notify(p,row.Opcode,row.Body);
                        return await Reply(QueryAccepted());
                    case StartOpcode when leader:
                        ReadStart(body);return await Start(team!,p,packet.Sequence,token);
                    case LeaveOpcode when team!=null:
                    {
                        var actor=ReadLeave(body);
                        var leaving=team.Active.SingleOrDefault(x=>x.Id==actor);
                        if(leaving==null||leaving!=p&&!leader)return await No();
                        var result=await leaving.Context.Session.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Leave,
                            LocalChannelInformationPackets.ServerGroup,(byte)p.Channel,actor),token);
                        if(result.Outcome is not LocalRaidOutcome {Status:"Left"})return await No();
                        await Cancel(i=>i.From==leaving||i.To==leaving);
                        team.Seats.RemoveAll(s=>s.Online==leaving);leaving.Team=null;
                        leaving.SelfLeaveAt=leaving==p?time.GetTimestamp():null;
                        await leaving.Send(LeaveOpcode,[1,leaving==p?(byte)0:(byte)1],leaving==p?packet.Sequence:(ushort)0,1);
                        if(leaving.Channel==45)await Notify(leaving,FiendStateOpcode,FiendState(0));else await Notify(leaving,StateOpcode,ClearedState());
                        await Retain(team,leaving);await Area(leaving);
                        return new("LocalRaidLeft");
                    }
                    case RejoinOpcode:
                    {
                        uint key=ReadRejoin(body);
                        if(team?.Key==key)return await Reply([1]);
                        if(!p.Free||p.Offer!=key||!lobbies.TryGetValue(key,out var lobby)||lobby.Channel!=p.Channel
                            ||lobby.Seats.SingleOrDefault(s=>s.Online==null&&s.Owns(p)&&s.Expires>Now) is not {} seat
                            ||!await Bind(p,lobby.State,true,true))return await No();
                        seat.Online=p;p.Team=lobby;p.Offer=0;
                        // 全员掉线后，首位归队者接任团长，再发布目录与名册。
                        await WaitingFor(p,false);await ApplyPending(seat);await Retain(lobby);
                        var ack=await Reply([1]);await Area(p);
                        if(lobby.State.Timer is {Running:true})
                        {
                            await Positions(lobby,p);
                            await LocalRaidCardsModule.RejoinAsync(p.Context,seat.CompletedMovie,packet.Sequence,token);
                            if(!lobby.State.Finished)await BoardAsync(p.Context,packet.Sequence,token,status:true,resuming:p.Channel==45);
                        }
                        return ack;
                    }
                    default:return await No();
                }
            }
            catch(ProtocolException) when(op==MapOrderRequest){return new("LocalRaidMapOrderIgnored");}
            catch(ProtocolException) when(op==QueryOpcode){return await Reply(Rejected(2));}
            catch(ProtocolException){return await No();}
            finally{gate.Release();}
        }
    }
}
