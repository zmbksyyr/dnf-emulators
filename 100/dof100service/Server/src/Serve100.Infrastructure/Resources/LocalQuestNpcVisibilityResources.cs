using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalQuestNpcVisibilityResources(PvfResourceProvider resources)
{
    private sealed record Rule(uint Npc,ushort Quest,string Hash,string Condition,string Effect);
    private ILookup<uint,Rule>? _rules;
    private ILookup<uint,Rule> Rules=>_rules??=Read().ToLookup(r=>r.Npc);
    private ImmutableHashSet<ushort>? _illustrations;
    internal ImmutableHashSet<ushort> ClearIllustrations=>_illustrations??=ReadIllustrations();

    private ImmutableHashSet<ushort> ReadIllustrations()
    {
        string text;
        try{text=resources.ReadText("etc/questillustdialoglist.etc",1024*1024);}
        catch(FileNotFoundException){return [];}
        var result=ImmutableHashSet.CreateBuilder<ushort>();
        foreach(var row in LocalGameplayResourceText.Blocks(text,"illust dialog"))
        {
            if(!ushort.TryParse(LocalGameplayResourceText.Section(row,"quest index"),out var id))continue;
            foreach(var info in LocalGameplayResourceText.Blocks(row,"illust dialog info"))
                if(LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(info,"condition"))=="clear"
                    &&Regex.IsMatch(LocalGameplayResourceText.Section(info,"file path"),@"\A`[^`]+\.img`\s+\d+\z"))
                    result.Add(id);
        }
        return result.ToImmutable();
    }

    // Load the whole visibility graph even when the caller prepares only the current quest.
    private IEnumerable<Rule> Read()
    {
        foreach(var (id,path) in resources.ReadIndex("quest",1024*1024).Entries.OrderBy(entry=>entry.Key))
        {
            if(id is <=0 or >=30000)continue;
            var text=resources.ReadText(path,1024*1024);
            if(!text.Contains("[npc visibility]",StringComparison.OrdinalIgnoreCase))continue;
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            foreach(string body in LocalGameplayResourceText.Blocks(text,"npc visibility"))
            {
                string condition=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(body,"condition"));
                string effect=LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(body,"visibility"));
                // The PVF reader preserves this empty formatting token between some list elements.
                string npcs=LocalGameplayResourceText.Section(body,"npc").Replace("{7=``}"," ",StringComparison.Ordinal);
                if(!Regex.IsMatch(npcs,@"\A[0-9\s]+\z"))continue;
                foreach(int npc in LocalGameplayResourceText.Integers(npcs))
                    yield return new((uint)npc,(ushort)id,hash,condition,effect);
            }
        }
    }

    internal (ushort Quest,string Hash)[] HiddenOnClear(uint npc)=>Rules[npc]
        .Where(r=>r.Condition=="clear"&&r.Effect is "hide" or "delete").Select(r=>(r.Quest,r.Hash)).Distinct().ToArray();

    internal LocalQuestDefinition BindConversation(LocalQuestDefinition quest,TownRouteCatalog towns)
    {
        if(quest is not {Grade:"epic",Parent:0,Data:[>0],DestinationDungeons.IsEmpty:true,UnsupportedReason:null})return quest;
        uint npc=(uint)quest.Data[0];
        // Earlier faction conversations use the visible town NPC. An out-of-order later clear hides her.
        if(npc==331&&HiddenOnClear(npc) is [{Quest:12154}]
            &&Rules[npc].All(r=>r is {Condition:"clear",Effect:"hide"}))
        {
            if(!LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(
                resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024),"hidden npc")).Contains((int)npc)
                &&towns.HasPlacement(22,3,npc))
                return quest with {ConversationScene=new(22,3,12154,false,[]){VisibleByDefault=true}};
            return quest;
        }
        if(quest is not {Kind:LocalQuestKind.MeetNpc,Subtype:-1}
            ||!resources.ReadIndex("quest",1024*1024).Entries.ContainsKey(LocalRaid.OzmaFinalQuest))return quest;
        // Chantri has one unambiguous removal. Do not guess at phases or NPCs with competing hide rules.
        if(HiddenOnClear(npc) is not [{Quest:LocalRaid.OzmaFinalQuest}]
            ||!Rules[npc].Any(r=>r.Quest==LocalRaid.OzmaFinalQuest&&r.Condition=="clear"&&r.Effect=="hide")
            ||Rules[npc].Any(r=>r.Condition=="accept"&&r.Effect!="show"))return quest;
        var show=Rules[npc].Where(r=>r.Effect=="show").ToArray();
        var cleared=show.Where(r=>r.Condition=="clear").Select(r=>r.Quest).Distinct().ToImmutableArray();
        bool accepted=show.Any(r=>r.Condition=="accept"&&r.Quest==quest.Id);
        if(!accepted&&cleared.IsEmpty)return quest;
        try
        {
            var (town,area)=towns.QuestNpcArea(npc,quest);
            if((town,area)!=(92,0))return quest;
            return quest with {ConversationScene=new(town,area,LocalRaid.OzmaFinalQuest,accepted,cleared)};
        }
        catch(InvalidDataException){return quest;} // A missing or ambiguous location cannot authorize a scene override.
    }
}
