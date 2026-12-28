using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private static async ValueTask SendFiendPlanetAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonState>() is not {Gate:LocalClassicRaidRun.FiendGate,Phase:LocalDungeonPhase.Ready,
            DungeonCleared:false,FiendPlanet:{} planet,Room:{} room}||!LocalFiendPlanet.InRoom(planet.Dungeon,room.MapId)
            ||snapshot.Get<LocalRaidState>() is not {ValidClassic:true,Classic:{Prey:false,Single:false} raid,Timer.Running:true})return;
        bool otherCleared=raid.Cleared.Contains(planet.Black?291100339u:291100364u);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,FiendSymbolsOpcode,sequence,
            FiendPlanetSymbols(planet.Black,planet.Mode,planet.Hp,otherCleared)),token);
    }

    internal static async ValueTask<bool> FinishFiendDeathAsync(RouteContext context,LocalDungeonState run,
        LocalDungeonBossConfirmationCommand? confirmation,ILocalQuestCatalog quests,ushort sequence,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalFiendDrainCommand(run.RunId,confirmation),token);
        if(effect.Outcome is not LocalDungeonCombatOutcome kill)return false;
        await context.RecordResultAsync("LocalFiendDeath"+kill.Result,
            $"run={run.RunId} actor={kill.Actor} source={(confirmation==null?1546:117)} reason={kill.Reason}");
        if(kill.Result!=LocalDungeonCombatStatus.Accepted)return false;
        await LocalDungeonCombatModule.ProjectDeathAsync(kill,quests,context,sequence,token);
        return true;
    }

    private sealed class FiendBossHandler(ILocalQuestCatalog? quests):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (uint Kind,uint Value) report;
            try{report=ReadFiendBoss(packet.Body);}
            catch(ProtocolException){return new("FiendBossMalformed");}
            var effect=await context.Session.SubmitAsync(new LocalFiendPlanetCommand(report.Kind,report.Value),token);
            if(effect.Outcome is not LocalFiendPlanetOutcome {Next:{} run})return new("FiendBossRejected");
            await SendFiendPlanetAsync(context,packet.Sequence,token);
            if(quests!=null&&run.FiendPlanet is {Defeated:true,PendingDeath:not null})
                await FinishFiendDeathAsync(context,run,null,quests,packet.Sequence,token);
            return new("FiendBossAccepted");
        }
    }
}
