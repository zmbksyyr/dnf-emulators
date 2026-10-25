using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>PVF free-card settlement owner. Gold and the default clear-reward
/// probability, item-type weights, rarity and grade-window fields are frozen from the clear-reward
/// resource. The conventional equipment index is reused without adding rows.</summary>
public sealed class LocalDungeonCardRewardCatalog : ILocalDungeonCardRewardCatalog
{
    public const string Policy="LocalInheritedGold/v1";
    public const string NativePolicy="PVFFreeCard/v2";
    // Keep the legacy identity for PVF files whose gold-card blank section is
    // empty; non-empty rows are appended below and therefore invalidate the
    // prepared snapshot without changing existing reward seeds.
    private const string Rules="normal-only;base*0.175*weighted-kills/2*normal-rate;truncate-before-variance;truncate-after-variance;no-blank-bonus;sha256-run-seed-level-weight-rule;reject-zero-overflow";
    private const string CommonPath="etc/itemdropinfo_common.etc",ClearPath="etc/itemdropinfo_clearreward.etc";
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate=new();
    private Snapshot? _snapshot;
    private sealed record GoldRow(uint Amount,int Variance);
    private sealed record BlankItem(uint Weight,uint Item,uint Quantity,LocalItemTemplate? Template);
    private sealed record ProbabilityRow(byte Minimum,byte Maximum,uint Probability);
    private sealed record Window(byte Down,byte Up);
    private sealed record Snapshot(ImmutableDictionary<byte,GoldRow> Levels,decimal NormalRate,string Hash)
    {
        // Drop-kind semantics remain unproven. The item-type routing below is
        // an explicit maximum-likelihood policy, not recovered N9 server code.
        public ImmutableArray<uint> DropKindProbabilities {get;init;}=[];
        public ImmutableArray<uint> DropItemTypeProbabilities {get;init;}=[];
        public ImmutableArray<decimal> DifficultyRates {get;init;}=[];
        public ImmutableArray<decimal> DifficultyItemBonuses {get;init;}=[];
        public string GuideHash {get;init;}="";
        public ImmutableArray<ProbabilityRow> Probabilities {get;init;}=[];
        public ImmutableArray<uint> Rarity {get;init;}=[];
        public ImmutableDictionary<byte,Window> Windows {get;init;}=ImmutableDictionary<byte,Window>.Empty;
        public ImmutableDictionary<byte,uint> MapRates {get;init;}=ImmutableDictionary<byte,uint>.Empty;
        public ImmutableArray<LocalDungeonDropCandidate> Equipment {get;init;}=[];
        public ImmutableArray<BlankItem> GoldCardBlankItems {get;init;}=[];
    }
    public LocalDungeonCardRewardCatalog(PvfResourceProvider resources)=>_resources=resources;
    public LocalDungeonCardRewardCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items)
        :this(resources){_items=items;}
    private readonly LocalPvfItemTemplates? _items;
    private LocalDungeonCardRewardCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    private Snapshot Current=>Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Dungeon card rewards must be prepared before listening");
    public string Hash=>Current.Hash;
    public int EquipmentCandidateCount=>Current.Equipment.Length;
    public int UnsupportedEquipmentCount=>Current.Equipment.Count(row=>row.Template is null);
    public ImmutableArray<uint> DropKindProbabilities=>Current.DropKindProbabilities;
    public ImmutableArray<uint> DropItemTypeProbabilities=>Current.DropItemTypeProbabilities;

    public int Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is {} ready)return ready.Levels.Count;
            if(_resources is null)throw new InvalidOperationException("Synthetic card snapshot is already prepared");
            string common=_resources.ReadText(CommonPath,Budget),clear=_resources.ReadText(ClearPath,Budget);
            string commonHash=_resources.Probe(CommonPath).Sha256,clearHash=_resources.Probe(ClearPath).Sha256;
            bool native=_items is not null;
            var equipment=_items is null?ImmutableArray<LocalDungeonDropCandidate>.Empty:PrepareEquipment(_resources,_items);
            var snapshot=Create(common,clear,commonHash,clearHash,equipment,native);
            if(_items is not null)
                snapshot=WithBlankItems(snapshot,PrepareBlankItems(_resources,_items,snapshot.GoldCardBlankItems));
            Volatile.Write(ref _snapshot,snapshot);
            return snapshot.Levels.Count;
        }
    }

    // Hash arguments identify the original resource bytes, not a hash of decoded text.
    public static LocalDungeonCardRewardCatalog Parse(string common,string clear,string commonHash,string clearHash)
        =>new(Create(common,clear,commonHash,clearHash,[],false));

    internal static LocalDungeonCardRewardCatalog ParseNative(string common,string clear,string commonHash,string clearHash,
        ImmutableArray<LocalDungeonDropCandidate> equipment=default,IReadOnlyDictionary<uint,LocalItemTemplate>? blankTemplates=null)
    {
        var snapshot=Create(common,clear,commonHash,clearHash,equipment.IsDefault?[]:equipment,true);
        if(blankTemplates is not null)snapshot=WithBlankItems(snapshot,snapshot.GoldCardBlankItems
            .Select(row=>row with {Template=blankTemplates.GetValueOrDefault(row.Item)}).ToImmutableArray());
        return new(snapshot);
    }

    private static Snapshot Create(string common,string clear,string commonHash,string clearHash,
        ImmutableArray<LocalDungeonDropCandidate> equipment,bool native)
    {
        if(common.Length>Budget || clear.Length>Budget || !ValidHash(commonHash) || !ValidHash(clearHash))
            throw new InvalidDataException("Card reward resources exceed preparation bounds or lack byte identities");
        string[] values=Tokens(LocalGameplayResourceText.Section(common,"gold drop ref table"));
        if(values.Length is 0 or >765 || values.Length%3!=0)
            throw new InvalidDataException("Card gold table requires complete level/amount/variance rows");
        var levels=ImmutableDictionary.CreateBuilder<byte,GoldRow>();
        for(int at=0;at<values.Length;at+=3)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte level) || level==0
                || !uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint amount) || amount==0
                || !int.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out int variance) || variance is <0 or >99
                || !levels.TryAdd(level,new(amount,variance)))
                throw new InvalidDataException("Card gold table has invalid or repeated level rows");
        }
        string[] rates=Tokens(LocalGameplayResourceText.Section(clear,"dungeon difficulty gold drop bonusrate"));
        if(rates.Length!=5)throw new InvalidDataException("Card gold resource requires the matching five difficulty multipliers");
        var multipliers=new decimal[5];
        for(int index=0;index<rates.Length;index++)
            if(!decimal.TryParse(rates[index],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out multipliers[index]) || multipliers[index]<=0)
                throw new InvalidDataException("Card gold difficulty multiplier is invalid");
        var identity=new StringBuilder().Append(Policy).Append('\n').Append(Rules).Append('\n')
            .Append(CommonPath).Append('|').Append(commonHash.ToUpperInvariant()).Append('\n')
            .Append(ClearPath).Append('|').Append(clearHash.ToUpperInvariant()).Append('\n');
        foreach(var pair in levels.OrderBy(row=>row.Key))
            identity.Append("G|").Append(pair.Key.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(pair.Value.Amount.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(pair.Value.Variance.ToString(CultureInfo.InvariantCulture)).Append('\n');
        for(int index=0;index<multipliers.Length;index++)
            identity.Append("D|").Append(index.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(multipliers[index].ToString("G29",CultureInfo.InvariantCulture)).Append('\n');
        var kind=native&&clear.Contains("[drop kind prob]",StringComparison.Ordinal)
            ?ParseUnsigned(clear,"drop kind prob",2):[];
        var itemType=native
            ?ParseUnsigned(clear,"drop item type prob",4):[];
        foreach(uint value in kind)identity.Append("K|").Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach(uint value in itemType)identity.Append("T|").Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if(native)identity.Append("free-item-type-fixed10000/v2;one-based;type2-conventional;other-types-empty-no-reroll;uncovered-type1;exclusive-upper-local;draw-domain5\n");
        var itemBonuses=native?LocalDungeonClearRewardSource.ParseDifficultyDropBonuses(clear):[];
        if(native)identity.Append("free-difficulty-item-bonus/v1;add-after-exploration;clamp10000;pvf-five-slots\n");
        foreach(decimal bonus in itemBonuses)
            identity.Append("DI|").Append(bonus.ToString("G29",CultureInfo.InvariantCulture)).Append('\n');
        var probabilities=native&&clear.Contains("[drop prob]",StringComparison.Ordinal)?ParseProbabilities(clear):[];
        var rarity=native&&clear.Contains("[basis of rarity dicision]",StringComparison.Ordinal)
            ?ParseUnsigned(clear,"basis of rarity dicision",8):[];
        if(!rarity.IsEmpty&&(rarity[0]==0||rarity[^1]<1_000_000))throw new InvalidDataException("Card reward rarity thresholds are incomplete");
        var windows=native&&clear.Contains("[item drop ref table]",StringComparison.Ordinal)?ParseWindows(clear):ImmutableDictionary<byte,Window>.Empty;
        var mapRates=native&&clear.Contains("[reward item rate per map max count]",StringComparison.Ordinal)?ParseMapRates(clear):ImmutableDictionary<byte,uint>.Empty;
        var blankItems=native&&clear.Contains("[gold card blank item]",StringComparison.Ordinal)
            ?ParseBlankItems(clear):[];
        foreach(var row in probabilities)
            identity.Append("P|").Append(row.Minimum).Append('|').Append(row.Maximum).Append('|').Append(row.Probability).Append('\n');
        foreach(uint value in rarity)identity.Append("R|").Append(value).Append('\n');
        foreach(var row in windows.OrderBy(pair=>pair.Key))
            identity.Append("W|").Append(row.Key).Append('|').Append(row.Value.Down).Append('|').Append(row.Value.Up).Append('\n');
        foreach(var row in mapRates.OrderBy(pair=>pair.Key))
            identity.Append("M|").Append(row.Key).Append('|').Append(row.Value).Append('\n');
        foreach(var row in blankItems)
            identity.Append("B|").Append(row.Weight).Append('|').Append(row.Item).Append('|').Append(row.Quantity).Append('\n');
        equipment=equipment.OrderBy(row=>row.Id).ToImmutableArray();
        if(!equipment.IsEmpty)identity.Append("free-equipment-retain-unsupported-no-reroll/v2;pvf-grade-window-inclusive;no-wear-level-filter;no-window-fallback\n");
        foreach(var row in equipment)
            identity.Append("E|").Append(row.Id).Append('|').Append(row.Grade).Append('|').Append(row.MinimumLevel)
                .Append('|').Append(row.Rarity).Append('|').Append(row.CreationWeight).Append('|').Append(row.DefinitionHash)
                .Append('|').Append(row.Template?.ResourceHash??"unsupported").Append('\n');
        foreach(var row in equipment.Where(row=>row.Template?.InitialSealed==true||row.RequiresMagicSeal))
            identity.Append("acquisition|").Append(row.Id).Append('|').Append(row.Template?.InitialSealed==true).Append('|').Append(row.RequiresMagicSeal).Append('\n');
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
        return new(levels.ToImmutable(),multipliers[0],hash){DropKindProbabilities=kind,
            DropItemTypeProbabilities=itemType,DifficultyRates=multipliers.ToImmutableArray(),DifficultyItemBonuses=itemBonuses,
            GuideHash=GuideHash(hash),
            Probabilities=probabilities,Rarity=rarity,Windows=windows,MapRates=mapRates,
            Equipment=equipment,GoldCardBlankItems=blankItems.Select(row=>new BlankItem(row.Weight,row.Item,row.Quantity,null)).ToImmutableArray()};
    }

    public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weightedKills)
    {
        var snapshot=Current;
        // Other quest difficulties remain outside this reward owner. A guide
        // variant must have been explicitly admitted by its frozen resource rows.
        if(run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready || !run.DungeonCleared
            || run.Definition is null || run.Definition.Difficulty>=snapshot.DifficultyRates.Length
            ||run.Definition.Difficulty!=0&&!run.Definition.SelectableDifficulties.Contains(run.Definition.Difficulty)
            || weightedKills==0 || !snapshot.Levels.TryGetValue(run.RewardLevel,out var row))
            throw new InvalidDataException("Card gold requires a cleared normal run, supported reward level and committed kill weight");
        bool guide=run.Definition.Difficulty!=0;
        string hash=guide?snapshot.GuideHash:snapshot.Hash;
        try
        {
            decimal basis=decimal.Truncate(row.Amount*0.175m*weightedKills/2m*snapshot.DifficultyRates[run.Definition.Difficulty]);
            if(basis<=0 || basis>uint.MaxValue)throw new InvalidDataException("Card gold basis is zero or exceeds native wallet width");
            int variance=Variance(run,weightedKills,hash,row.Variance);
            decimal gold=decimal.Truncate(basis*(100+variance)/100m);
            if(gold<=0 || gold>uint.MaxValue)throw new InvalidDataException("Card gold result is zero or exceeds native wallet width");
            var items=SelectEquipment(snapshot,run,weightedKills,hash,out bool selectedEquipment);
            if(!selectedEquipment&&items.IsDefaultOrEmpty)items=SelectBlankItem(snapshot,run,weightedKills,hash);
            return new(items.IsDefaultOrEmpty?(guide?"LocalGuideGold/v1":Policy):NativePolicy,hash,(uint)gold,items);
        }
        catch(OverflowException error){throw new InvalidDataException("Card gold arithmetic exceeds supported capacity",error);}
    }

    private static int Variance(LocalDungeonState run,uint weightedKills,string hash,int maximum)
    {
        if(maximum==0)return 0;
        Span<byte> input=stackalloc byte[61];
        run.RunId.TryWriteBytes(input[..16]);BinaryPrimitives.WriteUInt32LittleEndian(input[16..],run.Seed);
        input[20]=run.RewardLevel;BinaryPrimitives.WriteUInt32LittleEndian(input[21..],weightedKills);
        Convert.FromHexString(hash).CopyTo(input[25..57]);
        ulong upper=checked((ulong)(maximum*2+1)),threshold=unchecked(0UL-upper)%upper;
        for(uint attempt=0;attempt<16;attempt++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input[57..],attempt);
            ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
            if(sample>=threshold)return checked((int)(sample%upper))-maximum;
        }
        throw new InvalidDataException("Card gold sampling exhausted its bounded attempts");
    }
    private static ImmutableArray<ProbabilityRow> ParseProbabilities(string clear)
    {
        string body=LocalGameplayResourceText.Section(clear,"drop prob");
        var match=Regex.Match(body,"`default`(?<values>[^`]+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success)throw new InvalidDataException("Card reward default probability profile is absent");
        string[] values=Tokens(match.Groups["values"].Value);
        if(values.Length==0||values.Length%4!=0)throw new InvalidDataException("Card reward probability rows are incomplete");
        var rows=ImmutableArray.CreateBuilder<ProbabilityRow>();int next=1;
        for(int at=0;at<values.Length;at+=4)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte minimum)
                ||!byte.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out byte maximum)
                ||!uint.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint probability)
                ||minimum!=next||maximum<minimum||probability>10000)
                throw new InvalidDataException("Card reward probability row is invalid");
            rows.Add(new(minimum,maximum,probability));next=checked((int)maximum+1);
        }
        return rows.ToImmutable();
    }
    private static ImmutableArray<uint> ParseUnsigned(string clear,string tag,int expected)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,tag));
        if(values.Length!=expected||values.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("Card reward section is incomplete: "+tag);
        return values.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ImmutableDictionary<byte,Window> ParseWindows(string clear)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,"item drop ref table"));
        if(values.Length==0||values.Length%3!=0)throw new InvalidDataException("Card reward item windows are incomplete");
        var result=ImmutableDictionary.CreateBuilder<byte,Window>();
        for(int at=0;at<values.Length;at+=3)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte level)
                ||!byte.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out byte down)
                ||!byte.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out byte up)
                ||level==0||!result.TryAdd(level,new(down,up)))
                throw new InvalidDataException("Card reward item window is invalid");
        }
        return result.ToImmutable();
    }
    private static ImmutableDictionary<byte,uint> ParseMapRates(string clear)
    {
        string[] values=Tokens(LocalGameplayResourceText.Section(clear,"reward item rate per map max count"));
        if(values.Length==0||values.Length%2!=0)throw new InvalidDataException("Card reward map rate rows are incomplete");
        var result=ImmutableDictionary.CreateBuilder<byte,uint>();
        for(int at=0;at<values.Length;at+=2)
        {
            if(!byte.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out byte count)
                ||!uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint rate)
                ||count==0||rate>10000||!result.TryAdd(count,rate))
                throw new InvalidDataException("Card reward map rate row is invalid");
        }
        return result.ToImmutable();
    }
    private static ImmutableArray<LocalDungeonDropCandidate> PrepareEquipment(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        var index=resources.ReadCommerceIndex("equipment").Entries;
        var candidates=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>();
        foreach(var batch in LocalDungeonPaidCardEquipmentIds.Values.Chunk(32))
        {
            var parsed=new List<LocalDungeonDropCandidate>(batch.Length);
            foreach(uint id in batch)
            {
                if(!index.TryGetValue(id,out string? path))continue;
                try
                {
                    string script=resources.ReadText(path,Budget);
                    var row=LocalDungeonDropCatalog.ReadEquipmentCandidate(resources,id,path,script);
                    if(row is not null)parsed.Add(row);
                }
                catch(InvalidDataException){ }
            }
            items.Prepare(parsed.Where(row=>row.Template is not null).Select(row=>row.Id));
            foreach(var row in parsed)candidates.Add(LocalDungeonDropCatalog.PreparedCandidate(row,items));
        }
        return candidates.Where(row=>row.CreationWeight>0).ToImmutableArray();
    }
    private static ImmutableArray<BlankItem> PrepareBlankItems(PvfResourceProvider resources,LocalPvfItemTemplates items,
        ImmutableArray<BlankItem> rows)
    {
        if(rows.IsDefaultOrEmpty)return rows;
        items.Prepare(rows.Select(row=>row.Item));
        return rows.Select(row=>row with {Template=items.Get(row.Item)}).ToImmutableArray();
    }
    private static ImmutableArray<LocalDungeonPaidCardItemReward> SelectEquipment(Snapshot snapshot,LocalDungeonState run,
        uint weightedKills,string hash,out bool selectedEquipment)
    {
        selectedEquipment=false;
        if(snapshot.Probabilities.IsEmpty||snapshot.Windows.IsEmpty)return default;
        var probability=snapshot.Probabilities.FirstOrDefault(row=>run.RewardLevel>=row.Minimum&&run.RewardLevel<=row.Maximum);
        if(probability is null)return default;
        int roomCount=LocalDungeonNavigation.OrderedRooms(run.Definition!).Length;
        uint mapRate=snapshot.MapRates.TryGetValue(checked((byte)Math.Min(byte.MaxValue,roomCount)),out uint rate)?rate:10000;
        // Reconstructed-reference inference: difficulty adds probability points
        // after exploration scaling. Clamp the bonus first to avoid overflow
        // for valid large PVF decimals; no N9 random-function proof is claimed.
        decimal exploration=roomCount==0?0:Math.Min(1m,(decimal)run.Visited.Count/roomCount);
        decimal bonus=Math.Min(10000m,snapshot.DifficultyItemBonuses[run.Definition!.Difficulty]);
        decimal chance=Math.Min(10000m,probability.Probability*mapRate/10000m*exploration+bonus);
        if(chance<=0)return default;
        ulong sample=Sample(run,weightedKills,hash,0);
        if(sample%10000>=chance)return default;
        // Reconstructed reference routing: slot2 is ordinary equipment and
        // slot4 is avatar. The matching PVF has no positive-creation avatars;
        // no special-instance owner is claimed here. The reference accumulates
        // these values in a fixed 10000 domain, not their sum. Uncovered values
        // keep type1; neither they nor unsupported types become an equipment
        // or blank-material reroll. This reconstruction is not N9 proof.
        if(SelectItemType(snapshot.DropItemTypeProbabilities,Sample(run,weightedKills,hash,5))!=2)
        {selectedEquipment=true;return default;}
        if(snapshot.Equipment.IsEmpty)return default;
        uint roll=checked((uint)(Sample(run,weightedKills,hash,1)%1_000_000));int rarity=0;
        while(rarity<snapshot.Rarity.Length&&roll>=snapshot.Rarity[rarity])rarity++;
        if(rarity>=4)return default;
        if(!snapshot.Windows.TryGetValue(run.RewardLevel,out var window))return default;
        // Use the same PVF grade interval as ordinary ground equipment. An
        // acquired item's minimum level remains its wear restriction, not a
        // second chance filter. Missing resource rows cannot invent a window.
        var pool=snapshot.Equipment.Where(row=>row.Rarity==rarity&&row.Grade>=Math.Max(1,run.RewardLevel-window.Down)
            &&row.Grade<=run.RewardLevel+window.Up).ToArray();
        ulong total=0;foreach(var row in pool)total=checked(total+row.CreationWeight);
        if(total==0)return default;
        ulong pick=Sample(run,weightedKills,hash,2)%total;LocalDungeonDropCandidate? chosen=null;
        foreach(var row in pool){if(pick<row.CreationWeight){chosen=row;break;}pick-=row.CreationWeight;}
        // Unsupported instances keep their original domain. A selected but
        // unavailable item is not another opportunity to draw a blank item.
        selectedEquipment=chosen is not null;
        if(chosen?.Template is not {} template)return default;
        uint quality=checked((uint)(Sample(run,weightedKills,hash,3)%999_999_998)+1);
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UnixEpoch,quality);
        return [new(template,grant.Attributes,grant.Raw119,[])];
    }
    private static int SelectItemType(ImmutableArray<uint> weights,ulong sample)
    {
        // Preserve the existing local [0,10000) random boundary. The older
        // reference's inclusive RNG endpoint is not confirmed for N9.
        ulong pick=sample%10_000;
        for(int index=0;index<weights.Length;index++)
        {
            if(pick<weights[index])return index+1;
            pick-=weights[index];
        }
        return 1;
    }
    private static ImmutableArray<LocalDungeonPaidCardItemReward> SelectBlankItem(Snapshot snapshot,LocalDungeonState run,
        uint weightedKills,string hash)
    {
        // Preserve the native weighted domain: an unsupported template keeps
        // its source weight and produces an empty item result rather than
        // silently rerolling against the supported subset.
        var pool=snapshot.GoldCardBlankItems.Where(row=>row.Weight>0&&row.Quantity>0).ToArray();
        if(pool.Length==0)return default;
        ulong total=0;foreach(var row in pool)total=checked(total+row.Weight);
        if(total==0)return default;
        ulong pick=Sample(run,weightedKills,hash,4)%total;
        foreach(var row in pool)
        {
            if(pick>=row.Weight){pick-=row.Weight;continue;}
            if(row.Template is not {Kind:LocalItemKind.Stackable} template)return default;
            if(row.Quantity>template.StackLimit)return default;
            return [new(template,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]){StackCount=row.Quantity}];
        }
        return default;
    }
    private static ulong Sample(LocalDungeonState run,uint weightedKills,string hash,uint attempt)
    {
        Span<byte> input=stackalloc byte[61];run.RunId.TryWriteBytes(input[..16]);BinaryPrimitives.WriteUInt32LittleEndian(input[16..],run.Seed);
        input[20]=run.RewardLevel;BinaryPrimitives.WriteUInt32LittleEndian(input[21..],weightedKills);
        Convert.FromHexString(hash).CopyTo(input[25..57]);BinaryPrimitives.WriteUInt32LittleEndian(input[57..],attempt);
        return BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
    }
    private static string[] Tokens(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static ImmutableArray<LocalDungeonClearRewardSource.BlankCardItem> ParseBlankItems(string clear)
    {
        string body=LocalGameplayResourceText.Section(clear,"gold card blank item");
        if(string.IsNullOrWhiteSpace(body))return [];
        string[] values=Tokens(body);
        if(values.Length%3!=0||values.Length>768)throw new InvalidDataException("Gold card blank item rows are incomplete");
        var rows=ImmutableArray.CreateBuilder<LocalDungeonClearRewardSource.BlankCardItem>(values.Length/3);
        for(int at=0;at<values.Length;at+=3)
        {
            if(!uint.TryParse(values[at],NumberStyles.None,CultureInfo.InvariantCulture,out uint weight)
                ||!uint.TryParse(values[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint item)
                ||!uint.TryParse(values[at+2],NumberStyles.None,CultureInfo.InvariantCulture,out uint quantity)
                ||weight==0||item==0||quantity==0)
                throw new InvalidDataException("Gold card blank item row is invalid");
            rows.Add(new(weight,item,quantity));
        }
        return rows.ToImmutable();
    }
    private static bool ValidHash(string hash)=>hash is {Length:64} && hash.All(Uri.IsHexDigit);
    private static string GuideHash(string hash)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("LocalGuideGold/v1\nresource-enabled-difficulty;"+Rules+"\n"+hash)));
    private static Snapshot WithBlankItems(Snapshot snapshot,ImmutableArray<BlankItem> rows)
    {
        if(rows.IsEmpty)return snapshot;
        var identity=new StringBuilder(snapshot.Hash).Append("\nprepared-blank-items/v1\n");
        foreach(var row in rows)
            identity.Append(row.Item).Append('|').Append(row.Template?.ResourceHash??"unsupported").Append('\n');
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
        return snapshot with {Hash=hash,GuideHash=GuideHash(hash),GoldCardBlankItems=rows};
    }
}
