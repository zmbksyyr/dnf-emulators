using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static class LocalRaidCardsModule
{
    // Only the presentation is connection-local. C39 has already committed
    // both the clear and the award. C651 never invokes an inventory writer.
    private sealed record Identity(long Epoch,ushort Character,uint Raid,Guid Instance,Guid Run,long Mail,bool Final,bool Failed=false);
    private sealed record Award(Identity Id,string Name,uint Seconds,LocalRaidCardItem[] Items);
    private sealed record ClearInput(Guid RunId,uint Raid,ushort CharacterId,uint Dungeon,Guid? Instance);
    private sealed record ClearResult(int? Elapsed,long MailId,bool? Finished);
    private sealed class Playback
    {
        public readonly SemaphoreSlim Gate=new(1,1);
        public Identity? Id;
        public bool Shown,Skipped,Completed;
        public void Select(Identity id)
        {
            if(Id==id)return;
            Id=id;Shown=Skipped=Completed=false;
        }
    }
    private static readonly ConditionalWeakTable<GameSession,Playback> Screens=new();

    internal static Guid CompletedRun(GameSession session)=>
        Screens.TryGetValue(session,out var screen)&&screen is {Completed:true,Id:{Failed:false} id}?id.Run:Guid.Empty;

    // A new socket has a new epoch. Recover the movie from this actor's committed
    // delivery, or rejoin the live auction if the previous socket finished C651.
    internal static async ValueTask RejoinAsync(RouteContext context,Guid completed,ushort sequence,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalRaidState>() is not {} raid||raid.LastRun==Guid.Empty)return;
        if(completed==raid.LastRun)
        {
            if(raid.Finished&&raid.ValidOzma)await LocalRaidAuctionModule.AfterCardsAsync(context,sequence,token);
            return;
        }
        if(Committed(snapshot,raid) is {} award)
            await StageAsync(context,sequence,award.Id.Mail,token);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        BodyProbes.Register(MovieReportOpcode,new ParseBodyProbe(body=>ReadMovieCompleted(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,MovieReportOpcode),new Handler());
    }

    private static Award? Committed(SessionSnapshot snapshot,LocalRaidState raid)
    {
        if(!snapshot.Active||raid.GuideFailed||raid.LastRun==Guid.Empty||!raid.ValidOzma&&!raid.ValidSiroco
            ||snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account
            ||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account))return null;
        string key=raid.ValidSiroco?LocalSirocoRun.Key(raid.LastRun):LocalOzmaRun.Key(raid.LastRun);
        if(!assets.Receipts.TryGetValue(key,out var receipt))return null;
        var box=character.Gameplay.Mailbox;
        if(receipt.Key!=key||!box.DeliveryReceipts.TryGetValue(key,out var delivery))return null;
        ClearInput? input;
        ClearResult? result;
        try
        {
            input=JsonSerializer.Deserialize<ClearInput>(receipt.Input);
            result=JsonSerializer.Deserialize<ClearResult>(receipt.Result);
        }
        catch(JsonException){return null;}
        if(input is null||input.RunId!=raid.LastRun||input.Raid!=raid.Key||input.CharacterId!=character.Id
            ||input.Instance is {} instance&&instance!=raid.Instance
            ||result is not {Elapsed:>=0,MailId:>0}||result.Finished!=raid.Finished||result.MailId!=delivery.MailId
            ||(raid.ValidSiroco?!LocalSirocoRun.RewardMap(input.Dungeon):!LocalOzmaRun.StageReward(input.Dungeon))
            ||!((raid.Siroco?.Cleared??raid.Guide.Cleared).Contains(input.Dungeon))
            ||raid.Finished!=(input.Dungeon is LocalOzmaRun.Throne or >=100000610 and <=100000612
                or 100000411 or >=100000269 and <=100000271))
            return null;
        var mail=box.Mails.FirstOrDefault(m=>m.MailId==delivery.MailId&&m.DeliveryKey==key);
        if(mail is null||mail.Deleted||mail.Fingerprint!=delivery.Fingerprint||mail.Attachments.IsDefaultOrEmpty
            ||mail.Attachments.Any(a=>a.Asset.Count is 0 or >ushort.MaxValue||a.Asset.Template.TemplateId is 0 or >int.MaxValue))return null;
        return new(new(account.Epoch,character.Id,raid.Key,raid.Instance,raid.LastRun,delivery.MailId,raid.Finished),
            character.Name,(uint)result.Elapsed.Value,
            mail.Attachments.Select(a=>new LocalRaidCardItem(a.Asset.Template.TemplateId,(ushort)a.Asset.Count)).ToArray());
    }

    private static bool Camp(SessionSnapshot snapshot,Identity id)
        =>snapshot.Active&&snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} c} account
        &&account.Epoch==id.Epoch&&c.Id==id.Character&&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
        &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
        &&snapshot.Get<LocalChannelState>() is {Ready:true,Position.Area:2} channel
        &&snapshot.Get<LocalRaidState>() is {Timer.Running:true} raid&&raid.Key==id.Raid&&raid.Instance==id.Instance&&raid.LastRun==id.Run
        &&raid.GuideFailed==id.Failed&&raid.Finished==id.Final&&(raid.ValidSiroco&&channel.Kind==LocalChannelKind.Siroco
            ||raid.ValidOzma&&channel.Kind==LocalChannelKind.Ozma);

    internal static async ValueTask GuideFailureAsync(RouteContext context,LocalRaidState raid,LocalRaidMember actor,CancellationToken token)
    {
        var screen=Screens.GetOrCreateValue(context.Session);
        await screen.Gate.WaitAsync(token);
        try
        {
            var snapshot=context.Session.Snapshot;
            if(!ReferenceEquals(snapshot.Get<LocalRaidState>(),raid)||snapshot.Get<LocalAccountSnapshot>() is not {} account)return;
            var id=new Identity(account.Epoch,actor.Actor,raid.Key,raid.Instance,raid.LastRun,0,false,Failed:true);
            if(!Camp(snapshot,id))return;
            screen.Select(id);
            if(screen.Shown)return;
            var clock=new LocalRaidClock(raid.Timer!.StartedAt,raid.Timer.Reported);
            var progress=new LocalOzmaProgress(raid.Guide.Phase,raid.Guide.Cleared,raid.Guide.AuxiliaryReset,raid.Sanity);
            foreach(var (opcode,body) in OzmaNotices(clock,actor,progress,failureDeaths:raid.GuideDeaths))
            {
                if(!Camp(context.Session.Snapshot,id))return;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body),token);
            }
            screen.Shown=true;
        }
        finally{screen.Gate.Release();}
    }

    // N587 uses the roster's actor IDs. A member's character ID is local to the account.
    internal static IReadOnlyList<LocalRaidCard> CardRows(LocalRaidState raid,
        IReadOnlyList<(RouteContext Context,ushort Actor)> members)
    {
        var rows=new List<LocalRaidCard>();
        foreach(var (context,actor) in members)
        {
            var peer=context.Session.Snapshot;
            if(peer.Get<LocalRaidState>() is not {} team||team.Key!=raid.Key||team.Instance!=raid.Instance
                ||team.LastRun!=raid.LastRun||team.Finished!=raid.Finished
                ||Committed(peer,team) is not {} other)continue;
            rows.Add(new(actor,other.Name,other.Items));
        }
        return rows;
    }

    internal static async ValueTask StageAsync(RouteContext context,ushort sequence,long mail,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        if(mail==0||snapshot.Get<LocalRaidState>() is not {} raid||Committed(snapshot,raid) is not {} award||award.Id.Mail!=mail)return;
        var screen=Screens.GetOrCreateValue(context.Session);
        await screen.Gate.WaitAsync(token);
        try{screen.Select(award.Id);}
        finally{screen.Gate.Release();}
        if(Camp(snapshot,award.Id))await ShowAsync(context,sequence,token);
    }

    internal static async ValueTask<bool> ShowAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        if(!Screens.TryGetValue(context.Session,out var screen))return false;
        await screen.Gate.WaitAsync(token);
        try
        {
            var snapshot=context.Session.Snapshot;
            if(screen.Completed||screen.Id is not {} id||!Camp(snapshot,id))return false;
            if(screen.Shown)return true;
            var raid=snapshot.Get<LocalRaidState>()!;
            if(Committed(snapshot,raid) is not {} award||award.Id!=id)return false;
            var rows=CardRows(raid,LocalRaidModule.OnlineMembers(context));
            if(rows.Count==0)return false;
            var cards=RewardCards(3,rows);
            // Ozma's final window looks up the current raid in the directory
            // before reading N588. Restore the live roster after the camp load.
            if(raid.ValidOzma&&raid.Finished)
            {
                await Notice(577,LocalRaidModule.DirectoryBytes(context,raid));
                await Notice(RosterOpcode,LocalRaidModule.RosterBytes(context,raid,true));
                await LocalRaidAuctionModule.BeforeCardsAsync(context,sequence,token);
            }
            await Notice(MovieOpcode,RewardMovie(raid.ValidOzma,raid.Finished,award.Seconds));
            await Notice(CardsOpcode,cards);
            await Notice(StateOpcode,RewardState(false,raid.Finished));
            screen.Shown=Camp(context.Session.Snapshot,award.Id);
            return screen.Shown;

            ValueTask Notice(ushort opcode,byte[] body)=>Camp(context.Session.Snapshot,award.Id)
                ?context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token):ValueTask.CompletedTask;
        }
        finally{screen.Gate.Release();}
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool completed;
            try{completed=ReadMovieCompleted(packet.Body);}
            catch(ProtocolException){return await Reject();}
            if(!Screens.TryGetValue(context.Session,out var screen))return await Reject();
            await screen.Gate.WaitAsync(token);
            try
            {
                var snapshot=context.Session.Snapshot;
                if(!screen.Shown||screen.Id is not {} id||!Camp(snapshot,id))return await Reject();
                await Send(1,MovieReportOpcode,[1]);
                if(screen.Completed||!completed&&screen.Skipped)return new("LocalRaidMovieReplay");
                if(!completed)
                {
                    await Send(0,SkipMovieOpcode,[]);
                    screen.Skipped=true;
                    return new("LocalRaidMovieSkipped");
                }
                if(id.Failed)
                {
                    await Send(0,StateOpcode,GuideFailureState(snapshot.Get<LocalRaidState>()!.Guide.Phase));
                    screen.Completed=true;
                    return new("LocalRaidGuideFailureCompleted");
                }
                await Send(0,StateOpcode,RewardState(true,id.Final));
                screen.Completed=true;
            }
            finally{screen.Gate.Release();}
            await LocalRaidAuctionModule.AfterCardsAsync(context,packet.Sequence,token);
            await LocalRaidModule.BeginSirocoPhaseWaitAsync(context,packet.Sequence,token);
            return new("LocalRaidMovieCompleted");

            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            async ValueTask<RouteResult> Reject()
            {
                await Send(1,MovieReportOpcode,Rejected());
                return new("LocalRaidMovieRejected");
            }
        }
    }
}
