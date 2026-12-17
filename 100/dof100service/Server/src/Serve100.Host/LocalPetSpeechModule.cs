using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPetSpeechModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        BodyProbes.Register(LocalPetSpeechPackets.Request,new ParseBodyProbe(body=>LocalPetSpeechPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalPetSpeechPackets.Request),new Handler());
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            (ushort actor,byte[] line) request;
            try{request=LocalPetSpeechPackets.Read(packet.Body);}
            catch(ProtocolException ex){return new("LocalPetSpeechIgnored",ex.Message);}
            var session=context.Session;
            var account=session.Snapshot.Get<LocalAccountSnapshot>();
            if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} character}
                || !LocalEntryRules.Owns(account,session.Id) || request.actor!=character.Id
                || session.Snapshot.Get<LocalDungeonState>()?.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return new("LocalPetSpeechIgnored");
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var pet=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3 && x.Slot==26);
            if(pet is not {Pet:not null,Template.Kind:LocalSpecialItemKind.Pet}
                || pet.Attributes.ExpiresAt<=now || pet.Template.ResourceExpiration<=now)
                return new("LocalPetSpeechIgnored");
            var check=await session.SubmitAsync(new LocalHeartbeatCommand(),token);
            if(check.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.LeaseLost})
                throw new ProtocolException("Pet speech owner is retired");
            if(check.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat}
                || session.Snapshot.Get<LocalAccountSnapshot>()!=account)return new("LocalPetSpeechIgnored");
            // The only observed recipient is the owner. Never relay client text to other sessions.
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalPetSpeechPackets.Notice,
                packet.Sequence,LocalPetSpeechPackets.Spoken(character.Id,request.line)),token);
            return new("LocalPetSpeech");
        }
    }
}
