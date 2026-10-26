using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Explicitly selected legacy compatibility policy. PVF equipment weights are
// reused; the base trigger and material rules are not confirmed native rates.
public sealed record LocalWisdomReward(string Policy,string Hash,uint Outcome,byte Pool,LocalDungeonDropReward? Reward)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PillarRewards {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PillarTest403030 {get;init;}
    public ImmutableArray<LocalDungeonDropReward> NormalMaterials {get;init;}=[];
    public ImmutableArray<LocalDungeonDropReward> AdventureMaterials {get;init;}=[];
}
public interface ILocalWisdomEquipmentCatalog
{
    string Hash {get;}
    bool RewardsAvailable {get;}
    LocalWisdomReward Plan(uint seed);
}
public sealed record LocalWisdomEntryInput(string Policy,Guid Owner,long Epoch,ushort Character,Guid Run,uint Dungeon,
    string ResourceHash,uint Variant,byte Difficulty,uint TicketCount,uint Seed,LocalWisdomReward Reward,ImmutableArray<LocalAssetDebit> Debits);
public sealed record LocalWisdomPass(uint Item,uint Count);
public static partial class LocalWisdomRules
{
    public const uint Dungeon=100000151,Ticket=10312874;
    public const int Gate=182;
    public const string Policy="Wisdom/explicit-replica-equipment-and-material-reference;not-native-probability/v1";
    public const string RewardsUnavailable="智慧引导掉落资源不可用，当前禁止入场，不会扣除门票和疲劳。";
    public const uint Denominator=1_000_000,Mythic=600,Epic=100_000,Product=1_000;
    public static byte Pool(uint outcome)=>outcome>=Denominator?throw new InvalidDataException("Wisdom draw exceeds its bound"):
        outcome<Mythic?(byte)3:outcome<Mythic+Epic?(byte)2:outcome<Mythic+Epic+Product?(byte)1:(byte)0;
    // Test presentation: 30% mythic, 30% epic, 40% ordinary. The product
    // sub-pool remains 0.1%; no material probabilities are changed.
    public static byte Pool(uint outcome,bool pillarTest403030)=>!pillarTest403030?Pool(outcome):
        outcome>=Denominator?throw new InvalidDataException("Wisdom test draw exceeds its bound"):
        outcome<300_000?(byte)3:outcome<600_000?(byte)2:outcome<601_000?(byte)1:(byte)0;
    public static bool Same(LocalWisdomReward a,LocalWisdomReward b)=>a.Policy==b.Policy&&a.Hash==b.Hash&&a.Outcome==b.Outcome
        &&a.Pool==b.Pool&&a.PillarTest403030==b.PillarTest403030&&a.PillarRewards==b.PillarRewards&&a.Reward==b.Reward&&a.NormalMaterials.SequenceEqual(b.NormalMaterials)&&a.AdventureMaterials.SequenceEqual(b.AdventureMaterials);
    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||run.Definition?.Id!=Dungeon||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||run.Death is not null
            ||run.Room is not {} room||!LocalDungeonCombatRules.RoomCleared(run,room))throw new InvalidDataException("Wisdom has no committed clear");
        RequireEntry(assets,run);
        ushort first=LocalDungeonNavigation.ActorBase(run),boss=0;bool clear=false;
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            ushort actor=checked((ushort)(first+i));
            clear|=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).DungeonCleared;
            if(room.Monsters[i].HellPhase==3)boss=actor;
        }
        if(!clear||boss==0)throw new InvalidDataException("Wisdom clear is absent from its retained pillar death receipts");
        return boss;
    }
    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.Definition is not {Id:Dungeon,WisdomReward:{} reward} definition
            ||!assets.Receipts.TryGetValue($"wisdom-entry:{run.RunId:N}",out var receipt)||receipt.Key!=$"wisdom-entry:{run.RunId:N}"||receipt.Result!="admitted"
            ||receipt.Revision<=0||receipt.Revision>assets.Revision)throw new InvalidDataException("Wisdom has no committed admission");
        var input=JsonSerializer.Deserialize<LocalWisdomEntryInput>(receipt.Input)??throw new InvalidDataException("Wisdom admission input is absent");
        if(input.Policy!=Policy||input.Owner!=run.Owner||input.Epoch!=run.Epoch||input.Character!=run.CharacterId||input.Run!=run.RunId
            ||input.Dungeon!=Dungeon||input.ResourceHash!=definition.ResourceHash||input.Variant!=definition.ResourceVariant
            ||input.Difficulty!=definition.Difficulty||input.TicketCount!=definition.EntryTicketCount||input.Seed!=run.Seed
            ||JsonSerializer.Serialize(input.Reward)!=JsonSerializer.Serialize(reward)||input.Debits.IsDefaultOrEmpty
            ||input.Debits.Any(row=>row.Count==0||row.Expected is not {} item||row.InstanceId==Guid.Empty||row.InstanceId!=item.InstanceId
                ||item.Location!=0||row.Count>item.Count))
            throw new InvalidDataException("Wisdom admission differs from its retained run and ticket cost");
        uint itemId=input.Debits[0].Expected!.Template.TemplateId;
        uint count=itemId==Ticket?input.TicketCount:definition.WisdomPasses.SingleOrDefault(pass=>pass.Item==itemId)?.Count??0;
        if(count==0||input.Debits.Any(row=>row.Expected!.Template.TemplateId!=itemId)||input.Debits.Sum(row=>(long)row.Count)!=count)
            throw new InvalidDataException("Wisdom admission has an unsupported stone or native pass debit");
    }
    // The item identity is shared with Oculus. A Wisdom ground row needs its
    // own frozen admission and phase3 reward, never an Oculus weekly allowance.
    public static void RequireTimeGuideStoneDrop(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result)
    {
        if(run.Definition is not {Id:Dungeon,WisdomReward:{} reward} definition)
            throw new InvalidDataException("Time Guide Stone ground reward lacks a supported dungeon source");
        RequireEntry(assets,run);Validate(reward);
        if(reward.PillarRewards)
        {
            RequirePillarDeathRewards(null,assets,run,room,input,result,long.MaxValue);
            return;
        }
        int index=input.Actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(index<0||index>=room.Monsters.Length||room.Monsters[index] is not {HellPhase:3,Type:3,Dummy:false} monster
            ||monster.Code!=input.Code||input.ScriptTerminal is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||!(input.Source==LocalDungeonCombatRules.Source&&input.Version==LocalDungeonCombatRules.Version
                ||input.Source==LocalDungeonCombatRules.GmSource&&input.Version==LocalDungeonCombatRules.GmVersion))
            throw new InvalidDataException("Wisdom Time Guide Stone drop is outside its admitted pillar Boss");
        var planned=(definition.Difficulty==0?reward.NormalMaterials:reward.AdventureMaterials)
            .Where(row=>row.Template?.TemplateId==Ticket).ToArray();
        var actual=result.Drops.Where(row=>row.Reward.Template?.TemplateId==Ticket).ToArray();
        if(planned.Length!=1||!planned[0].PvfDungeonReward||actual.Length!=1||JsonSerializer.Serialize(actual[0].Reward)!=JsonSerializer.Serialize(planned[0]))
            throw new InvalidDataException("Wisdom Time Guide Stone drop differs from its frozen admission reward");
    }
    public static void Validate(LocalWisdomReward reward)
    {
        if(reward.Policy!=Policy||reward.Hash.Length!=64||!reward.Hash.All(Uri.IsHexDigit)||reward.Pool!=Pool(reward.Outcome,reward.PillarTest403030)
            ||(reward.Pool==0)!=(reward.Reward is null))throw new InvalidDataException("Wisdom reward lacks its frozen probability source");
        if(reward.Reward is {} item)
        {
            LocalDungeonDropRules.ValidateReward(item);
            if(item.Gold!=0||item.Template?.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||(reward.Pool==3)!=(item.Mythology is not null))throw new InvalidDataException("Wisdom equipment pool and rarity differ");
        }
        if(reward.NormalMaterials.IsDefault||reward.AdventureMaterials.IsDefault||reward.NormalMaterials.Length>6||reward.AdventureMaterials.Length>6)
            throw new InvalidDataException("Wisdom material plan is incomplete");
        foreach(var material in reward.NormalMaterials.Concat(reward.AdventureMaterials))LocalDungeonDropRules.ValidateReward(material);
    }
    public static ImmutableArray<LocalAssetDebit> EntryDebits(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes=default)
    {
        if(count==0)throw new InvalidDataException("Wisdom ticket cost is absent");
        if(!passes.IsDefault)
            foreach(var pass in passes)
            {
                var source=LocalItemRules.All(assets).Where(item=>item.Location==0&&item.Template.TemplateId==pass.Item&&item.Count>=pass.Count
                    &&!item.Attributes.Locked&&(item.Attributes.ExpiresAt is null||item.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                    .OrderBy(item=>item.Slot).FirstOrDefault();
                if(source is not null)return [new(source.InstanceId,pass.Count,source)];
            }
        var result=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=count;
        foreach(var item in LocalItemRules.All(assets).Where(item=>item.Location==0&&item.Template.TemplateId==Ticket).OrderBy(item=>item.Slot))
        {
            uint take=Math.Min(remaining,item.Count);if(take==0)break;
            result.Add(new(item.InstanceId,take,item));remaining-=take;
        }
        if(remaining!=0)throw new InvalidDataException("Not enough time guide stones for Wisdom entry");
        return result.ToImmutable();
    }
}
