using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalProgressionCatalog(PvfResourceProvider resources) : ILocalProgressionCatalog,ILocalProficiencyCatalog
{
    private readonly object _gate=new();
    private ImmutableArray<long> _thresholds;
    private LocalProficiencyTable? _proficiency;
    private ImmutableDictionary<byte,ushort>? _sp;
    private ImmutableDictionary<byte,ushort>? _tp;
    private readonly Dictionary<byte,LocalGrowthTable> _growth=[];
    public LocalClassReplacementPolicy? ClassReplacementPolicy { get; private set; }
    public int Prepare(IEnumerable<byte> jobs)
    {
        lock(_gate)
        {
            Tables();var index=resources.ReadIndex("character",1024*1024);
            foreach(byte job in jobs.Distinct())
            {
                if(_growth.ContainsKey(job))continue;
                if(!index.Entries.TryGetValue(job,out string? path))throw new InvalidDataException("Character growth job is absent");
                _growth.Add(job,LocalGrowthTable.Parse(resources.ReadText(path,1024*1024)));
            }
            return _growth.Count;
        }
    }
    private void Tables()
    {
        if(!_thresholds.IsDefault)return;
        var thresholds=ValidateThresholds(resources.ReadExperienceThresholds(1024*1024));
        var points=ParsePointTables(resources.ReadText("etc/sptable.etc",1024*1024));
        var replacement=ParseClassReplacement(resources.ReadText("character/growup.etc",1024*1024));
        _proficiency=ParseProficiency(resources.ReadText("etc/honorlevel.etc",1024*1024));
        _thresholds=thresholds;_sp=points.Sp;_tp=points.Tp;ClassReplacementPolicy=replacement;
    }
    public LocalProficiency Project(ulong experience)
        =>(_proficiency??throw new InvalidOperationException("Proficiency table is not prepared")).Project(experience);
    public static LocalProficiencyTable ParseProficiency(string text)
    {
        var tokens=LocalGameplayResourceText.Section(text,"honor expert exp table")
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is 0 or >8192||tokens.Length%2!=0)
            throw new InvalidDataException("Missing or incomplete honor expert exp table");
        var costs=ImmutableArray.CreateBuilder<ulong>(tokens.Length/2);
        for(int i=0;i<tokens.Length;i+=2)
        {
            string value=tokens[i+1];
            if(!int.TryParse(tokens[i],NumberStyles.None,CultureInfo.InvariantCulture,out int level)||level!=costs.Count+1
                ||value.Length<3||value[0]!='`'||value[^1]!='`'
                ||!ulong.TryParse(value.AsSpan(1,value.Length-2),NumberStyles.None,CultureInfo.InvariantCulture,out ulong cost))
                throw new InvalidDataException("Invalid honor expert exp table row");
            costs.Add(cost);
        }
        return new(costs.MoveToImmutable());
    }
    public static LocalClassReplacementPolicy ParseClassReplacement(string text)
    {
        var levels=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"grow up change lv"));
        var gold=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"grow up change gold"));
        if(levels.Length!=2 || levels[0]<1 || levels[1]<levels[0] || levels[1]>LocalProgressionRules.MaximumLevel
            || gold.IsDefaultOrEmpty || gold.Any(value=>value<0))
            throw new InvalidDataException("Class replacement requires a valid level range and gold table");
        return new((byte)levels[0],(byte)levels[1],gold.Select(value=>(uint)value).ToImmutableArray());
    }
    public long ThresholdForNext(byte level)
    {lock(_gate){if(_thresholds.IsDefault)throw new InvalidOperationException("Progression tables must be prepared outside the owner");return level is 0 || level>_thresholds.Length ? long.MaxValue : _thresholds[level-1];}}
    public ushort SkillPointsAtLevel(byte level)
    {lock(_gate){if(_sp is null)throw new InvalidOperationException("Progression tables must be prepared outside the owner");return _sp.TryGetValue(level,out ushort points)?points:throw new InvalidDataException("PVF SP award is absent for level");}}
    public ushort TraitPointsAtLevel(byte level)
    {lock(_gate){if(_tp is null)throw new InvalidOperationException("Progression tables must be prepared outside the owner");return level is >0 and <50 ? (ushort)0 : _tp.TryGetValue(level,out ushort points)?points:throw new InvalidDataException("PVF TP award is absent for level");}}
    public LocalCharacterStats Growth(byte job,byte level,byte growType,LocalCharacterStats saved)
    {
        lock(_gate)
        {
            if(!_growth.TryGetValue(job,out var table))throw new InvalidOperationException("Character growth must be prepared outside the owner");
            var calculated=table.Compute(level,growType);
            // Existing non-growth fields remain saved facts; baseline account bonuses
            // are explicit local policy matching the established initial template.
            var values=saved.Values.SetItems(calculated);
            values=values.SetItem("hp_max",checked(values["hp_max"]+9800)).SetItem("mp_max",checked(values["mp_max"]+10500));
            if(values["hp_max"]>uint.MaxValue || values["mp_max"]>uint.MaxValue)throw new InvalidDataException("Growth bonuses exceed native HP/MP capacity");
            return new(values);
        }
    }
    public static ImmutableArray<long> ParseThresholds(string text)
    {
        var rows=Regex.Matches(text,@"\S+").Select(m=>
            long.TryParse(m.Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long n) && n>=0
            ? n : throw new InvalidDataException("Invalid PVF experience threshold")).ToImmutableArray();
        return ValidateThresholds(rows);
    }
    internal static ImmutableArray<long> ValidateThresholds(ImmutableArray<long> rows)
    {
        if(rows.IsDefault || rows.Length<LocalProgressionRules.MaximumLevel || rows.Any(n=>n<0)
            || rows.Zip(rows.Skip(1)).Any(pair=>pair.First>pair.Second))
            throw new InvalidDataException("PVF experience table is incomplete or not monotonic");
        return rows.Take(LocalProgressionRules.MaximumLevel).ToImmutableArray();
    }
    public static ImmutableDictionary<byte,ushort> ParseSkillPoints(string text)
        =>ParsePoints(text,"sp table");
    internal static (ImmutableDictionary<byte,ushort> Sp,ImmutableDictionary<byte,ushort> Tp) ParsePointTables(string text)
    {
        var sp=ParseSkillPoints(text);var tp=ParsePoints(text,"tp table");
        for(int level=1;level<=LocalProgressionRules.MaximumLevel;level++)
        {
            if(!sp.ContainsKey((byte)level))throw new InvalidDataException("PVF SP award is absent for supported level");
            if(level>=50 && !tp.ContainsKey((byte)level))throw new InvalidDataException("PVF TP award is absent for supported level");
        }
        return(sp,tp);
    }
    private static ImmutableDictionary<byte,ushort> ParsePoints(string text,string tag)
    {
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,tag));
        if(values.IsDefaultOrEmpty || values.Length%2!=0)throw new InvalidDataException(tag+" requires complete level/award pairs");
        var rows=ImmutableDictionary.CreateBuilder<byte,ushort>();
        for(int i=0;i<values.Length;i+=2)
        {
            if(values[i] is <=0 or >byte.MaxValue || values[i+1] is <0 or >ushort.MaxValue
                || !rows.TryAdd((byte)values[i],(ushort)values[i+1]))throw new InvalidDataException("Invalid or duplicate "+tag+" row");
        }
        return rows.ToImmutable();
    }
}
public sealed class LocalGrowthTable
{
    private static readonly (string Tag,string Key)[] Fields=[("HP MAX","hp_max"),("MP MAX","mp_max"),("physical attack","strength"),
        ("physical defense","vitality"),("magical attack","intelligence"),("magical defense","spirit"),("fire resistance","fire_resistance"),
        ("water resistance","water_resistance"),("dark resistance","dark_resistance"),("light resistance","light_resistance"),("inventory limit","inventory_limit"),
        ("HP regen speed","hp_regen_speed"),("MP regen speed","mp_regen_speed"),("move speed","move_speed"),("attack speed","attack_speed"),
        ("cast speed","cast_speed"),("hit recovery","hit_recovery"),("jump power","jump_power"),("weight","weight")];
    private readonly ImmutableDictionary<string,decimal> _initial;
    private readonly ImmutableDictionary<(int Branch,int Stage),ImmutableDictionary<string,decimal>> _growth;
    private LocalGrowthTable(ImmutableDictionary<string,decimal> initial,ImmutableDictionary<(int,int),ImmutableDictionary<string,decimal>> growth)
    {_initial=initial;_growth=growth;}
    public static LocalGrowthTable Parse(string text)
    {
        var headings=Regex.Matches(text,@"\[(initial value|growtype (\d+)|awakening ([1-3]))\]",RegexOptions.IgnoreCase);
        var initial=ImmutableDictionary<string,decimal>.Empty;var growth=ImmutableDictionary.CreateBuilder<(int,int),ImmutableDictionary<string,decimal>>();int branch=0;
        for(int i=0;i<headings.Count;i++)
        {
            var heading=headings[i];int at=heading.Index+heading.Length;
            string body=text.Substring(at,(i+1<headings.Count?headings[i+1].Index:text.Length)-at);
            if(heading.Groups[2].Success)branch=int.Parse(heading.Groups[2].Value,CultureInfo.InvariantCulture);
            int stage=heading.Groups[3].Success?int.Parse(heading.Groups[3].Value,CultureInfo.InvariantCulture):0;
            var vector=ImmutableDictionary.CreateBuilder<string,decimal>();
            foreach(var field in Fields)
            {
                var match=Regex.Match(body,@"\["+Regex.Escape(field.Tag)+@"\]\s*(-?\d+(?:\.\d+)?)",RegexOptions.IgnoreCase);
                if(match.Success)vector.Add(field.Key,decimal.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture));
            }
            if(heading.Groups[1].Value.Equals("initial value",StringComparison.OrdinalIgnoreCase))initial=vector.ToImmutable();
            else if(branch<=0 || !growth.TryAdd((branch,stage),vector.ToImmutable()))throw new InvalidDataException("Duplicate or unowned character growth block");
        }
        foreach(string key in new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit"})
            if(!initial.ContainsKey(key) || !growth.TryGetValue((1,0),out var baseGrowth) || !baseGrowth.ContainsKey(key))throw new InvalidDataException("Missing initial/base character growth field");
        return new(initial,growth.ToImmutable());
    }
    public ImmutableDictionary<string,long> Compute(byte level,byte growType)
    {
        if(level==0 || growType>0x3f || (growType&15)>5)throw new InvalidDataException("Invalid character growth inputs");
        int branch=(growType&15)+1,stage=growType>>4;int[] stageLevels=[15,50,75,100];
        if(!_growth.ContainsKey((branch,0)))throw new InvalidDataException("PVF growtype branch is absent");
        var values=Fields.ToDictionary(f=>f.Key,f=>_initial.GetValueOrDefault(f.Key));
        for(int levelTo=2;levelTo<=level;levelTo++)
            foreach(var field in Fields)
            {
                int active=levelTo>stageLevels[0]?branch:1;decimal delta=_growth[(1,0)].GetValueOrDefault(field.Key);
                if(_growth[(active,0)].TryGetValue(field.Key,out decimal own))delta=own;
                for(int s=1;s<=stage;s++)if(levelTo>stageLevels[s] && _growth.TryGetValue((active,s),out var awake) && awake.TryGetValue(field.Key,out decimal enhanced))delta=enhanced;
                values[field.Key]+=delta;
            }
        var result=values.ToImmutableDictionary(p=>p.Key,p=>checked((long)decimal.Truncate(p.Value*10)));
        foreach(var field in result)
        {
            bool signed=field.Key.EndsWith("_resistance",StringComparison.Ordinal);
            long max=field.Key is "hp_max" or "mp_max" or "inventory_limit" or "move_speed" or "weight" ? uint.MaxValue : signed?short.MaxValue:ushort.MaxValue;
            if(field.Value<(signed?short.MinValue:0) || field.Value>max)throw new InvalidDataException("Character growth exceeds native stat capacity");
        }
        return result;
    }
}
