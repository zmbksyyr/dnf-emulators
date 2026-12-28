using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAdventureChallenge(ushort Id,ushort Category,byte Tab,int Target);
public sealed record LocalAdventureChallengeProgress(ushort Id,int Progress,bool Completed,long Order);
public static class LocalAdventureBook
{
    // 黑暗武士和缔造者没有普通转职，收藏簿都放在本职业第一个格子。
    public static byte Branch(byte job,byte grow)=>job is 9 or 10?(byte)1:(byte)(grow&15);
    public static bool Matches(LocalCharacter actor,byte job,byte branch,byte minimum)
    {
        byte grow=actor.Gameplay.Progression.GrowType;
        return job<=15&&branch is >=1 and <=5&&minimum is 2 or 3&&actor.Job==job
            &&Branch(job,grow)==branch&&(grow>>4)>=minimum&&(grow>>4)<=3;
    }
}

public sealed record LocalAdventureProfile(string Name,uint Created,long Experience,ulong CapsuleExperience,
    LocalMercenaryState Mercenary,string? Version=null)
{
    // Cumulative account thresholds exposed by the reference adventure view.
    public static ImmutableArray<long> LevelStarts {get;}=
    [
        0,500000000,1030000000,1591800000,2187308000,2818546480,3487659268,4196918824,4948733953,5745657990,
        6590397469,7485821317,8434970596,9441068831,10507532961,11637984938,12836264034,14106439876,15452826268,16879995844,
        18392795595,19996363331,21696145131,23497913839,25407788669,27432255989,29578191348,31852882829,34264055799,36819899147,
        39529093096,42400838682,45444889003,48671582343,52091877284,61707959337,79311467278,106899257579,146468186712,198018254677
    ];

    public ImmutableArray<LocalAdventureChallengeProgress> Challenges {get;init;}=[];
    public ushort FeaturedChallenge {get;init;}
    public uint Honor {get;init;}
    public uint Valor {get;init;}
    /// <summary>不足 1 个骁勇结晶的冒险团经验余数；Valor 已经折算到当前 Experience。</summary>
    public long ValorRemainder {get;init;}
    public uint Days {get;init;}
    public LocalAdventureArad Arad {get;init;}=new();
    public int RemainingTraitPoints=>(int)Math.Max(0L,LevelStarts.Count(start=>start<=Experience)-Arad.Points);
    public ImmutableDictionary<uint,uint> Purchases {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    /// <summary>远征文档 Month（yyyyMM）：Purchases 只算这个月的限购。</summary>
    public int PurchaseMonth {get;init;}
    public int Level=>Math.Max(1,LevelStarts.Count(start=>start<=Experience));
    public ImmutableDictionary<(byte Job,byte Branch),uint> Selections {get;init;}=ImmutableDictionary<(byte,byte),uint>.Empty;
    public ImmutableDictionary<ushort,uint> Characters {get;init;}=ImmutableDictionary<ushort,uint>.Empty;
    public ImmutableDictionary<uint,string> Creations {get;init;}=ImmutableDictionary<uint,string>.Empty;
    public LocalMercenaryRole? Hero(uint id)=>Mercenary.Roles.FirstOrDefault(r=>r.Grade==4&&r.Character==id
        &&(r.Creation==null||r.Creation==Creations.GetValueOrDefault(id)));
    public static LocalAdventureProfile Default(LocalAccountSnapshot account)
    {
        uint since=account.Characters.Select(c=>c.Created).DefaultIfEmpty().Min();
        var date=DateTimeOffset.FromUnixTimeSeconds(since).ToOffset(TimeSpan.FromHours(8));
        return new(LocalAdventureName.Placeholder,since==0?0u:(uint)(date.Year*10000+date.Month*100+date.Day),0,0,new());
    }
}

public interface ILocalAdventureStore
{
    /// <summary>登录时把连续登录、骁勇结晶累计和当日远征属性写回远征文档；没有变化时不写。</summary>
    Task<bool> ObserveAdventureAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)=>Task.FromResult(false);
    /// <summary>名单阶段读取，不要求已选角色；没有原生存档时返回 null。</summary>
    Task<LocalAdventureProfile?> ReadAdventureRosterAsync(LocalAccountSnapshot account,CancellationToken token)=>Task.FromResult<LocalAdventureProfile?>(null);
    /// <summary>登记冒险团名称；preview 只检查。已命名的账号只接受原名。</summary>
    Task<bool> FeatureChallengeAsync(LocalAccountSnapshot account,ushort category,ImmutableArray<LocalAdventureChallenge> challenges,
        CancellationToken token)=>Task.FromResult(false);
    Task<bool> NameAdventureAsync(LocalAccountSnapshot account,string name,bool preview,DateTimeOffset now,CancellationToken token)=>Task.FromResult(false);
    Task<LocalAdventureProgress?> ReadAdventureProgressAsync(LocalAccountSnapshot account,CancellationToken token);
    Task<(LocalAdventureProfile Profile,LocalAssetsSnapshot? Assets)> ReadAdventureAsync(LocalAccountSnapshot account,
        bool inventory,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAdventureAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAdventurePlan plan,CancellationToken token);
}

