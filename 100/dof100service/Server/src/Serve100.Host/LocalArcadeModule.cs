using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalArcadeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,LocalDuelLobby? lobby=null,LocalPartyWorld? world=null)
    {
        BodyProbes.Register(LocalArcadePackets.RoundOpcode,new ParseBodyProbe(body=>LocalArcadePackets.ReadRound(body)));
        foreach(var route in inner)yield return route;
        var handler=new Handler(lobby,world);
        foreach(ushort opcode in new ushort[]{50,51,52,53,54,55,56,57,58,59,943,LocalArcadePackets.RoundOpcode})
        {
            if(opcode!=LocalArcadePackets.RoundOpcode&&opcode!=943)
            {
                if(world==null&&opcode is not (50 or 52))continue;
                BodyProbes.Register(opcode,handler);
            }
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
        }
    }
    private sealed class Handler(LocalDuelLobby? lobby,LocalPartyWorld? world):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Opcode==943||LocalFreeDuelPackets.Valid(packet.Opcode,packet.Body);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(world!=null&&packet.Opcode is >=50 and <=59)
            {
                if(context.ChannelId==LocalChannelCatalog.FreeDuelId&&LocalDuelLobby.InLobby(context.Session))
                {
                    var check=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
                    if(check.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat})
                        throw new ProtocolException("Free duel from retired owner");
                    if(await world.DuelAsync(context.Session,packet.Opcode,packet.Body,packet.Sequence,token))
                        return new("LocalFreeDuel",$"opcode={packet.Opcode}");
                }
                if(packet.Opcode is not (50 or 52)||packet.Opcode==50&&(!Accepts(packet)||LocalFreeDuelPackets.Create(packet.Body) is not {Preset:0,Password.Length:0}))
                {
                    if(packet.Opcode is 50 or 51 or 53)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,new PacketWriter(3).U8(0).U16(19).Bytes()),token);
                    return new("LocalFreeDuelUnavailable");
                }
            }
            SessionCommand command;
            switch(packet.Opcode)
            {
                // FreshRoot GameServer.DuelPractice：练习与 AI 场景重建本机角色后只补一次 N19，无 ACK943。
                case 943:
                    if(context.Session.Snapshot.Get<LocalArcadeState>() is not {Closed:false,SkillsPending:true})
                        return new("LocalArcadeNoPendingSkills");
                    command=new LocalArcadeReadyCommand();break;
                case LocalArcadePackets.CreateOpcode:
                    var create=LocalArcadePackets.ReadCreate(packet.Body);
                    command=new LocalArcadeCreateCommand(create.Kind==1?(byte)0:create.Difficulty==0?byte.MaxValue:(byte)(create.Difficulty-1),
                        create.Supported,packet.Body.ToImmutableArray()){Kind=create.Kind};break;
                case LocalArcadePackets.SeatOpcode:
                    var seat=LocalArcadePackets.ReadSeat(packet.Body);command=new LocalArcadeLeaveCommand(seat.Seat,seat.State);break;
                case LocalArcadePackets.RoundOpcode:
                    var report=LocalArcadePackets.ReadRound(packet.Body);
                    command=new LocalArcadeRoundCommand(report.Phase,report.Opponent,report.TotalRounds,report.Round,report.Elapsed,
                        report.Opaque,report.Won,report.AttackMetric,report.Metric);break;
                default:throw new ProtocolException("Unregistered Arcade request");
            }
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalArcadeOutcome??throw new ProtocolException("Arcade owner returned an unexpected result");
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>();
            if(packet.Opcode==LocalArcadePackets.CreateOpcode)
                packets.Add((1,packet.Opcode,outcome.Result is LocalArcadeStatus.Created or LocalArcadeStatus.CreateReplay
                    ?LocalArcadePackets.Created():LocalArcadePackets.Rejected()));
            if(outcome.Result==LocalArcadeStatus.Created)
            {
                var run=outcome.Run!;
                packets.Add((0,LocalArcadePackets.RoomsOpcode,LocalArcadePackets.Room(run.RoomId,run.CharacterId,run.Map,run.Mode)));
                // Replace current room first; the native delete path does not
                // clear a current-room pointer and must never run before this.
                if(outcome.ReplacedRoom is {} previous)
                    packets.Add((0,LocalArcadePackets.RoomChangedOpcode,LocalArcadePackets.RemoveRoom(previous.RoomId,previous.Map,previous.Mode)));
            }
            else if(outcome.Result is LocalArcadeStatus.Left or LocalArcadeStatus.LeaveReplay)
            {
                var run=outcome.Run!;
                // Reset the native finished-battle state before dropping its
                // room/seat. N43 alone leaves state6 and a freed result cache.
                if(outcome.Result==LocalArcadeStatus.Left)
                    packets.Add((0,LocalArcadePackets.RoomChangedOpcode,LocalArcadePackets.ReturnToWait(run.RoomId,run.Map,run.Mode)));
                packets.Add((0,LocalArcadePackets.SeatsChangedOpcode,LocalArcadePackets.Leave(run.RoomId,run.Mode)));
                packets.Add((0,LocalArcadePackets.RoomChangedOpcode,LocalArcadePackets.RemoveRoom(run.RoomId,run.Map,run.Mode)));
                // WAIT is still a PvP room scene. Return to the admitted channel
                // position explicitly after the room has been detached.
                var position=outcome.ReturnPosition??throw new ProtocolException("Arcade lobby return position is absent");
                var actor=LocalEntryModule.View(outcome.Account.Selected!) with
                {Town=checked((byte)position.Town),Area=checked((byte)position.Area),X=position.X,Y=position.Y,
                    Direction=position.Direction,AreaState=0};
                packets.Add((0,LocalEntryPackets.AreaOpcode,LocalEntryPackets.Area(actor)));
                packets.Add((0,LocalEntryPackets.TownOpcode,LocalEntryPackets.Town(actor)));
            }
            if(outcome.Result==LocalArcadeStatus.Completed&&!outcome.ActiveQuests.IsEmpty)
                packets.Add((0,561,LocalQuestsPackets.Active(outcome.ActiveQuests.Select(q=>new LocalActiveQuestWire(q.Id,q.Remaining)).ToArray())));
            // C1279 and C52 have no confirmed ACK consumer. Their state changes
            // are in this owner; only the native room notifications drive leave.
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            if(world!=null&&outcome.Result==LocalArcadeStatus.Created)await world.DuelSceneAsync(context.Session,false,token);
            if(lobby!=null&&outcome.Result==LocalArcadeStatus.Created)await lobby.RefreshAsync(context,packet.Sequence,token);
            if(outcome.Result is LocalArcadeStatus.Created or LocalArcadeStatus.SceneReady
                &&outcome.Account.Selected is {Gameplay.DuelSkills:not null} entering)
                await LocalSkillsModule.ProjectAsync(context,packet.Sequence,entering,token);
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(outcome.Result==LocalArcadeStatus.Left&&outcome.Account.Selected is {Gameplay.DuelSkills:not null} leaving)
                await LocalSkillsModule.ProjectAsync(context,packet.Sequence,leaving,token);
            if(world!=null&&outcome.Result==LocalArcadeStatus.Left)await world.DuelSceneAsync(context.Session,true,token);
            if(lobby!=null&&outcome.Result==LocalArcadeStatus.Left)await lobby.RefreshAsync(context,packet.Sequence,token);
            await context.RecordResultAsync("LocalArcade"+outcome.Result,
                $"room={outcome.Run?.RoomId}; completed={outcome.Run?.CompletedRounds}; reason={outcome.Reason}; UI=NOT_OBSERVED");
            return new("LocalArcade"+outcome.Result,outcome.Reason);
        }
    }
}
