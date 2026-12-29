using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public static class LocalMockBattleDungeonModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,PvfResourceProvider resources,LocalPartyWorld? parties=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,
                Opcode:15 or 16 or 37 or 39 or 40 or 41 or 42 or 43 or 45 or 46 or 69 or 70 or 71 or 72 or 117 or 132}
                ?new(route.Key,new Handler(route.Value,resources,parties)):route;
    }

    private sealed class Handler(IFrameHandler inner,PvfResourceProvider resources,LocalPartyWorld? parties) : IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            var entry=packet.Opcode==16?RequestParser.Enter(packet.Body):null;
            var world=packet.Opcode==15
                ?MonsterMockBattleCN.FindWorldByDungeon(LocalDungeonPackets.ReadSelector(packet.Body))
                :entry==null?null:MonsterMockBattleCN.FindWorldByDungeon(entry.Dungeon);
            if(world==null&&session.Snapshot.Get<LocalDungeonState>()?.MockBattle==null)
                return await inner.HandleAsync(packet,context,token);

            var gate=LocalRevivalModule.ProjectionGate(session);
            await gate.WaitAsync(token);
            try
            {
                var snapshot=session.Snapshot;
                var scene=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
                if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor} account
                    ||!LocalEntryRules.Owns(account,session.Id))
                    return new("LocalMockBattleIgnored","No active town lease");
                if(entry!=null||packet.Opcode==15&&world!=null)
                {
                    if(world==null||scene.Current(account)||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
                        ||snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
                        ||parties!=null&&await parties.InPartyAsync(session,token))
                        return await RejectEntry("单人活动只能从城镇进入。");
                    if(!LocalFestivalCalendar.Active(MonsterMockBattleCN.Event))
                        return await RejectEntry("阿拉德谋略战活动未开放。");
                    if(!Available(resources,world))
                        return await RejectEntry("未安装阿拉德谋略战第二季地图索引，无法载入战斗。");
                    if(entry==null)
                    {
                        // C15 from the event window prepares the loader without a town gate.
                        // Keep the session idle until C16 validates and commits the fight.
                        await Send(1,15,[1,1,0]);
                        await Send(0,27,LocalDungeonPackets.SelectorPreparation47());
                        return new("LocalMockBattleSelector",$"dungeon={world.DungeonId}");
                    }
                    var effect=await session.SubmitAsync(new LocalMockBattleEnter(world,unchecked((int)(entry.NativeExtension??0))),token);
                    if(effect.Outcome is not LocalMockBattleOutcome {Accepted:true,Run:{} started}
                        ||session.Snapshot.Get<LocalDungeonState>() is not {MockBattle:{} admitted} active
                        ||!ReferenceEquals(started,admitted))
                        return await RejectEntry("请确认活动开放、阵容、关卡进度及剩余活力。");
                    var pending=new LocalDungeonOutcome(LocalDungeonStatus.EntryStarted,account,active,true);
                    await LocalDungeonFlow.SendEntryAsync(pending,context,packet.Sequence,true,token);
                    return new("LocalMockBattleEntered",$"dungeon={world.DungeonId}, map={world.MapId}");
                }
                if(scene.MockBattle is not {} run||!scene.Current(account)||run.Character!=actor.Id
                    ||run.World.DungeonId!=scene.Definition?.Id||run.World.MapId!=scene.Room?.MapId)
                    return new("LocalMockBattleIgnored","Stale run");
                switch(packet.Opcode)
                {
                    case 37:
                        LocalDungeonPackets.ReadLoaded(packet.Body);
                        var loaded=await session.SubmitAsync(new LocalDungeonLoadedCommand(),token);
                        if(loaded.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.Loaded or LocalDungeonStatus.LoadReplay})
                            return new("LocalMockBattleRejected","No room to load");
                        await Send(1,37,LocalEntryPackets.Ack());
                        await Send(0,30,new byte[5]);
                        await Send(0,3,LocalDungeonPackets.State(actor.Id));
                        return new("LocalMockBattleLoaded");
                    case 39 when scene.Phase==LocalDungeonPhase.Ready:
                        uint victim=LocalDungeonPackets.ReadDeathReport(packet.Body).ActorKey;
                        if(!run.PlayerActorIds.Contains(victim)&&!run.EnemyActorIds.Contains(victim))
                            return new("LocalMockBattleIgnored","Unknown actor");
                        if(NativeGameCodec.Enabled)await Send(1,39,[1,0,0,0,0,0,0,0]);
                        await Send(0,38,LocalDungeonDropPackets.DeathNotice((ushort)victim,[],actor.Id));
                        if(!run.Settled&&run.Down(victim) is {} won)
                        {
                            if(!await Settle(run,won))return new("LocalMockBattleSettlementRejected");
                            if(won)await Send(0,31,LocalDungeonSettlementPackets.Entry());
                        }
                        return new("LocalMockBattleDeath",$"actor={victim}");
                    case 46 when scene.Phase==LocalDungeonPhase.Ready:
                        if(!run.Settled)
                        {
                            if(run.ClientResult(packet.Body) is not {} result)return new("LocalMockBattleUnconfirmed");
                            if(!await Settle(run,result))return new("LocalMockBattleSettlementRejected");
                        }
                        if(!run.Won||run.ResultNotiSent)return new("LocalMockBattleIgnored");
                        uint elapsed=(uint)Math.Clamp((DateTimeOffset.UtcNow-run.EnteredAt).TotalMilliseconds,1000,600_000);
                        await Send(0,34,LocalDungeonSettlementPackets.PlayResult(actor.Id,elapsed,0));
                        await Send(0,35,LocalDungeonSettlementPackets.ClearResultWithoutCards());
                        run.ResultNotiSent=true;
                        return new("LocalMockBattleResult");
                    case 42:
                    case 72:
                        LocalDungeonSettlementExit? exit=null;
                        if(packet.Opcode==42)LocalEntryPackets.ReadEmptyRequest(packet.Body);
                        else
                        {
                            exit=LocalDungeonSettlementPackets.ReadExit(packet.Body,NativeGameCodec.Enabled);
                            if(exit.Action==2)
                            {
                                await Send(1,72,[1,exit.Action,exit.Option]);
                                return new("LocalMockBattleExitPreview");
                            }
                        }
                        if(!run.Settled&&!await Settle(run,false))
                            return new("LocalMockBattleSettlementRejected");
                        var returned=await session.SubmitAsync(new LocalDungeonReturnCommand(),token);
                        if(returned.Outcome is not LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
                            return new("LocalMockBattleReturnRejected");
                        if(exit!=null)await Send(1,72,[1,exit.Action,exit.Option]);
                        await LocalRevivalModule.SendAsync(town,context,packet.Sequence,packet.Opcode,token);
                        // FreshRoot: C72 commits through the same C42 exit as a retreat.
                        await Send(0,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(town.Account.Selected!),full:true));
                        await Send(1,42,LocalEntryPackets.Ack());
                        await Send(0,13,LocalAssetsModule.CommonInventoryPacket(town.Assets!));
                        if((await session.SubmitAsync(new LocalMockBattleQuery(),token)).Outcome
                            is LocalMockBattleOutcome {Accepted:true,Book:{} lobby})
                            await Send(0,1812,MonsterMockBattleCN.BuildNoti1812(lobby,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                        return new("LocalMockBattleReturned");
                    default:
                        // No adjacent rooms, drops, character deaths, or normal dungeon cards.
                        return new("LocalMockBattleIgnored");
                }
            }
            finally{gate.Release();}

            async ValueTask<bool> Settle(MonsterMockBattleCN.Run battle,bool won)
            {
                var result=await session.SubmitAsync(new LocalMockBattleSettle(battle,won),token);
                if(result.Outcome is not LocalMockBattleOutcome {Accepted:true,Book:{} book} updated)return false;
                battle.Won=won;
                battle.Settled=true;
                if(updated.Assets is {} assets)
                {
                    await Send(0,13,LocalAssetsModule.BagPacket(assets));
                    await Send(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
                }
                // Exiting sends the final book with the lobby, after S42.
                if(packet.Opcode is 39 or 46)
                    await Send(0,1812,MonsterMockBattleCN.BuildNoti1812(book,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                return true;
            }
            async ValueTask<RouteResult> RejectEntry(string message)
            {
                await Send(1,packet.Opcode,packet.Opcode==15?LocalEntryPackets.Failure(4):LocalDungeonPackets.EntryRejected());
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message));
                return new("LocalMockBattleEntryRejected",message);
            }
            ValueTask Send(byte type,ushort opcode,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,type,opcode,packet.Sequence,body),token);
        }
    }

    // The base archive contains the map files but lacks their list/map.lst rows.
    // Sending N29 for such a map makes the client dereference a missing MapScript.
    public static bool Available(PvfResourceProvider resources,MonsterMockBattleCN.WorldDef world)
    {
        const int budget=1024*1024;
        if(!resources.ReadIndex("map",budget).Entries.TryGetValue(world.MapId,out var map)
            ||!map.Contains("201029_monstermockbattle_season2/",StringComparison.OrdinalIgnoreCase)
            ||!resources.ReadIndex("dungeon",budget).Entries.TryGetValue(world.DungeonId,out var dungeon))
            return false;
        var dgn=resources.ReadText(dungeon,budget);
        if(!dgn.Contains($"`map` 0 0 {world.MapId}",StringComparison.Ordinal))return false;
        // Seven original MAPs name a different dungeon in their editor metadata.
        // The route is defined by the DGN. The MAP owns the actual enemy order.
        var script=resources.ReadText(map,budget);
        int start=script.IndexOf("[monster]",StringComparison.Ordinal);
        if(start<0)return !MonsterMockBattleCN.MapMonsters.ContainsKey(world.MapId);
        int end=script.IndexOf("[/monster]",start,StringComparison.Ordinal);
        if(end<0||!MonsterMockBattleCN.MapMonsters.TryGetValue(world.MapId,out var actors))return false;
        string[] tokens=script[(start+"[monster]".Length)..end].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length!=actors.Length*10)return false;
        for(int i=0;i<actors.Length;i++)
            if(!uint.TryParse(tokens[i*10],out uint id)||id!=actors[i])return false;
        return true;
    }
}
