using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>LocalInheritedGold/v1 preserves the former local free-card gold component,
/// not a reconstructed native formula. No equipment or blank-item bonus is generated.
/// Preparation borrows the shared provider; Plan never reads resources or allocates UID.</summary>
public sealed class LocalDungeonCardRewardCatalog : ILocalDungeonCardRewardCatalog
{
    public const string Policy="LocalInheritedGold/v1";
    private const string Rules="normal-only;base*0.175*weighted-kills/2*normal-rate;truncate-before-variance;truncate-after-variance;no-blank-bonus;sha256-run-seed-level-weight-rule;reject-zero-overflow";
    private const string CommonPath="etc/itemdropinfo_common.etc",ClearPath="etc/itemdropinfo_clearreward.etc";
    private const int Budget=1024*1024;
    private readonly PvfResourceProvider? _resources;
    private readonly object _gate=new();
    private Snapshot? _snapshot;
    private sealed record GoldRow(uint Amount,int Variance);
    private sealed record Snapshot(ImmutableDictionary<byte,GoldRow> Levels,decimal NormalRate,string Hash)
    {
        public ImmutableArray<decimal> DifficultyRates {get;init;}=[];
        public string GuideHash {get;init;}="";
    }
    public LocalDungeonCardRewardCatalog(PvfResourceProvider resources)=>_resources=resources;
    private LocalDungeonCardRewardCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    private Snapshot Current=>Volatile.Read(ref _snapshot)??throw new InvalidOperationException("Dungeon card rewards must be prepared before listening");
    public string Hash=>Current.Hash;

    public int Prepare()
    {
        lock(_gate)
        {
            if(_snapshot is {} ready)return ready.Levels.Count;
            if(_resources is null)throw new InvalidOperationException("Synthetic card snapshot is already prepared");
            string common=_resources.ReadText(CommonPath,Budget),clear=_resources.ReadText(ClearPath,Budget);
            string commonHash=_resources.Probe(CommonPath).Sha256,clearHash=_resources.Probe(ClearPath).Sha256;
            var snapshot=Create(common,clear,commonHash,clearHash);
            Volatile.Write(ref _snapshot,snapshot);
            return snapshot.Levels.Count;
        }
    }

    // Hash arguments identify the original resource bytes, not a hash of decoded text.
    public static LocalDungeonCardRewardCatalog Parse(string common,string clear,string commonHash,string clearHash)
        =>new(Create(common,clear,commonHash,clearHash));

    private static Snapshot Create(string common,string clear,string commonHash,string clearHash)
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
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
        return new(levels.ToImmutable(),multipliers[0],hash){DifficultyRates=multipliers.ToImmutableArray(),
            GuideHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("LocalGuideGold/v1\nresource-enabled-difficulty;"+Rules+"\n"+hash)))};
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
            return new(guide?"LocalGuideGold/v1":Policy,hash,(uint)gold);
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
    private static string[] Tokens(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static bool ValidHash(string hash)=>hash is {Length:64} && hash.All(Uri.IsHexDigit);
}
