using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalSkillCatalog(PvfResourceProvider resources) : ILocalSkillCatalog
{
    private readonly object _gate=new();
    private ImmutableDictionary<int,string>? _jobs;
    private readonly Dictionary<byte,ImmutableDictionary<int,string>> _lists=[];
    private readonly Dictionary<byte,ImmutableDictionary<ushort,byte>> _grants=[];
    private readonly Dictionary<byte,string> _characterPaths=[];
    private readonly Dictionary<byte,ImmutableArray<LocalLearnedSkill>> _initial=[];
    private readonly Dictionary<(byte,ushort),LocalSkillDefinition> _definitions=[];
    private readonly Dictionary<(byte,ushort),string> _unsupported=[];
    private readonly HashSet<byte> _prepared=[];
    public IReadOnlyDictionary<(byte Job,ushort Id),string> Unsupported=>_unsupported;
    public int Prepare(IEnumerable<byte> jobs)
    {
        lock(_gate)
        {
            foreach(byte job in jobs.Distinct())
            {
                if(_prepared.Contains(job))continue;
                _jobs??=LocalGameplayResourceText.List(resources.ReadText("skill/skilllist.lst",1024*1024),"skill");
                if(job>15 || !_jobs.TryGetValue(job,out string? listPath))throw new InvalidDataException($"Skill job is absent: job={job}, index=skill/skilllist.lst");
                var list=LocalGameplayResourceText.List(resources.ReadText(listPath,1024*1024),"skill");_lists[job]=list;
                var grants=Grants(job);
                foreach(var row in list)
                {
                    if(row.Key is <=0 or >ushort.MaxValue)continue;ushort id=(ushort)row.Key;
                    try{_definitions[(job,id)]=Parse(id,resources.ReadText(row.Value,1024*1024),grants.GetValueOrDefault(id),resources.Probe(row.Value).Sha256);}
                    catch(InvalidDataException ex){_unsupported[(job,id)]=$"job={job}, id={id}, path={row.Value}: {ex.Message}";}
                }
                _prepared.Add(job);
                try{_ = Initial(job);}
                catch{_prepared.Remove(job);throw;}
            }
            return _definitions.Count;
        }
    }
    public LocalSkillDefinition? Get(byte job,ushort id)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill job must be prepared outside the session owner");
            return _definitions.GetValueOrDefault((job,id));
        }
    }
    private ImmutableDictionary<ushort,byte> Grants(byte job)
    {
        if(_grants.TryGetValue(job,out var saved))return saved;
        var characters=resources.ReadIndex("character",1024*1024);
        if(!characters.Entries.TryGetValue(job,out string? path))throw new InvalidDataException($"Character job is absent from PVF: job={job}, index={characters.SourcePath}");
        _characterPaths[job]=path;
        try{_grants[job]=saved=ParseGrants(resources.ReadText(path,1024*1024));return saved;}
        catch(InvalidDataException ex){throw new InvalidDataException($"Invalid initial skill grants: job={job}, character={path}: {ex.Message}",ex);}
    }
    public ImmutableArray<LocalLearnedSkill> Initial(byte job)
    {
        lock(_gate)
        {
            if(_initial.TryGetValue(job,out var saved))return saved;
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill grants must be prepared outside the session owner");
            int active=0,unbound=102;ushort[] shortcuts=[0,1,2,6,7,8,9,10,11,3,4,5];
            var rows=ImmutableArray.CreateBuilder<LocalLearnedSkill>();
            foreach(var grant in Grants(job).OrderBy(p=>p.Key))
            {
                var definition=Get(job,grant.Key);
                if(definition is null)
                {
                    string path=_lists[job].GetValueOrDefault(grant.Key)??"<absent>";
                    string reason=_unsupported.GetValueOrDefault((job,grant.Key))??"Skill is absent from its job list";
                    throw new InvalidDataException($"Initial skill cannot be prepared: job={job}, id={grant.Key}, rank={grant.Value}, character={_characterPaths[job]}, list={_jobs![job]}, path={path}: {reason}");
                }
                ushort slot=definition.Active && active<shortcuts.Length ? shortcuts[active++] : checked((ushort)unbound++);
                rows.Add(new(grant.Key,grant.Value,slot));
            }
            saved=rows.ToImmutable();LocalSkillsRules.Validate(saved);_initial[job]=saved;return saved;
        }
    }
    public static ImmutableDictionary<ushort,byte> ParseGrants(string text)
    {
        var begin=Regex.Match(text,@"(?im)^[ \t]*\[initial value\][ \t]*\r?$");
        if(!begin.Success)throw new InvalidDataException("Character initial value block is absent");
        int at=begin.Index+begin.Length;
        var end=Regex.Match(text[at..],@"(?im)^[ \t]*\[growtype\s+\d+\]");
        if(!end.Success)throw new InvalidDataException("Character initial value block has no growtype boundary");
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text.Substring(at,end.Index),"skill"));
        if(values.Length%3!=0)throw new InvalidDataException("Native100 initial skill grants require complete triples");
        var result=ImmutableDictionary.CreateBuilder<ushort,byte>();
        for(int i=0;i<values.Length;i+=3)
        {
            if(values[i] is <=0 or >ushort.MaxValue || values[i+1] is <=0 or >byte.MaxValue || values[i+2]!=1)
                throw new InvalidDataException("Unsupported initial skill triple");
            ushort id=(ushort)values[i];byte rank=(byte)values[i+1];
            if(result.TryGetValue(id,out byte prior) && prior!=rank)throw new InvalidDataException("Conflicting initial skill rank");
            result[id]=rank;
        }
        return result.ToImmutable();
    }
    public static LocalSkillDefinition Parse(ushort id,string text,byte freeLevel=0,string? sourceHash=null)
    {
        string first=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"type"));
        string second=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(text,"skill type"));
        if(first is not ("" or "active" or "passive") || second is not ("" or "active" or "passive")
            || first.Length>0 && second.Length>0 && first!=second || first.Length==0 && second.Length==0)
            throw new InvalidDataException("Unknown or conflicting native skill type");
        bool ordinary=!Regex.IsMatch(text,@"(?im)^[ \t]*\[fixed level skill\]")
            && LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"special purchase cost")).All(n=>n==0)
            && LocalGameplayResourceText.Section(text,"feature skill type").Length==0;
        var costs=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"purchase cost"));
        var max=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"maximum level"));
        var interval=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"required level range"));
        var required=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"pre required skill"));
        if(interval.Length>1 || required.Length%2!=0)throw new InvalidDataException("Unsupported skill interval or prerequisite shape");
        var prerequisites=ImmutableArray.CreateBuilder<LocalSkillRequirement>();
        for(int i=0;i<required.Length;i+=2)
        {
            if(required[i] is <=0 or >ushort.MaxValue || required[i+1] is <=0 or >byte.MaxValue)throw new InvalidDataException("Invalid prerequisite skill");
            prerequisites.Add(new((ushort)required[i],(byte)required[i+1]));
        }
        // Native character scripts can explicitly grant a level-one passive whose
        // skill file omits its purchase-level declaration (job 9, skill 33).
        // Only that character-script grant authorizes the missing level; ordinary
        // purchasable entries without a grant still fail strict validation.
        bool grantedDefaultLevel=freeLevel>0 && !Regex.IsMatch(text,@"(?im)^[ \t]*\[required level\]");
        var result=new LocalSkillDefinition(id,(first.Length>0?first:second)=="active",
            LocalGameplayResourceText.Scalar(text,"required level",ordinary && !grantedDefaultLevel?0:1),interval.IsEmpty?0:interval[0],
            ordinary?max:max.IsEmpty?[0]:max,LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"growtype maximum level")),
            Fitness(text,"skill fitness growtype"),
            Fitness(text,"skill fitness second growtype"),
            [],
            ordinary?costs:costs.IsEmpty?[0]:costs,prerequisites.ToImmutable(),freeLevel,
            sourceHash??Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),ordinary)
            {AwakeningMaximum=AwakeningCaps(text)};
        LocalSkillsRules.ValidateDefinition(result);return result;
    }
    private static ImmutableArray<int> Fitness(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        // The matching second-awakening passive declares this empty list twice.
        // Only repeated empty lists have no ambiguity; valued duplicates still fail.
        if(blocks.Length>1 && blocks.All(string.IsNullOrWhiteSpace))return [];
        return LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,tag));
    }
    private static ImmutableArray<int> AwakeningCaps(string text)
    {
        const string current="awakening maximum level",legacy="second growtype maximum level";
        var stages=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,current));
        var branches=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,legacy));
        var declarations=Regex.Matches(text,@"(?im)^[ \t]*\[(awakening maximum level|second growtype maximum level)\][ \t]*");
        if(declarations.Count==0)return [];
        if(declarations.Cast<Match>().Any(m=>m.Groups[1].Value.Equals(current,StringComparison.OrdinalIgnoreCase)
            ? stages.Length!=18 || stages.Any(n=>n<0) : branches.Length!=12 || branches.Any(n=>n<0)))
            throw new InvalidDataException("Awakening cap table has an invalid shape");
        var caps=new int[18];
        foreach(Match declaration in declarations)
        {
            bool full=declaration.Groups[1].Value.Equals(current,StringComparison.OrdinalIgnoreCase);
            for(int branch=0;branch<6;branch++)for(int stage=0;stage<(full?3:2);stage++)
                caps[stage*6+branch]=full?stages[stage*6+branch]:branches[branch*2+stage];
        }
        return caps.ToImmutableArray();
    }
}
