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

    private sealed class FiendBossHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (uint Kind,uint Value) report;
            try{report=ReadFiendBoss(packet.Body);}
            catch(ProtocolException){return new("FiendBossMalformed");}
            var effect=await context.Session.SubmitAsync(new LocalFiendPlanetCommand(report.Kind,report.Value),token);
            if(effect.Outcome is not LocalFiendPlanetOutcome {Next:not null})return new("FiendBossRejected");
            await SendFiendPlanetAsync(context,packet.Sequence,token);
            return new("FiendBossAccepted");
        }
    }
}
