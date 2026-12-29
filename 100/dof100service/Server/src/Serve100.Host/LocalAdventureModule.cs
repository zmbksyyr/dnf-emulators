using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalAdventurePackets;

namespace Serve100.Host;

public static partial class LocalAdventureModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalMercenaryRules? rules,LocalPartyWorld? world=null)
    {
        foreach(ushort op in new ushort[]{QueryOpcode,CandidatesOpcode,1800,1801,1805,1406,TraitsOpcode,1798,1799,1793,1794,1491,1802,1803,1804,1833,1834,1835,1836,NameCheckOpcode,NameConfirmOpcode})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>Parse(op,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(rules,world));
        }
    }

    private static int Parse(ushort op,ReadOnlySpan<byte> body)
    {
        if(op is NameCheckOpcode or NameConfirmOpcode){ReadName(body);return 0;}
        if(op==QueryOpcode)return ReadQuery(body);
        if(op==CandidatesOpcode){ReadCandidates(body);return 0;}
        if(op==TraitsOpcode){var (index,level)=ReadTraits(body);return LocalAdventureAradRules.Argument(index,level);}
        if(op==1491){if(!body.IsEmpty)throw new ProtocolException("Unexpected growth capsule request shape");return 0;}
        return LocalMercenaryPackets.Read(op,body);
    }

    private static IEnumerable<LocalAdventureMember> Members(LocalAccountSnapshot account,LocalAdventureProfile profile,
        ILocalProficiencyCatalog? proficiency)
    {
        foreach(var c in account.Characters)
        {
            byte grow=c.Gameplay.Progression.GrowType;
            byte branch=LocalAdventureBook.Branch(c.Job,grow);
            if(branch==0||!CanList(c.Name))continue;
            uint id=profile.Characters.GetValueOrDefault(c.Id,(uint)c.Id);
            yield return new(id,c.Name,c.Job,branch,(byte)(grow>>4),c.Level,
                profile.Selections.GetValueOrDefault((c.Job,branch))==id?id:0,
                c.Level==LocalProgressionRules.MaximumLevel?proficiency?.Project(c.ExperienceBalance.Proficiency).Level??0:0);
        }
    }

    private static (uint Level,ulong Experience,ulong CapsuleExperience,uint CapsuleProgress) ProgressValues(LocalAdventureProgress profile)
    {
        int level=LocalAdventureProfile.LevelStarts.Count(n=>n<=profile.Experience);
        // 账号可保留超过本版面板上限的累计经验。只限制展示值，C1491 仍按存档实际扣减。
        ulong capsule=Math.Min(profile.CapsuleExperience,LocalAdventureGrowthCapsule.Unit*LocalAdventureGrowthCapsule.MaxCount);
        return ((uint)level,checked((ulong)(profile.Experience-LocalAdventureProfile.LevelStarts[level-1])),
            capsule,LocalAdventureGrowthCapsule.Preview(capsule));
    }

    // 连接级冒险团信息：Mode1 用等级加四维，Mode0 用团名标识场景右键的好友申请目标。
    private sealed class LevelBox{public uint Value;public string Name="";}
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession,LevelBox> Levels=[];
    internal static uint Level(GameSession session)=>Levels.TryGetValue(session,out var box)?Volatile.Read(ref box.Value):0;
    internal static string SceneName(GameSession session)=>Levels.TryGetValue(session,out var box)?Volatile.Read(ref box.Name):"";

    /// <summary>进城发角色信息包之前先读出真实等级。</summary>
    internal static async ValueTask PrepareLevelAsync(GameSession session,CancellationToken token)
    {
        if(!Serve100.Protocol.Native.NativeGameCodec.Enabled)return;
        try{await ProgressAsync(session,token);}
        catch(NotSupportedException){} // 没有接入冒险团的宿主沿用 1 级。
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
        =>(await ReadProgressAsync(session,token))?.Body;

    private static async ValueTask<(LocalAdventureProgress Data,byte[] Body)?> ReadProgressAsync(GameSession session,CancellationToken token)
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
        var (level,experience,capsuleExperience,capsuleProgress)=ProgressValues(profile);
        var box=Levels.GetOrCreateValue(session);
        Volatile.Write(ref box.Name,LocalAdventureName.Named(profile.Name)?profile.Name:"");
        Volatile.Write(ref box.Value,level);
        return (profile,Progress(actor.Id,level,experience,capsuleExperience,capsuleProgress));
    }

    internal static LocalAdventureView View(LocalAccountSnapshot account,LocalAdventureProfile profile,ILocalProficiencyCatalog? proficiency)
    {
        var members=Members(account,profile,proficiency).GroupBy(c=>(c.Job,c.Grow))
            .Select(g=>g.OrderByDescending(c=>c.RegisteredId!=0).ThenByDescending(c=>c.Level).First())
            .OrderBy(c=>c.Job).ThenBy(c=>c.Grow).ToArray();
        var (level,experience,capsuleExperience,capsuleProgress)=ProgressValues(new(profile.Experience,profile.CapsuleExperience));
        var purchases=profile.Purchases;
        if(profile.Mercenary.Bought>0)purchases=purchases.SetItem(10316361,(uint)profile.Mercenary.Bought);
        return new(CanName(profile.Name)?profile.Name:"本地冒险团",level,experience,members,
            account.Selected?.Id??0,profile.Created,profile.Honor,profile.Valor,(uint)Math.Clamp(profile.Mercenary.Tokens,0,10000),
            purchases,capsuleExperience,capsuleProgress,profile.Days,
            LocalChannelInformationPackets.ServerGroup);
    }

    /// <summary>选角界面：已命名时在名单前发名称和概况；未命名时在名单后发空名，由客户端弹出命名窗口。</summary>
    internal static async ValueTask RosterAsync(RouteContext context,ushort sequence,bool before,CancellationToken token)
    {
        if(!Serve100.Protocol.Native.NativeGameCodec.Enabled)return;
        var effect=await context.Session.SubmitAsync(new LocalAdventureNameCommand(),token);
        if(effect.Outcome is not LocalAdventureNameOutcome {Accepted:true,Account:{Selected:null} account,Profile:{} profile}
            ||LocalAdventureName.Named(profile.Name)!=before)return;
        await SendNameAsync(context,sequence,account,profile,token);
    }
    private static async ValueTask SendNameAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,LocalAdventureProfile profile,CancellationToken token)
    {
        bool named=LocalAdventureName.Named(profile.Name);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NameOpcode,sequence,Name(named?profile.Name:"")),token);
        if(named)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,ProfileOpcode,sequence,
            Profile(View(account,profile,context.Proficiency))),token);
    }

    internal static async ValueTask<(byte[] Profile,byte[] Counters)> Bootstrap(RouteContext context,CancellationToken token)
    {
        var data=await BootstrapAll(context,token);
        return(data.Profile,data.Counters);
    }

    internal static byte[] ChallengeBody(LocalAccountSnapshot account,LocalAdventureProfile profile,
        System.Collections.Immutable.ImmutableArray<LocalAdventureChallenge> rules)
    {
        var progress=profile.Challenges.ToDictionary(row=>row.Id);
        var recent=new Dictionary<ushort,long>();
        var writer=new PacketWriter().U8(5);
        int maxLevel=account.Characters.Count(c=>c.Level==LocalProgressionRules.MaximumLevel);
        for(byte tab=1;tab<=4;tab++)
        {
            var rows=rules.Where(row=>row.Tab==tab).OrderBy(row=>row.Id).ToArray();
            writer.U8(tab).U16((ushort)rows.Length);
            foreach(var row in rows)
            {
                var saved=progress.GetValueOrDefault(row.Id);
                // 1002 为账号满级角色数量。未入账的完成、领取都不能凭显示进度生成。
                int count=saved?.Progress??0;
                if(row.Category==1002)count=Math.Max(count,maxLevel);
                bool done=saved?.Completed==true;
                if(done)recent[row.Category]=Math.Max(recent.GetValueOrDefault(row.Category),saved!.Order);
                writer.U16(row.Id).I32(count).U8(done?(byte)1:(byte)0);
            }
        }
        writer.U16((ushort)recent.Count);
        foreach(var item in recent.OrderBy(r=>r.Value).ThenBy(r=>r.Key))writer.U16(item.Key);
        ushort feature=profile.FeaturedChallenge;
        bool valid=recent.ContainsKey(feature)&&rules.Where(r=>r.Category==feature).All(r=>progress.GetValueOrDefault(r.Id)?.Completed==true);
        return writer.I32(valid?feature:0).Bytes();
    }

    internal static async ValueTask<(byte[] Profile,byte[] Counters,byte[]? Challenges)> BootstrapAll(RouteContext context,CancellationToken token)
    {
        var session=context.Session;
        var account=session.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is null)return ([],LocalMercenaryPackets.Counters(0,0,false),null);
        var effect=await session.SubmitAsync(new LocalAdventureCommand(ProfileOpcode),token);
        var profile=effect.Outcome is LocalAdventureOutcome {Accepted:true,Profile:{} saved}?saved:LocalAdventureProfile.Default(account);
        var state=profile.Mercenary;
        if(effect.Outcome is LocalAdventureOutcome {ConquestRules:{} rules})
            PlanConquest(session,state,rules,login:true);
        var challenges=effect.Outcome is LocalAdventureOutcome {Accepted:true,Challenges.Length:>0} loaded
            ?ChallengeBody(account,profile,loaded.Challenges):null;
        return (Profile(View(account,profile,context.Proficiency)),LocalMercenaryPackets.Counters(state.Capsules,state.GoldRecruits,state.FreeRecruit),challenges);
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

    private static (ushort Op,byte[] Body)[] SquadPackets(LocalAccountSnapshot account,LocalAdventureProfile profile,LocalMercenaryRules rules)
    {
        var squad=profile.Mercenary;
        var now=DateTimeOffset.UtcNow;
        var roles=squad.Summoned.Select(role=>
        {
            var stats=rules.Project(role);
            return new LocalMercenaryPackets.Member(role.Id,role.Grade,role.Job,role.Branch,stats.Level,stats.Power,
                checked((int)role.Experience),role.ClaimedLevel,ReadyAt:RestUntil(role,now));
        });
        var characters=Members(account,profile,null).Where(c=>c.Level>=100&&c.Id<=int.MaxValue)
            .Select(c=>
            {
                var hero=profile.Hero(c.Id);
                int level=hero is null?1:rules.LevelOf(hero);
                var actor=account.Characters.First(a=>profile.Characters.GetValueOrDefault(a.Id,(uint)a.Id)==c.Id);
                int power=rules.Conquest?.HeroPower(actor,level,rules.LevelPower,now.ToUnixTimeSeconds())??0;
                return new LocalMercenaryPackets.Member((int)c.Id,4,c.Job,c.Grow,level,power,
                    checked((int)(hero?.Experience??0)),hero?.ClaimedLevel??0,c.Name,RestUntil(hero,now));
            });
        var parties=squad.Parties.Where(p=>p.Slot is >=0 and <LocalMercenary.PartyCount).GroupBy(p=>p.Slot)
            .ToDictionary(g=>g.Key,g=>LocalMercenary.WriteParty(g.Last()));
        return LocalMercenaryPackets.State(roles,squad.Capsules,squad.GoldRecruits,squad.FreeRecruit,
            characters,now.ToUnixTimeSeconds(),Daily(now),parties,ConquestView(squad,rules));
    }

    /// <summary>账号材料列表 44。佣兵红宝石的余额存在佣兵存档里，客户端从这个列表读数量。</summary>
    internal static byte[] Materials(LocalAssetsSnapshot assets,int rubies)
    {
        var rows=assets.Items.Where(row=>row.Location==44).Select(LocalAssetsModule.ItemView).ToList();
        uint songs=LocalRaidTrophyModule.Songs(assets);
        if(songs>0)
            rows.Add(new((ushort)Enumerable.Range(0,rows.Count+1).First(slot=>rows.All(row=>row.Slot!=slot)),
                LocalNormalFiend.Song,songs,0,new byte[119]));
        if(rubies>0)
            rows.Add(new((ushort)Enumerable.Range(0,rows.Count+1).First(slot=>rows.All(row=>row.Slot!=slot)),
                LocalAdventureShop.Ruby,(uint)rubies,0,new byte[119]));
        return LocalFatePackets.Collection44(rows.OrderBy(row=>row.Slot).Select(LocalAssetsPackets.ItemRow).ToArray());
    }

    /// <summary>GM 在线改完冒险团后，把能力、佣兵、编队、材料等页面一并重发。</summary>
    internal static async ValueTask ProjectAsync(RouteContext context,LocalAssetsSnapshot assets,LocalMercenaryRules? rules,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalAdventureCommand(ProfileOpcode),token);
        if(effect.Outcome is not LocalAdventureOutcome {Accepted:true,Profile:{} profile} outcome)return;
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),token);
        await Notice(13,Materials(assets,profile.Mercenary.Rubies));
        if(rules is not null)foreach(var row in SquadPackets(outcome.Account,profile,rules))await Notice(row.Op,row.Body);
        await Notice(TraitsStateOpcode,LocalMercenaryPackets.TraitState(profile.RemainingTraitPoints,profile.Arad.Traits));
    }

    private sealed class Handler(LocalMercenaryRules? rules,LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort op=packet.Opcode;
            int arg;
            try{arg=Parse(op,packet.Body);}
            catch(ProtocolException){return await Reject("Malformed");}
            if(op is NameCheckOpcode or NameConfirmOpcode)
            {
                var naming=await context.Session.SubmitAsync(new LocalAdventureNameCommand(ReadName(packet.Body),op==NameConfirmOpcode),token);
                if(naming.Outcome is not LocalAdventureNameOutcome {Accepted:true} named)return await Reject("Name");
                await Ack(NameReply(packet.Body));
                if(op==NameConfirmOpcode&&named.Profile is {} renamed)await SendNameAsync(context,packet.Sequence,named.Account,renamed,token);
                return new("LocalAdventureNameAccepted");
            }
            var command=new LocalAdventureCommand(op,arg,packet.Sequence);
            if(op==QueryOpcode&&world!=null&&context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id!=arg)
            {
                if(await world.VisitAdventureAsync(context.Session,(ushort)arg,context.Proficiency,token) is not {} visible)
                    return await Reject("Actor");
                // 访客只打开目标资料。N1331 会覆盖本人的团名、余额等常驻数据。
                await Ack(QueryReply(visible));
                return new("LocalAdventureVisited");
            }
            if(op is 1798 or 1799 or 1793 or 1794 or 1406 or 1802 or 1803 or 1833 or 1834 or 1835 or 1836)command=command with {Payload=packet.Body.ToArray()};
            var effect=await context.Session.SubmitAsync(command,token);
            if(effect.Outcome is not LocalAdventureOutcome outcome)throw new ProtocolException("Missing adventure outcome");
            if(!outcome.Accepted||outcome.Profile is not {} profile)return await Reject(outcome.Reason,outcome.ErrorCode);
            if(rules!=null)PlanConquest(context.Session,profile.Mercenary,rules);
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
                        .Where(c=>c.Job==selector.Job&&c.Grow==LocalAdventureBook.Branch(selector.Job,selector.Grow)
                            &&c.Awakening>=Math.Max(2,(int)selector.Awakening))
                        .OrderBy(c=>c.Id).ToArray(),LocalChannelInformationPackets.ServerGroup));
                    break;
                case 1491:
                    var recipient=outcome.Account.Selected!;
                    await Notice(37,LocalActorProjection.Experience(context,recipient));
                    // 领取经验还会触发冒险团升级。概览和胶囊面板都使用提交后的同一份累计值。
                    if(await ReadProgressAsync(context.Session,token) is {} updated)
                    {
                        profile=profile with {Experience=updated.Data.Experience,CapsuleExperience=updated.Data.CapsuleExperience};
                        await Notice(ProfileOpcode,Profile(View(outcome.Account,profile,context.Proficiency)));
                        await Notice(ProgressOpcode,updated.Body);
                    }
                    await Ack(LocalMercenaryPackets.Reply(op,true));
                    break;
                case TraitsOpcode:
                    await Notice(TraitsStateOpcode,LocalMercenaryPackets.TraitState(profile.RemainingTraitPoints,profile.Arad.Traits));
                    await Ack(TraitsReply(LocalAdventureAradRules.Index(arg)));
                    break;
                case 1793:
                    await Ack([1]);
                    break;
                case 1833 or 1834 or 1835:
                    if(op==1835)
                    {
                        await Notice(13,LocalAssetsModule.BagPacket(outcome.Assets!));
                        await Notice(13,Materials(outcome.Assets!,profile.Mercenary.Rubies));
                        if(rules is {Challenges.Length:>0})
                            await Notice(1763,ChallengeBody(outcome.Account,profile,rules.Challenges));
                    }
                    await SquadState(1880,1882,1969,1970);
                    await Ack([1]);
                    break;
                case 1798:
                    await SquadState();
                    await Ack([1]);
                    break;
                case 1799:
                    await SquadState(1879);
                    await Ack([1]);
                    break;
                case 1794:
                    await Notice(13,LocalAssetsModule.BagPacket(outcome.Assets!));
                    await SquadState(1880,1882);
                    await Notice(1881,LocalMercenaryPackets.Regions(Daily(DateTimeOffset.UtcNow),profile.Mercenary.Normal.Floors));
                    await Notice(ProfileOpcode,Profile(View(outcome.Account,profile,context.Proficiency)));
                    // 保留实抓主动停止的 15 字节布局。胜利回写新纪录、商人出现、用时、过关硬币与余额。
                    var settlement=outcome.Result!.Settlement;
                    if(settlement?.ShopOpened==true&&profile.Mercenary.Gabriel is {} shop)
                        await Notice(1884,LocalMercenaryPackets.Gabriel(shop.DailyOpens,shop.Item,shop.Purchased,shop.Price));
                    var end=new byte[15];
                    end[0]=1;
                    if(settlement is not null)
                    {
                        end[1]=(byte)(settlement.NewRecord?1:0);end[2]=(byte)(settlement.ShopOpened?1:0);
                        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(7),settlement.Coins);
                    }
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(3),outcome.Result!.AddedTokens);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(end.AsSpan(11),profile.Mercenary.Tokens);
                    await Ack(end);
                    break;
                default:
                    var assets=outcome.Assets!;
                    var result=outcome.Result!;
                    if(op is 1801 or 1406 or 1803)await Notice(13,LocalAssetsModule.BagPacket(assets));
                    if(op!=1406||LocalAdventureShop.Read(packet.Body) is {Template:LocalAdventureShop.Ruby})
                        await Notice(13,Materials(assets,profile.Mercenary.Rubies));
                    if(op!=1406)
                    {
                        await SquadState();
                        if(op!=1801)
                        {
                            await Notice(TraitsStateOpcode,LocalMercenaryPackets.TraitState(profile.RemainingTraitPoints,profile.Arad.Traits));
                            await Notice(1881,LocalMercenaryPackets.Regions(Daily(DateTimeOffset.UtcNow),profile.Mercenary.Normal.Floors));
                        }
                    }
                    if(rules?.Squad is not null&&profile.Mercenary.Gabriel is {} stall&&(op is 1803 or 1804||op==1800&&stall.Open))
                        await Notice(1884,LocalMercenaryPackets.Gabriel(stall.DailyOpens,stall.Open?stall.Item:0,stall.Purchased,stall.Price));
                    if(op is 1805 or 1406 or 1803 || op is 1802 or 1836 && result.AddedTokens>0)
                        await Notice(ProfileOpcode,Profile(View(outcome.Account,profile,context.Proficiency)));
                    await Ack(op==1801?LocalMercenaryPackets.Recruited(result.Draws.Select(d=>
                        (d.Id,d.Grade,d.Job,d.Branch,d.Duplicate))):LocalMercenaryPackets.Reply(op,true,result.AddedTokens));
                    break;
            }
            return new("LocalAdventureAccepted");

            // 角色、佣兵、编队、计数和讨伐状态；only 非空时只发其中几个。
            async ValueTask SquadState(params ushort[] only)
            {
                foreach(var row in SquadPackets(outcome.Account,profile,rules!))
                    if(only.Length==0||only.Contains(row.Op))await Notice(row.Op,row.Body);
            }
            async ValueTask<RouteResult> Reject(string? reason,ushort code=1)
            {
                await Ack(op is NameCheckOpcode or NameConfirmOpcode?LocalEntryPackets.Failure(1)
                    :op is QueryOpcode or CandidatesOpcode?LocalEntryPackets.Failure(7)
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
