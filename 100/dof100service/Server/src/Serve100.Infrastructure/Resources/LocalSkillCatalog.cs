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
    private readonly Dictionary<byte,ImmutableDictionary<byte,ImmutableArray<LocalAdvancementSkillGrant>>> _advancement=[];
    private readonly Dictionary<byte,ImmutableDictionary<byte,LocalAdvancementBranch>> _namedBranches=[];
    private readonly Dictionary<byte,string> _characterPaths=[];
    private readonly Dictionary<byte,ImmutableArray<LocalLearnedSkill>> _initial=[];
    private ImmutableArray<LocalComboGroup> _comboPreset=[];
    private ImmutableArray<int> _comboShortcuts=[];
    private readonly Dictionary<byte,ImmutableArray<LocalSkillDefinition>> _secondAwakenings=[];
    private readonly Dictionary<(byte,ushort),LocalSkillDefinition> _definitions=[];
    private readonly Dictionary<(byte,ushort),string> _unsupported=[];
    private readonly HashSet<byte> _prepared=[];
    private sealed record PreparedSkill(LocalSkillDefinition? Definition,string? Rejection);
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
                var advancementIds=_advancement[job].Values.SelectMany(v=>v).Select(v=>v.Id).ToHashSet();
                foreach(var row in list)
                {
                    if(row.Key is <=0 or >ushort.MaxValue)continue;ushort id=(ushort)row.Key;
                    byte freeLevel=grants.GetValueOrDefault(id);bool advancement=advancementIds.Contains(id);
                    string path=row.Value;
                    string key=string.Create(System.Globalization.CultureInfo.InvariantCulture,$"{job}|{id}|{freeLevel}|{advancement}|{path}");
                    var parsed=resources.Cached("skill-definition",key,()=>
                    {
                        try{return new PreparedSkill(Parse(id,resources.ReadText(path,1024*1024),freeLevel,resources.Probe(path).Sha256,advancement),null);}
                        catch(InvalidDataException ex){return new PreparedSkill(null,ex.Message);}
                    });
                    if(parsed.Definition is {} definition)_definitions[(job,id)]=definition;
                    else _unsupported[(job,id)]=$"job={job}, id={id}, path={path}: {parsed.Rejection}";
                }
                _secondAwakenings[job]=_definitions.Where(p=>p.Key.Item1==job&&p.Value.SecondAwakening)
                    .Select(p=>p.Value).OrderBy(d=>d.Id).ToImmutableArray();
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
    public ImmutableArray<LocalSkillDefinition> SecondAwakenings(byte job)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill job must be prepared outside the session owner");
            return _secondAwakenings[job];
        }
    }
    private ImmutableDictionary<ushort,byte> Grants(byte job)
    {
        if(_grants.TryGetValue(job,out var saved))return saved;
        var characters=resources.ReadIndex("character",1024*1024);
        if(!characters.Entries.TryGetValue(job,out string? path))throw new InvalidDataException($"Character job is absent from PVF: job={job}, index={characters.SourcePath}");
        _characterPaths[job]=path;
        try
        {
            string text=resources.ReadText(path,1024*1024);
            var initial=ParseGrants(text);
            if(job==9)PrepareComboPreset(text);
            var stages=new Dictionary<byte,ImmutableArray<int>>();
            var advancement=ParseAdvancementGrants(text,stages);
            var names=Regex.Matches(LocalGameplayResourceText.Section(text,"growtype name"),@"`([^`]*)`").Select(m=>m.Groups[1].Value.Trim()).ToArray();
            // A growtype block alone may be an unfinished resource placeholder.
            // This is a resource-integrity policy, not a claim about UI filtering.
            _namedBranches[job]=stages.Keys.Where(i=>i<names.Length && names[i].Length>0
                    && !names[i].StartsWith("//",StringComparison.Ordinal) && (i==0 || names[i]!=names[0]))
                .ToImmutableDictionary(i=>i,i=>new LocalAdvancementBranch(i,names[i],stages[i]));
            _advancement[job]=advancement;_grants[job]=saved=initial;return saved;
        }
        catch(InvalidDataException ex){throw new InvalidDataException($"Invalid initial skill grants: job={job}, character={path}: {ex.Message}",ex);}
    }
    public bool SupportsBranch(byte job,byte grow)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill grants must be prepared outside the session owner");
            return grow is >=1 and <=5 && _namedBranches[job].ContainsKey(grow)
                && _advancement[job].TryGetValue(grow,out var grants) && grants.All(g=>_definitions.ContainsKey((job,g.Id)));
        }
    }
    public ImmutableArray<LocalAdvancementBranch> AdvancementBranches(byte job)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))return [];
            return _namedBranches[job].Values
                .Where(b=>job is 9 or 10
                    ?b.Id==0 && _advancement[job][0].All(g=>_definitions.ContainsKey((job,g.Id)))
                    :SupportsBranch(job,b.Id))
                .OrderBy(b=>b.Id).ToImmutableArray();
        }
    }
    public ImmutableArray<LocalSkillRequirement> AdvancementGrants(byte job,byte level,byte growType)
    {
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill grants must be prepared outside the session owner");
            int stage=growType>>4;byte branch=(byte)(growType&15);
            if(stage>3 || branch>5)throw new InvalidDataException("Invalid character advancement identity");
            if(branch>0 && !SupportsBranch(job,branch))throw new InvalidDataException("Character branch has no complete named PVF definition");
            if(!_advancement[job].TryGetValue(branch,out var grants))throw new InvalidDataException("Character branch is absent from PVF");
            var result=ImmutableArray.CreateBuilder<LocalSkillRequirement>();
            foreach(var group in grants.Where(g=>g.RequiredLevel<=level && g.Awakening<=stage).GroupBy(g=>g.Id))
            {
                byte rank=group.Max(g=>g.Level);
                if(Get(job,group.Key) is null)throw new InvalidDataException($"Advancement skill cannot be prepared: job={job}, branch={branch}, stage={stage}, id={group.Key}");
                result.Add(new(group.Key,rank));
            }
            return result.OrderBy(g=>g.Id).ToImmutableArray();
        }
    }
    public static ImmutableDictionary<byte,ImmutableArray<LocalAdvancementSkillGrant>> ParseAdvancementGrants(string text)
        =>ParseAdvancementGrants(text,null);

    private static ImmutableDictionary<byte,ImmutableArray<LocalAdvancementSkillGrant>> ParseAdvancementGrants(
        string text,Dictionary<byte,ImmutableArray<int>>? declaredStages)
    {
        var starts=Regex.Matches(text,@"(?im)^[ \t]*\[growtype\s+(\d+)\][ \t]*\r?$");
        var result=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalAdvancementSkillGrant>>();
        for(int index=0;index<starts.Count;index++)
        {
            int number=int.Parse(starts[index].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            if(number is <1 or >6)throw new InvalidDataException("Unsupported character branch");
            int at=starts[index].Index+starts[index].Length;
            string block=text.Substring(at,(index+1<starts.Count?starts[index+1].Index:text.Length)-at);
            var stages=Regex.Matches(block,@"(?im)^[ \t]*\[awakening\s+(\d+)\][ \t]*\r?$");
            string ordinary=stages.Count==0?block:block[..stages[0].Index];
            var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(ordinary,"skill"));
            if(values.Length%3!=0)throw new InvalidDataException("Branch skill grants require complete triples");
            var rows=ImmutableArray.CreateBuilder<LocalAdvancementSkillGrant>();
            for(int i=0;i<values.Length;i+=3)Add(values[i],values[i+1],values[i+2],0);
            var seenStages=new HashSet<int>();
            for(int stageIndex=0;stageIndex<stages.Count;stageIndex++)
            {
                int stage=int.Parse(stages[stageIndex].Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                if(stage is <1 or >3 || !seenStages.Add(stage))throw new InvalidDataException("Invalid or repeated character awakening stage");
                int from=stages[stageIndex].Index+stages[stageIndex].Length;
                string stageBlock=block.Substring(from,(stageIndex+1<stages.Count?stages[stageIndex+1].Index:block.Length)-from);
                var pairs=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(stageBlock,"awakening skill"));
                if(pairs.Length%2!=0)throw new InvalidDataException("Awakening skill grants require complete pairs");
                for(int i=0;i<pairs.Length;i+=2)Add(pairs[i],pairs[i+1],1,stage);
            }
            if(!result.TryAdd((byte)(number-1),rows.ToImmutable()))throw new InvalidDataException("Repeated character branch");
            // A declared awakening can be valid even when it grants no automatic skill.
            declaredStages?.Add((byte)(number-1),[0,..seenStages.Order()]);
            void Add(int id,int rank,int requiredLevel,int awakening)
            {
                if(id is <=0 or >ushort.MaxValue || rank is <0 or >byte.MaxValue || requiredLevel is <=0 or >byte.MaxValue)
                    throw new InvalidDataException("Invalid character advancement skill grant");
                // Some branches explicitly declare zero (female slayer branch 5,
                // skill 1). Zero grants no rank and does not erase saved learning.
                if(rank==0)return;
                if(rows.Any(g=>g.Id==id && g.Awakening==awakening))throw new InvalidDataException("Duplicate character advancement skill grant");
                rows.Add(new((ushort)id,(byte)rank,(byte)requiredLevel,(byte)awakening));
            }
        }
        if(result.Count==0)throw new InvalidDataException("Character growtype blocks are absent");
        return result.ToImmutable();
    }
    public ImmutableArray<LocalComboGroup> ComboPreset(byte job)
    {
        if(job!=9)return [];
        lock(_gate)
        {
            if(!_prepared.Contains(job))throw new InvalidOperationException("Skill job must be prepared outside the session owner");
            return _comboPreset;
        }
    }
    private void PrepareComboPreset(string text)
    {
        // DSSwordman.chr assigns the final two chains differently from comboset4/5.skl.
        var groups=ImmutableArray.CreateBuilder<LocalComboGroup>(6);
        string combo=LocalGameplayResourceText.Section(text,"preset combo skill");
        foreach(string part in combo.Split("`combo`",StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
        {
            var ids=LocalGameplayResourceText.Integers(part);
            if(ids.Length is <2 or >7 || ids.Any(id=>id is <=0 or >ushort.MaxValue))
                throw new InvalidDataException("Invalid Dark Knight preset combo skill");
            groups.Add(new((ushort)ids[0],ids.Skip(1).Select(id=>(ushort)id).ToImmutableArray()));
        }
        var preset=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"preset skill"));
        if(groups.Count!=6 || preset.Length<12 || !groups.Select(g=>(int)g.Root).SequenceEqual(preset.Take(6)))
            throw new InvalidDataException("Dark Knight preset shortcuts must begin with the six combo roots");
        _comboPreset=groups.MoveToImmutable();
        _comboShortcuts=preset[..12];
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
                // Keep gaps for unlearned preset skills. Combo children start after the twelve shortcuts.
                int slot=-1;
                if(definition.Active)
                {
                    if(job==9)slot=_comboShortcuts.IndexOf(grant.Key);
                    else if(active<shortcuts.Length)slot=shortcuts[active++];
                }
                if(slot<0)slot=unbound++;
                rows.Add(new(grant.Key,grant.Value,checked((ushort)slot)));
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
    public static LocalSkillDefinition Parse(ushort id,string text,byte freeLevel=0,string? sourceHash=null,bool characterGrant=false)
    {
        string first=LocalGameplayResourceText.Tag(Repeated(text,"type"));
        string second=LocalGameplayResourceText.Tag(Repeated(text,"skill type"));
        if(first is not ("" or "active" or "passive") || second is not ("" or "active" or "passive")
            || first.Length>0 && second.Length>0 && first!=second)
            throw new InvalidDataException("Unknown or conflicting native skill type");
        // Five native skills (job 4: 253/298/299, job 8: 138/139) declare no type at all; they are cast skills.
        string type=first.Length>0?first:second.Length>0?second:"active";
        bool fixedLevel=Regex.IsMatch(text,@"(?im)^[ \t]*\[fixed level skill\]");
        var specialCosts=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"special purchase cost"));
        var features=LocalGameplayResourceText.Blocks(text,"feature skill type").Select(LocalGameplayResourceText.Integers).ToArray();
        var feature=features.FirstOrDefault([]);
        // Some native TP skills repeat the same scalar (Gunner/SilverBulletEx).
        // Accept that redundancy without accepting conflicting declarations.
        if(features.Length>1 && (feature.Length!=1 || features.Any(value=>!value.SequenceEqual(feature))))
            throw new InvalidDataException("Conflicting or invalid repeated feature skill type");
        bool ordinary=!fixedLevel && specialCosts.All(n=>n==0)
            && feature.IsEmpty;
        bool tp=!fixedLevel && feature.SequenceEqual(new[]{1}) && !specialCosts.IsEmpty;
        var costs=LocalGameplayResourceText.Integers(Last(text,"purchase cost"));
        var max=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"maximum level"));
        var interval=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"required level range"));
        var required=LocalGameplayResourceText.Integers(Last(text,"pre required skill"));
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
        bool grantedDefaultLevel=(freeLevel>0 || characterGrant) && !Regex.IsMatch(text,@"(?im)^[ \t]*\[required level\]");
        var result=new LocalSkillDefinition(id,type=="active",
            LocalGameplayResourceText.Scalar(text,"required level",(ordinary || tp) && !grantedDefaultLevel?0:1),interval.IsEmpty?0:interval[0],
            ordinary || tp?max:max.IsEmpty?[0]:max,LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"growtype maximum level")),
            LocalGameplayResourceText.Blocks(text,"skill fitness growtype").SelectMany(block=>LocalGameplayResourceText.Integers(block)).ToImmutableArray(),
            LocalGameplayResourceText.Blocks(text,"skill fitness second growtype").SelectMany(block=>LocalGameplayResourceText.Integers(block)).ToImmutableArray(),
            ParseAwakeningMaximum(text),
            ordinary?costs:costs.IsEmpty?[0]:costs,prerequisites.ToImmutable(),freeLevel,
            sourceHash??Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),ordinary)
            {TpCosts=tp?specialCosts:[],GuildSkill=Regex.IsMatch(text,@"(?im)^[ \t]*\[guild skill\]"),
                SecondAwakening=Repeated(text,"awakening").Trim()=="2",
                QuestDiscount=ParseQuestDiscount(text),ThirdAwakeningRequirements=ParseThirdAwakeningRequirements(text)};
        LocalSkillsRules.ValidateDefinition(result);return result;
    }
    // Several native skill files paste the same declaration twice; only identical copies are redundant.
    private static string Repeated(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        if(blocks.Any(block=>!Words(block).SequenceEqual(Words(blocks[0]))))
            throw new InvalidDataException("Conflicting repeated PVF declaration: "+tag);
        return blocks.FirstOrDefault("");
        static string[] Words(string block)=>block.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    }
    // Policy, not observed client behavior: job 4 skill 49 (cost 10, then 40), job 6 skill 122 and job 14 skill 68
    // (prerequisites) carry two different values, and the later declaration wins.
    private static string Last(string text,string tag)=>LocalGameplayResourceText.Blocks(text,tag).LastOrDefault("");
    private static LocalSkillQuestDiscount? ParseQuestDiscount(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"sp discount quest").Select(LocalGameplayResourceText.Integers).ToArray();
        var values=blocks.FirstOrDefault([]);
        if(blocks.Any(block=>!block.SequenceEqual(values)))throw new InvalidDataException("Conflicting repeated skill quest discount");
        if(values.IsEmpty)return null;
        if(values.Length<2 || values[0] is <=0 or >=30000 || values.Skip(1).Any(n=>n<0))throw new InvalidDataException("Invalid skill quest discount");
        return new((ushort)values[0],values.RemoveAt(0));
    }
    private static ImmutableDictionary<int,bool> ParseThirdAwakeningRequirements(string text)
    {
        var values=LocalGameplayResourceText.Integers(Repeated(text,"enable by third awakening quest"));
        if(values.Length%2!=0)throw new InvalidDataException("Incomplete third awakening skill requirement");
        var result=ImmutableDictionary.CreateBuilder<int,bool>();
        for(int i=0;i<values.Length;i+=2)
            if(values[i] is <1 or >2 || values[i+1] is <0 or >1 || !result.TryAdd(values[i],values[i+1]==1))
                throw new InvalidDataException("Invalid or repeated third awakening skill requirement");
        return result.ToImmutable();
    }
    private static ImmutableArray<int> ParseAwakeningMaximum(string text)
    {
        var current=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"awakening maximum level"));
        var legacy=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"second growtype maximum level"));
        if(current.IsEmpty && legacy.IsEmpty)return [];
        if(!current.IsEmpty && current.Length!=18 || !legacy.IsEmpty && legacy.Length!=12)
            throw new InvalidDataException("Unsupported or conflicting awakening maximum declaration");
        // Both tags write the same first two physical fields. BladeSoul.skl
        // repeats those values using the legacy form before adding stage 3.
        if(!current.IsEmpty && !legacy.IsEmpty && Enumerable.Range(0,6).Any(branch=>
            current[branch]!=legacy[branch*2] || current[6+branch]!=legacy[branch*2+1]))
            throw new InvalidDataException("Conflicting legacy and current awakening maxima");
        var normalized=ImmutableArray.CreateBuilder<int>(18);
        for(int branch=0;branch<6;branch++)for(int stage=0;stage<3;stage++)
            normalized.Add(!current.IsEmpty?current[stage*6+branch]:stage<2?legacy[branch*2+stage]:0);
        return normalized.ToImmutable();
    }
}
