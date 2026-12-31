using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    public static ValueTask SyncDirectoryAsync(RouteContext context,LocalRaidState raid,LocalDungeonState? run=null)
    {
        if(!Connected.TryGetValue(context.Session,out var peer)||peer.Team is not {} team
            ||ReferenceEquals(team.State,raid))return ValueTask.CompletedTask;
        return peer.Directory.Synchronize(peer,team,raid,run);
    }

    private sealed partial class Directory
    {
        private static async ValueTask<ushort[]> Costs(Lobby team)
        {
            var members=team.Active;
            var rows=new List<(ushort Actor,short Count)>();
            foreach(var peer in members)
            {
                var result=await peer.Context.Session.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Query,
                    LocalChannelInformationPackets.ServerGroup,(byte)peer.Channel));
                rows.Add((peer.Id,(short)((result.Outcome as LocalRaidOutcome)?.TicketCount??0)));
            }
            var body=EntryCosts(rows);
            foreach(var peer in members)await Notify(peer,585,body);
            return rows.Where(r=>r.Count==0).Select(r=>r.Actor).ToArray();
        }

        private async ValueTask<RouteResult> Start(Lobby team,Peer leader,ushort sequence,CancellationToken token)
        {
            async ValueTask<RouteResult> Reject(byte[] body)
            {
                await leader.Send(StartOpcode,body,sequence,1);return new("LocalRaidAdmissionUnavailable");
            }
            if(CanStartPhaseTwo(team.State,leader.Context.Session))
            {
                if(team.State.ValidOzma)foreach(var seat in team.Seats)seat.Clears=0;
                var online=team.Active;
                foreach(var p in online)PhaseStates.AddOrUpdate(p.Context.Session,new(team.State.Instance,true));
                await leader.Send(StartOpcode,StartAccepted(),sequence,1);
                await Publish(team);
                foreach(var p in online)
                {
                    await BoardAsync(p.Context,0,token,changed:true);
                    await Area(p);
                }
                return new("LocalRaidPhaseTwo");
            }
            if(team.State.Timer!=null||team.Active.Length!=team.Seats.Count)return await Reject(StartRejected());
            var members=team.Active;
            if(members.Length==1)
            {
                var result=await leader.Context.Session.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Start,
                    LocalChannelInformationPackets.ServerGroup,(byte)leader.Channel),token);
                if(result.Outcome is not LocalRaidOutcome {Status:"Starting",Next:{} started})
                {
                    var refused=await Reject(StartRejected());
                    await Explain(leader,(result.Outcome as LocalRaidOutcome)?.Refusal);
                    return refused;
                }
                team.State=started;
            }
            else
            {
                var missing=await Costs(team);
                if(missing.Length>0)
                {
                    var error=new PacketWriter().U8(0).U16(17).I32(missing.Length);
                    foreach(ushort id in missing)error.U32(id);
                    return await Reject(error.Bytes());
                }
                if(!await Admit(team,members,token))return await Reject(StartRejected());
            }
            foreach(var seat in team.Seats.Where(s=>s.Squad==0))
                seat.Squad=(byte)Enumerable.Range(1,team.Capacity/4).First(id=>team.Seats.Count(s=>s.Squad==id)<4);
            team.State=team.State with {TitleOpening=team.CaptureOfficers()};
            await Cancel(i=>i.Team==team);
            await Publish(team);
            await leader.Send(StartOpcode,StartAccepted(),sequence,1);
            foreach(var p in members)
            {
                await Notify(p,581,StartNotice());
                if(p.Channel==45)await Notify(p,FiendStateOpcode,FiendState(1));else await Notify(p,StateOpcode,StartingState());
            }
            return new("LocalRaidStarting");
        }

        // 各账号先在自己的命令队列验证并驻留。全员到齐才提交一次 SQLite 事务。
        private async Task<bool> Admit(Lobby team,Peer[] members,CancellationToken token)
        {
            var parks=members.Select(p=>new LocalRaidPark(team.Key,p.Id)).ToArray();
            var tasks=members.Select((p,i)=>p.Context.Session.SubmitAsync(parks[i])).ToArray();
            LocalRaidAdmission[]? paid=null;
            try
            {
                var inputs=new LocalRaidAdmission[members.Length];
                for(int i=0;i<parks.Length;i++)
                {
                    var ready=parks[i].Ready.Task;
                    if(await Task.WhenAny(ready,tasks[i]).WaitAsync(token)!=ready||await ready is not {} input)return false;
                    inputs[i]=input;
                }
                if(members.Any(p=>!p.Live))return false;
                paid=await store.AdmitRaidAsync(team.State,inputs,token);
                team.State=team.State with {Timer=LocalRaidTimer.Begin(time),PaidEntry=LocalRaid.Ticket(team.State)};
                return true;
            }
            catch(Exception e) when(e is InvalidDataException or LocalEntryPersistenceException or LocalEntryLeaseException)
            {return false;}
            finally
            {
                for(int i=0;i<parks.Length;i++)parks[i].Release.TrySetResult(paid==null?null:(paid[i],team.State));
                try{await Task.WhenAll(tasks);}
                catch(OperationCanceledException) when(members.Any(p=>!p.Live)){}
            }
        }

        private static async ValueTask<long> ApplyPending(Seat seat)
        {
            long mail=0;
            while(seat.Online is {Live:true} p&&seat.Pending.Count>0)
            {
                try
                {
                    var result=await p.Context.Session.SubmitAsync(seat.Pending[0]);
                    if(result.Outcome is not LocalRaidOutcome {Status:"Credited"} credit)break;
                    seat.Pending.RemoveAt(0);
                    if(credit.SharedMail!=0)mail=credit.SharedMail;
                }
                catch(Exception error) when(error is OperationCanceledException or ObjectDisposedException
                    or System.Threading.Channels.ChannelClosedException or LocalEntryLeaseException or LocalEntryPersistenceException)
                {
                    // 保留未入账的回执，不能让离线成员的会话中断通关者。
                    break;
                }
            }
            return mail;
        }

        public async ValueTask Synchronize(Peer winner,Lobby team,LocalRaidState raid,LocalDungeonState? run)
        {
            await gate.WaitAsync();
            try
            {
                if(winner.Team!=team||!winner.Live||winner.Context.Session.Snapshot.Get<LocalRaidState>()!=raid)return;
                if(raid.Key==0)
                {
                    await Cancel(i=>i.From==winner||i.To==winner);
                    winner.Team=null;team.Seats.RemoveAll(s=>s.Online==winner);
                    await Retain(team,winner);return;
                }
                if(team.State.Instance!=raid.Instance)return;
                if(raid.LastRun==team.State.LastRun)
                {
                    // 入场占用援军，不等击杀才保存。撤退或断线续团不能退回这次遭遇。
                    if(raid.Classic?.Towers is {} towers&&towers.Owner==winner.Id
                        &&towers.Encounters>(team.State.Classic?.Towers?.Encounters??0))
                    {
                        team.State=team.State with {Timer=raid.Timer,Classic=raid.Classic};
                        await Persist(team);
                        return;
                    }
                    if(raid.Timer is {} timer&&timer.Reported>(team.State.Timer?.Reported??-1))
                    {
                        bool opened=timer.Running&&team.State.Timer is {Running:false};
                        team.State=team.State with {Timer=timer,Classic=raid.Classic};
                        if(opened&&raid.ValidClassic)await Persist(team);
                    }
                    return;
                }
                if(run is not {DungeonCleared:true,Definition:{} map}||run.RunId!=raid.LastRun
                    ||run.CharacterId!=winner.Id||winner.Context.Session.Snapshot.Get<LocalAssetsSnapshot>() is not {} assets
                    ||!assets.Receipts.ContainsKey(LocalRaid.ClearKey(run)))return;
                var previous=team.State;
                bool reward=raid.Finished||previous.Siroco?.Phase!=raid.Siroco?.Phase||previous.Guide.Phase!=raid.Guide.Phase;
                LocalRaidRewards? grant=reward?map.SirocoRewards??map.OzmaRewards:null;
                int elapsed=previous.Timer!.Elapsed(time);
                // 首次入场时各会话先完成扣票，正式分队随后才发布。目录保存开团名册供续团复核。
                team.State=raid with {TitleOpening=previous.TitleOpening};
                if(raid.ValidOzma)
                    foreach(var seat in team.Seats)
                        if(seat.Online is {Live:true} member&&member.Context.Session.Snapshot.Get<LocalDungeonState>()?.RunId==run.RunId
                            &&seat.Clears<byte.MaxValue)seat.Clears++;
                await Positions(team,cleared:winner);
                var screens=new List<(Peer Member,long Mail)>();
                foreach(var seat in team.Seats.Where(s=>s.Online!=winner))
                {
                    seat.Pending.Add(new(raid,map.Id,winner.Id,seat.Actor.Actor,grant,time.GetUtcNow(),elapsed,map.ClassicReward));
                    if(seat.Online is {Live:true} p&&await ApplyPending(seat) is >0 and var mail)screens.Add((p,mail));
                }
                await Publish(team);
                if(reward&&raid.ValidOzma)
                {
                    foreach(var p in team.Active)
                    {
                        var current=p.Context.Session.Snapshot;
                        if(current.Get<LocalRaidState>()?.LastRun!=raid.LastRun
                            ||current.Get<LocalDungeonState>() is not {Gate:LocalOzmaGuide.Gate,
                                Phase:LocalDungeonPhase.Ready or LocalDungeonPhase.Loading} active)continue;
                        var back=await p.Context.Session.SubmitAsync(new LocalDungeonReturnCommand {OzmaStageRun=active.RunId});
                        if(back.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)continue;
                        if(World!=null)await World.DetachReturningMemberAsync(p.Context.Session,CancellationToken.None);
                        await LocalRevivalModule.SendAsync(town,p.Context,0,42,CancellationToken.None);
                    }
                    await Positions(team);
                }
                foreach(var (p,mail) in screens)
                {
                    var snapshot=p.Context.Session.Snapshot;
                    if(raid.Classic is {Prey:false,Finished:true}&&snapshot.Get<LocalAccountSnapshot>() is {} account
                        &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
                        &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true)
                        await Area(p);
                    if(raid.Classic is not {Prey:true})
                        await LocalRaidCardsModule.StageAsync(p.Context,0,mail,CancellationToken.None);
                    else if(raid.Finished)await LocalRaidTrophyModule.RefreshAsync(p.Context,0,CancellationToken.None);
                    if(raid.Classic!=null&&snapshot.Get<LocalAccountSnapshot>() is {} recipient)
                        await LocalCommerceModule.ProjectMailAlarmAsync(p.Context,0,recipient,CancellationToken.None);
                }
                if(raid.ValidOzma&&!reward)
                    foreach(var p in team.Active.Where(p=>p!=winner))
                        await BoardAsync(p.Context,0,CancellationToken.None,changed:true);
            }
            finally{gate.Release();}
        }
    }
}
