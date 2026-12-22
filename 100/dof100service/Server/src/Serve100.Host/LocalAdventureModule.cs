using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalAdventurePackets;

namespace Serve100.Host;

public static class LocalAdventureModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalMercenaryRules? rules)
    {
        foreach(ushort op in new ushort[]{QueryOpcode,CandidatesOpcode,1800,1801,1805,1406,TraitsOpcode,1798,1793,1794})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>Parse(op,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(rules));
        }
    }

    private static int Parse(ushort op,ReadOnlySpan<byte> body)
    {
        if(op==QueryOpcode)return ReadQuery(body);
        if(op==CandidatesOpcode){ReadCandidates(body);return 0;}
        if(op==TraitsOpcode){var (index,level)=ReadTraits(body);return LocalAdventureAradRules.Argument(index,level);}
        return LocalMercenaryPackets.Read(op,body);
    }

    private static IEnumerable<LocalAdventureMember> Members(LocalAccountSnapshot account,LocalAdventureProfile profile,
        ILocalProficiencyCatalog? proficiency)
    {
        foreach(var c in account.Characters)
        {
            byte grow=c.Gameplay.Progression.GrowType;
            byte branch=(byte)(grow&15);
            if(branch==0||!CanList(c.Name))continue;
            uint id=profile.Characters.GetValueOrDefault(c.Id,(uint)c.Id);
            yield return new(id,c.Name,c.Job,branch,(byte)(grow>>4),c.Level,
                profile.Selections.GetValueOrDefault((c.Job,branch))==id?id:0,
                c.Level==LocalProgressionRules.MaximumLevel?proficiency?.Project(c.ExperienceBalance.Proficiency).Level??0:0);
        }
    }

    private static (uint Level,ulong Experience,uint CapsuleProgress) ProgressValues(LocalAdventureProgress profile)
    {
        int level=LocalAdventureProfile.LevelStarts.Count(n=>n<=profile.Experience);
        return ((uint)level,checked((ulong)(profile.Experience-LocalAdventureProfile.LevelStarts[level-1])),
            profile.CapsuleExperience>=11691495?1000000u:0u);
    }

    internal static ValueTask<byte[]?> AfterRewardAsync(RouteContext context,LocalCharacter character,CancellationToken token)
    {
        if(!Serve100.Protocol.Native.NativeGameCodec.Enabled||character.Level!=LocalProgressionRules.MaximumLevel
            ||context.Proficiency is null||context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id!=character.Id)
            return ValueTask.FromResult<byte[]?>(null);
        return ProgressAsync(context.Session,token);
    }

    // 经验入账后再通过原会话读取账号累计，避免重算触发器的取整、历史最高值和胶囊上限。
    internal static async ValueTask<byte[]?> ProgressAsync(GameSession session,CancellationToken token)
    {
        var snapshot=session.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Selected:{Id:>0} actor} owner)return null;
        var selection=snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        var effect=await session.SubmitAsync(new LocalAdventureProgressCommand(owner.Epoch,actor.Id,actor.Revision,selection),token);
        var current=session.Snapshot;
        if(effect.Outcome is not LocalAdventureOutcome {Accepted:true,Progress:{} profile} outcome
            ||!ReferenceEquals(outcome.Account,owner)||!ReferenceEquals(current.Get<LocalAccountSnapshot>(),owner)
            ||current.Get<LocalChannelState>()?.SelectionGeneration!=snapshot.Get<LocalChannelState>()?.SelectionGeneration)
            return null;
        var (level,experience,capsuleProgress)=ProgressValues(profile);
        return Progress(actor.Id,level,experience,profile.CapsuleExperience,capsuleProgress);
    }

    private static LocalAdventureView View(LocalAccountSnapshot account,LocalAdventureProfile profile,ILocalProficiencyCatalog? proficiency)
    {
        var members=Members(account,profile,proficiency).GroupBy(c=>(c.Job,c.Grow))
            .Select(g=>g.OrderByDescending(c=>c.RegisteredId!=0).ThenByDescending(c=>c.Level).First())
            .OrderBy(c=>c.Job).ThenBy(c=>c.Grow).ToArray();
        var (level,experience,capsuleProgress)=ProgressValues(new(profile.Experience,profile.CapsuleExperience));
        var purchases=profile.Purchases;
        if(profile.Mercenary.Bought>0)purchases=purchases.SetItem(10316361,(uint)profile.Mercenary.Bought);
        return new(CanName(profile.Name)?profile.Name:"本地冒险团",level,experience,members,
            account.Selected!.Id,profile.Created,profile.Honor,profile.Valor,(uint)Math.Clamp(profile.Mercenary.Tokens,0,10000),
            purchases,profile.CapsuleExperience,capsuleProgress,profile.Days,
            LocalChannelInformationPackets.ServerGroup);
    }

    internal static async ValueTask<(byte[] Profile,byte[] Counters)> Bootstrap(RouteContext context,CancellationToken token)
    {
        var session=context.Session;
        var account=session.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is null)return ([],LocalMercenaryPackets.Counters(0,0,false));
        var effect=await session.SubmitAsync(new LocalAdventureCommand(ProfileOpcode),token);
        var profile=effect.Outcome is LocalAdventureOutcome {Accepted:true,Profile:{} saved}?saved:LocalAdventureProfile.Default(account);
        var state=profile.Mercenary;
        return (Profile(View(account,profile,context.Proficiency)),LocalMercenaryPackets.Counters(state.Capsules,state.GoldRecruits,state.FreeRecruit));
    }

    /// <summary>C433：账号里全部满级角色都是待命候选，每人一行；六个区域的属性按游戏日轮换。</summary>
    internal static byte[] ExpeditionInfo(LocalAccountSnapshot? account,DateTimeOffset now)=>LocalAdventureExpeditionPackets.Info(
        LocalAdventureRotation.Expedition(LocalAdventureRotation.Day(now)),
        account is null?[]:account.Characters.Where(c=>c.Level==LocalProgressionRules.MaximumLevel&&LocalAdventureExpeditionPackets.CanName(c.Name))
            .Take(LocalAdventureExpeditionPackets.MaximumCandidates)
            .Select(c=>new LocalAdventureExpeditionCandidate(LocalChannelInformationPackets.ServerGroup,c.Name,c.Level,c.Job,
                (byte)(c.Gameplay.Progression.GrowType&15))).ToArray());

    private static LocalMercenaryPackets.DailyAttributes Daily(DateTimeOffset now)
    {
        var day=LocalAdventureRotation.Day(now);
        return new(LocalAdventureRotation.LimitedRegion(day),LocalAdventureRotation.Normal(day),LocalAdventureRotation.Conquest(day));
    }

    private sealed class Handler(LocalMercenaryRules? rules):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort op=packet.Opcode;
            int arg;
            try{arg=Parse(op,packet.Body);}
            catch(ProtocolException){return await Reject("Malformed");}
            var command=new LocalAdventureCommand(op,arg,packet.Sequence);
            if(op is 1798 or 1793 or 1794 or 1406)command=command with {Payload=packet.Body.ToArray()};
            var effect=await context.Session.SubmitAsync(command,token);
            if(effect.Outcome is not LocalAdventureOutcome outcome)throw new ProtocolException("Missing adventure outcome");
            if(!outcome.Accepted||outcome.Profile is not {} profile)return await Reject(outcome.Reason,outcome.ErrorCode);
            switch(op)
            {
                case QueryOpcode:
                    var view=View(outcome.Account,profile,context.Proficiency);
                    await Ack(QueryReply(view));
                    // The inspect reply updates the open panel. Restore the local
                    // actor's account name from the same snapshot after that refresh.
                    if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
                        await Notice(ProfileOpcode,Profile(view));
                    break;
                case CandidatesOpcode:
                    var selector=ReadCandidates(packet.Body);
                    await Ack(CandidatesReply(Members(outcome.Account,profile,context.Proficiency)
                        .Where(c=>c.Job==selector.Job&&c.Grow==selector.Grow).ToArray(),LocalChannelInformationPackets.ServerGroup));
                    break;
                case TraitsOpcode:
                    await Notice(TraitsStateOpcode,LocalMercenaryPackets.TraitState(profile.RemainingTraitPoints,profile.Arad.Traits));
                    await Ack(TraitsReply(LocalAdventureAradRules.Index(arg)));
                    break;
                case 1793:
                    await Ack([1]);
                    break;
                case 1798:
                    await SquadState();
                    await Ack([1]);
                    break;
                case 1794:
                    await Notice(13,LocalAssetsModule.BagPacket(outcome.Assets!));
                    await SquadState(1880,1882);
                    await Notice(1881,LocalMercenaryPackets.Regions(Daily(DateTimeOffset.UtcNow)));
                    await Notice(ProfileOpcode,Profile(View(outcome.Account,profile,context.Proficiency)));
                    // S1794：01、u16 0、u32 用时秒数、u32 0、u32 冒险硬币余额。
                    var end=new byte[15];
                    end[0]=1;
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(3),outcome.Result!.AddedTokens);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(11),profile.Mercenary.Tokens);
                    await Ack(end);
                    break;
                default:
                    var assets=outcome.Assets!;
                    var result=outcome.Result!;
                    if(op is 1801 or 1406)await Notice(13,LocalAssetsModule.BagPacket(assets));
                    if(op!=1406)
                    {
                        await Notice(13,LocalFateModule.CollectionPacket(assets));
                        await SquadState();
                        if(op!=1801)
                        {
                            await Notice(TraitsStateOpcode,LocalMercenaryPackets.TraitState(profile.RemainingTraitPoints,profile.Arad.Traits));
                            await Notice(1881,LocalMercenaryPackets.Regions(Daily(DateTimeOffset.UtcNow)));
                        }
                    }
                    if(op is 1805 or 1406)await Notice(ProfileOpcode,Profile(View(outcome.Account,profile,context.Proficiency)));
                    await Ack(op==1801?LocalMercenaryPackets.Recruited(result.Draws.Select(d=>
                        (d.Id,d.Grade,d.Job,d.Branch,d.Duplicate))):LocalMercenaryPackets.Reply(op,true,result.AddedTokens));
                    break;
            }
            return new("LocalAdventureAccepted");

            // 角色、佣兵、编队、计数和讨伐状态；only 非空时只发其中几个。
            async ValueTask SquadState(params ushort[] only)
            {
                var squad=profile.Mercenary;
                var now=DateTimeOffset.UtcNow;
                var roles=squad.Summoned.Select(role=>
                {
                    var stats=rules!.Project(role);
                    return (role.Id,role.Grade,role.Job,role.Branch,stats.Level,stats.Power);
                });
                var characters=Members(outcome.Account,profile,null).Where(c=>c.Level>=100&&c.Id<=int.MaxValue)
                    .Select(c=>((int)c.Id,c.Name,c.Job,c.Grow,4,1,0));
                var parties=squad.Parties.Where(p=>p.Slot is >=0 and <LocalMercenary.PartyCount).GroupBy(p=>p.Slot)
                    .ToDictionary(g=>g.Key,g=>LocalMercenary.WriteParty(g.Last()));
                foreach(var row in LocalMercenaryPackets.State(roles,squad.Capsules,squad.GoldRecruits,squad.FreeRecruit,
                    characters,now.ToUnixTimeSeconds(),Daily(now),parties))
                    if(only.Length==0||only.Contains(row.Op))await Notice(row.Op,row.Body);
            }
            async ValueTask<RouteResult> Reject(string? reason,ushort code=1)
            {
                await Ack(op is QueryOpcode or CandidatesOpcode?LocalEntryPackets.Failure(7)
                    :op==TraitsOpcode?TraitsReply(0,false):op==1406?LocalNativeGapModule.Failure(code):LocalMercenaryPackets.Reply(op,false));
                return new("LocalAdventureRejected",reason);
            }
            ValueTask Ack(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                op,packet.Sequence,body),token);
            ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                0,opcode,packet.Sequence,body),token);
        }
    }
}
