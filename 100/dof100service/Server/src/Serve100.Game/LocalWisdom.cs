using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Base trigger rates remain an explicit compatibility policy. Neither the
// support-drop 20/50 pair nor the item weights prove original server rates.
public sealed record LocalWisdomReward(string Policy,string Hash,uint Outcome,byte Pool,LocalDungeonDropReward? Reward)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PillarRewards {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DoubleEpic {get;init;}
    public ImmutableArray<LocalDungeonDropReward> NormalMaterials {get;init;}=[];
    public ImmutableArray<LocalDungeonDropReward> AdventureMaterials {get;init;}=[];
}
public interface ILocalWisdomEquipmentCatalog
{
    string Hash {get;}
    LocalWisdomReward Plan(uint seed);
    LocalWisdomReward Plan(uint seed,bool doubleEpic)=>doubleEpic
        ?throw new InvalidDataException("This reward catalog does not support Wisdom potions"):Plan(seed);
}
public sealed record LocalWisdomEntryInput(string Policy,Guid Owner,long Epoch,ushort Character,Guid Run,uint Dungeon,
    string ResourceHash,uint Variant,byte Difficulty,uint TicketCount,uint Seed,LocalWisdomReward Reward,ImmutableArray<LocalAssetDebit> Debits);
public sealed record LocalWisdomPass(uint Item,uint Count);
// A confirmed retry may go straight to C16. This session-only marker replaces
// C15 for exactly the same choice and never supplies a run, fee or reward.
internal sealed record LocalWisdomRetry(long Selection,ushort Town,ushort Area,byte Difficulty)
{
    internal bool Matches(LocalChannelState? channel,LocalCharacter actor,LocalDungeonEnterCommand request)=>
        (channel is null||channel.Kind==LocalChannelKind.Town)&&(channel?.SelectionGeneration??0)==Selection
        &&actor.Town==Town&&actor.Area==Area&&request.Dungeon==LocalWisdomRules.Dungeon
        &&request.NormalOptions&&!request.TrainingOptions&&request.ChallengeStage==0&&request.Difficulty==Difficulty;
}
public static partial class LocalWisdomRules
{
    public const uint Dungeon=100000151,Ticket=10312874;
    public const int Gate=182;
    public const string Policy="Wisdom/explicit-replica-equipment-and-material-reference;not-native-probability/v1";
    public const string RewardsUnavailable="智慧引导掉落资源不可用，当前禁止入场，不会扣除门票和疲劳。";
    public const uint Denominator=1_000_000,Mythic=600,Epic=100_000,Product=1_000;
    public static byte Pool(uint outcome,bool doubleEpic=false)
    {
        if(outcome>=Denominator)throw new InvalidDataException("Wisdom draw exceeds its bound");
        if(outcome<Mythic)return 3;
        if(outcome<Mythic+Epic)return 2;
        if(outcome<Mythic+Epic+Product)return 1;
        // Only convert formerly empty draws; keep mythic and product rolls unchanged.
        return doubleEpic&&outcome<Mythic+2*Epic+Product?(byte)2:(byte)0;
    }
    public static bool Same(LocalWisdomReward a,LocalWisdomReward b)=>a.Policy==b.Policy&&a.Hash==b.Hash&&a.Outcome==b.Outcome
        &&a.DoubleEpic==b.DoubleEpic&&a.Pool==b.Pool&&a.Reward==b.Reward&&a.NormalMaterials.SequenceEqual(b.NormalMaterials)&&a.AdventureMaterials.SequenceEqual(b.AdventureMaterials);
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
    public static void Validate(LocalWisdomReward reward)
    {
        if(reward.Policy!=Policy||reward.Hash.Length!=64||!reward.Hash.All(Uri.IsHexDigit)||reward.Pool!=Pool(reward.Outcome,reward.DoubleEpic)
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
        =>TryEntryDebits(assets,count,passes,out var debits)?debits:throw new InvalidDataException("Not enough time guide stones for Wisdom entry");
    public static bool TryEntryDebits(LocalAssetsSnapshot assets,uint count,ImmutableArray<LocalWisdomPass> passes,out ImmutableArray<LocalAssetDebit> debits)
    {
        if(count==0)throw new InvalidDataException("Wisdom ticket cost is absent");
        if(!passes.IsDefault)
            foreach(var pass in passes)
            {
                var source=LocalItemRules.All(assets).Where(item=>item.Location==0&&item.Template.TemplateId==pass.Item&&item.Count>=pass.Count
                    &&!item.Attributes.Locked&&(item.Attributes.ExpiresAt is null||item.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                    .OrderBy(item=>item.Slot).FirstOrDefault();
                if(source is not null){debits=[new(source.InstanceId,pass.Count,source)];return true;}
            }
        var result=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=count;
        foreach(var item in LocalItemRules.All(assets).Where(item=>item.Location==0&&item.Template.TemplateId==Ticket).OrderBy(item=>item.Slot))
        {
            uint take=Math.Min(remaining,item.Count);if(take==0)break;
            result.Add(new(item.InstanceId,take,item));remaining-=take;
        }
        debits=remaining==0?result.ToImmutable():[];
        return remaining==0;
    }
}