public readonly record struct LocalAdventureProgress(long Experience,ulong CapsuleExperience,string Name="");
/// <summary>与本版 etc/adventurersystem/adventurersystem2018.etc 的胶囊限制及客户端领取按钮一致。</summary>
public static class LocalAdventureGrowthCapsule
{
    public const ulong Unit=11691495,Reward=1000000;
    public const int MaxCount=10,MinimumLevel=50,MaximumLevel=94;
    public static ulong Units(ulong experience)=>Math.Min(MaxCount,experience/Unit);
    public static uint Preview(ulong experience)=>(uint)(Units(experience)*Reward);
}
public sealed record LocalAdventureProgressCommand(long Epoch,ushort Character,long Revision,long Selection):SessionCommand;
public sealed record LocalAdventureCommand(ushort Opcode,int Argument=0,ushort Sequence=0):SessionCommand
{
    // 小队编队/开战需要原始请求体。
    public byte[] Payload {get;init;}=[];
}
public sealed record LocalAdventureReceipt(ushort Character,long Selection,ImmutableArray<LocalAdventureCommand> Recent):IModuleState;
public sealed record LocalAdventureOutcome(bool Accepted,LocalAccountSnapshot Account,LocalAdventureProfile? Profile=null,
    LocalAssetsSnapshot? Assets=null,LocalMercenaryResult? Result=null,LocalAdventureReceipt? Receipt=null,
    string? Reason=null):IModuleOutcome
{
    public ImmutableArray<LocalAdventureChallenge> Challenges {get;init;}=[];
    public LocalMercenaryRules? ConquestRules {get;init;}
    public LocalAdventureProgress? Progress {get;init;}
    /// <summary>C1406 失败时给客户端的提示码；其他请求不用。</summary>
    public ushort ErrorCode {get;init;}=1;
    public string Status=>Accepted?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Receipt is null?[]:[Account,Assets!,Receipt];
}

