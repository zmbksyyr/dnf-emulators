using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalUniqueAvatarActionModule
{
    private static bool FullProfile(RouteContext context)=>context.NativeTownProfile140||Serve100.Protocol.Native.NativeGameCodec.Enabled;
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<IEnumerable<uint>> prepare)
    {
        BodyProbes.Register(1786,new ParseBodyProbe(body=>LocalUniqueAvatarActionPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1786),new Handler(prepare));
    }
    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView view)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();var state=context.Session.Snapshot.Get<LocalUniqueAvatarActionState>();
        var run=context.Session.Snapshot.Get<LocalDungeonState>();
        return FullProfile(context)&&account is not null&&state is {Action:>1}&&state.Character==view.Id
            &&state.Current(account,DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            &&(run is null||!run.Current(account)||run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)
            ?view with {UniqueAvatarAction=new(state.Action,state.Kind)}:view;
    }
    private sealed class Handler(Action<IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte action=LocalUniqueAvatarActionPackets.Read(packet.Body);LocalUniqueAvatarActionOutcome result;
            try
            {
                if(!FullProfile(context))throw new InvalidDataException("Unique avatar action requires matching native140 launcher/server profiles");
                var character=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("No selected avatar owner");
                if(action is 2 or 3)
                {
                    var ids=character.Gameplay.SpecialAssets.Items.Where(x=>x.Location==3&&x.Slot<8).Select(x=>x.Template.TemplateId).ToArray();
                    await Task.Run(()=>prepare(ids),token);
                }
                var effect=await context.Session.SubmitAsync(new LocalUniqueAvatarActionCommand(action),token);
                result=effect.Outcome as LocalUniqueAvatarActionOutcome??throw new ProtocolException("Unique avatar action omitted its owner outcome");
            }
            catch(InvalidDataException ex){result=new(null,ex.Message);}
            if(result.LeaseLost)throw new ProtocolException("Unique avatar action owner is retired");
            if(result.State is not null)
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                var actor=LocalEntryModule.View(account.Selected!);
                if(result.State.Action==1)actor=actor with {UniqueAvatarAction=new(1,0)};
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode0(context,actor)),token);
            }
            else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1786,packet.Sequence,LocalUniqueAvatarActionPackets.Rejected()),token);
            await context.RecordResultAsync("LocalUniqueAvatarAction"+result.Status,result.Reason??"Native cosmetic state projected; ClientUI NOT_OBSERVED");
            return new("LocalUniqueAvatarAction"+result.Status,result.Reason);
        }
    }
}
