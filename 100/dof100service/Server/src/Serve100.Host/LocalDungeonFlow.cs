using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalDungeonFlow
{
    public static async ValueTask<RouteResult> SendAsync(WirePacket packet,LocalDungeonOutcome outcome,RouteContext context,CancellationToken token)
    {
        var selected=outcome.Account.Selected ?? throw new ProtocolException("Dungeon result has no character");
        var actor=LocalEntryModule.View(selected);
        await context.RecordResultAsync("LocalDungeon"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,outcome.Rejection,outcome.Run.Phase,outcome.Run.Gate,Character=selected.Id,Dungeon=outcome.Run.Definition?.Id,
            Map=outcome.Run.Scene?.MapId,outcome.Run.InCinematicLayer,outcome.Run.TransitionMode,
            Monsters=(outcome.Run.Room??outcome.Run.Definition?.Start)?.Monsters.Length,UI="NOT_OBSERVED"}));
        if(outcome.Result==LocalDungeonStatus.Rejected)
        {
            if(packet.Opcode==16)await Reply(16,outcome.Rejection==LocalDungeonRejection.FatigueUnavailable
                ?LocalDungeonPackets.EntryFatigueRejected():LocalDungeonPackets.EntryRejected());
            else if(packet.Opcode==15)await Reply(15,LocalEntryPackets.Failure(4));
            else if(packet.Opcode==45)await Reply(45,[0,4,0]);
            else throw new ProtocolException("Loading completion rejected: "+outcome.Reason);
            return new("LocalDungeonRejected",outcome.Reason);
        }
        switch(outcome.Result)
        {
            case LocalDungeonStatus.SelectorAcknowledged:
                await Reply(15,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.SelectorOpened:
                await Reply(15,LocalEntryPackets.Ack());
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                await Notice(5,LocalDungeonPackets.Permissions(outcome.Run.Permissions));
                await Notice(27,LocalDungeonPackets.SelectorPreparation47());break;
            case LocalDungeonStatus.EntryStarted:
                var definition=outcome.Run.Definition!;
                var room=definition.Start;
                var run=new LocalDungeonWireRun(definition.Id,definition.MazeIndex,definition.BossX,definition.BossY,
                    room.X,room.Y,room.MapId,outcome.Run.Seed,room.Monsters.Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type){AiScriptIndex=m.AiScriptIndex}).ToArray(),LocalDungeonNavigation.ActorBase(outcome.Run))
                    {Companions=room.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),Difficulty=definition.Difficulty};
                await Notice(9,LocalEntryPackets.ActorDisplayRemove(actor));
                await Reply(16,LocalDungeonPackets.EntryAccepted(actor.Id));
                await Notice(5,LocalDungeonPackets.Permissions([definition.Id]));
                await Notice(2,LocalEntryPackets.Mode0(actor));
                await Notice(2,LocalEntryPackets.Mode1(actor));
                if(definition.Tournament is not null)
                {
                    await Notice(372,LocalTournamentModule.Information(outcome.Run));
                    await Notice(373,LocalTournamentPackets.Map(definition.Tournament.ArenaMapId,outcome.Run.Seed));
                }
                else
                {
                    await Notice(28,LocalDungeonPackets.Info(run));
                    await Notice(29,LocalDungeonPackets.Start(run));
                }
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                await Notice(2,LocalEntryPackets.Mode1(actor,full:true));
                await Notice(9,LocalEntryPackets.ActorDisplayAdd(actor));
                await Notice(120,LocalEntryPackets.TownScene());break;
            case LocalDungeonStatus.RoomStarted:
                var next=outcome.Run.Scene!;var dungeon=outcome.Run.Definition!;
                await Reply(45,LocalEntryPackets.Ack());
                await Notice(29,LocalDungeonPackets.Start(new(dungeon.Id,dungeon.MazeIndex,dungeon.BossX,dungeon.BossY,next.X,next.Y,next.MapId,outcome.Run.Seed,
                    next.Monsters.Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type){AiScriptIndex=m.AiScriptIndex}).ToArray(),LocalDungeonNavigation.SceneActorBase(outcome.Run),outcome.Run.CreateCurrentRoom)
                    {Companions=next.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray(),TransitionMode=outcome.Run.TransitionMode}));
                await Notice(36,LocalEntryPackets.Fatigue(actor));break;
            case LocalDungeonStatus.RoomReplay:await Reply(45,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.Loaded:
                await Reply(37,LocalEntryPackets.Ack());
                await Notice(37,LocalDungeonPackets.Loaded(actor.Level,actor.Experience,selected.Gameplay.Progression.Sp,selected.Gameplay.Progression.Tp));
                await Notice(30,new byte[5]);
                await Notice(120,LocalEntryPackets.TownScene());
                await Notice(36,LocalEntryPackets.Fatigue(actor));
                await Notice(3,LocalDungeonPackets.State(actor.Id));break;
            case LocalDungeonStatus.EntryReplay:await Reply(16,LocalDungeonPackets.EntryAccepted(actor.Id));break;
            case LocalDungeonStatus.LoadReplay:await Reply(37,LocalEntryPackets.Ack());break;
            case LocalDungeonStatus.Sync:
                await Reply(packet.Opcode,packet.Opcode==143?LocalEntryPackets.BootstrapAccepted():LocalEntryPackets.SyncAccepted());break;
        }
        if(outcome.Result is LocalDungeonStatus.Loaded or LocalDungeonStatus.LoadReplay)
            foreach(var apc in LocalGmApcRules.Followers(outcome.Run))
                await Notice(0x7F42,LocalGmPackets.Apc(apc.Actor,apc.Code,apc.Level,(byte)apc.Faction,outcome.Run.Room!.X,outcome.Run.Room.Y));
        return new("LocalDungeon"+outcome.Result);
        ValueTask Reply(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,op,packet.Sequence,body),token);
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
    }
}
