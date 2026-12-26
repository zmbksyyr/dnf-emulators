using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// 由 LocalRevivalModule 的串行投影门保护。客户端仅首波会请求 C258，后续由连接时钟推进。
public static class LocalAltarModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalQuestCatalog quests)
    {
        foreach(var pair in inner)
            yield return pair.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:16 or 37 or 39 or 46 or 72 or 117 or 120}
                ?new(pair.Key,new Handler(pair.Value,quests)):pair;
        foreach(ushort op in new ushort[]{255,258,317})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>
            {
                if(op==255?(body.Length<3||body.Length!=1+2*body[0]):body.Length!=(op==317?1:0))
                    throw new ProtocolException("Altar command length");
            }));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null,quests));
        }
    }

    private static ValueTask Send(RouteContext ctx,ushort op,byte[] body,CancellationToken ct,ushort seq=0,byte cls=0)=>
        ctx.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,seq,body),ct);

    private static ValueTask Interval(RouteContext ctx,LocalDungeonState run,CancellationToken ct)
    {
        var stage=run.Altar!;
        uint delay=run.Definition!.Id==11007&&stage.Choose?5000u:3000u;
        return Send(ctx,215,new PacketWriter(5).U8((byte)(stage.Completed+1)).U32(delay).Bytes(),ct);
    }

    internal static byte[] Spawn(LocalDungeonState run)
    {
        var room=run.Room!;
        var stage=run.Altar!;
        ushort first=LocalDungeonNavigation.ActorBase(run);
        var alive=Enumerable.Range(0,room.Monsters.Length).Where(i=>LocalAltarRules.Active(stage,room.AltarSpawns[i])).ToArray();
        var body=new PacketWriter(4+alive.Length*17).U16((ushort)alive.Length);
        foreach(int i in alive)
        {
            var m=room.Monsters[i];var spawn=room.AltarSpawns[i];
            body.U8(spawn.Index).U16((ushort)(first+i)).U32(m.Code).U8(m.Type).U8(m.Level)
                .U16(spawn.Delay).U16(spawn.X).U16(spawn.Y).U16(spawn.Z);
        }
        return body.U16(0).Bytes();
    }

    private static async ValueTask Return(RouteContext ctx,Guid runId,CancellationToken ct)
    {
        var effect=await ctx.Session.SubmitAsync(new LocalDungeonReturnCommand {AltarRun=runId},ct);
        if(effect.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} result)
            await LocalRevivalModule.SendAsync(result,ctx,0,42,ct);
    }

    internal static async ValueTask PulseAsync(RouteContext ctx,LocalDungeonState run,CancellationToken ct,byte choice=0,ushort seq=0)
    {
        if(run.Altar is not {} old)return;
        if(old.Phase==LocalAltarPhase.Returning){await Return(ctx,run.RunId,ct);return;}
        var effect=await ctx.Session.SubmitAsync(new LocalAltarCommand(run.RunId,old,DateTimeOffset.UtcNow,choice),ct);
        if(effect.Outcome is not LocalDungeonOutcome {Apply:true,Run.Altar:{} stage} updated)return;
        byte round=(byte)stage.Completed;
        switch(stage.Phase)
        {
            case LocalAltarPhase.Fighting:
                if(choice!=0)await Send(ctx,317,[1,choice],ct,seq,1);
                await Send(ctx,214,new PacketWriter(10).U8(1).U8((byte)(round+1)).U32(0).U32(0).Bytes(),ct);
                await Send(ctx,210,Spawn(updated.Run),ct);
                break;
            case LocalAltarPhase.Ranking:
                uint best=LocalAltarRules.BestTime(ctx.Session.Snapshot.Get<LocalAssetsSnapshot>()!,run.Definition!.Id);
                await Send(ctx,208,new PacketWriter(24).U32(run.ClearElapsedMilliseconds).U32(round)
                    .U32(best).U32(round).U32(round).U32(0).Bytes(),ct);
                break;
            case LocalAltarPhase.Reward:
                // 本版物品已在各波死亡时落地，四名玩家的额外结算奖励均为空；不发普通翻牌或 N261。
                await Send(ctx,209,[round,round,0,0,0,0],ct);
                break;
            case LocalAltarPhase.Returning:
                await Send(ctx,37,LocalActorProjection.Experience(ctx,updated.Account.Selected!),ct);
                break;
        }
    }

    private sealed class Handler(IFrameHandler? inner,ILocalQuestCatalog quests):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var run=session.Snapshot.Get<LocalDungeonState>();
            ushort op=packet.Opcode,seq=packet.Sequence;
            var body=packet.Body;
            if(run?.Altar is not {} stage||op is 16 or 37 or 120)
            {
                if(inner is null)return new("AltarInactive");
                var result=await inner.HandleAsync(packet,context,token);
                var snapshot=session.Snapshot;
                if(op==37&&result.Outcome=="LocalDungeonLoaded"&&snapshot.Get<LocalDungeonState>() is {Altar.Phase:LocalAltarPhase.Interval} loaded)
                    await Interval(context,loaded,token);
                if((result.Outcome=="LocalEntryTownReady"||op==16&&snapshot.Get<LocalDungeonState>()?.Altar!=null)
                    &&snapshot.Get<LocalAccountSnapshot>() is {Selected:{} role} account
                    &&snapshot.Get<LocalAssetsSnapshot>() is {} assets&&assets.Current(account))
                    foreach(uint id in new uint[]{11006,11007})
                        if(LocalValleyTowerRules.Allowed(role,id))
                        {
                            byte left=(byte)LocalAltarRules.Remaining(assets,id,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow));
                            await Send(context,537,LocalEvildomWarPackets.Remaining(id,left,255),token);
                        }
                return result;
            }

            switch(op)
            {
                case 258:
                case 317:
                    if(op==317&&(stage.Phase!=LocalAltarPhase.Interval||!stage.Choose||run.Definition!.Id!=11007
                        ||body.Length!=1||body[0] is not (1 or 2)))
                    {await Send(context,317,LocalEntryPackets.Failure(20),token,seq,1);return new("AltarChoiceRejected");}
                    if(stage.Phase==LocalAltarPhase.Interval&&(op==317||body.Length==0))
                        await PulseAsync(context,run,token,op==317?body[0]:(byte)0,seq);
                    break;
                case 39:
                case 255:
                    if(op==255&&(body.Length<3||body.Length!=1+body[0]*2))return new("AltarBatchRejected");
                    int first=LocalDungeonNavigation.ActorBase(run);
                    int n=op==255?body[0]:1;
                    for(int i=0;i<n;i++)
                    {
                        uint key=op==39?LocalDungeonPackets.ReadDeathReport(body).ActorKey:
                            BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1+2*i));
                        if(key>ushort.MaxValue)continue;
                        ushort actor=(ushort)key;
                        int index=actor-first;
                        if(index<0||index>=run.Room!.AltarSpawns.Length||!LocalAltarRules.Active(stage,run.Room.AltarSpawns[index])
                            ||session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(actor))
                        {
                            await Send(context,38,LocalDungeonDropPackets.DeathNotice(actor,[],run.CharacterId),token);
                            continue;
                        }
                        if(op==39)await inner!.HandleAsync(packet,context,token);
                        else
                        {
                            // C255 是本轮死亡 actor 列表，不提供怪物模板。共用 C39 的击杀、任务和掉落事务。
                            var report=new PacketWriter(74).U32(actor).U16(run.CharacterId).Raw(new byte[68]).Bytes();
                            var result=await session.SubmitAsync(new LocalDungeonDeathCommand(actor,run.CharacterId,[..report]),token);
                            if(result.Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted} killed)
                                await LocalDungeonCombatModule.ProjectDeathAsync(killed,quests,context,seq,token);
                        }
                    }
                    if(session.Snapshot.Get<LocalDungeonState>() is {Altar:{} next} current&&next!=stage)
                    {
                        if(next.Phase==LocalAltarPhase.Interval)await Interval(context,current,token);

                    }
                    break;
                case 46 when stage.Phase==LocalAltarPhase.Cleared:
                    _=LocalDungeonSettlementPackets.ReadPlayResult(body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                    await PulseAsync(context,run,token);
                    break;
                case 72 when run.DungeonCleared:
                    var exit=LocalDungeonSettlementPackets.ReadExit(body,Serve100.Protocol.Native.NativeGameCodec.Enabled);
                    if(exit.Action==1&&exit.Option is 1 or 2)await Return(context,run.RunId,token);
                    break;
            }
            return new("LocalAltar"+op);
        }
    }
}
