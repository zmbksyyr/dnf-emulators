using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Native quest visibility distinguishes accept/clear/clearable. Only the first
// two have complete persisted facts here. A completed mandatory descendant can
// restore an earlier hidden NPC; unrelated conflicts and unknown owners stay closed.
internal sealed class TownCommerceVisibility
{
    private sealed record Rule(ushort Quest,bool Clear,bool Show)
    {public ImmutableHashSet<ushort> Earlier {get;init;}=ImmutableHashSet<ushort>.Empty;}
    private readonly HashSet<uint> _hidden=[];
    private readonly HashSet<uint> _blocked=[];
    private readonly Dictionary<uint,List<Rule>> _rules=[];
    public bool Allows(LocalCharacter character,uint npc)
    {
        if(_blocked.Contains(npc))return false;
        bool shown=!_hidden.Contains(npc);
        if(!_rules.TryGetValue(npc,out var rules))return shown;
        var applied=rules.Where(rule=>rule.Clear?character.Gameplay.Quests.Cleared.GetValueOrDefault(rule.Quest)!=0
                :character.Gameplay.Quests.Active.ContainsKey(rule.Quest)
                    || !rule.Show&&character.Gameplay.Quests.Cleared.GetValueOrDefault(rule.Quest)!=0).ToArray();
        foreach(var hidden in applied.Where(rule=>!rule.Show))
        {
            // A newly accepted repeat is not older than a saved completion.
            if(character.Gameplay.Quests.Active.ContainsKey(hidden.Quest)
                || !applied.Any(later=>later.Show&&later.Clear&&!character.Gameplay.Quests.Active.ContainsKey(later.Quest)
                    && (later.Quest==hidden.Quest?!hidden.Clear:later.Earlier.Contains(hidden.Quest))))return false;
        }
        return shown||applied.Any(rule=>rule.Show);
    }
    public static TownCommerceVisibility Read(CommerceResourceTexts resources,IReadOnlyDictionary<uint,string> npcs,List<TownCommerceGap> gaps)
    {
        var result=new TownCommerceVisibility();
        var order=new QuestOrder();
        void Block(uint npc,string path,string reason)
        {if(result._blocked.Add(npc))gaps.Add(new(npc,0,path,reason));}
        var sequenceQuests=new HashSet<int>();
        bool hopeReplacement=false;
        if(resources.OptionalText("etc/hiddenNpc.etc") is {} hidden)
        {
            foreach(int id in LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(hidden,"hidden npc")))
                if(id<=0)throw new InvalidDataException("Hidden NPC identity is invalid");else result._hidden.Add((uint)id);
            var sequence=LocalGameplayResourceText.Integers(CommerceResourceTexts.Block(hidden,"npc visibility quest sequence"));
            if(sequence.Length%3!=0)throw new InvalidDataException("NPC visibility sequence is malformed");
            foreach(var row in sequence.Chunk(3))
            {
                sequenceQuests.Add(row[0]);sequenceQuests.Add(row[1]);
                if(row is [6356,5962,1])hopeReplacement=true;
            }
        }
        foreach(var (npc,script) in npcs)
            if(Regex.IsMatch(script,@"(?im)^\s*\[(?:upgrade|set invisible on proc|default npc visible|visible trigger quest|hide trigger quest)\]"))
                Block(npc,resources.Resolve("npc",npc),"NPC has an unsupported dynamic visibility or replacement rule");
        foreach(var (id,path) in resources.OptionalIndex("quest"))
        {
            string script=resources.Text(path);
            if(id is >0 and <=ushort.MaxValue)order.Read((ushort)id,script);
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
                // 黑市同一摊位的两个 NPC。5962 显示赛贝琳，6356 完成后将其隐藏并显示乔斯拉。
                // 6356 的 hide 优先于 5962 的 show；其余有序任务仍须单独确认。
                bool replacement=hopeReplacement&&targets.Length==1&&(id,targets[0],condition,visibility) is
                    (5962,611,"`[accept]`" or "`[clear]`","`[show]`") or (6356,611,"`[clear]`","`[hide]`")
                    or (6356,100000175,"`[clear]`","`[show]`");
                bool supported=plainTargets && id is >0 and <=ushort.MaxValue && (!sequenceQuests.Contains((int)id)||replacement)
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
        foreach(var (npc,rules) in result._rules)
        {
            if(rules.Count>256){Block(npc,"quest","NPC visibility rule count exceeds preparation capacity");continue;}
            for(int at=0;at<rules.Count;at++)
                if(rules[at] is {Show:true,Clear:true} later)
                    rules[at]=later with {Earlier=rules.Where(earlier=>!earlier.Show&&earlier.Quest!=later.Quest
                        && order.After(later.Quest,earlier.Quest)&&!order.After(earlier.Quest,later.Quest))
                        .Select(earlier=>earlier.Quest).ToImmutableHashSet()};
        }
        return result;
    }

    // Preparation-only proof cache, discarded after the immutable per-rule sets
    // are frozen. Alternative prerequisite blocks are OR; rows within one are AND.
    private sealed class QuestOrder
    {
        private readonly Dictionary<ushort,ushort[][]?> _required=[];
        private readonly Dictionary<(ushort,ushort),bool> _proofs=[];
        public void Read(ushort id,string text)
        {
            var blocks=Regex.Matches(text,@"(?ims)^[ \t]*\[pre required quest\][ \t]*\r?\n(.*?)^[ \t]*\[/pre required quest\][ \t]*(?=\r?$)");
            int starts=Regex.Matches(text,@"(?im)^[ \t]*\[pre required quest\]").Count;
            int ends=Regex.Matches(text,@"(?im)^[ \t]*\[/pre required quest\]").Count;
            ushort[][]? groups=null;
            if(starts==blocks.Count&&ends==blocks.Count&&blocks.Count<=64)
                try
                {
                    groups=blocks.Select(block=>LocalGameplayResourceText.Integers(block.Groups[1].Value)
                        .Select(value=>value is >0 and <=ushort.MaxValue?(ushort)value:throw new InvalidDataException()).ToArray()).ToArray();
                    if(groups.Any(group=>group.Length is 0 or >64))groups=null;
                }
                catch(InvalidDataException){/* Unproven order never overrides a hide. */}
            _required.Add(id,groups);
        }
        public bool After(ushort later,ushort earlier)
        {
            if(later==earlier)return false;
            if(_proofs.TryGetValue((later,earlier),out bool cached))return cached;
            if(_proofs.Count>=65536)return false;
            int budget=8192;bool valid=true;var visiting=new HashSet<ushort>();
            bool Visit(ushort id,int depth)
            {
                if(id==earlier)return true;
                if(depth>=128||--budget<0||!visiting.Add(id)){valid=false;return false;}
                try
                {
                    if(!_required.TryGetValue(id,out var groups)||groups is null){valid=false;return false;}
                    if(groups.Length==0)return false;
                    bool all=true;
                    foreach(var group in groups)
                    {
                        bool any=false;
                        foreach(ushort required in group)any|=Visit(required,depth+1);
                        all&=any;
                    }
                    return all;
                }
                finally{visiting.Remove(id);}
            }
            bool result=Visit(later,0)&&valid;_proofs.Add((later,earlier),result);return result;
        }
    }
}