// The private constructor keeps the draw and its exact wallet delta together. Revalidation never draws a second time.
public sealed class LocalAdventurePlan
{
    public LocalAdventureProfile Before {get;}
    public LocalAdventureCommand Command {get;}
    public LocalMercenaryResult Result {get;}
    public LocalAssetsSnapshot Assets {get;}
    public LocalAdventureArad? Arad {get;}
    /// <summary>商店购买：扣完的骁勇/荣耀、本月购买次数和月份；冒险硬币扣在 Result.State.Tokens。</summary>
    public LocalAdventureShopChange? Shop {get;private init;}
    /// <summary>加百利购买、讨伐领奖：资产变化来自发放入包。</summary>
    public bool ItemGrant {get;private init;}
    public ImmutableArray<LocalAdventureChallengeProgress> Challenges {get;private init;}=[];
    /// <summary>C1491 成长胶囊：角色换到 next（等级/经验/技能随之推进），并从累计胶囊经验中扣掉 CapsuleSpent。</summary>
    public LocalCharacter? NextCharacter {get;private init;}
    public ulong? CapsuleSpent {get;private init;}
    public bool AradChanged=>Arad is not null&&!Arad.Traits.SequenceEqual(Before.Arad.Traits);
    private LocalAdventurePlan(LocalAdventureProfile before,LocalAdventureCommand command,LocalMercenaryResult result,
        LocalAssetsSnapshot assets,LocalAdventureArad? arad)
        =>(Before,Command,Result,Assets,Arad)=(before,command,result,assets,arad);
    internal static LocalAdventurePlan? Create(LocalAccountSnapshot account,LocalAdventureProfile profile,
        LocalAssetsSnapshot before,LocalAdventureCommand command,LocalMercenaryRules? rules,DateTimeOffset now,
        ILocalProgressionCatalog? progression=null,ILocalSkillCatalog? skills=null)
    {
        if(command.Opcode==LocalAdventureAradRules.Opcode)
        {
            var arad=LocalAdventureAradRules.Apply(profile.Arad,command.Argument,profile.Level);
            if(arad is null)return null;
            var unchanged=new LocalMercenaryResult(profile.Mercenary,checked((uint)before.Gold),0,[]);
            return new(profile,command,unchanged,before,arad);
        }
        if(rules is null)return null;
        if(command.Opcode==1491)
        {
            if(progression is null||skills is null||command.Payload.Length!=0)return null;
            var character=account.Selected;
            if(character is null||character.Level is <LocalAdventureGrowthCapsule.MinimumLevel or >LocalAdventureGrowthCapsule.MaximumLevel)return null;
            ulong units=LocalAdventureGrowthCapsule.Units(profile.CapsuleExperience);
            if(units==0)return null;
            var change=LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,
                character.Gameplay.Progression,LocalAdventureGrowthCapsule.Preview(profile.CapsuleExperience),progression);
            var gameplay=LocalSkillBuilds.ApplyProgression(character.Gameplay,change.Progression);
            if(change.Level!=character.Level)
                gameplay=LocalSkillsRules.Advance(character.Job,change.Level,gameplay,change.Progression.GrowType,skills);
            var next=character with {Level=change.Level,Stats=change.Stats,Gameplay=gameplay};
            var assets=LocalAssetsRules.PlanChange(account,before,[],[],new(),nextCharacter:next);
            return new(profile,command,new LocalMercenaryResult(profile.Mercenary,checked((uint)before.Gold),0,[]),assets,null)
                {NextCharacter=next,CapsuleSpent=units*LocalAdventureGrowthCapsule.Unit};
        }
        if(command.Opcode==1803)
        {
            if(command.Payload.Length<4)return null;
            uint item=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(command.Payload);
            var g=profile.Mercenary.Gabriel;
            if(g is null||LocalGabrielRules.Buy(g,item) is not {} bought)return null;
            if(!rules.GabrielItems.TryGetValue(item,out var box))return null;
            int price=g.Price;
            if(price<0||profile.Mercenary.Normal.Tokens<price)return null;
            var nextState=profile.Mercenary with {Gabriel=bought,
                Normal=profile.Mercenary.Normal with {Tokens=profile.Mercenary.Normal.Tokens-price}};
            LocalAssetsSnapshot assets;
            try{assets=LocalAssetMutations.PlanGrant(account,before,LocalGiftBoxRules.Grant(box,1,now));}
            catch(InvalidDataException){return null;}
            return new(profile,command,new(nextState,checked((uint)before.Gold),0,[]),assets,null){ItemGrant=true};
        }
        if(command.Opcode==1406&&LocalAdventureShop.Read(command.Payload) is {Template:not LocalAdventureShop.Ruby})
        {
            var shop=LocalAdventureShop.Plan(account,profile,before,command.Payload,rules,now);
            if(shop is not {} planned)return null;
            return new(profile,command,new(planned.Mercenary,checked((uint)before.Gold),0,[]),planned.Assets,null){Shop=planned.Change};
        }
        var state=command.Opcode is 1833 or 1834 or 1835?LocalMercenary.Current(profile.Mercenary,now):profile.Mercenary;
        var owned=profile.Characters;
        // N1880 也会列出尚未使用过胶囊的满级角色。第一次喂养或普通战斗胜利时一起落库。
        bool RegisterHero(uint id,bool allowCreate)
        {
            var hero=account.Characters.FirstOrDefault(c=>owned.GetValueOrDefault(c.Id)==id);
            if(hero is not {Level:LocalProgressionRules.MaximumLevel}||!profile.Creations.TryGetValue(id,out var creation))return false;
            if(profile.Hero(id)!=null)return true;
            if(!allowCreate||state.Roles.Any(r=>r.Character==id)||id>int.MaxValue-LocalSquadParty.CharacterBase)return false;
            int branch=hero.Gameplay.Progression.GrowType&15;
            var template=rules.Pool.FirstOrDefault(t=>t.Job==hero.Job&&t.Branch==branch);
            if(template==null)return false;
            var role=new LocalMercenaryRole((int)(LocalSquadParty.CharacterBase+id),template.CharacterId,hero.Job,template.Branch,4)
                {Character=id,Creation=creation};
            state=state with {Roles=state.Roles.Add(role)};
            return true;
        }
        if(command.Opcode is 1833 or 1834 or 1835)
        {
            var payload=command.Payload;
            if(rules.Conquest is not {} conquest||payload.Length!=(command.Opcode==1833?104:8))return null;
            int area=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(payload);
            int dungeon=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4));
            if(!conquest.Stages.TryGetValue(dungeon,out var stage)||stage.Area!=area)return null;
            bool claim=command.Opcode==1835;
            LocalMercenaryState? next;
            if(command.Opcode==1833)
            {
                var members=LocalConquestCatalog.Seats(payload,stage.Seats);
                if(members.IsEmpty)return null;
                foreach(var member in members.Where(m=>m>LocalSquadParty.CharacterBase))
                    if(!RegisterHero((uint)(member-LocalSquadParty.CharacterBase),true))return null;
                next=conquest.Start(state,rules,stage,members,account,profile,now);
            }
            else next=conquest.Stop(state,stage,now.ToUnixTimeSeconds(),claim);
            if(next==null)return null;
            // 同一事务写入红宝石、两种奖励、周次数和队伍移除。背包放不下时保留待领取记录。
            var assets=claim?LocalAssetMutations.PlanGrant(account,before,
                LocalGiftBoxRules.Grant(stage.Reward,stage.Quantity,now),LocalGiftBoxRules.Grant(stage.Box,1,now)):before;
            return new(profile,command,new(next,checked((uint)before.Gold),0,[]),assets,null)
                {ItemGrant=claim,Challenges=claim?conquest.Progress(profile,next.Conquest!,stage.Dungeon):[]};
        }
        if(command.Opcode==1794&&command.Argument==1&&state.Normal.Run is {} active)
            foreach(long member in active.Members.Where(m=>m>LocalSquadParty.CharacterBase))
                if(!RegisterHero(checked((uint)(member-LocalSquadParty.CharacterBase)),true))return null;
        if(command.Opcode is 1802 or 1836 && command.Payload.Length>=9)
        {
            uint id=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(command.Payload.AsSpan(1));
            if(id is not (0 or uint.MaxValue)&&!RegisterHero(id,command.Opcode==1802))return null;
        }
        var squad=new LocalSquadContext(account.OwnerGuid.ToString("N"),owned.GetValueOrDefault(account.Selected!.Id,account.Selected.Id),
            account.Characters.Select(c=>owned.GetValueOrDefault(c.Id,(uint)c.Id)).ToImmutableHashSet());
        var result=LocalMercenary.Apply(state,command.Opcode,command.Argument,checked((uint)before.Gold),now,rules,payload:command.Payload,squad:squad);
        if(result is null)return null;
        return new(profile,command,result,before with {Gold=result.Gold},null);
    }
}

