using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>The resource's surprise card replaces the ordinary paid plan only on
/// its own successful draw. Ground smart drops and daily free cards have separate rules.</summary>
public sealed class LocalGhentPremiumCardRewardCatalog(PvfResourceProvider? resources,LocalPvfItemTemplates? items,
    ILocalDungeonPaidCardRewardCatalog ordinary) : ILocalDungeonPaidCardRewardCatalog
{
    public const string Policy="LocalGhentResourcePremium/v1";
    private sealed record Choice(uint Count,uint Weight);
    private sealed record Snapshot(string Hash,uint Chance,uint Cost,LocalItemTemplate Template,
        ImmutableArray<Choice> Choices,ImmutableDictionary<byte,LocalDungeonDefinition> Definitions);
    private Snapshot? _snapshot;
    public string Hash=>_snapshot?.Hash??ordinary.Hash;
    public uint Chance=>_snapshot?.Chance??0;
    public uint Cost=>_snapshot?.Cost??0;
    internal ImmutableArray<(uint Count,uint Weight)> Weights=>_snapshot?.Choices.Select(row=>(row.Count,row.Weight)).ToImmutableArray()??[];

    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var prepared=definitions.Where(row=>row.Id==LocalDungeonSpecialRewardRules.Ghent).ToImmutableArray();
        if(prepared.IsEmpty)return 0;
        var provider=resources??throw new InvalidOperationException("Premium resources are absent");
        string special=provider.ReadText("etc/dungeonspecialreward.etc",1024*1024);
        var row=PremiumRow(special);
        var index=provider.ReadCommerceIndex("stackable");
        string booster=provider.ReadText(index.Entries[row.Container],1024*1024);
        var choices=BoosterRows(booster);
        uint materialId=choices.Material;
        string path=index.Entries[materialId],text=provider.ReadText(path,1024*1024);
        var template=LocalPvfGiftItemTemplates.Parse(materialId,false,text,provider.Probe(path).Sha256,null);
        _snapshot=Create(special,booster,template,prepared);
        items!.Prepare([materialId]);
        return 1;
    }
    internal static LocalGhentPremiumCardRewardCatalog Parse(string special,string booster,LocalItemTemplate template,
        IEnumerable<LocalDungeonDefinition> definitions,ILocalDungeonPaidCardRewardCatalog ordinary)
        =>new(null,null,ordinary){_snapshot=Create(special,booster,template,definitions.ToImmutableArray())};

    public LocalDungeonPaidCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)
    {
        if(run.Definition?.Id!=LocalDungeonSpecialRewardRules.Ghent)return ordinary.Plan(run,weightedKills);
        var source=_snapshot??throw new InvalidOperationException("Ghent premium cards must be prepared before listening");
        if(run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready||!run.DungeonCleared||weightedKills==0
            ||run.RewardLevel is <1 or >100||run.Definition is not {} definition
            ||!source.Definitions.TryGetValue(definition.MazeIndex,out var prepared)||!prepared.MatchesPreparedVariant(definition)
            ||definition.DisableClearReward||!definition.UsesOrdinaryRewards)
            throw new InvalidDataException("Ghent premium card requires the current cleared prepared run");
        var random=new Draw(run,weightedKills,source.Hash);
        if(!Hit(random.Next(10000),source.Chance))
        {
            var fallback=ordinary.Plan(run,weightedKills);
            // Even a miss must retain the rule which decided not to create the
            // premium card. The result receipt still freezes the ordinary items.
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Hash+"\n"+fallback.ResourceHash)));
            return fallback with {Policy=Policy+";ordinary="+fallback.Policy,ResourceHash=hash};
        }
        uint total=checked((uint)source.Choices.Sum(choice=>(long)choice.Weight));
        uint ticket=random.Next(total),count=0;
        foreach(var choice in source.Choices)
        {
            if(ticket<choice.Weight){count=choice.Count;break;}
            ticket-=choice.Weight;
        }
        if(count==0)throw new InvalidDataException("Ghent premium booster draw is incomplete");
        var grant=LocalGiftBoxRules.Grant(source.Template,count,DateTimeOffset.UnixEpoch);
        var item=new LocalDungeonPaidCardItemReward(grant.Template,grant.Attributes,grant.Raw119,[]){StackCount=count};
        var plan=new LocalDungeonPaidCardRewardPlan(Policy,source.Hash,source.Cost,0,[item]){Surprise=true};
        LocalDungeonSettlementRules.ValidatePaidPlan(plan);return plan;
    }
    internal static bool Hit(uint ticket,uint chance)
    {
        if(ticket>=10000||chance>10000)throw new InvalidDataException("Premium chance is outside its reference table scale");
        return ticket<chance;
    }
    private static Snapshot Create(string special,string booster,LocalItemTemplate template,ImmutableArray<LocalDungeonDefinition> definitions)
    {
        var row=PremiumRow(special);var pool=BoosterRows(booster);
        if(template.TemplateId!=pool.Material||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template)
            ||template.AccountCommonInventory||template.FateCollection||template.ResourceExpiration is not null
            ||template.RelativeLifetimeSeconds!=0||template.DailyDeletion||template.WeeklyDeletionDay is not null
            ||definitions.IsDefaultOrEmpty||definitions.Length>16||definitions.Any(definition=>definition.Id!=LocalDungeonSpecialRewardRules.Ghent
                ||definition.DisableClearReward||!definition.UsesOrdinaryRewards))
            throw new InvalidDataException("Ghent premium card requires complete ordinary material and dungeon qualifications");
        foreach(var choice in pool.Choices)
        {
            var grant=LocalGiftBoxRules.Grant(template,choice.Count,DateTimeOffset.UnixEpoch);
            if(!LocalItemRules.OrdinaryNew(new(Guid.Empty,template,choice.Count,0,template.FirstBagSlot,grant.Attributes,grant.Raw119,
                grant.Detail.IsDefault?[]:grant.Detail)))
                throw new InvalidDataException("Ghent premium reward is not an ordinary supported material");
        }
        string identity=Policy+"\n"+special+"\n"+booster+"\n"+template.ResourceHash+"\n"
            +string.Join('\n',definitions.OrderBy(definition=>definition.MazeIndex).Select(definition=>definition.ResourceHash));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),row.Chance,row.Cost,template,
            pool.Choices,definitions.ToImmutableDictionary(definition=>definition.MazeIndex));
    }
    private static (uint Container,uint Chance,uint Cost) PremiumRow(string text)
    {
        var values=Numbers(LocalGameplayResourceText.Section(text,"dungeon premium card reward"));
        if(values.Length==0||values.Length>1024||values.Length%4!=0)
            throw new InvalidDataException("Premium reward table requires complete four-integer rows");
        var rows=values.Chunk(4).Where(row=>row[0]==LocalDungeonSpecialRewardRules.Ghent).ToArray();
        if(rows.Length!=1||rows[0][1]!=10313918||rows[0][2]>10000||rows[0][3]==0)
            throw new InvalidDataException("Ghent premium container chance or price is unsupported");
        return(rows[0][1],rows[0][2],rows[0][3]);
    }
    private static (uint Material,ImmutableArray<Choice> Choices) BoosterRows(string text)
    {
        if(LocalGameplayResourceText.Section(text,"stackable type").Trim()!="`[booster]` 0")
            throw new InvalidDataException("Ghent premium container must be an ordinary booster");
        string body=LocalGameplayResourceText.Section(text,"booster info");
        var groups=LocalGameplayResourceText.Blocks(body,"etc").ToArray();
        if(groups.Length!=1||!string.IsNullOrWhiteSpace(Regex.Replace(body,@"(?ms)^\[etc\].*?^\[/etc\]","")))
            throw new InvalidDataException("Ghent premium booster requires one unconditional group");
        var values=Numbers(groups[0]);
        if(values.Length<4||values.Length>769||(values.Length-1)%3!=0||values[0]!=1)
            throw new InvalidDataException("Ghent premium booster requires one bounded draw");
        uint material=values[1];var choices=ImmutableArray.CreateBuilder<Choice>();
        for(int at=1;at<values.Length;at+=3)
        {
            if(values[at]!=10312874||values[at]!=material||values[at+1]==0||values[at+2] is 0 or >1000000)
                throw new InvalidDataException("Ghent premium booster has an unsupported reward or weight");
            choices.Add(new(values[at+2],values[at+1]));
        }
        if(choices.Sum(choice=>(long)choice.Weight)>uint.MaxValue)
            throw new InvalidDataException("Premium booster total weight exceeds its supported scale");
        return(material,choices.ToImmutable());
    }
    private static uint[] Numbers(string text)
    {
        var tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Any(token=>!uint.TryParse(token,out _)))throw new InvalidDataException("Premium source requires unsigned integer rows");
        return tokens.Select(uint.Parse).ToArray();
    }
    private sealed class Draw
    {
        private readonly byte[] _seed;private uint _counter;
        public Draw(LocalDungeonState run,uint kills,string hash)
            =>_seed=SHA256.HashData(Encoding.UTF8.GetBytes($"{run.RunId:N}\n{run.Seed}\n{kills}\n{hash}"));
        public uint Next(uint upper)
        {
            uint threshold=unchecked(0U-upper)%upper;Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);
                uint sample=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return sample%upper;
            }
            throw new InvalidDataException("Ghent premium rejection sampling did not complete");
        }
    }
}
