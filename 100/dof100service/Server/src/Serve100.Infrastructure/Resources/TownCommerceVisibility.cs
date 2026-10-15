using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native quest visibility distinguishes accept/clear/clearable. Only the first
// two have complete persisted facts here. Conflicting effects, sequence rules
// and other visibility owners are explicitly closed rather than guessed.
internal sealed class TownCommerceVisibility
{
    private sealed record Rule(ushort Quest,bool Clear,bool Show);
    private readonly HashSet<uint> _hidden=[];
    private readonly HashSet<uint> _blocked=[];
    private readonly Dictionary<uint,List<Rule>> _rules=[];
    public bool Allows(LocalCharacter character,uint npc)
    {
        if(_blocked.Contains(npc))return false;
        bool shown=!_hidden.Contains(npc);
        if(!_rules.TryGetValue(npc,out var rules))return shown;
        foreach(var rule in rules)
            if(rule.Clear?character.Gameplay.Quests.Cleared.GetValueOrDefault(rule.Quest)!=0
                :character.Gameplay.Quests.Active.ContainsKey(rule.Quest)
                    || !rule.Show&&character.Gameplay.Quests.Cleared.GetValueOrDefault(rule.Quest)!=0)
            {if(!rule.Show)return false;shown=true;}
        return shown;
    }
    public static TownCommerceVisibility Read(CommerceResourceTexts resources,IReadOnlyDictionary<uint,string> npcs,List<TownCommerceGap> gaps)
    {
        var result=new TownCommerceVisibility();
        void Block(uint npc,string path,string reason)
        {if(result._blocked.Add(npc))gaps.Add(new(npc,0,path,reason));}
        var sequenceQuests=new HashSet<int>();
        if(resources.OptionalText("etc/hiddenNpc.etc") is {} hidden)
        {
            foreach(int id in LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(hidden,"hidden npc")))
                if(id<=0)throw new InvalidDataException("Hidden NPC identity is invalid");else result._hidden.Add((uint)id);
            var sequence=LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(hidden,"npc visibility quest sequence"));
            if(sequence.Length%3!=0)throw new InvalidDataException("NPC visibility sequence is malformed");
            foreach(var row in sequence.Chunk(3)){sequenceQuests.Add(row[0]);sequenceQuests.Add(row[1]);}
        }
        foreach(var (npc,script) in npcs)
            if(Regex.IsMatch(script,@"(?im)^\s*\[(?:upgrade|set invisible on proc|default npc visible|visible trigger quest|hide trigger quest)\]"))
                Block(npc,resources.Resolve("npc",npc),"NPC has an unsupported dynamic visibility or replacement rule");
        foreach(var (id,path) in resources.OptionalIndex("quest"))
        {
            string script=resources.Text(path);
            string legacy=CommerceResourceTexts.Section(script,"visible npc").Trim();
            if(uint.TryParse(legacy,out uint legacyNpc)&&npcs.ContainsKey(legacyNpc))
                Block(legacyNpc,path,"Legacy visible-NPC quest action is not a persisted visibility predicate");
            foreach(string body in LocalGameplayResourceText.Blocks(script,"npc visibility"))
            {
                string targetText=LocalGameplayResourceText.Section(body,"npc");
                bool plainTargets=Regex.IsMatch(targetText,@"\A\s*(?:\d+\s*)*\z");
                // Unknown decoded tokens (for example {7=``}) must not be erased
                // to grant visibility. Identify mentioned merchants only to close
                // them; unrelated ordinary merchants remain available.
                var targets=Regex.Matches(targetText,@"\d+").Select(m=>uint.TryParse(m.Value,out uint n)?n:0)
                    .Where(n=>n>0&&npcs.ContainsKey(n)).Distinct().ToArray();
                if(targets.Length==0)continue;
                string condition=LocalGameplayResourceText.Section(body,"condition");
                string visibility=LocalGameplayResourceText.Section(body,"visibility");
                bool supported=plainTargets && id is >0 and <=ushort.MaxValue && !sequenceQuests.Contains((int)id)
                    && condition is "`[accept]`" or "`[clear]`" && visibility is "`[show]`" or "`[hide]`" or "`[delete]`"
                    && Regex.Matches(body,@"(?im)^\s*\[([^/\]\r\n]+)\]").All(m=>m.Groups[1].Value is "npc" or "condition" or "visibility");
                foreach(uint npc in targets)
                {
                    if(!supported){Block(npc,path,"Quest visibility requires an unsupported condition, sequence or extra field");continue;}
                    if(!result._rules.TryGetValue(npc,out var rules))result._rules.Add(npc,rules=[]);
                    rules.Add(new((ushort)id,condition=="`[clear]`",visibility=="`[show]`"));
                }
            }
        }
        foreach(uint npc in result._hidden.Where(npcs.ContainsKey))
            if(!result._rules.ContainsKey(npc))Block(npc,"etc/hiddenNpc.etc","NPC is hidden by default without a supported quest-show rule");
        return result;
    }
}