public sealed class LocalAdventureExecutor(ILocalAdventureStore store,LocalMercenaryRules? rules,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,ILocalProgressionCatalog? progression=null,ILocalSkillCatalog? skills=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalAdventureNameCommand naming)
        {
            var owner=context.Snapshot.Get<LocalAccountSnapshot>();
            if(owner is null||!LocalEntryRules.Owns(owner,context.SessionId))
                return new("LocalAdventureName",new LocalAdventureNameOutcome(false,owner??LocalAccountSnapshot.Empty(context.SessionId),null));
            bool accepted=true;
            LocalAdventureNamePending? pending=null;
            if(naming.Name is {} name)
            {
                accepted=LocalAdventureName.Valid(name)
                    &&(!naming.Confirm||context.Snapshot.Get<LocalAdventureNamePending>()?.Name==name)
                    &&await store.NameAdventureAsync(owner,name,!naming.Confirm,clock?.Invoke()??DateTimeOffset.UtcNow,token);
                pending=new(accepted&&!naming.Confirm?name:null);
            }
            return new("LocalAdventureName",new LocalAdventureNameOutcome(accepted,owner,
                await store.ReadAdventureRosterAsync(owner,token),pending));
        }
        if(command is not (LocalAdventureCommand or LocalAdventureProgressCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalAdventure",new LocalAdventureOutcome(false,account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character
            ||account.Phase is not (LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady))return Reject("Selection");
        var channel=context.Snapshot.Get<LocalChannelState>();
        long selection=channel?.SelectionGeneration??0;
        try
        {
            if(command is LocalAdventureProgressCommand refresh)
            {
                if(refresh.Epoch!=account.Epoch||refresh.Character!=character.Id||refresh.Revision!=character.Revision
                    ||refresh.Selection!=selection)return Reject("Selection");
                var progress=await store.ReadAdventureProgressAsync(account,token);
                token.ThrowIfCancellationRequested();
                if(progress is not {Experience:>=0})return Reject("Unavailable");
                return new("LocalAdventure",new LocalAdventureOutcome(true,account){Progress=progress});
            }
            var request=(LocalAdventureCommand)command;
            if(request.Opcode==1723)
            {
                if(account.Phase!=LocalEntryPhase.TownReady||rules is null||request.Argument is <=0 or >short.MaxValue
                    ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                    ||!await store.FeatureChallengeAsync(account,(ushort)request.Argument,rules.Challenges,token))return Reject("Challenge");
                return new("LocalAdventure",new LocalAdventureOutcome(true,account));
            }
            bool overview=request.Opcode is 1331 or 1395 or 1468;
            bool traits=request.Opcode==LocalAdventureAradRules.Opcode;
            if(request.Opcode==1395&&request.Argument!=character.Id)return Reject("Actor");
            if(!overview&&(request.Opcode is not (1491 or 1800 or 1801 or 1805 or 1406 or 1793 or 1794 or 1798 or 1799 or 1802 or 1803 or 1804 or 1833 or 1834 or 1835 or 1836 or LocalAdventureAradRules.Opcode)
                ||!traits&&rules is null
                ||account.Phase!=LocalEntryPhase.TownReady
                ||channel?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel
                ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true))return Reject("Scene");
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            if(request.Opcode==1331)await store.ObserveAdventureAsync(account,now,token);
            var (profile,assets)=await store.ReadAdventureAsync(account,!overview,token);
            token.ThrowIfCancellationRequested();
            if(profile.Mercenary.Conquest!=null&&rules?.Conquest is {} conquest)
                profile=profile with {Mercenary=conquest.Advance(LocalMercenary.Current(profile.Mercenary,now),account.OwnerGuid,now.ToUnixTimeSeconds())};
            if(overview)return new("LocalAdventure",new LocalAdventureOutcome(true,account,
                profile with {Mercenary=LocalMercenary.Current(profile.Mercenary,now)}){Challenges=rules?.Challenges??[],ConquestRules=rules});
            if(assets is null||profile.Version is null)return Reject("Unavailable");
            var history=context.Snapshot.Get<LocalAdventureReceipt>();
            ImmutableArray<LocalAdventureCommand> recent=history?.Character==character.Id&&history.Selection==selection?history.Recent:[];
            // A delayed retry may follow other successful spends. Sequences wrap and are local to the selection.
            if(request.Opcode is 1406 or 1491 or 1801 or 1802 or 1793 or 1794 or 1833 or 1834 or 1835)
            {
                // Payload 是字节数组，按内容比较；否则带包体的商店购买永远判不出重复。
                if(recent.Any(r=>r.Opcode==request.Opcode&&r.Argument==request.Argument&&r.Sequence==request.Sequence
                    &&r.Payload.AsSpan().SequenceEqual(request.Payload)))return Reject("Repeated");
                if(recent.Length>=16)recent=recent.RemoveAt(0);
                recent=recent.Add(request);
            }
            var receipt=new LocalAdventureReceipt(character.Id,selection,recent);
            var plan=LocalAdventurePlan.Create(account,profile,assets,request,rules!,now,progression,skills);
            if(plan is null)return new("LocalAdventure",new LocalAdventureOutcome(false,account,Reason:"Requirements")
                {ErrorCode=request.Opcode==1406?LocalAdventureShop.FailureCode(profile,request.Payload,rules!,now):(ushort)1});
            var result=plan.Result;
            var next=profile with {Mercenary=result.State,Arad=plan.Arad??profile.Arad};
            if(!plan.Challenges.IsEmpty)
                next=next with {Challenges=[..plan.Challenges.Concat(profile.Challenges).DistinctBy(row=>row.Id).OrderBy(row=>row.Id)]};
            if(plan.Shop is {} bought)next=next with {Valor=bought.Valor,Honor=bought.Honor,Purchases=bought.Purchases,PurchaseMonth=bought.Month};
            if(plan.CapsuleSpent is {} spent)next=next with {CapsuleExperience=profile.CapsuleExperience-spent};
            if(traits&&!plan.AradChanged)
                return new("LocalAdventure",new LocalAdventureOutcome(true,account,next,assets,result));
            if(request.Opcode==1800||request.Opcode==1805&&result.State.LoginDay==profile.Mercenary.LoginDay)
                return new("LocalAdventure",new LocalAdventureOutcome(true,account,next,assets,result));
            var write=await store.PrepareAdventureAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.NextCharacter??character,plan.Assets);
                var success=new LocalAdventureOutcome(true,write.ProposedAccount,next,write.ProposedAssets,result,receipt);
                return new("LocalAdventure",Prepared:new Prepared(write,success,Reject("Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException){return Reject("Persistence");}
        catch(InvalidDataException){return Reject("InvalidAdventureData");}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalAdventureOutcome success,CommandEffect failure):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalAdventure",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return failure;}
        }
        public void Dispose()=>write.Dispose();
    }
}
