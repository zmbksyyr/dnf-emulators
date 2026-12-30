using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>每局的基础权重，单位为百万分之一。随入场收据保存，不由死亡时的 GM 倍率反推。</summary>
public sealed record LocalWisdomBaseRates(uint Epic,uint Mythic,string Source,uint Product=0)
{
    public void Validate()
    {
        if(Source is not ("pvf" or "server")||(ulong)Epic+Mythic+Product>LocalWisdomRules.Denominator)
            throw new InvalidDataException("Invalid guidance equipment base rates");
    }
}

/// <summary>入场时生效的畅玩探索增益。Kind 是 PVF [reward buff type info] 的编号；Value 随种类不同：3 为职业，5 为套装编号，6 为持有次数。</summary>
public readonly record struct LocalWisdomBuff(byte Kind,int Value=0)
{
    public const byte Armor=1,Accessory=2,Weapon=3,ExtraEpic=4,EpicSet=5,Mythic=6;
    // PVF [mythology drop bonus]，每持有一次加这么多。PVF 没写单位，这里按万分比（相对加 2%）处理，没有成品服依据。
    public const int MythicBonus=200,MythicBonusScale=10_000;
    public bool Valid=>Kind switch
    {
        0 or Armor or Accessory or ExtraEpic=>Value==0,
        Weapon=>Value is >=0 and <16,
        EpicSet=>LocalWiseDnfLifeRules.SetCode(Value)!=0,
        Mythic=>Value is >0 and <=byte.MaxValue,
        _=>false
    };
    /// <summary>出对应史诗才扣次，神话几率增益只看持有数量。</summary>
    public bool Consumable=>Kind is >=Armor and <=EpicSet;
}
public sealed record LocalEndGuideGuest(uint Code,byte Level,int X,int Y,int Z,LocalDungeonDropReward Reward);
public sealed record LocalWisdomReward(string Policy,string Hash,uint Outcome,byte Pool,LocalDungeonDropReward? Reward)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalEndGuideGuest? EndGuideGuest {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? GuestEpicPercent {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public int? GuestMythicPercent {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PillarRewards {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DoubleEpic {get;init;}
    /// <summary>畅玩探索“获得指定套装”增益：史诗只从这一套里出，0 为不限。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int EpicSet {get;init;}
    /// <summary>追击药水在本局给每个目标怪物增加的出现权重。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint PursuitBonus {get;init;}
    /// <summary>除指定套装外的畅玩探索增益。指定套装沿用 EpicSet，旧收据照常可读。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public byte BuffKind {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int BuffValue {get;init;}
    /// <summary>“额外获得1个史诗”增益多出的那一件，只在本局出史诗时有。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonDropReward? ExtraEpic {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public LocalWisdomBuff Buff=>EpicSet!=0?new(LocalWisdomBuff.EpicSet,EpicSet):new(BuffKind,BuffValue);
    // 入场只冻结池和候选物品。额外史诗可能与第一件相同，需要两个不同的落地对象。
    public bool BuffDropped(ImmutableArray<LocalDungeonGroundDrop> drops)
    {
        if(Pool!=2||!Buff.Consumable||Reward is null)return false;
        var first=drops.FirstOrDefault(row=>row.Reward==Reward);
        return first is not null&&(Buff.Kind!=LocalWisdomBuff.ExtraEpic
            ||drops.Any(row=>row.ObjectKey!=first.ObjectKey&&row.Reward==ExtraEpic));
    }
    /// <summary>开局时的史诗、神话掉率百分比，空为原规则。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? EpicPercent {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? MythicPercent {get;init;}
    /// <summary>热更新：该角色进入本局时生效的史诗掉率倍率（null = 1 倍原规则）。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public double? EpicRateMultiplier {get;init;}
    /// <summary>热更新：该角色进入本局时生效的智慧引导四项概率 [史诗, 神话, 智慧产物, 未命中]；null 为原规则。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double[]? WisdomRates {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalWisdomBaseRates? BaseRates {get;init;}
    public ImmutableArray<LocalDungeonDropReward> NormalMaterials {get;init;}=[];
    public ImmutableArray<LocalDungeonDropReward> AdventureMaterials {get;init;}=[];
}
public interface ILocalWisdomEquipmentCatalog
{
    string Hash {get;}
    LocalWisdomReward PlanWatcher(uint seed,LocalWisdomBuff buff,int epicPercent,int mythicPercent,double epicMultiplier,uint pursuitBonus=0)
        =>throw new InvalidDataException("This reward catalog does not support the Watcher of Crack");
    LocalWisdomReward PlanEndGuide(uint seed,int epicPercent=100,int mythicPercent=100,uint pursuitBonus=0)=>throw new InvalidDataException("This reward catalog does not support End Guide");
    LocalWisdomReward Plan(uint seed);
    LocalWisdomReward Plan(uint seed,bool doubleEpic)=>doubleEpic
        ?throw new InvalidDataException("This reward catalog does not support Wisdom potions"):Plan(seed);
    LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff)=>buff.Kind!=0
        ?throw new InvalidDataException("This reward catalog does not support exploration buffs"):Plan(seed,doubleEpic);
    LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff,int epicPercent,int mythicPercent)=>Plan(seed,doubleEpic,buff);
    LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff,int epicPercent,int mythicPercent,double epicMultiplier)
        =>Plan(seed,doubleEpic,buff,epicPercent,mythicPercent);
    LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff,int epicPercent,int mythicPercent,double epicMultiplier,double[]? wisdomRates)
        =>Plan(seed,doubleEpic,buff,epicPercent,mythicPercent,epicMultiplier);
}
public sealed record LocalWisdomEntryInput(string Policy,Guid Owner,long Epoch,ushort Character,Guid Run,uint Dungeon,
    string ResourceHash,uint Variant,byte Difficulty,uint TicketCount,uint Seed,LocalWisdomReward Reward,ImmutableArray<LocalAssetDebit> Debits)
{
    /// <summary>入场时开着“免入场材料”，没有扣门票。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Free {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int WatcherGaugeCost {get;init;}
}
/// <summary>Count 为 0 表示持有即可、进图不消失的无限通行证。</summary>
public sealed record LocalWisdomPass(uint Item,uint Count);
// A confirmed retry may go straight to C16. This session-only marker replaces
// C15 for exactly the same choice and never supplies a run, fee or reward.
internal sealed record LocalWisdomRetry(long Selection,ushort Town,ushort Area,byte Difficulty,uint Dungeon)
{
    internal bool Matches(LocalChannelState? channel,LocalCharacter actor,LocalDungeonEnterCommand request)=>
        (channel is null||channel.Kind==LocalChannelKind.Town)&&(channel?.SelectionGeneration??0)==Selection
        &&actor.Town==Town&&actor.Area==Area&&request.Dungeon==Dungeon
        &&request.NormalOptions&&!request.TrainingOptions&&request.ChallengeStage==0&&request.Difficulty==Difficulty;
}
public static partial class LocalWisdomRules
{
    public const uint Dungeon=100000151,Ticket=10312874;
    public const int Gate=182;
    public const string Policy="Wisdom/explicit-replica-equipment-and-material-reference;not-native-probability/v1";
    public const string RewardsUnavailable="智慧引导掉落资源不可用，当前禁止入场，不会扣除门票和疲劳。";
    // 没有 BaseRates 的历史收据按原始区间复验。
    public const uint Denominator=1_000_000,Mythic=600,Epic=100_000,Product=1_000;
    public static byte Pool(uint outcome,bool doubleEpic=false,int epicPercent=100,int mythicPercent=100,int mythicBuffs=0,double epicMultiplier=1,double[]? wisdomRates=null,
        LocalWisdomBaseRates? baseRates=null)
    {
        if(outcome>=Denominator)throw new InvalidDataException("Wisdom draw exceeds its bound");
        if(wisdomRates is {Length:4})
        {
            var limits=LocalHotUpdateRules.WisdomThresholds(wisdomRates.ToImmutableArray());
            if(outcome<limits[0])return 3;
            if(outcome<limits[1])return 2;
            if(outcome<limits[2])return 1;
            return 0;
        }
        ulong mythic=baseRates is not null&&mythicPercent==LocalPlayPolicy.GuaranteedMythic?Denominator:
            Math.Min(Denominator,LocalPlayPolicy.Scale(baseRates?.Mythic??Mythic,mythicPercent,Denominator)
                *(ulong)(LocalWisdomBuff.MythicBonusScale+LocalWisdomBuff.MythicBonus*mythicBuffs)/LocalWisdomBuff.MythicBonusScale);
        ulong baseEpic=LocalPlayPolicy.Scale(baseRates?.Epic??Epic,epicPercent,Denominator);
        double multiplied=baseEpic*(double.IsFinite(epicMultiplier)&&epicMultiplier>0?epicMultiplier:1d);
        ulong epic=(ulong)Math.Min(Denominator-mythic,Math.Round(multiplied,MidpointRounding.AwayFromZero));
        uint product=baseRates?.Product??Product;
        if(outcome<mythic)return 3;
        if(outcome<mythic+epic)return 2;
        if(outcome<mythic+epic+product)return 1;
        // Only convert formerly empty draws; keep mythic and product rolls unchanged.
        return doubleEpic&&outcome<mythic+2*epic+product?(byte)2:(byte)0;
    }
    public static bool Same(LocalWisdomReward a,LocalWisdomReward b)=>a.Policy==b.Policy&&a.Hash==b.Hash&&a.Outcome==b.Outcome&&a.PillarRewards==b.PillarRewards
        &&a.EndGuideGuest==b.EndGuideGuest&&a.GuestEpicPercent==b.GuestEpicPercent&&a.GuestMythicPercent==b.GuestMythicPercent
        &&a.BaseRates==b.BaseRates&&a.PursuitBonus==b.PursuitBonus&&a.DoubleEpic==b.DoubleEpic&&a.Buff==b.Buff&&a.ExtraEpic==b.ExtraEpic&&a.EpicPercent==b.EpicPercent&&a.MythicPercent==b.MythicPercent&&a.EpicRateMultiplier==b.EpicRateMultiplier
        &&(a.WisdomRates is null?b.WisdomRates is null:a.WisdomRates.SequenceEqual(b.WisdomRates??[]))&&a.Pool==b.Pool&&a.Reward==b.Reward&&a.NormalMaterials.SequenceEqual(b.NormalMaterials)&&a.AdventureMaterials.SequenceEqual(b.AdventureMaterials);
    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||!Supported(run.Definition?.Id)||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||run.Death is not null
            ||run.Room is not {} room||!LocalDungeonCombatRules.RoomCleared(run,room))throw new InvalidDataException("Wisdom has no committed clear");
        RequireEntry(assets,run);
        ushort first=LocalDungeonNavigation.ActorBase(run),boss=0;bool clear=false;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            ushort actor=checked((ushort)(first+i));
            clear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).DungeonCleared;
            if(room.Monsters[i].HellPhase==3||IsWatcherBoss(run.Definition,room.Monsters[i]))boss=actor;
        }
        if(!clear||boss==0)throw new InvalidDataException("Wisdom clear is absent from its retained pillar death receipts");
        return boss;
    }
    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.Definition is not {WisdomReward:{} reward} definition||!Supported(definition.Id)
            ||!assets.Receipts.TryGetValue($"wisdom-entry:{run.RunId:N}",out var receipt)||receipt.Key!=$"wisdom-entry:{run.RunId:N}"||receipt.Result!="admitted"
            ||receipt.Revision<=0||receipt.Revision>assets.Revision)throw new InvalidDataException("Wisdom has no committed admission");
        var input=JsonSerializer.Deserialize<LocalWisdomEntryInput>(receipt.Input)??throw new InvalidDataException("Wisdom admission input is absent");
        if(input.Policy!=Policy||input.Owner!=run.Owner||input.Epoch!=run.Epoch||input.Character!=run.CharacterId||input.Run!=run.RunId
            ||input.Dungeon!=definition.Id||input.ResourceHash!=definition.ResourceHash||input.Variant!=definition.ResourceVariant
            ||input.Difficulty!=definition.Difficulty||input.TicketCount!=definition.EntryTicketCount||input.Seed!=run.Seed
            ||input.WatcherGaugeCost!=definition.WatcherGaugeCost
            ||JsonSerializer.Serialize(input.Reward)!=JsonSerializer.Serialize(reward)||input.Debits.IsDefault||input.Debits.IsEmpty!=input.Free
            ||input.Debits.Any(row=>row.Count==0||row.Expected is not {} item||row.InstanceId==Guid.Empty||row.InstanceId!=item.InstanceId
                ||item.Location!=0||row.Count>item.Count))
            throw new InvalidDataException("Wisdom admission differs from its retained run and ticket cost");
        if(input.Free)return;
        uint itemId=input.Debits[0].Expected!.Template.TemplateId;
        bool stones=IsStone(itemId,definition.WisdomStones);
        uint count=stones?input.TicketCount:definition.WisdomPasses.SingleOrDefault(pass=>pass.Item==itemId)?.Count??0;
        if(count==0||input.Debits.Any(row=>stones?!IsStone(row.Expected!.Template.TemplateId,definition.WisdomStones):row.Expected!.Template.TemplateId!=itemId)
            ||input.Debits.Sum(row=>(long)row.Count)!=count)
            throw new InvalidDataException("Wisdom admission has an unsupported stone or native pass debit");
    }
    public static void Validate(LocalWisdomReward reward)
    {
        if(reward.WisdomRates is {} rates)LocalHotUpdateRules.NormalizeWisdomRates(rates);
        reward.BaseRates?.Validate();
        if(reward.EndGuideGuest is {} guest)
        {
            LocalDungeonDropRules.ValidateReward(guest.Reward);
            if(guest.Code is not (>=109013265 and <=109013269 or 109013271)||guest.Level!=135
                ||guest.Reward is not {Gold:0,Template:{} template,StackCount:<=1}
                ||(guest.Code==109013271)!=(guest.Reward.Mythology is not null)
                ||template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)&&template.TemplateId!=10316033)
                throw new InvalidDataException("End Guide guest differs from its reward pool");
        }
        if(reward.Policy!=Policy||reward.Hash.Length!=64||!reward.Hash.All(Uri.IsHexDigit)||reward.Pool!=Pool(reward.Outcome,reward.DoubleEpic,reward.EpicPercent??100,reward.MythicPercent??100,
                reward.Buff.Kind==LocalWisdomBuff.Mythic?reward.Buff.Value:0,reward.EpicRateMultiplier??1d,reward.WisdomRates,reward.BaseRates)
            ||(reward.Pool==0)!=(reward.Reward is null))throw new InvalidDataException("Wisdom reward lacks its frozen probability source");
        if(reward.Reward is {} item)
        {
            LocalDungeonDropRules.ValidateReward(item);
            if(item.Gold!=0||item.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||(reward.Pool==3)!=(item.Mythology is not null))throw new InvalidDataException("Wisdom equipment pool and rarity differ");
        }
        if(!reward.Buff.Valid||reward.EpicSet!=0&&(reward.BuffKind!=0||reward.BuffValue!=0)
            ||(reward.ExtraEpic is not null)!=(reward.Buff.Kind==LocalWisdomBuff.ExtraEpic&&reward.Pool==2))
            throw new InvalidDataException("Wisdom reward differs from its exploration buff");
        if(reward.ExtraEpic is {} extra)
        {
            LocalDungeonDropRules.ValidateReward(extra);
            if(extra.Gold!=0||extra.Mythology is not null||extra.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                throw new InvalidDataException("Wisdom extra epic is not ordinary equipment");
        }
        if(reward.NormalMaterials.IsDefault||reward.AdventureMaterials.IsDefault||reward.NormalMaterials.Length>6||reward.AdventureMaterials.Length>6)
            throw new InvalidDataException("Wisdom material plan is incomplete");
        foreach(var material in reward.NormalMaterials.Concat(reward.AdventureMaterials))LocalDungeonDropRules.ValidateReward(material);
    }
    public static ImmutableArray<LocalAssetDebit> EntryDebits(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes=default)
        =>TryEntryDebits(assets,count,passes,out var debits)?debits:throw new InvalidDataException("Not enough time guide stones for Wisdom entry");
    /// <summary>结算后能否直接再打一局：有疲劳，且门票或通行证够付同一难度。</summary>
    public static bool CanRetry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonDefinition definition,DateTimeOffset now)
        =>definition.EntryTicketCount>0&&(LocalPlayPolicy.Current.Fatigue==0||LocalProgressionRules.RefreshFatigue(account.Selected!.Gameplay.Progression,now).Fatigue!=0)
            &&account.Selected!.Gameplay.Progression.WatcherGauge>=definition.WatcherGaugeCost&&TryEntryDebits(assets,definition,out _);
    private static bool IsStone(uint id,ImmutableArray<uint> stones)=>id==Ticket||(!stones.IsDefaultOrEmpty&&stones.Contains(id));
    public static bool TryEntryDebits(LocalAssetsSnapshot assets,LocalDungeonDefinition definition,out ImmutableArray<LocalAssetDebit> debits)
        =>TryEntryDebits(assets,definition.EntryTicketCount,definition.WisdomPasses,out debits,definition.WisdomStones);
    public static bool TryEntryDebits(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes,out ImmutableArray<LocalAssetDebit> debits,
        ImmutableArray<uint> stones=default)
    {
        if(count==0)throw new InvalidDataException("Wisdom ticket cost is absent");
        if(LocalPlayPolicy.Current.FreeMaterials){debits=[];return true;}
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var usable=LocalItemRules.All(assets).Where(item=>item.Location==0&&!item.Attributes.Locked
            &&(item.Attributes.ExpiresAt is null||item.Attributes.ExpiresAt>now)).OrderBy(item=>item.Slot).ToArray();
        if(!passes.IsDefault)
            foreach(var pass in passes)
            {
                if(pass.Count==0)
                {
                    if(usable.Any(item=>item.Template.TemplateId==pass.Item)){debits=[];return true;}
                    continue;
                }
                var source=usable.FirstOrDefault(item=>item.Template.TemplateId==pass.Item&&item.Count>=pass.Count);
                if(source is not null){debits=[new(source.InstanceId,pass.Count,source)];return true;}
            }
        var result=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=count;
        // 客户端显示整组引导石的合计。按期限优先消耗，可跨模板凑足同一笔费用。
        foreach(var item in usable.Where(item=>IsStone(item.Template.TemplateId,stones))
            .OrderBy(item=>item.Attributes.ExpiresAt??long.MaxValue).ThenBy(item=>item.Template.TemplateId==Ticket))
        {
            uint take=Math.Min(remaining,item.Count);if(take==0)continue;
            result.Add(new(item.InstanceId,take,item));remaining-=take;
            if(remaining==0)break;
        }
        debits=remaining==0?result.ToImmutable():[];
        return remaining==0;
    }
}
