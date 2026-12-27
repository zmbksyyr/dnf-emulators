using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed class LocalQuestChildRangeResources(PvfResourceProvider resources,TownRouteCatalog townRoutes)
{
    private ILookup<uint,(ushort Quest,string Hash)>? _hide;

    internal static bool Supports(string grade,int subtype,ImmutableArray<int> data,string text)
        =>grade=="sub"&&subtype==0&&data is [>0,>0,>0]&&LocalGameplayResourceText.Scalar(text,"main quest",0) is >0 and <30000
            &&LocalGameplayResourceText.Scalar(text,"complete npc index",data[0])==data[0];

    // 任务完成后隐藏或删除 NPC 的规则随任务资源一起冻结。任意加载子集也读完整的可见性来源。
    private ILookup<uint,(ushort Quest,string Hash)> HiddenOnClear()
    {
        var rows=new List<(uint Npc,ushort Quest,string Hash)>();
        foreach(var (id,path) in resources.ReadIndex("quest",1024*1024).Entries.OrderBy(entry=>entry.Key))
        {
            if(id is <=0 or >=30000)continue;
            var text=resources.ReadText(path,1024*1024);
            if(!text.Contains("[npc visibility]",StringComparison.OrdinalIgnoreCase))continue;
            foreach(string body in LocalGameplayResourceText.Blocks(text,"npc visibility"))
            {
                if(LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(body,"condition"))!="clear"
                    ||LocalGameplayResourceText.Tag(LocalGameplayResourceText.Section(body,"visibility")) is not ("hide" or "delete"))continue;
                string npcs=LocalGameplayResourceText.Section(body,"npc");
                if(!Regex.IsMatch(npcs,@"\A[0-9\s]+\z"))continue;
                foreach(int npc in LocalGameplayResourceText.Integers(npcs))
                    rows.Add(((uint)npc,(ushort)id,Hash(text)));
            }
        }
        return rows.ToLookup(r=>r.Npc,r=>(r.Quest,r.Hash));
    }

    internal LocalQuestDefinition Prepare(LocalQuestDefinition q)
    {
        var quests=resources.ReadIndex("quest",1024*1024);
        LocalQuestDefinition ReadQuest(ushort id)=>quests.Entries.TryGetValue(id,out string? path)
            ?LocalQuestCatalog.Parse(id,resources.ReadText(path,1024*1024))
            :throw new InvalidDataException("NPC range child dependency is missing");
        var parent=ReadQuest(q.Parent);
        if(parent is not {Kind:LocalQuestKind.QuestClear,Grade:"epic",Subtype:2,UnsupportedReason:null}
            ||parent.Children is not [var previous,var last]||last!=q.Id||previous==q.Id)
            throw new InvalidDataException("NPC range child requires its ordered parent");
        var before=ReadQuest(previous);
        if(before.Parent!=parent.Id||before.Grade!="sub"||before.Kind is not (LocalQuestKind.MeetNpc or LocalQuestKind.SeekAndMeetNpc or LocalQuestKind.ClearMap))
            throw new InvalidDataException("NPC range child has no matching preceding objective");
        uint npcId=checked((uint)q.Data[0]);
        var (townId,area)=townRoutes.QuestNpcArea(npcId,parent);
        var town=resources.ReadIndex("town",1024*1024);var npc=resources.ReadIndex("npc",1024*1024);
        if(!town.Entries.TryGetValue(townId,out string? townPath)||!npc.Entries.TryGetValue(npcId,out string? npcPath))
            throw new InvalidDataException("NPC range child town or NPC is missing");
        townPath=LocalGameplayResourceText.Path(townPath,"town");npcPath=LocalGameplayResourceText.Path(npcPath,"npc");
        string hiddenHash=resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256,npcHash=resources.Probe(npcPath).Sha256;
        TownNpcPlacements.ValidateVisibility(resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024),resources.ReadText(npcPath,1024*1024),npcId);
        (string Text,string Hash) ReadMap(string path)=>(resources.ReadText(path,1024*1024),resources.Probe(path).Sha256);
        var target=TownNpcPlacements.FreezeTarget(resources.ReadText(townPath,1024*1024),resources.Probe(townPath).Sha256,ReadMap,npcId,townId,area);
        var hidden=(_hide??=HiddenOnClear())[npcId].Distinct().ToArray();
        var evidence=new List<string>{target.ResourceHash,parent.Hash,before.Hash,hiddenHash,npcHash};
        evidence.AddRange(hidden.Select(row=>row.Hash));
        string proof=Hash(string.Join("\n",evidence));
        var binding=new LocalQuestChildRangeBinding(parent.Id,parent.Hash,previous){HiddenOnClear=[..hidden.Select(row=>row.Quest)]};
        return q with {NpcRangeTarget=target with {ResourceHash=proof},ChildRangeBinding=binding,Hash=Hash(q.Hash+"\n"+proof)};
    }

    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
