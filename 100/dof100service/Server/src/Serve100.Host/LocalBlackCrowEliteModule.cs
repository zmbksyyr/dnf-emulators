using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>频道 73 精锐加载。只投递当前账号已保存的普通角色，不把事件 APC 号或本地槽编号当成角色号。</summary>
public static class LocalBlackCrowEliteModule
{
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

    // 典藏 AdventureRules.Pvf 的可收录转职掩码。缔造者/黑暗武士按唯一分支处理。
    private static int Branch(LocalCharacter c)=>c.Job is 9 or 10?1:c.Gameplay.Progression.GrowType&15;
    private static int Job(LocalCharacter c)=>c.Job*16+Branch(c);
    private static bool Eligible(LocalCharacter c)
    {
        ReadOnlySpan<int> masks=[62,30,62,62,30,30,30,30,62,2,2,62,30,30,30,30];
        return c.Level==100&&c.Gameplay.Initialized&&c.Job<masks.Length&&((c.Gameplay.Progression.GrowType>>4)&7) is 2 or 3
            &&(masks[c.Job]&(1<<Branch(c)))!=0;
    }

    private static byte[]? Project(LocalAccountSnapshot account,LocalRaidSquad? squad,LocalAdventureProfile profile)
    {
        if(squad is not {Members.Length:LocalRaidSquad.Slots}||account.Selected is not {} owner)return null;
        var roles=new List<(byte Slot,LocalCharacterView Actor)>();
        var jobs=new HashSet<int>{Job(owner)};
        // C1718 有 4 栏，0 是玩家自己；N1382 仅跟随者，槽位必须减一，不能压缩空位。
        for(int index=1;index<LocalRaidSquad.Slots;index++)
        {
            if(squad.Members[index] is not {} member)continue;
            if(member.IsEventApc||member.CharacterId is <=0 or >ushort.MaxValue||member.Skills.IsDefault
                ||member.Skills.Length!=LocalRaidSquad.SkillCount||member.Skills.Any(id=>id is <0 or >=512))return null;
            // 保存的是 native_id。必须通过本账号 s9a1_roster 映射，不能回退到碰巧同号的 local_id。
            var candidates=account.Characters.Where(c=>profile.Characters.TryGetValue(c.Id,out uint id)&&id==member.CharacterId).Take(2).ToArray();
            if(candidates is not [var c]||c.Id==owner.Id||!Eligible(c)||!jobs.Add(Job(c)))return null;
            var actor=LocalEntryModule.View(c) with {Id=(ushort)member.CharacterId,
                Skills=c.Gameplay.Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray()};
            roles.Add(((byte)(index-1),actor));
        }
        return roles.Count==0?null:LocalBlackCrowElitePackets.Characters(owner.Id,roles);
    }

    private sealed class Handler(ILocalRaidSquadStore? store):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var snapshot=context.Session.Snapshot;
            var account=snapshot.Get<LocalAccountSnapshot>();
            long generation=snapshot.Get<LocalChannelState>()?.SelectionGeneration??-1;
            if(account is null||!Available(context,account,generation)||store is not ILocalAdventureStore adventure
                ||packet.Body.Length!=2||LocalBlackCrowElitePackets.Read(packet.Body)!=LocalBlackCrowElitePackets.Group)
                return await Refuse("SceneOrGroup");
            byte[]? details;
            try
            {
                var teams=await store.ReadRaidSquadsAsync(account,token);
                var squad=teams.SingleOrDefault(s=>s.Kind==LocalBlackCrowElitePackets.Group);
                if(squad is null)return await Refuse("NoSquad");
                var (profile,_)=await adventure.ReadAdventureAsync(account,false,token);
                details=Project(account,squad,profile);
                if(details is null||!Available(context,account,generation))return await Refuse("Roster");
            }
            catch(Exception ex) when(ex is ProtocolException or LocalEntryPersistenceException or LocalEntryLeaseException
                or InvalidDataException or OverflowException or InvalidOperationException or ArgumentException)
            {return await Refuse(ex.GetType().Name);}
            await Send(1,LocalBlackCrowElitePackets.Load,[1]);
            await Send(0,LocalBlackCrowElitePackets.Details,details);
            await Send(0,LocalBlackCrowElitePackets.Actors,packet.Body);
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
