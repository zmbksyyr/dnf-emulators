using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>频道 73 精锐加载。只投递当前账号已保存的普通角色，不把事件 APC 号或本地槽编号当成角色号。</summary>
public static class LocalBlackCrowEliteModule
{
    private sealed record Sent(Guid Run);
    private static readonly ConditionalWeakTable<GameSession,Sent> Projected=new();
    private sealed record DarkSelection(long Epoch,long Generation,LocalBlackCrowEliteTeam Team);
    private static readonly ConditionalWeakTable<GameSession,DarkSelection> DarkProjected=new();
    internal static void ClearTrace(GameSession session)=>DarkProjected.Remove(session);

    // 只有 C1810 成功投影过的组才交给 C37。选角、换线以及不同角色不能继承。
    public static LocalBlackCrowEliteTeam? TraceTeam(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;
        return context.ChannelId==LocalChannelCatalog.DarkDimensionId&&DarkProjected.TryGetValue(context.Session,out var sent)
            &&snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} hero} account
            &&LocalEntryRules.Owns(account,context.Session.Id)&&account.Epoch==sent.Epoch&&hero.Id==sent.Team.Owner
            &&snapshot.Get<LocalChannelState>()?.SelectionGeneration==sent.Generation?sent.Team:null;
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Wrap(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalRaidSquadStore? store)
    {
        foreach(var route in inner)
            yield return store is ILocalBlackCrowEliteStore deployment&&route.Key is
                {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:37}
                ?new(route.Key,new Loaded(route.Value,deployment)):route;
        foreach(var route in Routes(store))yield return route;
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(ILocalRaidSquadStore? store)
    {
        BodyProbes.Register(LocalBlackCrowElitePackets.Load,new ParseBodyProbe(body=>LocalBlackCrowElitePackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalBlackCrowElitePackets.Load),new Handler(store));
    }

    private static bool Available(RouteContext context,LocalAccountSnapshot account,long generation)
    {
        var s=context.Session.Snapshot;
        return context.ChannelId==LocalBlackCrowModule.ChannelId&&LocalEntryRules.Owns(account,context.Session.Id)
            &&account is {Phase:LocalEntryPhase.TownReady,Selected.Gameplay.Initialized:true}
            &&s.Get<LocalAccountSnapshot>()==account&&s.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town} channel
            &&channel.SelectionGeneration==generation&&s.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
            &&s.Get<LocalTownRecovery>()?.Current(account)!=true;
    }

    private static byte[]? Project(LocalAccountSnapshot account,LocalBlackCrowEliteTeam team)
    {
        var roles=new List<(byte Slot,LocalCharacterView Actor)>();
        foreach(var member in team.Members)
        {
            if(team.Resolve(account,member) is not {} c)return null;
            var actor=LocalEntryModule.CombatView(c) with {Id=member.NativeId,
                Skills=c.Gameplay.Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray()};
            roles.Add((member.Slot,actor));
        }
        return roles.Count==0?null:LocalBlackCrowElitePackets.Characters(team.Owner,roles);
    }

    private static bool Current(RouteContext context,LocalBlackCrowState state,LocalDungeonState run,LocalAccountSnapshot account)
    {
        var snapshot=context.Session.Snapshot;
        return context.ChannelId==LocalBlackCrowModule.ChannelId&&state is
            {Mode:LocalBlackCrowRules.SquadMode,Phase:LocalBlackCrowPhase.Running,Parked:null,Elites:not null}
            &&run is {Gate:LocalBlackCrowRules.Gate,Definition.Id:LocalBlackCrowRules.SquadDungeonId,PartyMemberCount:1}
            &&run.RunId!=Guid.Empty&&state.ActiveRun==run.RunId&&state.Challenge!=Guid.Empty
            &&LocalEntryRules.Owns(account,context.Session.Id)&&state.Current(account,snapshot.Get<LocalChannelState>())
            &&run.Current(account)&&snapshot.Get<LocalBlackCrowState>()==state&&snapshot.Get<LocalDungeonState>()==run;
    }

    // 527 的 [init apc system dungeon] 由客户端接管跟随与攻击。仅首次进图和退回后重进时投影，
    // 不在每次过门时重置技能，不往 N29 里追加假的怪物或玩家。
    public static async ValueTask EnterAsync(RouteContext context,ushort sequence,LocalBlackCrowState state,
        LocalDungeonState run,CancellationToken token)
    {
        if(state.Elites is not {} team||run.Phase!=LocalDungeonPhase.Loading
            ||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {} account||!Current(context,state,run,account))return;
        byte[] details,squads;
        try
        {
            if(Project(account,team) is not {} body)return;
            details=body;
            squads=LocalNativeGapModule.SquadState(team.Squads);
        }
        catch(Exception ex) when(ex is ProtocolException or ArgumentException or OverflowException or InvalidDataException)
        {
            await context.RecordResultAsync("LocalBlackCrowEliteSkipped",ex.GetType().Name);
            return;
        }
        await Notice(LocalRaidSquadPackets.StateOpcode,squads);
        await Notice(LocalBlackCrowElitePackets.Details,details);
        await Notice(LocalBlackCrowElitePackets.Actors,new PacketWriter().U16(LocalBlackCrowElitePackets.Group).Bytes());
        Projected.AddOrUpdate(context.Session,new(run.RunId));
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }

    private sealed class Loaded(IFrameHandler inner,ILocalBlackCrowEliteStore store):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot;
            if(!Projected.TryGetValue(context.Session,out var sent)
                ||before.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Loading,InitializedRooms.IsEmpty:true} loading
                ||loading.RunId!=sent.Run)return await inner.HandleAsync(packet,context,token);
            var result=await inner.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot;
            if(after.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready,InitializedRooms.IsEmpty:false} ready
                ||ready.RunId!=sent.Run||after.Get<LocalBlackCrowState>() is not {Elites:{} team} state
                ||after.Get<LocalAccountSnapshot>() is not {} account||!Current(context,state,ready,account))return result;
            Projected.Remove(context.Session);
            try
            {
                if(!await store.RecordBlackCrowDeploymentAsync(account,team,state.Challenge,DateTimeOffset.UtcNow,token))
                    await context.RecordResultAsync("LocalBlackCrowEliteSkipped","ChangedSelection");
            }
            catch(Exception ex) when(ex is LocalEntryPersistenceException or LocalEntryLeaseException or InvalidDataException)
            {await context.RecordResultAsync("LocalBlackCrowEliteSkipped",ex.GetType().Name);}
            return result;
        }
    }

    private sealed class Handler(ILocalRaidSquadStore? store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var snapshot=context.Session.Snapshot;
            var account=snapshot.Get<LocalAccountSnapshot>();
            long generation=snapshot.Get<LocalChannelState>()?.SelectionGeneration??-1;
            bool dark=context.ChannelId==LocalChannelCatalog.DarkDimensionId;
            int group=dark?LocalBlackCrowEliteTeam.DarkGroup:LocalBlackCrowEliteTeam.Group;
            if(account is null||store is not ILocalAdventureStore
                ||packet.Body.Length!=2||LocalBlackCrowElitePackets.Read(packet.Body)!=group)
                return await Refuse("SceneOrGroup");
            bool CanLoad()
            {
                if(!dark)return Available(context,account,generation);
                var current=context.Session.Snapshot;
                return LocalEntryRules.Owns(account,context.Session.Id)&&current.Get<LocalAccountSnapshot>()==account
                    &&current.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town} channel&&channel.SelectionGeneration==generation
                    &&account is {Phase:LocalEntryPhase.TownReady,Selected:{Town:79} hero}&&LocalDarkDimension.Allowed(hero)
                    &&current.Get<LocalTownRecovery>()?.Current(account)!=true
                    &&current.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
                        or {Gate:LocalDarkDimension.Gate,Phase:LocalDungeonPhase.Selecting}
                        or {Gate:LocalDarkDimension.Gate,Definition.Id:LocalDarkDimension.Trace,PartyMemberCount:1};
            }
            // C1810 可能迟于开始包到达；只重投同一局已核定的编成，不在战斗过程中重新选人。
            var deployed=snapshot.Get<LocalBlackCrowState>() is {Elites:{} active} state
                &&snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready} run
                &&Current(context,state,run,account)?active:null;
            if(deployed is null&&!CanLoad())return await Refuse("SceneOrGroup");
            byte[]? details;
            LocalBlackCrowEliteTeam? team;
            try
            {
                team=deployed??await LocalBlackCrowEliteTeam.PrepareAsync(store,account,token,group);
                if(team is null)return await Refuse("NoSquad");
                details=Project(account,team);
                if(details is null||deployed is null&&!CanLoad())return await Refuse("Roster");
            }
            catch(Exception ex) when(ex is ProtocolException or LocalEntryPersistenceException or LocalEntryLeaseException
                or InvalidDataException or OverflowException or InvalidOperationException or ArgumentException)
            {return await Refuse(ex.GetType().Name);}
            await Send(1,LocalBlackCrowElitePackets.Load,[1]);
            await Send(0,LocalBlackCrowElitePackets.Details,details);
            await Send(0,LocalBlackCrowElitePackets.Actors,packet.Body);
            if(dark)
            {
                DarkProjected.AddOrUpdate(context.Session,new(account.Epoch,generation,team));
                return new("LocalDarkEliteLoaded");
            }
            return new("LocalBlackCrowEliteLoaded");

            ValueTask Send(byte cls,ushort op,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,packet.Sequence,body),token);
            async ValueTask<RouteResult> Refuse(string reason)
            {
                await Send(1,LocalBlackCrowElitePackets.Load,[0,1,0]);
                return new("LocalBlackCrowEliteRejected",reason);
            }
        }
    }
}
